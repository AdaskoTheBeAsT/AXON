//! High-throughput pre-reserved AXON UTF-8 byte writer with const-generic delimiter specialization
//! and fused single-pass SIMD string escaping checks.

use crate::fast_num::{
    encode_base64_into, write_f32, write_f64, write_i32_unchecked, write_i64_unchecked,
    write_u64_unchecked,
};
use crate::fast_time::{format_base_date_6, write_iso8601_unchecked};
use crate::simd::try_write_clean_str_simd;
use crate::types::{AxonDecimal, AxonTimestamp, Delimiter};

/// High-performance byte writer targeting a caller-owned or internal `Vec<u8>`.
///
/// Supports buffer reuse (`AxonWriter::new(&mut buf)`) for zero-allocation steady-state serialization.
pub struct AxonWriter<'a> {
    buf: &'a mut Vec<u8>,
}

impl<'a> AxonWriter<'a> {
    /// Wraps an existing `Vec<u8>` buffer (appending to any existing contents).
    #[inline(always)]
    pub fn new(buf: &'a mut Vec<u8>) -> Self {
        Self { buf }
    }

    /// Ensures at least `additional` bytes of spare capacity are available.
    #[inline(always)]
    pub fn reserve(&mut self, additional: usize) {
        self.buf.reserve(additional);
    }

    /// Returns the current byte length of the underlying buffer.
    #[inline(always)]
    pub fn len(&self) -> usize {
        self.buf.len()
    }

    /// Returns `true` if the underlying buffer is empty.
    #[inline(always)]
    pub fn is_empty(&self) -> bool {
        self.buf.is_empty()
    }

    /// Returns a slice of the bytes written so far.
    #[inline(always)]
    pub fn as_bytes(&self) -> &[u8] {
        self.buf.as_slice()
    }

    /// Truncates the underlying buffer back to `new_len`.
    #[inline(always)]
    pub fn truncate(&mut self, new_len: usize) {
        self.buf.truncate(new_len);
    }

    /// Appends a single byte.
    #[inline(always)]
    pub fn write_byte(&mut self, b: u8) {
        self.buf.push(b);
    }

    /// Appends raw bytes without escaping.
    #[inline(always)]
    pub fn write_raw(&mut self, bytes: &[u8]) {
        self.buf.extend_from_slice(bytes);
    }

    /// Appends the AXON null sentinel (`_`).
    #[inline(always)]
    pub fn write_null(&mut self) {
        self.buf.push(b'_');
    }

    /// Writes a compact AXON v1 header: `` `Name[count<delim>](fields)\n ``.
    pub fn write_compact_header(
        &mut self,
        name: &str,
        row_count: usize,
        delim: Delimiter,
        base_date: Option<AxonTimestamp>,
        fields_suffix: &[u8],
    ) {
        self.buf.reserve(name.len() + fields_suffix.len() + 32);
        self.buf.push(b'`');
        self.buf.extend_from_slice(name.as_bytes());
        self.buf.push(b'[');
        self.write_usize(row_count);
        if delim != Delimiter::Pipe {
            self.buf.push(delim.as_byte());
        }
        if let Some(bd) = base_date {
            if delim == Delimiter::Pipe {
                self.buf.push(b',');
            }
            self.buf.push(b'@');
            let mut d6 = [0u8; 6];
            format_base_date_6(bd, &mut d6);
            self.buf.extend_from_slice(&d6);
        }
        self.buf.push(b']');
        self.buf.extend_from_slice(fields_suffix);
    }

    /// Appends a boolean (`1` or `0`).
    #[inline(always)]
    pub fn write_bool(&mut self, v: bool) {
        self.buf.push(if v { b'1' } else { b'0' });
    }

    /// Appends a signed 32-bit integer using paired 2-digit table formatting.
    #[inline(always)]
    pub fn write_i32(&mut self, v: i32) {
        self.buf.reserve(11);
        let len = self.buf.len();
        // SAFETY: reserved >= 11 bytes; write_i32_unchecked writes <= 11 bytes.
        unsafe {
            let n = write_i32_unchecked(self.buf.as_mut_ptr().add(len), v);
            self.buf.set_len(len + n);
        }
    }

    /// Appends a signed 64-bit integer using paired 2-digit table formatting.
    #[inline(always)]
    pub fn write_i64(&mut self, v: i64) {
        self.buf.reserve(20);
        let len = self.buf.len();
        // SAFETY: reserved >= 20 bytes; write_i64_unchecked writes <= 20 bytes.
        unsafe {
            let n = write_i64_unchecked(self.buf.as_mut_ptr().add(len), v);
            self.buf.set_len(len + n);
        }
    }

    /// Appends an unsigned 64-bit integer using paired 2-digit table formatting.
    #[inline(always)]
    pub fn write_u64(&mut self, v: u64) {
        self.buf.reserve(20);
        let len = self.buf.len();
        // SAFETY: reserved >= 20 bytes; write_u64_unchecked writes <= 20 bytes.
        unsafe {
            let n = write_u64_unchecked(self.buf.as_mut_ptr().add(len), v);
            self.buf.set_len(len + n);
        }
    }

    /// Appends a `usize`.
    #[inline(always)]
    pub fn write_usize(&mut self, v: usize) {
        self.write_u64(v as u64);
    }

    /// Appends a single-precision float (shortest exact IEEE-754 Ryu).
    #[inline(always)]
    pub fn write_f32(&mut self, v: f32) {
        write_f32(self.buf, v);
    }

    /// Appends a double-precision float (shortest exact IEEE-754 Ryu).
    #[inline(always)]
    pub fn write_f64(&mut self, v: f64) {
        write_f64(self.buf, v);
    }

    /// Appends an exact [`AxonDecimal`] directly into the buffer (zero intermediate copy).
    #[inline(always)]
    pub fn write_decimal(&mut self, v: AxonDecimal) {
        self.buf.reserve(40);
        let len = self.buf.len();
        // SAFETY: reserved >= 40 bytes; write_unchecked writes <= 40 bytes.
        unsafe {
            let n = v.write_unchecked(self.buf.as_mut_ptr().add(len));
            self.buf.set_len(len + n);
        }
    }

    /// Appends an ISO-8601 [`AxonTimestamp`] using 2-digit paired table formatting.
    #[inline(always)]
    pub fn write_timestamp(&mut self, ts: AxonTimestamp) {
        self.buf.reserve(32);
        let len = self.buf.len();
        // SAFETY: reserved >= 32 bytes; write_iso8601_unchecked writes <= 28 bytes.
        unsafe {
            let n = write_iso8601_unchecked(ts, self.buf.as_mut_ptr().add(len));
            self.buf.set_len(len + n);
        }
    }

    /// Appends a raw binary slice as Base64.
    #[inline(always)]
    pub fn write_bytes_base64(&mut self, bytes: &[u8]) {
        encode_base64_into(bytes, self.buf);
    }

    /// Appends a UTF-8 string with const-generic delimiter specialization and fused single-pass SIMD
    /// escape checking and copying.
    #[inline(always)]
    pub fn write_str<const DELIM: u8>(
        &mut self,
        s: &str,
        is_first_field: bool,
        is_only_field: bool,
    ) {
        let bytes = s.as_bytes();
        let len = bytes.len();
        if len == 0 {
            if is_only_field {
                self.buf.extend_from_slice(b"\"\"");
            }
            return;
        }

        let first = bytes[0];
        let last = bytes[len - 1];
        if (len == 1 && first == b'_')
            || (is_first_field && matches!(first, b'~' | b'@' | b'`'))
            || first <= b' '
            || last <= b' '
        {
            self.write_str_slow::<DELIM>(bytes, true);
            return;
        }

        if try_write_clean_str_simd::<DELIM>(self.buf, bytes) {
            return;
        }

        self.write_str_slow::<DELIM>(bytes, false);
    }

    /// Writes a v2 string cell (also quoting literal `"^"` and empty string when column has a default).
    #[inline(always)]
    pub fn write_str_v2<const DELIM: u8>(
        &mut self,
        s: &str,
        is_first_field: bool,
        is_only_field: bool,
        has_default: bool,
    ) {
        let bytes = s.as_bytes();
        if bytes.is_empty() {
            if has_default || is_only_field {
                self.buf.extend_from_slice(b"\"\"");
            }
            return;
        }
        if bytes.len() == 1 && bytes[0] == b'^' {
            self.buf.extend_from_slice(b"\"^\"");
            return;
        }
        self.write_str::<DELIM>(s, is_first_field, is_only_field);
    }

    #[cold]
    #[inline(never)]
    fn write_str_slow<const DELIM: u8>(&mut self, bytes: &[u8], quote: bool) {
        self.buf.reserve(bytes.len() * 2 + 2);
        if quote {
            self.buf.push(b'"');
        }
        for &b in bytes {
            match b {
                b'\\' => self.buf.extend_from_slice(b"\\\\"),
                b'\n' => self.buf.extend_from_slice(b"\\n"),
                b'\r' => self.buf.extend_from_slice(b"\\r"),
                b'\t' => self.buf.extend_from_slice(b"\\t"),
                b'"' => self.buf.extend_from_slice(b"\\\""),
                _ => {
                    if b == DELIM && !quote {
                        self.buf.push(b'\\');
                    }
                    self.buf.push(b);
                }
            }
        }
        if quote {
            self.buf.push(b'"');
        }
    }
}
