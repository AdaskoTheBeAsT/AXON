//! Ultra-fast SWAR integer parsing, 2-digit paired table integer formatting,
//! `ryu` / `fast-float2` floating-point codecs, and zero-dependency Base64.

use std::ptr;

/// 200-byte paired decimal lookup table (`"000102...99"`).
pub(crate) static DIGITS_00_TO_99: &[u8; 200] = b"\
00010203040506070809\
10111213141516171819\
20212223242526272829\
30313233343536373839\
40414243444546474849\
50515253545556575859\
60616263646566676869\
70717273747576777879\
80818283848586878889\
90919293949596979899";

#[inline(always)]
pub(crate) unsafe fn write_2_digits(dst: *mut u8, val: usize) {
    debug_assert!(val < 100);
    // SAFETY: caller guarantees >= 2 bytes at dst; val < 100 -> val * 2 + 2 <= 200.
    unsafe {
        ptr::copy_nonoverlapping(DIGITS_00_TO_99.as_ptr().add(val * 2), dst, 2);
    }
}

#[inline(always)]
pub(crate) unsafe fn write_4_digits(dst: *mut u8, val: usize) {
    debug_assert!(val < 10_000);
    let hi = val / 100;
    let lo = val - hi * 100;
    // SAFETY: caller guarantees >= 4 bytes at dst.
    unsafe {
        write_2_digits(dst, hi);
        write_2_digits(dst.add(2), lo);
    }
}

/// Formats a `u64` into `dst` and returns the number of bytes written.
///
/// # Safety
/// `dst` must point to at least 20 writable bytes.
#[inline(always)]
pub unsafe fn write_u64_unchecked(dst: *mut u8, mut v: u64) -> usize {
    if v < 10 {
        // SAFETY: caller guarantees >= 20 bytes.
        unsafe { *dst = b'0' + (v as u8) };
        return 1;
    }
    if v < 100 {
        // SAFETY: caller guarantees >= 20 bytes.
        unsafe { write_2_digits(dst, v as usize) };
        return 2;
    }
    if v < 1000 {
        let hi = (v / 100) as u8;
        let lo = (v - (hi as u64) * 100) as usize;
        // SAFETY: caller guarantees >= 20 bytes.
        unsafe {
            *dst = b'0' + hi;
            write_2_digits(dst.add(1), lo);
        }
        return 3;
    }
    if v < 10_000 {
        // SAFETY: caller guarantees >= 20 bytes.
        unsafe { write_4_digits(dst, v as usize) };
        return 4;
    }

    let mut tmp = [0u8; 20];
    let mut pos = 20usize;

    while v >= 10_000 {
        let q = v / 10_000;
        let rem = (v - q * 10_000) as usize;
        v = q;
        pos -= 4;
        // SAFETY: pos <= 16, rem < 10_000.
        unsafe { write_4_digits(tmp.as_mut_ptr().add(pos), rem) };
    }

    if v >= 100 {
        let rem = (v % 100) as usize;
        v /= 100;
        pos -= 2;
        // SAFETY: pos <= 18.
        unsafe { write_2_digits(tmp.as_mut_ptr().add(pos), rem) };
    }

    if v >= 10 {
        pos -= 2;
        // SAFETY: pos <= 18.
        unsafe { write_2_digits(tmp.as_mut_ptr().add(pos), v as usize) };
    } else {
        pos -= 1;
        tmp[pos] = b'0' + (v as u8);
    }

    let len = 20 - pos;
    // SAFETY: len <= 20 and caller guarantees >= 20 writable bytes at dst.
    unsafe { ptr::copy_nonoverlapping(tmp.as_ptr().add(pos), dst, len) };
    len
}

/// Formats an `i64` into `dst` and returns bytes written.
///
/// # Safety
/// `dst` must point to at least 20 writable bytes.
#[inline(always)]
pub unsafe fn write_i64_unchecked(dst: *mut u8, v: i64) -> usize {
    if v >= 0 {
        // SAFETY: caller guarantees >= 20 bytes.
        return unsafe { write_u64_unchecked(dst, v as u64) };
    }
    // SAFETY: caller guarantees >= 20 bytes.
    unsafe {
        *dst = b'-';
        1 + write_u64_unchecked(dst.add(1), v.unsigned_abs())
    }
}

/// Formats an `i32` into `dst` and returns bytes written.
///
/// # Safety
/// `dst` must point to at least 11 writable bytes.
#[inline(always)]
pub unsafe fn write_i32_unchecked(dst: *mut u8, v: i32) -> usize {
    if (v as u32) < 10 {
        // SAFETY: caller guarantees >= 11 bytes.
        unsafe { *dst = b'0' + (v as u8) };
        return 1;
    }
    if (v as u32) < 100 {
        // SAFETY: caller guarantees >= 11 bytes.
        unsafe { write_2_digits(dst, v as usize) };
        return 2;
    }
    if v >= 0 {
        // SAFETY: caller guarantees >= 11 bytes; max u32 is 10 digits.
        return unsafe { write_u64_unchecked(dst, v as u64) };
    }
    // SAFETY: caller guarantees >= 11 bytes; min i32 is 11 bytes.
    unsafe {
        *dst = b'-';
        1 + write_u64_unchecked(dst.add(1), (v as i64).unsigned_abs())
    }
}

/// Formats an `f64` using shortest exact IEEE-754 Dragonbox/Ryu into `Vec<u8>`.
#[inline(always)]
pub fn write_f64(dst: &mut Vec<u8>, v: f64) {
    if v.is_finite() {
        let mut buf = ryu::Buffer::new();
        let s = buf.format_finite(v);
        // Strip trailing ".0" on whole numbers for cleaner, more compact AXON output matching C# Dragonbox!
        let bytes = s.as_bytes();
        if bytes.len() >= 3 && bytes[bytes.len() - 2] == b'.' && bytes[bytes.len() - 1] == b'0' {
            dst.extend_from_slice(&bytes[..bytes.len() - 2]);
        } else {
            dst.extend_from_slice(bytes);
        }
    } else if v.is_nan() {
        dst.extend_from_slice(b"NaN");
    } else if v.is_sign_positive() {
        dst.extend_from_slice(b"Infinity");
    } else {
        dst.extend_from_slice(b"-Infinity");
    }
}

/// Formats an `f32` using shortest exact IEEE-754 Dragonbox/Ryu into `Vec<u8>`.
#[inline(always)]
pub fn write_f32(dst: &mut Vec<u8>, v: f32) {
    if v.is_finite() {
        let mut buf = ryu::Buffer::new();
        let s = buf.format_finite(v);
        let bytes = s.as_bytes();
        if bytes.len() >= 3 && bytes[bytes.len() - 2] == b'.' && bytes[bytes.len() - 1] == b'0' {
            dst.extend_from_slice(&bytes[..bytes.len() - 2]);
        } else {
            dst.extend_from_slice(bytes);
        }
    } else if v.is_nan() {
        dst.extend_from_slice(b"NaN");
    } else if v.is_sign_positive() {
        dst.extend_from_slice(b"Infinity");
    } else {
        dst.extend_from_slice(b"-Infinity");
    }
}

/// SWAR 8-byte ASCII digit chunk parser (Lemire/Mula method).
/// Returns `Some(val)` in `0..=99_999_999` if all 8 bytes are ASCII digits `'0'..='9'`.
#[inline(always)]
fn parse_8_digits_swar(ptr: *const u8) -> Option<u64> {
    // SAFETY: caller guarantees >= 8 readable bytes at `ptr`.
    let raw = unsafe { (ptr as *const u64).read_unaligned() }.to_le();
    let a = raw.wrapping_add(0x4646_4646_4646_4646);
    let b = raw.wrapping_sub(0x3030_3030_3030_3030);
    if ((a | b) & 0x8080_8080_8080_8080) != 0 {
        return None;
    }
    Some(swar_merge_8_digits(b))
}

#[inline(always)]
fn swar_merge_8_digits(val: u64) -> u64 {
    // Lemire/Mula little-endian 8-digit SWAR merge:
    // Byte 0 is most-significant digit, byte 7 is least-significant digit.
    let v1 = (val & 0x0F0F_0F0F_0F0F_0F0F).wrapping_mul(2561) >> 8;
    let v2 = (v1 & 0x00FF_00FF_00FF_00FF).wrapping_mul(6_553_601) >> 16;
    (v2 & 0x0000_FFFF_0000_FFFF).wrapping_mul(42_949_672_960_001) >> 32
}

/// Ultra-fast unsigned 64-bit ASCII decimal parser using SWAR 8-byte chunks.
#[inline(always)]
pub fn parse_u64_fast(bytes: &[u8]) -> Option<u64> {
    let len = bytes.len();
    if len == 0 || len > 20 {
        return None;
    }
    let ptr = bytes.as_ptr();

    // Fast path for 1..=8 digits (covers >95% of real-world IDs, counts, ages, years)
    if len <= 8 {
        let mut acc = 0u64;
        let mut i = 0usize;
        while i < len {
            // SAFETY: i < len.
            let d = unsafe { *ptr.add(i) }.wrapping_sub(b'0');
            if d > 9 {
                return None;
            }
            acc = acc * 10 + (d as u64);
            i += 1;
        }
        return Some(acc);
    }

    // 9..=20 digits: use SWAR 8-byte blocks!
    let (mut acc, mut i) = if len >= 16 {
        let c1 = parse_8_digits_swar(ptr)?;
        // SAFETY: len >= 16 -> ptr + 8 has 8 bytes.
        let c2 = parse_8_digits_swar(unsafe { ptr.add(8) })?;
        (c1 * 100_000_000 + c2, 16usize)
    } else {
        (parse_8_digits_swar(ptr)?, 8usize)
    };

    while i < len {
        // SAFETY: i < len.
        let d = unsafe { *ptr.add(i) }.wrapping_sub(b'0');
        if d > 9 {
            return None;
        }
        acc = acc.checked_mul(10)?.checked_add(d as u64)?;
        i += 1;
    }
    Some(acc)
}

/// Ultra-fast signed 64-bit ASCII decimal parser (supports optional leading `-` or `+`).
#[inline(always)]
pub fn parse_i64_fast(bytes: &[u8]) -> Option<i64> {
    if bytes.is_empty() {
        return None;
    }
    match bytes[0] {
        b'-' => {
            let mag = parse_u64_fast(&bytes[1..])?;
            if mag <= (i64::MAX as u64) {
                Some(-(mag as i64))
            } else if mag == (i64::MIN as u64) {
                Some(i64::MIN)
            } else {
                None
            }
        }
        b'+' => {
            let mag = parse_u64_fast(&bytes[1..])?;
            i64::try_from(mag).ok()
        }
        _ => {
            let mag = parse_u64_fast(bytes)?;
            i64::try_from(mag).ok()
        }
    }
}

/// Ultra-fast signed 32-bit ASCII decimal parser.
#[inline(always)]
pub fn parse_i32_fast(bytes: &[u8]) -> Option<i32> {
    let v = parse_i64_fast(bytes)?;
    i32::try_from(v).ok()
}

/// Ultra-fast unsigned 32-bit ASCII decimal parser.
#[inline(always)]
pub fn parse_u32_fast(bytes: &[u8]) -> Option<u32> {
    let v = parse_u64_fast(bytes)?;
    u32::try_from(v).ok()
}

/// Ultra-fast Eisel-Lemire `f64` parser via `fast-float2` (handles `NaN`, `Infinity`, `-Infinity`, and `.5`).
#[inline(always)]
pub fn parse_f64_fast(bytes: &[u8]) -> Option<f64> {
    if let Ok(v) = fast_float2::parse::<f64, _>(bytes) {
        return Some(v);
    }
    match bytes {
        b"NaN" | b"nan" => Some(f64::NAN),
        b"Infinity" | b"inf" | b"+Infinity" => Some(f64::INFINITY),
        b"-Infinity" | b"-inf" => Some(f64::NEG_INFINITY),
        _ => None,
    }
}

/// Ultra-fast Eisel-Lemire `f32` parser via `fast-float2`.
#[inline(always)]
pub fn parse_f32_fast(bytes: &[u8]) -> Option<f32> {
    if let Ok(v) = fast_float2::parse::<f32, _>(bytes) {
        return Some(v);
    }
    match bytes {
        b"NaN" | b"nan" => Some(f32::NAN),
        b"Infinity" | b"inf" | b"+Infinity" => Some(f32::INFINITY),
        b"-Infinity" | b"-inf" => Some(f32::NEG_INFINITY),
        _ => None,
    }
}

/// Parses an AXON boolean (`1`, `0`, `true`, `false`).
#[inline(always)]
pub fn parse_bool_fast(bytes: &[u8]) -> Option<bool> {
    match bytes {
        b"1" => Some(true),
        b"0" => Some(false),
        b"true" | b"TRUE" | b"True" => Some(true),
        b"false" | b"FALSE" | b"False" => Some(false),
        _ => None,
    }
}

const B64_ENC: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

/// Encodes `src` as standard RFC 4648 Base64 directly into `dst`.
pub fn encode_base64_into(src: &[u8], dst: &mut Vec<u8>) {
    if src.is_empty() {
        return;
    }
    let out_len = src.len().div_ceil(3) * 4;
    dst.reserve(out_len);
    let mut chunks = src.chunks_exact(3);
    for c in &mut chunks {
        let n = ((c[0] as u32) << 16) | ((c[1] as u32) << 8) | (c[2] as u32);
        dst.push(B64_ENC[((n >> 18) & 0x3F) as usize]);
        dst.push(B64_ENC[((n >> 12) & 0x3F) as usize]);
        dst.push(B64_ENC[((n >> 6) & 0x3F) as usize]);
        dst.push(B64_ENC[(n & 0x3F) as usize]);
    }
    let rem = chunks.remainder();
    match rem.len() {
        1 => {
            let n = (rem[0] as u32) << 16;
            dst.push(B64_ENC[((n >> 18) & 0x3F) as usize]);
            dst.push(B64_ENC[((n >> 12) & 0x3F) as usize]);
            dst.push(b'=');
            dst.push(b'=');
        }
        2 => {
            let n = ((rem[0] as u32) << 16) | ((rem[1] as u32) << 8);
            dst.push(B64_ENC[((n >> 18) & 0x3F) as usize]);
            dst.push(B64_ENC[((n >> 12) & 0x3F) as usize]);
            dst.push(B64_ENC[((n >> 6) & 0x3F) as usize]);
            dst.push(b'=');
        }
        _ => {}
    }
}

const fn build_b64_dec_table() -> [u8; 256] {
    let mut t = [0xFFu8; 256];
    let mut i = 0usize;
    while i < 64 {
        t[B64_ENC[i] as usize] = i as u8;
        i += 1;
    }
    t
}

static B64_DEC: [u8; 256] = build_b64_dec_table();

/// Decodes standard Base64 bytes into a `Vec<u8>`.
pub fn decode_base64(src: &[u8]) -> Option<Vec<u8>> {
    if src.is_empty() {
        return Some(Vec::new());
    }
    if src.len() % 4 != 0 {
        return None;
    }
    let pad = if src.ends_with(b"==") {
        2
    } else if src.ends_with(b"=") {
        1
    } else {
        0
    };
    let mut out = Vec::with_capacity((src.len() / 4) * 3 - pad);
    let full_groups = if pad > 0 { src.len() - 4 } else { src.len() };
    let mut i = 0usize;
    while i < full_groups {
        let a = B64_DEC[src[i] as usize];
        let b = B64_DEC[src[i + 1] as usize];
        let c = B64_DEC[src[i + 2] as usize];
        let d = B64_DEC[src[i + 3] as usize];
        if (a | b | c | d) & 0x80 != 0 {
            return None;
        }
        let n = ((a as u32) << 18) | ((b as u32) << 12) | ((c as u32) << 6) | (d as u32);
        out.push((n >> 16) as u8);
        out.push((n >> 8) as u8);
        out.push(n as u8);
        i += 4;
    }
    if pad == 1 {
        let a = B64_DEC[src[i] as usize];
        let b = B64_DEC[src[i + 1] as usize];
        let c = B64_DEC[src[i + 2] as usize];
        if (a | b | c) & 0x80 != 0 {
            return None;
        }
        let n = ((a as u32) << 18) | ((b as u32) << 12) | ((c as u32) << 6);
        out.push((n >> 16) as u8);
        out.push((n >> 8) as u8);
    } else if pad == 2 {
        let a = B64_DEC[src[i] as usize];
        let b = B64_DEC[src[i + 1] as usize];
        if (a | b) & 0x80 != 0 {
            return None;
        }
        let n = ((a as u32) << 18) | ((b as u32) << 12);
        out.push((n >> 16) as u8);
    }
    Some(out)
}
