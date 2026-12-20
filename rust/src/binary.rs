//! AXON Binary v3 Columnar encoder and decoder — 100% wire-compatible with C# `AxonBinarySerializer` v3.
//!
//! Frame layout:
//! - `[version: u8 = 3]`
//! - `[flags: u8]` (`bits 0..1` = compression algorithm, `bit 2` = has_row_nulls, `bit 3` = aot_axon_frame)
//! - If compressed: `[uncompressed_len: VarUInt32][compressed_body...]`
//! - Columnar body:
//!   - `type_name: Utf8String`
//!   - `col_count: VarUInt32`
//!   - For each column: `[name: Utf8String][kind: u8][col_flags: u8]`
//!   - `row_count: VarUInt32`
//!   - Optional `row_null_mask` (`(row_count + 7) / 8` bytes)
//!   - For each column: `[optional col_null_mask][column payload]`
//!     - `Boolean`: bit-packed (`(present + 7) / 8` bytes)
//!     - `Int32`/`Int64`/`DateTime`: optional ZigZag + LEB128 VarInt delta encoding!

use crate::compression::{compress, decompress};
use crate::error::{AxonError, Result};
use crate::types::{AxonDecimal, AxonTimestamp, CompressionAlgorithm, TimestampKind};

/// Binary v3 format version byte.
pub const VERSION_V3: u8 = 3;
/// Compression algorithm mask (`bits 0..1`).
pub const FLAG_COMPRESSION_MASK: u8 = 0x03;
/// Row-level null bitmap present (`bit 2`).
pub const FLAG_HAS_ROW_NULLS: u8 = 1 << 2;
/// NativeAOT UTF-8 AXON frame (`bit 3`).
pub const FLAG_AOT_AXON_FRAME: u8 = 1 << 3;

/// Column flag: validity null bitmap precedes column data.
pub const COL_FLAG_HAS_NULLS: u8 = 1 << 0;
/// Column flag: ZigZag + VarInt delta encoding is active.
pub const COL_FLAG_DELTA_ENCODED: u8 = 1 << 1;
/// Column flag: all `DateTime` values share one `TimestampKind` stored in `bits 3..4`.
pub const COL_FLAG_UNIFORM_DT_KIND: u8 = 1 << 2;
/// Column flag: `DateTime` deltas are stored in whole seconds instead of 100ns ticks.
pub const COL_FLAG_WHOLE_SECOND_TICKS: u8 = 1 << 5;
/// Bit shift for uniform `TimestampKind` in `col_flags`.
pub const DT_KIND_SHIFT: u8 = 3;

/// Binary column type tags matching C# `AxonBinaryColumnar.BinaryTypeKind`.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
#[repr(u8)]
pub enum BinaryTypeKind {
    String = 1,
    Int32 = 2,
    Int64 = 3,
    Double = 4,
    Float = 5,
    Boolean = 6,
    DateTime = 7,
    Decimal = 8,
    Int16 = 9,
    Byte = 10,
    SByte = 11,
    UInt32 = 12,
    UInt64 = 13,
    UInt16 = 14,
    Char = 15,
    Guid = 16,
    DateTimeOffset = 17,
    DateOnly = 18,
    TimeOnly = 19,
    TimeSpan = 20,
    Half = 21,
}

impl BinaryTypeKind {
    /// Decodes a wire byte into [`BinaryTypeKind`].
    pub fn from_u8(b: u8) -> Result<Self> {
        match b {
            1 => Ok(Self::String),
            2 => Ok(Self::Int32),
            3 => Ok(Self::Int64),
            4 => Ok(Self::Double),
            5 => Ok(Self::Float),
            6 => Ok(Self::Boolean),
            7 => Ok(Self::DateTime),
            8 => Ok(Self::Decimal),
            9 => Ok(Self::Int16),
            10 => Ok(Self::Byte),
            11 => Ok(Self::SByte),
            12 => Ok(Self::UInt32),
            13 => Ok(Self::UInt64),
            14 => Ok(Self::UInt16),
            15 => Ok(Self::Char),
            16 => Ok(Self::Guid),
            17 => Ok(Self::DateTimeOffset),
            18 => Ok(Self::DateOnly),
            19 => Ok(Self::TimeOnly),
            20 => Ok(Self::TimeSpan),
            21 => Ok(Self::Half),
            _ => Err(AxonError::InvalidBinary(format!(
                "Unknown binary column type kind: {b}"
            ))),
        }
    }
}

/// Computes bitmap byte length for `bit_count` bits.
#[inline(always)]
pub const fn bitmask_byte_len(bit_count: usize) -> usize {
    (bit_count + 7) >> 3
}

/// Sets bit `idx` in `mask`.
#[inline(always)]
pub fn set_bit(mask: &mut [u8], idx: usize) {
    mask[idx >> 3] |= 1u8 << (idx & 7);
}

/// Reads bit `idx` from `mask`.
#[inline(always)]
pub fn get_bit(mask: &[u8], idx: usize) -> bool {
    (mask[idx >> 3] & (1u8 << (idx & 7))) != 0
}

/// Counts non-null (`0`) bits out of `total_bits` in a null bitmap.
#[inline]
pub fn count_present_bits(null_mask: &[u8], total_bits: usize) -> usize {
    let full_bytes = total_bits >> 3;
    let mut nulls = 0usize;
    for &b in &null_mask[..full_bytes] {
        nulls += b.count_ones() as usize;
    }
    let rem = total_bits & 7;
    if rem > 0 {
        let valid_mask = (1u8 << rem) - 1;
        nulls += (null_mask[full_bytes] & valid_mask).count_ones() as usize;
    }
    total_bits - nulls
}

/// ZigZag encodes a signed 64-bit integer.
#[inline(always)]
pub const fn zigzag_encode(v: i64) -> u64 {
    ((v << 1) ^ (v >> 63)) as u64
}

/// ZigZag decodes an unsigned 64-bit integer.
#[inline(always)]
pub const fn zigzag_decode(v: u64) -> i64 {
    ((v >> 1) as i64) ^ -((v & 1) as i64)
}

/// Fast binary writer targeting a `Vec<u8>`.
pub struct BinaryWriter<'a> {
    buf: &'a mut Vec<u8>,
}

impl<'a> BinaryWriter<'a> {
    /// Wraps an existing output `Vec<u8>`.
    #[inline(always)]
    pub fn new(buf: &'a mut Vec<u8>) -> Self {
        Self { buf }
    }

    #[inline(always)]
    pub fn write_u8(&mut self, v: u8) {
        self.buf.push(v);
    }

    #[inline(always)]
    pub fn write_i8(&mut self, v: i8) {
        self.buf.push(v as u8);
    }

    #[inline(always)]
    pub fn write_i16(&mut self, v: i16) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    #[inline(always)]
    pub fn write_u16(&mut self, v: u16) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    #[inline(always)]
    pub fn write_i32(&mut self, v: i32) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    #[inline(always)]
    pub fn write_u32(&mut self, v: u32) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    #[inline(always)]
    pub fn write_i64(&mut self, v: i64) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    #[inline(always)]
    pub fn write_u64(&mut self, v: u64) {
        self.buf.extend_from_slice(&v.to_le_bytes());
    }

    #[inline(always)]
    pub fn write_f32(&mut self, v: f32) {
        self.buf.extend_from_slice(&v.to_bits().to_le_bytes());
    }

    #[inline(always)]
    pub fn write_f64(&mut self, v: f64) {
        self.buf.extend_from_slice(&v.to_bits().to_le_bytes());
    }

    #[inline(always)]
    pub fn write_decimal(&mut self, v: AxonDecimal) {
        let bits = v.to_dotnet_bits();
        self.buf.reserve(16);
        for b in bits {
            self.buf.extend_from_slice(&b.to_le_bytes());
        }
    }

    #[inline(always)]
    pub fn write_var_u32(&mut self, mut v: u32) {
        self.buf.reserve(5);
        while v >= 0x80 {
            self.buf.push((v as u8) | 0x80);
            v >>= 7;
        }
        self.buf.push(v as u8);
    }

    #[inline(always)]
    pub fn write_var_u64(&mut self, mut v: u64) {
        self.buf.reserve(10);
        while v >= 0x80 {
            self.buf.push((v as u8) | 0x80);
            v >>= 7;
        }
        self.buf.push(v as u8);
    }

    #[inline(always)]
    pub fn write_zigzag_i64(&mut self, v: i64) {
        self.write_var_u64(zigzag_encode(v));
    }

    #[inline(always)]
    pub fn write_utf8_str(&mut self, s: &str) {
        let b = s.as_bytes();
        self.write_var_u32(b.len() as u32);
        self.buf.extend_from_slice(b);
    }

    #[inline(always)]
    pub fn write_bytes(&mut self, bytes: &[u8]) {
        self.buf.extend_from_slice(bytes);
    }

    /// Reserves `count` zeroed bytes and returns a mutable slice to fill bitmaps in-place.
    #[inline(always)]
    pub fn reserve_zeroed(&mut self, count: usize) -> &mut [u8] {
        let start = self.buf.len();
        self.buf.resize(start + count, 0);
        &mut self.buf[start..start + count]
    }
}

/// Zero-copy binary span reader.
pub struct BinaryReader<'a> {
    data: &'a [u8],
    pos: usize,
}

impl<'a> BinaryReader<'a> {
    /// Creates a reader over a raw byte slice.
    #[inline(always)]
    pub fn new(data: &'a [u8]) -> Self {
        Self { data, pos: 0 }
    }

    /// Returns remaining unread bytes.
    #[inline(always)]
    pub fn remaining(&self) -> &'a [u8] {
        &self.data[self.pos..]
    }

    #[inline(always)]
    fn ensure(&self, count: usize) -> Result<()> {
        if self.pos + count > self.data.len() {
            return Err(AxonError::InvalidBinary(
                "Unexpected end of AXON binary payload".to_string(),
            ));
        }
        Ok(())
    }

    #[inline(always)]
    pub fn read_u8(&mut self) -> Result<u8> {
        self.ensure(1)?;
        let b = self.data[self.pos];
        self.pos += 1;
        Ok(b)
    }

    #[inline(always)]
    pub fn read_i8(&mut self) -> Result<i8> {
        Ok(self.read_u8()? as i8)
    }

    #[inline(always)]
    pub fn read_i16(&mut self) -> Result<i16> {
        self.ensure(2)?;
        let v = i16::from_le_bytes([self.data[self.pos], self.data[self.pos + 1]]);
        self.pos += 2;
        Ok(v)
    }

    #[inline(always)]
    pub fn read_u16(&mut self) -> Result<u16> {
        self.ensure(2)?;
        let v = u16::from_le_bytes([self.data[self.pos], self.data[self.pos + 1]]);
        self.pos += 2;
        Ok(v)
    }

    #[inline(always)]
    pub fn read_i32(&mut self) -> Result<i32> {
        self.ensure(4)?;
        let s = &self.data[self.pos..self.pos + 4];
        let v = i32::from_le_bytes([s[0], s[1], s[2], s[3]]);
        self.pos += 4;
        Ok(v)
    }

    #[inline(always)]
    pub fn read_u32(&mut self) -> Result<u32> {
        self.ensure(4)?;
        let s = &self.data[self.pos..self.pos + 4];
        let v = u32::from_le_bytes([s[0], s[1], s[2], s[3]]);
        self.pos += 4;
        Ok(v)
    }

    #[inline(always)]
    pub fn read_i64(&mut self) -> Result<i64> {
        self.ensure(8)?;
        let s = &self.data[self.pos..self.pos + 8];
        let v = i64::from_le_bytes([s[0], s[1], s[2], s[3], s[4], s[5], s[6], s[7]]);
        self.pos += 8;
        Ok(v)
    }

    #[inline(always)]
    pub fn read_u64(&mut self) -> Result<u64> {
        self.ensure(8)?;
        let s = &self.data[self.pos..self.pos + 8];
        let v = u64::from_le_bytes([s[0], s[1], s[2], s[3], s[4], s[5], s[6], s[7]]);
        self.pos += 8;
        Ok(v)
    }

    #[inline(always)]
    pub fn read_f32(&mut self) -> Result<f32> {
        Ok(f32::from_bits(self.read_u32()?))
    }

    #[inline(always)]
    pub fn read_f64(&mut self) -> Result<f64> {
        Ok(f64::from_bits(self.read_u64()?))
    }

    #[inline(always)]
    pub fn read_decimal(&mut self) -> Result<AxonDecimal> {
        let b0 = self.read_i32()?;
        let b1 = self.read_i32()?;
        let b2 = self.read_i32()?;
        let b3 = self.read_i32()?;
        Ok(AxonDecimal::from_dotnet_bits([b0, b1, b2, b3]))
    }

    #[inline(always)]
    pub fn read_var_u32(&mut self) -> Result<u32> {
        // Fast 1-byte inline path (covers >99% of string lengths and small counts!)
        if self.pos < self.data.len() {
            // SAFETY: self.pos < self.data.len().
            let b0 = unsafe { *self.data.get_unchecked(self.pos) };
            if b0 < 0x80 {
                self.pos += 1;
                return Ok(b0 as u32);
            }
        }
        self.read_var_u32_slow()
    }

    #[cold]
    #[inline(never)]
    fn read_var_u32_slow(&mut self) -> Result<u32> {
        let mut result = 0u32;
        let mut shift = 0u32;
        while shift < 35 {
            let b = self.read_u8()?;
            result |= ((b & 0x7F) as u32) << shift;
            if (b & 0x80) == 0 {
                return Ok(result);
            }
            shift += 7;
        }
        Err(AxonError::InvalidBinary(
            "Malformed varuint32 in AXON binary stream".to_string(),
        ))
    }

    #[inline(always)]
    pub fn read_var_u64(&mut self) -> Result<u64> {
        let rem = self.data.len() - self.pos;
        if rem >= 2 {
            // SAFETY: rem >= 2.
            let b0 = unsafe { *self.data.get_unchecked(self.pos) };
            if b0 < 0x80 {
                self.pos += 1;
                return Ok(b0 as u64);
            }
            let b1 = unsafe { *self.data.get_unchecked(self.pos + 1) };
            if b1 < 0x80 {
                self.pos += 2;
                return Ok(((b0 & 0x7F) as u64) | ((b1 as u64) << 7));
            }
        }
        self.read_var_u64_slow()
    }

    #[inline(never)]
    fn read_var_u64_slow(&mut self) -> Result<u64> {
        let mut result = 0u64;
        let mut shift = 0u32;
        while shift < 70 {
            let b = self.read_u8()?;
            result |= ((b & 0x7F) as u64) << shift;
            if (b & 0x80) == 0 {
                return Ok(result);
            }
            shift += 7;
        }
        Err(AxonError::InvalidBinary(
            "Malformed varuint64 in AXON binary stream".to_string(),
        ))
    }

    #[inline(always)]
    pub fn read_zigzag_i64(&mut self) -> Result<i64> {
        Ok(zigzag_decode(self.read_var_u64()?))
    }

    #[inline(always)]
    pub fn read_slice(&mut self, count: usize) -> Result<&'a [u8]> {
        self.ensure(count)?;
        // SAFETY: ensure verified self.pos + count <= self.data.len().
        let s = unsafe { self.data.get_unchecked(self.pos..self.pos + count) };
        self.pos += count;
        Ok(s)
    }

    /// Reads a zero-copy borrowed UTF-8 `&'a str` with SWAR fast-path ASCII validation.
    #[inline(always)]
    pub fn read_utf8_str(&mut self) -> Result<&'a str> {
        let len = self.read_var_u32()? as usize;
        if len == 0 {
            return Ok("");
        }
        let bytes = self.read_slice(len)?;
        if is_all_ascii_fast(bytes) {
            // SAFETY: every byte < 0x80 -> guaranteed valid UTF-8!
            return Ok(unsafe { std::str::from_utf8_unchecked(bytes) });
        }
        Ok(std::str::from_utf8(bytes)?)
    }

    /// Skips an unrecognized or extra column in a Binary v3 columnar body.
    pub fn skip_column(&mut self, kind: BinaryTypeKind, live_count: usize, col_flags: u8) -> Result<()> {
        let present = if (col_flags & COL_FLAG_HAS_NULLS) != 0 {
            let mask = self.read_slice(bitmask_byte_len(live_count))?;
            count_present_bits(mask, live_count)
        } else {
            live_count
        };

        match kind {
            BinaryTypeKind::Boolean => {
                let _ = self.read_slice(bitmask_byte_len(present))?;
            }
            BinaryTypeKind::String => {
                for _ in 0..present {
                    let len = self.read_var_u32()? as usize;
                    let _ = self.read_slice(len)?;
                }
            }
            BinaryTypeKind::Int32 | BinaryTypeKind::Int64 => {
                if (col_flags & COL_FLAG_DELTA_ENCODED) != 0 {
                    for _ in 0..present {
                        let _ = self.read_var_u64()?;
                    }
                } else {
                    let elem = if kind == BinaryTypeKind::Int32 { 4 } else { 8 };
                    let _ = self.read_slice(present * elem)?;
                }
            }
            BinaryTypeKind::DateTime => {
                let uniform = (col_flags & COL_FLAG_UNIFORM_DT_KIND) != 0;
                if (col_flags & COL_FLAG_DELTA_ENCODED) != 0 {
                    for _ in 0..present {
                        let _ = self.read_var_u64()?;
                    }
                } else {
                    let _ = self.read_slice(present * 8)?;
                }
                if !uniform {
                    let _ = self.read_slice(present)?;
                }
            }
            BinaryTypeKind::Byte | BinaryTypeKind::SByte => {
                let _ = self.read_slice(present)?;
            }
            BinaryTypeKind::Int16
            | BinaryTypeKind::UInt16
            | BinaryTypeKind::Char
            | BinaryTypeKind::Half => {
                let _ = self.read_slice(present * 2)?;
            }
            BinaryTypeKind::Float | BinaryTypeKind::UInt32 | BinaryTypeKind::DateOnly => {
                let _ = self.read_slice(present * 4)?;
            }
            BinaryTypeKind::Double
            | BinaryTypeKind::UInt64
            | BinaryTypeKind::TimeOnly
            | BinaryTypeKind::TimeSpan => {
                let _ = self.read_slice(present * 8)?;
            }
            BinaryTypeKind::Decimal
            | BinaryTypeKind::Guid
            | BinaryTypeKind::DateTimeOffset => {
                let _ = self.read_slice(present * 16)?;
            }
        }
        Ok(())
    }
}

/// Wraps a raw Binary v3 body in the standard `[version=3][flags][optional varlen + compressed]` frame.
pub fn wrap_v3_frame(
    body: &[u8],
    extra_flags: u8,
    compression: CompressionAlgorithm,
    quality: i32,
) -> Result<Vec<u8>> {
    let flags = (extra_flags & !FLAG_COMPRESSION_MASK) | ((compression as u8) & FLAG_COMPRESSION_MASK);
    if compression == CompressionAlgorithm::None {
        let mut out = Vec::with_capacity(2 + body.len());
        out.push(VERSION_V3);
        out.push(flags);
        out.extend_from_slice(body);
        return Ok(out);
    }

    let compressed = compress(body, compression, quality)?;
    let mut out = Vec::with_capacity(8 + compressed.len());
    let mut w = BinaryWriter::new(&mut out);
    w.write_u8(VERSION_V3);
    w.write_u8(flags);
    w.write_var_u32(body.len() as u32);
    w.write_bytes(&compressed);
    Ok(out)
}

/// Unwraps a Binary v3 frame header, returning `(flags, body_cow)`.
pub fn unwrap_v3_frame<'a>(data: &'a [u8]) -> Result<(u8, std::borrow::Cow<'a, [u8]>)> {
    if data.len() < 2 {
        return Err(AxonError::InvalidBinary(
            "AXON binary payload too short".to_string(),
        ));
    }
    let version = data[0];
    if version != VERSION_V3 {
        return Err(AxonError::InvalidBinary(format!(
            "Unsupported AXON binary version {version} (expected 3)"
        )));
    }
    let flags = data[1];
    let alg = CompressionAlgorithm::from_bits(flags);
    if alg == CompressionAlgorithm::None {
        return Ok((flags, std::borrow::Cow::Borrowed(&data[2..])));
    }

    let mut r = BinaryReader::new(&data[2..]);
    let _uncompressed_len = r.read_var_u32()?;
    let body = decompress(r.remaining(), alg)?;
    Ok((flags, std::borrow::Cow::Owned(body)))
}

/// Helper: writes a non-null `i32` column with ZigZag + VarInt delta encoding (matching C# v3).
pub fn write_i32_col_delta(w: &mut BinaryWriter<'_>, values: impl Iterator<Item = i32>) {
    let mut prev = 0i64;
    for v in values {
        let cur = v as i64;
        w.write_zigzag_i64(cur - prev);
        prev = cur;
    }
}

/// Helper: writes a non-null `i64` column with ZigZag + VarInt delta encoding (matching C# v3).
pub fn write_i64_col_delta(w: &mut BinaryWriter<'_>, values: impl Iterator<Item = i64>) {
    let mut prev = 0i64;
    for v in values {
        w.write_zigzag_i64(v.wrapping_sub(prev));
        prev = v;
    }
}

/// Helper: inspects flags for a timestamp column (`COL_FLAG_DELTA_ENCODED | COL_FLAG_UNIFORM_DT_KIND | COL_FLAG_WHOLE_SECOND_TICKS`).
pub fn inspect_timestamp_col_flags<I>(iter: I) -> u8
where
    I: Iterator<Item = Option<AxonTimestamp>>,
{
    let mut has_nulls = false;
    let mut uniform_kind: Option<TimestampKind> = None;
    let mut uniform = true;
    let mut whole_seconds = true;

    for opt in iter {
        match opt {
            None => has_nulls = true,
            Some(ts) => {
                match uniform_kind {
                    None => uniform_kind = Some(ts.kind),
                    Some(k) if k != ts.kind => uniform = false,
                    _ => {}
                }
                if ts.ticks % AxonTimestamp::TICKS_PER_SECOND != 0 {
                    whole_seconds = false;
                }
            }
        }
    }

    let mut flags = COL_FLAG_DELTA_ENCODED;
    if has_nulls {
        flags |= COL_FLAG_HAS_NULLS;
    }
    if uniform {
        let k = uniform_kind.unwrap_or(TimestampKind::Utc) as u8; // NOSONAR - S4325: TimestampKind discriminant cast to u8 is required
        flags |= COL_FLAG_UNIFORM_DT_KIND | ((k & 0x03) << DT_KIND_SHIFT);
    }
    if whole_seconds {
        flags |= COL_FLAG_WHOLE_SECOND_TICKS;
    }
    flags
}

/// Helper: writes a timestamp column body matching C# `AxonBinaryColumnar` v3 byte-for-byte.
pub fn write_timestamp_col<I>(
    w: &mut BinaryWriter<'_>,
    iter: I,
    count: usize,
    col_flags: u8,
) where
    I: Iterator<Item = Option<AxonTimestamp>> + Clone,
{
    let has_nulls = (col_flags & COL_FLAG_HAS_NULLS) != 0;
    let whole_secs = (col_flags & COL_FLAG_WHOLE_SECOND_TICKS) != 0;
    let uniform = (col_flags & COL_FLAG_UNIFORM_DT_KIND) != 0;

    if has_nulls {
        let mask = w.reserve_zeroed(bitmask_byte_len(count));
        for (i, opt) in iter.clone().enumerate() {
            if opt.is_none() {
                set_bit(mask, i);
            }
        }
    }

    let mut prev = 0i64;
    for ts in iter.clone().flatten() {
        let unit = if whole_secs {
            ts.ticks / AxonTimestamp::TICKS_PER_SECOND
        } else {
            ts.ticks
        };
        w.write_zigzag_i64(unit.wrapping_sub(prev));
        prev = unit;
    }

    if !uniform {
        for ts in iter.flatten() {
            w.write_u8(ts.kind as u8);
        }
    }
}

/// Fast SWAR/SSE2 ASCII check (validates 8 or 16 bytes per iteration with zero branch per byte).
#[inline(always)]
fn is_all_ascii_fast(bytes: &[u8]) -> bool {
    const HI: u64 = 0x8080_8080_8080_8080;
    let len = bytes.len();
    let ptr = bytes.as_ptr();

    if len >= 8 {
        let mut i = 0usize;
        let limit = len - 8;
        while i < limit {
            // SAFETY: i + 8 <= len.
            let w = unsafe { (ptr.add(i) as *const u64).read_unaligned() };
            if (w & HI) != 0 {
                return false;
            }
            i += 8;
        }
        // Overlapping last 8 bytes — zero scalar tail!
        // SAFETY: len >= 8 -> limit + 8 == len.
        let last = unsafe { (ptr.add(limit) as *const u64).read_unaligned() };
        return (last & HI) == 0;
    }

    let mut acc = 0u8;
    let mut i = 0usize;
    while i < len {
        // SAFETY: i < len.
        acc |= unsafe { *ptr.add(i) };
        i += 1;
    }
    (acc & 0x80) == 0
}

/// Helper: reads a timestamp column directly via a zero-allocation callback matching C# `AxonBinaryColumnar` v3.
#[inline]
pub fn read_timestamp_col_into<F>(
    r: &mut BinaryReader<'_>,
    row_count: usize,
    col_flags: u8,
    mut set_row: F,
) -> Result<()>
where
    F: FnMut(usize, Option<AxonTimestamp>),
{
    let has_nulls = (col_flags & COL_FLAG_HAS_NULLS) != 0;
    let delta = (col_flags & COL_FLAG_DELTA_ENCODED) != 0;
    let uniform = (col_flags & COL_FLAG_UNIFORM_DT_KIND) != 0;
    let whole_secs = (col_flags & COL_FLAG_WHOLE_SECOND_TICKS) != 0;
    let uniform_kind = TimestampKind::from_u8((col_flags >> DT_KIND_SHIFT) & 0x03);

    let null_mask = if has_nulls {
        r.read_slice(bitmask_byte_len(row_count))?
    } else {
        &[]
    };

    if uniform {
        let mut prev = 0i64;
        for i in 0..row_count {
            if has_nulls && get_bit(null_mask, i) {
                set_row(i, None);
                continue;
            }
            let ticks = if delta {
                let step = r.read_zigzag_i64()?;
                prev = prev.wrapping_add(step);
                if whole_secs {
                    prev * AxonTimestamp::TICKS_PER_SECOND
                } else {
                    prev
                }
            } else {
                r.read_i64()?
            };
            set_row(
                i,
                Some(AxonTimestamp {
                    ticks,
                    kind: uniform_kind,
                }),
            );
        }
        return Ok(());
    }

    // Non-uniform TimestampKind (rare mixed UTC/Local/Unspecified column)
    let vals = read_timestamp_col(r, row_count, col_flags)?;
    for (i, val) in vals.into_iter().enumerate() {
        set_row(i, val);
    }
    Ok(())
}

/// Helper: reads a timestamp column into a `Vec<Option<AxonTimestamp>>` matching C# `AxonBinaryColumnar` v3.
pub fn read_timestamp_col(
    r: &mut BinaryReader<'_>,
    row_count: usize,
    col_flags: u8,
) -> Result<Vec<Option<AxonTimestamp>>> {
    let has_nulls = (col_flags & COL_FLAG_HAS_NULLS) != 0;
    let delta = (col_flags & COL_FLAG_DELTA_ENCODED) != 0;
    let uniform = (col_flags & COL_FLAG_UNIFORM_DT_KIND) != 0;
    let whole_secs = (col_flags & COL_FLAG_WHOLE_SECOND_TICKS) != 0;
    let uniform_kind = TimestampKind::from_u8((col_flags >> DT_KIND_SHIFT) & 0x03);

    let null_mask = if has_nulls {
        r.read_slice(bitmask_byte_len(row_count))?
    } else {
        &[]
    };

    let mut out = Vec::with_capacity(row_count);
    let mut prev = 0i64;
    let mut present_indices = Vec::new();
    if !uniform {
        present_indices.reserve(row_count);
    }

    for i in 0..row_count {
        if has_nulls && get_bit(null_mask, i) {
            out.push(None);
            continue;
        }
        let ticks = if delta {
            let step = r.read_zigzag_i64()?;
            prev = prev.wrapping_add(step);
            if whole_secs {
                prev * AxonTimestamp::TICKS_PER_SECOND
            } else {
                prev
            }
        } else {
            r.read_i64()?
        };
        if !uniform {
            present_indices.push(i);
        }
        out.push(Some(AxonTimestamp {
            ticks,
            kind: uniform_kind,
        }));
    }

    if !uniform {
        for idx in present_indices {
            let k = TimestampKind::from_u8(r.read_u8()?);
            if let Some(ts) = &mut out[idx] {
                ts.kind = k;
            }
        }
    }

    Ok(out)
}
