# AXON - C++20 Implementation

High-performance, zero-dependency C++20 library implementing **AXON v1**, **AXON v2.0 (CompactLlm)**, **legacy `@schema`/`@data`**, and **Columnar Binary v3** with full wire compatibility across the C#, Rust, TypeScript, and C implementations.

## Features

- **Zero-regex, zero-`stringstream` core**: Built on `std::string_view`, `std::from_chars`, `std::to_chars`, `std::span`, and Howard Hinnant O(1) civil-date arithmetic.
- **Full backwards compatibility**: Preserves `axon::AxonParser::parse`, `Schema`, `FieldDefinition`, `DataBlock`, `ParseResult`, `AxonValue`, and legacy `@schema`/`@data` blocks.
- **High-throughput flat API**: `FastDataBlock`, `AxonParser::parse_fast`, `AxonSerializer` overloads, and `AxonBinarySerializer::decode_fast` eliminate per-row `std::map` allocations.
- **AXON v1 & v2.0 Text Format**:
  - Standard v1 headers: `` `Name[N]{...} ``, `Name[N](...)`, custom delimiters (`|`, `,`, `\t`, `;`).
  - Compact v2.0 headers: `` `Name[N,v2@yyMMdd](id:I+,name,dept[Eng,Ops]=0,ok:B=1,ts:T+) ``.
  - All AXON types: `S` (String), `I` (Integer), `F` (Float), `D` (Decimal), `B` (Boolean), `T` (Timestamp).
  - Full v2.0 modifiers: `?` nullable, `+` delta (`I+`, `T+`), `[v0,v1,...]` inline dictionary, `=default` / `=_` default elision, `^` repeat-previous-row marker, trailing default omission, and `@yyMMdd` / `@yyyyMMdd` base-date relative timestamps (`days+sec`, `days`, `HH:mm:ss[.fff]`, `yyMMddHHmmss`, ISO-8601).
- **AXON Serializer (`axon::AxonSerializer`)**:
  - `serialize(...)` for standard AXON v1 output.
  - `serialize_compact_llm(...)` for automatic AXON v2.0 CompactLlm compression (auto `@yyMMdd`, `I+`, `T+`, inline dictionaries, majority defaults, `^` repeat markers, trailing default omission).
- **Columnar Binary v3 (`axon::AxonBinarySerializer`)**:
  - Exact v3 wire frame (`0x03`, flags including `HAS_ROW_NULLS`, `AOT_AXON_FRAME`).
  - Column-oriented encoding: UTF-8 strings, ZigZag64 + VarInt delta-encoded integers and timestamps (whole-second UTC ticks and full 100ns `.NET` ticks), IEEE-754 little-endian `double`/`float`, LSB-first bit-packed booleans, and `.NET` 128-bit Decimal (`lo, mid, hi, flags`).
  - Full decoder support for all 21 `BinaryTypeKind` tags.

## Headers

Include either the umbrella header or the core header:

```cpp
#include "axon.hpp"        // Umbrella header
// or
#include "axon_parser.hpp" // Core header
```

## Usage

### 1. Parsing Legacy `@schema` / `@data`, v1, and v2.0

```cpp
#include "axon.hpp"
#include <iostream>

std::string axon_data = R"(
@schema User
id:I
name:S
active:B
age:I?
@end

@data User[2]
1|Alice|1|28
2|Bob|0|_
@end
)";

auto result = axon::AxonParser::parse(axon_data);

for (const auto& block : result.data_blocks) {
    for (const auto& row : block.rows) {
        auto id = std::get<int64_t>(row.at("id"));
        const auto& name = std::get<std::string>(row.at("name"));
        std::cout << "ID: " << id << ", Name: " << name << "\n";
    }
}
```

### 2. Zero-Map Fast Parsing & AXON v2.0 CompactLlm Serialization

```cpp
#include "axon.hpp"

axon::Schema schema;
schema.name = "AuditEvent";
schema.fields = {
    {"id",         axon::AxonType::Integer,   false},
    {"actor",      axon::AxonType::String,    false},
    {"service",    axon::AxonType::String,    false},
    {"ok",         axon::AxonType::Boolean,   false},
    {"latency_ms", axon::AxonType::Float,     false},
    {"ts",         axon::AxonType::Timestamp, false},
};

// Serialize rows or a FastDataBlock to AXON v2.0 CompactLlm
std::string v2_text = axon::AxonSerializer::serialize_compact_llm(schema, block);

// Parse directly into flat row-major FastDataBlock (no std::map overhead)
auto parsed = axon::AxonParser::parse_fast(v2_text);
const auto& decoded_block = parsed.data_blocks[0];
int64_t first_id = std::get<int64_t>(decoded_block.at(0, 0));
```

### 3. Columnar Binary v3

```cpp
#include "axon.hpp"

// Encode FastDataBlock (or std::vector<std::map<std::string, AxonValue>>)
std::vector<uint8_t> bytes = axon::AxonBinarySerializer::encode(schema, block);

// Fast columnar decode (flat FastDataBlock)
axon::FastDataBlock fast_block = axon::AxonBinarySerializer::decode_fast(bytes);

// Map-based decode (Schema + DataBlock)
axon::BinaryDecodeResult res = axon::AxonBinarySerializer::decode(bytes);
```

## Type Mappings

| AXON Type | C++ `AxonValue` Alternative | Notes |
|-----------|-----------------------------|-------|
| `S` | `std::string` | Default type when omitted in v2 headers |
| `I` | `int64_t` | Supports `I+` delta encoding |
| `F` | `double` | IEEE-754 double precision |
| `D` | `double` | Decimal text & `.NET` 96-bit Binary v3 Decimal |
| `B` | `bool` | `1`/`0`, `true`/`false`; bit-packed in Binary v3 |
| `T` | `std::string` (ISO-8601) | Supports `T+` delta & `@yyMMdd` base date |
| `?` (null) | `std::monostate` | Null sentinel `_` in text; bitmask in Binary v3 |

## Build & Test

### Windows (MSVC via `build.ps1`)

Requires Visual Studio 2022+ / Build Tools with C++ x64 toolset:

```powershell
# Build axon_parser.lib, example.exe, and test_axon.exe with /O2 /W4 /std:c++20
.\build.ps1

# Build and run example.exe + test_axon.exe (unit tests + benchmark)
.\build.ps1 -RunTests
```

### Cross-Platform (CMake 3.20+ & CTest)

```bash
# Configure
cmake -B build -DCMAKE_BUILD_TYPE=Release

# Build
cmake --build build --config Release

# Run test suite (6,371 assertions + 1,000-row benchmark)
ctest --test-dir build -C Release --output-on-failure

# Run example
./build/example                 # Linux/macOS
.\build\Release\example.exe     # Windows
```

## Benchmark Results

Measured on the standard **1,000-row Employee** dataset (`id:I`, `name:S`, `email:S`, `department:S`, `salary:D`, `years_experience:I`, `active:B`) compiled with MSVC 14.52 (`/O2 /W4 /std:c++20`, x64):

### Payload Size

| Format | Size (bytes) | Reduction vs JSON |
|--------|-------------:|------------------:|
| JSON (minified) | 145,226 | baseline |
| AXON v1 text | 64,109 | -55.9% |
| AXON Binary v3 | 64,081 | -55.9% |
| AXON v2.0 CompactLlm | 53,352 | -63.3% |

### Throughput & Latency (1,000 rows, averaged over 200 fast / 50 map iterations)

| Operation | Latency |
|-----------|--------:|
| Binary v3 `decode_fast` | 78.6 us |
| Binary v3 `encode` (`FastDataBlock`) | 87.0 us |
| AXON v1 `serialize` (`FastDataBlock`) | 113.7 us |
| AXON v2.0 `parse_fast` | 244.1 us |
| AXON v1 `parse_fast` | 254.0 us |
| AXON v2.0 CompactLlm `serialize` (`FastDataBlock`) | 433.3 us |
| Binary v3 `decode` (`std::map` rows) | 626.9 us |
| AXON v2.0 `parse` (`std::map` rows) | 848.9 us |
| AXON v1 `parse` (`std::map` rows) | 929.3 us |

## Requirements

- C++20 compiler (MSVC 2022+, GCC 11+, Clang 14+)
- CMake 3.20+ (or `build.ps1` on Windows with MSVC)
- Zero external dependencies
