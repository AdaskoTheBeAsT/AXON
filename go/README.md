# AXON - Go 1.23 Implementation

Zero-dependency Go 1.23 implementation of AXON v1, AXON v2.0 (`CompactLlm`), legacy `@schema/@data`, and wire-compatible Columnar Binary v3 (with native `compress/gzip` framing).

## Features

- Single-pass, zero-regex index-based parser supporting:
  - AXON v1 compact headers (`` `Name[N](...) ``, `` `Name[N]{...} ``, custom delimiters `|`, `,`, `\t`, `;`)
  - AXON v2.0 `CompactLlm` (`v2@yyMMdd`, `I+`/`T+` delta encoding, `[dict]` inline dictionaries, `=default` value elision, `^` repeat markers, trailing default omission)
  - Legacy `@schema` / `@data` / `@end` blocks
  - Full string escaping (`\"`, `\\`, `\n`, `\r`, `\t`, active delimiter) and ISO-8601 / compact relative timestamps
- AXON v1 serializer (`Serialize`) and v2.0 `CompactLlm` auto-optimizing serializer (`SerializeCompactLlm`)
- Wire-compatible Columnar Binary v3 encoder & decoder (`SerializeBinary`, `DeserializeBinary`):
  - `0x03` header, `HAS_ROW_NULLS` bitmap, per-column validity bitmaps
  - Bit-packed LSB-first booleans, LE IEEE-754 float32/float64, 16-byte .NET decimals
  - ZigZag64 + VarUInt64 delta encoding for integers and .NET-tick / whole-second timestamps
  - Native `CompressionNone` and `CompressionGZip` via Go standard library

## Usage

```go
import (
    "fmt"
    "log"

    "github.com/axon/axon"
)

res, err := axon.Parse("Events[2,v2@250301]{id:I+,name:S,dept:S[Eng,Ops]=0,active:B=1,ts:T+}\n10,Alice,,,08:00:00\n,Bob,1,0,3600\n~\n")
if err != nil {
    log.Fatal(err)
}
fmt.Println(res.DataBlocks[0].Rows)

// Serialize as AXON v2.0 CompactLlm
v2, err := axon.SerializeCompactLlm(res.Schemas[0], res.DataBlocks[0].Rows)

// Serialize / Deserialize as Columnar Binary v3 with GZip
bin, err := axon.SerializeBinary(res.Schemas[0], res.DataBlocks[0].Rows, axon.CompressionGZip)
decoded, err := axon.DeserializeBinary(bin)
```

## Build, Test & Benchmark

```bash
# Run unit tests
go test -v ./axon

# Run benchmarks
go test -bench=. -benchmem ./axon

# Run example
go run ./example
```

## Measured Benchmarks (`go1.27.4 windows/amd64`, i9-13980HX)

1,000 Employees × 7 columns (`map[string]any` dynamic API):

| Operation | Mean | Allocated | Allocs/op |
|-----------|-----:|----------:|----------:|
| **AXON Binary v3 Encode** | **176.49 µs** | 196.7 KB | 4 |
| **AXON v1 Serialize** | **287.60 µs** | 130.1 KB | 3,002 |
| **AXON Binary v3 Decode** | **369.36 µs** | 493.1 KB | 11,013 |
| **AXON v1 Parse** | **400.80 µs** | 434.1 KB | 8,012 |
| **AXON v2 CompactLlm Parse** | **502.35 µs** | 466.7 KB | 10,021 |
| **AXON v2 CompactLlm Serialize** | **683.26 µs** | 746.4 KB | 6,994 |

## Type Mappings

| AXON Type | Go Type | Binary v3 Wire Kind |
|-----------|---------|---------------------|
| `S` | `string` | `1` (UTF-8 `VarUInt32` + bytes) |
| `I` | `int64` | `3` (ZigZag64 delta) |
| `F` | `float64` | `4` (LE IEEE-754 float64) |
| `D` | `float64` | `8` (16-byte .NET Decimal) |
| `B` | `bool` | `6` (LSB-first bit-packed) |
| `T` | `time.Time` | `7` (.NET ticks / whole-sec ZigZag64 delta) |
| `?` (nullable) | `any` (`nil` for `_`) | Per-column null bitmask (`0x01`) |

## API Summary

- `Parse(input string) (*ParseResult, error)`
- `Serialize(schema Schema, rows []map[string]any) (string, error)`
- `SerializeCompactLlm(schema Schema, rows []map[string]any) (string, error)`
- `SerializeBinary(schema Schema, rows []map[string]any, comp Compression) ([]byte, error)`
- `DeserializeBinary(data []byte) (*ParseResult, error)`
