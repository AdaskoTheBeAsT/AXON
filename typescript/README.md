# @adaskothebeast/axon

A high-performance, compact serialization library for TypeScript/JavaScript. AXON (Array eXchange Object Notation) provides efficient binary-like compactness while remaining human-readable.

## Features

- **Compact output** - ~50% smaller than JSON
- **Fast serialization** - comparable to JSON.stringify
- **Type-aware** - supports strings, integers, floats, booleans, timestamps
- **Streaming support** - callback-based parsing for memory efficiency
- **Time series optimization** - compact format for temporal data

## Installation

```bash
npm install @adaskothebeast/axon
# or
yarn add @adaskothebeast/axon
```

## Usage

```typescript
import { AxonSerializer, AxonParser } from '@adaskothebeast/axon';

// Serialize
const data = [
  { id: 1, name: 'Alice', active: true },
  { id: 2, name: 'Bob', active: false },
];
const axon = AxonSerializer.serialize(data, 'User');

// Deserialize
const restored = AxonSerializer.deserialize(axon);
```

### Output Format

```
`User[2](id:I?,name:S?,active:B?)
1|Alice|1
2|Bob|0
~
```

## Performance Benchmarks

Benchmarks comparing AXON vs JSON vs [TOON](https://toonformat.dev/) (Token-Oriented Object Notation).

### Output Size Comparison

| Records | JSON Size | AXON Size | TOON Size | AXON % | TOON % |
|---------|-----------|-----------|-----------|--------|--------|
| 100     | 13,503    | 6,733     | 7,452     | 49.9%  | 55.2%  |
| 1,000   | 137,955   | 69,536    | 77,005    | 50.4%  | 55.8%  |
| 10,000  | 1,409,441 | 724,523   | 799,492   | 51.4%  | 56.7%  |

**AXON achieves ~50% compression vs JSON, outperforming TOON's ~56%.**

### Serialization Performance (ops/sec)

| Records | JSON.stringify | AXON serialize | TOON encode |
|---------|----------------|----------------|-------------|
| 100     | 61,435         | 34,932         | 10,683      |
| 1,000   | 5,147          | 3,180          | 979         |
| 5,000   | 889            | 547            | 179         |

**AXON is ~1.8x slower than native JSON but ~3x faster than TOON.**

### Parsing Performance (ops/sec)

| Records | JSON.parse | AXON deserialize | TOON decode |
|---------|------------|------------------|-------------|
| 100     | 41,637     | 18,190           | 4,674       |
| 1,000   | 4,145      | 1,820            | 463         |
| 5,000   | 790        | 356              | 90          |

**AXON is ~2.2x slower than native JSON but ~4x faster than TOON.**

### Round-trip Performance (ops/sec)

| Records | JSON | AXON | TOON |
|---------|------|------|------|
| 100     | 24,043 | 11,430 | 3,231 |
| 1,000   | 2,238 | 1,136 | 311 |
| 5,000   | 422 | 199 | 59 |

### Parser API Comparison (10,000 records)

| API | ops/sec |
|-----|---------|
| `AxonParser.parse()` | 532 |
| `AxonParser.parseWithCallback()` | 5,019 |

**Callback API is ~9.4x faster** by avoiding object allocation overhead.

### Field Access Performance

| Method | ops/sec |
|--------|---------|
| `countFields()` | 9,566,118 |
| `getFieldAt()` | 10,852,262 |

## Format Sample

Given this data:
```json
[
  {"id": 1, "name": "Alice", "email": "alice@test.com", "age": 30, "active": true},
  {"id": 2, "name": "Bob", "email": "bob@test.com", "age": 25, "active": false}
]
```

**JSON** (352 bytes):
```json
[{"id":1,"name":"Alice","email":"alice@test.com","age":30,"active":true},{"id":2,"name":"Bob","email":"bob@test.com","age":25,"active":false}]
```

**AXON** (192 bytes, 54% of JSON):
```
`User[2](id:I?,name:S?,email:S?,age:I?,active:B?)
1|Alice|alice@test.com|30|1
2|Bob|bob@test.com|25|0
~
```

**TOON** (180 bytes, 51% of JSON):
```
[2]{id,name,email,age,active}:
  1,Alice,alice@test.com,30,true
  2,Bob,bob@test.com,25,false
```

## API Reference

### AxonSerializer

- `serialize(data, name?)` - Serialize objects to AXON string
- `serializeTimeSeries(data, name?, baseDate?)` - Compact time series format
- `deserialize(axon)` - Parse AXON to objects
- `deserializeBlock(axon, blockName)` - Parse specific block
- `deserializeOne(axon)` - Parse single object
- `deserializeDynamic(axon)` - Parse to dynamic objects

### AxonParser

- `parse(input)` - Parse to schemas and data blocks
- `parseWithCallback(input, callback)` - Streaming parse (memory efficient)
- `countFields(row)` - Count fields in a row
- `getFieldAt(row, index)` - Get field value by index

## Building

```bash
nx build axon
```

## Running Tests

```bash
nx test axon
```

## License

MIT
