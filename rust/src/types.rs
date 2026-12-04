use std::borrow::Cow;
use std::collections::HashMap;
use std::fmt;

use crate::error::{AxonError, Result};
use crate::fast_time;

/// AXON schema scalar type codes.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum AxonType {
    /// `S` — UTF-8 string (and char/UUID/URI/Base64 byte arrays).
    String,
    /// `I` — Signed or unsigned integer up to 64 bits.
    Integer,
    /// `F` — IEEE-754 floating-point number (`f32`/`f64`).
    Float,
    /// `D` — Exact base-10 financial decimal.
    Decimal,
    /// `B` — Boolean (`1` or `0`).
    Boolean,
    /// `T` — Timestamp (ISO-8601 or compact `@yyMMdd` relative timestamp).
    Timestamp,
}

impl AxonType {
    /// Parses a single-character AXON type code (`S`, `I`, `F`, `D`, `B`, `T`).
    #[inline]
    pub fn from_code(code: char) -> Result<Self> {
        match code {
            'S' | 's' => Ok(Self::String),
            'I' | 'i' => Ok(Self::Integer),
            'F' | 'f' => Ok(Self::Float),
            'D' | 'd' => Ok(Self::Decimal),
            'B' | 'b' => Ok(Self::Boolean),
            'T' | 't' => Ok(Self::Timestamp),
            _ => Err(AxonError::UnknownTypeCode(code)),
        }
    }

    /// Parses a single ASCII byte AXON type code.
    #[inline]
    pub const fn from_byte(b: u8) -> Option<Self> {
        match b {
            b'S' | b's' => Some(Self::String),
            b'I' | b'i' => Some(Self::Integer),
            b'F' | b'f' => Some(Self::Float),
            b'D' | b'd' => Some(Self::Decimal),
            b'B' | b'b' => Some(Self::Boolean),
            b'T' | b't' => Some(Self::Timestamp),
            _ => None,
        }
    }

    /// Returns the canonical uppercase ASCII type code byte.
    #[inline]
    pub const fn to_byte(self) -> u8 {
        match self {
            Self::String => b'S',
            Self::Integer => b'I',
            Self::Float => b'F',
            Self::Decimal => b'D',
            Self::Boolean => b'B',
            Self::Timestamp => b'T',
        }
    }
}

/// Active column delimiter in an AXON block.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
#[repr(u8)]
pub enum Delimiter {
    /// `|` (default AXON v1 delimiter).
    #[default]
    Pipe = b'|',
    /// `,` (recommended for LLM BPE tokenization & `CompactLlm`).
    Comma = b',',
    /// `\t` (tab-delimited).
    Tab = b'\t',
}

impl Delimiter {
    /// Returns the delimiter as an ASCII byte.
    #[inline]
    pub const fn as_byte(self) -> u8 {
        self as u8
    }

    /// Converts an ASCII byte into a [`Delimiter`] if supported.
    #[inline]
    pub const fn from_byte(b: u8) -> Option<Self> {
        match b {
            b'|' => Some(Self::Pipe),
            b',' => Some(Self::Comma),
            b'\t' => Some(Self::Tab),
            _ => None,
        }
    }
}

/// Wire compression algorithm for AXON text or Binary v3 frames.
/// Wire values match C# `AxonCompressionAlgorithm` (`0 = None`, `1 = Brotli`, `2 = GZip`, `3 = Zstandard`).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default)]
#[repr(u8)]
pub enum CompressionAlgorithm {
    /// No compression (`0`).
    #[default]
    None = 0,
    /// Brotli (`1`).
    Brotli = 1,
    /// GZip (`2`).
    GZip = 2,
    /// Zstandard (`3`, wire-compatible with .NET 11 `ZstandardEncoder`).
    Zstandard = 3,
}

impl CompressionAlgorithm {
    /// Decodes the 2-bit compression tag from a Binary v3 frame header.
    #[inline]
    pub const fn from_bits(bits: u8) -> Self {
        match bits & 0x03 {
            0 => Self::None,
            1 => Self::Brotli,
            2 => Self::GZip,
            _ => Self::Zstandard,
        }
    }
}

/// Kind of an [`AxonTimestamp`], wire-compatible with .NET `DateTimeKind`.
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash, Default)]
#[repr(u8)]
pub enum TimestampKind {
    /// Unspecified timezone (`0`).
    Unspecified = 0,
    /// UTC (`1`, formatted with trailing `Z`).
    #[default]
    Utc = 1,
    /// Local (`2`).
    Local = 2,
}

impl TimestampKind {
    /// Converts a raw byte (`0..=2`) to [`TimestampKind`].
    #[inline]
    pub const fn from_u8(v: u8) -> Self {
        match v {
            1 => Self::Utc,
            2 => Self::Local,
            _ => Self::Unspecified,
        }
    }
}

/// Compact 100-nanosecond tick timestamp (exact 1-to-1 match with .NET `DateTime` ticks since `0001-01-01T00:00:00`).
///
/// Stored in 16 bytes (ticks `i64` + `TimestampKind`), enabling zero-allocation O(1) formatting,
/// SWAR ISO-8601 parsing, compact `@yyMMdd` relative timestamps, and lossless Binary v3 interop with C#.
#[derive(Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash, Default)]
pub struct AxonTimestamp {
    /// 100-nanosecond ticks since `0001-01-01T00:00:00`.
    pub ticks: i64,
    /// Timestamp kind (`Utc`, `Unspecified`, or `Local`).
    pub kind: TimestampKind,
}

impl AxonTimestamp {
    /// Ticks per second (`10_000_000`).
    pub const TICKS_PER_SECOND: i64 = 10_000_000;
    /// Ticks per day (`864_000_000_000`).
    pub const TICKS_PER_DAY: i64 = 864_000_000_000;
    /// Ticks at Unix epoch (`1970-01-01T00:00:00Z`).
    pub const UNIX_EPOCH_TICKS: i64 = 621_355_968_000_000_000;

    /// Creates a UTC timestamp from calendar components.
    #[inline]
    pub const fn from_utc_ymd_hms(
        year: i32,
        month: u32,
        day: u32,
        hour: u32,
        minute: u32,
        second: u32,
    ) -> Self {
        let days = fast_time::days_from_civil_0001(year, month, day);
        let day_secs = (hour as i64) * 3600 + (minute as i64) * 60 + (second as i64);
        Self {
            ticks: days * Self::TICKS_PER_DAY + day_secs * Self::TICKS_PER_SECOND,
            kind: TimestampKind::Utc,
        }
    }

    /// Creates a UTC timestamp from calendar components plus 100ns fractional ticks (`0..10_000_000`).
    #[inline]
    pub const fn from_utc_ymd_hms_ticks(
        year: i32,
        month: u32,
        day: u32,
        hour: u32,
        minute: u32,
        second: u32,
        subsec_ticks: i64,
    ) -> Self {
        let base = Self::from_utc_ymd_hms(year, month, day, hour, minute, second);
        Self {
            ticks: base.ticks + subsec_ticks,
            kind: TimestampKind::Utc,
        }
    }

    /// Creates a UTC timestamp from Unix epoch seconds.
    #[inline]
    pub const fn from_unix_seconds(secs: i64) -> Self {
        Self {
            ticks: Self::UNIX_EPOCH_TICKS + secs * Self::TICKS_PER_SECOND,
            kind: TimestampKind::Utc,
        }
    }

    /// Returns whole Unix epoch seconds.
    #[inline]
    pub const fn unix_seconds(self) -> i64 {
        (self.ticks - Self::UNIX_EPOCH_TICKS) / Self::TICKS_PER_SECOND
    }

    /// Returns the midnight date portion (same `kind`, time zeroed).
    #[inline]
    pub const fn date_midnight(self) -> Self {
        let days = self.ticks.div_euclid(Self::TICKS_PER_DAY);
        Self {
            ticks: days * Self::TICKS_PER_DAY,
            kind: self.kind,
        }
    }

    /// Parses an ISO-8601 timestamp string.
    #[inline]
    pub fn parse_iso8601(s: &str) -> Result<Self> {
        fast_time::parse_iso8601_bytes(s.as_bytes()).ok_or_else(|| AxonError::InvalidValue {
            field: "timestamp".to_string(),
            message: format!("Invalid ISO-8601 timestamp '{s}'"),
        })
    }

    /// Formats as an ISO-8601 string.
    pub fn to_iso8601_string(self) -> String {
        let mut buf = [0u8; 32];
        let len = fast_time::format_iso8601_into(self, &mut buf);
        // SAFETY: format_iso8601_into only writes valid ASCII digits, '-', ':', 'T', '.', 'Z'.
        unsafe { String::from_utf8_unchecked(buf[..len].to_vec()) }
    }
}

impl fmt::Debug for AxonTimestamp {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "AxonTimestamp({})", self.to_iso8601_string())
    }
}

impl fmt::Display for AxonTimestamp {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let mut buf = [0u8; 32];
        let len = fast_time::format_iso8601_into(*self, &mut buf);
        // SAFETY: format_iso8601_into emits pure ASCII.
        let s = unsafe { std::str::from_utf8_unchecked(&buf[..len]) };
        f.write_str(s)
    }
}

/// Exact 96-bit base-10 decimal (`i128` mantissa + scale `0..=28`), wire-compatible with .NET `decimal`.
///
/// Avoids IEEE-754 binary rounding drift for financial values while formatting and parsing in nanoseconds.
#[derive(Clone, Copy, PartialEq, Eq, Hash, Default)]
pub struct AxonDecimal {
    /// Signed 96-bit mantissa (`-(2^96 - 1)..=(2^96 - 1)`).
    pub mantissa: i128,
    /// Number of fractional decimal digits (`0..=28`).
    pub scale: u8,
}

impl AxonDecimal {
    /// Creates an exact decimal from a signed mantissa and decimal scale (`0..=28`).
    #[inline]
    pub const fn new(mantissa: i128, scale: u8) -> Self {
        Self { mantissa, scale }
    }

    /// Creates a decimal from a cents/scaled `i64` (for example `from_scaled_i64(12345, 2)` -> `123.45`).
    #[inline]
    pub const fn from_scaled_i64(mantissa: i64, scale: u8) -> Self {
        Self {
            mantissa: mantissa as i128,
            scale,
        }
    }

    /// Converts to .NET 4x`i32` decimal bit representation (`[lo, mid, hi, flags]`).
    #[inline]
    pub const fn to_dotnet_bits(self) -> [i32; 4] {
        let neg = self.mantissa < 0;
        let mag = self.mantissa.unsigned_abs();
        let lo = (mag & 0xFFFF_FFFF) as u32 as i32;
        let mid = ((mag >> 32) & 0xFFFF_FFFF) as u32 as i32;
        let hi = ((mag >> 64) & 0xFFFF_FFFF) as u32 as i32;
        let flags = (((neg as u32) << 31) | ((self.scale as u32) << 16)) as i32;
        [lo, mid, hi, flags]
    }

    /// Reconstructs from .NET 4x`i32` decimal bits (`[lo, mid, hi, flags]`).
    #[inline]
    pub const fn from_dotnet_bits(bits: [i32; 4]) -> Self {
        let lo = bits[0] as u32 as u128;
        let mid = bits[1] as u32 as u128;
        let hi = bits[2] as u32 as u128;
        let flags = bits[3] as u32;
        let scale = ((flags >> 16) & 0xFF) as u8;
        let neg = (flags & 0x8000_0000) != 0;
        let mag = (lo | (mid << 32) | (hi << 64)) as i128;
        Self {
            mantissa: if neg { -mag } else { mag },
            scale,
        }
    }

    /// Parses an ASCII base-10 decimal byte slice (including leading `.5` or `-.5` compact v2 form).
    #[inline(always)]
    pub fn parse_bytes(bytes: &[u8]) -> Option<Self> {
        let len = bytes.len();
        if len == 0 {
            return None;
        }
        let ptr = bytes.as_ptr();
        let mut i = 0usize;
        // SAFETY: len > 0.
        let b0 = unsafe { *ptr };
        let neg = if b0 == b'-' {
            i = 1;
            true
        } else if b0 == b'+' {
            i = 1;
            false
        } else {
            false
        };
        if i >= len {
            return None;
        }

        // Fast u64 path: up to 18 digits (covers 99.99% of financial values with zero u128 math!)
        if len - i <= 19 {
            let mut mag: u64 = 0;
            let mut scale: u8 = 0;
            let mut seen_dot = false;
            let mut saw_digit = false;
            while i < len {
                // SAFETY: i < len.
                let b = unsafe { *ptr.add(i) };
                let d = b.wrapping_sub(b'0');
                if d <= 9 {
                    saw_digit = true;
                    mag = mag * 10 + (d as u64);
                    scale += seen_dot as u8;
                } else if b == b'.' && !seen_dot {
                    seen_dot = true;
                } else {
                    return None;
                }
                i += 1;
            }
            if !saw_digit {
                return None;
            }
            let m = mag as i128;
            return Some(Self {
                mantissa: if neg { -m } else { m },
                scale,
            });
        }

        Self::parse_bytes_slow(bytes, i, neg)
    }

    #[cold]
    #[inline(never)]
    fn parse_bytes_slow(bytes: &[u8], mut i: usize, neg: bool) -> Option<Self> {
        let mut mag: u128 = 0;
        let mut scale: u8 = 0;
        let mut seen_dot = false;
        let mut saw_digit = false;

        while i < bytes.len() {
            let b = bytes[i];
            if b == b'.' {
                if seen_dot {
                    return None;
                }
                seen_dot = true;
            } else if b.is_ascii_digit() {
                saw_digit = true;
                let d = (b - b'0') as u128;
                mag = mag.checked_mul(10)?.checked_add(d)?;
                if mag > 0xFFFF_FFFF_FFFF_FFFF_FFFF_FFFFu128 {
                    return None;
                }
                if seen_dot {
                    scale = scale.checked_add(1)?;
                    if scale > 28 {
                        return None;
                    }
                }
            } else {
                return None;
            }
            i += 1;
        }

        if !saw_digit {
            return None;
        }
        let mantissa = if neg { -(mag as i128) } else { mag as i128 };
        Some(Self { mantissa, scale })
    }

    /// Formats the decimal directly into `dst` and returns the written byte length.
    ///
    /// # Safety
    /// `dst` must point to at least 40 writable bytes.
    #[inline(always)]
    pub unsafe fn write_unchecked(self, dst: *mut u8) -> usize {
        use crate::fast_num::{write_2_digits, write_u64_unchecked};

        let mag = self.mantissa.unsigned_abs();
        let scale = self.scale as usize;

        // Ultra-fast u64 path (no 128-bit software division!)
        if mag <= (u64::MAX as u128) && scale <= 19 {
            let mut pos = 0usize;
            if self.mantissa < 0 && mag != 0 {
                // SAFETY: caller guarantees >= 40 bytes.
                unsafe { *dst = b'-' };
                pos = 1;
            }
            let m = mag as u64;
            if scale == 0 {
                // SAFETY: caller guarantees >= 40 bytes.
                return pos + unsafe { write_u64_unchecked(dst.add(pos), m) };
            }
            // Fast specialized path for scale == 2 (currencies/salaries/prices!)
            if scale == 2 {
                let int_part = m / 100;
                let frac_part = (m - int_part * 100) as usize;
                // SAFETY: caller guarantees >= 40 bytes.
                unsafe {
                    pos += write_u64_unchecked(dst.add(pos), int_part);
                    *dst.add(pos) = b'.';
                    pos += 1;
                    write_2_digits(dst.add(pos), frac_part);
                }
                return pos + 2;
            }
            const POW10: [u64; 20] = [
                1,
                10,
                100,
                1_000,
                10_000,
                100_000,
                1_000_000,
                10_000_000,
                100_000_000,
                1_000_000_000,
                10_000_000_000,
                100_000_000_000,
                1_000_000_000_000,
                10_000_000_000_000,
                100_000_000_000_000,
                1_000_000_000_000_000,
                10_000_000_000_000_000,
                100_000_000_000_000_000,
                1_000_000_000_000_000_000,
                10_000_000_000_000_000_000,
            ];
            let p10 = POW10[scale];
            let int_part = m / p10;
            let mut frac = m - int_part * p10;
            // SAFETY: caller guarantees >= 40 bytes.
            unsafe {
                pos += write_u64_unchecked(dst.add(pos), int_part);
                *dst.add(pos) = b'.';
                pos += 1;
                let end = pos + scale;
                let mut cur = end;
                while cur >= pos + 2 {
                    let q = frac / 100;
                    let r = (frac - q * 100) as usize;
                    frac = q;
                    cur -= 2;
                    write_2_digits(dst.add(cur), r);
                }
                if cur > pos {
                    *dst.add(pos) = b'0' + (frac as u8);
                }
                end
            }
        } else {
            let mut tmp = [0u8; 40];
            let n = self.format_into_slow(&mut tmp);
            // SAFETY: caller guarantees >= 40 bytes and n <= 40.
            unsafe { std::ptr::copy_nonoverlapping(tmp.as_ptr(), dst, n) };
            n
        }
    }

    /// Formats the decimal into a stack buffer and returns the written byte length.
    #[inline(always)]
    pub fn format_into(self, dst: &mut [u8; 40]) -> usize {
        // SAFETY: dst is a 40-byte stack buffer.
        unsafe { self.write_unchecked(dst.as_mut_ptr()) }
    }

    #[cold]
    #[inline(never)]
    fn format_into_slow(self, dst: &mut [u8; 40]) -> usize {
        let mut pos = 0usize;
        let mut mag = self.mantissa.unsigned_abs();
        if self.mantissa < 0 && mag != 0 {
            dst[pos] = b'-';
            pos += 1;
        }

        let mut digits = [0u8; 32];
        let mut dlen = 0usize;
        if mag == 0 {
            digits[0] = b'0';
            dlen = 1;
        } else {
            while mag > 0 {
                digits[dlen] = b'0' + (mag % 10) as u8;
                mag /= 10;
                dlen += 1;
            }
        }

        let scale = self.scale as usize;
        if scale == 0 {
            for k in (0..dlen).rev() {
                dst[pos] = digits[k];
                pos += 1;
            }
            return pos;
        }

        if dlen <= scale {
            dst[pos] = b'0';
            dst[pos + 1] = b'.';
            pos += 2;
            for _ in 0..(scale - dlen) {
                dst[pos] = b'0';
                pos += 1;
            }
            for k in (0..dlen).rev() {
                dst[pos] = digits[k];
                pos += 1;
            }
        } else {
            for k in (scale..dlen).rev() {
                dst[pos] = digits[k];
                pos += 1;
            }
            dst[pos] = b'.';
            pos += 1;
            for k in (0..scale).rev() {
                dst[pos] = digits[k];
                pos += 1;
            }
        }

        pos
    }
}

impl fmt::Debug for AxonDecimal {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "AxonDecimal({self})")
    }
}

impl fmt::Display for AxonDecimal {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        let mut buf = [0u8; 40];
        let len = self.format_into(&mut buf);
        // SAFETY: format_into writes ASCII '-', '.', and '0'..='9'.
        let s = unsafe { std::str::from_utf8_unchecked(&buf[..len]) };
        f.write_str(s)
    }
}

/// Column schema definition, supporting both AXON v1.0 and AXON v2.0 extensions.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FieldDefinition {
    /// Column name.
    pub name: String,
    /// Column type code (`S`, `I`, `F`, `D`, `B`, `T`).
    pub field_type: AxonType,
    /// Whether `_` (`null`) is allowed.
    pub is_nullable: bool,
    /// AXON v2: whether an explicit column default (`=val` or `=_`) is declared.
    pub has_default: bool,
    /// AXON v2: raw default token (`None` when default is `_` / null, or when `!has_default`).
    pub default_raw: Option<String>,
    /// AXON v2: inline header dictionary (`col[v0,v1,...]`).
    pub dictionary: Option<Vec<String>>,
    /// AXON v2: whether delta encoding (`I+` or `T+`) is active.
    pub is_delta: bool,
}

impl FieldDefinition {
    /// Creates a standard v1 column definition.
    pub fn new(name: impl Into<String>, field_type: AxonType, is_nullable: bool) -> Self {
        Self {
            name: name.into(),
            field_type,
            is_nullable,
            has_default: false,
            default_raw: None,
            dictionary: None,
            is_delta: false,
        }
    }
}

/// Parsed schema header for an AXON block.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Schema {
    /// Schema / block name.
    pub name: String,
    /// Column definitions in wire order.
    pub fields: Vec<FieldDefinition>,
    /// Optional declared row count hint `[N]` (`None` if omitted).
    pub expected_row_count: Option<usize>,
    /// Active field delimiter (`|`, `,`, or `\t`).
    pub delimiter: Delimiter,
    /// Optional `@yyMMdd` midnight base date for compact relative timestamps.
    pub base_date: Option<AxonTimestamp>,
    /// Format version (`1` for v1.0 / legacy, `2` when `v2` header tag is present).
    pub version: u8,
}

impl Schema {
    /// Returns `true` if this schema uses AXON v2.0 decoding semantics.
    #[inline]
    pub fn has_v2_features(&self) -> bool {
        self.version >= 2
            || self
                .fields
                .iter()
                .any(|f| f.has_default || f.dictionary.is_some() || f.is_delta)
    }

    /// Finds a column index by case-insensitive or exact name match.
    pub fn field_index(&self, name: &str) -> Option<usize> {
        self.fields
            .iter()
            .position(|f| f.name == name)
            .or_else(|| {
                self.fields
                    .iter()
                    .position(|f| f.name.eq_ignore_ascii_case(name))
            })
    }
}

/// Zero-copy dynamic value returned by [`crate::parse_borrowed`].
#[derive(Debug, Clone, PartialEq)]
pub enum BorrowedValue<'a> {
    /// Null (`_`).
    Null,
    /// Borrowed or unescaped string.
    String(Cow<'a, str>),
    /// 64-bit signed integer.
    Integer(i64),
    /// IEEE-754 64-bit float.
    Float(f64),
    /// Exact decimal.
    Decimal(AxonDecimal),
    /// Boolean.
    Boolean(bool),
    /// Timestamp (raw borrowed or expanded ISO-8601 string).
    Timestamp(Cow<'a, str>),
}

/// Zero-copy parsed block storing rows in a contiguous flat `Vec<BorrowedValue<'a>>` (zero per-row `HashMap`s!).
#[derive(Debug, Clone, PartialEq)]
pub struct BorrowedDataBlock<'a> {
    /// Schema describing all columns in this block.
    pub schema: Schema,
    /// Number of rows stored in `cells`.
    pub row_count: usize,
    /// Flat row-major matrix of length `row_count * schema.fields.len()`.
    pub cells: Vec<BorrowedValue<'a>>,
}

impl<'a> BorrowedDataBlock<'a> {
    /// Returns a slice of cells for row `row_idx`.
    #[inline]
    pub fn row(&self, row_idx: usize) -> &[BorrowedValue<'a>] {
        let cols = self.schema.fields.len();
        let start = row_idx * cols;
        &self.cells[start..start + cols]
    }

    /// Returns a specific cell at `(row_idx, col_idx)`.
    #[inline]
    pub fn get(&self, row_idx: usize, col_idx: usize) -> &BorrowedValue<'a> {
        &self.cells[row_idx * self.schema.fields.len() + col_idx]
    }

    /// Iterates over all rows as slices of [`BorrowedValue`].
    #[inline]
    pub fn rows(&self) -> std::slice::ChunksExact<'_, BorrowedValue<'a>> {
        let cols = self.schema.fields.len().max(1);
        self.cells.chunks_exact(cols)
    }
}

/// Zero-copy parsed document returned by [`crate::parse_borrowed`].
#[derive(Debug, Clone, PartialEq)]
pub struct BorrowedDocument<'a> {
    /// All parsed schemas (both inline compact and legacy `@schema`).
    pub schemas: Vec<Schema>,
    /// All parsed data blocks with zero-copy borrowed strings.
    pub blocks: Vec<BorrowedDataBlock<'a>>,
}

/// Owned dynamic value (backward-compatible with AXON Rust v1.0).
#[derive(Debug, Clone, PartialEq)]
pub enum AxonValue {
    Null,
    String(String),
    Integer(i64),
    Float(f64),
    Decimal(AxonDecimal),
    Boolean(bool),
    Timestamp(String),
}

/// Owned dynamic data block (backward-compatible with AXON Rust v1.0).
#[derive(Debug, Clone)]
pub struct DataBlock {
    pub schema_name: String,
    pub count: usize,
    pub rows: Vec<HashMap<String, AxonValue>>,
}

/// Owned parse result (backward-compatible with AXON Rust v1.0).
#[derive(Debug, Clone)]
pub struct ParseResult {
    pub schemas: Vec<Schema>,
    pub data_blocks: Vec<DataBlock>,
}

/// Configuration options for AXON v1.0 and AXON v2.0 serialization and parsing.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct AxonOptions {
    /// Field delimiter (`Pipe` by default for v1, `Comma` for `CompactLlm`).
    pub delimiter: Delimiter,
    /// Strict validation of row counts, column counts, non-null fields, UTF-8, and numeric tokens.
    pub strict: bool,
    /// AXON v2: auto-infer header column defaults (`col:T=val`).
    pub auto_column_defaults: bool,
    /// AXON v2: emit `^` repeat-previous-row markers when shorter.
    pub enable_repeat_marker: bool,
    /// AXON v2: encode monotonic integer columns with `I+` deltas.
    pub enable_delta_integers: bool,
    /// AXON v2: encode timestamps with `@yyMMdd` base date and `T+` deltas across all timestamp columns.
    pub enable_multi_column_timestamps: bool,
    /// AXON v2: omit `:S` on string columns in headers.
    pub omit_default_string_type: bool,
    /// AXON v2: trim trailing default cells from row ends.
    pub omit_trailing_defaults: bool,
    /// AXON v2: build inline header string dictionaries (`col[v0,v1,...]`) for low-cardinality columns.
    pub enable_column_dictionaries: bool,
}

impl Default for AxonOptions {
    fn default() -> Self {
        Self::v1_default()
    }
}

impl AxonOptions {
    /// Standard AXON v1.0 compact options (`|` delimiter, non-strict).
    pub const fn v1_default() -> Self {
        Self {
            delimiter: Delimiter::Pipe,
            strict: false,
            auto_column_defaults: false,
            enable_repeat_marker: false,
            enable_delta_integers: false,
            enable_multi_column_timestamps: false,
            omit_default_string_type: false,
            omit_trailing_defaults: false,
            enable_column_dictionaries: false,
        }
    }

    /// Strict AXON v1.0 options.
    pub const fn strict() -> Self {
        let mut opts = Self::v1_default();
        opts.strict = true;
        opts
    }

    /// Preset tuned for minimum real LLM BPE tokens (`o200k_base` / `cl100k_base`),
    /// matching C# `AxonSerializerOptions.CompactLlm` 100% losslessly.
    pub const fn compact_llm() -> Self {
        Self {
            delimiter: Delimiter::Comma,
            strict: false,
            auto_column_defaults: true,
            enable_repeat_marker: true,
            enable_delta_integers: true,
            enable_multi_column_timestamps: true,
            omit_default_string_type: true,
            omit_trailing_defaults: true,
            enable_column_dictionaries: true,
        }
    }

    /// Returns `true` if any AXON v2.0 encoding feature is enabled.
    #[inline]
    pub const fn uses_v2(&self) -> bool {
        self.auto_column_defaults
            || self.enable_repeat_marker
            || self.enable_delta_integers
            || self.enable_multi_column_timestamps
            || self.omit_default_string_type
            || self.omit_trailing_defaults
            || self.enable_column_dictionaries
    }
}
