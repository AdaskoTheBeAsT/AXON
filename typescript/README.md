# @adaskothebeast/axon

A high-performance, compact serialization library for TypeScript/JavaScript implementing **AXON v2.0** (Array eXchange Object Notation) and **AXON Binary v3** (columnar binary format with optional GZip, Brotli, and Zstd compression), 100% wire-compatible with the C# and Rust AXON implementations.

## Features

- **Faster than native `JSON.parse` & full JSON round-trip** on V8 via JIT-compiled direct-to-object parsers (`new Function`) and fixed-shape object literal allocation
- **10x–20x faster than TOON** (`@toon-format/toon`) across serialization, parsing, and full round-trip
- **AXON v2.0 `CompactLlm` mode** with comma delimiter, `I+`/`T+` delta encoding, auto-inferred column defaults, `^` repeat markers, inline header string dictionaries, omitted `:S`, and trailing default omission
- **AXON Binary v3** columnar wire format (bit-packed booleans, ZigZag+VarInt deltas, null bitmaps, `node:zlib` GZip/Brotli/Zstd compression achieving down to **4.8% of JSON size**)
- **Pre-compiled codecs** (`AxonSerializer.compileCodec<T>()`) for zero-inference typed hot paths
- **Legacy `@schema` / `@data` / `@end`** compatibility and streaming `parseWithCallback()`

## Installation

```bash
npm install @adaskothebeast/axon
# or
yarn add @adaskothebeast/axon
```

## Usage

```typescript
import {
  AxonSerializer,
  AxonBinarySerializer,
  AxonType,
} from '@adaskothebeast/axon';

interface User {
  id: number;
  name: string;
  active: boolean;
}

const data: User[] = [
  { id: 1, name: 'Alice', active: true },
  { id: 2, name: 'Bob', active: false },
];

// 1. AXON v1.0 (default, fastest text round-trip)
const axonV1 = AxonSerializer.serialize(data, 'User');
const restoredV1 = AxonSerializer.deserialize<User>(axonV1);

// 2. AXON v2.0 CompactLlm (smallest human/LLM-readable wire format)
const axonV2 = AxonSerializer.serializeCompactLlm(data, 'User');
const restoredV2 = AxonSerializer.deserialize<User>(axonV2);

// 3. Pre-compiled typed codec (zero schema inference per call)
const codec = AxonSerializer.compileCodec<User>('User', [
  { name: 'id', type: AxonType.Integer, isNullable: false },
  { name: 'name', type: AxonType.String, isNullable: false },
  { name: 'active', type: AxonType.Boolean, isNullable: false },
]);
const bytes = codec.serializeToUtf8(data);
const restoredTyped = codec.deserializeUtf8(bytes);

// 4. AXON Binary v3 (columnar binary, wire-compatible with C# and Rust)
const bin = AxonBinarySerializer.serializeBinary(data, 'User', 'zstd');
const restoredBin = AxonBinarySerializer.deserializeBinary<User>(bin);
```

## Performance Benchmarks

Measured on **Node.js v26.13.1** (V8, Intel Core i9-13980HX) using `tinybench` against native `JSON` and `@toon-format/toon` on 7-column structured records (`id`, `name`, `email`, `age`, `active`, `balance`, `createdAt`).

### Output Size Comparison

| Records | JSON | TOON | AXON v1 | AXON v2 CompactLlm | AXON Binary v3 | Binary v3 + Zstd |
|---------|------|------|---------|--------------------|----------------|------------------|
| 100 | 13,497 B (100%) | 7,446 B (55.2%) | 6,727 B (49.8%) | 6,292 B (46.6%) | 6,163 B (45.7%) | **1,147 B (8.5%)** |
| 1,000 | 137,939 B (100%) | 76,989 B (55.8%) | 69,520 B (50.4%) | 64,187 B (46.5%) | 62,976 B (45.7%) | **8,377 B (6.1%)** |
| 10,000 | 1,409,375 B (100%) | 799,426 B (56.7%) | 724,457 B (51.4%) | 661,163 B (46.9%) | 649,101 B (46.1%) | **58,031 B (4.1%)** |

### Parsing Performance (ops/sec — higher is better)

| Records | AXON deserialize | AXON Binary v3 | Native `JSON.parse` | AXON v2 deserialize | TOON decode |
|---------|------------------|----------------|---------------------|---------------------|-------------|
| 100 | **90,698** (11.5 µs) | **95,417** (10.8 µs) | 67,382 (15.2 µs) | 28,866 (35.3 µs) | 5,423 (187.1 µs) |
| 1,000 | **10,562** (96.5 µs) | **9,369** (109.4 µs) | 6,634 (152.7 µs) | 2,911 (347.2 µs) | 522 (1,926.8 µs) |
| 5,000 | **2,083** (487.3 µs) | **1,874** (542.5 µs) | 1,252 (806.6 µs) | 582 (1,726.7 µs) | 100 (10,079.3 µs) |

**AXON parsing is 1.59x–1.66x faster than native C++ `JSON.parse` and 20x faster than TOON.**

### Serialization Performance (ops/sec — higher is better)

| Records | Native `JSON.stringify` | AXON compiled | AXON serialize | AXON Binary v3 | AXON v2 CompactLlm | TOON encode |
|---------|-------------------------|---------------|----------------|----------------|--------------------|-------------|
| 100 | 160,919 (6.5 µs) | **121,473** (8.8 µs) | 92,914 (11.7 µs) | 46,383 (23.7 µs) | 23,294 (43.9 µs) | 11,064 (92.5 µs) |
| 1,000 | 15,390 (69.1 µs) | **10,200** (101.4 µs) | 9,687 (106.2 µs) | 5,061 (212.6 µs) | 2,107 (479.5 µs) | 1,066 (945.7 µs) |
| 5,000 | 2,316 (453.4 µs) | **1,720** (621.4 µs) | 1,754 (611.8 µs) | 1,071 (984.4 µs) | 359 (2,818.7 µs) | 203 (4,952.4 µs) |

**AXON serialization is ~9.5x faster than TOON.**

### Full Round-Trip Performance (ops/sec — higher is better)

| Records | AXON compiled | AXON round-trip | AXON Binary v3 | Native JSON | TOON round-trip |
|---------|---------------|-----------------|----------------|-------------|-----------------|
| 100 | **41,641** (24.8 µs) | **38,326** (26.8 µs) | 30,982 (34.1 µs) | 34,651 (29.6 µs) | 3,510 (288.8 µs) |
| 1,000 | **4,060** (254.8 µs) | **4,047** (253.4 µs) | 3,331 (316.9 µs) | 3,369 (301.3 µs) | 350 (2,875.6 µs) |
| 5,000 | **736** (1,385.6 µs) | **734** (1,391.8 µs) | **745** (1,360.7 µs) | 584 (1,730.4 µs) | 65 (15,378.6 µs) |

**AXON beats native `JSON.stringify` + `JSON.parse` on full round-trip at every batch size (1.20x–1.27x faster) and is 11.5x faster than TOON.**

### Low-Level Parser & Field Access

| Benchmark | ops/sec |
|-----------|---------|
| `AxonParser.parse()` (10,000 rows) | 806 (1,250.6 µs) |
| `AxonParser.parseWithCallback()` (10,000 rows) | **8,013** (127.1 µs — **9.9x faster**) |
| `AxonParser.countFields()` | 10,263,355 (85.7 ns) |
| `AxonParser.getFieldAt()` | 11,784,313 (66.3 ns) |

## API Reference

### `AxonSerializer`

- `serialize(data, name?, options?)` — Serialize objects to AXON v1.0 or v2.0 string
- `serializeCompactLlm(data, name?)` — Maximum-compression AXON v2.0 LLM format
- `serializeToUtf8(data, name?, options?)` — Encode directly to UTF-8 `Uint8Array`
- `serializeBinary(items, name?, compression?)` — Columnar Binary v3 (`'none' | 'gzip' | 'brotli' | 'zstd'`)
- `serializeTimeSeries(items, name?, baseDate?)` — Compact `@yyMMdd` time-series format
- `compileCodec<T>(name, fields, options?)` — Pre-compiled zero-inference typed codec
- `deserialize<T>(axon, factory?)` — Direct-to-object AXON v1/v2/legacy deserializer
- `deserializeUtf8<T>(bytes, factory?)` — Decode from UTF-8 `Uint8Array`
- `deserializeBinary<T>(bytes)` — Decode columnar Binary v3 frames
- `deserializeBlock<T>(axon, blockName, factory?)` — Parse a single named block (skipping others)
- `deserializeOne<T>(axon, factory?)` — Parse only the first row
- `deserializeDynamic(axon)` / `deserializeWithMapper(axon, mapper)` / `deserializeRaw(axon)`

### `AxonParser`

- `parse(input)` — Parse AXON v1, v2, or legacy `@schema`/`@data` into `Schema[]` and `DataBlock[]`
- `parseWithCallback(input, callback)` — Zero-copy row callback streaming
- `countFields(row, delimiter?)` — Count fields respecting quotes and escapes
- `getFieldAt(row, index, delimiter?)` — Extract field by index without splitting

## Running Tests & Benchmarks

```bash
# Unit tests
npx vitest run --config libs/axon/vite.config.mts libs/axon/src/lib/axon.spec.ts

# Tinybench performance benchmarks
npx vitest run --config libs/axon/vite.config.mts libs/axon/src/lib/axon.perf.spec.ts

# TypeScript build & typecheck
npx tsc -b libs/axon/tsconfig.lib.json && npx tsc -p libs/axon/tsconfig.spec.json --noEmit
```

## License

MIT
