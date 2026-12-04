export enum AxonType {
  String = 'S',
  Integer = 'I',
  Float = 'F',
  Decimal = 'D',
  Boolean = 'B',
  Timestamp = 'T',
}

export interface FieldDefinition {
  readonly name: string;
  readonly type: AxonType;
  readonly isNullable: boolean;
}

export class Schema {
  readonly name: string;
  readonly fields: readonly FieldDefinition[];
  private readonly fieldIndex: Map<string, number>;

  constructor(name: string, fields: FieldDefinition[]) {
    this.name = name;
    this.fields = Object.freeze([...fields]);
    this.fieldIndex = new Map(fields.map((f, i) => [f.name, i]));
  }

  getFieldIndex(name: string): number {
    return this.fieldIndex.get(name) ?? -1;
  }
}

export type RowValues = (string | number | boolean | Date | null)[];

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
    for (let i = 0; i < this._values.length; i++) {
      obj[this.schema.fields[i].name] = this._values[i];
    }
    return obj;
  }
}

export class DataBlock {
  readonly schemaName: string;
  readonly schema: Schema;
  private readonly _rows: Row[] = [];

  constructor(schema: Schema) {
    this.schema = schema;
    this.schemaName = schema.name;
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
