const MS_PER_DAY = 86_400_000;

const POW10 = [
  1, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14,
  1e15,
];

const DIGITS_2: string[] = new Array(100);
for (let i = 0; i < 100; i++) {
  DIGITS_2[i] = i < 10 ? '0' + i : String(i);
}

const DIGITS_3: string[] = new Array(1000);
for (let i = 0; i < 1000; i++) {
  DIGITS_3[i] = i < 10 ? '00' + i : i < 100 ? '0' + i : String(i);
}

/**
 * Parses a base-10 integer directly from `s[start..end)` without allocating a substring.
 */
export function parseIntRange(s: string, start: number, end: number): number {
  if (start >= end) return 0;

  let i = start;
  let neg = false;
  const first = s.charCodeAt(i);
  if (first === 45) {
    // '-'
    neg = true;
    i++;
  } else if (first === 43) {
    // '+'
    i++;
  }

  let acc = 0;
  while (i < end) {
    const d = s.charCodeAt(i) - 48;
    if (d < 0 || d > 9) {
      return Number(s.slice(start, end));
    }
    acc = acc * 10 + d;
    i++;
  }

  return neg ? -acc : acc;
}

/**
 * Parses a finite base-10 floating-point number from `s[start..end)` without substring allocation
 * on the common decimal path (`[-]digits[.digits]` up to 15 significant digits).
 */
export function parseFloatRange(s: string, start: number, end: number): number {
  const len = end - start;
  if (len <= 0) return 0;
  if (len > 16) return +s.slice(start, end);

  let i = start;
  let neg = false;
  const c0 = s.charCodeAt(i);
  if (c0 === 45) {
    neg = true;
    i++;
  } else if (c0 === 43) {
    i++;
  }

  let mantissa = 0;
  let dotPos = -1;
  let digits = 0;

  while (i < end) {
    const c = s.charCodeAt(i);
    if (c >= 48 && c <= 57) {
      mantissa = mantissa * 10 + (c - 48);
      digits++;
    } else if (c === 46 && dotPos < 0) {
      dotPos = i;
    } else {
      return +s.slice(start, end);
    }
    i++;
  }

  if (digits === 0 || digits > 15) {
    return +s.slice(start, end);
  }

  const fracLen = dotPos >= 0 ? end - dotPos - 1 : 0;
  const val = fracLen === 0 ? mantissa : mantissa / POW10[fracLen];
  return neg ? -val : val;
}

/**
 * Parses an ISO-8601 UTC timestamp (`YYYY-MM-DD[T| ]HH:mm:ss[.fff][Z]`) directly via `Date.UTC`
 * without allocating substrings. Falls back to `new Date(slice)` for exotic formats.
 */
export function parseIsoDateRange(s: string, start: number, end: number): Date {
  const len = end - start;
  if (
    len >= 10 &&
    s.charCodeAt(start + 4) === 45 &&
    s.charCodeAt(start + 7) === 45
  ) {
    const y =
      (s.charCodeAt(start) - 48) * 1000 +
      (s.charCodeAt(start + 1) - 48) * 100 +
      (s.charCodeAt(start + 2) - 48) * 10 +
      (s.charCodeAt(start + 3) - 48);
    const mo = (s.charCodeAt(start + 5) - 48) * 10 + (s.charCodeAt(start + 6) - 48);
    const da = (s.charCodeAt(start + 8) - 48) * 10 + (s.charCodeAt(start + 9) - 48);

    if (len === 10) {
      return new Date(Date.UTC(y, mo - 1, da));
    }

    const sep = s.charCodeAt(start + 10);
    if (
      len >= 19 &&
      (sep === 84 || sep === 32) &&
      s.charCodeAt(start + 13) === 58 &&
      s.charCodeAt(start + 16) === 58
    ) {
      const hh = (s.charCodeAt(start + 11) - 48) * 10 + (s.charCodeAt(start + 12) - 48);
      const mm = (s.charCodeAt(start + 14) - 48) * 10 + (s.charCodeAt(start + 15) - 48);
      const ss = (s.charCodeAt(start + 17) - 48) * 10 + (s.charCodeAt(start + 18) - 48);

      let idx = start + 19;
      let ms = 0;
      if (idx < end && s.charCodeAt(idx) === 46) {
        idx++;
        let weight = 100;
        while (idx < end) {
          const d = s.charCodeAt(idx) - 48;
          if (d < 0 || d > 9) break;
          if (weight >= 1) {
            ms += d * weight;
            weight = (weight / 10) | 0;
          }
          idx++;
        }
      }

      if (idx === end || (idx === end - 1 && s.charCodeAt(idx) === 90)) {
        return new Date(Date.UTC(y, mo - 1, da, hh, mm, ss, ms));
      }
    }
  }

  return new Date(s.slice(start, end));
}

/**
 * Parses either an ISO-8601 timestamp or a compact `@yyMMdd` relative timestamp (`days`, `days+sec`, `yyMMdd`, `yyMMddHHmmss`).
 */
export function parseTimestampRange(
  s: string,
  start: number,
  end: number,
  baseDateMs: number
): Date {
  const len = end - start;
  if (baseDateMs !== 0 || (len > 0 && len < 10)) {
    // Check relative `days` or `days+sec` when baseDateMs is valid (NaN means none)
    if (!Number.isNaN(baseDateMs)) {
      let plusIdx = -1;
      let allRel = true;
      for (let i = start; i < end; i++) {
        const c = s.charCodeAt(i);
        if (c === 43 && i > start && plusIdx < 0) {
          plusIdx = i;
        } else if (c === 45 && i === start) {
          continue;
        } else if (c < 48 || c > 57) {
          allRel = false;
          break;
        }
      }
      if (allRel) {
        if (plusIdx > 0) {
          const days = parseIntRange(s, start, plusIdx);
          const secs = parseIntRange(s, plusIdx + 1, end);
          return new Date(baseDateMs + days * MS_PER_DAY + secs * 1000);
        }
        if (len <= 5 || s.charCodeAt(start) === 45) {
          const days = parseIntRange(s, start, end);
          return new Date(baseDateMs + days * MS_PER_DAY);
        }
      }
    }

    // Compact yyMMdd or yyMMddHHmmss
    if (len === 6 || len === 12) {
      let allDigits = true;
      for (let i = start; i < end; i++) {
        const c = s.charCodeAt(i);
        if (c < 48 || c > 57) {
          allDigits = false;
          break;
        }
      }
      if (allDigits) {
        const yy = (s.charCodeAt(start) - 48) * 10 + (s.charCodeAt(start + 1) - 48);
        const mo = (s.charCodeAt(start + 2) - 48) * 10 + (s.charCodeAt(start + 3) - 48);
        const da = (s.charCodeAt(start + 4) - 48) * 10 + (s.charCodeAt(start + 5) - 48);
        const year = yy >= 70 ? 1900 + yy : 2000 + yy;
        if (len === 6) {
          return new Date(Date.UTC(year, mo - 1, da));
        }
        const hh = (s.charCodeAt(start + 6) - 48) * 10 + (s.charCodeAt(start + 7) - 48);
        const mm = (s.charCodeAt(start + 8) - 48) * 10 + (s.charCodeAt(start + 9) - 48);
        const ss = (s.charCodeAt(start + 10) - 48) * 10 + (s.charCodeAt(start + 11) - 48);
        return new Date(Date.UTC(year, mo - 1, da, hh, mm, ss));
      }
    }
  }

  return parseIsoDateRange(s, start, end);
}

/**
 * Formats a `Date` to ISO-8601 UTC (`YYYY-MM-DDTHH:mm:ss.fffZ`) using paired digit lookup tables.
 */
export function formatIsoUtcFast(d: Date): string {
  const y = d.getUTCFullYear();
  const ms = d.getUTCMilliseconds();
  if (y < 0 || y > 9999) {
    return d.toISOString();
  }
  const yHi = (y / 100) | 0;
  const yLo = y - yHi * 100;
  return (
    DIGITS_2[yHi] +
    DIGITS_2[yLo] +
    '-' +
    DIGITS_2[d.getUTCMonth() + 1] +
    '-' +
    DIGITS_2[d.getUTCDate()] +
    'T' +
    DIGITS_2[d.getUTCHours()] +
    ':' +
    DIGITS_2[d.getUTCMinutes()] +
    ':' +
    DIGITS_2[d.getUTCSeconds()] +
    '.' +
    DIGITS_3[ms] +
    'Z'
  );
}

const RE_PIPE_ESC = /[|\\\n\r\t"]/;
const RE_COMMA_ESC = /[,\\\n\r\t"]/;
const RE_TAB_ESC = /[\\\n\r\t"]/;

/**
 * Formats an AXON string field cleanly using V8 Irregexp SIMD character-class scanning.
 * Returns `s` verbatim without allocation when clean.
 */
export function formatStringFast(
  s: string,
  delimCode: number,
  isFirst: boolean,
  isOnly: boolean,
  isV2: boolean
): string {
  const len = s.length;
  if (len === 0) {
    return isOnly ? '""' : '';
  }

  const c0 = s.charCodeAt(0);
  const cLast = s.charCodeAt(len - 1);

  // Special values that must be quoted so they round-trip unambiguously
  if (
    (len === 1 && (c0 === 95 || (isV2 && c0 === 94))) || // "_" or "^"
    c0 <= 32 ||
    cLast <= 32 ||
    (isFirst && (c0 === 96 || c0 === 126 || c0 === 64)) // '`', '~', '@'
  ) {
    return quoteAndEscape(s, delimCode);
  }

  const re =
    delimCode === 124
      ? RE_PIPE_ESC
      : delimCode === 44
        ? RE_COMMA_ESC
        : RE_TAB_ESC;

  if (re.test(s)) {
    return escapeBackslash(s, delimCode, 0);
  }

  return s;
}

export function getEscapeRegex(delimCode: number): RegExp {
  return delimCode === 124
    ? RE_PIPE_ESC
    : delimCode === 44
      ? RE_COMMA_ESC
      : RE_TAB_ESC;
}

function escapeBackslash(s: string, delimCode: number, firstSpecial: number): string {
  let out = s.slice(0, firstSpecial);
  const len = s.length;
  for (let i = firstSpecial; i < len; i++) {
    const c = s.charCodeAt(i);
    if (c === 92) out += '\\\\';
    else if (c === delimCode) out += '\\' + String.fromCharCode(delimCode);
    else if (c === 10) out += '\\n';
    else if (c === 13) out += '\\r';
    else if (c === 9) out += '\\t';
    else if (c === 34) out += '\\"';
    else out += s[i];
  }
  return out;
}

function quoteAndEscape(s: string, delimCode: number): string {
  let out = '"';
  const len = s.length;
  for (let i = 0; i < len; i++) {
    const c = s.charCodeAt(i);
    if (c === 92) out += '\\\\';
    else if (c === 34) out += '\\"';
    else if (c === 10) out += '\\n';
    else if (c === 13) out += '\\r';
    else if (c === 9) out += '\\t';
    else if (c === delimCode) out += '\\' + String.fromCharCode(delimCode);
    else out += s[i];
  }
  return out + '"';
}

/**
 * Unescapes an AXON cell slice containing quotes or escape sequences.
 */
export function unescapeCell(raw: string): string {
  let out = '';
  let i = 0;
  let end = raw.length;
  if (end >= 2 && raw.charCodeAt(0) === 34 && raw.charCodeAt(end - 1) === 34) {
    i = 1;
    end--;
  }
  let segStart = i;
  while (i < end) {
    const c = raw.charCodeAt(i);
    if (c === 92 && i + 1 < end) {
      if (i > segStart) out += raw.slice(segStart, i);
      const next = raw.charCodeAt(i + 1);
      if (next === 110) out += '\n';
      else if (next === 116) out += '\t';
      else if (next === 114) out += '\r';
      else out += raw[i + 1];
      i += 2;
      segStart = i;
    } else if (c === 34) {
      if (i > segStart) out += raw.slice(segStart, i);
      i++;
      segStart = i;
    } else {
      i++;
    }
  }
  if (segStart < end) out += raw.slice(segStart, end);
  return out;
}

/**
 * Parses `@yyMMdd` into a UTC midnight `Date`.
 */
export function parseBaseDate(yyMMdd: string): Date | undefined {
  if (yyMMdd.length !== 6) return undefined;
  const yy = parseIntRange(yyMMdd, 0, 2);
  const mo = parseIntRange(yyMMdd, 2, 4);
  const da = parseIntRange(yyMMdd, 4, 6);
  const year = yy >= 70 ? 1900 + yy : 2000 + yy;
  return new Date(Date.UTC(year, mo - 1, da));
}

export function formatBaseDate(d: Date): string {
  const yy = d.getUTCFullYear() % 100;
  return (
    DIGITS_2[yy < 0 ? yy + 100 : yy] +
    DIGITS_2[d.getUTCMonth() + 1] +
    DIGITS_2[d.getUTCDate()]
  );
}
