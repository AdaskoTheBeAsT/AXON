//! Hardware-accelerated SIMD bitmask row splitting and fused single-pass string validation/copying.
//!
//! Dispatches automatically at runtime to **AVX2** (32 bytes/iter) on x86_64 when supported,
//! falling back to **SSE2** (16 bytes/iter on all x86_64), **NEON** (16 bytes/iter on aarch64),
//! or portable **64-bit SWAR** (8 bytes/iter on any other architecture).

/// Result of attempting a fast unescaped SIMD split of a row line.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum FastSplitResult {
    /// Row had zero quotes (`"`) and zero backslashes (`\`).
    /// Contains the number of fields whose end offsets were written to `out_ends`.
    Clean(usize),
    /// Row contains at least one `"` or `\` (or exceeded `out_ends.len()`), requiring the stateful scanner.
    NeedsSlowPath,
}

/// Finds the byte offset of the next `\n` using SIMD-accelerated `memchr`, stripping an optional preceding `\r`.
/// Returns `(line_slice, next_offset)`.
#[inline(always)]
pub fn read_next_line(input: &[u8], pos: usize) -> (&[u8], usize) {
    let rem = &input[pos..];
    match memchr::memchr(b'\n', rem) {
        Some(nl) => {
            let line_end = if nl > 0 && rem[nl - 1] == b'\r' {
                nl - 1
            } else {
                nl
            };
            (&rem[..line_end], pos + nl + 1)
        }
        None => {
            let line_end = if !rem.is_empty() && rem[rem.len() - 1] == b'\r' {
                rem.len() - 1
            } else {
                rem.len()
            };
            (&rem[..line_end], input.len())
        }
    }
}

/// Splits an entire row into column end-offsets in a single SIMD pass when no quotes or backslashes occur.
///
/// Field `k` spans `start..out_ends[k]` where `start = if k == 0 { 0 } else { out_ends[k - 1] + 1 }`.
#[inline(always)]
pub fn split_row_simd<const DELIM: u8>(line: &[u8], out_ends: &mut [u32]) -> FastSplitResult {
    // SAFETY: out_ends is valid for writes up to out_ends.len().
    unsafe { split_row_simd_raw::<DELIM>(line, out_ends.as_mut_ptr(), out_ends.len()) }
}

/// Splits an entire row into an uninitialized `u32` buffer (avoids zeroing 256 bytes of stack per row!).
///
/// # Safety
/// `ends_ptr` must be valid for writes of up to `cap` `u32` elements.
#[inline(always)]
pub unsafe fn split_row_simd_raw<const DELIM: u8>(
    line: &[u8],
    ends_ptr: *mut u32,
    cap: usize,
) -> FastSplitResult {
    #[cfg(target_arch = "x86_64")]
    {
        if line.len() >= 32 && std::arch::is_x86_feature_detected!("avx2") {
            // SAFETY: AVX2 support verified via runtime feature detection above.
            return unsafe { split_row_avx2_raw::<DELIM>(line, ends_ptr, cap) };
        }
        if line.len() >= 16 {
            // SAFETY: SSE2 is architecturally guaranteed on all x86_64 targets.
            return unsafe { split_row_sse2_raw::<DELIM>(line, ends_ptr, cap) };
        }
    }

    #[cfg(target_arch = "aarch64")]
    {
        if line.len() >= 16 {
            // SAFETY: NEON is architecturally guaranteed on all aarch64 targets.
            return unsafe { split_row_neon_raw::<DELIM>(line, ends_ptr, cap) };
        }
    }

    // SAFETY: caller guarantees ends_ptr has cap writable elements.
    unsafe { split_row_swar_raw::<DELIM>(line, ends_ptr, cap) }
}

/// AVX2 32-byte/iter bitmask row splitter writing into an uninitialized `u32` buffer.
///
/// # Safety
/// Caller must guarantee CPU supports AVX2 and `ends_ptr` has `cap` writable `u32` slots.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
#[inline]
pub unsafe fn split_row_avx2_raw<const DELIM: u8>(
    line: &[u8],
    ends_ptr: *mut u32,
    cap: usize,
) -> FastSplitResult {
    use std::arch::x86_64::{
        __m128i, __m256i, _mm256_cmpeq_epi8, _mm256_loadu_si256, _mm256_movemask_epi8,
        _mm256_or_si256, _mm256_set1_epi8, _mm_cmpeq_epi8, _mm_loadu_si128, _mm_movemask_epi8,
        _mm_or_si128, _mm_set1_epi8,
    };

    let len = line.len();
    let ptr = line.as_ptr();

    let v_delim = _mm256_set1_epi8(DELIM as i8);
    let v_quote = _mm256_set1_epi8(b'"' as i8);
    let v_slash = _mm256_set1_epi8(b'\\' as i8);

    let mut i = 0usize;
    let mut count = 0usize;

    while i + 32 <= len {
        // SAFETY: i + 32 <= len guarantees 32 readable bytes.
        let chunk = unsafe { _mm256_loadu_si256(ptr.add(i) as *const __m256i) };
        let special = _mm256_or_si256(
            _mm256_cmpeq_epi8(chunk, v_quote),
            _mm256_cmpeq_epi8(chunk, v_slash),
        );
        if _mm256_movemask_epi8(special) != 0 {
            return FastSplitResult::NeedsSlowPath;
        }

        let mut dmask = _mm256_movemask_epi8(_mm256_cmpeq_epi8(chunk, v_delim)) as u32;
        while dmask != 0 {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            let tz = dmask.trailing_zeros() as usize;
            // SAFETY: count < cap checked immediately above.
            unsafe { *ends_ptr.add(count) = (i + tz) as u32 };
            count += 1;
            dmask &= dmask - 1;
        }

        i += 32;
    }

    // 16-byte SSE2 tail if >= 16 bytes remain
    if i + 16 <= len {
        let v16_delim = _mm_set1_epi8(DELIM as i8);
        let v16_quote = _mm_set1_epi8(b'"' as i8);
        let v16_slash = _mm_set1_epi8(b'\\' as i8);

        // SAFETY: i + 16 <= len guarantees 16 readable bytes.
        let chunk = unsafe { _mm_loadu_si128(ptr.add(i) as *const __m128i) };
        let special = _mm_or_si128(
            _mm_cmpeq_epi8(chunk, v16_quote),
            _mm_cmpeq_epi8(chunk, v16_slash),
        );
        if _mm_movemask_epi8(special) != 0 {
            return FastSplitResult::NeedsSlowPath;
        }

        let mut dmask = (_mm_movemask_epi8(_mm_cmpeq_epi8(chunk, v16_delim)) as u32) & 0xFFFF;
        while dmask != 0 {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            let tz = dmask.trailing_zeros() as usize;
            // SAFETY: count < cap checked above.
            unsafe { *ends_ptr.add(count) = (i + tz) as u32 };
            count += 1;
            dmask &= dmask - 1;
        }
        i += 16;
    }

    // Scalar tail (< 16 bytes)
    while i < len {
        // SAFETY: i < len.
        let b = unsafe { *ptr.add(i) };
        if b == b'"' || b == b'\\' {
            return FastSplitResult::NeedsSlowPath;
        }
        if b == DELIM {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            // SAFETY: count < cap.
            unsafe { *ends_ptr.add(count) = i as u32 };
            count += 1;
        }
        i += 1;
    }

    if count >= cap {
        return FastSplitResult::NeedsSlowPath;
    }
    // SAFETY: count < cap.
    unsafe { *ends_ptr.add(count) = len as u32 };
    FastSplitResult::Clean(count + 1)
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sse2")]
unsafe fn split_row_sse2_raw<const DELIM: u8>(
    line: &[u8],
    ends_ptr: *mut u32,
    cap: usize,
) -> FastSplitResult {
    use std::arch::x86_64::{
        __m128i, _mm_cmpeq_epi8, _mm_loadu_si128, _mm_movemask_epi8, _mm_or_si128, _mm_set1_epi8,
    };

    let len = line.len();
    let ptr = line.as_ptr();

    let v_delim = _mm_set1_epi8(DELIM as i8);
    let v_quote = _mm_set1_epi8(b'"' as i8);
    let v_slash = _mm_set1_epi8(b'\\' as i8);

    let mut i = 0usize;
    let mut count = 0usize;

    while i + 16 <= len {
        // SAFETY: i + 16 <= len.
        let chunk = unsafe { _mm_loadu_si128(ptr.add(i) as *const __m128i) };
        let special = _mm_or_si128(
            _mm_cmpeq_epi8(chunk, v_quote),
            _mm_cmpeq_epi8(chunk, v_slash),
        );
        if _mm_movemask_epi8(special) != 0 {
            return FastSplitResult::NeedsSlowPath;
        }

        let mut dmask = (_mm_movemask_epi8(_mm_cmpeq_epi8(chunk, v_delim)) as u32) & 0xFFFF;
        while dmask != 0 {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            let tz = dmask.trailing_zeros() as usize;
            // SAFETY: count < cap.
            unsafe { *ends_ptr.add(count) = (i + tz) as u32 };
            count += 1;
            dmask &= dmask - 1;
        }
        i += 16;
    }

    while i < len {
        // SAFETY: i < len.
        let b = unsafe { *ptr.add(i) };
        if b == b'"' || b == b'\\' {
            return FastSplitResult::NeedsSlowPath;
        }
        if b == DELIM {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            // SAFETY: count < cap.
            unsafe { *ends_ptr.add(count) = i as u32 };
            count += 1;
        }
        i += 1;
    }

    if count >= cap {
        return FastSplitResult::NeedsSlowPath;
    }
    // SAFETY: count < cap.
    unsafe { *ends_ptr.add(count) = len as u32 };
    FastSplitResult::Clean(count + 1)
}

#[cfg(target_arch = "aarch64")]
unsafe fn split_row_neon_raw<const DELIM: u8>(
    line: &[u8],
    ends_ptr: *mut u32,
    cap: usize,
) -> FastSplitResult {
    use std::arch::aarch64::{
        vaddv_u8, vandq_u8, vceqq_u8, vdupq_n_u8, vget_high_u8, vget_low_u8, vld1q_u8, vmaxvq_u8,
        vorrq_u8,
    };

    let len = line.len();
    let ptr = line.as_ptr();

    let v_delim = vdupq_n_u8(DELIM);
    let v_quote = vdupq_n_u8(b'"');
    let v_slash = vdupq_n_u8(b'\\');
    let bit_mask: [u8; 16] = [1, 2, 4, 8, 16, 32, 64, 128, 1, 2, 4, 8, 16, 32, 64, 128];
    let v_bits = unsafe { vld1q_u8(bit_mask.as_ptr()) };

    let mut i = 0usize;
    let mut count = 0usize;

    while i + 16 <= len {
        let chunk = unsafe { vld1q_u8(ptr.add(i)) };
        let special = vorrq_u8(vceqq_u8(chunk, v_quote), vceqq_u8(chunk, v_slash));
        if vmaxvq_u8(special) != 0 {
            return FastSplitResult::NeedsSlowPath;
        }

        let eq = vandq_u8(vceqq_u8(chunk, v_delim), v_bits);
        let lo = vaddv_u8(vget_low_u8(eq)) as u32;
        let hi = vaddv_u8(vget_high_u8(eq)) as u32;
        let mut dmask = lo | (hi << 8);
        while dmask != 0 {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            let tz = dmask.trailing_zeros() as usize;
            unsafe { *ends_ptr.add(count) = (i + tz) as u32 };
            count += 1;
            dmask &= dmask - 1;
        }
        i += 16;
    }

    while i < len {
        let b = unsafe { *ptr.add(i) };
        if b == b'"' || b == b'\\' {
            return FastSplitResult::NeedsSlowPath;
        }
        if b == DELIM {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            unsafe { *ends_ptr.add(count) = i as u32 };
            count += 1;
        }
        i += 1;
    }

    if count >= cap {
        return FastSplitResult::NeedsSlowPath;
    }
    unsafe { *ends_ptr.add(count) = len as u32 };
    FastSplitResult::Clean(count + 1)
}

/// Portable 64-bit SWAR row splitter (8 bytes/iter, zero SIMD dependencies).
#[inline(always)]
pub fn split_row_swar<const DELIM: u8>(line: &[u8], out_ends: &mut [u32]) -> FastSplitResult {
    // SAFETY: out_ends is valid for writes up to out_ends.len().
    unsafe { split_row_swar_raw::<DELIM>(line, out_ends.as_mut_ptr(), out_ends.len()) }
}

#[inline(always)]
unsafe fn split_row_swar_raw<const DELIM: u8>(
    line: &[u8],
    ends_ptr: *mut u32,
    cap: usize,
) -> FastSplitResult {
    const LO: u64 = 0x0101_0101_0101_0101;
    const HI: u64 = 0x8080_8080_8080_8080;

    let len = line.len();
    let ptr = line.as_ptr();

    let splat_delim = LO * (DELIM as u64);
    let splat_quote = LO * (b'"' as u64);
    let splat_slash = LO * (b'\\' as u64);

    let mut i = 0usize;
    let mut count = 0usize;

    while i + 8 <= len {
        // SAFETY: i + 8 <= len.
        let word = unsafe { (ptr.add(i) as *const u64).read_unaligned() };
        let xq = word ^ splat_quote;
        let xs = word ^ splat_slash;
        let special = (xq.wrapping_sub(LO) & !xq & HI) | (xs.wrapping_sub(LO) & !xs & HI);
        if special != 0 {
            return FastSplitResult::NeedsSlowPath;
        }

        let xd = word ^ splat_delim;
        let mut dmask = xd.wrapping_sub(LO) & !xd & HI;
        while dmask != 0 {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            #[cfg(target_endian = "little")]
            let byte_idx = (dmask.trailing_zeros() >> 3) as usize;
            #[cfg(target_endian = "big")]
            let byte_idx = (dmask.leading_zeros() >> 3) as usize;
            // SAFETY: count < cap.
            unsafe { *ends_ptr.add(count) = (i + byte_idx) as u32 };
            count += 1;
            dmask &= dmask - 1;
        }
        i += 8;
    }

    while i < len {
        // SAFETY: i < len.
        let b = unsafe { *ptr.add(i) };
        if b == b'"' || b == b'\\' {
            return FastSplitResult::NeedsSlowPath;
        }
        if b == DELIM {
            if count >= cap {
                return FastSplitResult::NeedsSlowPath;
            }
            // SAFETY: count < cap.
            unsafe { *ends_ptr.add(count) = i as u32 };
            count += 1;
        }
        i += 1;
    }

    if count >= cap {
        return FastSplitResult::NeedsSlowPath;
    }
    // SAFETY: count < cap.
    unsafe { *ends_ptr.add(count) = len as u32 };
    FastSplitResult::Clean(count + 1)
}

/// Fused single-pass SIMD string check + copy.
///
/// Checks that `src` contains no control bytes (`< 0x20`), no `DELIM`, no `"` and no `\`,
/// and writes the bytes directly into `dst` (which must have at least `src.len()` bytes spare capacity).
/// Returns `true` if `src` was clean and copied (advancing `dst.len()`), or `false` if escaping is needed
/// (leaving `dst.len()` unchanged).
#[inline(always)]
pub fn try_write_clean_str_simd<const DELIM: u8>(dst: &mut Vec<u8>, src: &[u8]) -> bool {
    let len = src.len();
    dst.reserve(len);
    let old_len = dst.len();

    #[cfg(target_arch = "x86_64")]
    {
        if len >= 32 && std::arch::is_x86_feature_detected!("avx2") {
            // SAFETY: AVX2 checked; dst has >= len spare capacity.
            if unsafe { try_copy_clean_avx2::<DELIM>(dst.as_mut_ptr().add(old_len), src) } {
                // SAFETY: all `len` bytes were initialized by `try_copy_clean_avx2`.
                unsafe { dst.set_len(old_len + len) };
                return true;
            }
            return false;
        }
        if len >= 16 {
            // SAFETY: SSE2 guaranteed on x86_64; dst has >= len spare capacity.
            if unsafe { try_copy_clean_sse2::<DELIM>(dst.as_mut_ptr().add(old_len), src) } {
                // SAFETY: all `len` bytes initialized.
                unsafe { dst.set_len(old_len + len) };
                return true;
            }
            return false;
        }
    }

    let src_ptr = src.as_ptr();
    // SAFETY: old_len + len <= dst.capacity().
    let dst_ptr = unsafe { dst.as_mut_ptr().add(old_len) };

    // Overlapping 8-byte branchless SWAR check + copy for 8..=15 byte strings
    // (names, departments, project slugs — zero per-byte loop!).
    if len >= 8 {
        #[inline(always)]
        const fn has_special_swar<const D: u8>(w: u64) -> bool {
            const LO: u64 = 0x0101_0101_0101_0101;
            const HI: u64 = 0x8080_8080_8080_8080;
            let ctrl = w.wrapping_sub(LO * 0x20) & !w & HI;
            let xd = w ^ (LO * (D as u64));
            let xq = w ^ (LO * (b'"' as u64));
            let xs = w ^ (LO * (b'\\' as u64));
            let eq = (xd.wrapping_sub(LO) & !xd)
                | (xq.wrapping_sub(LO) & !xq)
                | (xs.wrapping_sub(LO) & !xs);
            (ctrl | (eq & HI)) != 0
        }

        // SAFETY: len >= 8 -> offsets 0 and len - 8 both have 8 readable/writable bytes.
        let w0 = unsafe { (src_ptr as *const u64).read_unaligned() };
        let w1 = unsafe { (src_ptr.add(len - 8) as *const u64).read_unaligned() };
        if has_special_swar::<DELIM>(w0) || has_special_swar::<DELIM>(w1) {
            return false;
        }
        // SAFETY: dst_ptr has >= len bytes spare capacity.
        unsafe {
            (dst_ptr as *mut u64).write_unaligned(w0);
            (dst_ptr.add(len - 8) as *mut u64).write_unaligned(w1);
            dst.set_len(old_len + len);
        }
        return true;
    }

    // Ultra-short strings (< 8 bytes)
    let mut i = 0usize;
    while i < len {
        // SAFETY: i < len.
        let b = unsafe { *src_ptr.add(i) };
        if b < 0x20 || b == DELIM || b == b'"' || b == b'\\' {
            return false;
        }
        // SAFETY: i < len <= spare capacity.
        unsafe { *dst_ptr.add(i) = b };
        i += 1;
    }
    // SAFETY: all `len` bytes initialized.
    unsafe { dst.set_len(old_len + len) };
    true
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
#[inline]
unsafe fn try_copy_clean_avx2<const DELIM: u8>(dst: *mut u8, src: &[u8]) -> bool {
    use std::arch::x86_64::{
        __m256i, _mm256_cmpeq_epi8, _mm256_loadu_si256, _mm256_min_epu8, _mm256_movemask_epi8,
        _mm256_or_si256, _mm256_set1_epi8, _mm256_storeu_si256,
    };

    let len = src.len();
    let ptr = src.as_ptr();
    let v_delim = _mm256_set1_epi8(DELIM as i8);
    let v_quote = _mm256_set1_epi8(b'"' as i8);
    let v_slash = _mm256_set1_epi8(b'\\' as i8);
    // Unsigned `< 0x20` via saturating sub: `min_epu8(x, 0x1F) == x` iff `x < 0x20`
    let v_ctrl_max = _mm256_set1_epi8(0x1Fi8);

    let mut i = 0usize;
    let limit = len - 32;
    loop {
        // SAFETY: i + 32 <= len.
        let chunk = unsafe { _mm256_loadu_si256(ptr.add(i) as *const __m256i) };
        let is_ctrl = _mm256_cmpeq_epi8(_mm256_min_epu8(chunk, v_ctrl_max), chunk);
        let bad = _mm256_or_si256(
            _mm256_or_si256(
                _mm256_cmpeq_epi8(chunk, v_delim),
                _mm256_cmpeq_epi8(chunk, v_quote),
            ),
            _mm256_or_si256(_mm256_cmpeq_epi8(chunk, v_slash), is_ctrl),
        );
        if _mm256_movemask_epi8(bad) != 0 {
            return false;
        }
        // Fused store of the already-loaded register!
        // SAFETY: dst has >= len bytes available, i + 32 <= len.
        unsafe { _mm256_storeu_si256(dst.add(i) as *mut __m256i, chunk) };

        if i == limit {
            break;
        }
        i += 32;
        if i > limit {
            // Overlapping final 32-byte vector — zero scalar tail!
            i = limit;
        }
    }
    true
}

#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "sse2")]
unsafe fn try_copy_clean_sse2<const DELIM: u8>(dst: *mut u8, src: &[u8]) -> bool {
    use std::arch::x86_64::{
        __m128i, _mm_cmpeq_epi8, _mm_loadu_si128, _mm_min_epu8, _mm_movemask_epi8, _mm_or_si128,
        _mm_set1_epi8, _mm_storeu_si128,
    };

    let len = src.len();
    let ptr = src.as_ptr();
    let v_delim = _mm_set1_epi8(DELIM as i8);
    let v_quote = _mm_set1_epi8(b'"' as i8);
    let v_slash = _mm_set1_epi8(b'\\' as i8);
    let v_ctrl_max = _mm_set1_epi8(0x1Fi8);

    let mut i = 0usize;
    let limit = len - 16;
    loop {
        // SAFETY: i + 16 <= len.
        let chunk = unsafe { _mm_loadu_si128(ptr.add(i) as *const __m128i) };
        let is_ctrl = _mm_cmpeq_epi8(_mm_min_epu8(chunk, v_ctrl_max), chunk);
        let bad = _mm_or_si128(
            _mm_or_si128(
                _mm_cmpeq_epi8(chunk, v_delim),
                _mm_cmpeq_epi8(chunk, v_quote),
            ),
            _mm_or_si128(_mm_cmpeq_epi8(chunk, v_slash), is_ctrl),
        );
        if _mm_movemask_epi8(bad) != 0 {
            return false;
        }
        // SAFETY: dst has >= len bytes available, i + 16 <= len.
        unsafe { _mm_storeu_si128(dst.add(i) as *mut __m128i, chunk) };

        if i == limit {
            break;
        }
        i += 16;
        if i > limit {
            i = limit;
        }
    }
    true
}
