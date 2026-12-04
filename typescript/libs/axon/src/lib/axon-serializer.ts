import { AxonParser } from './axon-parser.js';
import { AxonType, DataBlock, Row, Schema } from './types.js';

interface FieldMeta {
  readonly name: string;
  readonly code: AxonType;
  readonly nullable: boolean;
  readonly get: (obj: unknown) => unknown;
  readonly set?: (obj: unknown, value: unknown) => void;
}

interface TypeMeta {
  readonly fields: FieldMeta[];
}

const ESCAPE_REGEX = /[|\\'\n\r\t"]/;
const typeCache = new Map<string, TypeMeta>();
const MS_PER_DAY = 24 * 60 * 60 * 1000;

function getTypeCode(value: unknown): AxonType {
  if (value === null || value === undefined) return AxonType.String;
  if (typeof value === 'string') return AxonType.String;
  if (typeof value === 'number') return Number.isInteger(value) ? AxonType.Integer : AxonType.Float;
  if (typeof value === 'boolean') return AxonType.Boolean;
  if (value instanceof Date) return AxonType.Timestamp;
  return AxonType.String;
}

function getMeta(sample: object): TypeMeta {
  const keys = Object.keys(sample);
  const cacheKey = keys.join('|');

  let meta = typeCache.get(cacheKey);
  if (meta) return meta;

  const fields: FieldMeta[] = keys.map((key) => ({
    name: key,
    code: getTypeCode((sample as Record<string, unknown>)[key]),
    nullable: true,
    get: (obj: unknown) => (obj as Record<string, unknown>)[key],
    set: (obj: unknown, value: unknown) => {
      (obj as Record<string, unknown>)[key] = value;
    },
  }));

  meta = { fields };
  typeCache.set(cacheKey, meta);
  return meta;
}

function writeEscaped(s: string): string {
  if (!ESCAPE_REGEX.test(s)) {
    return s;
  }

  let result = '';
  for (let i = 0; i < s.length; i++) {
    const c = s[i];
    switch (c) {
      case '\\':
        result += '\\\\';
        break;
      case '|':
        result += '\\|';
        break;
      case '\n':
        result += '\\n';
        break;
      case '\r':
        result += '\\r';
        break;
      case '\t':
        result += '\\t';
        break;
      case '"':
        result += '\\"';
        break;
      default:
        result += c;
    }
  }
  return result;
}

function writeValue(v: unknown, code: AxonType): string {
  if (v === null || v === undefined) {
    return '_';
  }

  switch (code) {
    case AxonType.String:
      return writeEscaped(String(v));
    case AxonType.Integer:
      return String(Math.trunc(Number(v)));
    case AxonType.Float:
    case AxonType.Decimal:
      return String(Number(v));
    case AxonType.Boolean:
      return v ? '1' : '0';
    case AxonType.Timestamp:
      if (v instanceof Date) {
        return v.toISOString();
      }
      return new Date(v as string | number).toISOString();
    default:
      return writeEscaped(String(v));
  }
}

function writeValueCompact(v: unknown, code: AxonType): string {
  if (v === null || v === undefined) {
    return '_';
  }

  switch (code) {
    case AxonType.String:
      return writeEscaped(String(v));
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
      const pad2 = (n: number) => n.toString().padStart(2, '0');
      const yy = (d.getUTCFullYear() % 100).toString().padStart(2, '0');
      const MM = pad2(d.getUTCMonth() + 1);
      const dd = pad2(d.getUTCDate());
      if (
        d.getUTCHours() === 0 &&
        d.getUTCMinutes() === 0 &&
        d.getUTCSeconds() === 0
      ) {
        return `${yy}${MM}${dd}`;
      }
      const HH = pad2(d.getUTCHours());
      const mm = pad2(d.getUTCMinutes());
      const ss = pad2(d.getUTCSeconds());
      return `${yy}${MM}${dd}${HH}${mm}${ss}`;
    }
    default:
      return writeEscaped(String(v));
  }
}

function writeHeader(
  name: string,
  count: number,
  meta: TypeMeta,
  baseDate?: Date
): string {
  let header = '`' + name + '[' + count;

  if (baseDate) {
    const yy = (baseDate.getUTCFullYear() % 100).toString().padStart(2, '0');
    const MM = (baseDate.getUTCMonth() + 1).toString().padStart(2, '0');
    const dd = baseDate.getUTCDate().toString().padStart(2, '0');
    header += '@' + yy + MM + dd;
  }

  header += '](';

  const fieldDefs = meta.fields.map((f) => {
    let fd = f.name + ':' + f.code;
    if (f.nullable) fd += '?';
    return fd;
  });

  header += fieldDefs.join(',') + ')\n';
  return header;
}

function writeRow(item: unknown, meta: TypeMeta): string {
  if (item === null || item === undefined) {
    return meta.fields.map(() => '_').join('|') + '\n';
  }

  const values = meta.fields.map((f) => writeValue(f.get(item), f.code));
  return values.join('|') + '\n';
}

function createTimeSeriesRowWriter(
  meta: TypeMeta,
  tsField: FieldMeta | undefined,
  baseDate: Date
): (item: unknown) => string {
  const baseDayStart = Date.UTC(
    baseDate.getUTCFullYear(),
    baseDate.getUTCMonth(),
    baseDate.getUTCDate()
  );

  return (item: unknown): string => {
    if (item === null || item === undefined) {
      return meta.fields.map(() => '_').join('|') + '\n';
    }

    const values = meta.fields.map((f) => {
      const v = f.get(item);
      if (f === tsField && v !== null && v !== undefined) {
        const d = v instanceof Date ? v : new Date(v as string | number);
        const startOfDay = Date.UTC(
          d.getUTCFullYear(),
          d.getUTCMonth(),
          d.getUTCDate()
        );
        const days = Math.floor((startOfDay - baseDayStart) / MS_PER_DAY);
        return String(days);
      }
      return writeValueCompact(v, f.code);
    });

    return values.join('|') + '\n';
  };
}

function convertValue(value: unknown, targetType: string): unknown {
  if (value === null || value === undefined) return null;

  switch (targetType) {
    case 'number':
      if (typeof value === 'number') return value;
      return Number(value);
    case 'string':
      if (typeof value === 'string') return value;
      return String(value);
    case 'boolean':
      if (typeof value === 'boolean') return value;
      return !!value;
    case 'Date':
      if (value instanceof Date) return value;
      return new Date(value as string | number);
    default:
      return value;
  }
}

export class AxonSerializer {
  static serialize<T extends object>(
    value: T | T[],
    name?: string
  ): string {
    if (value === null || value === undefined) {
      return '';
    }

    const items = Array.isArray(value) ? value : [value];
    if (items.length === 0) {
      return '';
    }

    const sample = items.find((x) => x != null);
    if (!sample) return '';

    const meta = getMeta(sample);
    const blockName = name ?? 'Data';

    let result = writeHeader(blockName, items.length, meta);

    for (const item of items) {
      result += writeRow(item, meta);
    }

    result += '~';
    return result;
  }

  static serializeTo<T extends object>(
    value: T | T[],
    output: string[],
    name?: string
  ): void {
    if (value === null || value === undefined) {
      return;
    }

    const items = Array.isArray(value) ? value : [value];
    if (items.length === 0) {
      return;
    }

    const sample = items.find((x) => x != null);
    if (!sample) return;

    const meta = getMeta(sample);
    const blockName = name ?? 'Data';

    output.push(writeHeader(blockName, items.length, meta));

    for (const item of items) {
      output.push(writeRow(item, meta));
    }

    output.push('~');
  }

  static serializeTimeSeries<T extends object>(
    items: T[],
    name?: string,
    baseDate?: Date
  ): string {
    if (!items || items.length === 0) {
      return '';
    }

    const sample = items.find((x) => x != null);
    if (!sample) return '';

    const meta = getMeta(sample);
    const tsField = meta.fields.find((f) => f.code === AxonType.Timestamp);

    let effectiveBase: Date;
    if (baseDate) {
      effectiveBase = baseDate;
    } else if (tsField) {
      const v = tsField.get(items[0]);
      if (v instanceof Date) {
        effectiveBase = new Date(
          Date.UTC(v.getUTCFullYear(), v.getUTCMonth(), v.getUTCDate())
        );
      } else if (v) {
        const d = new Date(v as string | number);
        effectiveBase = new Date(
          Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate())
        );
      } else {
        effectiveBase = new Date();
        effectiveBase.setUTCHours(0, 0, 0, 0);
      }
    } else {
      effectiveBase = new Date();
      effectiveBase.setUTCHours(0, 0, 0, 0);
    }

    const blockName = name ?? 'Data';
    let result = writeHeader(blockName, items.length, meta, effectiveBase);

    const rowWriter = createTimeSeriesRowWriter(meta, tsField, effectiveBase);
    for (const item of items) {
      result += rowWriter(item);
    }

    result += '~';
    return result;
  }

  static serializeTimeSeriesTo<T extends object>(
    items: T[],
    output: string[],
    name?: string,
    baseDate?: Date
  ): void {
    if (!items || items.length === 0) {
      return;
    }

    const sample = items.find((x) => x != null);
    if (!sample) return;

    const meta = getMeta(sample);
    const tsField = meta.fields.find((f) => f.code === AxonType.Timestamp);

    let effectiveBase: Date;
    if (baseDate) {
      effectiveBase = baseDate;
    } else if (tsField) {
      const v = tsField.get(items[0]);
      if (v instanceof Date) {
        effectiveBase = new Date(
          Date.UTC(v.getUTCFullYear(), v.getUTCMonth(), v.getUTCDate())
        );
      } else if (v) {
        const d = new Date(v as string | number);
        effectiveBase = new Date(
          Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate())
        );
      } else {
        effectiveBase = new Date();
        effectiveBase.setUTCHours(0, 0, 0, 0);
      }
    } else {
      effectiveBase = new Date();
      effectiveBase.setUTCHours(0, 0, 0, 0);
    }

    const blockName = name ?? 'Data';
    output.push(writeHeader(blockName, items.length, meta, effectiveBase));

    const rowWriter = createTimeSeriesRowWriter(meta, tsField, effectiveBase);
    for (const item of items) {
      output.push(rowWriter(item));
    }

    output.push('~');
  }

  static deserialize<T extends object>(
    axon: string,
    factory?: () => T
  ): T[] {
    const { dataBlocks } = AxonParser.parse(axon);
    const result: T[] = [];

    for (const block of dataBlocks) {
      for (const row of block.rows) {
        result.push(this.mapToObject<T>(row, block.schema, factory));
      }
    }

    return result;
  }

  static deserializeBlock<T extends object>(
    axon: string,
    blockName: string,
    factory?: () => T
  ): T[] {
    const { dataBlocks } = AxonParser.parse(axon);
    const block = dataBlocks.find(
      (b) => b.schemaName.toLowerCase() === blockName.toLowerCase()
    );

    if (!block) {
      return [];
    }

    const result: T[] = [];
    for (const row of block.rows) {
      result.push(this.mapToObject<T>(row, block.schema, factory));
    }

    return result;
  }

  static deserializeWithMapper<T>(
    axon: string,
    mapper: (row: Row) => T
  ): T[] {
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
    const { dataBlocks } = AxonParser.parse(axon);
    const result: Record<string, unknown>[] = [];

    for (const block of dataBlocks) {
      for (const row of block.rows) {
        result.push(row.toObject());
      }
    }

    return result;
  }

  static deserializeOne<T extends object>(
    axon: string,
    factory?: () => T
  ): T | null {
    const { dataBlocks } = AxonParser.parse(axon);
    if (dataBlocks.length === 0 || dataBlocks[0].count === 0) {
      return null;
    }

    return this.mapToObject<T>(
      dataBlocks[0].rows[0],
      dataBlocks[0].schema,
      factory
    );
  }

  static deserializeRaw(axon: string): {
    schemas: Schema[];
    dataBlocks: DataBlock[];
  } {
    return AxonParser.parse(axon);
  }

  private static mapToObject<T extends object>(
    row: Row,
    schema: Schema,
    factory?: () => T
  ): T {
    const obj = factory ? factory() : ({} as T);

    for (const field of schema.fields) {
      const value = row.get(field.name);
      if (value !== null && value !== undefined) {
        (obj as Record<string, unknown>)[field.name] = value;
      }
    }

    return obj;
  }
}
