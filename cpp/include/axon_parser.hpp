#pragma once

#include <algorithm>
#include <cstdint>
#include <map>
#include <optional>
#include <span>
#include <stdexcept>
#include <string>
#include <string_view>
#include <variant>
#include <vector>

namespace axon {

class AxonException : public std::runtime_error {
public:
    using std::runtime_error::runtime_error;
};

enum class AxonType : uint8_t {
    String,
    Integer,
    Float,
    Boolean,
    Timestamp,
    Decimal
};

using AxonValue = std::variant<
    std::monostate,  // null
    std::string,
    int64_t,
    double,
    bool
>;

struct FieldDefinition {
    std::string name;
    AxonType type = AxonType::String;
    bool is_nullable = false;
    bool is_delta = false;
    bool has_default = false;
    std::optional<std::string> default_raw;  // std::nullopt means null default (`=_`)
    std::vector<std::string> dictionary;     // inline dictionary `[v0,v1,...]`
};

struct Schema {
    std::string name;
    std::vector<FieldDefinition> fields;
    int64_t expected_row_count = -1;
    char delimiter = '|';
    std::optional<int64_t> base_date_ticks;  // .NET ticks at midnight UTC (0001-01-01 epoch)
    std::string base_date_str;               // e.g. "250115" or "20250115"
    int version = 1;

    [[nodiscard]] bool has_v2_features() const noexcept {
        if (version >= 2) {
            return true;
        }
        return std::ranges::any_of(fields, [](const FieldDefinition& f) noexcept {
            return f.is_delta || f.has_default || !f.dictionary.empty();
        });
    }
};

struct DataBlock {
    std::string schema_name;
    size_t count = 0;
    std::vector<std::map<std::string, AxonValue>> rows;
    Schema schema;
};

struct ParseResult {
    std::vector<Schema> schemas;
    std::vector<DataBlock> data_blocks;
};

/// Zero-map flat row-major data block for high-throughput workloads.
struct FastDataBlock {
    std::string schema_name;
    size_t count = 0;
    size_t row_count = 0;
    Schema schema;
    std::vector<AxonValue> cells;  // row_count * schema.fields.size()

    [[nodiscard]] size_t col_count() const noexcept {
        return schema.fields.size();
    }

    [[nodiscard]] const AxonValue& at(size_t row, size_t col) const {
        return cells[row * schema.fields.size() + col];
    }

    [[nodiscard]] AxonValue& at(size_t row, size_t col) {
        return cells[row * schema.fields.size() + col];
    }

    [[nodiscard]] DataBlock to_data_block() const;
    static FastDataBlock from_rows(const Schema& schema, const std::vector<std::map<std::string, AxonValue>>& rows);
};

struct FastParseResult {
    std::vector<Schema> schemas;
    std::vector<FastDataBlock> data_blocks;
};

/// Serialization options for AXON v1 and v2.0 text formats.
struct SerializerOptions {
    char delimiter = '|';
    bool use_braces = false;                // false: `Name[N](...)`, true: `Name[N]{...}`
    bool include_backtick = true;           // leading backtick `Name[N]...
    bool include_terminator = true;         // trailing `~` line
    // v2 CompactLlm tuning flags
    bool omit_default_string_type = true;
    bool auto_column_defaults = true;
    bool enable_repeat_marker = true;
    bool enable_delta_integers = true;
    bool enable_column_dictionaries = true;
    bool enable_multi_column_timestamps = true;
    bool omit_trailing_defaults = true;
    size_t min_rows_for_dictionary = 6;
    size_t max_dictionary_entries = 16;

    static SerializerOptions v1_default() noexcept {
        SerializerOptions opt;
        opt.delimiter = '|';
        return opt;
    }

    static SerializerOptions compact_llm() noexcept {
        SerializerOptions opt;
        opt.delimiter = ',';
        return opt;
    }
};

/// High-performance C++20 AXON v1 & v2.0 parser (zero regex, zero stringstream).
class AxonParser {
public:
    /// Parses legacy `@schema`/`@data`, standard v1, and compact v2.0 AXON text.
    static ParseResult parse(std::string_view input, bool strict = false);

    /// Parses AXON text directly into flat row-major `FastDataBlock`s without `std::map` overhead.
    static FastParseResult parse_fast(std::string_view input, bool strict = false);
};

/// High-performance C++20 AXON v1 & v2.0 CompactLlm serializer.
class AxonSerializer {
public:
    /// Serializes rows into standard AXON v1 text format.
    static std::string serialize(
        const Schema& schema,
        const std::vector<std::map<std::string, AxonValue>>& rows,
        const SerializerOptions& options = SerializerOptions::v1_default()
    );

    /// Serializes a flat `FastDataBlock` into standard AXON v1 text format.
    static std::string serialize(
        const Schema& schema,
        const FastDataBlock& block,
        const SerializerOptions& options = SerializerOptions::v1_default()
    );

    /// Serializes rows into AXON v2.0 CompactLlm format (auto `@yyMMdd`, `I+`, `T+`, `[dict]`, `=default`, `^`).
    static std::string serialize_compact_llm(
        const Schema& schema,
        const std::vector<std::map<std::string, AxonValue>>& rows,
        const SerializerOptions& options = SerializerOptions::compact_llm()
    );

    /// Serializes a flat `FastDataBlock` into AXON v2.0 CompactLlm format.
    static std::string serialize_compact_llm(
        const Schema& schema,
        const FastDataBlock& block,
        const SerializerOptions& options = SerializerOptions::compact_llm()
    );
};

// ============================================================================
// Columnar Binary v3 (100% wire-compatible with C#, Rust, TypeScript, C)
// ============================================================================

inline constexpr uint8_t BINARY_VERSION_V3 = 0x03;
inline constexpr uint8_t BINARY_FLAG_COMPRESSION_MASK = 0x03;
inline constexpr uint8_t BINARY_FLAG_HAS_ROW_NULLS = 0x04;
inline constexpr uint8_t BINARY_FLAG_AOT_AXON_FRAME = 0x08;

inline constexpr uint8_t COL_FLAG_HAS_NULLS = 0x01;
inline constexpr uint8_t COL_FLAG_DELTA_ENCODED = 0x02;
inline constexpr uint8_t COL_FLAG_UNIFORM_DT_KIND = 0x04;
inline constexpr uint8_t COL_FLAG_DT_KIND_SHIFT = 3;
inline constexpr uint8_t COL_FLAG_WHOLE_SECOND_TICKS = 0x20;

enum class BinaryCompression : uint8_t {
    None = 0,
    Brotli = 1,
    GZip = 2,
    Zstandard = 3
};

enum class BinaryTypeKind : uint8_t {
    String = 1,
    Int32 = 2,
    Int64 = 3,
    Double = 4,
    Float = 5,
    Boolean = 6,
    DateTime = 7,
    Decimal = 8,
    Int16 = 9,
    Byte = 10,
    SByte = 11,
    UInt32 = 12,
    UInt64 = 13,
    UInt16 = 14,
    Char = 15,
    Guid = 16,
    DateTimeOffset = 17,
    DateOnly = 18,
    TimeOnly = 19,
    TimeSpan = 20,
    Half = 21
};

struct BinaryEncodeOptions {
    bool delta_encode_integers = true;
    bool delta_encode_timestamps = true;
    bool compact_int32 = false;  // When true, emits BinaryTypeKind::Int32 if all values fit in int32_t
};

struct BinaryDecodeResult {
    Schema schema;
    DataBlock data_block;
};

class AxonBinarySerializer {
public:
    /// Encodes a schema + row maps into AXON Columnar Binary v3.
    static std::vector<uint8_t> encode(
        const Schema& schema,
        const std::vector<std::map<std::string, AxonValue>>& rows,
        const BinaryEncodeOptions& options = {}
    );

    /// Encodes a schema + flat `FastDataBlock` into AXON Columnar Binary v3.
    static std::vector<uint8_t> encode(
        const Schema& schema,
        const FastDataBlock& block,
        const BinaryEncodeOptions& options = {}
    );

    /// Decodes AXON Columnar Binary v3 into `Schema` + `DataBlock`.
    static BinaryDecodeResult decode(std::span<const uint8_t> data);

    /// Decodes AXON Columnar Binary v3 directly into flat row-major `FastDataBlock`.
    static FastDataBlock decode_fast(std::span<const uint8_t> data);
};

// ============================================================================
// High-performance Timestamp utilities (.NET 100ns ticks, 0001-01-01 epoch)
// ============================================================================

namespace time {

inline constexpr int64_t TICKS_PER_MILLISECOND = 10'000LL;
inline constexpr int64_t TICKS_PER_SECOND = 10'000'000LL;
inline constexpr int64_t TICKS_PER_DAY = 864'000'000'000LL;
inline constexpr int64_t UNIX_EPOCH_SECONDS = 62'135'596'800LL;
inline constexpr int64_t UNIX_EPOCH_TICKS = 621'355'968'000'000'000LL;

struct ParsedTimestamp {
    int64_t ticks = 0;  // 100ns ticks since 0001-01-01T00:00:00
    uint8_t kind = 1;   // 0=Unspecified, 1=Utc, 2=Local
};

struct CivilDate {
    int year = 1;
    int month = 1;
    int day = 1;
};

[[nodiscard]] int64_t days_from_civil_0001(int year, int month, int day) noexcept;
[[nodiscard]] CivilDate civil_from_days_0001(int64_t days) noexcept;
[[nodiscard]] bool is_valid_ymd(int year, int month, int day) noexcept;

[[nodiscard]] bool try_parse_base_date(std::string_view sv, int64_t& out_day_ticks) noexcept;
[[nodiscard]] bool try_parse_iso8601(std::string_view sv, ParsedTimestamp& out) noexcept;
[[nodiscard]] bool try_parse_timestamp(std::string_view sv, std::optional<int64_t> base_date_ticks, ParsedTimestamp& out) noexcept;

/// Formats a ParsedTimestamp as ISO-8601 into `buf` (must have >= 32 bytes). Returns bytes written.
[[nodiscard]] size_t format_iso8601_into(ParsedTimestamp ts, char* buf) noexcept;
[[nodiscard]] std::string format_iso8601(ParsedTimestamp ts);

} // namespace time

} // namespace axon
