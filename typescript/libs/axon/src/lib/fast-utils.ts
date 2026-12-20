const MS_PER_DAY = 86_400_000;

/** Returns the UTF-16 code unit at `index` for hot-path ASCII byte scanning. */
export function charCode(s: string, index: number): number {
  return s.charCodeAt(index); // NOSONAR - S7758: intentional UTF-16 code-unit scan for ASCII delimiters/digits
}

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
  if (i < 10) DIGITS_3[i] = '00' + i;
  else if (i < 100) DIGITS_3[i] = '0' + i;
  else DIGITS_3[i] = String(i);
}

/**
 * Parses a base-10 integer directly from `s[start..end)` without allocating a substring.
 */
export function parseIntRange(s: string, start: number, end: number): number {
  if (start >= end) return 0;

  let i = start;
  let neg = false;
  const first = charCode(s, i);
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
    const d = charCode(s, i) - 48;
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
  const c0 = charCode(s, i);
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
    const c = charCode(s, i);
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
export function parseIsoDateRange(s: string, start: number, end: number): Date { // NOSONAR - S3776: hot-path zero-alloc ISO-8601 parser
  const len = end - start;
  if (
    len >= 10 &&
    charCode(s, start + 4) === 45 &&
    charCode(s, start + 7) === 45
  ) {
    const y =
      (charCode(s, start) - 48) * 1000 +
      (charCode(s, start + 1) - 48) * 100 +
      (charCode(s, start + 2) - 48) * 10 +
      (charCode(s, start + 3) - 48);
    const mo = (charCode(s, start + 5) - 48) * 10 + (charCode(s, start + 6) - 48);
    const da = (charCode(s, start + 8) - 48) * 10 + (charCode(s, start + 9) - 48);

    if (len === 10) {
      return new Date(Date.UTC(y, mo - 1, da));
    }

    const sep = charCode(s, start + 10);
    if (
      len >= 19 &&
      (sep === 84 || sep === 32) &&
      charCode(s, start + 13) === 58 &&
      charCode(s, start + 16) === 58
    ) {
      const hh = (charCode(s, start + 11) - 48) * 10 + (charCode(s, start + 12) - 48);
      const mm = (charCode(s, start + 14) - 48) * 10 + (charCode(s, start + 15) - 48);
      const ss = (charCode(s, start + 17) - 48) * 10 + (charCode(s, start + 18) - 48);

      let idx = start + 19;
      let ms = 0;
      if (idx < end && charCode(s, idx) === 46) {
        idx++;
        let weight = 100;
        while (idx < end) {
          const d = charCode(s, idx) - 48;
          if (d < 0 || d > 9) break;
          if (weight >= 1) {
            ms += d * weight;
            weight = Math.trunc(weight / 10);
          }
          idx++;
        }
      }

      if (idx === end || (idx === end - 1 && charCode(s, idx) === 90)) {
        return new Date(Date.UTC(y, mo - 1, da, hh, mm, ss, ms));
      }
    }
  }

  return new Date(s.slice(start, end));
}

/**
 * Parses either an ISO-8601 timestamp or a compact `@yyMMdd` relative timestamp (`days`, `days+sec`, `yyMMdd`, `yyMMddHHmmss`).
 */
export function parseTimestampRange( // NOSONAR - S3776: hot-path relative/compact timestamp parser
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
        const c = charCode(s, i);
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
        if (len <= 5 || charCode(s, start) === 45) {
          const days = parseIntRange(s, start, end);
          return new Date(baseDateMs + days * MS_PER_DAY);
        }
      }
    }

    // Compact yyMMdd or yyMMddHHmmss
    if (len === 6 || len === 12) {
      let allDigits = true;
      for (let i = start; i < end; i++) {
        const c = charCode(s, i);
        if (c < 48 || c > 57) {
          allDigits = false;
          break;
        }
      }
      if (allDigits) {
        const yy = (charCode(s, start) - 48) * 10 + (charCode(s, start + 1) - 48);
        const mo = (charCode(s, start + 2) - 48) * 10 + (charCode(s, start + 3) - 48);
        const da = (charCode(s, start + 4) - 48) * 10 + (charCode(s, start + 5) - 48);
        const year = yy >= 70 ? 1900 + yy : 2000 + yy;
        if (len === 6) {
          return new Date(Date.UTC(year, mo - 1, da));
        }
        const hh = (charCode(s, start + 6) - 48) * 10 + (charCode(s, start + 7) - 48);
        const mm = (charCode(s, start + 8) - 48) * 10 + (charCode(s, start + 9) - 48);
        const ss = (charCode(s, start + 10) - 48) * 10 + (charCode(s, start + 11) - 48);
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
  const yHi = Math.trunc(y / 100);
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

  const c0 = charCode(s, 0);
  const cLast = charCode(s, len - 1);

  // Special values that must be quoted so they round-trip unambiguously
  if (
    (len === 1 && (c0 === 95 || (isV2 && c0 === 94))) || // "_" or "^"
    c0 <= 32 ||
    cLast <= 32 ||
    (isFirst && (c0 === 96 || c0 === 126 || c0 === 64)) // '`', '~', '@'
  ) {
    return quoteAndEscape(s, delimCode);
  }

  const re = getEscapeRegex(delimCode);

  if (re.test(s)) {
    return escapeBackslash(s, delimCode, 0);
  }

  return s;
}

export function getEscapeRegex(delimCode: number): RegExp {
  if (delimCode === 124) return RE_PIPE_ESC;
  if (delimCode === 44) return RE_COMMA_ESC;
  return RE_TAB_ESC;
}

function escapeBackslash(s: string, delimCode: number, firstSpecial: number): string {
  let out = s.slice(0, firstSpecial);
  const len = s.length;
  for (let i = firstSpecial; i < len; i++) {
    const c = charCode(s, i);
    if (c === 92) out += '\\\\';
    else if (c === delimCode) out += '\\' + String.fromCodePoint(delimCode);
    else if (c === 10) out += String.raw`\n`;
    else if (c === 13) out += String.raw`\r`;
    else if (c === 9) out += String.raw`\t`;
    else if (c === 34) out += String.raw`\"`;
    else out += s[i];
  }
  return out;
}

function quoteAndEscape(s: string, delimCode: number): string {
  let out = '"';
  const len = s.length;
  for (let i = 0; i < len; i++) {
    const c = charCode(s, i);
    if (c === 92) out += '\\\\';
    else if (c === 34) out += String.raw`\"`;
    else if (c === 10) out += String.raw`\n`;
    else if (c === 13) out += String.raw`\r`;
    else if (c === 9) out += String.raw`\t`;
    else if (c === delimCode) out += '\\' + String.fromCodePoint(delimCode);
    else out += s[i];
  }
  return out + '"';
}

/**
 * Unescapes an AXON cell slice containing quotes or escape sequences.
 */
export function unescapeCell(raw: string): string { // NOSONAR - S3776: hot-path cell unescaper
  let out = '';
  let i = 0;
  let end = raw.length;
  if (end >= 2 && charCode(raw, 0) === 34 && charCode(raw, end - 1) === 34) {
    i = 1;
    end--;
  }
  let segStart = i;
  while (i < end) {
    const c = charCode(raw, i);
    if (c === 92 && i + 1 < end) {
      if (i > segStart) out += raw.slice(segStart, i);
      const next = charCode(raw, i + 1);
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
