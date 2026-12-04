//! Zero-reflection typed serialization (`AxonWrite`), zero-copy deserialization (`AxonRead`),
//! and columnar Binary v3 (`AxonColumnar`) traits and batch monomorphized entry points.

use std::borrow::Cow;

use crate::binary::{
    BinaryReader, BinaryWriter, FLAG_AOT_AXON_FRAME, unwrap_v3_frame, wrap_v3_frame,
};
use crate::compression::{compress_zstd, decompress_zstd};
use crate::error::{AxonError, Result};
use crate::fast_num::{
    decode_base64, parse_bool_fast, parse_f32_fast, parse_f64_fast, parse_i32_fast, parse_i64_fast,
    parse_u32_fast, parse_u64_fast,
};
use crate::fast_time::parse_timestamp_with_base;
use crate::parser::{
    parse_compact_header, parse_legacy_schema, resolve_legacy_data_header, trim_ascii_bytes,
    try_read_next_block_row,
};
use crate::reader::RowReader;
use crate::simd::read_next_line;
use crate::types::{
    AxonDecimal, AxonOptions, AxonTimestamp, AxonType, CompressionAlgorithm, Delimiter, Schema,
};
use crate::v2::{V2RowState, compress_raw_block};
use crate::writer::AxonWriter;

/// Trait implemented by every scalar Rust type supported in `#[derive(AxonRow)]` fields.
pub trait AxonField<'a>: Sized {
    /// AXON schema type code (`S`, `I`, `F`, `D`, `B`, `T`).
    const AXON_TYPE: AxonType;
    /// Whether this Rust type permits `_` (true for `Option<T>`).
    const IS_NULLABLE: bool = false;
    /// Estimated serialized byte width for single-allocation output buffer sizing.
    const ESTIMATED_BYTES: usize = 12;

    /// Writes this scalar value to `writer`.
    fn write_axon<const DELIM: u8>(
        &self,
        w: &mut AxonWriter<'_>,
        is_first: bool,
        is_only: bool,
    );

    /// Parses this scalar value from a clean unescaped slice (fast SIMD path).
    /// When `TRUSTED_UTF8` is `true`, `bytes` is guaranteed valid UTF-8 (split on ASCII delimiters from `&str`).
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self>;

    /// Parses this scalar value from a decoded `Cow<'a, [u8]>` cell (handles quotes and escapes).
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self>;
}

/// Trait for structs that can be serialized to AXON rows without reflection.
pub trait AxonWrite {
    /// Default AXON schema block name (for example `"Employee"`).
    const SCHEMA_NAME: &'static str;
    /// Compile-time header field list suffix including parens and trailing `\n` (e.g. `b"(id:I,name:S)\n"`).
    const FIELDS_SUFFIX: &'static [u8];
    /// Number of serialized columns.
    const FIELD_COUNT: usize;
    /// Compile-time estimated bytes per row for upfront `Vec::with_capacity`.
    const ESTIMATED_ROW_BYTES: usize;

    /// Writes a single row without trailing `\n`.
    fn write_row<const DELIM: u8>(&self, w: &mut AxonWriter<'_>);
}

/// Trait for structs that can be deserialized from AXON rows with zero-copy borrowing (`'a`) or owned fields.
pub trait AxonRead<'a>: Sized {
    /// Expected schema name (used for multi-block filtering when requested).
    const SCHEMA_NAME: &'static str;
    /// Compile-time ordered field names matching positional wire order.
    const FIELD_NAMES: &'static [&'static str];

    /// Fast positional row reader when input schema matches compile-time column order 1-to-1.
    fn read_row_positional<const DELIM: u8, const TRUSTED_UTF8: bool>(
        reader: &mut RowReader<'a, DELIM>,
        schema: &Schema,
        strict: bool,
    ) -> Result<Self>;

    /// Mapped row reader when columns in input schema are reordered, subsetted, or contain extra columns.
    fn read_row_mapped<const DELIM: u8>(
        reader: &mut RowReader<'a, DELIM>,
        col_map: &[Option<usize>],
        schema: &Schema,
        strict: bool,
    ) -> Result<Self>;
}

/// Trait for structs supporting direct zero-reflection AXON Binary v3 columnar encoding and decoding.
pub trait AxonColumnar<'a>: Sized {
    /// Compile-time estimated Binary v3 bytes per row for single-allocation output buffer sizing.
    const ESTIMATED_BINARY_ROW_BYTES: usize = 32;

    /// Writes a slice of rows into a Binary v3 columnar body (without the 2-byte frame envelope).
    fn write_binary_v3_body(items: &[Self], w: &mut BinaryWriter<'_>);

    /// Reads rows from a Binary v3 columnar body (zero-copy for borrowed `&'a str` fields!).
    fn read_binary_v3_body(r: &mut BinaryReader<'a>) -> Result<Vec<Self>>;
}

// ============================================================================
// AxonField implementations for all standard Rust scalar types
// ============================================================================

impl<'a> AxonField<'a> for &'a str {
    const AXON_TYPE: AxonType = AxonType::String;
    const ESTIMATED_BYTES: usize = 20;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, is_first: bool, is_only: bool) {
        w.write_str::<DELIM>(self, is_first, is_only);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        _strict: bool,
    ) -> Result<Self> {
        if bytes == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        if TRUSTED_UTF8 {
            // SAFETY: caller validated input as UTF-8 and split only on ASCII delimiters (< 0x80).
            Ok(unsafe { std::str::from_utf8_unchecked(bytes) })
        } else {
            Ok(std::str::from_utf8(bytes)?)
        }
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        _strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        match bytes {
            Cow::Borrowed(b) => Ok(std::str::from_utf8(b)?),
            Cow::Owned(_) => Err(AxonError::InvalidValue {
                field: field_name.to_owned(),
                message: "Escaped string cannot borrow &'a str; use Cow<'a, str> or String"
                    .to_owned(),
            }),
        }
    }
}

impl<'a> AxonField<'a> for Cow<'a, str> {
    const AXON_TYPE: AxonType = AxonType::String;
    const ESTIMATED_BYTES: usize = 20;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, is_first: bool, is_only: bool) {
        w.write_str::<DELIM>(self.as_ref(), is_first, is_only);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        _strict: bool,
    ) -> Result<Self> {
        if bytes == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        let s = if TRUSTED_UTF8 {
            // SAFETY: input was valid UTF-8 split on ASCII bytes.
            unsafe { std::str::from_utf8_unchecked(bytes) }
        } else {
            std::str::from_utf8(bytes)?
        };
        Ok(Cow::Borrowed(s))
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        _strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        match bytes {
            Cow::Borrowed(b) => Ok(Cow::Borrowed(std::str::from_utf8(b)?)),
            Cow::Owned(v) => match String::from_utf8(v) {
                Ok(s) => Ok(Cow::Owned(s)),
                Err(e) => Err(AxonError::InvalidUtf8 {
                    valid_up_to: e.utf8_error().valid_up_to(),
                }),
            },
        }
    }
}

impl<'a> AxonField<'a> for String {
    const AXON_TYPE: AxonType = AxonType::String;
    const ESTIMATED_BYTES: usize = 20;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, is_first: bool, is_only: bool) {
        w.write_str::<DELIM>(self.as_str(), is_first, is_only);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        _strict: bool,
    ) -> Result<Self> {
        if bytes == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        let s = if TRUSTED_UTF8 {
            // SAFETY: input was valid UTF-8 split on ASCII bytes.
            unsafe { std::str::from_utf8_unchecked(bytes) }
        } else {
            std::str::from_utf8(bytes)?
        };
        Ok(s.to_owned())
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        _strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        match bytes {
            Cow::Borrowed(b) => Ok(std::str::from_utf8(b)?.to_owned()),
            Cow::Owned(v) => String::from_utf8(v).map_err(|e| AxonError::InvalidUtf8 {
                valid_up_to: e.utf8_error().valid_up_to(),
            }),
        }
    }
}

impl<'a> AxonField<'a> for Vec<u8> {
    const AXON_TYPE: AxonType = AxonType::String;
    const ESTIMATED_BYTES: usize = 24;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, _is_first: bool, _is_only: bool) {
        w.write_bytes_base64(self);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        parse_base64_slice(bytes, field_name, strict)
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return Err(AxonError::UnexpectedNull {
                field: field_name.to_owned(),
            });
        }
        parse_base64_slice(bytes.as_ref(), field_name, strict)
    }
}

#[inline(always)]
fn parse_base64_slice(bytes: &[u8], field_name: &str, strict: bool) -> Result<Vec<u8>> {
    match decode_base64(bytes) {
        Some(v) => Ok(v),
        None if strict => Err(AxonError::InvalidValue {
            field: field_name.to_owned(),
            message: "Invalid Base64 byte array".to_owned(),
        }),
        None => Ok(Vec::new()),
    }
}

macro_rules! impl_signed_int_field {
    ($ty:ty, $parse_fn:ident, $write_fn:ident, $est:expr) => {
        impl<'a> AxonField<'a> for $ty {
            const AXON_TYPE: AxonType = AxonType::Integer;
            const ESTIMATED_BYTES: usize = $est;

            #[inline(always)]
            fn write_axon<const DELIM: u8>(
                &self,
                w: &mut AxonWriter<'_>,
                _is_first: bool,
                _is_only: bool,
            ) {
                w.$write_fn(*self as _);
            }

            #[inline(always)]
            fn parse_clean<const TRUSTED_UTF8: bool>(
                bytes: &'a [u8],
                _base_date: Option<AxonTimestamp>,
                field_name: &str,
                strict: bool,
            ) -> Result<Self> {
                match $parse_fn(bytes).and_then(|v| <$ty>::try_from(v).ok()) {
                    Some(v) => Ok(v),
                    None if strict => Err(AxonError::InvalidValue {
                        field: field_name.to_owned(),
                        message: format!(
                            "Invalid {} '{}'",
                            stringify!($ty),
                            String::from_utf8_lossy(bytes)
                        ),
                    }),
                    None => Ok(0),
                }
            }

            #[inline(always)]
            fn parse_cell(
                bytes: Cow<'a, [u8]>,
                quoted: bool,
                _base_date: Option<AxonTimestamp>,
                field_name: &str,
                strict: bool,
            ) -> Result<Self> {
                let s = bytes.as_ref();
                if !quoted && s == b"_" {
                    return if strict {
                        Err(AxonError::UnexpectedNull {
                            field: field_name.to_owned(),
                        })
                    } else {
                        Ok(0)
                    };
                }
                match $parse_fn(s).and_then(|v| <$ty>::try_from(v).ok()) {
                    Some(v) => Ok(v),
                    None if strict => Err(AxonError::InvalidValue {
                        field: field_name.to_owned(),
                        message: format!(
                            "Invalid {} '{}'",
                            stringify!($ty),
                            String::from_utf8_lossy(s)
                        ),
                    }),
                    None => Ok(0),
                }
            }
        }
    };
}

impl_signed_int_field!(i8, parse_i32_fast, write_i32, 4);
impl_signed_int_field!(i16, parse_i32_fast, write_i32, 6);
impl_signed_int_field!(i32, parse_i32_fast, write_i32, 10);
impl_signed_int_field!(i64, parse_i64_fast, write_i64, 14);
impl_signed_int_field!(isize, parse_i64_fast, write_i64, 14);

macro_rules! impl_unsigned_int_field {
    ($ty:ty, $parse_fn:ident, $est:expr) => {
        impl<'a> AxonField<'a> for $ty {
            const AXON_TYPE: AxonType = AxonType::Integer;
            const ESTIMATED_BYTES: usize = $est;

            #[inline(always)]
            fn write_axon<const DELIM: u8>(
                &self,
                w: &mut AxonWriter<'_>,
                _is_first: bool,
                _is_only: bool,
            ) {
                w.write_u64(*self as u64);
            }

            #[inline(always)]
            fn parse_clean<const TRUSTED_UTF8: bool>(
                bytes: &'a [u8],
                _base_date: Option<AxonTimestamp>,
                field_name: &str,
                strict: bool,
            ) -> Result<Self> {
                match $parse_fn(bytes).and_then(|v| <$ty>::try_from(v).ok()) {
                    Some(v) => Ok(v),
                    None if strict => Err(AxonError::InvalidValue {
                        field: field_name.to_owned(),
                        message: format!(
                            "Invalid {} '{}'",
                            stringify!($ty),
                            String::from_utf8_lossy(bytes)
                        ),
                    }),
                    None => Ok(0),
                }
            }

            #[inline(always)]
            fn parse_cell(
                bytes: Cow<'a, [u8]>,
                quoted: bool,
                _base_date: Option<AxonTimestamp>,
                field_name: &str,
                strict: bool,
            ) -> Result<Self> {
                let s = bytes.as_ref();
                if !quoted && s == b"_" {
                    return if strict {
                        Err(AxonError::UnexpectedNull {
                            field: field_name.to_owned(),
                        })
                    } else {
                        Ok(0)
                    };
                }
                match $parse_fn(s).and_then(|v| <$ty>::try_from(v).ok()) {
                    Some(v) => Ok(v),
                    None if strict => Err(AxonError::InvalidValue {
                        field: field_name.to_owned(),
                        message: format!(
                            "Invalid {} '{}'",
                            stringify!($ty),
                            String::from_utf8_lossy(s)
                        ),
                    }),
                    None => Ok(0),
                }
            }
        }
    };
}

impl_unsigned_int_field!(u8, parse_u32_fast, 3);
impl_unsigned_int_field!(u16, parse_u32_fast, 5);
impl_unsigned_int_field!(u32, parse_u32_fast, 10);
impl_unsigned_int_field!(u64, parse_u64_fast, 14);
impl_unsigned_int_field!(usize, parse_u64_fast, 14);

impl<'a> AxonField<'a> for f32 {
    const AXON_TYPE: AxonType = AxonType::Float;
    const ESTIMATED_BYTES: usize = 12;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, _is_first: bool, _is_only: bool) {
        w.write_f32(*self);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        parse_f32_slice(bytes, field_name, strict)
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return if strict {
                Err(AxonError::UnexpectedNull {
                    field: field_name.to_owned(),
                })
            } else {
                Ok(0.0)
            };
        }
        parse_f32_slice(bytes.as_ref(), field_name, strict)
    }
}

#[inline(always)]
fn parse_f32_slice(bytes: &[u8], field_name: &str, strict: bool) -> Result<f32> {
    match parse_f32_fast(bytes) {
        Some(v) => Ok(v),
        None if strict => Err(AxonError::InvalidValue {
            field: field_name.to_owned(),
            message: format!("Invalid f32 '{}'", String::from_utf8_lossy(bytes)),
        }),
        None => Ok(0.0),
    }
}

impl<'a> AxonField<'a> for f64 {
    const AXON_TYPE: AxonType = AxonType::Float;
    const ESTIMATED_BYTES: usize = 16;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, _is_first: bool, _is_only: bool) {
        w.write_f64(*self);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        parse_f64_slice(bytes, field_name, strict)
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return if strict {
                Err(AxonError::UnexpectedNull {
                    field: field_name.to_owned(),
                })
            } else {
                Ok(0.0)
            };
        }
        parse_f64_slice(bytes.as_ref(), field_name, strict)
    }
}

#[inline(always)]
fn parse_f64_slice(bytes: &[u8], field_name: &str, strict: bool) -> Result<f64> {
    match parse_f64_fast(bytes) {
        Some(v) => Ok(v),
        None if strict => Err(AxonError::InvalidValue {
            field: field_name.to_owned(),
            message: format!("Invalid f64 '{}'", String::from_utf8_lossy(bytes)),
        }),
        None => Ok(0.0),
    }
}

impl<'a> AxonField<'a> for bool {
    const AXON_TYPE: AxonType = AxonType::Boolean;
    const ESTIMATED_BYTES: usize = 1;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, _is_first: bool, _is_only: bool) {
        w.write_bool(*self);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        parse_bool_slice(bytes, field_name, strict)
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return if strict {
                Err(AxonError::UnexpectedNull {
                    field: field_name.to_owned(),
                })
            } else {
                Ok(false)
            };
        }
        parse_bool_slice(bytes.as_ref(), field_name, strict)
    }
}

#[inline(always)]
fn parse_bool_slice(bytes: &[u8], field_name: &str, strict: bool) -> Result<bool> {
    match parse_bool_fast(bytes) {
        Some(v) => Ok(v),
        None if strict => Err(AxonError::InvalidValue {
            field: field_name.to_owned(),
            message: format!("Invalid bool '{}'", String::from_utf8_lossy(bytes)),
        }),
        None => Ok(false),
    }
}

impl<'a> AxonField<'a> for AxonTimestamp {
    const AXON_TYPE: AxonType = AxonType::Timestamp;
    const ESTIMATED_BYTES: usize = 20;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, _is_first: bool, _is_only: bool) {
        w.write_timestamp(*self);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        parse_timestamp_slice(bytes, base_date, field_name, strict)
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return if strict {
                Err(AxonError::UnexpectedNull {
                    field: field_name.to_owned(),
                })
            } else {
                Ok(AxonTimestamp::default())
            };
        }
        parse_timestamp_slice(bytes.as_ref(), base_date, field_name, strict)
    }
}

#[inline(always)]
fn parse_timestamp_slice(
    bytes: &[u8],
    base_date: Option<AxonTimestamp>,
    field_name: &str,
    strict: bool,
) -> Result<AxonTimestamp> {
    match parse_timestamp_with_base(bytes, base_date) {
        Some(v) => Ok(v),
        None if strict => Err(AxonError::InvalidValue {
            field: field_name.to_owned(),
            message: format!("Invalid timestamp '{}'", String::from_utf8_lossy(bytes)),
        }),
        None => Ok(AxonTimestamp::default()),
    }
}

impl<'a> AxonField<'a> for AxonDecimal {
    const AXON_TYPE: AxonType = AxonType::Decimal;
    const ESTIMATED_BYTES: usize = 12;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, _is_first: bool, _is_only: bool) {
        w.write_decimal(*self);
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        parse_decimal_slice(bytes, field_name, strict)
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        _base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return if strict {
                Err(AxonError::UnexpectedNull {
                    field: field_name.to_owned(),
                })
            } else {
                Ok(AxonDecimal::default())
            };
        }
        parse_decimal_slice(bytes.as_ref(), field_name, strict)
    }
}

#[inline(always)]
fn parse_decimal_slice(bytes: &[u8], field_name: &str, strict: bool) -> Result<AxonDecimal> {
    match AxonDecimal::parse_bytes(bytes) {
        Some(v) => Ok(v),
        None if strict => Err(AxonError::InvalidValue {
            field: field_name.to_owned(),
            message: format!("Invalid decimal '{}'", String::from_utf8_lossy(bytes)),
        }),
        None => Ok(AxonDecimal::default()),
    }
}

impl<'a, T: AxonField<'a>> AxonField<'a> for Option<T> {
    const AXON_TYPE: AxonType = T::AXON_TYPE;
    const IS_NULLABLE: bool = true;
    const ESTIMATED_BYTES: usize = T::ESTIMATED_BYTES;

    #[inline(always)]
    fn write_axon<const DELIM: u8>(&self, w: &mut AxonWriter<'_>, is_first: bool, is_only: bool) {
        match self {
            None => w.write_null(),
            Some(v) => v.write_axon::<DELIM>(w, is_first, is_only),
        }
    }

    #[inline(always)]
    fn parse_clean<const TRUSTED_UTF8: bool>(
        bytes: &'a [u8],
        base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if bytes == b"_" {
            return Ok(None);
        }
        Ok(Some(T::parse_clean::<TRUSTED_UTF8>(
            bytes, base_date, field_name, strict,
        )?))
    }

    #[inline(always)]
    fn parse_cell(
        bytes: Cow<'a, [u8]>,
        quoted: bool,
        base_date: Option<AxonTimestamp>,
        field_name: &str,
        strict: bool,
    ) -> Result<Self> {
        if !quoted && bytes.as_ref() == b"_" {
            return Ok(None);
        }
        Ok(Some(T::parse_cell(
            bytes, quoted, base_date, field_name, strict,
        )?))
    }
}

// ============================================================================
// High-Level Typed Serialization & Deserialization Entry Points
// ============================================================================

/// Serializes a slice of typed rows directly into a reusable `Vec<u8>` buffer (0 allocations on steady-state reuse!).
pub fn serialize_rows_into<T: AxonWrite>(
    items: &[T],
    options: &AxonOptions,
    out: &mut Vec<u8>,
) -> Result<()> {
    serialize_rows_named_into(items, T::SCHEMA_NAME, options, out)
}

/// Serializes a slice of typed rows with a custom block name into `out`.
pub fn serialize_rows_named_into<T: AxonWrite>(
    items: &[T],
    block_name: &str,
    options: &AxonOptions,
    out: &mut Vec<u8>,
) -> Result<()> {
    if options.uses_v2() {
        let mut raw = Vec::with_capacity(items.len().saturating_mul(T::ESTIMATED_ROW_BYTES) + 64);
        match options.delimiter {
            Delimiter::Pipe => write_rows_body::<T, b'|'>(items, &mut raw),
            Delimiter::Comma => write_rows_body::<T, b','>(items, &mut raw),
            Delimiter::Tab => write_rows_body::<T, b'\t'>(items, &mut raw),
        }
        return compress_raw_block(out, block_name, T::FIELDS_SUFFIX, &raw, items.len(), options);
    }

    let est = items.len().saturating_mul(T::ESTIMATED_ROW_BYTES) + T::FIELDS_SUFFIX.len() + 48;
    out.reserve(est);
    let mut w = AxonWriter::new(out);
    w.write_compact_header(block_name, items.len(), options.delimiter, None, T::FIELDS_SUFFIX);
    match options.delimiter {
        Delimiter::Pipe => write_rows_body::<T, b'|'>(items, out),
        Delimiter::Comma => write_rows_body::<T, b','>(items, out),
        Delimiter::Tab => write_rows_body::<T, b'\t'>(items, out),
    }
    out.push(b'~');
    Ok(())
}

#[inline(always)]
fn write_rows_body<T: AxonWrite, const DELIM: u8>(items: &[T], out: &mut Vec<u8>) {
    #[cfg(target_arch = "x86_64")]
    {
        if std::arch::is_x86_feature_detected!("avx2") {
            // SAFETY: AVX2 support verified once per batch above.
            unsafe { write_rows_body_avx2::<T, DELIM>(items, out) };
            return;
        }
    }
    let mut w = AxonWriter::new(out);
    for item in items {
        item.write_row::<DELIM>(&mut w);
        w.write_byte(b'\n');
    }
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn write_rows_body_avx2<T: AxonWrite, const DELIM: u8>(items: &[T], out: &mut Vec<u8>) {
    let mut w = AxonWriter::new(out);
    for item in items {
        item.write_row::<DELIM>(&mut w);
        w.write_byte(b'\n');
    }
}

/// Serializes typed rows to UTF-8 AXON bytes using default v1 options.
#[inline]
pub fn serialize_rows<T: AxonWrite>(items: &[T]) -> Vec<u8> {
    let mut out = Vec::with_capacity(items.len().saturating_mul(T::ESTIMATED_ROW_BYTES) + 64);
    let _ = serialize_rows_into(items, &AxonOptions::v1_default(), &mut out);
    out
}

/// Serializes typed rows to UTF-8 AXON bytes with custom [`AxonOptions`] (including `AxonOptions::compact_llm()`).
#[inline]
pub fn serialize_rows_with_options<T: AxonWrite>(
    items: &[T],
    options: &AxonOptions,
) -> Result<Vec<u8>> {
    let mut out = Vec::with_capacity(items.len().saturating_mul(T::ESTIMATED_ROW_BYTES) + 64);
    serialize_rows_into(items, options, &mut out)?;
    Ok(out)
}

/// Serializes typed rows to an owned UTF-8 `String` with custom [`AxonOptions`].
#[inline]
pub fn serialize_rows_to_string<T: AxonWrite>(
    items: &[T],
    options: &AxonOptions,
) -> Result<String> {
    let bytes = serialize_rows_with_options(items, options)?;
    // SAFETY: AXON serialization only emits valid UTF-8 (ASCII tokens + valid &str slices).
    Ok(unsafe { String::from_utf8_unchecked(bytes) })
}

/// Zero-copy borrowed typed deserialization directly from `&'a str` (supports `&'a str` and `Cow<'a, str>` fields
/// with **zero string heap allocations**!).
///
/// Works for AXON v1 compact and legacy `@schema`/`@data` blocks. For AXON v2 blocks (whose cells may expand
/// dynamically from defaults/deltas/dictionaries), use [`deserialize_rows`] with owned types.
pub fn deserialize_rows_borrowed<'a, T: AxonRead<'a>>(
    input: &'a str,
    strict: bool,
) -> Result<Vec<T>> {
    deserialize_rows_borrowed_inner::<T, true>(input.as_bytes(), strict)
}

/// Zero-copy borrowed typed deserialization from raw UTF-8 bytes `&'a [u8]`.
pub fn deserialize_rows_borrowed_bytes<'a, T: AxonRead<'a>>(
    input: &'a [u8],
    strict: bool,
) -> Result<Vec<T>> {
    // Validate UTF-8 ONCE up front with SIMD so every clean field slice uses `from_utf8_unchecked`!
    std::str::from_utf8(input)?;
    deserialize_rows_borrowed_inner::<T, true>(input, strict)
}

fn deserialize_rows_borrowed_inner<'a, T: AxonRead<'a>, const TRUSTED_UTF8: bool>(
    input: &'a [u8],
    strict: bool,
) -> Result<Vec<T>> {
    let mut schemas: Vec<Schema> = Vec::new();
    let mut result: Vec<T> = Vec::new();
    let mut pos = 0usize;
    let len = input.len();

    while pos < len {
        let (raw_line, next_pos) = read_next_line(input, pos);
        pos = next_pos;
        let trimmed = trim_ascii_bytes(raw_line);
        if trimmed.is_empty() {
            continue;
        }

        if trimmed[0] == b'`' {
            let schema = parse_compact_header(trimmed, strict)?;
            if schema.has_v2_features() {
                return Err(AxonError::InvalidV2Data(
                    "AXON v2 blocks expand dynamically; use deserialize_rows::<OwnedT>() instead of zero-copy borrowed mode".to_owned(),
                ));
            }
            read_typed_v1_block::<T, TRUSTED_UTF8>(input, &mut pos, &schema, false, strict, &mut result)?;
            schemas.push(schema);
        } else if trimmed.starts_with(b"@schema") {
            schemas.push(parse_legacy_schema(input, &mut pos, trimmed, strict)?);
        } else if trimmed.starts_with(b"@data") {
            let schema = resolve_legacy_data_header(trimmed, &schemas, strict)?;
            read_typed_v1_block::<T, TRUSTED_UTF8>(input, &mut pos, &schema, true, strict, &mut result)?;
        }
    }

    Ok(result)
}

/// Owned typed deserialization supporting **AXON v1.0, AXON v2.0 (`CompactLlm`), and legacy `@schema`/`@data`**.
pub fn deserialize_rows<T>(input: &str, strict: bool) -> Result<Vec<T>>
where
    T: for<'a> AxonRead<'a>,
{
    deserialize_rows_bytes_inner::<T, true>(input.as_bytes(), strict)
}

/// Owned typed deserialization from raw UTF-8 bytes supporting **AXON v1.0, AXON v2.0 (`CompactLlm`), and legacy**.
pub fn deserialize_rows_bytes<T>(input: &[u8], strict: bool) -> Result<Vec<T>>
where
    T: for<'a> AxonRead<'a>,
{
    std::str::from_utf8(input)?;
    deserialize_rows_bytes_inner::<T, true>(input, strict)
}

fn deserialize_rows_bytes_inner<T, const TRUSTED_UTF8: bool>(
    input: &[u8],
    strict: bool,
) -> Result<Vec<T>>
where
    T: for<'a> AxonRead<'a>,
{
    let mut schemas: Vec<Schema> = Vec::new();
    let mut result: Vec<T> = Vec::new();
    let mut pos = 0usize;
    let len = input.len();

    while pos < len {
        let (raw_line, next_pos) = read_next_line(input, pos);
        pos = next_pos;
        let trimmed = trim_ascii_bytes(raw_line);
        if trimmed.is_empty() {
            continue;
        }

        if trimmed[0] == b'`' {
            let schema = parse_compact_header(trimmed, strict)?;
            if schema.has_v2_features() {
                read_typed_v2_block::<T>(input, &mut pos, &schema, false, strict, &mut result)?;
            } else {
                read_typed_v1_block::<T, TRUSTED_UTF8>(
                    input,
                    &mut pos,
                    &schema,
                    false,
                    strict,
                    &mut result,
                )?;
            }
            schemas.push(schema);
        } else if trimmed.starts_with(b"@schema") {
            schemas.push(parse_legacy_schema(input, &mut pos, trimmed, strict)?);
        } else if trimmed.starts_with(b"@data") {
            let schema = resolve_legacy_data_header(trimmed, &schemas, strict)?;
            if schema.has_v2_features() {
                read_typed_v2_block::<T>(input, &mut pos, &schema, true, strict, &mut result)?;
            } else {
                read_typed_v1_block::<T, TRUSTED_UTF8>(
                    input,
                    &mut pos,
                    &schema,
                    true,
                    strict,
                    &mut result,
                )?;
            }
        }
    }

    Ok(result)
}

fn build_column_map(schema: &Schema, target_names: &[&str]) -> Option<Vec<Option<usize>>> {
    if schema.fields.len() == target_names.len()
        && schema
            .fields
            .iter()
            .zip(target_names.iter())
            .all(|(f, &t)| f.name.eq_ignore_ascii_case(t))
    {
        return None; // Exact positional match! Zero-overhead fast path!
    }
    let mut map = Vec::with_capacity(schema.fields.len());
    for f in &schema.fields {
        let pos = target_names
            .iter()
            .position(|&t| f.name.eq_ignore_ascii_case(t));
        map.push(pos);
    }
    Some(map)
}

fn read_typed_v1_block<'a, T: AxonRead<'a>, const TRUSTED_UTF8: bool>(
    input: &'a [u8],
    pos: &mut usize,
    schema: &Schema,
    is_legacy: bool,
    strict: bool,
    result: &mut Vec<T>,
) -> Result<()> {
    if let Some(expected) = schema.expected_row_count {
        result.reserve(expected);
    }
    let col_map = build_column_map(schema, T::FIELD_NAMES);
    let block_rows = match schema.delimiter {
        Delimiter::Pipe => read_v1_loop::<T, b'|', TRUSTED_UTF8>(
            input,
            pos,
            schema,
            col_map.as_deref(),
            is_legacy,
            strict,
            result,
        )?,
        Delimiter::Comma => read_v1_loop::<T, b',', TRUSTED_UTF8>(
            input,
            pos,
            schema,
            col_map.as_deref(),
            is_legacy,
            strict,
            result,
        )?,
        Delimiter::Tab => read_v1_loop::<T, b'\t', TRUSTED_UTF8>(
            input,
            pos,
            schema,
            col_map.as_deref(),
            is_legacy,
            strict,
            result,
        )?,
    };

    if strict {
        if let Some(expected) = schema.expected_row_count {
            if block_rows != expected {
                return Err(AxonError::RowCountMismatch {
                    schema: schema.name.clone(),
                    expected,
                    actual: block_rows,
                });
            }
        }
    }
    Ok(())
}

#[inline(always)]
fn read_v1_loop<'a, T: AxonRead<'a>, const DELIM: u8, const TRUSTED_UTF8: bool>(
    input: &'a [u8],
    pos: &mut usize,
    schema: &Schema,
    col_map: Option<&[Option<usize>]>,
    is_legacy: bool,
    strict: bool,
    result: &mut Vec<T>,
) -> Result<usize> {
    #[cfg(target_arch = "x86_64")]
    {
        if std::arch::is_x86_feature_detected!("avx2") {
            // SAFETY: AVX2 support verified once per block above.
            return unsafe {
                read_v1_loop_avx2::<T, DELIM, TRUSTED_UTF8>(
                    input, pos, schema, col_map, is_legacy, strict, result,
                )
            };
        }
    }
    let mut rows = 0usize;
    match col_map {
        None => {
            while let Some(line) = try_read_next_block_row(input, pos, is_legacy) {
                let mut reader = RowReader::<DELIM>::new(line);
                result.push(T::read_row_positional::<DELIM, TRUSTED_UTF8>(
                    &mut reader,
                    schema,
                    strict,
                )?);
                rows += 1;
            }
        }
        Some(map) => {
            while let Some(line) = try_read_next_block_row(input, pos, is_legacy) {
                let mut reader = RowReader::<DELIM>::new(line);
                result.push(T::read_row_mapped::<DELIM>(&mut reader, map, schema, strict)?);
                rows += 1;
            }
        }
    }
    Ok(rows)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn read_v1_loop_avx2<'a, T: AxonRead<'a>, const DELIM: u8, const TRUSTED_UTF8: bool>(
    input: &'a [u8],
    pos: &mut usize,
    schema: &Schema,
    col_map: Option<&[Option<usize>]>,
    is_legacy: bool,
    strict: bool,
    result: &mut Vec<T>,
) -> Result<usize> {
    let mut rows = 0usize;
    match col_map {
        None => {
            while let Some(line) = try_read_next_block_row(input, pos, is_legacy) {
                // SAFETY: inside #[target_feature(enable = "avx2")].
                let mut reader = unsafe { RowReader::<DELIM>::new_avx2(line) };
                result.push(T::read_row_positional::<DELIM, TRUSTED_UTF8>(
                    &mut reader,
                    schema,
                    strict,
                )?);
                rows += 1;
            }
        }
        Some(map) => {
            while let Some(line) = try_read_next_block_row(input, pos, is_legacy) {
                // SAFETY: inside #[target_feature(enable = "avx2")].
                let mut reader = unsafe { RowReader::<DELIM>::new_avx2(line) };
                result.push(T::read_row_mapped::<DELIM>(&mut reader, map, schema, strict)?);
                rows += 1;
            }
        }
    }
    Ok(rows)
}

fn read_typed_v2_block<T>(
    input: &[u8],
    pos: &mut usize,
    schema: &Schema,
    is_legacy: bool,
    strict: bool,
    result: &mut Vec<T>,
) -> Result<()>
where
    T: for<'a> AxonRead<'a>,
{
    if let Some(expected) = schema.expected_row_count {
        result.reserve(expected);
    }
    let col_map = build_column_map(schema, T::FIELD_NAMES);
    let canonical = V2RowState::create_canonical_schema(schema);
    let mut state = V2RowState::new(schema);
    let mut canonical_line = Vec::with_capacity(256);
    let mut rows = 0usize;

    while let Some(raw_line) = try_read_next_block_row(input, pos, is_legacy) {
        state.expand_row_to_canonical_line(raw_line, strict, &mut canonical_line)?;
        let item = match canonical.delimiter {
            Delimiter::Pipe => read_one_canonical::<T, b'|'>(
                &canonical_line,
                col_map.as_deref(),
                &canonical,
                strict,
            )?,
            Delimiter::Comma => read_one_canonical::<T, b','>(
                &canonical_line,
                col_map.as_deref(),
                &canonical,
                strict,
            )?,
            Delimiter::Tab => read_one_canonical::<T, b'\t'>(
                &canonical_line,
                col_map.as_deref(),
                &canonical,
                strict,
            )?,
        };
        result.push(item);
        rows += 1;
    }

    if strict {
        if let Some(expected) = schema.expected_row_count {
            if rows != expected {
                return Err(AxonError::RowCountMismatch {
                    schema: schema.name.clone(),
                    expected,
                    actual: rows,
                });
            }
        }
    }
    Ok(())
}

#[inline(always)]
fn read_one_canonical<T, const DELIM: u8>(
    line: &[u8],
    col_map: Option<&[Option<usize>]>,
    schema: &Schema,
    strict: bool,
) -> Result<T>
where
    T: for<'a> AxonRead<'a>,
{
    let mut reader = RowReader::<DELIM>::new(line);
    match col_map {
        None => T::read_row_positional::<DELIM, true>(&mut reader, schema, strict),
        Some(map) => T::read_row_mapped::<DELIM>(&mut reader, map, schema, strict),
    }
}

// ============================================================================
// High-Level Binary v3 Columnar & Zstandard Entry Points
// ============================================================================

/// Serializes typed rows to AXON Binary v3 columnar bytes (no compression).
pub fn serialize_binary<'a, T: AxonColumnar<'a>>(items: &[T]) -> Result<Vec<u8>> {
    serialize_binary_compressed(items, CompressionAlgorithm::None, 3)
}

/// Serializes typed rows to AXON Binary v3 columnar bytes with optional Zstandard or GZip framing.
pub fn serialize_binary_compressed<'a, T: AxonColumnar<'a>>(
    items: &[T],
    compression: CompressionAlgorithm,
    quality: i32,
) -> Result<Vec<u8>> {
    let mut body = Vec::with_capacity(items.len().saturating_mul(T::ESTIMATED_BINARY_ROW_BYTES) + 64);
    let mut w = BinaryWriter::new(&mut body);
    T::write_binary_v3_body(items, &mut w);
    wrap_v3_frame(&body, 0, compression, quality)
}

/// Deserializes uncompressed AXON Binary v3 columnar bytes with **zero-copy borrowed `&'a str` strings**!
pub fn deserialize_binary_borrowed<'a, T: AxonColumnar<'a>>(data: &'a [u8]) -> Result<Vec<T>> {
    if data.is_empty() {
        return Ok(Vec::new());
    }
    let (flags, body) = unwrap_v3_frame(data)?;
    if (flags & FLAG_AOT_AXON_FRAME) != 0 {
        return Err(AxonError::InvalidBinary(
            "Payload is an AOT UTF-8 AXON frame; use deserialize_binary::<OwnedT>()".to_owned(),
        ));
    }
    match body {
        Cow::Borrowed(slice) => {
            let mut r = BinaryReader::new(slice);
            T::read_binary_v3_body(&mut r)
        }
        Cow::Owned(_) => Err(AxonError::InvalidBinary(
            "Compressed Binary v3 payload cannot borrow input; use deserialize_binary::<OwnedT>()"
                .to_owned(),
        )),
    }
}

/// Deserializes AXON Binary v3 (columnar uncompressed, Zstandard/GZip compressed, OR C# AOT UTF-8 frame).
pub fn deserialize_binary<T>(data: &[u8]) -> Result<Vec<T>>
where
    T: for<'a> AxonColumnar<'a> + for<'a> AxonRead<'a>,
{
    if data.is_empty() {
        return Ok(Vec::new());
    }
    let (flags, body) = unwrap_v3_frame(data)?;
    if (flags & FLAG_AOT_AXON_FRAME) != 0 {
        return deserialize_rows_bytes::<T>(body.as_ref(), false);
    }
    let mut r = BinaryReader::new(body.as_ref());
    T::read_binary_v3_body(&mut r)
}

/// Serializes typed rows to UTF-8 AXON compressed with Zstandard (default quality 3).
pub fn serialize_zstd<T: AxonWrite>(
    items: &[T],
    options: &AxonOptions,
    level: i32,
) -> Result<Vec<u8>> {
    let utf8 = serialize_rows_with_options(items, options)?;
    compress_zstd(&utf8, level)
}

/// Decompresses Zstandard-compressed UTF-8 AXON (v1 or v2) back into typed rows.
pub fn deserialize_zstd<T>(compressed: &[u8], strict: bool) -> Result<Vec<T>>
where
    T: for<'a> AxonRead<'a>,
{
    let utf8 = decompress_zstd(compressed)?;
    deserialize_rows_bytes::<T>(&utf8, strict)
}
