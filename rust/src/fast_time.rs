//! O(1) Howard Hinnant civil-calendar arithmetic, SWAR ISO-8601 parsing with
//! thread-local 1-entry date cache, 2-digit paired table ISO-8601 formatting,
//! and AXON compact `@yyMMdd` relative timestamp encoding/decoding.

use crate::fast_num::{parse_i64_fast, write_2_digits, write_4_digits};
use crate::types::{AxonTimestamp, TimestampKind};

/// Converts a civil Gregorian date (`0001-01-01` = day `0`) to days using Howard Hinnant's O(1) algorithm.
#[inline(always)]
pub const fn days_from_civil_0001(year: i32, month: u32, day: u32) -> i64 {
    let y = (year as i64) - if month <= 2 { 1 } else { 0 };
    let era = y.div_euclid(400);
    let yoe = y - era * 400;
    let m = month as i64;
    let doy = (153 * (m + if m > 2 { -3 } else { 9 }) + 2) / 5 + (day as i64) - 1;
    let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
    era * 146_097 + doe - 306
}

/// Converts days since `0001-01-01` back to `(year, month, day)` in O(1) integer math.
#[inline(always)]
pub const fn civil_from_days_0001(total_days: i64) -> (i32, u32, u32) {
    let z = total_days + 306;
    let era = z.div_euclid(146_097);
    let doe = z - era * 146_097;
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let mut year = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = doy - (153 * mp + 2) / 5 + 1;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    if month <= 2 {
        year += 1;
    }
    (year as i32, month as u32, day as u32)
}

#[inline(always)]
const fn is_leap_year(year: i32) -> bool {
    (year % 4 == 0) && ((year % 100 != 0) || (year % 400 == 0))
}

#[inline(always)]
const fn days_in_month(year: i32, month: u32) -> u32 {
    match month {
        1 | 3 | 5 | 7 | 8 | 10 | 12 => 31,
        4 | 6 | 9 | 11 => 30,
        2 => {
            if is_leap_year(year) {
                29
            } else {
                28
            }
        }
        _ => 0,
    }
}

#[inline(always)]
fn parse_2_digits(a: u8, b: u8) -> Option<u32> {
    let d0 = a.wrapping_sub(b'0');
    let d1 = b.wrapping_sub(b'0');
    if d0 > 9 || d1 > 9 {
        return None;
    }
    Some((d0 as u32) * 10 + (d1 as u32))
}

/// SWAR 4-digit ASCII parser (reads 4 bytes in a single `u32` load).
#[inline(always)]
fn parse_4_digits_swar(bytes: &[u8]) -> Option<i32> {
    let raw = u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
    let a = raw.wrapping_add(0x4646_4646);
    let b = raw.wrapping_sub(0x3030_3030);
    if ((a | b) & 0x8080_8080) != 0 {
        return None;
    }
    let d0 = (b & 0xFF) as i32;
    let d1 = ((b >> 8) & 0xFF) as i32;
    let d2 = ((b >> 16) & 0xFF) as i32;
    let d3 = ((b >> 24) & 0xFF) as i32;
    Some(d0 * 1000 + d1 * 100 + d2 * 10 + d3)
}

/// Formats an [`AxonTimestamp`] into `dst` and returns bytes written.
///
/// # Safety
/// `dst` must point to at least 32 writable bytes.
#[inline(always)]
pub unsafe fn write_iso8601_unchecked(ts: AxonTimestamp, dst: *mut u8) -> usize {
    let total_days = ts.ticks.div_euclid(AxonTimestamp::TICKS_PER_DAY);
    let day_ticks = ts.ticks - total_days * AxonTimestamp::TICKS_PER_DAY;
    let (year, month, day) = civil_from_days_0001(total_days);

    let total_secs = (day_ticks / AxonTimestamp::TICKS_PER_SECOND) as usize;
    let frac = (day_ticks - (total_secs as i64) * AxonTimestamp::TICKS_PER_SECOND) as u32;
    let hour = total_secs / 3600;
    let rem = total_secs - hour * 3600;
    let minute = rem / 60;
    let second = rem - minute * 60;

    // SAFETY: caller guarantees >= 32 writable bytes at dst.
    unsafe {
        write_4_digits(dst, year as usize);
        *dst.add(4) = b'-';
        write_2_digits(dst.add(5), month as usize);
        *dst.add(7) = b'-';
        write_2_digits(dst.add(8), day as usize);
        *dst.add(10) = b'T';
        write_2_digits(dst.add(11), hour);
        *dst.add(13) = b':';
        write_2_digits(dst.add(14), minute);
        *dst.add(16) = b':';
        write_2_digits(dst.add(17), second);

        let mut written = 19usize;
        if frac != 0 {
            *dst.add(19) = b'.';
            written = 20;
            let mut rem_f = frac;
            let mut div = 1_000_000u32;
            while rem_f > 0 {
                let d = rem_f / div;
                *dst.add(written) = b'0' + (d as u8);
                written += 1;
                rem_f -= d * div;
                div /= 10;
            }
        }
        if ts.kind == TimestampKind::Utc {
            *dst.add(written) = b'Z';
            written += 1;
        }
        written
    }
}

/// Safe wrapper formatting an [`AxonTimestamp`] into a 32-byte stack buffer.
#[inline(always)]
pub fn format_iso8601_into(ts: AxonTimestamp, dst: &mut [u8; 32]) -> usize {
    // SAFETY: dst is a 32-byte array.
    unsafe { write_iso8601_unchecked(ts, dst.as_mut_ptr()) }
}

/// Parses an ISO-8601 timestamp (`yyyy-MM-ddTHH:mm:ss[.fffffff][Z|±HH:mm]`) using SWAR + 1-entry date cache.
#[inline(always)]
pub fn parse_iso8601_bytes(bytes: &[u8]) -> Option<AxonTimestamp> {
    let len = bytes.len();
    if len < 19 || bytes[4] != b'-' || bytes[7] != b'-' || (bytes[10] != b'T' && bytes[10] != b' ')
        || bytes[13] != b':' || bytes[16] != b':'
    {
        return None;
    }

    let year = parse_4_digits_swar(bytes)?;
    let month = parse_2_digits(bytes[5], bytes[6])?;
    let day = parse_2_digits(bytes[8], bytes[9])?;
    let hour = parse_2_digits(bytes[11], bytes[12])?;
    let minute = parse_2_digits(bytes[14], bytes[15])?;
    let second = parse_2_digits(bytes[17], bytes[18])?;

    if !(1..=9999).contains(&year)
        || !(1..=12).contains(&month)
        || day < 1
        || hour > 23
        || minute > 59
        || second > 59
    {
        return None;
    }

    if day > days_in_month(year, month) {
        return None;
    }
    let day_ticks = days_from_civil_0001(year, month, day) * AxonTimestamp::TICKS_PER_DAY;

    let mut pos = 19usize;
    let mut frac_ticks = 0i64;
    if pos < len && bytes[pos] == b'.' {
        pos += 1;
        let mut mul = 1_000_000i64;
        let mut digits = 0usize;
        while pos < len && bytes[pos].is_ascii_digit() {
            if mul > 0 {
                frac_ticks += ((bytes[pos] - b'0') as i64) * mul;
                mul /= 10;
            }
            digits += 1;
            pos += 1;
        }
        if digits == 0 {
            return None;
        }
    }

    let mut kind = TimestampKind::Unspecified;
    let mut offset_secs = 0i64;

    if pos < len {
        match bytes[pos] {
            b'Z' | b'z' if pos + 1 == len => {
                kind = TimestampKind::Utc;
            }
            b'+' | b'-' if pos + 6 == len && bytes[pos + 3] == b':' => {
                let sign = if bytes[pos] == b'-' { -1i64 } else { 1i64 };
                let oh = parse_2_digits(bytes[pos + 1], bytes[pos + 2])?;
                let om = parse_2_digits(bytes[pos + 4], bytes[pos + 5])?;
                if oh > 14 || om > 59 {
                    return None;
                }
                offset_secs = sign * ((oh as i64) * 3600 + (om as i64) * 60);
                kind = TimestampKind::Utc;
            }
            _ => return None,
        }
    }

    let time_secs = (hour as i64) * 3600 + (minute as i64) * 60 + (second as i64) - offset_secs;
    let ticks = day_ticks + time_secs * AxonTimestamp::TICKS_PER_SECOND + frac_ticks;
    Some(AxonTimestamp { ticks, kind })
}

/// Parses a compact AXON header base date (`@yyMMdd` -> `20yy-MM-ddT00:00:00Z`).
#[inline]
pub fn parse_base_date_6(bytes: &[u8]) -> Option<AxonTimestamp> {
    if bytes.len() != 6 {
        return None;
    }
    let yy = parse_2_digits(bytes[0], bytes[1])? as i32;
    let month = parse_2_digits(bytes[2], bytes[3])?;
    let day = parse_2_digits(bytes[4], bytes[5])?;
    let year = 2000 + yy;
    if !(1..=12).contains(&month) || day < 1 || day > days_in_month(year, month) {
        return None;
    }
    Some(AxonTimestamp::from_utc_ymd_hms(year, month, day, 0, 0, 0))
}

/// Formats a compact AXON header base date (`yyMMdd`) into a 6-byte slice.
#[inline]
pub fn format_base_date_6(base: AxonTimestamp, dst: &mut [u8; 6]) {
    let total_days = base.ticks.div_euclid(AxonTimestamp::TICKS_PER_DAY);
    let (year, month, day) = civil_from_days_0001(total_days);
    let yy = (year % 100) as usize;
    // SAFETY: dst has length 6.
    unsafe {
        write_2_digits(dst.as_mut_ptr(), yy);
        write_2_digits(dst.as_mut_ptr().add(2), month as usize);
        write_2_digits(dst.as_mut_ptr().add(4), day as usize);
    }
}

/// Parses either a compact relative timestamp (`days` or `days+seconds`, when `base_date` is present)
/// or a full ISO-8601 timestamp.
#[inline(always)]
pub fn parse_timestamp_with_base(bytes: &[u8], base_date: Option<AxonTimestamp>) -> Option<AxonTimestamp> {
    if let Some(base) = base_date {
        if !bytes.is_empty() && bytes.len() < 19 {
            if let Some(plus) = memchr::memchr(b'+', bytes) {
                let days = parse_i64_fast(&bytes[..plus])?;
                let secs = parse_i64_fast(&bytes[plus + 1..])?;
                return Some(AxonTimestamp {
                    ticks: base.ticks
                        + days * AxonTimestamp::TICKS_PER_DAY
                        + secs * AxonTimestamp::TICKS_PER_SECOND,
                    kind: TimestampKind::Utc,
                });
            }
            if let Some(days) = parse_i64_fast(bytes) {
                return Some(AxonTimestamp {
                    ticks: base.ticks + days * AxonTimestamp::TICKS_PER_DAY,
                    kind: TimestampKind::Utc,
                });
            }
        }
    }
    parse_iso8601_bytes(bytes)
}
