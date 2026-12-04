import {
  AxonParseError,
  AxonType,
  DataBlock,
  FieldDefinition,
  Row,
  RowCallback,
  RowValues,
  Schema,
} from './types.js';

const DELIMITERS_REGEX = /[|"\\]/;

export class AxonParser {
  static parse(input: string): { schemas: Schema[]; dataBlocks: DataBlock[] } {
    const schemas: Schema[] = [];
    const dataBlocks: DataBlock[] = [];
    const lines = input.split(/\r?\n/);
    let i = 0;

    while (i < lines.length) {
      const line = lines[i].trim();
      if (!line || line[0] !== '`') {
        i++;
        continue;
      }

      const schema = this.parseHeader(line);
      const dataBlock = new DataBlock(schema);

      i++;
      while (i < lines.length) {
        const rowLine = lines[i].trim();
        i++;

        if (!rowLine) continue;
        if (rowLine[0] === '~') break;

        dataBlock.addRow(this.parseRow(rowLine, schema));
      }

      schemas.push(schema);
      dataBlocks.push(dataBlock);
    }

    return { schemas, dataBlocks };
  }

  static parseWithCallback(input: string, callback: RowCallback): void {
    const lines = input.split(/\r?\n/);
    let i = 0;

    while (i < lines.length) {
      const line = lines[i].trim();
      if (!line || line[0] !== '`') {
        i++;
        continue;
      }

      const schema = this.parseHeader(line);
      let rowIdx = 0;

      i++;
      while (i < lines.length) {
        const rowLine = lines[i].trim();
        i++;

        if (!rowLine) continue;
        if (rowLine[0] === '~') break;

        callback(schema, rowIdx++, rowLine);
      }
    }
  }

  static countFields(row: string): number {
    if (!row) return 0;

    let count = 1;
    let inStr = false;
    let esc = false;

    for (let i = 0; i < row.length; i++) {
      const c = row[i];

      if (esc) {
        esc = false;
        continue;
      }

      switch (c) {
        case '\\':
          esc = true;
          break;
        case '"':
          inStr = !inStr;
          break;
        case '|':
          if (!inStr) count++;
          break;
      }
    }

    return count;
  }

  static getFieldAt(row: string, fieldIndex: number): string {
    let cur = 0;
    let start = 0;
    let inStr = false;
    let esc = false;

    for (let i = 0; i < row.length; i++) {
      const c = row[i];

      if (esc) {
        esc = false;
        continue;
      }

      switch (c) {
        case '\\':
          esc = true;
          break;
        case '"':
          inStr = !inStr;
          break;
        case '|':
          if (!inStr) {
            if (cur === fieldIndex) {
              return row.slice(start, i);
            }
            cur++;
            start = i + 1;
          }
          break;
      }
    }

    return cur === fieldIndex ? row.slice(start) : '';
  }

  private static parseHeader(header: string): Schema {
    const h = header.slice(1);
    const bStart = h.indexOf('[');
    const name = h.slice(0, bStart);

    const pStart = h.indexOf('(');
    const cStart = h.indexOf('{');
    const ultra = cStart >= 0 && (pStart < 0 || cStart < pStart);
    const fStart = ultra ? cStart : pStart;
    const fEnd = ultra ? h.indexOf('}') : h.indexOf(')');

    if (fStart < 0 || fEnd < 0) {
      throw new AxonParseError(`Bad header: ${header}`);
    }

    const fieldsSpan = h.slice(fStart + 1, fEnd);
    const fields: FieldDefinition[] = [];
    const fieldParts = fieldsSpan.split(',');

    for (const fd of fieldParts) {
      const trimmed = fd.trim();
      if (!trimmed) continue;

      const colon = trimmed.indexOf(':');
      if (colon > 0) {
        const fn = trimmed.slice(0, colon);
        let ts = trimmed.slice(colon + 1);
        const nullable = ts.endsWith('?');
        if (nullable) {
          ts = ts.slice(0, -1);
        }
        fields.push({
          name: fn,
          type: this.parseType(ts),
          isNullable: nullable,
        });
      } else if (ultra) {
        fields.push({
          name: trimmed,
          type: AxonType.String,
          isNullable: true,
        });
      }
    }

    return new Schema(name, fields);
  }

  private static parseType(t: string): AxonType {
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

  private static parseRow(line: string, schema: Schema): RowValues {
    const fields = schema.fields;
    const row: RowValues = new Array(fields.length);
    let fi = 0;
    let buf = '';
    let inStr = false;
    let esc = false;
    let i = 0;

    while (i < line.length && fi < fields.length) {
      if (!inStr && !esc) {
        const fastEnd = this.findDelimiter(line, i);
        if (fastEnd > i) {
          buf += line.slice(i, fastEnd);
          i = fastEnd;
          continue;
        }
      }

      const c = line[i++];

      if (esc) {
        buf += this.unescapeChar(c);
        esc = false;
        continue;
      }

      switch (c) {
        case '\\':
          esc = true;
          break;
        case '"':
          inStr = !inStr;
          break;
        case '|':
          if (!inStr) {
            row[fi] = this.parseValue(buf, fields[fi]);
            fi++;
            buf = '';
          } else {
            buf += c;
          }
          break;
        default:
          buf += c;
      }
    }

    if (fi < fields.length) {
      row[fi] = this.parseValue(buf, fields[fi]);
    }

    return row;
  }

  private static findDelimiter(str: string, start: number): number {
    for (let i = start; i < str.length; i++) {
      const c = str[i];
      if (c === '|' || c === '"' || c === '\\') {
        return i;
      }
    }
    return str.length;
  }

  private static unescapeChar(c: string): string {
    switch (c) {
      case 'n':
        return '\n';
      case 't':
        return '\t';
      case 'r':
        return '\r';
      default:
        return c;
    }
  }

  private static parseValue(
    v: string,
    f: FieldDefinition
  ): string | number | boolean | Date | null {
    if (v === '_') {
      return null;
    }

    if (v === '') {
      return f.type === AxonType.String ? '' : null;
    }

    switch (f.type) {
      case AxonType.String:
        return v;
      case AxonType.Integer:
        return this.parseLongFast(v);
      case AxonType.Float:
      case AxonType.Decimal:
        return parseFloat(v);
      case AxonType.Boolean:
        return v === '1' || v === '+';
      case AxonType.Timestamp:
        return new Date(v);
      default:
        return v;
    }
  }

  private static parseLongFast(s: string): number {
    if (!s) return 0;

    let neg = false;
    let i = 0;

    if (s[0] === '-') {
      neg = true;
      i = 1;
    }

    let result = 0;
    const len = s.length;

    while (i + 4 <= len) {
      result =
        result * 10000 +
        (s.charCodeAt(i) - 48) * 1000 +
        (s.charCodeAt(i + 1) - 48) * 100 +
        (s.charCodeAt(i + 2) - 48) * 10 +
        (s.charCodeAt(i + 3) - 48);
      i += 4;
    }

    while (i < len) {
      result = result * 10 + (s.charCodeAt(i++) - 48);
    }

    return neg ? -result : result;
  }
}
