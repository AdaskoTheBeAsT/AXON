import {
  charCode,
  parseBaseDate,
  parseFloatRange,
  parseIntRange,
  parseTimestampRange,
  unescapeCell,
} from './fast-utils.js';
import {
  AxonCellValue,
  AxonDelimiter,
  AxonParseError,
  AxonType,
  DataBlock,
  FieldDefinition,
  RowCallback,
  RowValues,
  Schema,
} from './types.js';

export interface ParsedBlockHeader {
  readonly schema: Schema;
  readonly nextPos: number;
  readonly isLegacy: boolean;
}

/**
 * Splits a header fields string on commas outside `[...]` brackets and `"..."` quotes.
 */
function splitHeaderItems(src: string): string[] { // NOSONAR - S3776: header item tokenizer
  const parts: string[] = [];
  let start = 0;
  let bracketDepth = 0;
  let inQuotes = false;
  let esc = false;

  for (let i = 0; i < src.length; i++) {
    const c = charCode(src, i);
    if (esc) {
      esc = false;
      continue;
    }
    if (c === 92) {
      esc = true;
      continue;
    }
    if (c === 34) {
      inQuotes = !inQuotes;
      continue;
    }
    if (!inQuotes) {
      if (c === 91) bracketDepth++;
      else if (c === 93 && bracketDepth > 0) bracketDepth--;
      else if (c === 44 && bracketDepth === 0) {
        parts.push(src.slice(start, i));
        start = i + 1;
      }
    }
  }
  if (start <= src.length) {
    parts.push(src.slice(start));
  }
  return parts;
}

function unescapeHeaderValue(raw: string): string {
  if (raw.length >= 2 && charCode(raw, 0) === 34 && charCode(raw, raw.length - 1) === 34) {
    return unescapeCell(raw);
  }
  if (raw.includes('\\')) {
    return unescapeCell(raw);
  }
  return raw;
}

function parseFieldDef(rawField: string, ultra: boolean, isV2: boolean): FieldDefinition | null { // NOSONAR - S3776: field definition grammar parser
  const trimmed = rawField.trim();
  if (!trimmed) return null;

  // Separate optional `=default` outside brackets/quotes
  let main = trimmed;
  let defaultValue: string | undefined;
  {
    let bDepth = 0;
    let inQ = false;
    let esc = false;
    for (let i = 0; i < trimmed.length; i++) {
      const c = charCode(trimmed, i);
      if (esc) {
        esc = false;
        continue;
      }
      if (c === 92) {
        esc = true;
        continue;
      }
      if (c === 34) {
        inQ = !inQ;
        continue;
      }
      if (!inQ) {
        if (c === 91) bDepth++;
        else if (c === 93 && bDepth > 0) bDepth--;
        else if (c === 61 && bDepth === 0) {
          main = trimmed.slice(0, i).trim();
          defaultValue = unescapeHeaderValue(trimmed.slice(i + 1).trim());
          break;
        }
      }
    }
  }

  // Separate optional inline dictionary `[v0,v1,...]`
  let dictionary: readonly string[] | undefined;
  const openBracket = main.indexOf('[');
  if (openBracket >= 0 && main.endsWith(']')) {
    const dictBody = main.slice(openBracket + 1, -1);
    dictionary = Object.freeze(splitHeaderItems(dictBody).map((v) => unescapeHeaderValue(v)));
    main = main.slice(0, openBracket).trim();
  }

  const colon = main.indexOf(':');
  if (colon > 0) {
    const fn = main.slice(0, colon).trim();
    let ts = main.slice(colon + 1).trim();
    let isNullable = false;
    let isDelta = false;
    if (ts.endsWith('?')) {
      isNullable = true;
      ts = ts.slice(0, -1);
    }
    if (ts.endsWith('+')) {
      isDelta = true;
      ts = ts.slice(0, -1);
    }
    return {
      name: fn,
      type: AxonParser.parseTypeCode(ts),
      isNullable,
      defaultValue,
      dictionary,
      isDelta: isDelta || undefined,
    };
  }

  if (ultra || isV2) {
    let fn = main;
    let isNullable = ultra;
    if (fn.endsWith('?')) {
      isNullable = true;
      fn = fn.slice(0, -1);
    }
    return {
      name: fn,
      type: AxonType.String,
      isNullable,
      defaultValue,
      dictionary,
    };
  }

  return null;
}

export function findLineEnd(input: string, pos: number): number {
  const nl = input.indexOf('\n', pos);
  return nl < 0 ? input.length : nl;
}

export function trimLineEnd(input: string, start: number, lineEnd: number): number {
  let e = lineEnd;
  while (e > start) {
    const c = charCode(input, e - 1);
    if (c === 13 || c === 32 || c === 9) e--;
    else break;
  }
  return e;
}

export function trimLineStart(input: string, pos: number, lineEnd: number): number {
  let s = pos;
  while (s < lineEnd) {
    const c = charCode(input, s);
    if (c === 32 || c === 9 || c === 13) s++;
    else break;
  }
  return s;
}

export class AxonParser {
  static parseTypeCode(t: string): AxonType {
    switch (t.toUpperCase()) {
      case 'S':
        return AxonType.String;
      case 'I':
        return AxonType.Integer;
      case 'F':
        return AxonType.Float;
      case 'D':
        return AxonType.Decimal;
      case 'B':
        return AxonType.Boolean;
      case 'T':
        return AxonType.Timestamp;
      default:
        throw new AxonParseError(`Unknown type: ${t}`);
    }
  }

  static parseHeader(header: string): Schema { // NOSONAR - S3776: compact header parser
    const h = charCode(header, 0) === 96 ? header.slice(1) : header;
    const bStart = h.indexOf('[');
    if (bStart < 0) {
      throw new AxonParseError(`Bad header: ${header}`);
    }
    const name = h.slice(0, bStart).trim();
    const bEnd = h.indexOf(']', bStart + 1);
    if (bEnd < 0) {
      throw new AxonParseError(`Bad header: ${header}`);
    }

    const metaStr = h.slice(bStart + 1, bEnd);
    let delimiter: AxonDelimiter = '|';
    let version: 1 | 2 = 1;
    let baseDate: Date | undefined;
    let rowCountHint: number | undefined;

    // Match C# / Rust ParseBracketMetadata exactly:
    // 1. Optional `@yyMMdd` suffix
    let restMeta = metaStr;
    const atIdx = restMeta.indexOf('@');
    if (atIdx >= 0) {
      const dateStr = restMeta.slice(atIdx + 1).trim();
      baseDate = parseBaseDate(dateStr);
      restMeta = restMeta.slice(0, atIdx);
    }

    // 2. Optional `v2` tag with optional preceding delimiter: `[500,v2]`, `[500|v2]`, `[500\tv2]`, `[v2]`
    const trimmedForV2 = restMeta.endsWith(',') ? restMeta.slice(0, -1) : restMeta;
    if (trimmedForV2.endsWith('v2')) {
      version = 2;
      const beforeV2 = trimmedForV2.slice(0, -2);
      if (beforeV2.length > 0) {
        const lastCh = beforeV2.at(-1);
        if (lastCh === ',' || lastCh === '\t' || lastCh === '|') {
          delimiter = lastCh;
          restMeta = beforeV2.slice(0, -1);
        } else if (lastCh === ';') {
          restMeta = beforeV2.slice(0, -1);
        } else {
          restMeta = beforeV2;
        }
      } else {
        restMeta = '';
      }
    }

    // 3. Optional trailing delimiter char on count span: `[500,]`, `[500\t]`, `[500|]`
    if (restMeta.length > 0) {
      const lastCh = restMeta.at(-1);
      if (lastCh === ',' || lastCh === '\t' || lastCh === '|') {
        delimiter = lastCh;
        restMeta = restMeta.slice(0, -1);
      }
    }

    // 4. Optional integer row count
    const trimmedCount = restMeta.trim();
    if (trimmedCount.length > 0) {
      const first = charCode(trimmedCount, 0);
      if (first >= 48 && first <= 57) {
        rowCountHint = parseIntRange(trimmedCount, 0, trimmedCount.length);
      }
    }

    const rest = h.slice(bEnd + 1);
    const pStart = rest.indexOf('(');
    const cStart = rest.indexOf('{');
    const ultra = cStart >= 0 && (pStart < 0 || cStart < pStart);
    const fStart = ultra ? cStart : pStart;
    const fEnd = ultra ? rest.lastIndexOf('}') : rest.lastIndexOf(')');

    if (fStart < 0 || fEnd < 0) {
      throw new AxonParseError(`Bad header: ${header}`);
    }

    const fieldsSpan = rest.slice(fStart + 1, fEnd);
    const fieldParts = splitHeaderItems(fieldsSpan);
    const fields: FieldDefinition[] = [];

    for (const part of fieldParts) {
      const fd = parseFieldDef(part, ultra, version === 2);
      if (fd) fields.push(fd);
    }

    return new Schema(name, fields, {
      delimiter,
      version,
      baseDate,
      rowCountHint,
    });
  }

  /**
   * Scans the next block header (compact `` `Name[...] `` or legacy `@schema` + `@data`) starting at `pos`.
   */
  static scanNextBlockHeader( // NOSONAR - S3776: block header scanner
    input: string,
    startPos: number,
    legacySchemas: Map<string, Schema>
  ): ParsedBlockHeader | null {
    const len = input.length;
    let pos = startPos;

    while (pos < len) {
      const nl = findLineEnd(input, pos);
      const ls = trimLineStart(input, pos, nl);
      const le = trimLineEnd(input, ls, nl);
      pos = nl < len ? nl + 1 : len;

      if (ls >= le) continue;

      const c0 = charCode(input, ls);
      if (c0 === 96) {
        // '`' compact block
        const schema = this.parseHeader(input.slice(ls, le));
        return { schema, nextPos: pos, isLegacy: false };
      }

      if (c0 === 64) {
        // '@' legacy @schema or @data
        const line = input.slice(ls, le);
        if (line.startsWith('@schema ')) {
          const sName = line.slice(8).trim();
          const fields: FieldDefinition[] = [];
          while (pos < len) {
            const snl = findLineEnd(input, pos);
            const sls = trimLineStart(input, pos, snl);
            const sle = trimLineEnd(input, sls, snl);
            pos = snl < len ? snl + 1 : len;
            if (sls >= sle) continue;
            const sline = input.slice(sls, sle);
            if (sline === '@end') break;
            const fd = parseFieldDef(sline, false, false);
            if (fd) fields.push(fd);
          }
          legacySchemas.set(sName.toLowerCase(), new Schema(sName, fields));
        } else if (line.startsWith('@data ')) {
          const rest = line.slice(6).trim();
          const bIdx = rest.indexOf('[');
          const dName = bIdx >= 0 ? rest.slice(0, bIdx).trim() : rest;
          const schema = legacySchemas.get(dName.toLowerCase());
          if (!schema) {
            throw new AxonParseError(`Unknown schema in @data: ${dName}`);
          }
          let countHint: number | undefined;
          if (bIdx >= 0) {
            const bEnd = rest.indexOf(']', bIdx + 1);
            if (bEnd > bIdx + 1) {
              countHint = parseIntRange(rest, bIdx + 1, bEnd);
            }
          }
          const resolved =
            countHint !== undefined
              ? new Schema(schema.name, [...schema.fields], {
                  delimiter: schema.delimiter,
                  version: schema.version,
                  baseDate: schema.baseDate,
                  rowCountHint: countHint,
                })
              : schema;
          return { schema: resolved, nextPos: pos, isLegacy: true };
        }
      }
    }

    return null;
  }

  static parse(input: string): { schemas: Schema[]; dataBlocks: DataBlock[] } { // NOSONAR - S3776: hot-path document parser
    const schemas: Schema[] = [];
    const dataBlocks: DataBlock[] = [];
    const legacySchemas = new Map<string, Schema>();
    const len = input.length;
    let pos = 0;

    // Global lazy lookahead for quotes and escapes across the whole input
    let nextQuote = input.indexOf('"', 0);
    if (nextQuote < 0) nextQuote = len;
    let nextSlash = input.indexOf('\\', 0);
    if (nextSlash < 0) nextSlash = len;

    while (pos < len) {
      const hdr = this.scanNextBlockHeader(input, pos, legacySchemas);
      if (!hdr) break;

      const schema = hdr.schema;
      pos = hdr.nextPos;
      const isLegacy = hdr.isLegacy;
      const fields = schema.fields;
      const fieldCount = fields.length;
      const delim = schema.delimiter;
      const delimCode = charCode(delim, 0);
      const isV2 = schema.version === 2;
      const baseDateMs = schema.baseDate ? schema.baseDate.getTime() : Number.NaN;

      // Track previous row raw values & delta accumulators for v2
      let prevValues: RowValues | null = null;
      const hasDelta = fields.some((f) => f.isDelta);
      const deltaState = hasDelta ? createV2DeltaState(fieldCount) : null;
      const hasV2Features =
        isV2 ||
        fields.some(
          (f) => f.defaultValue !== undefined || f.dictionary !== undefined || f.isDelta
        );

      const dataBlock = new DataBlock(schema);
      let rowIndex = 0;

      while (pos < len) {
        const nl = findLineEnd(input, pos);
        let ls = pos;
        let le = nl;
        // Fast check for trailing \r
        if (le > ls && charCode(input, le - 1) === 13) le--;
        // Skip empty lines / trim leading spaces only if needed
        if (ls < le && charCode(input, ls) <= 32) {
          ls = trimLineStart(input, ls, le);
          le = trimLineEnd(input, ls, le);
        }
        pos = nl < len ? nl + 1 : len;

        if (ls >= le) continue;

        const firstCh = charCode(input, ls);
        if (firstCh === 126) break; // '~'
        if (isLegacy && firstCh === 64 && input.startsWith('@end', ls)) break;

        // Advance lazy quote/slash pointers past previous rows
        if (nextQuote < ls) {
          nextQuote = input.indexOf('"', ls);
          if (nextQuote < 0) nextQuote = len;
        }
        if (nextSlash < ls) {
          nextSlash = input.indexOf('\\', ls);
          if (nextSlash < 0) nextSlash = len;
        }

        let rowVals: RowValues;
        if (nextQuote >= le && nextSlash >= le && !hasV2Features) {
          // Ultra-fast clean unquoted v1 path: zero string allocations for I/F/D/B/T/null!
          rowVals = parseCleanRowDirect(input, ls, le, fields, delim, baseDateMs);
        } else {
          rowVals = parseGeneralRow(
            input,
            ls,
            le,
            fields,
            delimCode,
            baseDateMs,
            isV2,
            rowIndex,
            prevValues,
            deltaState
          );
        }

        dataBlock.addRow(rowVals);
        prevValues = rowVals;
        rowIndex++;
      }

      schemas.push(schema);
      dataBlocks.push(dataBlock);
    }

    return { schemas, dataBlocks };
  }

  static parseWithCallback(input: string, callback: RowCallback): void { // NOSONAR - S3776: hot-path streaming parser
    const legacySchemas = new Map<string, Schema>();
    const len = input.length;
    let pos = 0;

    while (pos < len) {
      const hdr = this.scanNextBlockHeader(input, pos, legacySchemas);
      if (!hdr) break;

      const schema = hdr.schema;
      pos = hdr.nextPos;
      const isLegacy = hdr.isLegacy;
      let rowIdx = 0;

      while (pos < len) {
        const nl = findLineEnd(input, pos);
        let ls = pos;
        let le = nl;
        if (le > ls && charCode(input, le - 1) === 13) le--;
        if (ls < le && charCode(input, ls) <= 32) {
          ls = trimLineStart(input, ls, le);
          le = trimLineEnd(input, ls, le);
        }
        pos = nl < len ? nl + 1 : len;

        if (ls >= le) continue;
        const c0 = charCode(input, ls);
        if (c0 === 126) break;
        if (isLegacy && c0 === 64 && input.startsWith('@end', ls)) break;

        callback(schema, rowIdx++, input.slice(ls, le));
      }
    }
  }

  static countFields(row: string, delimiter: AxonDelimiter = '|'): number {
    const len = row.length;
    if (len === 0) return 0;

    // Fast path when row has no quotes or backslashes
    if (!row.includes('"') && !row.includes('\\')) {
      let count = 1;
      let idx = row.indexOf(delimiter, 0);
      while (idx >= 0) {
        count++;
        idx = row.indexOf(delimiter, idx + 1);
      }
      return count;
    }

    const delimCode = charCode(delimiter, 0);
    let count = 1;
    let inStr = false;
    let esc = false;

    for (let i = 0; i < len; i++) {
      const c = charCode(row, i);
      if (esc) {
        esc = false;
        continue;
      }
      if (c === 92) esc = true;
      else if (c === 34) inStr = !inStr;
      else if (c === delimCode && !inStr) count++;
    }

    return count;
  }

  static getFieldAt( // NOSONAR - S3776: row field accessor
    row: string,
    fieldIndex: number,
    delimiter: AxonDelimiter = '|'
  ): string {
    const len = row.length;
    if (len === 0 || fieldIndex < 0) return '';

    if (!row.includes('"') && !row.includes('\\')) {
      let cur = 0;
      let start = 0;
      while (cur < fieldIndex) {
        const next = row.indexOf(delimiter, start);
        if (next < 0) return '';
        start = next + 1;
        cur++;
      }
      const end = row.indexOf(delimiter, start);
      return end < 0 ? row.slice(start) : row.slice(start, end);
    }

    const delimCode = charCode(delimiter, 0);
    let cur = 0;
    let start = 0;
    let inStr = false;
    let esc = false;

    for (let i = 0; i < len; i++) {
      const c = charCode(row, i);
      if (esc) {
        esc = false;
        continue;
      }
      if (c === 92) esc = true;
      else if (c === 34) inStr = !inStr;
      else if (c === delimCode && !inStr) {
        if (cur === fieldIndex) {
          return row.slice(start, i);
        }
        cur++;
        start = i + 1;
      }
    }

    return cur === fieldIndex ? row.slice(start) : '';
  }
}

export function parseTypedValueRange(
  input: string,
  start: number,
  end: number,
  field: FieldDefinition,
  baseDateMs: number,
  wasQuoted: boolean
): AxonCellValue {
  const len = end - start;
  if (!wasQuoted && len === 1 && charCode(input, start) === 95) {
    return null;
  }
  if (len === 0) {
    return field.type === AxonType.String ? '' : null;
  }

  switch (field.type) {
    case AxonType.String:
      return input.slice(start, end);
    case AxonType.Integer:
      return parseIntRange(input, start, end);
    case AxonType.Float:
    case AxonType.Decimal:
      return parseFloatRange(input, start, end);
    case AxonType.Boolean: {
      const c = charCode(input, start);
      return c === 49 || c === 43 || c === 116 || c === 84; // '1', '+', 't', 'T'
    }
    case AxonType.Timestamp:
      return parseTimestampRange(input, start, end, baseDateMs);
    default:
      return input.slice(start, end);
  }
}

export function parseTypedValueString(
  raw: string,
  field: FieldDefinition,
  baseDateMs: number,
  wasQuoted: boolean
): AxonCellValue {
  return parseTypedValueRange(raw, 0, raw.length, field, baseDateMs, wasQuoted);
}

function parseCleanRowDirect(
  input: string,
  ls: number,
  le: number,
  fields: readonly FieldDefinition[],
  delim: string,
  baseDateMs: number
): RowValues {
  const fc = fields.length;
  const row: RowValues = new Array(fc);
  let p = ls;

  for (let fi = 0; fi < fc; fi++) {
    let sep: number;
    if (fi === fc - 1) {
      sep = le;
    } else {
      const idx = input.indexOf(delim, p);
      sep = idx < 0 || idx > le ? le : idx;
    }

    row[fi] = parseTypedValueRange(input, p, sep, fields[fi], baseDateMs, false);
    p = sep < le ? sep + 1 : le;
  }

  return row;
}

export interface V2DeltaState {
  readonly prevInts: number[];
  readonly hasPrevInt: Uint8Array;
  readonly prevTsMs: number[];
  readonly hasPrevTs: Uint8Array;
  readonly prevTsDeltaSec: number[];
  readonly hasPrevTsDelta: Uint8Array;
}

export function createV2DeltaState(fieldCount: number): V2DeltaState {
  return {
    prevInts: new Array<number>(fieldCount).fill(0),
    hasPrevInt: new Uint8Array(fieldCount),
    prevTsMs: new Array<number>(fieldCount).fill(0),
    hasPrevTs: new Uint8Array(fieldCount),
    prevTsDeltaSec: new Array<number>(fieldCount).fill(0),
    hasPrevTsDelta: new Uint8Array(fieldCount),
  };
}

export function parseGeneralRow( // NOSONAR - S107, S3776: hot-path general row parser
  input: string,
  ls: number,
  le: number,
  fields: readonly FieldDefinition[],
  delimCode: number,
  baseDateMs: number,
  isV2: boolean,
  rowIndex: number,
  prevValues: RowValues | null,
  deltaAcc: V2DeltaState | null
): RowValues {
  const fc = fields.length;
  const row: RowValues = new Array(fc);
  let fi = 0;
  let i = ls;

  while (fi < fc) {
    if (i > le) {
      // Omitted trailing column in v2 -> expand default or null
      row[fi] = resolveOmittedCell(fields[fi], baseDateMs, rowIndex, deltaAcc, fi);
      fi++;
      continue;
    }

    let cellStart = i;
    let inStr = false;
    let esc = false;
    let hasSpecial = false;
    let wasQuoted = false;

    if (i < le && charCode(input, i) === 34) {
      wasQuoted = true;
      hasSpecial = true;
    }

    while (i < le) {
      const c = charCode(input, i);
      if (esc) {
        esc = false;
        i++;
        continue;
      }
      if (c === 92) {
        esc = true;
        hasSpecial = true;
        i++;
        continue;
      }
      if (c === 34) {
        inStr = !inStr;
        hasSpecial = true;
        i++;
        continue;
      }
      if (c === delimCode && !inStr) {
        break;
      }
      i++;
    }

    const cellEnd = i;
    const hitDelim = i < le;
    if (hitDelim) {
      i++;
    } else {
      i = le + 1; // signal end-of-line for remaining trailing columns
    }

    const field = fields[fi];
    if (hasSpecial) {
      const unescaped = unescapeCell(input.slice(cellStart, cellEnd));
      row[fi] = resolveCellValue(
        unescaped,
        0,
        unescaped.length,
        field,
        baseDateMs,
        wasQuoted,
        isV2,
        rowIndex,
        prevValues,
        deltaAcc,
        fi
      );
    } else {
      row[fi] = resolveCellValue(
        input,
        cellStart,
        cellEnd,
        field,
        baseDateMs,
        false,
        isV2,
        rowIndex,
        prevValues,
        deltaAcc,
        fi
      );
    }

    fi++;
  }

  return row;
}

function resolveOmittedCell(
  field: FieldDefinition,
  baseDateMs: number,
  rowIndex: number,
  deltaState: V2DeltaState | null,
  fi: number
): AxonCellValue {
  if (field.isDelta && deltaState !== null) {
    if (field.type === AxonType.Integer) {
      const next = deltaState.hasPrevInt[fi] ? deltaState.prevInts[fi] + 1 : 0;
      deltaState.prevInts[fi] = next;
      deltaState.hasPrevInt[fi] = 1;
      return next;
    }
    if (field.type === AxonType.Timestamp && deltaState.hasPrevTs[fi] && deltaState.hasPrevTsDelta[fi]) {
      const nextMs = deltaState.prevTsMs[fi] + deltaState.prevTsDeltaSec[fi] * 1000;
      deltaState.prevTsMs[fi] = nextMs;
      return new Date(nextMs);
    }
  }
  if (field.defaultValue !== undefined) {
    return resolveDefault(field, baseDateMs);
  }
  return !field.isNullable && field.type === AxonType.String ? '' : null;
}

function resolveDefault(
  field: FieldDefinition,
  baseDateMs: number
): AxonCellValue {
  const def = field.defaultValue!;
  if (def === '_') return null;
  if (field.dictionary) {
    const idx = parseIntRange(def, 0, def.length);
    if (idx >= 0 && idx < field.dictionary.length) {
      return field.dictionary[idx];
    }
  }
  return parseTypedValueString(def, field, baseDateMs, false);
}

function resolveCellValue( // NOSONAR - S107, S3776: hot-path v2 cell resolver
  src: string,
  start: number,
  end: number,
  field: FieldDefinition,
  baseDateMs: number,
  wasQuoted: boolean,
  isV2: boolean,
  rowIndex: number,
  prevValues: RowValues | null,
  deltaState: V2DeltaState | null,
  fi: number
): AxonCellValue {
  const len = end - start;

  // Explicit null `_` (unquoted)
  if (!wasQuoted && len === 1 && charCode(src, start) === 95) {
    return null;
  }

  // v2 Repeat marker `^` (unquoted)
  if (isV2 && !wasQuoted && len === 1 && charCode(src, start) === 94 && prevValues !== null) {
    return prevValues[fi];
  }

  // v2 Delta-encoded Integer (`I+`)
  if (field.isDelta && field.type === AxonType.Integer && deltaState !== null) {
    if (len === 0 && !wasQuoted) {
      const val = deltaState.hasPrevInt[fi] ? deltaState.prevInts[fi] + 1 : 0;
      deltaState.prevInts[fi] = val;
      deltaState.hasPrevInt[fi] = 1;
      return val;
    }
    const parsed = parseIntRange(src, start, end);
    const val = deltaState.hasPrevInt[fi] ? deltaState.prevInts[fi] + parsed : parsed;
    deltaState.prevInts[fi] = val;
    deltaState.hasPrevInt[fi] = 1;
    return val;
  }

  // v2 Delta-encoded Timestamp (`T+`)
  if (field.isDelta && field.type === AxonType.Timestamp && deltaState !== null) {
    if (len === 0 && !wasQuoted) {
      if (deltaState.hasPrevTs[fi] && deltaState.hasPrevTsDelta[fi]) {
        const nextMs = deltaState.prevTsMs[fi] + deltaState.prevTsDeltaSec[fi] * 1000;
        deltaState.prevTsMs[fi] = nextMs;
        return new Date(nextMs);
      }
      return null;
    }
    let hasTOrPlus = false;
    for (let k = start; k < end; k++) {
      const ch = charCode(src, k);
      if (ch === 84 || (k > start && ch === 43)) {
        hasTOrPlus = true;
        break;
      }
    }
    if (!deltaState.hasPrevTs[fi] || hasTOrPlus) {
      const dt = parseTimestampRange(src, start, end, baseDateMs);
      deltaState.prevTsMs[fi] = dt.getTime();
      deltaState.hasPrevTs[fi] = 1;
      deltaState.hasPrevTsDelta[fi] = 0;
      return dt;
    }
    const deltaSec = parseIntRange(src, start, end);
    const nextMs = deltaState.prevTsMs[fi] + deltaSec * 1000;
    deltaState.prevTsMs[fi] = nextMs;
    deltaState.prevTsDeltaSec[fi] = deltaSec;
    deltaState.hasPrevTsDelta[fi] = 1;
    return new Date(nextMs);
  }

  // Empty unquoted cell -> v2 default expansion if defined
  if (len === 0 && !wasQuoted && field.defaultValue !== undefined) {
    return resolveDefault(field, baseDateMs);
  }

  // Inline header dictionary lookup
  if (field.dictionary && !wasQuoted && len > 0) {
    const c0 = charCode(src, start);
    if (c0 >= 48 && c0 <= 57) {
      const idx = parseIntRange(src, start, end);
      if (idx >= 0 && idx < field.dictionary.length) {
        return field.dictionary[idx];
      }
    }
  }

  return parseTypedValueRange(src, start, end, field, baseDateMs, wasQuoted);
}
