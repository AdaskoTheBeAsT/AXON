# AXON v2.0 - C# / .NET Implementation

![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4?style=flat&logo=dotnet)
![NativeAOT](https://img.shields.io/badge/NativeAOT-Compatible-brightgreen?style=flat)
![Tokens](https://img.shields.io/badge/Tokens--46%25%20to%20--68%25%20vs%20JSON-blue?style=flat)
![Binary v3](https://img.shields.io/badge/Binary%20v3-4.03x%20faster%20vs%20STJ-brightgreen?style=flat)
![SIMD](https://img.shields.io/badge/SIMD-AVX2%2FSSE2%20Bitmask-purple?style=flat)

High-performance, NativeAOT-compatible .NET serializer and parser for the **AXON v2.0** tabular, relational, and columnar binary format (100% backward-compatible with AXON v1.0 and legacy `@schema`/`@data`). Targets `net11.0` and `net10.0` (with `#if NET11_0_OR_GREATER` guards for `.NET 11`-only intrinsics and `Zstandard` compression), and includes an incremental Roslyn source generator (`Axon.SourceGenerators`) for zero-reflection, zero-boxing codecs.

```text
# AXON v1.0 Compact (Default)
`User[3](id:I,name:S,active:B)
1|Alice|1
2|Bob|0
3|Carol|1
~

# AXON v2.0 CompactLlm (Opt-in, -46% to -68% real BPE tokens vs JSON)
`Repo[500,v2,@240101](id:I+,name,lang[C#,TypeScript,Rust]=0,license=MIT,isFork:B=0,createdAt:T)
1001,axon,,,,12+3600
,demo,2,Apache-2.0,1,13+0
~
```

## Verified Benchmarks

Measured on Windows 11, Intel Core i9-13980HX, `.NET SDK 11.0.100`, BenchmarkDotNet `0.16.0-preview.2` (`ShortRun`, TieredPGO enabled), and real BPE tokenizers via `Microsoft.ML.Tokenizers 3.0.0`.

### Real BPE Token Efficiency (`o200k_base` & `cl100k_base`)

| Dataset | JSON (`o200k`) | AXON v1 `,` (`o200k`) | **AXON v2 `CompactLlm` (`o200k`)** | TOON (`o200k`) | Winner vs JSON |
|---------|---------------:|----------------------:|-----------------------------------:|---------------:|----------------|
| 100 Employees (7 cols) | 3,852 | 2,348 (-39.0%) | **2,077 (-46.1%)** | 2,435 (-36.8%) | **AXON v2 (-46.1%)** |
| 100 Orders (16 cols, nullable) | 11,658 | 7,000 (-40.0%) | **5,415 (-53.6%)** | 7,234 (-37.9%) | **AXON v2 (-53.6%)** |
| 500 GitHubRepos (22 cols, 3 DateTimes) | 93,104 | 64,137 (-31.1%) | **36,829 (-60.4%)** | 63,228 (-32.1%) | **AXON v2 (-60.4%, -41.8% vs TOON)** |
| 1,000 Metrics (6 cols, lossless) | 45,863 | 15,891* (-65.4%) | **14,859 (-67.6%)** | 31,878 (-30.5%) | **AXON v2 (-67.6%)** |
| Nested Graph (50 Users / 100 Orders / 300 Items) | 10,649 | 7,433 (-30.2%) | **4,719 (-55.7%)** | 10,755 (+1.0%) | **AXON v2 Relational (-55.7%)** |

*\* AXON v1 TimeSeries mode (`SerializeTimeSeries`). All 5 datasets verified 100% lossless via `--verify`.*

### Serialize Speed & Memory (1,000 Employees, 7 cols, UTF-16 `string`)

| Method | Mean | vs STJ (Refl) | Allocated |
|--------|-----:|--------------:|----------:|
| **AXON (SourceGen)** | **81.64 μs** | **2.56x faster** | **124.74 KB** |
| **AXON (Reflection)** | **83.54 μs** | **2.50x faster** | **124.73 KB** |
| ToonNet.Core 4.0.2 (SourceGen) | 124.77 μs | 1.68x faster | 135.06 KB |
| ToonNet.Core 4.0.2 (Reflection) | 162.68 μs | 1.28x faster | 135.06 KB |
| System.Text.Json (SourceGen) | 167.75 μs | 1.25x faster | 281.08 KB |
| Cysharp ToonEncoder 2.0.0 (SG) | 185.18 μs | 1.13x faster | 134.75 KB |
| System.Text.Json (Reflection) | 208.99 μs | baseline | 281.39 KB |
| Toon.DotNet 4.1.1 | 1,523.39 μs | 7.29x slower | 2,364.26 KB |
| Toon.Format 1.0.0 (Official) | 1,875.51 μs | 8.97x slower | 3,655.95 KB |

### Deserialize Speed & Memory (1,000 Employees, 7 cols, UTF-16 `string`)

| Method | Mean | vs STJ (Refl) | Allocated |
|--------|-----:|--------------:|----------:|
| **AXON Deserialize (SourceGen)** | **113.3 μs** | **2.24x faster** | **236.04 KB** |
| **AXON DeserializeFast (Refl, strict)** | **114.4 μs** | **2.22x faster** | **236.03 KB** |
| **AXON Deserialize (SG, strict)** | **116.0 μs** | **2.19x faster** | **236.04 KB** |
| **AXON Deserialize (Reflection)** | **123.4 μs** | **2.06x faster** | **236.03 KB** |
| **AXON Deserialize (SG, dedup)** | **133.2 μs** | **1.90x faster** | **201.23 KB** |
| AXON Parse (untyped) | 151.3 μs | 1.68x faster | 345.69 KB |
| System.Text.Json (Reflection) | 253.5 μs | baseline | 243.55 KB |
| System.Text.Json (SourceGen) | 256.8 μs | 1.01x slower | 243.55 KB |
| ToonNet.Core 4.0.2 (Reflection) | 350.4 μs | 1.38x slower | 238.45 KB |
| ToonNet.Core 4.0.2 (SourceGen) | 369.3 μs | 1.46x slower | 238.48 KB |
| Toon.Format 1.0.0 (Official) | 1,208.8 μs | 4.77x slower | 2,288.32 KB |
| Toon.DotNet 4.1.1 | 4,072.7 μs | 16.07x slower | 5,596.85 KB |

### Wide Payload (500 GitHubRepos, 22 cols, 3 DateTimes)

| Operation & Method | Mean | vs STJ (SG) | Allocated |
|--------------------|-----:|------------:|----------:|
| **SER: AXON (SourceGen)** | **80.07 μs** | **2.73x faster** | **347.31 KB** |
| **SER: AXON (Reflection)** | **96.21 μs** | **2.27x faster** | **347.38 KB** |
| SER: System.Text.Json (SG) | 218.47 μs | baseline | 605.48 KB |
| SER: ToonNet.Core 4.0.2 (SG) | 261.91 μs | 1.20x slower | 377.24 KB |
| SER: Cysharp ToonEncoder (SG) | 314.42 μs | 1.44x slower | 394.36 KB |
| **DESER: AXON (SourceGen)** | **134.59 μs** | **2.92x faster than STJ DESER** | **427.84 KB** |
| **DESER: AXON (SG, strict)** | **141.74 μs** | **2.77x faster than STJ DESER** | **427.84 KB** |
| **DESER: AXON (Reflection)** | **149.40 μs** | **2.63x faster than STJ DESER** | **427.84 KB** |
| **DESER: AXON (SG, dedup)** | **180.36 μs** | **2.18x faster than STJ DESER** | **345.80 KB** |
| DESER: System.Text.Json (SG) | 393.10 μs | 1.00x (DESER baseline) | 427.50 KB |
| DESER: ToonNet.Core 4.0.2 (SG) | 529.54 μs | 1.35x slower than STJ DESER | 429.31 KB |
| DESER: Toon.Format (Official) | 2,034.50 μs | 5.18x slower than STJ DESER | 4,943.65 KB |

### Native UTF-8, Columnar Binary v3 & Zstandard (1,000 Employees, 7 cols)

| Operation & Method | Mean | vs STJ UTF-8 (SG) | Allocated |
|--------------------|-----:|------------------:|----------:|
| **SER Binary v3: AXON Columnar** | **38.13 μs** | **2.66x faster** | **62.29 KB** |
| **SER UTF-8: AXON (SourceGen)** | **51.82 μs** | **1.96x faster** | **62.38 KB** |
| SER UTF-8: System.Text.Json (SG) | 101.44 μs | baseline | 140.56 KB |
| SER Zstd: AXON UTF-8 + Zstd | 181.86 μs | 1.79x slower | **15.62 KB** |
| SER UTF-8: AXON v2 CompactLlm | 389.47 μs | 3.84x slower | 607.98 KB |
| **DESER Binary v3: AXON Columnar** | **60.43 μs** | **4.03x faster than STJ DESER** | **235.19 KB** |
| **DESER UTF-8: AXON (SourceGen)** | **133.53 μs** | **1.82x faster than STJ DESER** | **236.04 KB** |
| **DESER UTF-8: AXON (SG, dedup)** | **149.89 μs** | **1.62x faster than STJ DESER** | **201.23 KB** |
| **DESER Zstd: AXON UTF-8 + Zstd** | **172.15 μs** | **1.41x faster than uncompressed STJ** | **236.04 KB** |
| DESER UTF-8: System.Text.Json (SG) | 243.38 μs | 1.00x (DESER baseline) | 243.55 KB |
| DESER UTF-8: AXON v2 CompactLlm | 256.14 μs | 1.05x slower than STJ DESER | 478.98 KB |

### Wire Size Comparison (Raw UTF-8, Columnar Binary v3, GZip & Zstandard)

| Dataset | JSON UTF-8 | JSON + Zstd | AXON v1 UTF-8 | AXON v2 UTF-8 | AXON Binary v3 | **AXON v2 + Zstd** | **Binary v3 + Zstd** |
|---------|-----------:|------------:|--------------:|--------------:|---------------:|-------------------:|---------------------:|
| 1,000 Employees (7 cols) | 143,843 B | 19,133 B | 63,822 B | 53,093 B | 63,693 B | **13,036 B (11.0x)** | **13,447 B (10.7x)** |
| 500 GitHubRepos (22 cols) | 309,800 B | 35,246 B | 177,419 B | 108,362 B | 137,262 B | **18,813 B (16.5x)** | **25,448 B (12.2x)** |
| 1,000 Metrics (TimeSeries) | 115,415 B | 17,830 B | 45,504 B | 24,469 B | **23,817 B** | **10,997 B (10.5x)** | **11,163 B (10.3x)** |

## Usage

### NativeAOT Source Generator (`[AxonSerializable]`)

Reference `Axon.SourceGenerators` as an analyzer and mark types with `[AxonSerializable]`:

```csharp
using Axon;

[AxonSerializable]
public partial record Employee(
    int Id,
    string Name,
    string Email,
    string Department,
    decimal Salary,
    bool Active,
    DateTime HireDate);

// Zero-reflection, zero-boxing, NativeAOT-compatible UTF-16 & native UTF-8 codecs
string axon = AxonSerializer.Serialize(employees, Employee.AxonTypeInfo);
List<Employee> decoded = AxonSerializer.Deserialize(axon, Employee.AxonTypeInfo);

byte[] utf8 = AxonSerializer.SerializeToUtf8Bytes(employees, Employee.AxonTypeInfo);
List<Employee> fromUtf8 = AxonSerializer.Deserialize(utf8.AsSpan(), Employee.AxonTypeInfo);

// Multi-segment ReadOnlySequence<byte> (zero-copy single segment; ReadOnlySequenceStream on .NET 11)
List<Employee> fromSeq = AxonSerializer.Deserialize(sequence, Employee.AxonTypeInfo);
```

Generated codecs are auto-registered via `[ModuleInitializer]` into `AxonTypeInfoRegistry<T>.Default`, so even `AxonSerializer.Serialize(employees)` and `AxonSerializer.Deserialize<Employee>(axon)` automatically pick up the source-generated codec.

### AXON v2.0 `CompactLlm` Mode & Options

```csharp
// Minimum BPE token preset (-46% to -68% real o200k_base tokens vs JSON, 100% lossless)
string compact = AxonSerializer.Serialize(repos, GitHubRepo.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
List<GitHubRepo> restored = AxonSerializer.Deserialize(compact, GitHubRepo.AxonTypeInfo);

// Fine-grained options
var options = new AxonSerializerOptions
{
    Delimiter = AxonDelimiter.Comma,          // Pipe (default), Comma, or Tab
    NamingPolicy = AxonNamingPolicy.SnakeCaseLower,
    Strict = true,                            // Strict column count, header [N], UTF-8, and null checks
    DeduplicateStrings = true,                // Per-block string dedup cache (-15% to -19% allocs)
    AutoColumnDefaults = true,                // v2: auto-infer header column defaults
    EnableRepeatMarker = true,                // v2: emit ^ for repeated adjacent cells
    EnableDeltaIntegers = true,               // v2: monotonic I+ delta columns
    EnableMultiColumnTimestamps = true,       // v2: @yyMMdd / T+ deltas across all timestamp columns
    EnableColumnDictionaries = true,          // v2: inline header dictionaries col[v0,v1,...]
    OmitDefaultStringType = true,             // v2: omit :S on string columns
    OmitTrailingDefaults = true,              // v2: trim trailing default cells
    UseHexFloat = false,                      // .NET 11: bit-exact IEEE-754 hex floats (0x...p...)
};
```

Supported member attributes: `[AxonIgnore]`, `[AxonPropertyName("custom_name")]`, and `[AxonPropertyOrder(n)]`.

### Columnar Binary v3 & Built-In Compression (`.NET 11` `Zstandard` / `Brotli` / `GZip`)

```csharp
// Columnar Binary v3 (bit-packed bools, null bitmaps, ZigZag+VarInt deltas, AOT AxonTypeInfo<T> support)
byte[] bin = AxonBinarySerializer.SerializeBinary(employees);
List<Employee> fromBin = AxonBinarySerializer.DeserializeBinary<Employee>(bin);

// Binary v3 with Zstandard compression (uses Zstandard on .NET 11, Brotli/GZip on .NET 10+)
byte[] binZstd = AxonBinarySerializer.SerializeBinary(employees, AxonCompressionAlgorithm.Zstandard);
List<Employee> fromBinZstd = AxonBinarySerializer.DeserializeBinary<Employee>(binZstd);

// UTF-8 AXON + Zstandard (with optional trained ZstandardDictionary on .NET 11)
byte[] compressed = AxonCompression.SerializeZstandard(employees.AsSpan(), Employee.AxonTypeInfo);
List<Employee> decompressed = AxonCompression.DeserializeZstandard(compressed, Employee.AxonTypeInfo);

// Streaming IAsyncEnumerable<T> deserialization (compiled with runtime-async=on on .NET 11)
await foreach (var emp in AxonSerializer.DeserializeAsyncEnumerable(stream, Employee.AxonTypeInfo))
{
    Process(emp);
}
```

### Lossless Time-Series & Automatic Relational Decomposition

```csharp
// Lossless Time-Series encoding
string ts = AxonSerializer.SerializeTimeSeries(metrics, Metric.AxonTypeInfo);
List<Metric> roundTripped = AxonSerializer.Deserialize(ts, Metric.AxonTypeInfo);

// Automatic relational decomposition for nested object graphs (supports v1 and v2 CompactLlm)
string relational = AxonSerializer.Serialize(users, AxonSerializerOptions.CompactLlm, "Users");
List<User> restored = AxonSerializer.Deserialize<User>(relational, strict: true);
```

## Supported CLR Types

| AXON Type | CLR Types |
|-----------|-----------|
| `I` | `sbyte`, `byte`, `short`, `ushort`, `int`, `uint`, `long`, `ulong`, `enum` |
| `F` | `float`, `double`, `Half` |
| `D` | `decimal` |
| `B` | `bool` (`1` / `0`) |
| `T` | `DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` |
| `S` | `string`, `char`, `Guid`, `Uri`, `byte[]` (Base64) |
| `?` | Any `Nullable<T>` or nullable reference type (`_` represents `null`) |

## Escaping & Format Rules

- Special characters escaped: `\"`, `\\`, `\n`, `\t`, `\r`, and the active delimiter (`\|`, `\,`). Single quotes (`'`) are not escaped.
- First-column strings starting with `` ` ``, `~`, or `@`, literal `"_"` (and `"^"` in v2 blocks), values with leading/trailing whitespace, and empty single-column rows are automatically quoted so every value round-trips losslessly.
- Compact v2 (`` `Schema[N,v2,...](...) ... ~ ``), compact v1 (`` `Schema[N](...) ... ~ ``), and legacy (`@schema` / `@data` / `@end`) formats are all supported seamlessly.
- Header `[N]` counts, column counts, strict UTF-8 validity, strict numeric parsing, and nullable constraints are validated on parse.

## Run Tests & Benchmarks

```bash
# Dual-TFM unit tests (129 tests on net11.0, 127 tests on net10.0)
dotnet test csharp/test/unit/Axon.Tests/Axon.Tests.csproj -c Release

# Round-trip verification, real BPE token report & wire size comparison
cd csharp/test/performance/Axon.PerformanceTest
dotnet run -c Release -- --verify
dotnet run -c Release -- --tokens
dotnet run -c Release -- --wire

# Full BenchmarkDotNet suites
dotnet run -c Release -- --filter "*"
```
