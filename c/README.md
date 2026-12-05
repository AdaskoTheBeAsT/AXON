# AXON C11 Implementation (`axon`)

Zero-dependency **C11** implementation of **AXON v2.0** (`CompactLlm`) and **Columnar Binary v3**, wire-compatible with C#, Rust, TypeScript, C++, Java, Go, and Free Pascal.

## Features

- **Bump-arena allocator**: Single O(chunks) `axon_document_free()` releases an entire parsed or constructed document with zero leaks and minimal `malloc` traffic.
- **Flat row-major cell storage**: `block->cells[row * col_count + col]` for cache-friendly columnar and row scans.
- **Full AXON v1, v2.0 & Legacy support**:
  - Compact headers: `` `Name[N](...) ``, `` `Name[N]{...} ``, custom delimiters (`|`, `,`, `\t`, `;`).
  - AXON v2.0 `CompactLlm`: `v2@yyMMdd` base date, `I+` integer deltas (implicit `+1`), `T+` second deltas, `[v0,v1,...]` inline string dictionaries, `=default` / `=_` defaults, `^` repeat markers, and trailing default omission.
  - Legacy `@schema` / `@data` / `@end` blocks.
- **Columnar Binary v3**: Exact `0x03` wire format with row/column validity bitmaps, ZigZag32/64 + VarInt delta encoding for `Int32`/`Int64`/`DateTime` (`.NET` 100ns ticks & whole-second ticks), LSB-first bit-packed booleans, IEEE-754 little-endian floats/doubles, and `.NET` 96-bit Decimal decode support.
- **Optional x86-64 SIMD assembly kernels**: Can be paired with [`../assembler`](../assembler) (`axon_asm_static.lib` / `axon_asm.dll`) for AVX2/AVX-512 row scanning.

## Build & Run

### Windows (MSVC x64)

```powershell
pwsh -File c/build.ps1 -RunTests
```

### CMake (Windows / Linux / macOS)

```bash
cmake -S c -B c/build -DCMAKE_BUILD_TYPE=Release
cmake --build c/build --config Release
ctest --test-dir c/build -C Release --output-on-failure
```

## Measured Benchmarks (MSVC 14.52 `/O2 /std:c11`, i9-13980HX, Windows 11 x64)

1,000 Employees × 7 columns (`id`, `name`, `email`, `department`, `salary`, `active`, `joined`), 300 iterations:

| Format / Operation | Mean | Throughput | Payload Size |
|--------------------|-----:|-----------:|-------------:|
| **AXON Binary v3 Encode** | **46.73 µs** | **1,396.2 MB/s** | 65,240 B |
| **AXON Binary v3 Decode** | **92.15 µs** | **708.0 MB/s** | 65,240 B |
| **AXON v1 Serialize** | **107.31 µs** | **837.5 MB/s** | 89,875 B |
| **AXON v2 CompactLlm Serialize** | **152.14 µs** | **406.7 MB/s** | **61,878 B** (-31.2% vs v1) |
| **AXON v2 CompactLlm Parse** | **268.01 µs** | **230.9 MB/s** | 61,878 B |
| **AXON v1 Parse** | **300.95 µs** | **298.6 MB/s** | 89,875 B |

## Quick Start

```c
#include "axon.h"
#include <stdio.h>
#include <string.h>

int main(void) {
    const char *src = "`User[2](id:I,name:S,active:B)\n1|Alice|1\n2|Bob|0\n~\n";
    axon_document_t *doc = NULL;
    if (axon_parse(src, strlen(src), NULL, &doc) == AXON_OK) {
        const axon_block_t *blk = axon_doc_get_block(doc, 0);
        const char *name = NULL;
        axon_value_as_string(axon_block_get_cell(blk, 0, 1), &name, NULL);
        printf("Row 0 name: %s\n", name);
        axon_document_free(doc);
    }
    return 0;
}
```
