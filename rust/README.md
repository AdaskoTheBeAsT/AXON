# AXON v2.0 — High-Performance Rust Implementation

Zero-copy, SIMD-accelerated AXON v2.0 parser, serializer, columnar Binary v3 codec, and Zstandard/GZip compressor for Rust (Edition 2024, MSRV 1.85+), 100% wire-compatible with the `.NET` AXON v2.0 library.

## Highlights

- **100% AXON v1.0 & v2.0 Wire Compatibility** — Bidirectional verified wire compatibility with C# (`AxonSerializer`, `AxonV2Encoder`, `AxonBinarySerializer` v3 + Zstandard/GZip), plus legacy `@schema`/`@data` parsing.
- **Zero-Reflection `#[derive(AxonRow)]` Proc-Macro (`axon-derive`)** — Generates monomorphized `AxonWrite`, `AxonRead<'a>` (supporting `&'a str` and `Cow<'a, str>` zero-copy borrowing), and `AxonColumnar<'a>` (Binary v3) codecs with `#[axon(name = "...")]`, `#[axon(rename = "...")]`, and `#[axon(skip)]`.
- **Up to 6.2 GiB/s Throughput** — **6.79x faster** serialization and **8.24x faster** borrowed deserialization than `serde_json` on 1,000 Employees; **5.66x–6.24x faster** on wide 22-column GitHubRepos.
- **Zero-Copy Borrowed Deserialization** — Borrow unescaped `&'a str` slices straight from the UTF-8 AXON or Binary v3 input buffer with zero per-field heap allocations.
- **AXON v2.0 `CompactLlm` Mode** — Defaults (`col=val`), inline dictionaries (`col[a,b]=0`), monotonic integer deltas (`I+`), multi-column timestamp epochs (`@yyMMdd`, `T+`), repeat markers (`^`), leading-zero decimal stripping (`.5`), and trailing default omission.
- **Columnar Binary v3 + Zstandard / GZip** — Columnar validity bitmaps, ZigZag+VarInt integer/timestamp deltas, optional Zstandard/GZip framing (up to **12.26x smaller** than JSON), plus reusable Zstandard dictionary codecs.

## Crate Layout

```text
rust/
├── Cargo.toml                  # Workspace + axon-parser crate (v2.0.0)
├── axon-derive/
│   └── src/lib.rs              # #[derive(AxonRow)] proc-macro
├── src/
│   ├── lib.rs                  # Public API facade & high-level helpers
│   ├── simd.rs                 # AVX2 / SSE2 / NEON / 64-bit SWAR row splitting & fused string copy
│   ├── writer.rs               # Unsafe-free/bounds-elided single-buffer AXON UTF-8 writer
│   ├── reader.rs               # Stack-allocated MaybeUninit<u32> row reader + hoisted AVX2 loops
│   ├── traits.rs               # AxonWrite, AxonRead<'a>, AxonColumnar<'a>, CellRead<'a>
│   ├── v2.rs                   # AXON v2.0 CompactLlm encoder (Boyer-Moore) & zero-alloc decoder
│   ├── binary.rs               # Columnar Binary v3 wire codec + AOT frame reader
│   ├── compression.rs          # Zstandard (with dictionary support) & GZip framing
│   ├── fast_num.rs             # 2-digit paired LUT formatting & branchless SWAR integer parsing
│   ├── fast_time.rs            # Register-only Howard Hinnant civil date math & ISO-8601 codec
│   ├── types.rs                # AxonDecimal (fast u64 path), AxonTimestamp, AxonOptions, Schema
│   ├── error.rs                # Typed AxonError & Result
│   ├── parser.rs               # Dynamic & zero-copy borrowed document parser + streaming callback
│   └── main.rs                 # Runnable showcase binary (`example`)
├── tests/
│   └── axon_tests.rs           # 14 integration, SIMD boundary, edge-case & C# wire interop tests
└── benches/
    └── axon_benchmarks.rs      # Criterion benchmarks vs serde_json and csv
```

## Quick Start

### Typed Zero-Copy Serialization & Deserialization (`#[derive(AxonRow)]`)

```rust
use axon_parser::{
    AxonDecimal, AxonOptions, AxonRow, AxonTimestamp, CompressionAlgorithm,
    deserialize_binary, deserialize_rows, serialize_binary_compressed,
    serialize_rows, serialize_rows_into, serialize_rows_with_options,
};

#[derive(Debug, AxonRow)]
#[axon(name = "Employee")]
struct Employee {
    id: i32,
    name: String,
    department: String,
    salary: AxonDecimal,
    active: bool,
    hire_date: AxonTimestamp,
}

// Borrow directly from the AXON or Binary v3 input buffer (zero String allocations!)
#[derive(Debug, AxonRow)]
#[axon(name = "Employee")]
struct EmployeeRef<'a> {
    id: i32,
    name: &'a str,
    department: &'a str,
    salary: AxonDecimal,
    active: bool,
    hire_date: AxonTimestamp,
}

fn demo(employees: &[Employee]) -> axon_parser::Result<()> {
    // 1. AXON v1.0 UTF-8 text (fastest text path; reuse a Vec<u8> across requests for 4.2+ GiB/s)
    let v1: String = serialize_rows(employees);
    let borrowed: Vec<EmployeeRef<'_>> = deserialize_rows(&v1, true)?;

    let mut reusable = Vec::with_capacity(64 * 1024);
    serialize_rows_into(employees, &mut reusable)?;

    // 2. AXON v2.0 CompactLlm (smallest LLM token count, 100% lossless)
    let v2: String = serialize_rows_with_options(employees, &AxonOptions::compact_llm())?;
    let owned: Vec<Employee> = deserialize_rows(&v2, true)?;

    // 3. Columnar Binary v3 + Zstandard (10.8x–12.3x smaller than JSON, C#-compatible)
    let zstd_bytes = serialize_binary_compressed(employees, CompressionAlgorithm::Zstandard, 3)?;
    let restored: Vec<Employee> = deserialize_binary(&zstd_bytes)?;
    let _ = (borrowed, owned, restored);
    Ok(())
}
```

### Dynamic & Streaming Parsing

```rust
use axon_parser::{for_each_row, parse, parse_borrowed};

let input = "`User[2](id:I,name:S,age:I?)\n1|Alice|28\n2|Bob|_\n~";

// Zero-copy borrowed document view
let doc = parse_borrowed(input, true).unwrap();
assert_eq!(doc.blocks[0].row_count, 2);

// Zero-allocation row streaming callback
for_each_row(input, |schema, row_idx, row| {
    println!("{}[{}] id={}", schema.name, row_idx, row.raw_str(0));
}).unwrap();

// Owned compatibility API (legacy @schema/@data and compact v1/v2 blocks)
let owned = parse(input).unwrap();
assert_eq!(owned.data_blocks[0].rows.len(), 2);
```

## Rust Performance Techniques Used

1. **Runtime-Dispatched SIMD Bitmask Scanning (`simd.rs`)** — Scans 32 bytes/iter on AVX2, 16 bytes/iter on SSE2/NEON, or 8 bytes/iter via 64-bit SWAR to locate row delimiters (`|`, `,`, `\`, `"`) and validate + copy clean strings in a single pass, including an overlapping 8-byte branchless SWAR fast path for 8..15 byte strings.
2. **Hoisted `#[target_feature(enable = "avx2")]` Batch Loops (`traits.rs`, `reader.rs`)** — Checks AVX2 availability once per block rather than per row or per string, eliminating per-call feature checks and `vzeroupper` transition overhead across inner row loops.
3. **Uninit Stack Field Arrays (`reader.rs`)** — Uses `[const { MaybeUninit<u32>::uninit() }; 64]` in `RowReader` so up to 64 columns per row are split on the stack without zeroing 256 bytes per row or allocating on the heap.
4. **Fast `u64` `AxonDecimal` Path (`types.rs`, `writer.rs`)** — Up to 18-digit decimals parse and format through 64-bit arithmetic (with a specialized `scale == 2` path and unchecked pre-reserved buffer writes), bypassing 128-bit division on virtually all financial values.
5. **2-Digit Paired LUT + Register-Only Calendar Math (`fast_num.rs`, `fast_time.rs`)** — Formats integers and ISO-8601 timestamps two digits per lookup and converts civil dates via Howard Hinnant's O(1) register-only algorithm plus SWAR 4-digit year parsing (no OS/TLS calls).
6. **Zero-Allocation v2 State & Boyer-Moore Majority Vote (`v2.rs`)** — Uses O(N), zero-allocation Boyer-Moore Majority Vote to pick column defaults during v2 encode, and reuses per-column `prev_bufs` + pre-resolved defaults during v2 decode.
7. **Fast Columnar Binary v3 Codec (`binary.rs`, `axon-derive`)** — Inline 1-byte `read_var_u32` and 1–2 byte `read_var_u64` fast paths, SWAR ASCII validation in `read_utf8_str`, callback-based `read_timestamp_col_into`, and compile-time `ESTIMATED_BINARY_ROW_BYTES` buffer pre-sizing.
8. **Release Profile Tuning (`Cargo.toml`)** — `lto = "fat"`, `codegen-units = 1`, `opt-level = 3`, `panic = "abort"` (for release), combined with `ryu`, `fast-float2`, `memchr`, and `rustc-hash`.

## Verified Criterion Benchmarks

Measured with Criterion (`--sample-size 60`, `rustc 1.100.1`, Windows 11 x64, Intel Core i9-13980HX, `lto = "fat"`, `codegen-units = 1`). Throughput is measured relative to the AXON v1 UTF-8 payload size (64,073 B for Employees; 177,812 B for GitHubRepos).

### 1,000 Employees (7 columns)

**Wire Sizes:** JSON `145,003 B` | CSV `67,058 B` | AXON v1 `64,073 B` | Binary v3 `63,983 B` | AXON v2 CompactLlm `53,105 B` | AXON v1 + Zstd `15,879 B` (9.1x) | **Binary v3 + Zstd `13,441 B` (10.8x)**

#### Serialize

| Method | Mean | Throughput | vs `serde_json` |
|--------|-----:|-----------:|----------------:|
| **AXON v1 (reuse buffer)** | **14.13 µs** | **4.22 GiB/s** | **6.79x faster** |
| **AXON v1 (fresh alloc)** | **15.84 µs** | **3.77 GiB/s** | **6.06x faster** |
| **AXON Binary v3** | **19.28 µs** | **3.09 GiB/s** | **4.98x faster** |
| `csv` | 92.41 µs | 661 MiB/s | 1.04x faster |
| `serde_json` | 95.93 µs | 637 MiB/s | baseline |
| AXON Binary v3 + Zstd (10.8x smaller) | 97.50 µs | 627 MiB/s | 1.02x slower |
| AXON v1 + Zstd (9.1x smaller) | 142.84 µs | 428 MiB/s | 1.49x slower |
| AXON v2 CompactLlm | 260.32 µs | 235 MiB/s | 2.71x slower |

#### Deserialize

| Method | Mean | Throughput | vs `serde_json` |
|--------|-----:|-----------:|----------------:|
| **AXON Binary v3 (zero-copy `&str`)** | **13.56 µs** | **4.40 GiB/s** | **8.24x faster** (vs borrowed JSON) |
| **AXON v1 (zero-copy `&str`)** | **25.89 µs** | **2.31 GiB/s** | **4.32x faster** (vs borrowed JSON) |
| **AXON Binary v3 (owned `String`)** | **92.20 µs** | **663 MiB/s** | **2.79x faster** (vs owned JSON) |
| `serde_json` (borrowed `&str`) | 111.79 µs | 547 MiB/s | borrowed baseline |
| **AXON v1 (owned `String`)** | **113.83 µs** | **537 MiB/s** | **2.26x faster** (vs owned JSON) |
| **AXON Binary v3 + Zstd (owned)** | **128.33 µs** | **476 MiB/s** | **2.00x faster** (vs uncompressed JSON) |
| **AXON v1 + Zstd (owned)** | **151.39 µs** | **404 MiB/s** | **1.70x faster** (vs uncompressed JSON) |
| `csv` (owned `String`) | 210.00 µs | 291 MiB/s | 1.22x faster (vs owned JSON) |
| **AXON v2 CompactLlm (owned)** | **216.69 µs** | **282 MiB/s** | **1.19x faster** (vs owned JSON) |
| `serde_json` (owned `String`) | 257.06 µs | 238 MiB/s | owned baseline |

### 500 GitHubRepos (22 columns, 3 `AxonTimestamp`s)

**Wire Sizes:** JSON `313,494 B` | AXON v1 `177,812 B` | Binary v3 `137,603 B` | AXON v2 CompactLlm `108,374 B` | AXON v1 + Zstd `27,628 B` (11.3x) | **Binary v3 + Zstd `25,566 B` (12.3x)**

#### Serialize

| Method | Mean | Throughput | vs `serde_json` |
|--------|-----:|-----------:|----------------:|
| **AXON Binary v3** | **28.22 µs** | **5.87 GiB/s** | **5.66x faster** |
| **AXON v1 (reuse buffer)** | **36.18 µs** | **4.58 GiB/s** | **4.41x faster** |
| **AXON v1 (fresh alloc)** | **39.16 µs** | **4.23 GiB/s** | **4.08x faster** |
| `serde_json` | 159.64 µs | 1.04 GiB/s | baseline |
| AXON Binary v3 + Zstd (12.3x smaller) | 170.42 µs | 995 MiB/s | 1.07x slower |
| AXON v2 CompactLlm | 735.82 µs | 230 MiB/s | 4.61x slower |

#### Deserialize

| Method | Mean | Throughput | vs `serde_json` |
|--------|-----:|-----------:|----------------:|
| **AXON Binary v3 (zero-copy `&str`)** | **26.65 µs** | **6.21 GiB/s** | **6.24x faster** (vs borrowed JSON) |
| **AXON v1 (zero-copy `&str`)** | **44.65 µs** | **3.71 GiB/s** | **3.72x faster** (vs borrowed JSON) |
| **AXON Binary v3 (owned `String`)** | **142.95 µs** | **1.16 GiB/s** | **3.78x faster** (vs owned JSON) |
| `serde_json` (borrowed `&str`) | 166.27 µs | 1,020 MiB/s | borrowed baseline |
| **AXON v1 (owned `String`)** | **175.84 µs** | **964 MiB/s** | **3.08x faster** (vs owned JSON) |
| **AXON Binary v3 + Zstd (owned)** | **209.46 µs** | **810 MiB/s** | **2.58x faster** (vs uncompressed JSON) |
| **AXON v2 CompactLlm (owned)** | **332.00 µs** | **511 MiB/s** | **1.63x faster** (vs owned JSON) |
| `serde_json` (owned `String`) | 540.78 µs | 314 MiB/s | owned baseline |

## Build, Test & Benchmark

```bash
cd rust

# Run the runnable example
cargo run --release --bin example

# Run all 14 integration, SIMD boundary, compression & C# wire compatibility tests
cargo test --release --all-features

# Lint with clippy (zero warnings)
cargo clippy --all-targets --all-features -- -D warnings

# Run Criterion benchmarks (system allocator vs mimalloc)
cargo bench --bench axon_benchmarks
cargo bench --features mimalloc --bench axon_benchmarks

# Run 8-thread retention & tail-latency load probe (system allocator vs mimalloc)
cargo run --release --example retention_load -- --threads 8 --retain 256 --duration 2.5
cargo run --release --features mimalloc --example retention_load -- --threads 8 --retain 256 --duration 2.5
```

*(On Windows, enabling `--features mimalloc` cuts single-threaded owned-`String` deserialization from `95.39 µs` to **`36.16 µs`** on Binary v3 and from `120.72 µs` to **`49.46 µs`** on v1, and reaches `99,708 ops/s` / `176.5 µs` p99 / `295.0 µs` p99.9 under 8-thread retention of 2,048 live batches.)*

## Feature Flags

| Feature | Default | Description |
|---------|:-------:|-------------|
| `derive` | yes | Re-exports `#[derive(AxonRow)]` from `axon-derive` |
| `zstd` | yes | Zstandard compression & reusable dictionary codecs (`zstd`) |
| `gzip` | yes | GZip compression & decompression (`flate2`) |
| `serde` | no | Enables `serde::Serialize`/`Deserialize` on `AxonDecimal` and `AxonTimestamp` |
| `mimalloc` | no | Optional global allocator (`mimalloc`) for benchmarks and retention load probes |
