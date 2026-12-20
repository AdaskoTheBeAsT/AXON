import { AxonBinarySerializer } from './axon-binary.js';
import {
  AxonParser,
  createV2DeltaState,
  findLineEnd,
  parseGeneralRow,
  trimLineEnd,
  trimLineStart,
} from './axon-parser.js';
import {
  charCode,
  formatBaseDate,
  formatIsoUtcFast,
  formatStringFast,
  getEscapeRegex,
  parseFloatRange,
  parseIntRange,
  parseTimestampRange,
} from './fast-utils.js';
import {
  AxonCompiledCodec,
  AxonCompression,
  AxonDelimiter,
  AxonSchemaField,
  AxonSerializerOptions,
  AxonType,
  COMPACT_LLM_OPTIONS,
  DataBlock,
  FieldDefinition,
  Row,
  RowValues,
  Schema,
} from './types.js';

const MS_PER_DAY = 86_400_000;
const MIN_ROWS_FOR_DEFAULTS = 3;
const MIN_ROWS_FOR_DELTA = 3;
const MIN_ROWS_FOR_DICTIONARY = 20;
const MAX_DICTIONARY_ENTRIES = 16;

const HAS_NODE_BUFFER = typeof Buffer !== 'undefined';
const textEncoder = new TextEncoder();
const textDecoder = new TextDecoder('utf-8');

interface InferredField {
  readonly name: string;
  code: AxonType;
  readonly nullable: boolean;
}

type CompiledRowSerializer = (items: readonly unknown[], header: string) => string;

type CompiledDirectBlockReader = (
  input: string,
  startPos: number,
  isLegacy: boolean,
  baseDateMs: number,
  rowCountHint: number | undefined,
  out: unknown[],
  factory?: () => unknown
) => number;

type CompiledRowObjectMaker = (vals: RowValues) => unknown;
type CompiledRowFactorySetter = (vals: RowValues, target: unknown) => unknown;

const serializerFnCache = new Map<string, CompiledRowSerializer>();
const directReaderCache = new Map<string, CompiledDirectBlockReader>();
const rowObjectMakerCache = new Map<string, CompiledRowObjectMaker>();
const rowFactorySetterCache = new Map<string, CompiledRowFactorySetter>();

function inferTypeCode(value: unknown): AxonType {
  if (value === null || value === undefined) return AxonType.String;
  const t = typeof value;
  if (t === 'string') return AxonType.String;
  if (t === 'number') return Number.isInteger(value) ? AxonType.Integer : AxonType.Float;
  if (t === 'boolean') return AxonType.Boolean;
  if (value instanceof Date) return AxonType.Timestamp;
  return AxonType.String;
}

function inferSchemaFields(items: readonly object[]): InferredField[] { // NOSONAR - S3776: schema inference scanner
  let first: Record<string, unknown> | null = null;
  for (const item of items) {
    if (item != null) {
      first = item as Record<string, unknown>;
      break;
    }
  }
  if (!first) return [];

  const keys = Object.keys(first);
  const fields: InferredField[] = new Array(keys.length);
  const known = new Uint8Array(keys.length);
  let unresolved = 0;

  for (let c = 0; c < keys.length; c++) {
    const k = keys[c];
    const v = first[k];
    if (v === null || v === undefined) {
      fields[c] = { name: k, code: AxonType.String, nullable: true };
      unresolved++;
    } else {
      fields[c] = { name: k, code: inferTypeCode(v), nullable: true };
      known[c] = 1;
    }
  }

  // Scan up to 16 rows to resolve null columns and promote I -> F if any float appears
  const limit = Math.min(items.length, 16);
  for (let r = 1; r < limit; r++) {
    const rec = items[r] as Record<string, unknown> | null | undefined;
    if (rec == null) continue;
    for (let c = 0; c < fields.length; c++) {
      const v = rec[fields[c].name];
      if (v === null || v === undefined) continue;
      if (!known[c]) {
        fields[c].code = inferTypeCode(v);
        known[c] = 1;
        unresolved--;
      } else if (fields[c].code === AxonType.Integer && typeof v === 'number' && !Number.isInteger(v)) {
        fields[c].code = AxonType.Float;
      }
    }
    if (unresolved === 0 && r >= 7) {
      // Already scanned 8 rows with all types resolved; check remaining only if integer cols remain
      let hasInt = false;
      for (const field of fields) {
        if (field.code === AxonType.Integer) {
          hasInt = true;
          break;
        }
      }
      if (!hasInt) break;
    }
  }

  return fields;
}

function formatDateAny(v: unknown): string {
  if (v instanceof Date) return formatIsoUtcFast(v);
  return formatIsoUtcFast(new Date(v as string | number));
}

function getCompiledSerializer(
  fields: readonly InferredField[],
  delim: AxonDelimiter
): CompiledRowSerializer {
  const delimCode = charCode(delim, 0);
  let cacheKey = delim + '|';
  for (const field of fields) {
    cacheKey += field.name + ':' + field.code + ',';
  }

  const cached = serializerFnCache.get(cacheKey);
  if (cached) return cached;

  const fc = fields.length;
  const delimLit = JSON.stringify(delim);
  const nullRowLit = JSON.stringify(new Array(fc).fill('_').join(delim) + '\n');
  const re = getEscapeRegex(delimCode);

  const lines: string[] = [
    'let out = header;',
    'const len = items.length;',
    'let v, l, c0;',
    'for (let i = 0; i < len; i++) {',
    '  const o = items[i];',
    `  if (o == null) { out += ${nullRowLit}; continue; }`,
  ];

  const exprs: string[] = new Array(fc);
  for (let c = 0; c < fc; c++) {
    const f = fields[c];
    const prop = 'o[' + JSON.stringify(f.name) + ']';
    const isFirst = c === 0;
    const isOnly = fc === 1;

    switch (f.code) {
      case AxonType.String: {
        // Inline ultra-fast clean string check using V8 SIMD regex; only calls fmtStr when special chars/edge cases occur
        const firstCheck = isFirst
          ? ' || c0 === 96 || c0 === 126 || c0 === 64'
          : '';
        if (isOnly) {
          exprs[c] = String.raw`((v = ${prop}) == null ? "_" : (typeof v === "string" ? ((l = v.length) === 0 ? "\"\"" : ((c0 = v.charCodeAt(0)) <= 32 || v.charCodeAt(l - 1) <= 32 || (l === 1 && c0 === 95)${firstCheck} || escRe.test(v)) ? fmtStr(v, ${delimCode}, true, true, false) : v) : fmtStr(String(v), ${delimCode}, true, true, false)))`;
        } else {
          exprs[c] = `((v = ${prop}) == null ? "_" : (typeof v === "string" ? ((l = v.length) === 0 ? "" : ((c0 = v.charCodeAt(0)) <= 32 || v.charCodeAt(l - 1) <= 32 || (l === 1 && c0 === 95)${firstCheck} || escRe.test(v)) ? fmtStr(v, ${delimCode}, ${isFirst}, false, false) : v) : fmtStr(String(v), ${delimCode}, ${isFirst}, false, false)))`;
        }
        break;
      }
      case AxonType.Integer:
      case AxonType.Float:
      case AxonType.Decimal:
        exprs[c] = `((v = ${prop}) == null ? "_" : v)`;
        break;
      case AxonType.Boolean:
        exprs[c] = `((v = ${prop}) == null ? "_" : (v ? "1" : "0"))`;
        break;
      case AxonType.Timestamp:
        exprs[c] = `((v = ${prop}) == null ? "_" : fmtDate(v))`;
        break;
      default:
        exprs[c] = `((v = ${prop}) == null ? "_" : fmtStr(String(v), ${delimCode}, ${isFirst}, ${isOnly}, false))`;
        break;
    }
  }

  // Build row expression: avoids intermediate array allocation, creates V8 ConsString directly
  lines.push(
    '  out += ' + exprs.join(' + ' + delimLit + ' + ') + String.raw` + "\n";`,
    '}',
    'return out + "~";'
  );

  const fn = new Function('escRe', 'fmtStr', 'fmtDate', 'items', 'header', lines.join('\n')) as ( // NOSONAR - S1523: JIT-compiled row serializer with JSON-escaped field names
    escRe: RegExp,
    fmtStr: typeof formatStringFast,
    fmtDate: typeof formatDateAny,
    items: readonly unknown[],
    header: string
  ) => string;

  const bound: CompiledRowSerializer = (items, header) =>
    fn(re, formatStringFast, formatDateAny, items, header); // NOSONAR - S1523: invokes JIT-compiled row serializer
  serializerFnCache.set(cacheKey, bound);
  return bound;
}

function getCompiledRowObjectMaker(schema: Schema): CompiledRowObjectMaker {
  const cached = rowObjectMakerCache.get(schema.headerKey);
  if (cached) return cached;

  const props = schema.fields.map(
    (f, i) => `${JSON.stringify(f.name)}: vals[${i}]`
  );
  const fn = new Function('vals', `return { ${props.join(', ')} };`) as CompiledRowObjectMaker; // NOSONAR - S1523: JIT fixed-shape object constructor with JSON-escaped keys
  rowObjectMakerCache.set(schema.headerKey, fn);
  return fn;
}

function getCompiledRowFactorySetter(schema: Schema): CompiledRowFactorySetter {
  const cached = rowFactorySetterCache.get(schema.headerKey);
  if (cached) return cached;

  const assigns = schema.fields.map(
    (f, i) => `t[${JSON.stringify(f.name)}] = vals[${i}];`
  );
  const fn = new Function('vals', 't', `${assigns.join('\n')}\nreturn t;`) as CompiledRowFactorySetter; // NOSONAR - S1523: JIT factory property setter with JSON-escaped keys
  rowFactorySetterCache.set(schema.headerKey, fn);
  return fn;
}

/**
 * Compiles a direct-to-object block parser for clean unquoted v1 blocks.
 * Eliminates DataBlock, Row, RowValues, and Map.get overhead completely and constructs
 * V8 fixed-shape object literals directly from string slices!
 */
function getCompiledDirectReader(schema: Schema): CompiledDirectBlockReader {
  const cached = directReaderCache.get(schema.headerKey);
  if (cached) return cached;

  const fields = schema.fields;
  const fc = fields.length;
  const delim = schema.delimiter;
  const delimLit = JSON.stringify(delim);
  const delimCode = charCode(delim, 0);

  const body: string[] = [
    'const len = input.length;',
    'let pos = startPos;',
    String.raw`let nextQuote = input.indexOf("\"", pos);`,
    'if (nextQuote < 0) nextQuote = len;',
    String.raw`let nextSlash = input.indexOf("\\", pos);`,
    'if (nextSlash < 0) nextSlash = len;',
    'const useFactory = factory !== undefined;',
    'while (pos < len) {',
    String.raw`  let nl = input.indexOf("\n", pos);`,
    '  if (nl < 0) nl = len;',
    '  let ls = pos;',
    '  let le = nl;',
    '  if (le > ls && input.charCodeAt(le - 1) === 13) le--;',
    '  if (ls < le && input.charCodeAt(ls) <= 32) {',
    '    ls = trimStart(input, ls, le);',
    '    le = trimEnd(input, ls, le);',
    '  }',
    '  pos = nl < len ? nl + 1 : len;',
    '  if (ls >= le) continue;',
    '  const c0 = input.charCodeAt(ls);',
    '  if (c0 === 126) break;',
    '  if (isLegacy && c0 === 64 && input.startsWith("@end", ls)) break;',
    String.raw`  if (nextQuote < ls) { nextQuote = input.indexOf("\"", ls); if (nextQuote < 0) nextQuote = len; }`,
    String.raw`  if (nextSlash < ls) { nextSlash = input.indexOf("\\", ls); if (nextSlash < 0) nextSlash = len; }`,
    '  if (nextQuote >= le && nextSlash >= le) {',
    '    let p = ls, s;',
  ];

  for (let i = 0; i < fc; i++) {
    const f = fields[i];
    if (i < fc - 1) {
      body.push(`    s = input.indexOf(${delimLit}, p);`, '    if (s < 0 || s > le) s = le;');
    } else {
      body.push('    s = le;');
    }

    let parseExpr: string;
    switch (f.type) {
      case AxonType.Integer:
        parseExpr = 'parseIntRange(input, p, s)';
        break;
      case AxonType.Float:
      case AxonType.Decimal:
        parseExpr = 'parseFloatRange(input, p, s)';
        break;
      case AxonType.Boolean:
        parseExpr =
          '((bc = input.charCodeAt(p)) === 49 || bc === 43 || bc === 116 || bc === 84)';
        break;
      case AxonType.Timestamp:
        parseExpr = 'parseTimestampRange(input, p, s, baseDateMs)';
        break;
      default:
        parseExpr = 'input.slice(p, s)';
        break;
    }

    if (f.type === AxonType.String) {
      body.push(
        `    const v${i} = (s - p === 1 && input.charCodeAt(p) === 95) ? null : ${parseExpr};`
      );
    } else {
      body.push(
        `    const v${i} = (s === p || (s - p === 1 && input.charCodeAt(p) === 95)) ? null : ${parseExpr};`
      );
    }

    if (i < fc - 1) {
      body.push('    p = s < le ? s + 1 : le;');
    }
  }

  const objProps = fields.map((f, i) => `${JSON.stringify(f.name)}: v${i}`).join(', ');
  const factoryAssigns = fields
    .map((f, i) => `t[${JSON.stringify(f.name)}] = v${i};`)
    .join(' ');

  body.push(
    '    if (useFactory) {',
    `      const t = factory(); ${factoryAssigns} out.push(t);`,
    '    } else {',
    `      out.push({ ${objProps} });`,
    '    }',
    '  } else {',
    `    const row = parseGeneralRow(input, ls, le, fields, ${delimCode}, baseDateMs, false, 0, null, null);`,
    '    if (useFactory) {',
    '      out.push(factorySetter(row, factory()));',
    '    } else {',
    '      out.push(rowMaker(row));',
    '    }',
    '  }',
    '}',
    'return pos;'
  );

  const compiled = new Function( // NOSONAR - S1523: JIT direct-to-object block parser with JSON-escaped field names
    'parseIntRange',
    'parseFloatRange',
    'parseTimestampRange',
    'parseGeneralRow',
    'trimStart',
    'trimEnd',
    'fields',
    'rowMaker',
    'factorySetter',
    'input',
    'startPos',
    'isLegacy',
    'baseDateMs',
    'rowCountHint',
    'out',
    'factory',
    'let bc;\n' + body.join('\n')
  ) as ( // NOSONAR - S107: JIT compiled reader signature
    pInt: typeof parseIntRange,
    pFloat: typeof parseFloatRange,
    pTs: typeof parseTimestampRange,
    pGen: typeof parseGeneralRow,
    tStart: typeof trimLineStart,
    tEnd: typeof trimLineEnd,
    fields: readonly FieldDefinition[],
    rowMaker: CompiledRowObjectMaker,
    factorySetter: CompiledRowFactorySetter,
    input: string,
    startPos: number,
    isLegacy: boolean,
    baseDateMs: number,
    rowCountHint: number | undefined,
    out: unknown[],
    factory?: () => unknown
  ) => number;

  const rowMaker = getCompiledRowObjectMaker(schema);
  const factorySetter = getCompiledRowFactorySetter(schema);
  const bound: CompiledDirectBlockReader = (
    input,
    startPos,
    isLegacy,
    baseDateMs,
    rowCountHint,
    out,
    factory
  ) =>
    compiled( // NOSONAR - S1523: invokes JIT-compiled block parser
      parseIntRange,
      parseFloatRange,
      parseTimestampRange,
      parseGeneralRow,
      trimLineStart,
      trimLineEnd,
      fields,
      rowMaker,
      factorySetter,
      input,
      startPos,
      isLegacy,
      baseDateMs,
      rowCountHint,
      out,
      factory
    );

  directReaderCache.set(schema.headerKey, bound);
  return bound;
}

function buildV1Header(
  name: string,
  count: number,
  fields: readonly InferredField[],
  delim: AxonDelimiter,
  baseDate?: Date
): string {
  let header = '`' + name + '[' + count;
  if (delim !== '|') {
    header += delim;
  }
  if (baseDate) {
    header += '@' + formatBaseDate(baseDate);
  }
  header += '](';
  for (let i = 0; i < fields.length; i++) {
    if (i > 0) header += ',';
    const f = fields[i];
    header += f.name + ':' + f.code + (f.nullable ? '?' : '');
  }
  return header + ')\n';
}

function hasV2Options(options?: AxonSerializerOptions): boolean {
  if (!options) return false;
  return !!(
    options.autoColumnDefaults ||
    options.enableRepeatMarker ||
    options.enableDeltaIntegers ||
    options.enableMultiColumnTimestamps ||
    options.enableColumnDictionaries ||
    options.omitDefaultStringType ||
    options.omitTrailingDefaults
  );
}

function formatHeaderValue(val: string): string {
  for (let i = 0; i < val.length; i++) {
    const c = charCode(val, i);
    if (c === 44 || c === 91 || c === 93 || c === 40 || c === 41 || c === 61 || c === 34 || c === 92 || c <= 32) {
      let out = '"';
      for (let j = 0; j < val.length; j++) {
        const ch = charCode(val, j);
        if (ch === 92) out += '\\\\';
        else if (ch === 34) out += String.raw`\"`;
        else if (ch === 10) out += String.raw`\n`;
        else if (ch === 13) out += String.raw`\r`;
        else if (ch === 9) out += String.raw`\t`;
        else out += val[j];
      }
      return out + '"';
    }
  }
  return val;
}

interface V2ColumnPlan {
  readonly field: InferredField;
  isDelta: boolean;
  hasDefault: boolean;
  defaultRaw: string | null; // null represents `_` null default
  dictionary: string[] | null;
  dictLookup: Map<string, number> | null;
}

function formatV2RawCell(v: unknown, code: AxonType, baseDayMs: number | null): string | null { // NOSONAR - S3776: v2 cell formatter
  if (v === null || v === undefined) return null;
  switch (code) {
    case AxonType.String:
      return typeof v === 'string' ? v : String(v); // NOSONAR - S6551: dynamic cell fallback stringification
    case AxonType.Integer:
      return String(Math.trunc(Number(v)));
    case AxonType.Float:
    case AxonType.Decimal: {
      const n = Number(v);
      if (Math.abs(n) < 1e-12) return '0';
      const s = String(n);
      if (s.startsWith('0.')) return s.slice(1);
      if (s.startsWith('-0.')) return '-' + s.slice(2);
      return s;
    }
    case AxonType.Boolean:
      return v ? '1' : '0';
    case AxonType.Timestamp: {
      const d = v instanceof Date ? v : new Date(v as string | number);
      if (baseDayMs !== null) {
        const ms = d.getTime();
        if (ms % MS_PER_DAY === 0) {
          return String((ms - baseDayMs) / MS_PER_DAY);
        }
      }
      return formatIsoUtcFast(d);
    }
    default:
      return String(v); // NOSONAR - S6551: dynamic cell fallback stringification
  }
}

function serializeV2Compact( // NOSONAR - S3776: v2 CompactLlm columnar planner and serializer
  items: readonly object[],
  fields: readonly InferredField[],
  blockName: string,
  options: AxonSerializerOptions
): string {
  const rowCount = items.length;
  const colCount = fields.length;
  const delim: AxonDelimiter = options.delimiter ?? ',';
  const delimCode = charCode(delim, 0);

  // Detect optional @yyMMdd baseDate for Timestamp columns
  let baseDate: Date | undefined;
  let baseDayMs: number | null = null;
  if (options.enableMultiColumnTimestamps) {
    let minDay = Number.POSITIVE_INFINITY;
    for (let c = 0; c < colCount; c++) {
      if (fields[c].code !== AxonType.Timestamp) continue;
      const key = fields[c].name;
      for (let r = 0; r < rowCount; r++) {
        const rec = items[r] as Record<string, unknown> | null;
        const v = rec?.[key];
        if (v instanceof Date) {
          const dayMs = Date.UTC(v.getUTCFullYear(), v.getUTCMonth(), v.getUTCDate());
          if (dayMs < minDay) minDay = dayMs;
        }
      }
    }
    if (minDay !== Number.POSITIVE_INFINITY) {
      baseDate = new Date(minDay);
      baseDayMs = minDay;
    }
  }

  // Extract raw cells (rowCount * colCount)
  const rawCells: (string | null)[] = new Array(rowCount * colCount);
  const intVals: (number[] | null)[] = new Array(colCount).fill(null);

  for (let c = 0; c < colCount; c++) {
    const f = fields[c];
    const key = f.name;
    let ints: number[] | null =
      options.enableDeltaIntegers && f.code === AxonType.Integer && rowCount >= MIN_ROWS_FOR_DELTA
        ? new Array<number>(rowCount)
        : null;
    let allIntsValid = ints !== null;

    for (let r = 0; r < rowCount; r++) {
      const rec = items[r] as Record<string, unknown> | null;
      const v = rec == null ? null : rec[key];
      const cell = formatV2RawCell(v, f.code, baseDayMs);
      rawCells[r * colCount + c] = cell;
      if (allIntsValid) {
        if (typeof v === 'number' && Number.isSafeInteger(v)) {
          ints![r] = v;
        } else {
          allIntsValid = false;
        }
      }
    }
    if (allIntsValid && ints !== null) {
      intVals[c] = ints;
    }
  }

  // Plan per-column optimizations (I+ delta, dictionary, default)
  const plans: V2ColumnPlan[] = new Array(colCount);
  for (let c = 0; c < colCount; c++) {
    const f = fields[c];
    const plan: V2ColumnPlan = {
      field: f,
      isDelta: false,
      hasDefault: false,
      defaultRaw: null,
      dictionary: null,
      dictLookup: null,
    };

    // 1. Evaluate integer delta (I+)
    const ints = intVals[c];
    if (ints !== null) {
      let rawChars = 0;
      let deltaChars = String(ints[0]).length;
      for (let r = 0; r < rowCount; r++) {
        rawChars += String(ints[r]).length;
        if (r > 0) {
          const d = ints[r] - ints[r - 1];
          deltaChars += d === 1 ? 0 : String(d).length;
        }
      }
      if (deltaChars + 2 < rawChars) {
        plan.isDelta = true;
      }
    }

    // 2. Evaluate low-cardinality string dictionary
    if (
      !plan.isDelta &&
      options.enableColumnDictionaries &&
      f.code === AxonType.String &&
      rowCount >= MIN_ROWS_FOR_DICTIONARY
    ) {
      const counts = new Map<string, number>();
      let nullCount = 0;
      let rawNonNullChars = 0;
      let tooMany = false;
      for (let r = 0; r < rowCount; r++) {
        const val = rawCells[r * colCount + c];
        if (val === null) {
          nullCount++;
        } else {
          rawNonNullChars += val.length;
          const prev = counts.get(val);
          if (prev !== undefined) {
            counts.set(val, prev + 1);
          } else if (counts.size >= MAX_DICTIONARY_ENTRIES) {
            tooMany = true;
            break;
          } else {
            counts.set(val, 1);
          }
        }
      }

      if (!tooMany && counts.size >= 2) {
        const ordered = [...counts.entries()].sort((a, b) => b[1] - a[1]);
        let headerCost = 2; // '[' + ']'
        let dictCellCost = 0;
        for (let i = 0; i < ordered.length; i++) {
          headerCost += formatHeaderValue(ordered[i][0]).length + (i > 0 ? 1 : 0);
          dictCellCost += ordered[i][1] * (i < 10 ? 1 : 2);
        }
        const defaultNull =
          !!options.autoColumnDefaults && nullCount >= MIN_ROWS_FOR_DEFAULTS && nullCount * 2 >= rowCount;
        const defaultZero =
          !!options.autoColumnDefaults &&
          !defaultNull &&
          ordered[0][1] >= MIN_ROWS_FOR_DEFAULTS &&
          ordered[0][1] * 2 >= rowCount;
        if (defaultZero) {
          dictCellCost -= ordered[0][1];
          headerCost += 2;
        } else if (defaultNull) {
          headerCost += 2;
        }

        const bestPlainSaved =
          options.autoColumnDefaults && ordered[0][1] * 2 >= rowCount
            ? ordered[0][1] * ordered[0][0].length - formatHeaderValue(ordered[0][0]).length - 1
            : 0;
        const plainNet = rawNonNullChars - Math.max(0, bestPlainSaved);
        const dictNet = headerCost + dictCellCost - (defaultNull ? nullCount : 0);

        if (dictNet + 16 < plainNet) {
          const dict = ordered.map((e) => e[0]);
          const lookup = new Map<string, number>();
          for (let i = 0; i < dict.length; i++) lookup.set(dict[i], i);
          plan.dictionary = dict;
          plan.dictLookup = lookup;
          if (defaultNull) {
            plan.hasDefault = true;
            plan.defaultRaw = null;
          } else if (defaultZero) {
            plan.hasDefault = true;
            plan.defaultRaw = '0';
          }
        }
      }
    }

    // 3. Evaluate plain column default (if not delta and not already defaulted via dict)
    if (!plan.isDelta && !plan.hasDefault && !plan.dictionary && options.autoColumnDefaults && rowCount >= MIN_ROWS_FOR_DEFAULTS) {
      const counts = new Map<string, number>();
      let nullCount = 0;
      for (let r = 0; r < rowCount; r++) {
        const val = rawCells[r * colCount + c];
        if (val === null) {
          nullCount++;
        } else {
          counts.set(val, (counts.get(val) ?? 0) + 1);
        }
      }
      let bestIsNull = nullCount > 0;
      let bestCount = nullCount;
      let bestVal: string | null = null;
      for (const [k, cnt] of counts) {
        if (cnt > bestCount) {
          bestCount = cnt;
          bestVal = k;
          bestIsNull = false;
        }
      }
      if (bestCount * 2 >= rowCount && bestCount >= MIN_ROWS_FOR_DEFAULTS && (bestIsNull || (bestVal !== null && bestVal.length > 0))) {
        const cellLen = bestIsNull ? 1 : bestVal!.length;
        const headerLen = 1 + (bestIsNull ? 1 : formatHeaderValue(bestVal!).length);
        if (bestCount * cellLen > headerLen) {
          plan.hasDefault = true;
          plan.defaultRaw = bestIsNull ? null : bestVal;
        }
      }
    }

    plans[c] = plan;
  }

  // Write v2 header matching C# / Rust: `Name[count,v2@yyMMdd](fields)
  let out = '`' + blockName + '[' + rowCount + delim + 'v2';
  if (baseDate) {
    out += '@' + formatBaseDate(baseDate);
  }
  out += '](';

  for (let c = 0; c < colCount; c++) {
    if (c > 0) out += ',';
    const plan = plans[c];
    const f = plan.field;
    out += f.name;
    const omitStringType = !!options.omitDefaultStringType && f.code === AxonType.String && !plan.isDelta;
    if (!omitStringType) {
      out += ':' + f.code + (plan.isDelta ? '+' : '') + (f.nullable ? '?' : '');
    } else if (f.nullable) {
      out += '?';
    }
    if (plan.dictionary) {
      out += '[' + plan.dictionary.map(formatHeaderValue).join(',') + ']';
    }
    if (plan.hasDefault) {
      out += '=' + (plan.defaultRaw === null ? '_' : formatHeaderValue(plan.defaultRaw));
    }
  }
  out += ')\n';

  // Emit v2 rows
  const allowRepeat = !!options.enableRepeatMarker;
  const omitTrailing = !!options.omitTrailingDefaults;
  const rowTokens: string[] = new Array(colCount);
  const rowOmittable: boolean[] = new Array(colCount);
  const prevRaw: (string | null)[] = new Array(colCount).fill(null);

  for (let r = 0; r < rowCount; r++) {
    const base = r * colCount;
    for (let c = 0; c < colCount; c++) {
      const plan = plans[c];
      const val = rawCells[base + c];
      let token: string;
      let omittable = false;

      if (plan.isDelta) {
        const ints = intVals[c]!;
        if (r === 0) {
          token = String(ints[0]);
        } else {
          const d = ints[r] - ints[r - 1];
          if (d === 1) {
            token = '';
            omittable = true;
          } else {
            token = String(d);
          }
        }
      } else if (plan.dictionary && plan.dictLookup) {
        if (val === null) {
          if (plan.hasDefault && plan.defaultRaw === null) {
            token = '';
            omittable = true;
          } else {
            token = '_';
          }
        } else {
          const idx = plan.dictLookup.get(val)!;
          const idxStr = String(idx);
          if (plan.hasDefault && plan.defaultRaw === idxStr) {
            token = '';
            omittable = true;
          } else if (allowRepeat && r > 0 && prevRaw[c] === val && idxStr.length > 1) {
            token = '^';
          } else {
            token = idxStr;
          }
        }
      } else if (val === null) {
        if (plan.hasDefault && plan.defaultRaw === null) {
          token = '';
          omittable = true;
        } else {
          token = '_';
        }
      } else if (plan.hasDefault && plan.defaultRaw === val) {
        token = '';
        omittable = true;
      } else {
        const formatted =
          plan.field.code === AxonType.String
            ? formatStringFast(val, delimCode, c === 0, colCount === 1, true)
            : val;
        if (allowRepeat && r > 0 && prevRaw[c] === val && formatted.length > 1) {
          token = '^';
        } else {
          token = formatted;
        }
      }

      rowTokens[c] = token;
      rowOmittable[c] = omittable;
      prevRaw[c] = val;
    }

    let lastCol = colCount - 1;
    if (omitTrailing) {
      while (lastCol > 0 && rowOmittable[lastCol]) {
        lastCol--;
      }
    }

    for (let c = 0; c <= lastCol; c++) {
      if (c > 0) out += delim;
      out += rowTokens[c];
    }
    out += '\n';
  }

  return out + '~';
}

function writeValueCompact(v: unknown, code: AxonType): string { // NOSONAR - S3776: compact value formatter
  if (v === null || v === undefined) return '_';

  switch (code) {
    case AxonType.String:
      return formatStringFast(typeof v === 'string' ? v : String(v), 124, false, false, false); // NOSONAR - S6551: dynamic cell fallback stringification
    case AxonType.Integer:
      return String(Math.trunc(Number(v)));
    case AxonType.Float:
    case AxonType.Decimal: {
      const n = Number(v);
      if (Math.abs(n) < 1e-12) return '0';
      const s = String(n);
      if (s.startsWith('0.')) return s.slice(1);
      if (s.startsWith('-0.')) return '-' + s.slice(2);
      return s;
    }
    case AxonType.Boolean:
      return v ? '+' : '-';
    case AxonType.Timestamp: {
      const d = v instanceof Date ? v : new Date(v as string | number);
      const base = formatBaseDate(d);
      if (
        d.getUTCHours() === 0 &&
        d.getUTCMinutes() === 0 &&
        d.getUTCSeconds() === 0
      ) {
        return base;
      }
      const pad2 = (n: number) => (n < 10 ? '0' + n : String(n));
      return (
        base +
        pad2(d.getUTCHours()) +
        pad2(d.getUTCMinutes()) +
        pad2(d.getUTCSeconds())
      );
    }
    default:
      return formatStringFast(String(v), 124, false, false, false); // NOSONAR - S6551: dynamic cell fallback stringification
  }
}

function resolveTimeSeriesBaseDate(
  items: readonly object[],
  tsField: InferredField | undefined,
  baseDate?: Date
): Date {
  if (baseDate) return baseDate;
  if (tsField) {
    const v = (items[0] as Record<string, unknown> | null)?.[tsField.name];
    if (v instanceof Date) {
      return new Date(Date.UTC(v.getUTCFullYear(), v.getUTCMonth(), v.getUTCDate()));
    }
    if (v) {
      const d = new Date(v as string | number);
      return new Date(Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate()));
    }
  }
  const now = new Date();
  now.setUTCHours(0, 0, 0, 0);
  return now;
}

function readBlockDirect<T extends object>( // NOSONAR - S3776: direct block reader
  input: string,
  schema: Schema,
  startPos: number,
  isLegacy: boolean,
  out: T[],
  factory?: () => T
): number {
  const fields = schema.fields;
  const isV2 = schema.version === 2;
  const hasV2Features =
    isV2 ||
    fields.some(
      (f) => f.defaultValue !== undefined || f.dictionary !== undefined || f.isDelta
    );
  const baseDateMs = schema.baseDate ? schema.baseDate.getTime() : Number.NaN;

  if (!hasV2Features) {
    const reader = getCompiledDirectReader(schema);
    return reader(
      input,
      startPos,
      isLegacy,
      baseDateMs,
      schema.rowCountHint,
      out as unknown[],
      factory as (() => unknown) | undefined
    );
  }

  // V2 / features path with compiled fixed-shape object construction
  const delimCode = charCode(schema.delimiter, 0);
  const rowMaker = getCompiledRowObjectMaker(schema);
  const factorySetter = factory ? getCompiledRowFactorySetter(schema) : null;
  const deltaState = fields.some((f) => f.isDelta)
    ? createV2DeltaState(fields.length)
    : null;
  let prevValues: RowValues | null = null;
  let rowIndex = 0;
  let pos = startPos;
  const len = input.length;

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

    const row = parseGeneralRow(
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
    if (factory && factorySetter) {
      out.push(factorySetter(row, factory()) as T);
    } else {
      out.push(rowMaker(row) as T);
    }
    prevValues = row;
    rowIndex++;
  }

  return pos;
}

function encodeUtf8(str: string): Uint8Array {
  if (HAS_NODE_BUFFER) {
    return Buffer.from(str, 'utf8');
  }
  return textEncoder.encode(str);
}

function decodeUtf8(bytes: Uint8Array): string {
  if (HAS_NODE_BUFFER) {
    return Buffer.isBuffer(bytes)
      ? bytes.toString('utf8')
      : Buffer.from(bytes.buffer, bytes.byteOffset, bytes.byteLength).toString('utf8');
  }
  return textDecoder.decode(bytes);
}

export class AxonSerializer {
  /**
   * Serializes a single object or array of objects into AXON v1.0 or AXON v2.0 format.
   * Uses a JIT-compiled specialized serializer per object shape for maximum V8 throughput.
   */
  static serialize<T extends object>(
    value: T | readonly T[],
    name?: string,
    options?: AxonSerializerOptions
  ): string {
    if (value === null || value === undefined) return '';

    const items = Array.isArray(value) ? (value as readonly T[]) : [value as T];
    if (items.length === 0) return '';

    const fields = inferSchemaFields(items);
    if (fields.length === 0) return '';

    const blockName = name ?? 'Data';

    if (hasV2Options(options)) {
      return serializeV2Compact(items, fields, blockName, options!);
    }

    const delim: AxonDelimiter = options?.delimiter ?? '|';
    const header = buildV1Header(blockName, items.length, fields, delim);
    const writer = getCompiledSerializer(fields, delim);
    return writer(items, header);
  }

  /**
   * Serializes objects into maximum-compression AXON v2.0 `CompactLlm` format
   * (comma delimiter, defaults, `^` repeat, `I+` deltas, dictionaries, omitted `:S`, trailing omission).
   */
  static serializeCompactLlm<T extends object>(
    value: T | readonly T[],
    name?: string
  ): string {
    return this.serialize(value, name, COMPACT_LLM_OPTIONS);
  }

  static serializeTo<T extends object>(
    value: T | readonly T[],
    output: string[],
    name?: string,
    options?: AxonSerializerOptions
  ): void {
    const s = this.serialize(value, name, options);
    if (s.length > 0) output.push(s);
  }

  static serializeToUtf8<T extends object>(
    value: T | readonly T[],
    name?: string,
    options?: AxonSerializerOptions
  ): Uint8Array {
    return encodeUtf8(this.serialize(value, name, options));
  }

  static serializeBinary<T extends object>(
    items: readonly T[],
    name?: string,
    compression: AxonCompression = 'none'
  ): Uint8Array {
    return AxonBinarySerializer.serializeBinary(items, name ?? 'Data', compression);
  }

  static serializeTimeSeries<T extends object>( // NOSONAR - S3776: time-series serializer
    items: readonly T[],
    name?: string,
    baseDate?: Date
  ): string {
    if (!items || items.length === 0) return '';

    const fields = inferSchemaFields(items);
    if (fields.length === 0) return '';

    const tsField = fields.find((f) => f.code === AxonType.Timestamp);
    const effectiveBase = resolveTimeSeriesBaseDate(items, tsField, baseDate);
    const baseDayStart = Date.UTC(
      effectiveBase.getUTCFullYear(),
      effectiveBase.getUTCMonth(),
      effectiveBase.getUTCDate()
    );
    const fc = fields.length;
    const nullRow = new Array(fc).fill('_').join('|') + '\n';

    let out = buildV1Header(name ?? 'Data', items.length, fields, '|', effectiveBase);

    for (const item of items) {
      const rec = item as Record<string, unknown> | null;
      if (rec == null) {
        out += nullRow;
        continue;
      }
      for (let c = 0; c < fc; c++) {
        if (c > 0) out += '|';
        const f = fields[c];
        const v = rec[f.name];
        if (f === tsField && v !== null && v !== undefined) {
          const d = v instanceof Date ? v : new Date(v as string | number);
          const dayStart = Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate());
          out += Math.floor((dayStart - baseDayStart) / MS_PER_DAY);
        } else {
          out += writeValueCompact(v, f.code);
        }
      }
      out += '\n';
    }

    return out + '~';
  }

  static serializeTimeSeriesTo<T extends object>(
    items: readonly T[],
    output: string[],
    name?: string,
    baseDate?: Date
  ): void {
    const s = this.serializeTimeSeries(items, name, baseDate);
    if (s.length > 0) output.push(s);
  }

  /**
   * Deserializes AXON v1.0, v2.0, or legacy `@schema`/`@data` directly into fixed-shape JS objects,
   * skipping intermediate `DataBlock` / `Row` / `Map` allocations.
   */
  static deserialize<T extends object>(axon: string, factory?: () => T): T[] {
    const result: T[] = [];
    const legacySchemas = new Map<string, Schema>();
    const len = axon.length;
    let pos = 0;

    while (pos < len) {
      const hdr = AxonParser.scanNextBlockHeader(axon, pos, legacySchemas);
      if (!hdr) break;
      pos = readBlockDirect(axon, hdr.schema, hdr.nextPos, hdr.isLegacy, result, factory);
    }

    return result;
  }

  static deserializeUtf8<T extends object>(
    bytes: Uint8Array,
    factory?: () => T
  ): T[] {
    return this.deserialize<T>(decodeUtf8(bytes), factory);
  }

  static deserializeBinary<T extends object = Record<string, unknown>>(
    bytes: Uint8Array
  ): T[] {
    return AxonBinarySerializer.deserializeBinary<T>(bytes);
  }

  static deserializeBlock<T extends object>( // NOSONAR - S3776: named block deserializer
    axon: string,
    blockName: string,
    factory?: () => T
  ): T[] {
    const targetLower = blockName.toLowerCase();
    const result: T[] = [];
    const legacySchemas = new Map<string, Schema>();
    const len = axon.length;
    let pos = 0;

    while (pos < len) {
      const hdr = AxonParser.scanNextBlockHeader(axon, pos, legacySchemas);
      if (!hdr) break;

      if (hdr.schema.name.toLowerCase() === targetLower) {
        readBlockDirect(axon, hdr.schema, hdr.nextPos, hdr.isLegacy, result, factory);
        break;
      }

      // Skip non-matching block rows without parsing
      pos = hdr.nextPos;
      while (pos < len) {
        const nl = findLineEnd(axon, pos);
        const ls = trimLineStart(axon, pos, nl);
        pos = nl < len ? nl + 1 : len;
        if (ls >= nl) continue;
        const c0 = charCode(axon, ls);
        if (c0 === 126) break;
        if (hdr.isLegacy && c0 === 64 && axon.startsWith('@end', ls)) break;
      }
    }

    return result;
  }

  static deserializeWithMapper<T>(axon: string, mapper: (row: Row) => T): T[] {
    const { dataBlocks } = AxonParser.parse(axon);
    const result: T[] = [];
    for (const block of dataBlocks) {
      for (const row of block.rows) {
        result.push(mapper(row));
      }
    }
    return result;
  }

  static deserializeDynamic(axon: string): Record<string, unknown>[] {
    return this.deserialize<Record<string, unknown>>(axon);
  }

  static deserializeOne<T extends object>( // NOSONAR - S3776: single-row deserializer
    axon: string,
    factory?: () => T
  ): T | null {
    const legacySchemas = new Map<string, Schema>();
    const hdr = AxonParser.scanNextBlockHeader(axon, 0, legacySchemas);
    if (!hdr) return null;

    const schema = hdr.schema;
    const fields = schema.fields;
    const len = axon.length;
    let pos = hdr.nextPos;

    while (pos < len) {
      const nl = findLineEnd(axon, pos);
      let ls = pos;
      let le = nl;
      if (le > ls && charCode(axon, le - 1) === 13) le--;
      if (ls < le && charCode(axon, ls) <= 32) {
        ls = trimLineStart(axon, ls, le);
        le = trimLineEnd(axon, ls, le);
      }
      pos = nl < len ? nl + 1 : len;

      if (ls >= le) continue;
      const c0 = charCode(axon, ls);
      if (c0 === 126) return null;
      if (hdr.isLegacy && c0 === 64 && axon.startsWith('@end', ls)) return null;

      const baseDateMs = schema.baseDate ? schema.baseDate.getTime() : Number.NaN;
      const deltaState = fields.some((f) => f.isDelta)
        ? createV2DeltaState(fields.length)
        : null;
      const row = parseGeneralRow(
        axon,
        ls,
        le,
        fields,
        charCode(schema.delimiter, 0),
        baseDateMs,
        schema.version === 2,
        0,
        null,
        deltaState
      );

      if (factory) {
        return getCompiledRowFactorySetter(schema)(row, factory()) as T;
      }
      return getCompiledRowObjectMaker(schema)(row) as T;
    }

    return null;
  }

  static deserializeRaw(axon: string): {
    schemas: Schema[];
    dataBlocks: DataBlock[];
  } {
    return AxonParser.parse(axon);
  }

  /**
   * Compiles a zero-inference, schema-specialized codec for repeated serialization and deserialization
   * of homogeneous records of type `T`.
   */
  static compileCodec<T extends object>(
    name: string,
    schemaFields: readonly AxonSchemaField[],
    options?: AxonSerializerOptions
  ): AxonCompiledCodec<T> {
    const inferred: InferredField[] = schemaFields.map((f) => ({
      name: f.name,
      code: f.type,
      nullable: f.isNullable ?? true,
    }));
    const defs: FieldDefinition[] = inferred.map((f) => ({
      name: f.name,
      type: f.code,
      isNullable: f.nullable,
    }));
    const delim: AxonDelimiter = options?.delimiter ?? '|';
    const isV2 = hasV2Options(options);
    const writer = isV2 ? null : getCompiledSerializer(inferred, delim);
    const headerTail =
      (delim !== '|' ? delim : '') +
      '](' +
      inferred
        .map((f) => f.name + ':' + f.code + (f.nullable ? '?' : ''))
        .join(',') +
      ')\n';
    const headerPrefix = '`' + name + '[';

    const serializeFn = (items: readonly T[]): string => {
      if (items.length === 0) return '';
      if (isV2) {
        return serializeV2Compact(items, inferred, name, options!);
      }
      return writer!(items, headerPrefix + items.length + headerTail);
    };

    const deserializeFn = (axon: string): T[] => {
      return AxonSerializer.deserialize<T>(axon);
    };

    return {
      name,
      fields: Object.freeze(defs),
      serialize: serializeFn,
      deserialize: deserializeFn,
      serializeToUtf8: (items: readonly T[]) => encodeUtf8(serializeFn(items)),
      deserializeUtf8: (bytes: Uint8Array) => deserializeFn(decodeUtf8(bytes)),
    };
  }
}
