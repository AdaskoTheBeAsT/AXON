//! Zero-copy SIMD-accelerated row field reader (`RowReader<'a, const DELIM: u8>`).
//!
//! On the fast path (no quotes or backslashes in the line), every field boundary is computed in a
//! single AVX2/SSE2/NEON/SWAR pass into a stack `[u32; 64]` array, and each cell is yielded directly
//! as a zero-copy `&'a [u8]` slice with zero allocations.

use std::borrow::Cow;
use std::mem::MaybeUninit;

use crate::error::{AxonError, Result};
use crate::simd::{FastSplitResult, split_row_simd_raw};

const MAX_FAST_COLS: usize = 64;

/// A single decoded cell from a row line, borrowing directly from input whenever unescaped.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RawCell<'a> {
    /// Decoded UTF-8 bytes of the cell (borrowed on fast path, owned only when unescaping occurred).
    pub bytes: Cow<'a, [u8]>,
    /// Whether the cell was enclosed in quotes (`"..."`).
    pub quoted: bool,
}

impl<'a> RawCell<'a> {
    /// Returns `true` if this cell represents AXON null (unquoted `_`).
    #[inline(always)]
    pub fn is_null(&self) -> bool {
        !self.quoted && self.bytes.as_ref() == b"_"
    }

    /// Converts the cell bytes to a zero-copy `Cow<'a, str>`.
    #[inline(always)]
    pub fn into_str(self) -> Result<Cow<'a, str>> {
        match self.bytes {
            Cow::Borrowed(b) => Ok(Cow::Borrowed(std::str::from_utf8(b)?)),
            Cow::Owned(v) => match String::from_utf8(v) {
                Ok(s) => Ok(Cow::Owned(s)),
                Err(e) => Err(AxonError::InvalidUtf8 {
                    valid_up_to: e.utf8_error().valid_up_to(),
                }),
            },
        }
    }

    /// Converts the cell bytes to a borrowed `&'a str` when clean, or returns an error if unescaping
    /// required allocation (use `Cow<'a, str>` or `String` on fields that may contain escapes).
    #[inline(always)]
    pub fn into_borrowed_str(self, field: &str) -> Result<&'a str> {
        match self.bytes {
            Cow::Borrowed(b) => Ok(std::str::from_utf8(b)?),
            Cow::Owned(_) => Err(AxonError::InvalidValue {
                field: field.to_string(),
                message: "Escaped string cannot be borrowed as &'a str; use Cow<'a, str> or String"
                    .to_string(),
            }),
        }
    }
}

/// High-speed const-delimiter-specialized row reader.
pub struct RowReader<'a, const DELIM: u8> {
    line: &'a [u8],
    ends: [MaybeUninit<u32>; MAX_FAST_COLS],
    fast_count: usize,
    fast_idx: usize,
    fast_start: usize,
    slow_pos: usize,
    slow_done: bool,
    is_fast: bool,
}

impl<'a, const DELIM: u8> RowReader<'a, DELIM> {
    /// Initializes a row reader and immediately executes SIMD bitmask pre-splitting
    /// into an uninitialized stack buffer (zero stack-zeroing overhead!).
    #[inline(always)]
    pub fn new(line: &'a [u8]) -> Self {
        let mut ends: [MaybeUninit<u32>; MAX_FAST_COLS] =
            [const { MaybeUninit::uninit() }; MAX_FAST_COLS];
        // SAFETY: ends.as_mut_ptr() points to MAX_FAST_COLS writable u32 slots.
        match unsafe {
            split_row_simd_raw::<DELIM>(line, ends.as_mut_ptr().cast::<u32>(), MAX_FAST_COLS)
        } {
            FastSplitResult::Clean(count) => Self {
                line,
                ends,
                fast_count: count,
                fast_idx: 0,
                fast_start: 0,
                slow_pos: 0,
                slow_done: false,
                is_fast: true,
            },
            FastSplitResult::NeedsSlowPath => Self {
                line,
                ends,
                fast_count: 0,
                fast_idx: 0,
                fast_start: 0,
                slow_pos: 0,
                slow_done: false,
                is_fast: false,
            },
        }
    }

    /// Initializes a row reader directly using AVX2 (no per-row CPUID check or `vzeroupper` boundary).
    ///
    /// # Safety
    /// Caller must run inside an AVX2-enabled CPU context (`#[target_feature(enable = "avx2")]`).
    #[cfg(target_arch = "x86_64")]
    #[target_feature(enable = "avx2")]
    #[inline]
    pub unsafe fn new_avx2(line: &'a [u8]) -> Self {
        let mut ends: [MaybeUninit<u32>; MAX_FAST_COLS] =
            [const { MaybeUninit::uninit() }; MAX_FAST_COLS];
        // SAFETY: AVX2 guaranteed by caller; ends has MAX_FAST_COLS writable slots.
        let res = if line.len() >= 32 {
            unsafe {
                crate::simd::split_row_avx2_raw::<DELIM>(
                    line,
                    ends.as_mut_ptr().cast::<u32>(),
                    MAX_FAST_COLS,
                )
            }
        } else {
            unsafe {
                split_row_simd_raw::<DELIM>(line, ends.as_mut_ptr().cast::<u32>(), MAX_FAST_COLS)
            }
        };
        match res {
            FastSplitResult::Clean(count) => Self {
                line,
                ends,
                fast_count: count,
                fast_idx: 0,
                fast_start: 0,
                slow_pos: 0,
                slow_done: false,
                is_fast: true,
            },
            FastSplitResult::NeedsSlowPath => Self {
                line,
                ends,
                fast_count: 0,
                fast_idx: 0,
                fast_start: 0,
                slow_pos: 0,
                slow_done: false,
                is_fast: false,
            },
        }
    }

    /// Returns `true` if the entire row took the zero-copy unescaped SIMD fast path.
    #[inline(always)]
    pub fn is_fast_path(&self) -> bool {
        self.is_fast
    }

    /// Returns the exact field count when on the SIMD fast path.
    #[inline(always)]
    pub fn fast_field_count(&self) -> Option<usize> {
        if self.is_fast {
            Some(self.fast_count)
        } else {
            None
        }
    }

    /// Direct zero-copy slice lookup by column index when [`Self::is_fast_path`] is `true`.
    #[inline(always)]
    pub fn fast_slice(&self, idx: usize) -> &'a [u8] {
        debug_assert!(self.is_fast && idx < self.fast_count);
        // SAFETY: split_row_simd_raw initialized ends[0..fast_count] with valid monotonic offsets.
        unsafe {
            let start = if idx == 0 {
                0
            } else {
                (self.ends.get_unchecked(idx - 1).assume_init() as usize) + 1
            };
            let end = self.ends.get_unchecked(idx).assume_init() as usize;
            self.line.get_unchecked(start..end)
        }
    }

    /// Reads the next field as a [`RawCell`], zero-copy on clean fields.
    #[inline(always)]
    pub fn next_cell(&mut self, strict: bool) -> Result<Option<RawCell<'a>>> {
        if self.is_fast {
            if self.fast_idx >= self.fast_count {
                return Ok(None);
            }
            // SAFETY: fast_idx < fast_count -> slot initialized by split_row_simd_raw.
            let end = unsafe { self.ends.get_unchecked(self.fast_idx).assume_init() as usize };
            let start = self.fast_start;
            self.fast_start = end + 1;
            self.fast_idx += 1;
            // SAFETY: split_row_simd guarantees start <= end <= self.line.len().
            let slice = unsafe { self.line.get_unchecked(start..end) };
            return Ok(Some(RawCell {
                bytes: Cow::Borrowed(slice),
                quoted: false,
            }));
        }

        self.next_cell_slow(strict)
    }

    /// Counts any remaining unread fields in this row (used for strict column-count checking).
    #[inline(always)]
    pub fn remaining_count(&mut self, strict: bool) -> Result<usize> {
        if self.is_fast {
            return Ok(self.fast_count.saturating_sub(self.fast_idx));
        }
        let mut rem = 0usize;
        while self.next_cell_slow(strict)?.is_some() {
            rem += 1;
        }
        Ok(rem)
    }

    #[cold]
    #[inline(never)]
    fn next_cell_slow(&mut self, strict: bool) -> Result<Option<RawCell<'a>>> {
        if self.slow_done {
            return Ok(None);
        }

        let len = self.line.len();
        if self.slow_pos > len {
            self.slow_done = true;
            return Ok(None);
        }

        let start = self.slow_pos;
        if start == len {
            self.slow_done = true;
            // Trailing delimiter yields one empty field; completely empty line yields none.
            if len > 0 && self.line[len - 1] == DELIM {
                return Ok(Some(RawCell {
                    bytes: Cow::Borrowed(&[]),
                    quoted: false,
                }));
            }
            return Ok(None);
        }

        if self.line[start] == b'"' {
            return self.read_quoted_field(strict);
        }

        // Unquoted slow field (may contain backslash escapes)
        let mut i = start;
        let mut has_escape = false;
        while i < len {
            let b = self.line[i];
            if b == b'\\' {
                has_escape = true;
                i += 2;
                continue;
            }
            if b == DELIM {
                break;
            }
            i += 1;
        }

        let field_end = i.min(len);
        if i < len && self.line[i] == DELIM {
            self.slow_pos = i + 1;
        } else {
            self.slow_pos = len + 1;
            self.slow_done = true;
        }

        if !has_escape {
            return Ok(Some(RawCell {
                bytes: Cow::Borrowed(&self.line[start..field_end]),
                quoted: false,
            }));
        }

        let mut out = Vec::with_capacity(field_end - start);
        let mut k = start;
        while k < field_end {
            let b = self.line[k];
            if b == b'\\' {
                if k + 1 >= field_end {
                    if strict {
                        return Err(AxonError::MalformedEscaping(
                            "Trailing backslash at end of field".to_string(),
                        ));
                    }
                    out.push(b'\\');
                    break;
                }
                out.push(unescape_byte(self.line[k + 1]));
                k += 2;
            } else {
                out.push(b);
                k += 1;
            }
        }

        Ok(Some(RawCell {
            bytes: Cow::Owned(out),
            quoted: false,
        }))
    }

    fn read_quoted_field(&mut self, strict: bool) -> Result<Option<RawCell<'a>>> {
        let len = self.line.len();
        let mut i = self.slow_pos + 1; // skip opening '"'
        let content_start = i;
        let mut has_escape = false;
        let mut closed = false;
        let mut content_end = len;

        while i < len {
            let b = self.line[i];
            if b == b'\\' {
                has_escape = true;
                i += 2;
                continue;
            }
            if b == b'"' {
                // Handle doubled quotes `""` inside quoted string if followed by another `"`?
                // AXON uses `\"` escaping, so `"` closes the quoted field.
                content_end = i;
                closed = true;
                i += 1;
                break;
            }
            i += 1;
        }

        if !closed && strict {
            return Err(AxonError::MalformedEscaping(
                "Unterminated quoted string in row".to_string(),
            ));
        }

        // Advance past delimiter after closing quote
        while i < len && self.line[i] != DELIM {
            if strict && !self.line[i].is_ascii_whitespace() {
                return Err(AxonError::MalformedEscaping(
                    "Unexpected character after closing quote".to_string(),
                ));
            }
            i += 1;
        }
        if i < len && self.line[i] == DELIM {
            self.slow_pos = i + 1;
        } else {
            self.slow_pos = len + 1;
            self.slow_done = true;
        }

        if !has_escape {
            return Ok(Some(RawCell {
                bytes: Cow::Borrowed(&self.line[content_start..content_end]),
                quoted: true,
            }));
        }

        let mut out = Vec::with_capacity(content_end.saturating_sub(content_start));
        let mut k = content_start;
        while k < content_end {
            let b = self.line[k];
            if b == b'\\' {
                if k + 1 >= content_end {
                    if strict {
                        return Err(AxonError::MalformedEscaping(
                            "Trailing backslash inside quoted string".to_string(),
                        ));
                    }
                    out.push(b'\\');
                    break;
                }
                out.push(unescape_byte(self.line[k + 1]));
                k += 2;
            } else {
                out.push(b);
                k += 1;
            }
        }

        Ok(Some(RawCell {
            bytes: Cow::Owned(out),
            quoted: true,
        }))
    }
}

#[inline(always)]
pub(crate) const fn unescape_byte(b: u8) -> u8 {
    match b {
        b'n' => b'\n',
        b't' => b'\t',
        b'r' => b'\r',
        _ => b,
    }
}
