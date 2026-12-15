# AXON v2.0 - C# / .NET Implementation

![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4?style=flat&logo=dotnet)
![NativeAOT](https://img.shields.io/badge/NativeAOT-Compatible-brightgreen?style=flat)
![Tokens](https://img.shields.io/badge/Tokens--46%25%20to%20--68%25%20vs%20JSON-blue?style=flat)
![UTF-8 Serialize](https://img.shields.io/badge/UTF--8%20Serialize-4.96x%20faster%20vs%20STJ-brightgreen?style=flat)
![Binary v3](https://img.shields.io/badge/Binary%20v3-12.97x%20faster%20vs%20STJ-brightgreen?style=flat)
![Utf8String](https://img.shields.io/badge/Utf8String-Zero--Copy%200B%20Buf%20Reuse-orange?style=flat)
![SIMD](https://img.shields.io/badge/SIMD-AVX2%2FSSE2%20Bitmask-purple?style=flat)

High-performance, NativeAOT-compatible .NET serializer and parser for the **AXON v2.0** tabular, relational, and columnar binary format (100% backward-compatible with AXON v1.0 and legacy `@schema`/`@data`). Targets `net11.0` and `net10.0` (with `#if NET11_0_OR_GREATER` guards for `.NET 11`-only intrinsics and `Zstandard` compression), includes the native UTF-8 value type **`Axon.Utf8String`** for zero-copy/zero-transcode pipelines, and ships an incremental Roslyn source generator (`Axon.SourceGenerators`) for zero-reflection, zero-boxing codecs.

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

### Serialize Speed & Memory — 1,000 Employees (7 cols, All TOON Libs + STJ + Rust)

| Library / Format | Mean | vs STJ UTF-8 | vs Fastest TOON | Allocated |
|------------------|-----:|-------------:|----------------:|----------:|
| **AXON Binary v3 `Utf8String`** | **13.03 μs** | **7.83x faster** | **9.35x faster** | **62.27 KB** |
| *Rust AXON v1 (`&str`, reuse buf)* | *14.13 μs* | *7.22x faster* | *8.62x faster* | *0 B* |
| *Rust AXON Binary v3 (`&str`)* | *19.28 μs* | *5.29x faster* | *6.32x faster* | *63.7 KB* |
| **AXON UTF-8 `Utf8String` (SG, reuse buf)** | **20.56 μs** | **4.96x faster** | **5.93x faster** | **0 B** |
| **AXON UTF-8 `Utf8String` (SG, alloc)** | **23.72 μs** | **4.30x faster** | **5.14x faster** | **62.38 KB** |
| **AXON UTF-8 `string` (SG, alloc)** | **34.10 μs** | **2.99x faster** | **3.57x faster** | **62.38 KB** |
| **AXON Binary v3 `string`** | **44.71 μs** | **2.28x faster** | **2.73x faster** | **62.26 KB** |
| **AXON UTF-16 `string` (SourceGen)** | **64.23 μs** | **1.59x faster** | **1.90x faster** | **124.74 KB** |
| **AXON UTF-16 `string` (Reflection)** | **66.95 μs** | **1.52x faster** | **1.82x faster** | **124.73 KB** |
| System.Text.Json UTF-8 (SourceGen) | 102.01 μs | baseline | 1.19x faster | 140.56 KB |
| ToonNet.Core 4.0.2 (SourceGen) | 121.86 μs | 1.19x slower | baseline (TOON) | 135.06 KB |
| AXON Zstd: UTF-8 + Zstd (`string`) | 160.87 μs | 1.58x slower | 1.32x slower | **15.62 KB** |
| ToonNet.Core 4.0.2 (Reflection) | 161.00 μs | 1.58x slower | 1.32x slower | 135.06 KB |
| System.Text.Json UTF-16 (SourceGen) | 167.26 μs | 1.64x slower | 1.37x slower | 281.08 KB |
| Cysharp ToonEncoder 2.0.0 (SG) | 181.10 μs | 1.78x slower | 1.49x slower | 134.75 KB |
| System.Text.Json UTF-16 (Reflection) | 208.29 μs | 2.04x slower | 1.71x slower | 281.39 KB |
| Toon.DotNet 4.1.1 | 1,622.39 μs | 15.90x slower | 13.31x slower | 2,364.26 KB |
| Toon.Format 1.0.0 (Official) | 1,861.59 μs | 18.25x slower | 15.28x slower | 3,655.95 KB |

### Deserialize Speed & Memory — 1,000 Employees (7 cols, All TOON Libs + STJ + Rust)

| Library / Format | Mean | vs STJ UTF-8 | vs Fastest TOON | Allocated |
|------------------|-----:|-------------:|----------------:|----------:|
| *Rust AXON Binary v3 (zero-copy `&str`)* | *13.56 μs* | *17.66x faster* | *26.74x faster* | *struct vec* |
| **AXON Binary v3 `Utf8String` (zero-copy)** | **18.46 μs** | **12.97x faster** | **19.64x faster** | **101.62 KB** |
| *Rust AXON v1 (zero-copy `&str`)* | *25.89 μs* | *9.25x faster* | *14.00x faster* | *struct vec* |
| **AXON UTF-8 `Utf8String` (SG, zero-copy)** | **28.94 μs** | **8.27x faster** | **12.53x faster** | **101.62 KB** |
| **AXON Binary v3 `string`** | **61.67 μs** | **3.88x faster** | **5.88x faster** | **234.88 KB** |
| **AXON UTF-16 `string` (SourceGen)** | **85.49 μs** | **2.80x faster** | **4.24x faster** | **236.04 KB** |
| **AXON UTF-16 `string` (SG, strict)** | **89.33 μs** | **2.68x faster** | **4.06x faster** | **236.04 KB** |
| **AXON UTF-8 `string` (SourceGen)** | **90.73 μs** | **2.64x faster** | **4.00x faster** | **236.05 KB** |
| **AXON UTF-16 `string` (Reflection)** | **100.84 μs** | **2.37x faster** | **3.60x faster** | **236.03 KB** |
| **AXON Zstd: UTF-8 + Zstd (`string`)** | **105.22 μs** | **2.28x faster** | **3.45x faster** | **234.74 KB** |
| **AXON UTF-8 `string` (SG, dedup)** | **108.81 μs** | **2.20x faster** | **3.33x faster** | **201.24 KB** |
| AXON Parse (untyped) | 116.45 μs | 2.06x faster | 3.11x faster | 345.69 KB |
| System.Text.Json UTF-8 (SourceGen) | 239.45 μs | baseline | 1.51x faster | 243.55 KB |
| System.Text.Json UTF-16 (SourceGen) | 249.96 μs | 1.04x slower | 1.45x faster | 243.55 KB |
| System.Text.Json UTF-16 (Reflection) | 250.84 μs | 1.05x slower | 1.45x faster | 243.55 KB |
| ToonNet.Core 4.0.2 (SourceGen) | 362.54 μs | 1.51x slower | baseline (TOON) | 238.48 KB |
| ToonNet.Core 4.0.2 (Reflection) | 385.44 μs | 1.61x slower | 1.06x slower | 238.45 KB |
| Toon.Format 1.0.0 (Official) | 1,138.94 μs | 4.76x slower | 3.14x slower | 2,288.32 KB |
| Toon.DotNet 4.1.1 | 3,846.93 μs | 16.07x slower | 10.61x slower | 5,600.23 KB |

### Wide Payload — 500 GitHubRepos (22 cols, 3 DateTimes, All TOON Libs + STJ + Rust)

| Operation & Method | Mean | vs STJ UTF-8 (SG) | vs Fastest TOON | Allocated |
|--------------------|-----:|------------------:|----------------:|----------:|
| *SER: Rust AXON Binary v3 (`&str`)* | *28.22 μs* | *5.49x faster* | *8.66x faster* | *137.3 KB* |
| *SER: Rust AXON v1 (`&str`, reuse buf)* | *36.18 μs* | *4.28x faster* | *6.75x faster* | *0 B* |
| **SER: AXON Binary v3 `Utf8String`** | **46.21 μs** | **3.35x faster** | **5.29x faster** | **134.41 KB** |
| **SER: AXON UTF-8 `Utf8String` (SG, reuse buf)** | **50.06 μs** | **3.09x faster** | **4.88x faster** | **0 B** |
| **SER: AXON UTF-8 `Utf8String` (SG, alloc)** | **64.52 μs** | **2.40x faster** | **3.79x faster** | **173.70 KB** |
| **SER: AXON UTF-16 `string` (SourceGen)** | **82.27 μs** | **1.88x faster** | **2.97x faster** | **347.24 KB** |
| **SER: AXON UTF-8 `string` (SG, alloc)** | **89.45 μs** | **1.73x faster** | **2.73x faster** | **173.74 KB** |
| **SER: AXON UTF-16 `string` (Reflection)** | **95.82 μs** | **1.62x faster** | **2.55x faster** | **347.27 KB** |
| **SER: AXON Binary v3 `string`** | **101.76 μs** | **1.52x faster** | **2.40x faster** | **134.46 KB** |
| SER: System.Text.Json UTF-8 (SG) | 154.91 μs | baseline | 1.58x faster | 302.73 KB |
| SER: System.Text.Json UTF-16 (SG) | 212.21 μs | 1.37x slower | 1.15x faster | 605.54 KB |
| SER: ToonNet.Core 4.0.2 (SG) | 244.30 μs | 1.58x slower | baseline (TOON) | 377.15 KB |
| SER: Cysharp ToonEncoder 2.0.0 (SG) | 286.66 μs | 1.85x slower | 1.17x slower | 394.13 KB |
| SER: ToonNet.Core 4.0.2 (Refl) | 302.82 μs | 1.95x slower | 1.24x slower | 377.21 KB |
| SER: Toon.DotNet 4.1.1 | 3,326.70 μs | 21.48x slower | 13.62x slower | 5,629.60 KB |
| SER: Toon.Format 1.0.0 (Official) | 3,895.71 μs | 25.15x slower | 15.95x slower | 6,715.64 KB |
| *DESER: Rust AXON Binary v3 (zero-copy `&str`)* | *26.65 μs* | *13.65x faster* | *19.90x faster* | *struct vec* |
| **DESER: AXON Binary v3 `Utf8String` (zero-copy)** | **43.65 μs** | **8.33x faster** | **12.15x faster** | **113.34 KB** |
| *DESER: Rust AXON v1 (zero-copy `&str`)* | *44.65 μs* | *8.14x faster* | *11.88x faster* | *struct vec* |
| **DESER: AXON UTF-8 `Utf8String` (SG, zero-copy)** | **58.20 μs** | **6.25x faster** | **9.11x faster** | **113.34 KB** |
| **DESER: AXON Binary v3 `string`** | **129.10 μs** | **2.82x faster** | **4.11x faster** | **423.18 KB** |
| **DESER: AXON UTF-16 `string` (SourceGen)** | **135.42 μs** | **2.69x faster** | **3.92x faster** | **427.84 KB** |
| **DESER: AXON UTF-16 `string` (Reflection)** | **143.23 μs** | **2.54x faster** | **3.70x faster** | **427.84 KB** |
| **DESER: AXON UTF-8 `string` (SourceGen)** | **189.25 μs** | **1.92x faster** | **2.80x faster** | **427.84 KB** |
| DESER: System.Text.Json UTF-8 (SG) | 363.67 μs | baseline | 1.46x faster | 427.50 KB |
| DESER: System.Text.Json UTF-16 (SG) | 375.45 μs | 1.03x slower | 1.41x faster | 427.50 KB |
| DESER: ToonNet.Core 4.0.2 (SG) | 530.30 μs | 1.46x slower | baseline (TOON) | 429.31 KB |
| DESER: ToonNet.Core 4.0.2 (Refl) | 549.19 μs | 1.51x slower | 1.04x slower | 429.28 KB |
| DESER: Toon.Format 1.0.0 (Official) | 1,839.77 μs | 5.06x slower | 3.47x slower | 4,943.59 KB |
| DESER: Toon.DotNet 4.1.1 | 5,957.68 μs | 16.38x slower | 11.23x slower | 11,737.58 KB |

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

### Native UTF-8 Zero-Copy Strings (`Axon.Utf8String`)

For wire-speed UTF-8 and Binary v3 pipelines (close to Rust throughput with `0 B` allocation on buffer reuse), use `Utf8String` on your `[AxonSerializable]` models:

```csharp
[AxonSerializable]
public partial record EmployeeUtf8(
    int Id,
    Utf8String Name,
    Utf8String Email,
    Utf8String Department,
    decimal Salary,
    bool Active,
    DateTime HireDate);

// Reusable buffer: 0 B allocation (~20.6 us for 1,000 rows)
using var buffer = new AxonUtf8Buffer(128 * 1024);
buffer.Reset();
AxonSerializer.SerializeTo(employees, buffer, EmployeeUtf8.AxonTypeInfo);

// Zero-copy deserialization directly from ReadOnlyMemory<byte> or byte[]
// Each unescaped Utf8String slices the input buffer; call .ToOwned() to detach from a pooled buffer.
List<EmployeeUtf8> decoded = AxonSerializer.Deserialize(utf8Bytes, EmployeeUtf8.AxonTypeInfo);

// 100% wire-compatible with string models in both UTF-8 text and Columnar Binary v3
byte[] bin = AxonBinarySerializer.SerializeBinary(employees);
List<EmployeeUtf8> fromBin = AxonBinarySerializer.DeserializeBinary<EmployeeUtf8>(bin);
```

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
| `S` | `string`, `Utf8String`, `char`, `Guid`, `Uri`, `byte[]` (Base64) |
| `?` | Any `Nullable<T>` or nullable reference type (`_` represents `null`) |

## Escaping & Format Rules

- Special characters escaped: `\"`, `\\`, `\n`, `\t`, `\r`, and the active delimiter (`\|`, `\,`). Single quotes (`'`) are not escaped.
- First-column strings starting with `` ` ``, `~`, or `@`, literal `"_"` (and `"^"` in v2 blocks), values with leading/trailing whitespace, and empty single-column rows are automatically quoted so every value round-trips losslessly.
- Compact v2 (`` `Schema[N,v2,...](...) ... ~ ``), compact v1 (`` `Schema[N](...) ... ~ ``), and legacy (`@schema` / `@data` / `@end`) formats are all supported seamlessly.
- Header `[N]` counts, column counts, strict UTF-8 validity, strict numeric parsing, and nullable constraints are validated on parse.

## Run Tests & Benchmarks

```bash
# Dual-TFM unit tests (225 tests on net11.0, 223 tests on net10.0; Axon.Native.Tests: 9/9)
dotnet test csharp/test/unit/Axon.Tests/Axon.Tests.csproj -c Release

# Round-trip verification, real BPE token report, wire size report & GC retention/tail-latency probe
cd csharp/test/performance/Axon.PerformanceTest
dotnet run -c Release -- --verify
dotnet run -c Release -- --tokens
dotnet run -c Release -- --wire
dotnet run -c Release -- --gc-load --threads 8 --retain 256 --duration 2.5   # Server GC (default)
DOTNET_gcServer=0 dotnet run -c Release -- --gc-load --threads 8 --retain 256 --duration 2.5  # Workstation GC

# Full BenchmarkDotNet suites (Server GC enabled by default across all benchmark projects)
dotnet run -c Release -- --filter "*"
```
