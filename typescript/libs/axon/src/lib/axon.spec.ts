import { AxonParser, AxonSerializer, AxonType, Schema, Row } from './axon.js';

interface TestUser {
  Id: number;
  Name: string;
  Active: boolean;
}

interface TestUserWithNullable {
  Id: number;
  Name: string;
  Age: number | null;
}

describe('AxonParser', () => {
  it('should parse simple block', () => {
    const axon = `\`User[2](id:I,name:S,active:B)
1|Alice|1
2|Bob|0
~`;
    const { schemas, dataBlocks } = AxonParser.parse(axon);

    expect(schemas).toHaveLength(1);
    expect(schemas[0].name).toBe('User');
    expect(schemas[0].fields).toHaveLength(3);

    expect(dataBlocks).toHaveLength(1);
    expect(dataBlocks[0].count).toBe(2);

    const rows = dataBlocks[0].rows;
    expect(rows[0].get('id')).toBe(1);
    expect(rows[0].get('name')).toBe('Alice');
    expect(rows[0].get('active')).toBe(true);

    expect(rows[1].get('id')).toBe(2);
    expect(rows[1].get('name')).toBe('Bob');
    expect(rows[1].get('active')).toBe(false);
  });

  it('should parse nullable fields', () => {
    const axon = `\`User[2](Id:I,Name:S,Age:I?)
1|Alice|30
2|Bob|_
~`;
    const { dataBlocks } = AxonParser.parse(axon);
    const rows = dataBlocks[0].rows;

    expect(rows[0].get('Age')).toBe(30);
    expect(rows[1].get('Age')).toBeNull();
  });

  it('should parse escaped strings', () => {
    const axon = `\`Data[1](value:S)
Hello\\|World\\nNewline
~`;
    const { dataBlocks } = AxonParser.parse(axon);
    expect(dataBlocks[0].rows[0].get('value')).toBe('Hello|World\nNewline');
  });

  it('should parse multiple blocks', () => {
    const axon = `\`User[1](Id:I,Name:S)
1|Alice
~
\`Order[1](Id:I,Total:F)
100|99.99
~`;
    const { schemas, dataBlocks } = AxonParser.parse(axon);

    expect(schemas).toHaveLength(2);
    expect(dataBlocks).toHaveLength(2);
    expect(dataBlocks[0].schemaName).toBe('User');
    expect(dataBlocks[1].schemaName).toBe('Order');
  });

  it('should count fields correctly', () => {
    expect(AxonParser.countFields('a|b|c')).toBe(3);
    expect(AxonParser.countFields('a|"b|c"|d')).toBe(3);
    expect(AxonParser.countFields('')).toBe(0);
  });

  it('should get field at index', () => {
    expect(AxonParser.getFieldAt('a|b|c', 0)).toBe('a');
    expect(AxonParser.getFieldAt('a|b|c', 1)).toBe('b');
    expect(AxonParser.getFieldAt('a|b|c', 2)).toBe('c');
    expect(AxonParser.getFieldAt('a|b|c', 3)).toBe('');
  });

  it('should parse with callback', () => {
    const axon = `\`Data[2](Id:I,Value:S)
1|Hello
2|World
~`;
    const results: string[] = [];
    AxonParser.parseWithCallback(axon, (schema, rowIndex, rowSpan) => {
      results.push(`${rowIndex}:${rowSpan}`);
    });
    expect(results).toEqual(['0:1|Hello', '1:2|World']);
  });

  it('should parse timestamps', () => {
    const axon = `\`Event[1](Id:I,CreatedAt:T)
1|2024-11-23T10:30:00.000Z
~`;
    const { dataBlocks } = AxonParser.parse(axon);
    const date = dataBlocks[0].rows[0].get('CreatedAt') as Date;
    expect(date).toBeInstanceOf(Date);
    expect(date.toISOString()).toBe('2024-11-23T10:30:00.000Z');
  });

  it('should parse floats and decimals', () => {
    const axon = `\`Numbers[1](Float:F,Decimal:D)
3.14159|123.456
~`;
    const { dataBlocks } = AxonParser.parse(axon);
    expect(dataBlocks[0].rows[0].get('Float')).toBeCloseTo(3.14159);
    expect(dataBlocks[0].rows[0].get('Decimal')).toBeCloseTo(123.456);
  });

  it('should handle fast integer parsing', () => {
    const axon = `\`Numbers[1](small:I,large:I,negative:I)
42|123456789|-987654
~`;
    const { dataBlocks } = AxonParser.parse(axon);
    expect(dataBlocks[0].rows[0].get('small')).toBe(42);
    expect(dataBlocks[0].rows[0].get('large')).toBe(123456789);
    expect(dataBlocks[0].rows[0].get('negative')).toBe(-987654);
  });
});

describe('AxonSerializer', () => {
  it('should serialize single object', () => {
    const user = { Id: 1, Name: 'Alice', Active: true };
    const result = AxonSerializer.serialize(user, 'User');

    expect(result).toContain('`User[1]');
    expect(result).toContain('Id:I');
    expect(result).toContain('Name:S');
    expect(result).toContain('Active:B');
    expect(result).toContain('1|Alice|1');
    expect(result).toContain('~');
  });

  it('should serialize array of objects', () => {
    const users = [
      { Id: 1, Name: 'Alice', Active: true },
      { Id: 2, Name: 'Bob', Active: false },
    ];
    const result = AxonSerializer.serialize(users, 'User');

    expect(result).toContain('`User[2]');
    expect(result).toContain('1|Alice|1');
    expect(result).toContain('2|Bob|0');
  });

  it('should escape special characters', () => {
    const data = { value: 'Hello|World\nNewline' };
    const result = AxonSerializer.serialize(data, 'Data');

    expect(result).toContain('Hello\\|World\\n');
  });

  it('should serialize nulls as underscores', () => {
    const data = { Id: 1, Name: null };
    const result = AxonSerializer.serialize(data, 'Data');

    expect(result).toContain('1|_');
  });

  it('should serialize timestamps', () => {
    const data = { Id: 1, CreatedAt: new Date('2024-11-23T10:30:00.000Z') };
    const result = AxonSerializer.serialize(data, 'Event');

    expect(result).toContain('2024-11-23T10:30:00.000Z');
  });

  it('should serialize time series with compact format', () => {
    const baseDate = new Date('2024-11-20T00:00:00.000Z');
    const data = [
      { Id: 1, Date: new Date('2024-11-20T00:00:00.000Z'), Value: 0.5 },
      { Id: 2, Date: new Date('2024-11-21T00:00:00.000Z'), Value: 0.75 },
      { Id: 3, Date: new Date('2024-11-23T00:00:00.000Z'), Value: -0.25 },
    ];
    const result = AxonSerializer.serializeTimeSeries(data, 'Metrics', baseDate);

    expect(result).toContain('@241120');
    expect(result).toContain('|0|');
    expect(result).toContain('|1|');
    expect(result).toContain('|3|');
  });

  it('should deserialize to objects', () => {
    const axon = `\`User[2](Id:I,Name:S,Active:B)
1|Alice|1
2|Bob|0
~`;
    const users = AxonSerializer.deserialize<TestUser>(axon);

    expect(users).toHaveLength(2);
    expect(users[0].Id).toBe(1);
    expect(users[0].Name).toBe('Alice');
    expect(users[0].Active).toBe(true);
    expect(users[1].Id).toBe(2);
    expect(users[1].Name).toBe('Bob');
    expect(users[1].Active).toBe(false);
  });

  it('should deserialize specific block', () => {
    const axon = `\`User[1](Id:I,Name:S)
1|Alice
~
\`Order[1](Id:I,Total:F)
100|99.99
~`;
    const users = AxonSerializer.deserializeBlock<TestUser>(axon, 'User');

    expect(users).toHaveLength(1);
    expect(users[0].Name).toBe('Alice');
  });

  it('should deserialize with custom mapper', () => {
    const axon = `\`Data[2](Id:I,Value:S)
1|Hello
2|World
~`;
    const results = AxonSerializer.deserializeWithMapper(
      axon,
      (row) => `${row.get('Id')}: ${row.get('Value')}`
    );

    expect(results).toHaveLength(2);
    expect(results[0]).toBe('1: Hello');
    expect(results[1]).toBe('2: World');
  });

  it('should deserialize dynamic', () => {
    const axon = `\`Test[2](Id:I,Name:S)
1|Alice
2|Bob
~`;
    const results = AxonSerializer.deserializeDynamic(axon);

    expect(results).toHaveLength(2);
    expect(results[0]['Id']).toBe(1);
    expect(results[0]['Name']).toBe('Alice');
  });

  it('should deserialize one', () => {
    const axon = `\`User[3](Id:I,Name:S)
1|Alice
2|Bob
3|Carol
~`;
    const user = AxonSerializer.deserializeOne<TestUser>(axon);

    expect(user).not.toBeNull();
    expect(user!.Id).toBe(1);
    expect(user!.Name).toBe('Alice');
  });

  it('should return null for empty data', () => {
    const axon = `\`User[0](Id:I,Name:S)
~`;
    const user = AxonSerializer.deserializeOne<TestUser>(axon);
    expect(user).toBeNull();
  });

  it('should handle nullable values', () => {
    const axon = `\`User[2](Id:I,Name:S,Age:I?)
1|Alice|30
2|Bob|_
~`;
    const users = AxonSerializer.deserialize<TestUserWithNullable>(axon);

    expect(users).toHaveLength(2);
    expect(users[0].Age).toBe(30);
    expect(users[1].Age).toBeNull();
  });

  it('should round-trip serialize/deserialize', () => {
    const original = [
      { Id: 1, Name: 'Alice', Active: true },
      { Id: 2, Name: 'Bob', Active: false },
    ];

    const axon = AxonSerializer.serialize(original, 'User');
    const restored = AxonSerializer.deserialize<TestUser>(axon);

    expect(restored).toHaveLength(2);
    expect(restored[0].Id).toBe(original[0].Id);
    expect(restored[0].Name).toBe(original[0].Name);
    expect(restored[0].Active).toBe(original[0].Active);
    expect(restored[1].Id).toBe(original[1].Id);
    expect(restored[1].Name).toBe(original[1].Name);
    expect(restored[1].Active).toBe(original[1].Active);
  });

  it('should handle case-insensitive block names', () => {
    const axon = `\`User[1](Id:I,Name:S)
1|Alice
~`;
    const users = AxonSerializer.deserializeBlock<TestUser>(axon, 'USER');

    expect(users).toHaveLength(1);
    expect(users[0].Name).toBe('Alice');
  });

  it('should return empty for non-existent block', () => {
    const axon = `\`User[1](Id:I,Name:S)
1|Alice
~`;
    const results = AxonSerializer.deserializeBlock<TestUser>(axon, 'NonExistent');
    expect(results).toHaveLength(0);
  });

  it('should deserialize raw', () => {
    const axon = `\`User[1](Id:I,Name:S)
1|Alice
~`;
    const { schemas, dataBlocks } = AxonSerializer.deserializeRaw(axon);

    expect(schemas).toHaveLength(1);
    expect(dataBlocks).toHaveLength(1);
  });
});

describe('Schema', () => {
  it('should provide O(1) field lookup', () => {
    const schema = new Schema('Test', [
      { name: 'Id', type: AxonType.Integer, isNullable: false },
      { name: 'Name', type: AxonType.String, isNullable: false },
    ]);

    expect(schema.getFieldIndex('Id')).toBe(0);
    expect(schema.getFieldIndex('Name')).toBe(1);
    expect(schema.getFieldIndex('Unknown')).toBe(-1);
  });
});

describe('Row', () => {
  it('should iterate over entries', () => {
    const schema = new Schema('Test', [
      { name: 'Id', type: AxonType.Integer, isNullable: false },
      { name: 'Name', type: AxonType.String, isNullable: false },
    ]);
    const { dataBlocks } = AxonParser.parse(`\`Test[1](Id:I,Name:S)
1|Alice
~`);
    const row = dataBlocks[0].rows[0];

    const entries = [...row];
    expect(entries).toHaveLength(2);
    expect(entries[0]).toEqual(['Id', 1]);
    expect(entries[1]).toEqual(['Name', 'Alice']);
  });

  it('should convert to object', () => {
    const { dataBlocks } = AxonParser.parse(`\`Test[1](Id:I,Name:S)
1|Alice
~`);
    const obj = dataBlocks[0].rows[0].toObject();

    expect(obj).toEqual({ Id: 1, Name: 'Alice' });
  });
});
