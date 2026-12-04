//! # AXON v2.0 for Rust
//!
//! Ultra-fast, SIMD-accelerated, zero-copy serializer, parser, and columnar Binary v3 codec
//! for the **AXON** (AI eXpress Object Notation) v1.0 & v2.0 format.
//!
//! ## Performance Architecture
//! - **Hardware SIMD Bitmask Row Splitting** (`AVX2` 32 B/iter, `SSE2`/`NEON` 16 B/iter, `SWAR` 8 B/iter)
//! - **Fused Single-Pass SIMD String Escape Check + Copy** (`AVX2`/`SSE2`)
//! - **Zero-Copy Borrowed Deserialization** (`&'a str` / `Cow<'a, str>` fields with zero string heap allocations)
//! - **Compile-Time `#[derive(AxonRow)]` Code Generation** with const-generic delimiter specialization (`|`, `,`, `\t`)
//! - **SWAR 8-Byte Integer Parsing**, **Paired 2-Digit Lookup Formatting**, **`ryu`** + **`fast-float2`**, and **O(1) Civil-Date ISO-8601**
//! - **100% Wire-Compatible AXON v2.0 (`CompactLlm`)** + **Columnar Binary v3** + **Zstandard / GZip**

pub mod binary;
pub mod compression;
pub mod error;
pub mod fast_num;
pub mod fast_time;
pub mod parser;
pub mod reader;
pub mod simd;
pub mod traits;
pub mod types;
pub mod v2;
pub mod writer;

#[cfg(feature = "derive")]
pub use axon_derive::AxonRow;

pub use crate::compression::{
    compress, compress_gzip, compress_zstd, decompress, decompress_gzip, decompress_zstd,
};
#[cfg(feature = "zstd")]
pub use crate::compression::{
    compress_zstd_with_dict, decompress_zstd_with_dict, train_zstd_dictionary,
};
pub use crate::error::{AxonError, Result};
pub use crate::parser::{for_each_row, parse, parse_borrowed, parse_borrowed_bytes};
pub use crate::traits::{
    AxonColumnar, AxonField, AxonRead, AxonWrite, deserialize_binary, deserialize_binary_borrowed,
    deserialize_rows, deserialize_rows_borrowed, deserialize_rows_borrowed_bytes,
    deserialize_rows_bytes, deserialize_zstd, serialize_binary, serialize_binary_compressed,
    serialize_rows, serialize_rows_into, serialize_rows_named_into, serialize_rows_to_string,
    serialize_rows_with_options, serialize_zstd,
};
pub use crate::types::{
    AxonDecimal, AxonOptions, AxonTimestamp, AxonType, AxonValue, BorrowedDataBlock,
    BorrowedDocument, BorrowedValue, CompressionAlgorithm, DataBlock, Delimiter, FieldDefinition,
    ParseResult, Schema, TimestampKind,
};
