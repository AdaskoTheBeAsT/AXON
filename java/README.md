# AXON - Java 21/25 Implementation (v2.0 + Columnar Binary v3)

High-performance, zero-dependency, zero-regex AXON v1.0, v2.0 (`CompactLlm`), legacy `@schema`/`@data`, and Columnar Binary v3 (with optional GZip compression) parser and serializer for Java 21+.

100% wire-compatible with the C#, Rust, TypeScript, and C++ AXON implementations.

## Features

- **Zero-regex single-pass parser (`AxonParser`)**: Direct index-based scanning with zero intermediate line-split arrays and zero-allocation scalar range parsers.
- **Full format compatibility**:
  - Legacy `@schema Name ... @end` + `@data Name[N] ... @end`
  - Standard AXON v1 headers: `` `Name[N](col:I,col2:S) ``, `` `Name[N]{col:I,col2:S} ``, `Name[N,delim]{...}` (`|`, `,`, `\t`, `;`)
  - Compact AXON v2.0 headers: `` `Name[N,v2@yyMMdd](id:I+,name,dept[Eng,Ops]=0,active:B=1,ts:T+) ``
- **Full AXON v2.0 `CompactLlm` Serializer (`AxonSerializer`)**:
  - Automatic `@yyMMdd` base date across timestamp columns
  - Automatic `I+` integer deltas (with implicit `+1` omission) and `T+` second deltas
  - Automatic inline `[dict]` string dictionaries + `=default` column defaults (Boyer-Moore majority vote)
  - `^` repeat markers, omitted `:S`, leading-zero trimming, and trailing default omission
- **Columnar Binary v3 (`AxonBinarySerializer`)**:
  - Frame header `0x03`, flags (`0=None`, `1=GZip`, `0x04=HAS_ROW_NULLS`), optional `VarUInt32` + GZip body
  - Column-major typed streams: `String` (`VarUInt32`+UTF-8), `Int32` (ZigZag32 delta), `Int64` (ZigZag64 delta), `Double` / `Float` (LE IEEE-754), `Boolean` (bit-packed LSB-first), `DateTime` (.NET ticks / whole-second ZigZag64 deltas), `Decimal` (.NET 16-byte little-endian)
  - Supports reading C#/Rust GZip payloads (`compCode=2`) and extended .NET column types seamlessly
- **Java 21/25 Records** with backwards-compatible constructors (`FieldDefinition(name, type, isNullable)` and `Schema(name, fields)`).

## Usage

### Parsing (Legacy, v1, and v2.0)

```java
import axon.*;

String axonV2 = """
    `User[3,v2@250115](id:I+,name,dept[Engineering,Operations]=0,active:B=1,ts:T+)
    101,Alice,,,09:00:00
    ,Bob,1,0,3600
    ,Carol,,,,
    ~
    """;

ParseResult result = AxonParser.parse(axonV2);
for (var row : result.firstDataBlock().rows()) {
    System.out.println(row);
}
```

### Serializing (v1, v2.0 CompactLlm, and Columnar Binary v3)

```java
import axon.*;

String v1Text = AxonSerializer.serialize(schema, rows);
String v2Text = AxonSerializer.serializeCompactLlm(schema, rows);

// Columnar Binary v3 (uncompressed or GZip)
byte[] binRaw = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.NONE);
byte[] binGzip = AxonBinarySerializer.serializeBinary(schema, rows, AxonBinarySerializer.Compression.GZIP);

ParseResult decoded = AxonBinarySerializer.deserializeBinary(binGzip);
```

## Build & Run

### Direct `javac` / `java` (Zero Dependencies — Java 21/25)

```bash
# Compile main sources and tests with all lint warnings enabled
javac --release 21 -Xlint:all -Werror -d target/classes src/main/java/axon/*.java
javac --release 21 -Xlint:all -Werror -cp target/classes -d target/test-classes src/test/java/axon/*.java

# Run example
java -cp target/classes axon.Example

# Run test suite & 1,000-row Employee benchmark
java -cp "target/classes:target/test-classes" axon.AxonTest      # Linux / macOS
java -cp "target/classes;target/test-classes" axon.AxonTest      # Windows
```

### Maven

```bash
mvn clean package
mvn exec:java -Dexec.mainClass="axon.Example"
```

## Type Mappings

| AXON Type | Code | Java Type | Binary v3 Kind |
|-----------|------|-----------|----------------|
| `STRING` | `S` | `String` | `1` (String) |
| `INTEGER` | `I` | `Long` | `2` (Int32 delta) / `3` (Int64 delta) |
| `FLOAT` | `F` | `Double` | `4` (Double LE) / `5` (Float LE) |
| `DECIMAL` | `D` | `BigDecimal` | `8` (.NET 16-byte Decimal) |
| `BOOLEAN` | `B` | `Boolean` | `6` (Bit-packed LSB-first) |
| `TIMESTAMP` | `T` | `Instant` / `OffsetDateTime` / `LocalDateTime` | `7` (.NET Ticks / Whole Seconds delta) |
| Nullable | `?` | `null` (`_` in text, bitmask in binary) | `COL_FLAG_HAS_NULLS` (`0x01`) |

## Benchmarks (OpenJDK 25.0.5.1 — 1,000 Employee Rows, 9 Columns)

Measured with `axon.AxonTest` (150 warmup iterations, 500 timed iterations):

### Payload Sizes

| Format | Bytes | Relative Size | Savings vs v1 |
|--------|------:|--------------:|--------------:|
| AXON v1 Text | 93,140 B | 100.0% | — |
| AXON v2.0 CompactLlm | 59,101 B | 63.5% | **-36.5%** |
| Binary v3 (Uncompressed) | 74,981 B | 80.5% | **-19.5%** |
| Binary v3 (GZip) | 4,987 B | 5.4% | **-94.6%** |

### Throughput

| Operation | Avg Time | Throughput (rows/s) | Bandwidth (MB/s) |
|-----------|---------:|--------------------:|-----------------:|
| AXON v1 Serialize | 296.7 us | 3,370,026 | 299.3 |
| AXON v1 Parse | 184.8 us | 5,410,816 | 480.6 |
| AXON v2.0 CompactLlm Serialize | 429.5 us | 2,328,424 | 131.2 |
| AXON v2.0 CompactLlm Parse | 267.4 us | 3,739,179 | 210.8 |
| Binary v3 (None) Serialize | 115.3 us | 8,671,869 | 620.1 |
| Binary v3 (None) Deserialize | 100.4 us | 9,961,429 | 712.3 |
| Binary v3 (GZip) Serialize | 505.3 us | 1,978,982 | 9.4 |
| Binary v3 (GZip) Deserialize | 154.7 us | 6,463,238 | 30.7 |
