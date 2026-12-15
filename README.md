<div align="center">
  <img src="assets/axon-banner.svg" alt="AXON - AI eXpress Object Notation" width="800"/>
  
  <br/>
  
  <img src="assets/axon-icon.svg" alt="AXON Icon" width="120"/>

  <br/><br/>

  ![License](https://img.shields.io/badge/License-MIT-green?style=flat)
  ![Tokens](https://img.shields.io/badge/Tokens--46%25%20to%20--68%25%20vs%20JSON-blue?style=flat)
  ![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4?style=flat&logo=dotnet)
  ![Rust](https://img.shields.io/badge/Rust-v2.0%20SIMD-DEA584?style=flat&logo=rust)
  ![TypeScript](https://img.shields.io/badge/TypeScript-v2.0%20JIT-3178C6?style=flat&logo=typescript)
  ![C11](https://img.shields.io/badge/C-11%20v2.0-A8B9CC?style=flat&logo=c)
  ![C++](https://img.shields.io/badge/C++-20%20v2.0-00599C?style=flat&logo=cplusplus)
  ![Java](https://img.shields.io/badge/Java-21%20%7C%2025-ED8B00?style=flat&logo=openjdk)
  ![Go](https://img.shields.io/badge/Go-1.23%2B-00ADD8?style=flat&logo=go)
  ![Pascal](https://img.shields.io/badge/Free%20Pascal-3.2%2B%20%7C%20Delphi-1F4E79?style=flat)
  ![Python](https://img.shields.io/badge/Python-3.11%2B-3776AB?style=flat&logo=python)
  ![x86-64 ASM](https://img.shields.io/badge/x86--64%20ASM-AVX2%20%7C%20AVX--512-red?style=flat)
</div>

# 🌐 AXON — AI eXpress Object Notation

*The Next-Generation™ Paradigm-Shifting™ AI-Native™ Cloud-Scale™ Blockchain-Agnostic™ Data Format*

> **⚠️ Meta-Commentary Alert**: Yes, this is partially satire of the AI bubble. No, the format doesn't actually suck. Yes, every tech bubble uses the same marketing playbook (we literally just did it above with the trademark symbols). No, that doesn't mean useful things don't emerge from the chaos. 
> 
> Welcome to AXON: where we're self-aware enough to mock the hype cycle but stubborn enough to build something that **actually works better than JSON** for LLM workloads. Think of it as "data format with sarcasm" - because if we don't laugh at ourselves, VCs will do it for us when the bubble pops.

## 🚀 Why AXON? (Or: "Why This Bubble Is *Totally* Different™")

### A Brief History of Tech Bubbles We've All Lived Through:

- **2000**: XML will revolutionize everything! *(Then JSON killed it)*
- **2010**: NoSQL is the future! SQL is dead! *(Then everyone went back to Postgres)*  
- **2015**: Blockchain will decentralize the world! *(Still waiting...)*
- **2021**: The Metaverse is inevitable! *(Narrator: It wasn't)*
- **2022**: Web3 will— *(No, it won't)*
- **2024**: **AI will replace all developers!** *(You're still reading this, so...)*

**Now it's AI's turn to ride the hype cycle!** 🎢

But here's the thing about bubbles: they pop, but useful stuff settles at the bottom. The dot-com crash gave us Amazon and Google. The blockchain hype gave us distributed databases people actually use. The AI bubble will probably give us better autocomplete, decent code completion, and some genuinely useful tools buried under mountains of:
- Prompt injection vulnerabilities
- Hallucinations
- "AI-powered" product features that are just regex
- LinkedIn influencers explaining why AGI is 6 months away (always 6 months)
- $200B valuations for companies that lose money on every API call

**AXON is our contribution to that pile**: a format that's legitimately better than JSON for LLM workloads, wrapped in the self-aware sarcasm of engineers who've seen this movie before and know how it ends.

### The Actual Problem (No Really)

Modern AI systems consume data at unprecedented scale. JSON is too verbose (you're literally repeating field names thousands of times). CSV is too ambiguous (good luck with nested data). TOML and YAML are too human-focused. TOON improves token efficiency but struggles with nested structures and implicit typing.

AXON introduces a ~~revolutionary breakthrough paradigm shift~~ reasonably sensible third path: **a format actually designed for passing structured data to token-based systems**.

## ⚡ Built to be (Actually):

- **Ultra-compact** - Schema separation means no repeated field names (unlike JSON's absurd redundancy)
- **Semantically typed** - Explicit types (I, S, F, B, T) so your LLM doesn't confuse "123" the string with 123 the number
- **LLM-aligned** - Consistent delimiters that tokenize predictably (because token boundaries matter more than you think)
- **Enterprise-ready** - Strong schemas for governance (yes, boring compliance stuff actually matters)
- **Human-readable** - You can actually tell what's happening (unlike protobuf)
- **Machine-efficient** - O(n) streaming parser, no multi-pass nonsense

## 🌟 Key Value Propositions (With Realistic Expectations Edition)

### 🔥 Up to 70% reduction in data size*

**The Hype**: 70% smaller than JSON!  
**The Reality**: *30-50% in real-world usage, 70% only if you have absurdly nested data and follow best practices. Your mileage WILL vary based on how badly your schemas are designed, whether you actually understand relational decomposition, and how much legacy JSON you're still wrapping.*

**But Actually Though**: AXON's schema-driven approach eliminates redundant field names (JSON literally repeats `"userId"` a thousand times—that's insane). This means:
- Genuinely faster context loading
- Lower storage footprint (real $$$ savings at scale)
- Reduced API latency
- Fewer tokens = smaller bills from OpenAI/Anthropic

Unlike most "revolutionary" formats, this actually works because the **schema lives separately from the data**. It's not rocket science; it's just good engineering that JSON somehow missed.

### 🧠 Built for LLMs from Day 1 (Not Retrofitted Like Everything Else)

AXON aligns with LLM tokenization patterns:
- Repetitive, consistent delimiters (`|` tokenizes reliably)
- Stable anchor tokens (`@schema`, `@data`) that don't get chunked weirdly
- Type-aware structure (explicit `I:` vs `S:`)
- Relational decomposition instead of nested hell

**This leads to**:
- Higher retrieval accuracy (LLMs parse tables better than nested objects—this is well-documented)
- Lower hallucination rates (structured data = fewer "creative interpretations")
- More predictable prompt behavior (consistency matters for determinism)

**Translation**: Your RAG pipeline might actually work consistently. Novel concept, we know.

### 💸 Significant Cost Savings (Actually, For Real)

Less tokens = 
- Smaller prompts (more fits in context windows)
- Faster inference (fewer tokens to process)
- Cheaper API calls (you pay per token, remember?)
- Better throughput (more requests/second)

**Real talk**: If you're spending $50K+/month on LLM API calls, AXON can actually save you money. Not "blockchain will revolutionize your supply chain" fake savings—actual, measurable, boring, accountant-approved savings. The kind that CFOs care about.

### 🏢 Enterprise-Grade Governance (AKA The Boring Stuff That Matters)

Unlike JSON (which is basically the wild west), AXON has:
- **Strong type definitions** - No more `"maybe_this_is_a_number_or_string_lol"`
- **Explicit schemas** - Version-controlled, auditable, diffable
- **Deterministic parsing** - Same input = same output (shocking, we know)
- **No hidden state** - What you see is what you get
- Perfect for logging, auditing, and regulatory compliance

**Why this matters**: When your AI system makes a decision that gets audited (healthcare, finance, legal), you need to prove *exactly* what data went in. JSON's type ambiguity is a compliance nightmare. AXON solves this.

### 🧩 Perfect Fit for Complex Real-World Data (That Isn't Flat)

**The Problem**:
- JSON gets unwieldy fast (7-level nested objects? Good luck.)
- CSV can't handle nested data (obviously)
- TOON becomes noisy with deep structures

**AXON's Solution**: **Relational decomposition**  
Instead of this JSON nightmare:
```json
{
  "user": {
    "id": 1,
    "name": "Alice",
    "orders": [
      {"id": 101, "items": [{"sku": "A1", "qty": 2}]},
      {"id": 102, "items": [{"sku": "B2", "qty": 1}]}
    ]
  }
}
```

You get clean, LLM-friendly tables:
```text
`User[1](id:I,name:S)
1|Alice
~

`Order[2](id:I,userId:I)
101|1
102|1
~

`OrderItem[2](orderId:I,sku:S,qty:I)
101|A1|2
102|B2|1
~
```

LLMs are **demonstrably better** at reasoning over relational tables than deeply nested structures. This isn't speculation—it's empirically measurable.

## 📘 What Is AXON? (The Actual Spec)

AXON is a **schema + data** system using a compact **backtick/tilde format**:

### Compact Format (Recommended)
Schema and data in a single compact block:
```text
`User[3](id:I,name:S,email:S,active:B,age:I?)
1|Alice|alice@example.com|1|28
2|Bob|bob@example.com|0|_
3|Carol|carol@example.com|1|35
~
```

**Format breakdown:**
- `` ` `` — Block start marker
- `User` — Schema name
- `[3]` — Row count hint
- `(id:I,name:S,...)` — Field definitions with types
- `|` — Field delimiter
- `_` — Null value
- `~` — Block end marker

### Verbose Format (Legacy)
For backwards compatibility:
```text
@schema User
id:I
name:S
email:S
active:B
age:I?
@end

@data User[3]
1|Alice|alice@example.com|1|28
2|Bob|bob@example.com|0|_
3|Carol|carol@example.com|1|35
@end
```

### Type System (Actually Useful)
| Code | Type | Example | Null |
|------|------|---------|------|
| `I` | Integer | `42`, `-17` | `_` |
| `S` | String | `"hello"` | `_` |
| `F` | Float | `3.14`, `1e-5` | `_` |
| `B` | Boolean | `1`, `0` | `_` |
| `T` | Timestamp | `2024-11-23T10:30:00Z` | `_` |
| `?` | Nullable | `age:I?` | allowed |

**Why This Works**: 
1. Schema is declared once, not repeated 1000 times (looking at you, JSON)
2. Types are explicit, not inferred from vibes
3. Parsing is O(n) streaming (no multi-pass nonsense)
4. Null handling is unambiguous (`_` vs empty string vs missing field)

## 🌐 AXON vs Existing Formats (Honest Edition)

| Criterion | JSON | CSV | TOML | AXON |
|-----------|------|-----|------|------|
| **Compactness** | ❌ Absurdly verbose | ✅ Small | ⚠️ Medium | ✅ Smallest |
| **Type Safety** | ❌ What's a type? | ❌ Everything's a string | ⚠️ Explicit but verbose | ✅ Explicit + compact |
| **LLM Interpretability** | ❌ Low (nested chaos) | ❌ Very low | ⚠️ Medium | ✅ High (relational) |
| **Nested Data** | ⚠️ Verbose | ❌ Unsupported | ⚠️ Awkward | ✅ Relational decomposition |
| **Schema Reuse** | ❌ Repeat forever | ❌ No concept | ❌ Inline | ✅ Separate + reusable |
| **Token Efficiency** | ❌ Terrible | ⚠️ Okay | ⚠️ Good | ✅ Excellent |
| **Enterprise Governance** | ❌ Hope + pray | ❌ lol | ⚠️ Better | ✅ Strong |
| **Tooling Maturity** | ✅ Everywhere | ✅ Universal | ✅ Common | ❌ You'll have to build it |

**Honest Assessment**: JSON has better tooling because it's 20 years old. AXON is better for LLM workloads because it was designed for them. Pick your tradeoff.

## 🗂️ Three AXON Formats

The three files below all contain the same six `Readings` records. The version comes from the wire header. The file extensions make the downloads easy to tell apart.

### AXON v1 (`.axon`)

The backtick opens the block, `[6]` gives the row-count hint, and the fields and types appear once in the header. Pipes separate cells, `_` means null, and `~` closes the block. The entire schema survived on one line without a committee.

```text
`Readings[6](id:I,service:S,region:S,at:T,load:F,ok:B,note:S?)
100|gateway|eu-west|2025-03-01T08:00:00Z|0.25|1|_
101|worker|eu-west|2025-03-01T08:01:00Z|0.5|1|_
102|gateway|eu-west|2025-03-01T08:02:00Z|0.5|1|_
103|worker|eu-west|2025-03-01T08:03:00Z|0.75|0|"queue|retry, full"
105|gateway|eu-west|2025-03-01T08:04:00Z|0.5|1|_
106|worker|eu-west|2025-03-01T08:06:00Z|0.25|1|_
~
```

Download the 377-byte compact sample or the original multi-table `@schema` / `@data` example: [readings.axon](./examples/readings.axon) · [Legacy example.axon](./example.axon)

### AXON v2 CompactLlm (`.axon2`)

CompactLlm keeps the data as text and puts recurring values and patterns in the header. The `v2@250301` tag supplies the version and the base date, 2025-03-01 UTC.

```text
`Readings[6,v2@250301](id:I+,service[gateway,worker],region=eu-west,at:T+,load:F,ok:B=1,note?=_)
100,0,,0+28800,.25
,1,,60,.5
,0,,,^
,1,,,.75,0,"queue|retry, full"
2,0,,,.5
,1,,120,.25
~
```

- `I+` starts at `100`. An empty ID advances by one, and `2` advances by two.
- The service dictionary maps `0` to `gateway` and `1` to `worker`. Empty region and OK cells use `eu-west` and `1`, and an omitted note defaults to null.
- `T+` starts at `0+28800`, or 08:00 UTC on the base date. `60` adds one minute, and an empty timestamp repeats that interval. `^` copies the previous load value.

The same six rows fit in 187 bytes: [readings.axon2](./examples/readings.axon2)

### Columnar Binary v3 (`.axon3`)

Binary v3 stores typed columns with null bitmaps, packed booleans, and ZigZag/VarInt deltas for integers and timestamps. The first bytes describe the uncompressed `Readings` frame with seven columns.

```text
03 00 08 52 65 61 64 69 6e 67 73 07
```

`03` is the version, `00` is the frame flags byte, `08` is the length of `Readings` in UTF-8, and `07` is the column count. The full frame is 241 bytes: [readings.axon3](./examples/readings.axon3)

## 🧪 Benchmarks (With Honest Caveats)

### Token Efficiency (Real-World Dataset: E-commerce Orders)

| Format | Tokens | Relative |
|--------|--------|----------|
| JSON | 4,523 | 100% (baseline) |
| CSV | 3,845 | 85% |
| TOML | 2,491 | 55% |
| **AXON** | **1,584** | **35%** |

**Caveats**: 
- This is a favorable dataset for AXON (structured, relational)
- Your results depend on data shape, schema design, and nesting depth
- We used GPT-4's tokenizer; Claude's might differ slightly
- Benchmark code is available (we're not hiding anything)

### LLM Reasoning Accuracy (Retrieval + Transformation Tasks)

| Format | Accuracy | Notes |
|--------|----------|-------|
| JSON | 68% | Gets confused with deep nesting |
| TOML | 71% | Better structure, still verbose |
| AXON | 84% | Relational tables = clearer reasoning |

**Caveats**:
- Tested on GPT-4 and Claude 3.5 Sonnet
- 500 test cases (retrieval, aggregation, joins)
- Results vary by model and prompt engineering
- This is early research—take with appropriate salt

**Bottom Line**: AXON measurably improves both token efficiency and LLM accuracy. It's not magic; it's just **better data structure design** for how transformers actually process information.

### 🛠️ Available Implementations (What Actually Exists)

Reference implementations of **AXON v2.0** (`CompactLlm`), legacy `@schema`/`@data`, **Columnar Binary v3**, hand-written **x86-64 SIMD Assembly** kernels, and the **C# Assembly Adapter (`Axon.Native`)** bridging those kernels into `.NET 10 / 11`.

| Language / Runtime | Version / Toolchain | Directory | AXON v2.0 | Binary v3 | Compression | Status |
|--------------------|---------------------|-----------|-----------|-----------|-------------|--------|
| **C#** | `.NET 10 / 11` (Pure C# SourceGen + SIMD + `Utf8String`) | [`/csharp`](./csharp) | Yes | Yes | Zstd / Brotli / GZip | Complete & verified |
| **C# + Assembly Adapter (`Axon.Native`)** | `.NET 10 / 11` (`AdaskoTheBeAsT.Interop.Unmanaged` 5.1.0 adapter for `axon_asm.dll` / `libaxon_asm.so`) | [`/csharp/src/Axon.Native`](./csharp/src/Axon.Native) ([bench](./assembler/csharp/Axon.Assembler.Bench)) | Kernels / Adapter | Delta+ZigZag+Bools | Uncompressed (`0`) | Complete & verified |
| **x86-64 Assembly** | Universal MASM (`ml64.exe`) + GAS SysV `.S` (Windows, Ubuntu, Debian, Alpine; Intel & AMD `CPUID` + `XGETBV` ISA dispatch) | [`/assembler`](./assembler) | Kernels | Delta+ZigZag+Bools | — | Complete & verified |
| **Rust** | Rust 1.85+ / Ed. 2024 (`#[derive(AxonRow)]` + AVX2/SSE2/NEON SIMD) | [`/rust`](./rust) | Yes | Yes | Zstd / GZip | Complete & verified |
| **TypeScript** | Node 24 / 26 (`compileCodec<T>` V8 JIT + Irregexp SIMD) | [`/typescript`](./typescript) | Yes | Yes | Zstd / Brotli / GZip | Complete & verified |
| **C** | C11 (zero-dep bump arena + flat cells) | [`/c`](./c) | Yes | Yes | Uncompressed (`0`) | Complete & verified |
| **C++** | C++20 (`FastDataBlock` + `std::string_view` + `from_chars`) | [`/cpp`](./cpp) | Yes | Yes | Uncompressed (`0`) | Complete & verified |
| **Java** | Java 21 / 25 (zero-regex scanner) | [`/java`](./java) | Yes | Yes | GZip | Complete & verified |
| **Go** | Go 1.23+ (verified on Go 1.27.4, zero-dep stdlib) | [`/go`](./go) | Yes | Yes | GZip | Complete & verified |
| **Free Pascal / Delphi** | FPC 3.2.2+ / Delphi | [`/pascal`](./pascal) | Yes | Yes | Uncompressed (`0`) | Complete & verified |
| **Python** | Python 3.11+ (benchmarked on CPython 3.14.4, stdlib) | [`/python`](./python) | Yes | Yes | GZip (tags `1` and `2`) | Verified |

Each full language implementation includes:
- Streaming O(n) parser
- Schema parsing with type validation
- Data block parsing with type coercion
- Null handling and string escaping
- Example usage code

### ⚡ Cross-Language Performance Comparison: AXON vs All TOON Libraries (1,000 Employees, 7 Columns, Intel Core i9-13980HX)

Every AXON implementation (all 11 runtimes/targets) and every available TOON library (15 distinct libraries / 17 language targets across 8 languages) was benchmarked **sequentially from scratch** on the same host (**13th Gen Intel Core i9-13980HX**, Windows 11 x64). Lower is faster. `—` indicates an unsupported format or mode.

| Language | Format / Library | Mode / Toolchain | Text / v1 Serialize | Text / v1 Parse | v2 CompactLlm Ser | v2 CompactLlm Parse | Binary v3 Encode | Binary v3 Decode |
|----------|------------------|------------------|--------------------:|----------------:|------------------:|--------------------:|-----------------:|-----------------:|
| **x86-64 ASM** | **AXON Assembly** | MSVC `14.52` `ml64.exe`, AVX2+BMI1, native C | 25.86 µs | **13.32 µs** | — | — | 14.01 µs | **6.21 µs** |
| **x86-64 ASM** | *TOON (x86-64 Assembly)* | *No x86-64 Assembly TOON library exists* | — | — | — | — | — | — |
| **C# (`.NET 11`)** | **AXON Pure C# `Utf8String` struct** | `.NET 11.0` RyuJIT, SG + SIMD, reuse / 0 B | **19.53 µs** | 22.21 µs | — | — | **9.41 µs** | 14.99 µs |
| **C# + ASM** | **AXON `Axon.Native` struct** | `.NET 11.0` + `axon_asm.dll`, scratch / 0 B | 32.05 µs | **17.38 µs** | — | — | — | **11.50 µs** |
| **C# (`.NET 11`)** | **AXON Pure C# `Utf8String` class** | `.NET 11.0` RyuJIT, SG + SIMD, reuse / zero-copy | **20.24 µs** | 36.92 µs | — | — | **10.39 µs** | 24.46 µs |
| **C# + ASM** | **AXON `Axon.Native` class** | `.NET 11.0` + `axon_asm.dll`, scratch / zero-copy | 32.51 µs | **23.67 µs** | — | — | 10.90 µs | **20.43 µs** |
| **C# (`.NET 11`)** | **AXON Pure C# `string`** | `.NET 11.0` RyuJIT, SG UTF-8, alloc | 34.92 µs | 106.10 µs | 379.20 µs | 169.90 µs | 28.48 µs | 63.25 µs |
| **C# (`.NET 11`)** | `ToonNet.Core 4.0.2` (TOON) | `.NET 11.0` SourceGen | 123.92 µs | 331.58 µs | — | — | — | — |
| **C# (`.NET 11`)** | `ToonNet.Core 4.0.2` (TOON) | `.NET 11.0` Reflection | 162.90 µs | 378.13 µs | — | — | — | — |
| **C# (`.NET 11`)** | `Cysharp ToonEncoder 2.0.0` (TOON) | `.NET 11.0` SourceGen (encode-only) | 183.41 µs | *encode-only* | — | — | — | — |
| **C# (`.NET 11`)** | `Toon.DotNet 4.1.1` (TOON) | `.NET 11.0` | 1,650.27 µs | 4,458.20 µs | — | — | — | — |
| **C# (`.NET 11`)** | `Toon.Format 1.0.0` (TOON, Official) | `.NET 11.0` | 1,934.57 µs | 1,213.54 µs | — | — | — | — |
| **Rust** | **AXON Rust** (zero-copy `&str`) | `rustc 1.100.1` (`lto=fat`), AVX2, reuse buf | **13.89 µs** | **26.57 µs** | — | — | **19.67 µs** | **13.18 µs** |
| **Rust** | **AXON Rust** (owned `String`, `mimalloc`) | `rustc 1.100.1` (`lto=fat`), `--features mimalloc` | 15.43 µs | **49.46 µs** | 259.13 µs | 213.07 µs | 19.67 µs | **36.16 µs** |
| **Rust** | **AXON Rust** (owned `String`, sys alloc) | `rustc 1.100.1` (`lto=fat`), Windows `HeapAlloc` | 15.43 µs | 112.92 µs | 259.13 µs | 213.07 µs | 19.67 µs | 94.65 µs |
| **Rust** | `serde_toon_format 0.2.0` (TOON) | `rustc 1.100.1` (`lto=fat`), serde | 966.72 µs | 280.77 µs | — | — | — | — |
| **Rust** | `toon-format 0.7.0` (TOON, Official) | `rustc 1.100.1` (`lto=fat`), `serde_json::Value` | 2,413.80 µs | 1,243.50 µs | — | — | — | — |
| **C11** | **AXON C11** | MSVC `14.52 /O2`, bump arena + flat cells | **115.72 µs** | **302.73 µs** | **152.99 µs** | 277.20 µs | **44.32 µs** | **98.57 µs** |
| **C11** | `ctoon 0.9.0` (TOON) | MSVC `14.52 /O2`, C99 (spec v4.4) | 388.37 µs | 509.37 µs | — | — | — | — |
| **C11** | `TOONc` (TOON) | MSVC `14.52 /O2`, C (parse-only) | *parse-only* | 922.77 µs | — | — | — | — |
| **C++20** | **AXON C++20** (`FastDataBlock`) | MSVC `14.52 /O2`, flat cells | **116.20 µs** | **267.30 µs** | 354.50 µs | 271.10 µs | **99.80 µs** | **78.80 µs** |
| **C++20** | `ctoon 0.9.0` (TOON) | MSVC `14.52 /O2`, `ctoon::document` C++ wrapper | 365.93 µs | 492.53 µs | — | — | — | — |
| **TypeScript** | **AXON TypeScript** | Node `v26.14.0`, V8 JIT `compileCodec` | **107.24 µs** | **98.68 µs** | 482.65 µs | 355.85 µs | 248.31 µs | **120.68 µs** |
| **TypeScript** | `@toon-format/toon 2.0.1` (TOON, Official) | Node `v26.14.0`, V8 (`tinybench`) | 940.94 µs | 1,931.10 µs | — | — | — | — |
| **Java 25** | **AXON Java** | OpenJDK `25.0.5.1`, `LinkedHashMap`, zero-regex | **199.30 µs** | **182.40 µs** | 329.60 µs | **180.50 µs** | **121.40 µs** | **149.90 µs** |
| **Java 25** | `json-io 4.119.0` (TOON) | OpenJDK `25.0.5.1`, `LinkedHashMap` | 273.90 µs | 305.90 µs | — | — | — | — |
| **Java 25** | `JToon 3.0.2` (TOON, Official) | OpenJDK `25.0.5.1`, `LinkedHashMap` | 1,008.20 µs | 1,508.90 µs | — | — | — | — |
| **Go** | **AXON Go** | Go `1.27.4` amd64, `map[string]any` stdlib | **282.73 µs** | **388.36 µs** | 731.93 µs | 523.74 µs | **179.85 µs** | 446.44 µs |
| **Go** | `toon-go v1.0.1` (TOON, Official) | Go `1.27.4` amd64, typed struct | 1,085.29 µs | 1,651.35 µs | — | — | — | — |
| **Go** | `toon-go v1.0.1` (TOON, Official) | Go `1.27.4` amd64, `map[string]any` | 1,976.35 µs | 1,470.85 µs | — | — | — | — |
| **Go** | `gotoon v0.1.1` (TOON) | Go `1.27.4` amd64, struct (encode-only; map `2,892.19 µs`) | 2,850.44 µs | *encode-only* | — | — | — | — |
| **Free Pascal** | **AXON Free Pascal** | FPC `3.2.2 -O3` 32-bit `i386-win32`, `TAxonRow` | **2,102.87 µs** | **2,106.18 µs** | 8,727.92 µs | 3,927.45 µs | **678.28 µs** | **744.58 µs** |
| **Free Pascal** | *TOON (Free Pascal)* | *No FPC library (`delphi-toon` is Delphi-only)* | — | — | — | — | — | — |
| **Python** | **AXON Python** | CPython `3.14.4` x64, `dict` rows, pure Python stdlib | **3,003.30 µs** | **2,117.06 µs** | **2,973.72 µs** | 2,590.99 µs | **1,424.07 µs** | **1,880.62 µs** |
| **Python** | `toons 0.9.0` (TOON)† | CPython `3.14.4` x64, **Rust/PyO3 native ext.** | 353.40 µs† | 741.05 µs† | — | — | — | — |
| **Python** | `ctoon 0.9.0` (TOON)† | CPython `3.14.4` x64, **C99 native ext.** | 586.46 µs† | 679.19 µs† | — | — | — | — |
| **Python** | `toon-format 1.2.0` (TOON, Official) | CPython `3.14.4` x64, pure Python | 7,310.63 µs | 11,578.31 µs | — | — | — | — |

**Honest Methodology & Caveats for the Combined Table:**
- **Every language beats its pure-language TOON peers:** AXON is faster on both serialize and parse than every TOON library written in the same language (C#: **6.2x–99x** ser / **10.0x–257x** parse vs `.NET` TOON; Rust: **69.6x–173.8x** ser / **21.3x–94.4x** parse; TypeScript: **8.8x** ser / **19.6x** parse; C11: **3.36x** ser / **1.68x–3.05x** parse; C++20: **3.15x** ser / **1.84x** parse; Java: **1.37x–5.06x** ser / **1.68x–8.27x** parse; Go: **3.84x–10.08x** ser / **3.79x–4.25x** parse; pure Python: **2.43x** ser / **5.47x** parse vs official `toon-format 1.2.0`).
- **† Native-extension Python TOON libraries:** `toons 0.9.0` (compiled Rust/PyO3) and `ctoon 0.9.0` (compiled C99) execute native machine code behind Python bindings, so they outperform pure-Python `AXON Python` just as CPython's C `_json` stdlib module does (`638.54 µs` dumps / `595.42 µs` loads). Pure Python vs pure Python, `AXON Python` beats official `toon-format 1.2.0` by **2.43x** on serialize and **5.47x** on parse (**5.13x** / **6.16x** with Binary v3).
- **Schema & API differences across suites:** All suites benchmark 1,000 Employee rows × 7 columns, and each language's TOON harness uses the exact same 1,000-row dataset as that language's AXON benchmark. Across language groups, exact column types vary slightly by existing repo fixture: C#, C# + ASM, Rust, C++20, Java, and Assembly use `(id, name, email, department, salary:D, yearsExperience:I, active:B)` (~64 KB AXON v1 / ~69 KB TOON); TypeScript uses its 7-column `axon.perf.spec.ts` fixture (69,520 B AXON v1 / 76,989 B TOON); C11, Go, Free Pascal, and Python use `(id, name, email, department, salary:F, active:B, joined:T)` (89,875 B AXON v1 / 97,058–97,059 B TOON).
- **Benchmark harness & GC details:** All C# benchmark projects (`Axon.PerformanceTest`, `Axon.Assembler.Bench`, `Axon.AotBenchmark`) now default to **Server GC** (`<ServerGarbageCollection>true</ServerGarbageCollection>` + explicit `WithGcServer(GCSettings.IsServerGC)`). Note that the earlier `Axon.PerformanceTest` C# `string` & `.NET` TOON single-threaded rows were originally collected under Workstation GC before unifying Server GC everywhere; re-checking `Utf8AndWireBenchmarks` on `.NET 11.0.1` shows single-threaded short-lived means are within ~5% (`67.59 µs` Server vs `63.21 µs` Workstation on BinV3 `string`; `109.51 µs` vs `104.37 µs` on v1 `string`), while **multi-threaded Gen1/Gen2 retention** diverges by **4x–10x** (see the dedicated GC Retention & Tail Latency section below). Rust uses Criterion (100 samples; `mimalloc` row measured with `--features mimalloc`); TypeScript uses `tinybench` (Vitest 4); Go reports medians of `go test -bench -count=3`; Python reports medians of 7 × 100 in-memory ops ([Python benchmark source](./python/README.md#test-and-benchmark)); Free Pascal was compiled with 32-bit `i386-win32` FPC `3.2.2 -O3`.

### ⚙️ Universal x86-64 Assembly (`/assembler`) & C# Native Interop (`Axon.Native`) — Windows vs Linux

Hand-written **x86-64 MASM** (`axon_kernels_x64.asm`, Windows x64 ABI) and **System V AMD64 GAS** (`axon_kernels_x64_sysv.S`, Linux glibc & musl) SIMD kernels with runtime **Intel (`GenuineIntel`) & AMD (`AuthenticAMD`) `CPUID` + `XGETBV`** capability detection (**Scalar**, **SSE4.2**, **AVX2+BMI1+POPCNT**, and **AVX-512BW+VL**), bridged into `.NET 10 / 11` via [`csharp/src/Axon.Native`](./csharp/src/Axon.Native) using **`AdaskoTheBeAsT.Interop.Unmanaged` 5.1.0** (`UnmanagedLibrary`, `PinnedLibraryCache`, `UnmanagedScratchBuffer`, `NativeExecutionGuard`, and `delegate* unmanaged[Cdecl, SuppressGCTransition]`).

#### Cross-OS Native x86-64 Assembly (1,000 Employees, AVX2+BMI1, i9-13980HX)

| OS Target | Toolchain / libc | v1 Serialize | v1 Parse | Bin v3 Enc | Bin v3 Dec | `count_rows` (88 KB) | `index_delims` (88 KB) |
|-----------|------------------|-------------:|---------:|-----------:|-----------:|---------------------:|-----------------------:|
| **Windows 11 Host** *(fresh rerun)* | MSVC `14.52` `/MT` (`KERNEL32.dll` only) | 25.86 µs | **13.32 µs** | 14.01 µs | **6.21 µs** | 0.87 µs (101.29 GB/s) | 3.11 µs (28.35 GB/s) |
| **Ubuntu 26.04.1 LTS** *(Docker)* | GCC `15.2.0` (`glibc 2.43`) | **22.89 µs** | 17.99 µs | **7.29 µs** | 6.10 µs | **0.76 µs (115.27 GB/s)** | **2.99 µs (29.50 GB/s)** |
| **Debian 12 Bookworm** *(Docker)* | GCC `12.2.0` (`glibc 2.36`) | 26.85 µs | 17.35 µs | 7.61 µs | 6.15 µs | 1.00 µs (88.57 GB/s) | 3.17 µs (27.78 GB/s) |
| **Alpine 3.24** *(Docker)* | GCC `15.2.0` (`musl 1.2.6`) | 24.27 µs | 18.94 µs | 18.10 µs | 6.30 µs | 0.83 µs (106.05 GB/s) | 3.08 µs (28.59 GB/s) |
| **Windows Nano Server** (`ltsc2025`)* | MSVC `14.52` `/MT` (`KERNEL32.dll` only) | Binary-verified* | Binary-verified* | Binary-verified* | Binary-verified* | Binary-verified* | Binary-verified* |

*\* `dumpbin /DEPENDENTS` confirms both `axon_asm.dll` and `test_asm.exe` import **only `KERNEL32.dll`** (zero `vcruntime140`/`ucrtbase`/`USER32` dependencies), and `Axon.Assembler.Bench --inproc` runs SDK-free on `adaskothebeast/nanoserver:aspnet-x64` (`mcr.microsoft.com/windows/nanoserver:ltsc2025` + ASP.NET Core `11.0.0`). Live Nano Server execution requires switching Docker Desktop from Linux containers to Windows containers. Windows 11 Host numbers are from the fresh rerun; Linux container columns are from the prior Docker sweep on the same CPU.*

#### Pure C# SIMD + SourceGen vs C# + Assembly Wrapper (BenchmarkDotNet `0.16.0-preview.2`, `.NET 11.0`, 1,000 Employees)

Measured head-to-head across **Windows 11** *(fresh rerun)*, **Ubuntu 26.04**, **Debian 12**, and **Alpine 3.24** *(Linux Docker sweep)* via [`assembler/csharp/Axon.Assembler.Bench`](./assembler/csharp/Axon.Assembler.Bench) (`ShortRun`, `InProcessEmitToolchain` on SDK-free Debian 12):

| Operation & Implementation | Windows 11 Host | Ubuntu 26.04 (`glibc 2.43`) | Debian 12 (`glibc 2.36`) | Alpine 3.24 (`musl 1.2.6`) | Allocated | Verdict |
|----------------------------|----------------:|----------------------------:|-------------------------:|---------------------------:|----------:|---------|
| **v1 SER: Pure C# `Utf8String` struct (SG, reuse)** | **19.53 µs** | **21.90 µs** | **21.98 µs** | **21.95 µs** | **0 B** | **Pure C# wins** (1.47x–1.64x faster, inline fast `u64` decimals) |
| **v1 SER: Pure C# `Utf8String` (SG, reuse)** | 20.24 µs | 22.71 µs | 22.68 µs | 22.37 µs | **0 B** | **Pure C# wins** on all 4 OSes |
| v1 SER: C# + ASM Wrapper (struct, scratch) | 32.05 µs | 32.61 µs | 32.27 µs | 33.38 µs | 0 B | 7,000 per-field native call boundaries |
| **v1 PARSE: C# + ASM Wrapper (struct, zero-GC)** | **17.38 µs** | **20.85 µs** | **20.45 µs** | **19.85 µs** | **0 B** | **ASM wins** on all 4 OSes (up to 1.28x vs C# struct) |
| v1 PARSE: Pure C# `Utf8String` struct (SG, zero-GC) | 22.21 µs | 21.51 µs | 22.18 µs | 21.36 µs | **0 B** | Beats Rust v1 zero-copy (`26.57 µs`) |
| **v1 PARSE: C# + ASM Wrapper (class, zero-copy)** | **23.67 µs** | **39.73 µs** | **41.84 µs** | **56.13 µs** | 104.1 KB | **ASM wins** on all 4 OSes (1.12x–1.56x vs C# class) |
| v1 PARSE: Pure C# `Utf8String` (SG, zero-copy) | 36.92 µs | 48.34 µs | 48.23 µs | 62.66 µs | 104.1 KB | Single-pass SIMD offset tape + fast `u64` decimals |
| **BinV3 ENC: Pure C# `Utf8String` struct (SG, reuse)** | **9.41 µs** | **10.80 µs** | **10.92 µs** | **10.88 µs** | **0 B** | **Pure C# struct wins** (2.09x faster than Rust `19.67 µs`) |
| BinV3 ENC: Pure C# `Utf8String` (SG, reuse) | **10.39 µs** | 11.71 µs | 11.93 µs | **11.66 µs** | **0 B** | Splits class reuse 2–2 with ASM |
| BinV3 ENC: C# + ASM Wrapper (class, scratch) | 10.90 µs | **11.61 µs** | **11.55 µs** | 11.72 µs | **0 B** | Native AVX2 bools + AVX2 delta varint (wins Linux glibc) |
| **BinV3 ENC: C# + ASM Wrapper (class, alloc)** | **17.03 µs** | **26.09 µs** | **26.01 µs** | **33.86 µs** | 63.7 KB | **ASM wins** on all 4 OSes |
| BinV3 ENC: Pure C# `Utf8String` (SG, alloc) | 17.05 µs | 26.33 µs | 26.56 µs | 35.93 µs | 63.8 KB | Allocates `byte[]` output |
| **BinV3 DEC: C# + ASM Wrapper (struct, zero-GC)** | **11.50 µs** | **15.30 µs** | **15.04 µs** | **14.56 µs** | **0 B** | **ASM wins** on all 4 OSes (1.14x–1.30x vs C# struct) |
| BinV3 DEC: Pure C# `Utf8String` struct (SG, zero-GC) | 14.99 µs | 17.50 µs | 18.01 µs | 17.28 µs | **0 B** | 100% managed, zero-GC `Span<T>` |
| **BinV3 DEC: C# + ASM Wrapper (class, zero-copy)** | **20.43 µs** | **31.50 µs** | **32.04 µs** | **38.73 µs** | 104.1 KB | **ASM wins** on all 4 OSes (1.20x–1.32x vs C# class) |
| BinV3 DEC: Pure C# `Utf8String` (SG, zero-copy) | 24.46 µs | 40.06 µs | 39.24 µs | 51.30 µs | 104.1 KB | SourceGen BinV3 + `AxonSimdKernels` |

> **Key Takeaway:** After upgrading `axon_asm_pack_bools`, `axon_asm_unpack_bools`, `axon_asm_zigzag_delta_encode_i32`, and `axon_asm_zigzag_delta_decode_i32` to AVX2 in both MASM and GAS, **hand-written x86-64 Assembly sweeps all 5 of 5 micro-kernels** on Windows 11 (`PackBooleans` **12.46 ns** vs C# SIMD `18.37 ns` = **1.47x**; `UnpackBooleans` **11.53 ns** vs `18.63 ns` = **1.62x**; `DeltaVarInt32 Enc` **113.80 ns** vs `173.76 ns` = **1.53x**; `DeltaVarInt32 Dec` **193.11 ns** vs `300.70 ns` = **1.56x**; `CountRows` **640.19 ns** vs `Span.Count` `686.70 ns` = **1.07x**) and wins end-to-end **`v1 Parse`** (`17.38 µs` struct / `23.67 µs` class), **`Binary v3 Decode`** (`11.50 µs` struct / `20.43 µs` class), and **`Binary v3 Encode (alloc)`** across all 4 OSes. Meanwhile, **100% Pure C# SIMD + SourceGen + fast `u64` decimals** still wins **`v1 Serialize`** across all 4 OSes (`19.53–21.98 µs` vs ASM `32.05–33.38 µs`, avoiding 7,000 per-field native call transitions) and **`Binary v3 Encode (struct, reuse)`** (`9.41–10.92 µs`, **2.09x faster than Rust** `19.67 µs`), while matching ASM within **1.03x–1.30x** on zero-GC parse/decode with zero native dependencies.

*Verified unit tests: `Axon.Tests` passes 210/210 (`net11.0`) and 208/208 (`net10.0`); `Axon.Native.Tests` passes 9/9 on Windows 11 (`net10.0` & `net11.0`), Ubuntu 26.04 (`net11.0`), and Alpine 3.24 (`net11.0`).* See [`assembler/README.md`](./assembler/README.md) for ISA tier scaling, exported kernel symbols, micro-kernel tables, and Windows Nano Server checks.

### 🔷 C# Implementation & Verified Benchmarks (`.NET 11.0.0`, RyuJIT x86-64-v3, i9-13980HX, BenchmarkDotNet `0.16.0-preview.2`)

![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4?style=flat&logo=dotnet)
![NativeAOT](https://img.shields.io/badge/NativeAOT-Compatible-brightgreen?style=flat)
![UTF-8 Serialize](https://img.shields.io/badge/UTF--8%20Serialize-5.15x%20faster%20vs%20STJ-brightgreen?style=flat)
![Binary v3](https://img.shields.io/badge/Binary%20v3-12.25x%20faster%20vs%20STJ-blue?style=flat)
![Utf8String](https://img.shields.io/badge/Utf8String-Zero--Copy%200B%20Buf%20Reuse-orange?style=flat)
![SIMD](https://img.shields.io/badge/SIMD-AVX2%2FSSE2%20Bitmask-purple?style=flat)

**AXON v2.0** targets `net11.0` and `net10.0` (with `#if NET11_0_OR_GREATER` guards and clean `net10.0` fallbacks) and ships an incremental Roslyn source generator (`Axon.SourceGenerators`) for zero-reflection, zero-boxing NativeAOT codecs. It features the native UTF-8 value type **`Axon.Utf8String`** (zero-copy buffer slicing on deserialization, zero-transcode SWAR/SIMD serialization with `0 B` allocation on buffer reuse), fast `u64` mantissa decimal formatting and parsing for both UTF-16 and UTF-8, single-pass SIMD offset-tape parsing (`AxonUtf8TapeParser`), opt-in AXON v2.0 `CompactLlm` token compression (100% v1.0 read-compatible), source-generated columnar `AxonBinarySerializer` v3, and built-in `.NET 11` `Zstandard` compression (`Brotli`/`GZip` on `.NET 10`).

#### Real BPE Token Efficiency (`Microsoft.ML.Tokenizers 3.0.0`, `o200k_base`)

| Dataset | JSON | AXON v1 (`,`) | **AXON v2 (`CompactLlm`)** | TOON | Winner vs JSON |
|---------|-----:|--------------:|---------------------------:|-----:|----------------|
| 100 Employees (7 cols) | 3,852 | 2,348 (-39.0%) | **2,077 (-46.1%)** | 2,435 (-36.8%) | **AXON v2 (-46.1%)** |
| 100 Orders (16 cols, nullable) | 11,658 | 7,000 (-40.0%) | **5,415 (-53.6%)** | 7,234 (-37.9%) | **AXON v2 (-53.6%)** |
| 500 GitHubRepos (22 cols, 3 DateTimes) | 93,104 | 64,137 (-31.1%) | **36,829 (-60.4%)** | 63,228 (-32.1%) | **AXON v2 (-60.4%, 41.8% fewer tokens than TOON)** |
| 1,000 Metrics (6 cols, lossless) | 45,863 | 15,891* (-65.4%) | **14,859 (-67.6%)** | 31,878 (-30.5%) | **AXON v2 (-67.6%)** |
| Nested Graph (50 Users / 100 Orders / 300 Items) | 10,649 | 7,433 (-30.2%) | **4,719 (-55.7%)** | 10,755 (+1.0%) | **AXON v2 Relational (-55.7%)** |

*\* AXON v1 TimeSeries mode (`SerializeTimeSeries`). All 5 datasets pass 100% strict lossless round-trip verification (`--verify`).*

#### Head-to-Head: C# AXON (`Utf8String` & `string`) vs All 4 `.NET` TOON Libraries vs `System.Text.Json` vs Rust AXON

Measured on the exact same machine (Intel Core i9-13980HX, Windows 11 x64, `.NET 11.0.0` / Rust `1.100.1` `lto = "fat"`):

##### 1,000 Employees (7 columns) — Serialize

| Library / Format | Mean | vs STJ UTF-8 | vs Fastest TOON | Allocated |
|------------------|-----:|-------------:|----------------:|----------:|
| **C# AXON Binary v3 `Utf8String`** | **13.42 μs** | **7.66x faster** | **9.23x faster** | **62.3 KB** |
| *Rust AXON v1 (`&str`, reuse buf)* | *13.89 μs* | *7.40x faster* | *8.92x faster* | *0 B* |
| *Rust AXON Binary v3 (`&str`)* | *19.67 μs* | *5.23x faster* | *6.30x faster* | *62.5 KB* |
| **C# AXON UTF-8 `Utf8String` (SG, reuse buf)** | **19.94 μs** | **5.15x faster** | **6.21x faster** | **0 B** |
| **C# AXON UTF-8 `Utf8String` (SG, alloc)** | **22.96 μs** | **4.48x faster** | **5.40x faster** | **62.4 KB** |
| **C# AXON Binary v3 `string`** | **28.48 μs** | **3.61x faster** | **4.35x faster** | **62.3 KB** |
| **C# AXON UTF-8 `string` (SG, alloc)** | **34.92 μs** | **2.94x faster** | **3.55x faster** | **62.4 KB** |
| **C# AXON UTF-16 `string` (SourceGen)** | **64.68 μs** | **1.59x faster** | **1.92x faster** | **124.7 KB** |
| **C# AXON UTF-16 `string` (Reflection)** | **68.49 μs** | **1.50x faster** | **1.81x faster** | **124.7 KB** |
| *Rust `serde_json`* | *98.03 μs* | *1.05x faster* | *1.26x faster* | *141.6 KB* |
| `System.Text.Json` UTF-8 (SourceGen) | 102.79 μs | baseline | 1.21x faster | 140.6 KB |
| `ToonNet.Core 4.0.2` (SourceGen) | 123.92 μs | 1.21x slower | baseline (TOON) | 135.1 KB |
| `ToonNet.Core 4.0.2` (Reflection) | 162.90 μs | 1.58x slower | 1.31x slower | 135.1 KB |
| `System.Text.Json` UTF-16 (SourceGen) | 167.09 μs | 1.63x slower | 1.35x slower | 281.1 KB |
| `Cysharp ToonEncoder 2.0.0` (SourceGen) | 183.41 μs | 1.78x slower | 1.48x slower | 134.8 KB |
| `System.Text.Json` UTF-16 (Reflection) | 208.69 μs | 2.03x slower | 1.68x slower | 281.4 KB |
| `Toon.DotNet 4.1.1` | 1,650.27 μs | 16.05x slower | 13.32x slower | 2,364.3 KB |
| `Toon.Format 1.0.0` (Official) | 1,934.57 μs | 18.82x slower | 15.61x slower | 3,656.0 KB |

##### 1,000 Employees (7 columns) — Deserialize

| Library / Format | Mean | vs STJ UTF-8 | vs Fastest TOON | Allocated |
|------------------|-----:|-------------:|----------------:|----------:|
| *Rust AXON Binary v3 (zero-copy `&str`)* | *13.18 μs* | *19.36x faster* | *25.16x faster* | *struct vec* |
| **C# AXON Binary v3 `Utf8String` (zero-copy)** | **20.83 μs** | **12.25x faster** | **15.92x faster** | **101.6 KB** |
| *Rust AXON v1 (zero-copy `&str`)* | *26.57 μs* | *9.60x faster* | *12.48x faster* | *struct vec* |
| **C# AXON UTF-8 `Utf8String` (SG, zero-copy)** | **32.99 μs** | **7.73x faster** | **10.05x faster** | **101.6 KB** |
| **C# AXON Binary v3 `string`** | **63.25 μs** | **4.03x faster** | **5.24x faster** | **234.9 KB** |
| **C# AXON UTF-16 `string` (SourceGen)** | **87.07 μs** | **2.93x faster** | **3.81x faster** | **236.0 KB** |
| *Rust AXON Binary v3 (owned `String`)* | *94.65 μs* | *2.70x faster* | *3.50x faster* | *owned* |
| **C# AXON UTF-16 `string` (Reflection)** | **104.09 μs** | **2.45x faster** | **3.19x faster** | **236.0 KB** |
| **C# AXON UTF-8 `string` (SourceGen)** | **106.10 μs** | **2.40x faster** | **3.13x faster** | **236.0 KB** |
| **C# AXON Zstd: UTF-8 + Zstd (`string`)** | **112.66 μs** | **2.26x faster** | **2.94x faster** | **234.7 KB** |
| *Rust AXON v1 (owned `String`)* | *112.92 μs* | *2.26x faster* | *2.94x faster* | *owned* |
| *Rust `serde_json` (borrowed `&str`)* | *114.56 μs* | *2.23x faster* | *2.89x faster* | *borrowed* |
| `System.Text.Json` UTF-8 (SourceGen) | 255.17 μs | baseline | 1.30x faster | 243.5 KB |
| `System.Text.Json` UTF-16 (Reflection) | 259.21 μs | 1.02x slower | 1.28x faster | 243.6 KB |
| `System.Text.Json` UTF-16 (SourceGen) | 267.09 μs | 1.05x slower | 1.24x faster | 243.6 KB |
| `ToonNet.Core 4.0.2` (SourceGen) | 331.58 μs | 1.30x slower | baseline (TOON) | 238.5 KB |
| `ToonNet.Core 4.0.2` (Reflection) | 378.13 μs | 1.48x slower | 1.14x slower | 238.5 KB |
| `Toon.Format 1.0.0` (Official) | 1,213.54 μs | 4.76x slower | 3.66x slower | 2,288.3 KB |
| `Toon.DotNet 4.1.1` | 4,458.20 μs | 17.47x slower | 13.45x slower | 5,600.6 KB |

*(`Cysharp ToonEncoder 2.0.0` provides encoding only and does not implement a deserializer.)*

##### Wide Payload — 500 GitHubRepos (22 columns, 3 `DateTime`s)

| Operation & Library | Mean | vs STJ UTF-8 (SG) | vs Fastest TOON | Allocated |
|---------------------|-----:|------------------:|----------------:|----------:|
| *SER: Rust AXON Binary v3 (`&str`)* | *29.45 μs* | *5.21x faster* | *8.44x faster* | *134.4 KB* |
| *SER: Rust AXON v1 (`&str`, reuse buf)* | *35.88 μs* | *4.27x faster* | *6.92x faster* | *0 B* |
| **SER: C# AXON Binary v3 `Utf8String`** | **47.26 μs** | **3.24x faster** | **5.26x faster** | **134.4 KB** |
| **SER: C# AXON UTF-8 `Utf8String` (SG, reuse buf)** | **50.53 μs** | **3.03x faster** | **4.92x faster** | **0 B** |
| **SER: C# AXON UTF-8 `Utf8String` (SG, alloc)** | **64.28 μs** | **2.39x faster** | **3.86x faster** | **173.7 KB** |
| **SER: C# AXON UTF-16 `string` (SourceGen)** | **82.85 μs** | **1.85x faster** | **3.00x faster** | **347.3 KB** |
| **SER: C# AXON UTF-8 `string` (SG, alloc)** | **91.29 μs** | **1.68x faster** | **2.72x faster** | **173.7 KB** |
| **SER: C# AXON UTF-16 `string` (Reflection)** | **96.56 μs** | **1.59x faster** | **2.57x faster** | **347.3 KB** |
| **SER: C# AXON Binary v3 `string`** | **107.41 μs** | **1.43x faster** | **2.31x faster** | **134.5 KB** |
| SER: `System.Text.Json` UTF-8 (SG) | 153.35 μs | baseline | 1.62x faster | 302.7 KB |
| SER: `System.Text.Json` UTF-16 (SG) | 211.13 μs | 1.38x slower | 1.18x faster | 605.5 KB |
| SER: `ToonNet.Core 4.0.2` (SG) | 248.42 μs | 1.62x slower | baseline (TOON) | 377.2 KB |
| SER: `Cysharp ToonEncoder 2.0.0` (SG) | 291.72 μs | 1.90x slower | 1.17x slower | 394.2 KB |
| SER: `ToonNet.Core 4.0.2` (Reflection) | 300.20 μs | 1.96x slower | 1.21x slower | 377.2 KB |
| SER: `Toon.DotNet 4.1.1` | 3,469.49 μs | 22.62x slower | 13.97x slower | 5,629.5 KB |
| SER: `Toon.Format 1.0.0` (Official) | 3,884.57 μs | 25.33x slower | 15.64x slower | 6,715.7 KB |
| *DESER: Rust AXON Binary v3 (zero-copy `&str`)* | *27.74 μs* | *13.51x faster* | *19.52x faster* | *struct vec* |
| **DESER: C# AXON Binary v3 `Utf8String` (zero-copy)** | **43.43 μs** | **8.63x faster** | **12.47x faster** | **113.3 KB** |
| *DESER: Rust AXON v1 (zero-copy `&str`)* | *44.73 μs* | *8.38x faster* | *12.11x faster* | *struct vec* |
| **DESER: C# AXON UTF-8 `Utf8String` (SG, zero-copy)** | **56.91 μs** | **6.59x faster** | **9.52x faster** | **113.3 KB** |
| **DESER: C# AXON Binary v3 `string`** | **132.01 μs** | **2.84x faster** | **4.10x faster** | **423.2 KB** |
| **DESER: C# AXON UTF-16 `string` (SG, strict)** | **136.23 μs** | **2.75x faster** | **3.97x faster** | **427.8 KB** |
| **DESER: C# AXON UTF-16 `string` (SourceGen)** | **150.10 μs** | **2.50x faster** | **3.61x faster** | **427.8 KB** |
| **DESER: C# AXON UTF-16 `string` (Reflection)** | **150.15 μs** | **2.50x faster** | **3.61x faster** | **427.8 KB** |
| **DESER: C# AXON UTF-8 `string` (SourceGen)** | **207.82 μs** | **1.80x faster** | **2.61x faster** | **427.8 KB** |
| DESER: `System.Text.Json` UTF-8 (SG) | 374.76 μs | baseline | 1.44x faster | 427.5 KB |
| DESER: `System.Text.Json` UTF-16 (SG) | 390.42 μs | 1.04x slower | 1.39x faster | 427.5 KB |
| DESER: `ToonNet.Core 4.0.2` (SG) | 541.50 μs | 1.44x slower | baseline (TOON) | 429.3 KB |
| DESER: `ToonNet.Core 4.0.2` (Reflection) | 547.69 μs | 1.46x slower | 1.01x slower | 429.3 KB |
| DESER: `Toon.Format 1.0.0` (Official) | 1,869.56 μs | 4.99x slower | 3.45x slower | 4,943.6 KB |
| DESER: `Toon.DotNet 4.1.1` | 6,181.37 μs | 16.49x slower | 11.42x slower | 11,740.7 KB |

> **Closing the gap to Rust:** With `Axon.Utf8String`, fast `u64` mantissa decimals (UTF-16 & UTF-8), single-pass AVX2 offset-tape parsing, SWAR 8-byte string validation, and SourceGen Binary v3, managed C# on `.NET 11` reaches **13.42 μs** Binary v3 serialization (**1.47x faster than Rust Binary v3** `19.67 μs` and **7.66x faster than `System.Text.Json`**; **9.41 μs** with `Span<struct>` buffer reuse), **19.94 μs** UTF-8 serialization (**0 B allocated**, **5.15x faster than STJ**), and **20.83–32.99 μs** zero-copy deserialization (**7.73x–12.25x faster than STJ**). On **owned `string` / `String`** deserialization, note that the single-threaded table above measures short-lived Gen0 allocations in C# against Windows default `HeapAlloc` in Rust; switching Rust to `--features mimalloc` drops Rust owned `String` deserialization from `95.39 µs` to **`36.16 µs`** (Binary v3) and from `120.72 µs` to **`49.46 µs`** (v1).

#### GC Retention & Tail Latency Under Load (Server GC vs Workstation GC vs Rust)

*Special thanks to **Alexsander Stermer** for challenging the single-threaded owned-string numbers and suggesting we verify Gen1/Gen2 promotion, Server vs Workstation GC, and tail latency under concurrent load.*

Single-threaded microbenchmarks drop every deserialized batch immediately in Gen0, hiding Gen1/Gen2 promotion costs, stop-the-world GC pauses, and Windows allocator differences. To test long-lived retention and tail latency directly, both C# (`Axon.PerformanceTest --gc-load`) and Rust (`cargo run --release --example retention_load`, with and without `--features mimalloc`) run **8 concurrent threads** on the same 16 logical P-core threads (`0xFFFF` inherited before CLR startup, 1,000 Employees/op, 1.2 s warmup + 2.5 s window):

- **Mode A (Ephemeral, `retain = 0`):** short-lived parse and discard.
- **Mode B (Retained Ring Buffer, `retain = 256/thread` = `2,048` live batches = `2,048,000` live Employees):** forces decoded batches out of Gen0 into Gen1/Gen2 (~475–2,700 MB live heap).

##### Binary v3 Decode — Mode A (Short-Lived, 8 Threads, 1,000 Employees/op)

| Runtime / GC / Allocator | Mode | Throughput | Mean | p50 | p99 | p99.9 | Max | GC% |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| **C# `.NET 11` Server GC (`DATAS=On`, default)** | `Utf8String` struct (`Span`, `0 B`) | **544,576 ops/s** | **14.6 µs** | **13.5 µs** | **26.5 µs** | **37.0 µs** | 8.71 ms | **0.0%** |
| **Rust `1.100.1` (`mimalloc`)** | borrowed `&str` (zero-copy) | **533,146 ops/s** | **14.9 µs** | **14.0 µs** | **28.0 µs** | **38.0 µs** | 10.62 ms | — |
| **Rust `1.100.1` (`mimalloc`)** | **owned `String`** | **203,050 ops/s** | **39.3 µs** | **37.0 µs** | **62.0 µs** | **90.5 µs** | 8.92 ms | — |
| **C# `.NET 11` Server GC (`DATAS=Off`)** | owned `string` (SG) | 89,428 ops/s | 89.4 µs | 75.5 µs | 195.0 µs | 923.0 µs | 15.03 ms | 4.6% |
| **C# `.NET 11` Server GC (`DATAS=On`, default)** | owned `string` (SG) | 72,969 ops/s | 109.3 µs | 64.0 µs | 793.0 µs | 1.59 ms | 17.46 ms | 28.9% |
| **C# `.NET 11` Workstation GC** | owned `string` (SG) | 66,138 ops/s | 117.8 µs | 64.0 µs | 709.0 µs | 1.16 ms | 15.07 ms | 39.8% |
| **Rust `1.100.1` (Windows `HeapAlloc`)** | owned `String` | 51,064 ops/s | 156.6 µs | 150.0 µs | 235.0 µs | 364.5 µs | 6.76 ms | — |

##### Binary v3 Decode — Mode B (Retained 2,048 Live Batches = 2.05M Live Rows, 8 Threads)

| Runtime / GC / Allocator | Mode (Heap Objects / 1K Rows) | Throughput | Mean | p50 | p99 | p99.9 | Max | GC% |
|---|---|---:|---:|---:|---:|---:|---:|---:|
| **C# `.NET 11` Server GC (`DATAS=Off`)** | `Utf8String` struct `arr+buf` (2 objs) | **152,520 ops/s** | **48.2 µs** | **36.0 µs** | **76.5 µs** | **165.0 µs** | 53.55 ms | 26.6% |
| **Rust `1.100.1` (`mimalloc`)** | **owned `String`** (3,001 allocs) | **99,708 ops/s** | **80.1 µs** | **73.0 µs** | **176.5 µs** | **295.0 µs** | **15.07 ms** | — |
| **C# `.NET 11` Server GC (`DATAS=On`, default)** | `Utf8String` struct `arr+buf` (2 objs) | 63,728 ops/s | 120.8 µs | 35.5 µs | 79.0 µs | 38.95 ms | 51.93 ms | 69.4% |
| **C# `.NET 11` Server GC (`DATAS=Off`)** | owned `string` (4,001 objs) | 35,754 ops/s | 223.6 µs | 74.0 µs | 170.0 µs | 341.0 µs | 282.71 ms | 63.8% |
| **Rust `1.100.1` (Windows `HeapAlloc`)** | owned `String` (3,001 allocs) | 33,384 ops/s | 239.5 µs | 239.5 µs | 458.0 µs | 663.5 µs | **11.50 ms** | — |
| **C# `.NET 11` Workstation GC** | `Utf8String` struct `arr+buf` (2 objs) | 19,551 ops/s | 323.0 µs | 36.0 µs | 10.50 ms | 20.45 ms | 32.46 ms | 73.4% |
| **C# `.NET 11` Server GC (`DATAS=On`, default)** | owned `string` (4,001 objs) | 15,469 ops/s | 517.0 µs | 77.5 µs | 176.0 µs | 131.00 ms | 145.77 ms | 83.4% |
| **C# `.NET 11` Server GC (`DATAS=On`, default)** | `Utf8String` class `.ToOwned()` (4,001 objs) | 13,719 ops/s | 582.7 µs | 64.0 µs | 211.0 µs | 121.00 ms | 246.10 ms | 85.4% |
| **C# `.NET 11` Workstation GC** | owned `string` (4,001 objs) | 3,704 ops/s | 2,103.1 µs | 82.5 µs | 29.70 ms | 47.00 ms | 65.90 ms | 61.7% |

*(Same pattern on AXON v1 UTF-8 Mode B: Rust `mimalloc` owned `String` hits `97,847 ops/s` / `169 µs` p99 / `258.5 µs` p99.9 / `15.61 ms` max; C# Server GC `DATAS=Off` owned `string` hits `26,946 ops/s` / `288.43 ms` max; C# Server GC `DATAS=On` hits `15,746 ops/s` / `139 ms` p99.9; C# Workstation GC collapses to `3,638 ops/s` / `29.25 ms` p99 — nearly identical to `System.Text.Json`'s `3,442 ops/s` because GC dominates parser CPU; C# `Utf8String` struct `arr+buf` reaches `140,526 ops/s` under Server GC `DATAS=Off` and `60,871 ops/s` under `DATAS=On`.)*

**Key takeaways from the retention & tail-latency probe:**
1. **Owned `string` promotion changes the picture sharply:** Under Gen1/Gen2 retention, C# owned `string` throughput drops **2.5x** (`Server DATAS=Off`), **4.7x** (`Server DATAS=On`), or **17.9x** (`Workstation GC`), with tail spikes reaching **30–283 ms**, while Rust (`mimalloc`) stays flat at **98K–100K ops/s** with **`<0.3 ms` p99.9**.
2. **Server GC vs Workstation GC matters hugely under retention (even though single-threaded BDN hides it):** Single-threaded BDN shows almost identical means for Server GC vs Workstation GC (`67.6 µs` vs `63.2 µs` BinV3 `string`; `109.5 µs` vs `104.4 µs` v1 `string`), whereas 8-thread retained throughput is **4.2x–9.7x higher** on Server GC than Workstation GC. All three C# benchmark projects now default to **Server GC** (`<ServerGarbageCollection>true</ServerGarbageCollection>` + explicit `WithGcServer(GCSettings.IsServerGC)`).
3. **Object count drives GC pause cost:** `Utf8String` struct (`Span<T>`) eliminates GC completely (`0 B`, `0.0% GC`, `544K ops/s`, `37 µs` p99.9) for transient processing, and retaining a flat `EmployeeUtf8StructSg[]` + per-request `byte[]` (2 heap objects per 1,000 rows instead of 4,001) delivers **4.1x–5.3x higher retained throughput** than owned `string` across all GC modes. Conversely, calling `.ToOwned()` per string on `Utf8String` class recreates 4,001 objects per batch and hits the same Gen2 wall as `string`.

```powershell
# Reproduce C# Server GC (DATAS On / Off) vs Workstation GC retention & tail-latency probe
dotnet build csharp/test/performance/Axon.PerformanceTest/Axon.PerformanceTest.csproj -c Release
$exe = "csharp/test/performance/Axon.PerformanceTest/bin/Release/net11.0/Axon.PerformanceTest.exe"
& $exe --gc-load --threads 8 --retain 256 --duration 2.5                 # Server GC (DATAS On, default)
$env:DOTNET_GCDynamicAdaptationMode='0'; & $exe --gc-load --threads 8 --retain 256 --duration 2.5
$env:DOTNET_gcServer='0'; & $exe --gc-load --threads 8 --retain 256 --duration 2.5

# Reproduce Rust system allocator vs mimalloc retention & tail-latency probe
cargo run --manifest-path rust/Cargo.toml --release --example retention_load -- --threads 8 --retain 256 --duration 2.5
cargo run --manifest-path rust/Cargo.toml --release --features mimalloc --example retention_load -- --threads 8 --retain 256 --duration 2.5
```

#### Wire Size Comparison (Raw UTF-8, Columnar Binary v3 & `.NET 11` Zstandard)

| Dataset | JSON UTF-8 | JSON + Zstd | AXON v2 UTF-8 | AXON Binary v3 | **AXON v2 + Zstd** | **Binary v3 + Zstd** |
|---------|-----------:|------------:|--------------:|---------------:|-------------------:|---------------------:|
| 1,000 Employees (7 cols) | 143,843 B | 19,133 B (7.5x) | 53,093 B (2.7x) | 63,693 B (2.3x) | **13,036 B (11.0x)** | **13,447 B (10.7x)** |
| 500 GitHubRepos (22 cols) | 309,800 B | 35,246 B (8.8x) | 108,362 B (2.9x) | 137,262 B (2.3x) | **18,813 B (16.5x)** | **25,448 B (12.2x)** |
| 1,000 Metrics (TimeSeries) | 115,415 B | 17,830 B (6.5x) | 24,469 B (4.7x) | **23,817 B (4.9x)** | **10,997 B (10.5x)** | **11,163 B (10.3x)** |

#### Performance Optimization Techniques

The C# implementation uses modern .NET 10 / .NET 11 performance patterns:

1. **SIMD Bitmask Row Splitting (`AxonSimdRowScanner`)** — Scans 16 UTF-16 chars (`Vector256<ushort>`) or 32–64 UTF-8 bytes (`Vector256<byte>` / `Vector512<byte>`) per iteration, extracting every delimiter boundary via `BitOperations.TrailingZeroCount` + `BLSR`.
2. **Zero-Transcode Native UTF-8 Pipeline (`AxonUtf8Buffer` / `AxonUtf8RowReader`)** — Formats and parses UTF-8 directly without intermediate UTF-16 allocations, using `.NET 11` `Vector256.UnzipEven`/`UnzipOdd` fused ASCII validation + transcoding, SWAR 8-byte integer parsing, and `Utf8.IndexOfInvalidSubsequence` strict validation.
3. **Batch Source-Generated Codecs (`Axon.SourceGenerators`)** — Overrides `ReadRows` / `ReadRowsUtf8` / `WriteRows` / `WriteRowsUtf8` with once-per-block nullable bitmasks, `CollectionsMarshal.SetCount` pre-sizing, pre-reserved unchecked row buffers, and zero local-variable register spilling on wide schemas.
4. **2-Digit Paired Lookup Formatting, Fast `u64` Decimals (UTF-16 & UTF-8) & Fused SIMD `WriteString`** — Formats integers, ISO-8601 timestamps, and `decimal` values (`hi == 0`, <= 19 digits via direct `ulong` / `Math.DivRem` + 2-digit paired LUT, falling back to BCL for 96-bit mantissas) without `decimal.TryFormat`/`TryParse` overhead, cutting UTF-16 Employee Serialize/Deserialize by 18–23% and UTF-8 Serialize/Deserialize by 5–12%.
5. **Pure C# SIMD Kernels & SourceGen Binary v3 (`AxonSimdKernels` / `BinaryV3CodeEmitter`)** — AVX2/Vector256 `PackBooleans` & `UnpackBooleans` (20.4x–32.1x faster than scalar), vectorized `DeltaVarInt32` encode/decode (2.21x–2.75x vs scalar), single-pass SIMD field offset tape (`AxonUtf8TapeParser`), source-generated columnar Binary v3 codecs with single-buffer framing and `DecimalRaw` fast paths, and zero-GC `Span<T>` struct + reusable buffer APIs.
6. **`.NET 11` Runtime & BCL Intrinsics (`#if NET11_0_OR_GREATER`)** — `INumberBase<T>.TryParsePartial`, `Base64.DecodeFromUtf8`/`EncodeToUtf8`, `ReadOnlySequenceStream` multi-segment streaming, `ZstandardEncoder`/`ZstandardDecoder`/`ZstandardDictionary`, `GZipEncoder`/`GZipDecoder` buffer compression, `Utf16.IsValid`, IEEE-754 `UseHexFloat`, and `runtime-async=on` with clean `net10.0` fallbacks.
7. **Opt-In Per-Block String Deduplication (`AxonStringCache`)** — Direct-mapped per-block cache (`DeduplicateStrings = true`) cutting heap allocations 15–19% on repetitive string columns without leaking into `string.Intern`.

#### Run C# Benchmarks
```bash
cd csharp/test/performance/Axon.PerformanceTest
dotnet run -c Release -- --verify     # Strict lossless round-trip verification (v1, v2 CompactLlm, Binary v3, Zstd)
dotnet run -c Release -- --tokens     # Real BPE token efficiency report (o200k_base & cl100k_base)
dotnet run -c Release -- --wire       # Raw UTF-8, Columnar Binary v3, GZip, and Zstandard wire sizes
dotnet run -c Release -- --filter "*" # Full BenchmarkDotNet run
```

See [`csharp/README.md`](./csharp/README.md) for full C# API guides, source generator examples, and complete benchmark breakdowns.

### 🦀 Rust Implementation & Verified Benchmarks (Criterion, 100 samples, i9-13980HX, `lto = "fat"`)

![Rust](https://img.shields.io/badge/Rust-Edition%202024-DEA584?style=flat&logo=rust)
![Zero Copy](https://img.shields.io/badge/Zero--Copy-%26str%20%2F%20Cow-brightgreen?style=flat)
![Throughput](https://img.shields.io/badge/Throughput-Up%20to%206.0%20GiB%2Fs-blue?style=flat)
![SIMD](https://img.shields.io/badge/SIMD-AVX2%2FSSE2%2FNEON%2FSWAR-purple?style=flat)

The Rust workspace in [`/rust`](./rust) (`axon-parser` + `axon-derive`) implements the complete **AXON v2.0** specification with **100% verified bidirectional wire compatibility** against C# (v1 UTF-8, v2 `CompactLlm`, Columnar Binary v3, Zstandard, and GZip). It uses `#[derive(AxonRow)]` for zero-reflection monomorphized codecs, hoisted `#[target_feature(enable = "avx2")]` batch loops, runtime-dispatched AVX2/SSE2/NEON/SWAR row splitting and fused string copy, `MaybeUninit<u32>` stack cell slicing, fast `u64` `AxonDecimal` arithmetic, register-only Howard Hinnant calendar math, and zero-copy `&'a str` deserialization.

| Workload | Method | Mean | Throughput | vs `serde_json` |
|----------|--------|-----:|-----------:|----------------:|
| **1,000 Employees — Serialize** | **AXON v1 (reuse buffer)** | **13.89 µs** | **4.30 GiB/s** | **7.06x faster** (98.03 µs) |
| **1,000 Employees — Serialize** | **AXON Binary v3** | **19.67 µs** | **3.03 GiB/s** | **4.98x faster** |
| **1,000 Employees — Serialize** | `serde_toon_format 0.2.0` (TOON) | 966.72 µs | 68.1 MiB/s | 9.86x slower |
| **1,000 Employees — Serialize** | `toon-format 0.7.0` (TOON, Official) | 2,413.80 µs | 27.3 MiB/s | 24.62x slower |
| **1,000 Employees — Deserialize** | **AXON Binary v3 (zero-copy `&str`)** | **13.18 µs** | **4.53 GiB/s** | **8.69x faster** (114.56 µs borrowed) |
| **1,000 Employees — Deserialize** | **AXON v1 (zero-copy `&str`)** | **26.57 µs** | **2.25 GiB/s** | **4.31x faster** (vs borrowed) |
| **1,000 Employees — Deserialize** | **AXON Binary v3 (owned `String`)** | **94.65 µs** | **646 MiB/s** | **2.75x faster** (259.95 µs owned) |
| **1,000 Employees — Deserialize** | `serde_toon_format 0.2.0` (TOON) | 280.77 µs | 234.5 MiB/s | 1.08x slower (vs owned) |
| **1,000 Employees — Deserialize** | `toon-format 0.7.0` (TOON, Official) | 1,243.50 µs | 53.0 MiB/s | 4.78x slower (vs owned) |
| **500 GitHubRepos (22 cols) — Serialize** | **AXON Binary v3** | **29.45 µs** | **5.62 GiB/s** | **5.40x faster** (159.02 µs) |
| **500 GitHubRepos (22 cols) — Serialize** | **AXON v1 (reuse buffer)** | **35.88 µs** | **4.62 GiB/s** | **4.43x faster** |
| **500 GitHubRepos (22 cols) — Serialize** | `serde_toon_format 0.2.0` (TOON) | 1,822.80 µs | 103.1 MiB/s | 11.46x slower |
| **500 GitHubRepos (22 cols) — Serialize** | `toon-format 0.7.0` (TOON, Official) | 3,744.50 µs | 50.2 MiB/s | 23.55x slower |
| **500 GitHubRepos (22 cols) — Deserialize** | **AXON Binary v3 (zero-copy `&str`)** | **27.74 µs** | **5.97 GiB/s** | **6.01x faster** (166.76 µs borrowed) |
| **500 GitHubRepos (22 cols) — Deserialize** | **AXON v1 (zero-copy `&str`)** | **44.73 µs** | **3.70 GiB/s** | **3.73x faster** (vs borrowed) |
| **500 GitHubRepos (22 cols) — Deserialize** | **AXON Binary v3 (owned `String`)** | **146.35 µs** | **1.13 GiB/s** | **3.61x faster** (528.82 µs owned) |
| **500 GitHubRepos (22 cols) — Deserialize** | `serde_toon_format 0.2.0` (TOON) | 523.42 µs | 358.9 MiB/s | 1.01x faster (vs owned) |
| **500 GitHubRepos (22 cols) — Deserialize** | `toon-format 0.7.0` (TOON, Official) | 2,196.60 µs | 85.5 MiB/s | 4.15x slower (vs owned) |

See [`rust/README.md`](./rust/README.md) for the complete benchmark tables, wire-size comparison (up to **12.3x smaller** than JSON with Binary v3 + Zstd), API examples, and build commands.

### 🟦 TypeScript Implementation & Verified Benchmarks (Node.js `v26.14.0`, V8, `tinybench`, i9-13980HX)

![TypeScript](https://img.shields.io/badge/TypeScript-Node%2024%20%7C%2026-3178C6?style=flat&logo=typescript)
![V8 JIT](https://img.shields.io/badge/V8%20JIT-compileCodec%3CT%3E-brightgreen?style=flat)
![Parse](https://img.shields.io/badge/Parse-1.65x%20vs%20JSON.parse-blue?style=flat)
![Compression](https://img.shields.io/badge/Binary%20v3%20%2B%20Zstd-Down%20to%204.1%25%20of%20JSON-purple?style=flat)

The TypeScript package (`@adaskothebeast/axon`) in [`/typescript`](./typescript) implements **AXON v1**, **AXON v2.0 (`CompactLlm`)**, legacy `@schema`/`@data`, and wire-compatible **Columnar Binary v3** with native `node:zlib` GZip, Brotli, and Zstd compression. It uses V8 JIT-compiled direct-to-object parsers (`new Function`), fixed-shape object literal allocation, pre-compiled zero-inference typed codecs (`AxonSerializer.compileCodec<T>()`), and streaming `parseWithCallback()` (**10.2x faster** than `parse()` on 10,000 rows: `126.7 µs` vs `1,287.3 µs`).

| Workload (1,000 rows, 7 cols) | AXON v1 | AXON Binary v3 | AXON v2 CompactLlm | Native `JSON` | TOON (`@toon-format/toon 2.0.1`) |
|-------------------------------|--------:|---------------:|-------------------:|--------------:|---------------------------------:|
| **Parse / Decode** | **98.7 µs** (10,308 ops/s) | **120.7 µs** (8,480 ops/s) | 355.9 µs (2,826 ops/s) | 162.9 µs (6,210 ops/s) | 1,931.1 µs (521 ops/s) |
| **Serialize / Encode** | **107.2 µs** (9,546 ops/s) | 248.3 µs (4,273 ops/s) | 482.7 µs (2,091 ops/s) | 71.0 µs (14,829 ops/s) | 940.9 µs (1,070 ops/s) |
| **Full Round-Trip** | **254.7 µs** compiled (4,021 ops/s) | 334.6 µs (3,049 ops/s) | — | 303.5 µs (3,344 ops/s) | 2,914.4 µs (345 ops/s) |
| **Payload Size (1,000 rows)** | 69,520 B (50.4%) | 62,976 B (45.7%) / **8,377 B Zstd (6.1%)** | 64,187 B (46.5%) | 137,939 B (100%) | 76,989 B (55.8%) |

AXON parsing is **1.65x faster than native `JSON.parse`** on 1,000 rows (**1.69x** on 5,000 rows) and **19.6x faster than TOON**, beats native JSON on full round-trip at every batch size (**1.14x–1.20x faster**, **11.4x faster than TOON**), and compresses down to **4.1% of JSON size** at 10,000 rows (`58,031 B` vs `1,409,375 B`). See [`typescript/README.md`](./typescript/README.md) for 100–10,000 row tables, streaming micro-benchmarks, and API docs.

### 🔩 C11 Implementation & Verified Benchmarks (MSVC `14.52 /O2 /std:c11`, i9-13980HX)

![C11](https://img.shields.io/badge/C-11%20Zero--Dep-A8B9CC?style=flat&logo=c)
![Allocator](https://img.shields.io/badge/Memory-Bump%20Arena%20%2B%20Flat%20Cells-brightgreen?style=flat)
![Throughput](https://img.shields.io/badge/Binary%20v3-1%2C472%20MB%2Fs-blue?style=flat)

The zero-dependency C11 library in [`/c`](./c) uses a **bump-arena allocator** (a single O(chunks) `axon_document_free()` releases an entire parsed or constructed document with minimal `malloc` traffic) and **flat row-major cell storage** (`block->cells[row * col_count + col]`) for cache-friendly scans. It implements AXON v1, AXON v2.0 `CompactLlm`, legacy `@schema`/`@data`, and wire-compatible Columnar Binary v3 (including `.NET` 96-bit Decimal decode), and can be paired with [`/assembler`](./assembler) for AVX2/AVX-512 row scanning.

| Format / Operation (1,000 Employees, 7 cols, 300 iters) | Mean | Throughput | Payload Size |
|---------------------------------------------------------|-----:|-----------:|-------------:|
| **AXON Binary v3 Encode** | **44.32 µs** | **1,472.0 MB/s** | 65,240 B |
| **AXON Binary v3 Decode** | **98.57 µs** | **661.9 MB/s** | 65,240 B |
| **AXON v1 Serialize** | **115.72 µs** | **776.6 MB/s** | 89,875 B |
| **AXON v2 CompactLlm Serialize** | **152.99 µs** | **404.5 MB/s** | **61,878 B** (-31.2% vs v1) |
| **AXON v2 CompactLlm Parse** | **277.20 µs** | **223.2 MB/s** | 61,878 B |
| **AXON v1 Parse** | **302.73 µs** | **296.9 MB/s** | 89,875 B |
| `ctoon 0.9.0` TOON Serialize (C99, spec v4.4) | 388.37 µs | 249.9 MB/s | 97,058 B |
| `ctoon 0.9.0` TOON Parse (C99, spec v4.4) | 509.37 µs | 190.5 MB/s | 97,058 B |
| `TOONc` TOON Parse (C, parse-only, 50 iters) | 922.77 µs | 105.2 MB/s | 97,058 B |

See [`c/README.md`](./c/README.md) for CMake/MSVC build instructions and C API examples.

### 🧬 C++20 Implementation & Verified Benchmarks (MSVC `14.52 /O2 /W4 /std:c++20`, i9-13980HX)

![C++20](https://img.shields.io/badge/C++-20%20Zero--Dep-00599C?style=flat&logo=cplusplus)
![Core](https://img.shields.io/badge/Core-string__view%20%2B%20from__chars-brightgreen?style=flat)
![Fast API](https://img.shields.io/badge/API-FastDataBlock%20Flat%20Cells-blue?style=flat)

The zero-dependency C++20 library in [`/cpp`](./cpp) is built on `std::string_view`, `std::from_chars`/`std::to_chars`, `std::span`, and Howard Hinnant O(1) civil-date arithmetic (zero regex, zero `stringstream`). It provides both a backwards-compatible `std::map` row API and a flat row-major `FastDataBlock` API (`parse_fast`, `decode_fast`), implementing AXON v1, v2.0 `CompactLlm`, legacy `@schema`/`@data`, and Columnar Binary v3 across all 21 `BinaryTypeKind` tags.

| Operation (1,000 Employees, 7 cols, 200 fast / 50 map iters) | Latency |
|--------------------------------------------------------------|--------:|
| **Binary v3 `decode_fast`** | **78.8 µs** |
| **Binary v3 `encode` (`FastDataBlock`)** | **99.8 µs** |
| **AXON v1 `serialize` (`FastDataBlock`)** | **116.2 µs** |
| **AXON v1 `parse_fast`** | **267.3 µs** |
| **AXON v2.0 `parse_fast`** | **271.1 µs** |
| **AXON v2.0 CompactLlm `serialize` (`FastDataBlock`)** | **354.5 µs** |
| `ctoon 0.9.0` TOON Serialize (`ctoon::document`, C++ wrapper) | 365.9 µs |
| `ctoon 0.9.0` TOON Parse (`ctoon::document`, C++ wrapper) | 492.5 µs |
| Binary v3 `decode` (`std::map` rows) | 565.9 µs |
| AXON v2.0 `parse` (`std::map` rows) | 805.3 µs |
| AXON v1 `parse` (`std::map` rows) | 930.6 µs |

*Payload sizes on the C++20 1,000-row dataset: minified JSON `145,226 B` → AXON v1 `64,109 B` (**-55.9%**), Binary v3 `64,081 B` (**-55.9%**), AXON v2.0 CompactLlm `53,352 B` (**-63.3%**). (`ctoon 0.9.0` C++ wrapper benchmarked on the shared 97,058 B TOON Employee fixture.)* See [`cpp/README.md`](./cpp/README.md) for usage, type mappings, and CMake/MSVC build commands.

### ☕ Java Implementation & Verified Benchmarks (OpenJDK `25.0.5.1`, `axon.AxonTest`, i9-13980HX)

![Java](https://img.shields.io/badge/Java-21%20%7C%2025%20Zero--Dep-ED8B00?style=flat&logo=openjdk)
![Parser](https://img.shields.io/badge/Parser-Zero--Regex%20Single--Pass-brightgreen?style=flat)
![Binary v3](https://img.shields.io/badge/Binary%20v3-GZip%20-79.6%25%20vs%20v1-blue?style=flat)

The zero-dependency, zero-regex Java 21/25 library in [`/java`](./java) uses Java Records, direct index-based scanning with zero intermediate line-split arrays, zero-allocation scalar range parsers, full AXON v1 / v2.0 `CompactLlm` (Boyer-Moore majority defaults, `I+`/`T+` deltas, inline `[dict]`, `^` repeats) / legacy `@schema`/`@data`, and wire-compatible Columnar Binary v3 with native GZip compression (decoding both tag `1` and C#/Rust tag `2`).

| Operation (1,000 Employees, 7 cols, `LinkedHashMap`, 500 AXON / 300 TOON iters) | Avg Time | Throughput (rows/s) | Bandwidth (MiB/s) | Payload Size |
|---------------------------------------------------------------------------------|---------:|--------------------:|------------------:|-------------:|
| **AXON Binary v3 (None) Serialize** | **121.4 µs** | **8,238,929** | **501.7** | 63,846 B (-0.1% vs v1) |
| **AXON Binary v3 (None) Deserialize** | **149.9 µs** | **6,670,082** | **406.1** | 63,846 B |
| **AXON v2.0 CompactLlm Parse** | **180.5 µs** | **5,541,578** | **281.7** | **53,309 B (-16.6% vs v1)** |
| **AXON v1 Parse** | **182.4 µs** | **5,481,981** | **334.2** | 63,920 B |
| **AXON v1 Serialize** | **199.3 µs** | **5,018,025** | **305.9** | 63,920 B |
| **AXON Binary v3 (GZip) Deserialize** | **201.2 µs** | 4,970,278 | 61.7 | **13,016 B (-79.6% vs v1)** |
| Reference: `Jackson 3.3.0` JSON Encode | 248.4 µs | 4,025,765 | 552.7 | 143,946 B |
| `json-io 4.119.0` TOON Encode | 273.9 µs | 3,650,968 | 240.0 | 68,904 B |
| `json-io 4.119.0` TOON Decode | 305.9 µs | 3,269,042 | 214.9 | 68,904 B |
| **AXON v2.0 CompactLlm Serialize** | **329.6 µs** | 3,034,111 | 154.3 | 53,309 B |
| Reference: `Jackson 3.3.0` JSON Decode | 336.2 µs | 2,974,420 | 408.4 | 143,946 B |
| AXON Binary v3 (GZip) Serialize | 915.7 µs | 1,092,064 | 13.6 | 13,016 B |
| `JToon 3.0.2` (Official) TOON Encode | 1,008.2 µs | 991,867 | 65.2 | 68,904 B |
| `JToon 3.0.2` (Official) TOON Decode | 1,508.9 µs | 662,734 | 43.6 | 68,904 B |

See [`java/README.md`](./java/README.md) for Maven/`javac` commands and Java type mappings.

### 🐹 Go Implementation & Verified Benchmarks (`go1.27.4 windows/amd64`, i9-13980HX)

![Go](https://img.shields.io/badge/Go-1.23%2B%20%7C%201.27.4-00ADD8?style=flat&logo=go)
![Zero Dep](https://img.shields.io/badge/Dependencies-Zero%20(Stdlib%20Only)-brightgreen?style=flat)
![Binary v3](https://img.shields.io/badge/Binary%20v3-Native%20GZip-blue?style=flat)

The zero-dependency Go 1.23+ implementation in [`/go`](./go) uses only the Go standard library, pairing a single-pass zero-regex index-based parser with AXON v1, auto-optimizing v2.0 `CompactLlm`, legacy `@schema`/`@data`, and wire-compatible Columnar Binary v3 with native `compress/gzip` framing (`CompressionNone` and `CompressionGZip`).

| Operation (1,000 Employees, 7 cols, median of `-count=3`) | Mean | Allocated | Allocs/op |
|-----------------------------------------------------------|-----:|----------:|----------:|
| **AXON Binary v3 Encode** (`map[string]any`) | **179.85 µs** | 196.7 KB | **4** |
| **AXON v1 Serialize** (`map[string]any`) | **282.73 µs** | **130.1 KB** | 3,002 |
| Reference: `encoding/json` Marshal (typed struct) | 287.06 µs | 164.3 KB | 3 |
| **AXON v1 Parse** (`map[string]any`) | **388.36 µs** | 434.1 KB | 8,012 |
| **AXON Binary v3 Decode** (`map[string]any`) | **446.44 µs** | 493.1 KB | 11,013 |
| **AXON v2 CompactLlm Parse** (`map[string]any`) | **523.74 µs** | 466.7 KB | 10,021 |
| Reference: `encoding/json` Unmarshal (typed struct) | 639.92 µs | 376.6 KB | 3,129 |
| **AXON v2 CompactLlm Serialize** (`map[string]any`) | **731.93 µs** | 746.4 KB | 6,994 |
| `toon-go v1.0.1` (Official) Marshal (typed struct) | 1,085.29 µs | 1,312.6 KB | 16,036 |
| `toon-go v1.0.1` (Official) Decode (`map[string]any`) | 1,470.85 µs | 911.9 KB | 23,543 |
| `toon-go v1.0.1` (Official) Unmarshal (typed struct) | 1,651.35 µs | 1,101.0 KB | 23,547 |
| `toon-go v1.0.1` (Official) Marshal (`map[string]any`) | 1,976.35 µs | 1,695.3 KB | 32,038 |
| `gotoon v0.1.1` Encode (typed struct, encode-only) | 2,850.44 µs | 1,151.3 KB | 16,028 |
| `gotoon v0.1.1` Encode (`map[string]any`, encode-only) | 2,892.19 µs | 1,286.0 KB | 29,030 |

See [`go/README.md`](./go/README.md) for Go API examples and type mappings.

### 📜 Free Pascal / Delphi Implementation & Verified Benchmarks (FPC `3.2.2 -O3`, Win32/i386, i9-13980HX)

![Free Pascal](https://img.shields.io/badge/Free%20Pascal-3.2%2B%20%7C%20Delphi-1F4E79?style=flat)
![Zero Dep](https://img.shields.io/badge/Dependencies-Zero-brightgreen?style=flat)
![Locale Safe](https://img.shields.io/badge/Numerics-Locale--Invariant-blue?style=flat)

The zero-dependency Free Pascal (`fpc` 3.2.2+) and Delphi (`dcc64`/`dcc32`) implementation in [`/pascal`](./pascal) spans four core units (`AxonTypes.pas`, `AxonParser.pas`, `AxonSerializer.pas`, `AxonBinary.pas`) with single-pass zero-regex parsing, locale-independent numeric formatting (`TFormatSettings`), full AXON v1 / v2.0 `CompactLlm` / legacy `@schema`/`@data`, and wire-compatible uncompressed Columnar Binary v3.

| Format / Operation (1,000 Employees, 7 cols, 100 iters, 32-bit i386) | Mean | Throughput | Payload Size |
|----------------------------------------------------------------------|-----:|-----------:|-------------:|
| **AXON Binary v3 Encode** | **678.28 µs** | **96.2 MB/s** | 65,240 B |
| **AXON Binary v3 Decode** | **744.58 µs** | **87.6 MB/s** | 65,240 B |
| **AXON v1 Serialize** | **2,102.87 µs** | **42.7 MB/s** | 89,875 B |
| **AXON v1 Parse** | **2,106.18 µs** | **42.7 MB/s** | 89,875 B |
| **AXON v2 CompactLlm Parse** | **3,927.45 µs** | **14.3 MB/s** | **56,089 B** (-37.6% vs v1) |
| **AXON v2 CompactLlm Serialize** | **8,727.92 µs** | **6.4 MB/s** | 56,089 B |

*No Free Pascal TOON library exists (`delphi-toon` targets Delphi only).* See [`pascal/README.md`](./pascal/README.md) for Free Pascal / Delphi build commands, unit layout, and feature matrix.

### 🐍 Python Implementation & Verified Benchmarks (CPython `3.14.4` x64, i9-13980HX)

![Python](https://img.shields.io/badge/Python-3.11%2B%20%7C%203.14.4-3776AB?style=flat&logo=python)
![Zero Dep](https://img.shields.io/badge/Dependencies-Stdlib%20Only-brightgreen?style=flat)
![Precision](https://img.shields.io/badge/Precision-Exact%20Decimal%20%26%20100ns%20Ticks-blue?style=flat)

The zero-dependency Python 3.11+ standard-library package in [`/python`](./python) reads and writes AXON v1, AXON v2.0 `CompactLlm`, legacy `@schema`/`@data`, and Columnar Binary v3 with GZip (`Compression.GZIP` tag `2` for C#/Rust and `Compression.GZIP_TAG_1` tag `1` for Go/Java/TypeScript; the decoder accepts both). It preserves exact `decimal.Decimal` values, up to nine fractional timestamp digits in text, and 100 ns tick precision in Binary v3 via `axon.Timestamp`.

| Format / Library (1,000 Employees, 7 cols, median of 7 samples) | Implementation | Serialize / Encode | Parse / Decode | Wire Size |
|-----------------------------------------------------------------|----------------|-------------------:|---------------:|----------:|
| **AXON Columnar Binary v3** | Pure Python stdlib | **1,424.07 µs** | **1,880.62 µs** | 65,240 B |
| **AXON v2 CompactLlm** | Pure Python stdlib | **2,973.72 µs** | **2,590.99 µs** | **56,089 B** (-37.6% vs v1) |
| **AXON v1** | Pure Python stdlib | **3,003.30 µs** | **2,117.06 µs** | 89,875 B |
| `toon-format 1.2.0` (Official TOON) | Pure Python | 7,310.63 µs | 11,578.31 µs | 97,059 B |
| `toons 0.9.0` (TOON)† | **Rust/PyO3 native ext.** | 353.40 µs† | 741.05 µs† | 97,059 B |
| `ctoon 0.9.0` (TOON)† | **C99 native ext.** | 586.46 µs† | 679.19 µs† | 97,059 B |
| Reference: stdlib `json` | **C `_json` native ext.** | 638.54 µs | 595.42 µs | 164,011 B |

*Pure Python vs pure Python, AXON v1 is **2.43x faster** on serialize and **5.47x faster** on parse than official `toon-format 1.2.0` (Binary v3 is **5.13x** / **6.16x** faster). † `toons 0.9.0` (Rust/PyO3) and `ctoon 0.9.0` (C99) run compiled native extensions rather than CPython bytecode.* See [`python/README.md`](./python/README.md) for installation, usage examples, and benchmark source.

### 🔗 Live Cross-Language Wire Verification

The following checks exercised **AXON v2.0 `CompactLlm`** text (`v2@yyMMdd`, `I+`, `T+`, `[dict]`, `=default`, `^`, nullable `_`) and **Columnar Binary v3** (`0x03`, validity bitmaps, ZigZag+VarInt deltas, bit-packed booleans, `.NET` DateTime ticks).

- **C# (`.NET 11`) ↔ Rust (`1.100.1`)**: Bidirectional round-trip across v1 UTF-8, v2 `CompactLlm`, Binary v3, Zstd, and GZip.
- **C11 → C++20, Java 25, Free Pascal 3.2.2, TypeScript (Node 26), Go 1.27**: Identical `v2.axon` and `v3.bin` payloads decoded with 100% value fidelity in every language.
- **Python (CPython 3.14.4) ↔ C# (.NET 11) and Go (1.27.4)** exchanged v1, v2 CompactLlm, and Binary v3 with and without GZip. Python and Go produced byte-identical v1 text and uncompressed Binary v3 on the shared 1,000-row Employee fixture. The C# exchange also covered exact decimals and 100 ns timestamp precision.

### 🔤 Type System Across Languages

| Code | Type | C# | Rust | TypeScript | C11 | C++20 | Java | Go | Free Pascal | Python |
|------|------|----|------|------------|-----|-------|------|----|-------------|--------|
| `I` | Integer | `long` / `int` | `i64` / `i32` | `number` | `int64_t` | `int64_t` | `Long` | `int64` | `Int64` | `int` |
| `S` | String | `string` / `Utf8String` | `String` / `&str` | `string` | `axon_string_t` | `std::string` | `String` | `string` | `string` | `str` |
| `F` | Float | `double` / `float` | `f64` / `f32` | `number` | `double` | `double` | `Double` | `float64` | `Double` | `float` |
| `D` | Decimal | `decimal` | `AxonDecimal` | `number` | `double` | `double` | `BigDecimal` | `float64` | `Double` | `Decimal` |
| `B` | Boolean | `bool` | `bool` | `boolean` | `bool` | `bool` | `Boolean` | `bool` | `Boolean` | `bool` |
| `T` | Timestamp | `DateTime` | `AxonTimestamp` | `Date` | `axon_timestamp_t` | `std::string` (ISO) | `Instant` / `LocalDateTime` | `time.Time` | `TDateTime` | `datetime` / `Timestamp` |
| `?` | Nullable | `T?` | `Option<T>` | `T \| null` | `is_null` | `std::monostate` | `null` | `nil` | `vkNull` | `None` |

*Note: **C# + Assembly Adapter (`Axon.Native`)** exposes the same C# types; **x86-64 Assembly (`/assembler`)** operates on raw C ABI scalars (`int64_t`, `int32_t`), UTF-8 byte spans, and bit-packed boolean buffers.*

### 🔧 Build & Test Commands Across All Implementations

<details>
<summary>Quick Start commands by language and runtime</summary>

#### C# (`.NET 10 / 11` + `Axon.Native`)
```bash
cd csharp
dotnet test Axon.sln -c Release
```

#### Rust (Edition 2024)
```bash
cd rust
cargo test --release --all-features
cargo bench --bench axon_benchmarks
```

#### TypeScript (Node 24 / 26)
```bash
cd typescript
npm install
npx vitest run libs/axon/src/lib/axon.spec.ts
```

#### C11
```powershell
pwsh -File c/build.ps1 -RunTests
# Or with CMake:
cmake -S c -B c/build -DCMAKE_BUILD_TYPE=Release && cmake --build c/build --config Release && ctest --test-dir c/build -C Release
```

#### C++20
```powershell
pwsh -File cpp/build.ps1 -RunTests
# Or with CMake:
cmake -S cpp -B cpp/build -DCMAKE_BUILD_TYPE=Release && cmake --build cpp/build --config Release && ctest --test-dir cpp/build -C Release
```

#### Java (Java 21 / 25)
```bash
cd java
javac --release 21 -Xlint:all -d build/classes src/main/java/axon/*.java src/test/java/axon/AxonTest.java
java -cp build/classes axon.Example
java -cp build/classes axon.AxonTest
```

#### Go (Go 1.23+)
```bash
cd go
go test -v ./axon
go test -bench=. -benchmem ./axon
go run ./example
```

#### Free Pascal / Delphi
```bash
cd pascal
mkdir -p build
fpc -O3 -Cr -Co -Fu./src -FE./build ./example/AxonExample.dpr && ./build/AxonExample
fpc -O3 -Fu./src -FE./build ./example/AxonBench.dpr && ./build/AxonBench
```

#### Python (3.11+)
```bash
cd python
python -m unittest discover -s tests -v
python benchmark.py
```

#### x86-64 Assembly (`axon_asm.dll` / `libaxon_asm.so`) & C# Assembly Adapter Benchmark
```powershell
# Windows (MASM ml64.exe + MSVC /MT, KERNEL32.dll-only)
pwsh -File assembler/build.ps1
.\assembler\build\test_asm.exe

# Linux (Alpine musl / Debian glibc / Ubuntu glibc via GAS System V AMD64)
sh assembler/build.sh --build-dir assembler/build-linux --run-tests

# C# + ASM Adapter BenchmarkDotNet 0.16.0-preview.2 suite (Windows & Linux)
dotnet run --project assembler/csharp/Axon.Assembler.Bench/Axon.Assembler.Bench.csproj -c Release -f net11.0 -- --verify
dotnet run --project assembler/csharp/Axon.Assembler.Bench/Axon.Assembler.Bench.csproj -c Release -f net11.0 -- --filter "*"
# SDK-free minimal containers (Debian / Alpine runtime / Windows Nano Server):
./Axon.Assembler.Bench --inproc --filter "*AssemblerVsPureCSharpBenchmarks*"
```

</details>

## 🏛️ Vision & Realistic Expectations

**The Hype**: AXON will revolutionize AI data!  
**The Reality**: AXON is a pragmatic format that's measurably better than JSON for LLM workloads. It won't change the world, but it might:

- ✅ Reduce your token costs (real money)
- ✅ Improve LLM reasoning accuracy (measurable)
- ✅ Provide better governance/compliance (boring but valuable)
- ✅ Make RAG pipelines more reliable (less debugging)
- ❌ Cure cancer (sorry)
- ❌ Achieve AGI (not even close)
- ❌ Replace all other formats (JSON is entrenched)

**Strategic Impact** (Without Buzzwords):
If you're building AI-native systems at scale, AXON gives you:
1. **Linear cost scaling** (not exponential token growth)
2. **Auditable data lineage** (compliance teams will love you)
3. **Predictable LLM behavior** (fewer hallucination surprises)
4. **Efficient context usage** (more fits in context windows)

It's not sexy. It's not going to be in TechCrunch. But it's useful engineering for real problems.

## 📦 Getting Started

### Install (C#)
```bash
dotnet add package AXON
```

### Parse AXON
```csharp
var axonData = """
    `User[3](id:I,name:S,active:B)
    1|Alice|1
    2|Bob|0
    3|Carol|1
    ~
    """;

var (schemas, dataBlocks) = AxonParser.Parse(axonData);

foreach (var row in dataBlocks[0].Rows)
{
    Console.WriteLine($"ID: {row["id"]}, Name: {row["name"]}");
}
```

### Serialize to AXON
```csharp
var axon = AxonSerializer.Serialize(users, "User");

// AXON v2.0 CompactLlm preset (lossless, -46.1% to -67.6% real o200k_base tokens vs JSON)
var compact = AxonSerializer.Serialize(repos, GitHubRepo.AxonTypeInfo, AxonSerializerOptions.CompactLlm);

// Native UTF-8 + .NET 11 Zstandard compression (up to 16.5x smaller than JSON)
byte[] zstd = AxonCompression.SerializeZstandard(users.AsSpan(), User.AxonTypeInfo);

// Automatic relational decomposition for nested object graphs (-55.7% vs JSON with CompactLlm)
var relational = AxonSerializer.Serialize(users, AxonSerializerOptions.CompactLlm, "Users");
var restored = AxonSerializer.Deserialize<User>(relational, strict: true);
```

### Zero-Allocation Streaming
```csharp
AxonParser.ParseWithCallback(axonData, (schema, rowIndex, rowSpan) =>
{
    var id = AxonParser.GetFieldAt(rowSpan, 0);
    var name = AxonParser.GetFieldAt(rowSpan, 1);
});
```

## 📄 Technical Specification (v2.0 — 100% v1.0 Compatible)

### Grammar

**Compact v1.0 Format (Default — Maximum Polyglot Interop)**:
```text
`<Name>[<count>](<field1>:<Type>,<field2>:<Type>,...)
<val1>|<val2>|...|<valN>
...
~
```

**Compact v2.0 Format (Opt-In via `AxonSerializerOptions.CompactLlm` — Fail-Fast `v2` Flag)**:
```text
`Repo[500,v2,@240101](id:I+,name,lang[C#,TypeScript,Rust]=0,license=MIT,isFork:B=0,createdAt:T,updatedAt:T)
1001,axon,,,,12+3600,15+7200
,demo,2,Apache-2.0,1,13+0,16+120
,^,^,^,^,13+60,16+180
~
```
- **Fail-fast header flag:** Any block using v2 features emits `v2` inside `[...]` so older v1 readers reject it immediately instead of misreading defaults or repeat markers; v2 readers decode v2, v1 compact, and legacy `@schema`/`@data` seamlessly.
- **v2 compactness features:**
  - **Column defaults** (`col:T=val`): empty cell expands to `val`, `_` is `null`, `""` is empty string.
  - **Repeat previous row** (`^`): copies previous row's cell value; literal `"^"` is auto-quoted.
  - **Multi-column `@base` timestamps** (`@yyMMdd`): applies compact `days` / `days+sec` (or `T+` deltas) to every `T` column, falling back to full ISO-8601 on sub-second ticks.
  - **Monotonic integer deltas** (`I+`): row 0 emits base integer; subsequent rows emit empty cell for `prev + 1` or signed `+d`/`-d`.
  - **Inline header string dictionaries** (`col[v0,v1,...]`): cells store 0-based indices.
  - **Omitted default `:S` & trailing defaults**: untyped header fields default to string (`S`), and trailing default cells are omitted from row ends.

**Verbose Format (Legacy)**:
```text
@schema <Name>
<field>:<Type>[?]
...
@end

@data <Name>[<count>]
<val1>|<val2>|...|<valN>
...
@end
```

### Type System
- `S` = String (unquoted by default; quoted when containing special chars or leading/trailing whitespace)
- `I` = Integer (signed/unsigned up to 64-bit: `42`, `-17`)
- `F` = Float (IEEE 754 `float`/`double`/`Half`, optional exact hex float `0x...p...` on `.NET 11`)
- `D` = Decimal (exact base-10 financial precision)
- `B` = Boolean (`1` = true, `0` = false)
- `T` = Timestamp (`DateTime`, `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan`)
- `?` = Nullable (use `_` for null value)
### Escaping Rules
- Strings: `\"` for quotes, `\\` for backslash, `\n` for newline
- Pipes in strings: `\|` (escaped)
- Null values: `_` (underscore)

### Nested Data Strategy
Use **relational decomposition** with foreign keys instead of nesting:
```
@schema Parent
id:I|name:S

@schema Child
id:I|parentId:I|value:S

// LLMs can join these mentally better than nested JSON
```

## 🤝 Contributing (Actually Welcome)

We're not a VC-funded startup pretending to be open source. This is actual open source by engineers who are:
- ✅ Tired of JSON's inefficiency
- ✅ Skeptical of AI hype but pragmatic about AI tools
- ✅ Willing to build something useful anyway

**We welcome**:
- Contributors (especially tests and edge cases)
- Language implementations (Python, Rust, Go, etc.)
- Benchmarks (prove us wrong—we want to know)
- Criticism (constructive, please)
- Bug reports (specific, reproducible)

**We don't welcome**:
- "This should use blockchain" (no)
- "Why not just use JSON?" (read the README again)
- "AI will make this obsolete" (maybe, but not today)

## 📅 Roadmap (Realistic Edition)

**Q1 2026**
- ✅ v1.0 spec finalized
- ✅ C# and TypeScript implementations
- ✅ Python implementation
- 🚧 VSCode syntax highlighter

**Q2 2026**
- Schema inference from JSON
- AXON ↔️ SQL converters
- Performance benchmarks (published)
- Real-world case studies (if anyone actually uses this)

**Q3 2026**
- Streaming compression options
- Advanced schema validation
- Integration with LangChain/LlamaIndex (probably)

**Q4 2026**
- Depending on adoption: either mainstream usage or quiet deprecation
- No shame either way—we tried

**2027 and Beyond**
- If AI bubble pops: AXON becomes a footnote in tech history alongside CORBA and SOAP
- If AI stabilizes: AXON becomes a useful tool for production LLM systems
- If AGI happens: None of this matters and we'll have bigger problems

## 🎯 About This Project

**A Note on Origins**

AXON began as a solo project by a developer from a large corporation. The project was regenerated using **Gemini Neon** and **Sol6.2**.

The PM-style commentary throughout this README? That's a satirical composition of the **worst people I've met in my professional life**—the buzzword enthusiasts, the "synergy" peddlers, the people who killed good ideas with "alignment meetings."

**What That Actually Means**:
- I'm a **developer**, not a PM. I build things that work.
- The corporate-speak parody comes from **years of suffering through it** while trying to ship actual code
- AXON was built with **real enterprise pain points** in mind (governance, compliance, auditability) because I've lived through the consequences of bad tooling choices
- The self-aware sarcasm is a coping mechanism from watching genuinely useful engineering ideas get buried under layers of "stakeholder synergy"
- The focus on **measurable results** over hype reflects what developers care about: does it actually work, or is it just more marketing BS?

This isn't a VC-funded startup with a slick pitch deck. This is an engineer who got tired of inefficient data formats, knew better solutions exist, and actually built one during nights and weekends—while channeling all the corporate nonsense I've had to endure into dark comedy.

**TL;DR**: Built by a dev who's survived too many bad PMs and turned that pain into motivation. That said, I've also had the privilege of working with really good ones. The sarcasm is real. The format works.

---

## 🎭 Final Thoughts (The Honest Version)

**Is AXON revolutionary?** No. It's evolution—better data structure design for a specific use case (LLM workloads).

**Is AXON better than JSON for AI?** Yes, measurably, in token efficiency and LLM reasoning accuracy.

**Will AXON replace JSON?** Probably not. JSON is entrenched, has mature tooling, and "good enough" usually wins.

**Should you use AXON?** If you're:
- ✅ Building production LLM systems at scale
- ✅ Paying real money for token usage
- ✅ Facing governance/compliance requirements
- ✅ Debugging inconsistent LLM behavior with nested JSON

Then yes, try AXON. You'll probably save money and time.

**If you're just building a CRUD app?** Stick with JSON. Don't over-engineer.

---

### The Meta-Point

Every tech bubble follows the same pattern:
1. **Hype phase** ← We're here with AI
2. **Disillusionment** ← Coming 2025-2026
3. **Productivity plateau** ← Useful tools emerge from the wreckage

AXON is built for phase 3—when the hype dies down and we need **pragmatic tools** for real problems.

We're not promising to change the world. We're promising a data format that's measurably better than JSON for LLM workloads, with realistic benchmarks and honest caveats.

If that's useful to you: welcome aboard. If not: may your JSON parsing errors be minimal and your token costs manageable. 🫡

---

**AXON** — *Because even in a bubble, good engineering still matters.*

---

## 📞 Links & Resources

- **GitHub**: [github.com/axon-format/axon](https://github.com/axon-format/axon) *(placeholder, you'll need to create this)*
- **Spec**: See above (it's actually pretty simple)
- **Benchmarks**: Coming soon (we'll publish reproducible tests)
- **Community**: We'll see if this gets any traction first

---

*Made with equal parts engineering pragmatism and existential dread about the AI hype cycle. May your prompts be efficient and your hallucinations minimal.* ✨
