export enum AxonType {
  String = 'S',
  Integer = 'I',
  Float = 'F',
  Decimal = 'D',
  Boolean = 'B',
  Timestamp = 'T',
}

export type AxonDelimiter = '|' | ',' | '\t';

export type AxonCompression = 'none' | 'gzip' | 'brotli' | 'zstd';

export interface FieldDefinition {
  readonly name: string;
  readonly type: AxonType;
  readonly isNullable: boolean;
  readonly defaultValue?: string;
  readonly dictionary?: readonly string[];
  readonly isDelta?: boolean;
}

export interface SchemaOptions {
  readonly delimiter?: AxonDelimiter;
  readonly version?: 1 | 2;
  readonly baseDate?: Date;
  readonly rowCountHint?: number;
}

export class Schema {
  readonly name: string;
  readonly fields: readonly FieldDefinition[];
  readonly delimiter: AxonDelimiter;
  readonly version: 1 | 2;
  readonly baseDate?: Date;
  readonly rowCountHint?: number;
  readonly headerKey: string;
  private readonly fieldIndex: Map<string, number>;

  constructor(name: string, fields: FieldDefinition[], options?: SchemaOptions) {
    this.name = name;
    this.fields = Object.freeze([...fields]);
    this.delimiter = options?.delimiter ?? '|';
    this.version = options?.version ?? 1;
    this.baseDate = options?.baseDate;
    this.rowCountHint = options?.rowCountHint;
    this.fieldIndex = new Map(fields.map((f, i) => [f.name, i]));
    this.headerKey =
      name +
      '|' +
      this.delimiter +
      '|' +
      this.version +
      '|' +
      fields
        .map(
          (f) =>
            f.name +
            ':' +
            f.type +
            (f.isDelta ? '+' : '') +
            (f.isNullable ? '?' : '') +
            (f.defaultValue !== undefined ? '=' + f.defaultValue : '') +
            (f.dictionary ? '[' + f.dictionary.length + ']' : '')
        )
        .join(',');
  }

  getFieldIndex(name: string): number {
    return this.fieldIndex.get(name) ?? -1;
  }
}

export type AxonCellValue = string | number | boolean | Date | null;

export type RowValues = AxonCellValue[];

export class Row implements Iterable<[string, unknown]> {
  readonly _values: RowValues;

  constructor(
    private readonly schema: Schema,
    values: RowValues
  ) {
    this._values = values;
  }

  get count(): number {
    return this._values.length;
  }

  get(key: string): unknown {
    const idx = this.schema.getFieldIndex(key);
    return idx >= 0 && idx < this._values.length ? this._values[idx] : null;
  }

  has(key: string): boolean {
    return this.schema.getFieldIndex(key) >= 0;
  }

  *[Symbol.iterator](): Iterator<[string, unknown]> {
    for (let i = 0; i < this._values.length; i++) {
      yield [this.schema.fields[i].name, this._values[i]];
    }
  }

  toObject(): Record<string, unknown> {
    const obj: Record<string, unknown> = {};
    const fields = this.schema.fields;
    const vals = this._values;
    for (let i = 0; i < vals.length; i++) {
      obj[fields[i].name] = vals[i];
    }
    return obj;
  }
}

export class DataBlock {
  readonly schemaName: string;
  readonly schema: Schema;
  private readonly _rows: Row[];

  constructor(schema: Schema, initialRows?: Row[]) {
    this.schema = schema;
    this.schemaName = schema.name;
    this._rows = initialRows ?? [];
  }

  get count(): number {
    return this._rows.length;
  }

  get rows(): Row[] {
    return this._rows;
  }

  addRow(row: RowValues): void {
    this._rows.push(new Row(this.schema, row));
  }

  getRawRow(index: number): RowValues | undefined {
    return this._rows[index]?._values;
  }
}

export class AxonParseError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'AxonParseError';
  }
}

export type RowCallback = (
  schema: Schema,
  rowIndex: number,
  rowSpan: string
) => void;

export interface AxonSerializerOptions {
  readonly delimiter?: AxonDelimiter;
  readonly autoColumnDefaults?: boolean;
  readonly enableRepeatMarker?: boolean;
  readonly enableDeltaIntegers?: boolean;
  readonly enableMultiColumnTimestamps?: boolean;
  readonly enableColumnDictionaries?: boolean;
  readonly omitDefaultStringType?: boolean;
  readonly omitTrailingDefaults?: boolean;
  readonly strict?: boolean;
}

export const COMPACT_LLM_OPTIONS: Readonly<AxonSerializerOptions> = Object.freeze({
  delimiter: ',',
  autoColumnDefaults: true,
  enableRepeatMarker: true,
  enableDeltaIntegers: true,
  enableMultiColumnTimestamps: true,
  enableColumnDictionaries: true,
  omitDefaultStringType: true,
  omitTrailingDefaults: true,
});

export interface AxonSchemaField {
  readonly name: string;
  readonly type: AxonType;
  readonly isNullable?: boolean;
}

export interface AxonCompiledCodec<T extends object> {
  readonly name: string;
  readonly fields: readonly FieldDefinition[];
  serialize(items: readonly T[]): string;
  deserialize(axon: string): T[];
  serializeToUtf8(items: readonly T[]): Uint8Array;
  deserializeUtf8(bytes: Uint8Array): T[];
}
