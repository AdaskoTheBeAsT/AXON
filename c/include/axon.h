#ifndef AXON_H
#define AXON_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#ifdef __cplusplus
extern "C" {
#endif

/* =========================================================================
 * Constants & Wire Protocol Tags
 * ========================================================================= */

#define AXON_VERSION_MAJOR 2
#define AXON_VERSION_MINOR 0
#define AXON_VERSION_PATCH 0

/* Columnar Binary v3 header & column flags (wire-compatible with C#, Rust, TS) */
#define AXON_BINARY_VERSION_V3          ((uint8_t)0x03u)
#define AXON_BIN_FLAG_COMPRESSION_MASK  ((uint8_t)0x03u)
#define AXON_BIN_FLAG_HAS_ROW_NULLS     ((uint8_t)0x04u)

#define AXON_BIN_COL_HAS_NULLS          ((uint8_t)0x01u)
#define AXON_BIN_COL_DELTA_ENCODED      ((uint8_t)0x02u)
#define AXON_BIN_COL_UNIFORM_DT_KIND    ((uint8_t)0x04u)
#define AXON_BIN_COL_DT_KIND_SHIFT      3u
#define AXON_BIN_COL_DT_KIND_MASK       ((uint8_t)0x18u)
#define AXON_BIN_COL_WHOLE_SECOND_TICKS ((uint8_t)0x20u)

/* .NET DateTime tick constants (100ns ticks since 0001-01-01T00:00:00) */
#define AXON_TICKS_PER_MS     INT64_C(10000)
#define AXON_TICKS_PER_SEC    INT64_C(10000000)
#define AXON_TICKS_PER_DAY    INT64_C(864000000000)
#define AXON_UNIX_EPOCH_TICKS INT64_C(621355968000000000)
#define AXON_UNIX_EPOCH_SECS  INT64_C(62135596800)

/* =========================================================================
 * Enumerations
 * ========================================================================= */

typedef enum axon_status {
    AXON_OK = 0,
    AXON_ERR_INVALID_ARG = 1,
    AXON_ERR_OOM = 2,
    AXON_ERR_SYNTAX = 3,
    AXON_ERR_UNKNOWN_SCHEMA = 4,
    AXON_ERR_UNKNOWN_TYPE = 5,
    AXON_ERR_TYPE_MISMATCH = 6,
    AXON_ERR_NULL_VIOLATION = 7,
    AXON_ERR_ROW_COUNT_MISMATCH = 8,
    AXON_ERR_COL_COUNT_MISMATCH = 9,
    AXON_ERR_INVALID_BINARY = 10,
    AXON_ERR_UNSUPPORTED_VERSION = 11,
    AXON_ERR_UNSUPPORTED_COMPRESSION = 12,
    AXON_ERR_UNSUPPORTED_KIND = 13,
    AXON_ERR_EOF = 14
} axon_status_t;

typedef enum axon_type {
    AXON_TYPE_STRING = 0,
    AXON_TYPE_INT = 1,
    AXON_TYPE_FLOAT = 2,
    AXON_TYPE_DECIMAL = 3,
    AXON_TYPE_BOOL = 4,
    AXON_TYPE_TIMESTAMP = 5
} axon_type_t;

typedef enum axon_binary_kind {
    AXON_BIN_STRING = 1,
    AXON_BIN_INT32 = 2,
    AXON_BIN_INT64 = 3,
    AXON_BIN_DOUBLE = 4,
    AXON_BIN_FLOAT = 5,
    AXON_BIN_BOOLEAN = 6,
    AXON_BIN_DATETIME = 7,
    AXON_BIN_DECIMAL = 8
} axon_binary_kind_t;

typedef enum axon_dt_kind {
    AXON_DT_UNSPECIFIED = 0,
    AXON_DT_UTC = 1,
    AXON_DT_LOCAL = 2
} axon_dt_kind_t;

/* =========================================================================
 * Core Data Structures
 * ========================================================================= */

/* Length-delimited UTF-8 string (always NUL-terminated when owned by a document). */
typedef struct axon_string {
    const char *data;
    size_t len;
} axon_string_t;

/* 100ns-tick timestamp wire-compatible with .NET DateTime and Rust AxonTimestamp. */
typedef struct axon_timestamp {
    int64_t ticks;
    uint8_t kind; /* axon_dt_kind_t */
} axon_timestamp_t;

typedef struct axon_value {
    axon_type_t type;
    bool is_null;
    union {
        axon_string_t str;
        int64_t i64;
        double f64;
        bool b;
        axon_timestamp_t ts;
    } v;
} axon_value_t;

typedef struct axon_field_def {
    axon_string_t name;
    axon_type_t type;
    bool is_nullable;
    bool is_delta;
    bool has_default;
    bool default_is_null;
    axon_string_t default_raw;
    axon_string_t *dict_values;
    size_t dict_count;
} axon_field_def_t;

typedef struct axon_schema {
    axon_string_t name;
    axon_field_def_t *fields;
    size_t field_count;
    int64_t expected_row_count; /* -1 if unspecified */
    char delimiter;             /* '|', ',', '\t', ';' */
    bool has_base_date;
    axon_timestamp_t base_date;
    uint8_t version;            /* 1 or 2 */
} axon_schema_t;

typedef struct axon_block {
    axon_schema_t schema;
    axon_value_t *cells; /* Row-major flat array: cells[row * col_count + col] */
    bool *row_nulls;     /* Optional length row_count array (NULL if no null rows) */
    size_t row_count;
    size_t col_count;
} axon_block_t;

typedef struct axon_document {
    axon_schema_t *schemas;
    size_t schema_count;
    axon_block_t *blocks;
    size_t block_count;
    void *_arena; /* Internal bump allocator owning all document allocations */
} axon_document_t;

typedef struct axon_buffer {
    uint8_t *data;
    size_t len;
    size_t cap;
} axon_buffer_t;

/* =========================================================================
 * Options
 * ========================================================================= */

typedef struct axon_parse_options {
    bool strict;
} axon_parse_options_t;

typedef struct axon_serialize_options {
    char delimiter;                /* '|' default for v1, ',' default for v2 */
    bool use_curly_braces;         /* false: (...) [C#/Rust canonical], true: {...} */
    bool omit_backtick;            /* false: leading ` [C#/Rust canonical] */
    bool auto_column_defaults;     /* v2: infer majority defaults (=val / =_) */
    bool enable_delta_integers;    /* v2: infer I+ delta columns */
    bool enable_delta_timestamps;  /* v2: infer T+ delta columns & @yyMMdd base */
    bool enable_dictionaries;      /* v2: infer [v0,v1,...] inline string dicts */
    bool enable_repeat_marker;     /* v2: emit ^ repeat-previous-row marker */
    bool omit_default_string_type; /* v2: omit :S on string columns */
    bool omit_trailing_defaults;   /* v2: trim trailing empty/default cells */
} axon_serialize_options_t;

typedef struct axon_binary_options {
    bool use_int32_when_fits; /* Encode Int column as Int32 (2) when all values fit int32_t */
    bool delta_encode_ints;   /* ZigZag+VarInt delta encoding for Int32/Int64 columns */
    bool delta_encode_dates;  /* ZigZag+VarInt delta encoding for DateTime columns */
} axon_binary_options_t;

axon_parse_options_t axon_parse_options_default(void);
axon_serialize_options_t axon_serialize_options_v1(void);
axon_serialize_options_t axon_serialize_options_v2_compact(void);
axon_binary_options_t axon_binary_options_default(void);

/* =========================================================================
 * Primary Parse / Serialize / Binary v3 API
 * ========================================================================= */

/* Parse AXON v1, v2.0, or legacy @schema/@data UTF-8 text into a document. */
axon_status_t axon_parse(
    const char *input,
    size_t input_len,
    const axon_parse_options_t *opts,
    axon_document_t **out_doc);

/* Free a parsed or constructed document and all memory it owns. */
void axon_document_free(axon_document_t *doc);

/* Serialize a block to AXON v1 compact text (appends NUL terminator past len). */
axon_status_t axon_serialize(
    const axon_block_t *block,
    const axon_serialize_options_t *opts,
    axon_buffer_t *out_buf);

/* Serialize a block to AXON v2.0 CompactLlm text (appends NUL terminator past len). */
axon_status_t axon_serialize_v2_compact(
    const axon_block_t *block,
    const axon_serialize_options_t *opts,
    axon_buffer_t *out_buf);

/* Encode a block into AXON Columnar Binary v3 wire format (uncompressed, flags bits 0..1 = 0). */
axon_status_t axon_binary_encode(
    const axon_block_t *block,
    const axon_binary_options_t *opts,
    axon_buffer_t *out_buf);

/* Decode an AXON Columnar Binary v3 payload into a single-block document.
 * Returns AXON_ERR_UNSUPPORTED_COMPRESSION if compression bits (0..1) are non-zero. */
axon_status_t axon_binary_decode(
    const uint8_t *data,
    size_t data_len,
    axon_document_t **out_doc);

/* Free a buffer populated by serialize or binary_encode. */
void axon_buffer_free(axon_buffer_t *buf);

/* Human-readable status string. */
const char *axon_status_str(axon_status_t status);

/* =========================================================================
 * Document Builder & Helper Accessors
 * ========================================================================= */

axon_document_t *axon_document_create(void);

axon_block_t *axon_document_add_block(
    axon_document_t *doc,
    const char *name,
    const axon_field_def_t *fields,
    size_t col_count,
    size_t row_count);

axon_status_t axon_block_set_null(axon_block_t *block, size_t row, size_t col);
axon_status_t axon_block_set_string(
    axon_document_t *doc,
    axon_block_t *block,
    size_t row,
    size_t col,
    const char *s,
    size_t len);
axon_status_t axon_block_set_int(axon_block_t *block, size_t row, size_t col, int64_t val);
axon_status_t axon_block_set_double(axon_block_t *block, size_t row, size_t col, double val);
axon_status_t axon_block_set_bool(axon_block_t *block, size_t row, size_t col, bool val);
axon_status_t axon_block_set_timestamp(
    axon_block_t *block,
    size_t row,
    size_t col,
    axon_timestamp_t ts);
axon_status_t axon_block_set_row_null(
    axon_document_t *doc,
    axon_block_t *block,
    size_t row,
    bool is_null);

const axon_block_t *axon_doc_get_block(const axon_document_t *doc, size_t index);
const axon_block_t *axon_doc_find_block(const axon_document_t *doc, const char *name);
int axon_block_find_col(const axon_block_t *block, const char *col_name);
const axon_value_t *axon_block_get_cell(const axon_block_t *block, size_t row, size_t col);
bool axon_block_is_row_null(const axon_block_t *block, size_t row);

bool axon_value_as_string(const axon_value_t *val, const char **out_str, size_t *out_len);
bool axon_value_as_int(const axon_value_t *val, int64_t *out_val);
bool axon_value_as_double(const axon_value_t *val, double *out_val);
bool axon_value_as_bool(const axon_value_t *val, bool *out_val);
bool axon_value_as_timestamp(const axon_value_t *val, axon_timestamp_t *out_val);

/* =========================================================================
 * Timestamp Utilities
 * ========================================================================= */

axon_timestamp_t axon_timestamp_from_unix_ms(int64_t unix_ms);
int64_t axon_timestamp_to_unix_ms(axon_timestamp_t ts);
axon_timestamp_t axon_timestamp_from_ymd_hms(
    int year,
    int month,
    int day,
    int hour,
    int minute,
    int second,
    int32_t subsec_ticks,
    axon_dt_kind_t kind);
size_t axon_timestamp_format_iso8601(axon_timestamp_t ts, char *out_buf, size_t out_cap);
bool axon_timestamp_parse_iso8601(const char *s, size_t len, axon_timestamp_t *out_ts);

#ifdef __cplusplus
}
#endif

#endif /* AXON_H */
