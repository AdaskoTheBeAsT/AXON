# AXON Universal x86-64 Assembly Kernels (`axon_asm`)

Hand-written **x86-64 SIMD assembly** implementing the performance-critical primitives of **AXON v2.0** and **AXON Binary v3**, supporting **Windows x64** (MASM `ml64.exe`, Windows x64 ABI, `/MT` `KERNEL32.dll`-only) and **Linux x86-64** (GNU AS `axon_kernels_x64_sysv.S`, System V AMD64 ABI, verified on **Ubuntu 26.04 `glibc 2.43`**, **Debian 12 `glibc 2.36`**, and **Alpine 3.24 `musl 1.2.6`**), with runtime **Intel & AMD `CPUID` + `XGETBV`** capability detection and safe multi-ISA dispatch.

## Supported Processors & Runtime ISA Dispatch

Every kernel accepts an explicit `uint64_t isa_flags` mask that is safely intersected (`requested_flags & hardware_caps`) with real CPU hardware + OS `XCR0` (`XGETBV`) capabilities, guaranteeing zero `SIGILL` faults on older or heterogeneous CPUs:

| ISA Tier | Vector Width | Key Instructions | Target CPUs |
|----------|--------------|------------------|-------------|
| **Tier 0 (`AXON_ISA_SCALAR`)** | 1 B/iter | Pure x86-64 GPR (`lea`, `mul`) | Any x86-64 CPU (fallback / baseline) |
| **Tier 1 (`AXON_ISA_SSE42`)** | 16 B/iter | `pcmpeqb`, `pmovmskb`, `bsf`, `popcnt` | Legacy Intel Nehalem–Sandy Bridge, AMD Bulldozer/Jaguar |
| **Tier 2 (`AXON_ISA_AVX2`)** | 32 B/iter | `vpcmpeqb ymm`, `vpmovmskb`, BMI1 `tzcnt` + `blsr`, `popcnt`, `vzeroupper` | **13th Gen Intel Core i9-13980HX (Raptor Lake)**, Intel Haswell–Arrow Lake, AMD Zen / Zen 2 / Zen 3 |
| **Tier 3 (`AXON_ISA_AVX512`)** | 64 B/iter | `vmovdqu8 zmm`, `vpbroadcastb`, `vpcmpeqb k, zmm, zmm`, `kmovq`, `tzcnt`, `blsr`, `vzeroupper` | **AMD Ryzen 7000/9000 (Zen 4 / Zen 5)**, **AMD EPYC Genoa/Turin**, Intel Ice Lake / Sapphire Rapids / Granite Rapids |

### Detected Intel & AMD CPUID Capability Flags (`AXON_CPU_*`)

- **Shared x86-64:** `SSE2`, `SSSE3`, `SSE4.1`, `SSE4.2`, `POPCNT`, `PCLMULQDQ`, `AVX`, `AVX2`, `BMI1`, `BMI2`, `FMA`
- **AVX-512:** `AVX512F`, `AVX512BW`, `AVX512VL`, `AVX512VBMI` (verified against `XGETBV(0)` opmask/ZMM OS state)
- **Intel-specific:** `AXON_VENDOR_INTEL` (`GenuineIntel`), `AVX_VNNI` (Alder/Raptor Lake), `INTEL_HYBRID` (P+E core hybrid architecture)
- **AMD-specific:** `AXON_VENDOR_AMD` (`AuthenticAMD`), `AMD_LZCNT` (ABM/LZCNT), `AMD_SSE4A`, `AMD_PREFETCHW`

## Exported Kernels (`axon_asm.dll` / `libaxon_asm.so`)

| Symbol | Purpose |
|--------|---------|
| `axon_asm_version` | Returns packed semantic version (`0x00020000` for v2.0.0) |
| `axon_asm_detect_cpu` | Executes `cpuid` (leaves 0, 1, 7/0, 7/1, `0x80000000`–`0x80000004`) + `xgetbv` and fills 96-byte `AxonCpuInfo` |
| `axon_asm_get_capabilities` | Returns cached 64-bit hardware capability mask |
| `axon_asm_select_tier` | Resolves active ISA tier for any requested capability mask |
| `axon_asm_find_line_end` | SIMD `\n` scanner (16 / 32 / 64 B/iter) |
| `axon_asm_needs_escape` | SIMD check for `delim`, `"`, `\`, `\n`, `\r`, `\t` |
| `axon_asm_copy_if_clean` | Fused SIMD/LUT validate-and-copy (single-pass clean string copy or `-1` if escaping required) |
| `axon_asm_find_delim_or_special` | SIMD scan for earliest `delim`, `"`, `\`, or `\n` |
| `axon_asm_index_row_delims` | Structural delimiter offset extraction (`tzcnt` + `blsr`) + special-char flag |
| `axon_asm_index_fields` | Single-pass SIMD structural indexer emitting BOTH delimiter and `\n` byte offsets |
| `axon_asm_count_rows` | SIMD newline counter (`vpcmpeqb` + `popcnt`) |
| `axon_asm_parse_i64` | Signed 64-bit integer parser (`lea` ×10 accumulation, `INT64_MIN`/`INT64_MAX` overflow-safe) |
| `axon_asm_format_i64` | Zero-`idiv` 64-bit integer formatter (exact reciprocal multiply `/100` + 2-digit lookup table) |
| `axon_asm_zigzag_delta_encode_i64` / `decode_i64` | AXON Binary v3 wire-compatible Int64 columnar Delta + ZigZag + LEB128 VarInt codec |
| `axon_asm_zigzag_delta_encode_i32` / `decode_i32` | AVX2-vectorized AXON Binary v3 Int32 columnar Delta + ZigZag + LEB128 VarInt codec (8 ints/iter + prefix-sum decode) |
| `axon_asm_pack_bools` / `unpack_bools` | AVX2 `vpmovmskb` LSB-first boolean bit-packer (64 bools/iter) and AVX2 `vpshufb` + `vpand` + `vpcmpeqb` byte unpacker (32 bools/iter) |

## Verified Results Across OS Targets (Intel Core i9-13980HX)

### Native Assembly Harness (`test_asm`, 1,000 Employees, 7 Columns, AVX2+BMI1)

| OS Target | Toolchain / libc | v1 Serialize | v1 Parse | Bin v3 Enc | Bin v3 Dec | `count_rows` (88 KB) | `index_delims` (88 KB) |
|-----------|------------------|-------------:|---------:|-----------:|-----------:|---------------------:|-----------------------:|
| **Windows 11 Host** | MSVC `14.52` `ml64.exe` (`/MT`, `KERNEL32.dll` only) | 25.34 µs | **12.88 µs** | 14.40 µs | **5.75 µs** | 0.88 µs (99.99 GB/s) | 3.18 µs (27.71 GB/s) |
| **Ubuntu 26.04.1 LTS** | GCC `15.2.0` (`glibc 2.43`) | **22.89 µs** | 17.99 µs | **7.29 µs** | 6.10 µs | **0.76 µs (115.27 GB/s)** | **2.99 µs (29.50 GB/s)** |
| **Debian 12 Bookworm** | GCC `12.2.0` (`glibc 2.36`) | 26.85 µs | 17.35 µs | 7.61 µs | 6.15 µs | 1.00 µs (88.57 GB/s) | 3.17 µs (27.78 GB/s) |
| **Alpine 3.24** | GCC `15.2.0` (`musl 1.2.6`) | 24.27 µs | 18.94 µs | 18.10 µs | 6.30 µs | 0.83 µs (106.05 GB/s) | 3.08 µs (28.59 GB/s) |

### ISA Scaling (Windows 11 Host, 88,173 B, 1,000-row UTF-8 payload)

| ISA Path (forced via `isa_flags`) | `axon_asm_count_rows` | Throughput | `axon_asm_index_row_delims` | Throughput |
|-----------------------------------|-----------------------|------------|-----------------------------|------------|
| **Scalar** (`AXON_CPU_NONE`) | 22.91 µs | 3.85 GB/s | 56.17 µs | 1.57 GB/s |
| **SSE4.2** (`AXON_CPU_SSE42 \| POPCNT`) | 1.59 µs | 55.51 GB/s | 4.75 µs | 18.55 GB/s |
| **AVX2+BMI1** (`AXON_CPU_AVX2 \| BMI1 \| POPCNT`) | **0.88 µs** | **99.99 GB/s (26.0x)** | **3.18 µs** | **27.71 GB/s (17.7x)** |

### C# + Assembly Wrapper vs Pure C# (`assembler/csharp/Axon.Assembler.Bench`, BenchmarkDotNet `0.16.0-preview.2`, `.NET 11.0`)

Powered by [`csharp/src/Axon.Native`](../csharp/src/Axon.Native) and **`AdaskoTheBeAsT.Interop.Unmanaged` 5.1.0** (`UnmanagedLibrary`, `PinnedLibraryCache`, `UnmanagedScratchBuffer`, `NativeExecutionGuard`, and `delegate* unmanaged[Cdecl, SuppressGCTransition]`), benchmarked head-to-head against **Pure C# SIMD + SourceGen** (`AxonSimdKernels`, `BinaryV3CodeEmitter`, fast `u64` decimals, single-pass SIMD offset tape, `Span<T>` zero-GC struct APIs), verified byte-for-byte identical (`63,823 B` v1 UTF-8, `63,699 B` Binary v3):

| Operation & Mode (1,000 Employees) | Windows 11 Host | Ubuntu 26.04 (`glibc 2.43`) | Debian 12 (`glibc 2.36`, in-proc) | Alpine 3.24 (`musl 1.2.6`) | Allocated |
|------------------------------------|----------------:|----------------------------:|----------------------------------:|---------------------------:|----------:|
| **v1 SER: Pure C# `Utf8String` struct (SG, reuse)** | **20.66 µs** | **21.90 µs** | **21.98 µs** | **21.95 µs** | **0 B** |
| **v1 SER: Pure C# `Utf8String` (SG, reuse)** | 20.83 µs | 22.71 µs | 22.68 µs | 22.37 µs | **0 B** |
| v1 SER: Pure C# `Utf8String` (SG, alloc) | 28.02 µs | 38.86 µs | 38.88 µs | 50.35 µs | 63.9 KB |
| v1 SER: C# + ASM Wrapper (struct, scratch) | 31.56 µs | 32.61 µs | 32.27 µs | 33.38 µs | 0 B |
| v1 SER: C# + ASM Wrapper (class, scratch) | 31.73 µs | 33.99 µs | 31.82 µs | 33.02 µs | 0 B |
| v1 SER: Pure C# `string` (SG, alloc) | 40.89 µs | 54.99 µs | 50.04 µs | 65.34 µs | 63.9 KB |
| **v1 PARSE: C# + ASM Wrapper (struct, zero-GC)** | **16.18 µs** | **20.85 µs** | **20.45 µs** | **19.85 µs** | **0 B** |
| v1 PARSE: Pure C# `Utf8String` struct (SG, zero-GC) | 22.20 µs | 21.51 µs | 22.18 µs | 21.36 µs | **0 B** |
| **v1 PARSE: C# + ASM Wrapper (class, zero-copy)** | **24.38 µs** | **39.73 µs** | **41.84 µs** | **56.13 µs** | 104.1 KB |
| v1 PARSE: Pure C# `Utf8String` (SG, zero-copy) | 35.55 µs | 48.34 µs | 48.23 µs | 62.66 µs | 104.1 KB |
| v1 PARSE: Pure C# `string` (SG) | 95.62 µs | 125.40 µs | 127.53 µs | 149.30 µs | 241.7 KB |
| **BinV3 ENC: Pure C# `Utf8String` struct (SG, reuse)** | **9.51 µs** | **10.80 µs** | **10.92 µs** | **10.88 µs** | **0 B** |
| BinV3 ENC: Pure C# `Utf8String` (SG, reuse) | **10.13 µs** | 11.71 µs | 11.93 µs | **11.66 µs** | **0 B** |
| BinV3 ENC: C# + ASM Wrapper (class, scratch) | 10.72 µs | **11.61 µs** | **11.55 µs** | 11.72 µs | **0 B** |
| **BinV3 ENC: C# + ASM Wrapper (class, alloc)** | **17.28 µs** | **26.09 µs** | **26.01 µs** | **33.86 µs** | 63.7 KB |
| BinV3 ENC: Pure C# `Utf8String` (SG, alloc) | 17.33 µs | 26.33 µs | 26.56 µs | 35.93 µs | 63.8 KB |
| BinV3 ENC: Pure C# `string` (SG, alloc) | 31.08 µs | 36.01 µs | 43.23 µs | 44.30 µs | 63.8 KB |
| **BinV3 DEC: C# + ASM Wrapper (struct, zero-GC)** | **12.44 µs** | **15.30 µs** | **15.04 µs** | **14.56 µs** | **0 B** |
| BinV3 DEC: Pure C# `Utf8String` struct (SG, zero-GC) | 16.07 µs | 17.50 µs | 18.01 µs | 17.28 µs | **0 B** |
| **BinV3 DEC: C# + ASM Wrapper (class, zero-copy)** | **21.29 µs** | **31.50 µs** | **32.04 µs** | **38.73 µs** | 104.1 KB |
| BinV3 DEC: Pure C# `Utf8String` (SG, zero-copy) | 24.96 µs | 40.06 µs | 39.24 µs | 51.30 µs | 104.1 KB |
| BinV3 DEC: Pure C# `string` (SG) | 65.54 µs | 96.39 µs | 96.02 µs | 125.87 µs | 240.4 KB |

### Micro-Kernels: Pure C# SIMD (`AxonSimdKernels`) vs `Axon.Native` ASM (Windows 11, BenchmarkDotNet `0.16.0-preview.2`, `.NET 11.0`)

After upgrading `axon_asm_pack_bools`, `axon_asm_unpack_bools`, `axon_asm_zigzag_delta_encode_i32`, and `axon_asm_zigzag_delta_decode_i32` to AVX2 in both MASM and GAS, **hand-written x86-64 Assembly sweeps all 5 of 5 micro-kernels**:

| Micro-Kernel | Pure C# Scalar | Pure C# SIMD (`AxonSimdKernels`) | C# + `Axon.Native` ASM (AVX2) | Winner |
|--------------|---------------:|---------------------------------:|------------------------------:|--------|
| `PackBooleans` (1,000 bools) | 582.58 ns | 18.18 ns (**32.0x** vs scalar) | **12.25 ns** (**47.6x** vs scalar) | **ASM AVX2 (1.48x faster than C# SIMD)** |
| `UnpackBooleans` (1,000 bools) | 374.48 ns | 16.61 ns (**22.5x** vs scalar) | **14.42 ns** (**26.0x** vs scalar) | **ASM AVX2 (1.15x faster than C# SIMD)** |
| `DeltaVarInt32 Encode` (1,000 ints) | 476.19 ns | 230.08 ns (**2.07x** vs scalar) | **110.84 ns** (**4.30x** vs scalar) | **ASM AVX2 (2.08x faster than C# SIMD)** |
| `DeltaVarInt32 Decode` (1,000 ints) | 674.72 ns | 327.59 ns (**2.06x** vs scalar) | **189.39 ns** (**3.56x** vs scalar) | **ASM AVX2 (1.73x faster than C# SIMD)** |
| `CountRows` (64 KB UTF-8) | 685.84 ns (`Span.Count`) | — | **636.35 ns** | **ASM AVX2 (1.08x faster than `Span.Count`)** |

### Windows Nano Server (`ltsc2025` / `adaskothebeast/nanoserver:aspnet-x64`) Compatibility

- `dumpbin /DEPENDENTS` confirms both `assembler/build/axon_asm.dll` and `assembler/build/test_asm.exe` link statically (`/MT`) and import **only `KERNEL32.dll`** (zero `vcruntime140.dll`, `ucrtbase.dll`, or `USER32.dll`).
- `Axon.Assembler.Bench` provides `--inproc` (`BenchmarkDotNet.Toolchains.InProcess.Emit.InProcessEmitToolchain.Default`), allowing full BenchmarkDotNet `0.16.0-preview.2` execution inside minimal runtime-only containers (`adaskothebeast/nanoserver:aspnet-x64`, Debian/Alpine runtime images) without a `.NET SDK`.

## Build & Run

```powershell
# Windows (MASM ml64.exe + MSVC /MT)
pwsh -File assembler/build.ps1
.\assembler\build\test_asm.exe

# Linux (Alpine musl, Debian glibc, Ubuntu glibc — GCC or Clang + GAS)
sh assembler/build.sh --build-dir assembler/build-linux --run-tests

# CMake (Windows & Linux)
cmake -S assembler -B assembler/build-cmake -DCMAKE_BUILD_TYPE=Release
cmake --build assembler/build-cmake --config Release
ctest --test-dir assembler/build-cmake -C Release

# C# + ASM Wrapper BenchmarkDotNet 0.16.0-preview.2 suite
dotnet run --project assembler/csharp/Axon.Assembler.Bench/Axon.Assembler.Bench.csproj -c Release -f net11.0 -- --verify
dotnet run --project assembler/csharp/Axon.Assembler.Bench/Axon.Assembler.Bench.csproj -c Release -f net11.0 -- --filter "*"

# SDK-free minimal containers (Debian / Nano Server)
dotnet publish assembler/csharp/Axon.Assembler.Bench/Axon.Assembler.Bench.csproj -c Release -f net11.0 -o ./pub
dotnet ./pub/Axon.Assembler.Bench.dll --inproc --filter "*AssemblerVsPureCSharpBenchmarks*"
```

## C# Interop

See [`csharp/src/Axon.Native`](../csharp/src/Axon.Native) for the cross-platform managed `.NET 10 / 11` bridge (`win-x64`, `linux-x64`, `linux-musl-x64`) powered by **`AdaskoTheBeAsT.Interop.Unmanaged` 5.1.0**.
