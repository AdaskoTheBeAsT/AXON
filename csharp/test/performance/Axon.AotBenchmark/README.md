# Axon.AotBenchmark — .NET 11 RyuJIT vs NativeAOT Comparison

Standalone NativeAOT-compatible benchmark probe for comparing **`.NET 11.0` RyuJIT (CoreCLR + Dynamic PGO)** against **`.NET 11.0` NativeAOT** across:

1. **Cold-start end-to-end process wall time** (fresh process launch + serialize/deserialize 1,000 rows + exit) and **first-call in-process latency** (where skipping JIT wins).
2. **Warmed steady-state throughput** across AXON v1 UTF-8, AXON Columnar Binary v3, and pure C# SIMD kernels (`AxonSimdKernels`) for:
   - `.NET 11.0` RyuJIT (TieredPGO, runtime ISA dispatch `AVX2` / `Vector256`)
   - `NativeAOT 11.0` **default** (`<PublishAot>true</PublishAot>`, portable `x86-64` where `Avx2.IsSupported` and `Vector256.IsHardwareAccelerated` compile to `false`)
   - `NativeAOT 11.0` **`IlcInstructionSet=native` + `OptimizationPreference=Speed`** (non-portable host ISA, matching what BenchmarkDotNet injects for `--runtimes nativeaot11.0`)

## Quick Start

### Windows (PowerShell 7+)

```powershell
cd csharp/test/performance/Axon.AotBenchmark

# Publish all 3 builds (JIT, default NativeAOT, native-ISA NativeAOT), run cold-start & steady-state probe
.\run-aot-comparison.ps1

# Also run the full 22-method BenchmarkDotNet JIT vs NativeAOT suite + DOTNET_TieredPGO=0 check
.\run-aot-comparison.ps1 -IncludeBenchmarkDotNet -IncludeNoPgoCheck
```

On hybrid Intel CPUs (such as Core i9-13980HX), `-Affinity 0xFFFF` pins benchmarks to P-cores so Windows 11 does not migrate background console runs onto E-cores. Pass `-Affinity ""` to disable pinning.

### Linux / macOS

```sh
cd csharp/test/performance/Axon.AotBenchmark
./run-aot-comparison.sh linux-x64
```

### Direct CLI Usage

```powershell
dotnet run -c Release -- --verify
dotnet run -c Release -- --cold
dotnet run -c Release -- --affinity 0xFFFF
```

### BenchmarkDotNet Side-by-Side (`Axon.Assembler.Bench`)

```powershell
dotnet run -c Release -f net11.0 --project assembler/csharp/Axon.Assembler.Bench/Axon.Assembler.Bench.csproj -- `
  --filter "*AssemblerVsPureCSharpBenchmarks*" --job short --warmupCount 3 --iterationCount 8 `
  --affinity 65535 --runtimes net11.0 nativeaot11.0
```

## Reference Findings (i9-13980HX, Windows 11, `.NET 11.0.0`, AV disabled, P-cores `0xFFFF`)

- **BenchmarkDotNet steady-state (`AssemblerVsPureCSharpBenchmarks`, 22 methods):** RyuJIT wins **18 of 22** (all 6 Binary v3 Encode and all 5 Binary v3 Decode methods, up to **1.67x faster** on `BinV3 ENC string` because Dynamic PGO devirtualizes and inlines `Encoding.UTF8.GetBytes`/`GetString`), NativeAOT (`native` ISA + `Speed`) wins **3 of 22** (notably `v1 PARSE Utf8String struct`: `18.67 µs` vs `22.10 µs`), and **1 ties**.
- **Default portable `PublishAot=true`:** `Avx2` and `Vector256` are compiled out (`false`), making `v1 SER string` **2.28x slower** (`81.54 µs` vs `35.82 µs`) and `AxonSimdKernels` **1.67x to 3.76x slower** than RyuJIT.
- **Cold start (10 fresh process launches, 1,000 rows):** NativeAOT completes end-to-end in **~20 ms** (`0.60 ms` in-process) vs **97.9 ms** (`58.7 ms` in-process) for JIT (**~5x faster** process cold start, ~450x faster very first call).
