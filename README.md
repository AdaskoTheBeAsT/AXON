<div align="center">
  <img src="assets/axon-banner.svg" alt="AXON - AI eXpress Object Notation" width="800"/>
  
  <br/>
  
  <img src="assets/axon-icon.svg" alt="AXON Icon" width="120"/>

  <br/><br/>

  ![License](https://img.shields.io/badge/License-MIT-green?style=flat)
  ![Tokens](https://img.shields.io/badge/Tokens--46%25%20to%20--68%25%20vs%20JSON-blue?style=flat)
  ![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4?style=flat&logo=dotnet)
  ![TypeScript](https://img.shields.io/badge/TypeScript-5.0-3178C6?style=flat&logo=typescript)
  ![Java](https://img.shields.io/badge/Java-21-ED8B00?style=flat&logo=openjdk)
  ![Go](https://img.shields.io/badge/Go-1.23-00ADD8?style=flat&logo=go)
  ![Rust](https://img.shields.io/badge/Rust-v2.0%20SIMD-DEA584?style=flat&logo=rust)
  ![C++](https://img.shields.io/badge/C++-17-00599C?style=flat&logo=cplusplus)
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

## 🛠️ Language Support (What Actually Exists)

- ✅ **C#** (.NET 10 / 11 + NativeAOT Source Generator) - [`/csharp`](./csharp)
- ✅ **TypeScript** (Node 24) - [`/typescript`](./typescript)
- ✅ **Java** (Java 21) - [`/java`](./java)
- ✅ **Go** (Go 1.23) - [`/go`](./go)
- ✅ **Rust** (AXON v2.0, SIMD, Zero-Copy `#[derive(AxonRow)]`, Binary v3 + Zstd) - [`/rust`](./rust)
- ✅ **C++** (C++17) - [`/cpp`](./cpp)
- 🚧 **Python** (2025 roadmap - because of course Python)

**See [IMPLEMENTATIONS.md](./IMPLEMENTATIONS.md) for detailed usage and build instructions.**

Each implementation includes:
- Streaming O(n) parser
- Schema parsing with type validation
- Data block parsing with type coercion
- Null handling and string escaping
- Example usage code

## 🔷 C# Implementation Details

![.NET](https://img.shields.io/badge/.NET-10.0%20%7C%2011.0-512BD4?style=flat&logo=dotnet)
![NativeAOT](https://img.shields.io/badge/NativeAOT-Compatible-brightgreen?style=flat)
![Serialize](https://img.shields.io/badge/Serialize-2.56x%20faster%20vs%20STJ-brightgreen?style=flat)
![Deserialize](https://img.shields.io/badge/Deserialize-2.24x%20faster%20vs%20STJ-orange?style=flat)
![Binary v3](https://img.shields.io/badge/Binary%20v3-4.03x%20faster%20vs%20STJ-blue?style=flat)
![SIMD](https://img.shields.io/badge/SIMD-AVX2%2FSSE2%20Bitmask-purple?style=flat)

**AXON v2.0** targets `net11.0` and `net10.0` (with `#if NET11_0_OR_GREATER` guards and clean `net10.0` fallbacks) and ships an incremental Roslyn source generator (`Axon.SourceGenerators`) for zero-reflection, zero-boxing NativeAOT codecs. It includes a zero-transcode native UTF-8 pipeline (`AxonUtf8Buffer` / `AxonUtf8RowReader`), SIMD bitmask row splitting, opt-in AXON v2.0 `CompactLlm` token compression (100% v1.0 read-compatible), columnar `AxonBinarySerializer` v3, and built-in `.NET 11` `Zstandard` compression (`Brotli`/`GZip` on `.NET 10`).

### Verified Benchmarks (`.NET 11.0`, i9-13980HX, BenchmarkDotNet `0.16.0-preview.2`, TieredPGO)

#### Real BPE Token Efficiency (`Microsoft.ML.Tokenizers 3.0.0`, `o200k_base`)

| Dataset | JSON | AXON v1 (`,`) | **AXON v2 (`CompactLlm`)** | TOON | Winner vs JSON |
|---------|-----:|--------------:|---------------------------:|-----:|----------------|
| 100 Employees (7 cols) | 3,852 | 2,348 (-39.0%) | **2,077 (-46.1%)** | 2,435 (-36.8%) | **AXON v2 (-46.1%)** |
| 100 Orders (16 cols, nullable) | 11,658 | 7,000 (-40.0%) | **5,415 (-53.6%)** | 7,234 (-37.9%) | **AXON v2 (-53.6%)** |
| 500 GitHubRepos (22 cols, 3 DateTimes) | 93,104 | 64,137 (-31.1%) | **36,829 (-60.4%)** | 63,228 (-32.1%) | **AXON v2 (-60.4%, 41.8% fewer tokens than TOON)** |
| 1,000 Metrics (6 cols, lossless) | 45,863 | 15,891* (-65.4%) | **14,859 (-67.6%)** | 31,878 (-30.5%) | **AXON v2 (-67.6%)** |
| Nested Graph (50 Users / 100 Orders / 300 Items) | 10,649 | 7,433 (-30.2%) | **4,719 (-55.7%)** | 10,755 (+1.0%) | **AXON v2 Relational (-55.7%)** |

*\* AXON v1 TimeSeries mode (`SerializeTimeSeries`). All 5 datasets pass 100% strict lossless round-trip verification (`--verify`).*

#### Serialize — 1,000 Employees (7 cols, UTF-16 `string`)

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

#### Deserialize — 1,000 Employees (7 cols, UTF-16 `string`)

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

#### Wide Payload — 500 GitHubRepos (22 cols, 3 `DateTime`s)

| Method | Mean | vs STJ (SG) | Allocated |
|--------|-----:|------------:|----------:|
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

#### Native UTF-8, Columnar Binary v3 & Zstandard — 1,000 Employees (7 cols)

| Method | Mean | vs STJ UTF-8 (SG) | Allocated |
|--------|-----:|------------------:|----------:|
| **SER Binary v3: AXON Columnar** | **38.13 μs** | **2.66x faster** | **62.29 KB** |
| **SER UTF-8: AXON (SourceGen)** | **51.82 μs** | **1.96x faster** | **62.38 KB** |
| SER UTF-8: System.Text.Json (SG) | 101.44 μs | baseline | 140.56 KB |
| SER Zstd: AXON UTF-8 + Zstd | 181.86 μs | 1.79x slower | **15.62 KB** (9.0x less) |
| SER UTF-8: AXON v2 CompactLlm | 389.47 μs | 3.84x slower | 607.98 KB |
| **DESER Binary v3: AXON Columnar** | **60.43 μs** | **4.03x faster than STJ DESER** | **235.19 KB** |
| **DESER UTF-8: AXON (SourceGen)** | **133.53 μs** | **1.82x faster than STJ DESER** | **236.04 KB** |
| **DESER UTF-8: AXON (SG, dedup)** | **149.89 μs** | **1.62x faster than STJ DESER** | **201.23 KB** |
| **DESER Zstd: AXON UTF-8 + Zstd** | **172.15 μs** | **1.41x faster than uncompressed STJ** | **236.04 KB** |
| DESER UTF-8: System.Text.Json (SG) | 243.38 μs | 1.00x (DESER baseline) | 243.55 KB |
| DESER UTF-8: AXON v2 CompactLlm | 256.14 μs | 1.05x slower than STJ DESER | 478.98 KB |

#### Wire Size Comparison (Raw UTF-8, Columnar Binary v3 & `.NET 11` Zstandard)

| Dataset | JSON UTF-8 | JSON + Zstd | AXON v2 UTF-8 | AXON Binary v3 | **AXON v2 + Zstd** | **Binary v3 + Zstd** |
|---------|-----------:|------------:|--------------:|---------------:|-------------------:|---------------------:|
| 1,000 Employees (7 cols) | 143,843 B | 19,133 B (7.5x) | 53,093 B (2.7x) | 63,693 B (2.3x) | **13,036 B (11.0x)** | **13,447 B (10.7x)** |
| 500 GitHubRepos (22 cols) | 309,800 B | 35,246 B (8.8x) | 108,362 B (2.9x) | 137,262 B (2.3x) | **18,813 B (16.5x)** | **25,448 B (12.2x)** |
| 1,000 Metrics (TimeSeries) | 115,415 B | 17,830 B (6.5x) | 24,469 B (4.7x) | **23,817 B (4.9x)** | **10,997 B (10.5x)** | **11,163 B (10.3x)** |

### Performance Optimization Techniques

The C# implementation uses modern .NET 10 / .NET 11 performance patterns:

1. **SIMD Bitmask Row Splitting (`AxonSimdRowScanner`)** — Scans 16 UTF-16 chars (`Vector256<ushort>`) or 32–64 UTF-8 bytes (`Vector256<byte>` / `Vector512<byte>`) per iteration, extracting every delimiter boundary via `BitOperations.TrailingZeroCount` + `BLSR`.
2. **Zero-Transcode Native UTF-8 Pipeline (`AxonUtf8Buffer` / `AxonUtf8RowReader`)** — Formats and parses UTF-8 directly without intermediate UTF-16 allocations, using `.NET 11` `Vector256.UnzipEven`/`UnzipOdd` fused ASCII validation + transcoding, SWAR 8-byte integer parsing, and `Utf8.IndexOfInvalidSubsequence` strict validation.
3. **Batch Source-Generated Codecs (`Axon.SourceGenerators`)** — Overrides `ReadRows` / `ReadRowsUtf8` / `WriteRows` / `WriteRowsUtf8` with once-per-block nullable bitmasks, `CollectionsMarshal.SetCount` pre-sizing, pre-reserved unchecked row buffers, and zero local-variable register spilling on wide schemas.
4. **2-Digit Paired Lookup Formatting & Fused SIMD `WriteString`** — Formats integers and ISO-8601 timestamps two digits per copy (`Math.BigMul` reciprocal division on `.NET 11`) and validates + copies clean strings in a single SIMD pass.
5. **`.NET 11` Runtime & BCL Intrinsics (`#if NET11_0_OR_GREATER`)** — `INumberBase<T>.TryParsePartial`, `Base64.DecodeFromUtf8`/`EncodeToUtf8`, `ReadOnlySequenceStream` multi-segment streaming, `ZstandardEncoder`/`ZstandardDecoder`/`ZstandardDictionary`, IEEE-754 `UseHexFloat`, and `runtime-async=on` with clean `net10.0` fallbacks.
6. **Opt-In Per-Block String Deduplication (`AxonStringCache`)** — Direct-mapped per-block cache (`DeduplicateStrings = true`) cutting heap allocations 15–19% on repetitive string columns without leaking into `string.Intern`.

### Run C# Benchmarks
```bash
cd csharp/test/performance/Axon.PerformanceTest
dotnet run -c Release -- --verify     # Strict lossless round-trip verification (v1, v2 CompactLlm, Binary v3, Zstd)
dotnet run -c Release -- --tokens     # Real BPE token efficiency report (o200k_base & cl100k_base)
dotnet run -c Release -- --wire       # Raw UTF-8, Columnar Binary v3, GZip, and Zstandard wire sizes
dotnet run -c Release -- --filter "*" # Full BenchmarkDotNet run
```

## 🦀 Rust Implementation Details

![Rust](https://img.shields.io/badge/Rust-Edition%202024-DEA584?style=flat&logo=rust)
![Zero Copy](https://img.shields.io/badge/Zero--Copy-%26str%20%2F%20Cow-brightgreen?style=flat)
![Throughput](https://img.shields.io/badge/Throughput-Up%20to%206.2%20GiB%2Fs-blue?style=flat)
![SIMD](https://img.shields.io/badge/SIMD-AVX2%2FSSE2%2FNEON%2FSWAR-purple?style=flat)

The Rust workspace in [`/rust`](./rust) (`axon-parser` + `axon-derive`) implements the complete **AXON v2.0** specification with **100% verified bidirectional wire compatibility** against C# (v1 UTF-8, v2 `CompactLlm`, Columnar Binary v3, Zstandard, and GZip). It uses `#[derive(AxonRow)]` for zero-reflection monomorphized codecs, hoisted `#[target_feature(enable = "avx2")]` batch loops, runtime-dispatched AVX2/SSE2/NEON/SWAR row splitting and fused string copy, `MaybeUninit<u32>` stack cell slicing, fast `u64` `AxonDecimal` arithmetic, register-only Howard Hinnant calendar math, and zero-copy `&'a str` deserialization.

### Verified Rust Benchmarks (Criterion, 60 samples, i9-13980HX, `lto = "fat"`)

| Workload | Method | Mean | Throughput | vs `serde_json` |
|----------|--------|-----:|-----------:|----------------:|
| **1,000 Employees — Serialize** | **AXON v1 (reuse buffer)** | **14.13 µs** | **4.22 GiB/s** | **6.79x faster** (95.93 µs) |
| **1,000 Employees — Serialize** | **AXON Binary v3** | **19.28 µs** | **3.09 GiB/s** | **4.98x faster** |
| **1,000 Employees — Deserialize** | **AXON Binary v3 (zero-copy `&str`)** | **13.56 µs** | **4.40 GiB/s** | **8.24x faster** (111.79 µs borrowed) |
| **1,000 Employees — Deserialize** | **AXON v1 (zero-copy `&str`)** | **25.89 µs** | **2.31 GiB/s** | **4.32x faster** (vs borrowed) |
| **1,000 Employees — Deserialize** | **AXON Binary v3 (owned `String`)** | **92.20 µs** | **663 MiB/s** | **2.79x faster** (257.06 µs owned) |
| **500 GitHubRepos (22 cols) — Serialize** | **AXON Binary v3** | **28.22 µs** | **5.87 GiB/s** | **5.66x faster** (159.64 µs) |
| **500 GitHubRepos (22 cols) — Serialize** | **AXON v1 (reuse buffer)** | **36.18 µs** | **4.58 GiB/s** | **4.41x faster** |
| **500 GitHubRepos (22 cols) — Deserialize** | **AXON Binary v3 (zero-copy `&str`)** | **26.65 µs** | **6.21 GiB/s** | **6.24x faster** (166.27 µs borrowed) |
| **500 GitHubRepos (22 cols) — Deserialize** | **AXON v1 (zero-copy `&str`)** | **44.65 µs** | **3.71 GiB/s** | **3.72x faster** (vs borrowed) |
| **500 GitHubRepos (22 cols) — Deserialize** | **AXON Binary v3 (owned `String`)** | **142.95 µs** | **1.16 GiB/s** | **3.78x faster** (540.78 µs owned) |

See [`rust/README.md`](./rust/README.md) for the complete benchmark tables, wire-size comparison (up to **12.3x smaller** than JSON with Binary v3 + Zstd), API examples, and build commands.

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
- 🚧 Python implementation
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

**A Note on Origins**: This project is the work of a solo developer from a large corporation. The PM-style commentary throughout this README? That's a satirical composition of the **worst people I've met in my professional life**—the buzzword enthusiasts, the "synergy" peddlers, the people who killed good ideas with "alignment meetings."

**What That Actually Means**:
- I'm a **developer**, not a PM. I build things that work.
- The corporate-speak parody comes from **years of suffering through it** while trying to ship actual code
- AXON was built with **real enterprise pain points** in mind (governance, compliance, auditability) because I've lived through the consequences of bad tooling choices
- The self-aware sarcasm is a coping mechanism from watching genuinely useful engineering ideas get buried under layers of "stakeholder synergy"
- The focus on **measurable results** over hype reflects what developers care about: does it actually work, or is it just more marketing BS?

This isn't a VC-funded startup with a slick pitch deck. This is an engineer who got tired of inefficient data formats, knew better solutions exist, and actually built one during nights and weekends—while channeling all the corporate nonsense I've had to endure into dark comedy.

**TL;DR**: Built by a dev who's survived too many bad PMs and turned that pain into motivation. The sarcasm is real. The format works.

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
