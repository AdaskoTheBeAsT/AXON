# AXON - Free Pascal & Delphi Implementation

Zero-dependency Free Pascal (FPC 3.2+) and Delphi implementation of AXON v1, AXON v2.0 (`CompactLlm`), legacy `@schema/@data`, and wire-compatible Columnar Binary v3.

## Units

| Unit | Description |
|------|-------------|
| `src/AxonTypes.pas` | Core types (`TAxonType`, `TAxonValueKind`, `TAxonValue`, `TAxonFieldDef`, `TAxonSchema`, `TAxonRow`, `TAxonDataBlock`, `TAxonParseResult`, `EAxonParseError`) and locale-invariant formatting/timestamp helpers |
| `src/AxonParser.pas` | Single-pass zero-regex parser for AXON v1, v2.0 `CompactLlm`, and legacy `@schema/@data` |
| `src/AxonSerializer.pas` | AXON v1 (`SerializeAxon`) and auto-optimizing v2.0 `CompactLlm` (`SerializeAxonCompactLlm`) serializers |
| `src/AxonBinary.pas` | Wire-compatible Columnar Binary v3 encoder & decoder (`SerializeAxonBinary`, `DeserializeAxonBinary`) |
| `example/AxonExample.dpr` | Complete console program and self-test suite covering legacy, v1, v2 CompactLlm, and Binary v3 |
| `example/AxonBench.dpr` | 1,000-row Employee benchmark (v1, v2 CompactLlm, and Columnar Binary v3) |

## Build & Run

### Free Pascal (`fpc` 3.2+)

```bash
# Compile example & self-tests
mkdir -p build
fpc -O3 -Fu./src -FE./build ./example/AxonExample.dpr

# Run (Linux/macOS)
./build/AxonExample

# Run (Windows)
.\build\AxonExample.exe
```

### Delphi (`dcc64` / `dcc32`)

```cmd
mkdir build
dcc64 -Usrc -Ebuild example\AxonExample.dpr
build\AxonExample.exe
```

## Quick Start

```pascal
uses
  SysUtils, AxonTypes, AxonParser, AxonSerializer, AxonBinary;

var
  Res: TAxonParseResult;
  V2Text: string;
  BinPayload: TBytes;
begin
  Res := ParseAxon(
    'Events[2,v2@250301]{id:I+,name:S,dept:S[Eng,Ops]=0,active:B=1,ts:T+}' + #10 +
    '10,Alice,,,08:00:00' + #10 +
    ',Bob,1,0,3600' + #10 +
    '~' + #10
  );

  // Access typed values
  WriteLn(Res.DataBlocks[0].GetCell(1, 'id').IntVal);     // 11
  WriteLn(Res.DataBlocks[0].GetCell(1, 'dept').StrVal);   // Ops

  // Re-encode as AXON v2.0 CompactLlm
  V2Text := SerializeAxonCompactLlm(Res.Schemas[0], Res.DataBlocks[0].Rows);

  // Encode & decode Columnar Binary v3 (uncompressed)
  BinPayload := SerializeAxonBinary(Res.Schemas[0], Res.DataBlocks[0].Rows, acNone);
  Res := DeserializeAxonBinary(BinPayload);
end;
```

## Feature Matrix

| Feature | Status | Notes |
|---------|--------|-------|
| Legacy `@schema` / `@data` / `@end` | Supported | Full nullable & escaping support |
| AXON v1 (`Name[N]{...}`, `` `Name[N](...) ``) | Supported | Custom delimiters `\|`, `,`, `\t`, `;` |
| AXON v2.0 `CompactLlm` (`v2@yyMMdd`, `I+`, `T+`, `[dict]`, `=default`, `^`) | Supported | Auto-encoding & lossless round-trip |
| Columnar Binary v3 (Uncompressed `acNone`) | Supported | 100% wire-compatible with C#, Rust, Go, Java, C/C++ |
| Columnar Binary v3 (Compressed `acGZip`/`acBrotli`/`acZstd`) | Raises `EAxonParseError` | Clear exception; decompress body externally if needed |
| Locale-independent numeric parsing/formatting | Supported | Explicit `.` decimal separator via `TFormatSettings` |

## Measured Benchmarks (Free Pascal `3.2.2` `-O3`, Win32/i386, i9-13980HX)

1,000 Employees × 7 columns (100 iterations):

| Format / Operation | Mean | Throughput | Payload Size |
|--------------------|-----:|-----------:|-------------:|
| **AXON Binary v3 Encode** | **686.45 µs** | **95.0 MB/s** | 65,240 B |
| **AXON Binary v3 Decode** | **754.72 µs** | **86.4 MB/s** | 65,240 B |
| **AXON v1 Parse** | **2,132.80 µs** | **42.1 MB/s** | 89,875 B |
| **AXON v1 Serialize** | **2,172.57 µs** | **41.4 MB/s** | 89,875 B |
| **AXON v2 CompactLlm Parse** | **3,920.21 µs** | **14.3 MB/s** | **56,089 B** (-37.6% vs v1) |
| **AXON v2 CompactLlm Serialize** | **8,511.58 µs** | **6.6 MB/s** | 56,089 B |

## Type Mappings

| AXON Type | Pascal `TAxonType` | `TAxonValue` Field | Binary v3 Wire Kind |
|-----------|--------------------|--------------------|---------------------|
| `S` | `atString` | `StrVal: string` | `1` (UTF-8 `VarUInt32` + bytes) |
| `I` | `atInteger` | `IntVal: Int64` | `3` (ZigZag64 delta) |
| `F` | `atFloat` | `FloatVal: Double` | `4` (LE IEEE-754 Double) |
| `D` | `atDecimal` | `FloatVal: Double` | `8` (16-byte .NET Decimal) |
| `B` | `atBoolean` | `BoolVal: Boolean` | `6` (LSB-first bit-packed) |
| `T` | `atTimestamp` | `TimeVal: TDateTime` | `7` (.NET ticks / whole-sec ZigZag64 delta) |
