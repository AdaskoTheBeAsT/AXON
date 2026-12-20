#define _CRT_SECURE_NO_WARNINGS
#include "axon.h"

#include <ctype.h>
#include <errno.h>
#include <limits.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* =========================================================================
 * Internal Bump Arena Allocator
 * ========================================================================= */

#define AXON_ARENA_DEFAULT_CHUNK ((size_t)65536)

typedef struct axon_arena_chunk {
    struct axon_arena_chunk *next;
    size_t used;
    size_t cap;
    uint8_t data[];
} axon_arena_chunk_t;

typedef struct axon_arena {
    axon_arena_chunk_t *head;
} axon_arena_t;

static axon_arena_t *arena_create(void) {
    axon_arena_t *a = (axon_arena_t *)calloc(1, sizeof(axon_arena_t));
    return a;
}

static void arena_destroy(axon_arena_t *a) {
    if (!a) return;
    axon_arena_chunk_t *c = a->head;
    while (c) {
        axon_arena_chunk_t *next = c->next;
        free(c);
        c = next;
    }
    free(a);
}

static void *arena_alloc(axon_arena_t *a, size_t size) {
    if (!a) return NULL;
    if (size == 0) size = 1;
    size_t aligned = (size + 7u) & ~(size_t)7u;

    if (a->head && (a->head->cap - a->head->used) >= aligned) {
        void *p = a->head->data + a->head->used;
        a->head->used += aligned;
        return p;
    }

    size_t chunk_cap = AXON_ARENA_DEFAULT_CHUNK;
    if (aligned > chunk_cap) chunk_cap = aligned;

    axon_arena_chunk_t *c = (axon_arena_chunk_t *)malloc(sizeof(axon_arena_chunk_t) + chunk_cap);
    if (!c) return NULL;
    c->next = a->head;
    c->used = aligned;
    c->cap = chunk_cap;
    a->head = c;
    return c->data;
}

static void *arena_calloc(axon_arena_t *a, size_t count, size_t elem_size) {
    if (count > 0 && elem_size > SIZE_MAX / count) return NULL;
    size_t total = count * elem_size;
    void *p = arena_alloc(a, total);
    if (p) memset(p, 0, total);
    return p;
}

static axon_string_t arena_strdup_len(axon_arena_t *a, const char *s, size_t len) {
    axon_string_t out = { NULL, 0 };
    char *copy = (char *)arena_alloc(a, len + 1);
    if (!copy) return out;
    if (len > 0 && s) memcpy(copy, s, len);
    copy[len] = '\0';
    out.data = copy;
    out.len = len;
    return out;
}

/* =========================================================================
 * Dynamic Byte Buffer
 * ========================================================================= */

static bool buf_reserve(axon_buffer_t *b, size_t add) {
    if (add > SIZE_MAX - b->len - 1) return false;
    size_t need = b->len + add + 1; /* +1 spare byte for NUL terminator */
    if (need <= b->cap) return true;
    size_t new_cap = b->cap ? b->cap * 2 : 512;
    while (new_cap < need) {
        if (new_cap > SIZE_MAX / 2) {
            new_cap = need;
            break;
        }
        new_cap *= 2;
    }
    uint8_t *p = (uint8_t *)realloc(b->data, new_cap);
    if (!p) return false;
    b->data = p;
    b->cap = new_cap;
    return true;
}

static bool buf_put_byte(axon_buffer_t *b, uint8_t ch) {
    if (!buf_reserve(b, 1)) return false;
    b->data[b->len++] = ch;
    return true;
}

static bool buf_put_bytes(axon_buffer_t *b, const void *src, size_t len) {
    if (len == 0) return true;
    if (!buf_reserve(b, len)) return false;
    memcpy(b->data + b->len, src, len);
    b->len += len;
    return true;
}

static bool buf_put_cstr(axon_buffer_t *b, const char *s) {
    return buf_put_bytes(b, s, strlen(s));
}

static void buf_nul_terminate(axon_buffer_t *b) {
    if (b->data && b->cap > b->len) {
        b->data[b->len] = '\0';
    } else if (buf_reserve(b, 1)) {
        b->data[b->len] = '\0';
    }
}

void axon_buffer_free(axon_buffer_t *buf) {
    if (!buf) return;
    free(buf->data);
    buf->data = NULL;
    buf->len = 0;
    buf->cap = 0;
}

/* Fast 2-digit paired LUT integer formatting */
static const char AXON_DIGITS200[201] =
    "00010203040506070809"
    "10111213141516171819"
    "20212223242526272829"
    "30313233343536373839"
    "40414243444546474849"
    "50515253545556575859"
    "60616263646566676869"
    "70717273747576777879"
    "80818283848586878889"
    "90919293949596979899";

static size_t format_i64_raw(int64_t value, char out[32]) {
    char tmp[32];
    char *p = tmp + sizeof(tmp);
    uint64_t u;
    bool neg = value < 0;
    if (neg) {
        u = (uint64_t)(-(value + 1)) + 1u;
    } else {
        u = (uint64_t)value;
    }
    while (u >= 100u) {
        uint64_t q = u / 100u;
        uint32_t r = (uint32_t)(u - q * 100u);
        u = q;
        p -= 2;
        p[0] = AXON_DIGITS200[r * 2];
        p[1] = AXON_DIGITS200[r * 2 + 1];
    }
    if (u >= 10u) {
        p -= 2;
        p[0] = AXON_DIGITS200[u * 2];
        p[1] = AXON_DIGITS200[u * 2 + 1];
    } else {
        *--p = (char)('0' + u);
    }
    if (neg) *--p = '-';
    size_t len = (size_t)((tmp + sizeof(tmp)) - p);
    memcpy(out, p, len);
    return len;
}

static bool buf_put_i64(axon_buffer_t *b, int64_t v) {
    char tmp[32];
    size_t n = format_i64_raw(v, tmp);
    return buf_put_bytes(b, tmp, n);
}

static bool buf_put_f64(axon_buffer_t *b, double v) { /* NOSONAR - S3776 */
    char tmp[64];
    if (isnan(v)) return buf_put_cstr(b, "NaN");
    if (isinf(v)) return buf_put_cstr(b, v < 0 ? "-Infinity" : "Infinity");
    /* Fast path for exact integers and 1-2 decimal place values (avoids locale-locked snprintf) */
    if (v >= -1e13 && v <= 1e13) {
        double scaled = v * 100.0;
        double rounded = (scaled >= 0.0) ? floor(scaled + 0.5) : ceil(scaled - 0.5);
        if (fabs(scaled - rounded) < 1e-9 && (rounded / 100.0) == v) {
            int64_t cents = (int64_t)rounded;
            bool neg = cents < 0;
            uint64_t u = neg ? (uint64_t)(-(cents + 1)) + 1u : (uint64_t)cents;
            uint64_t whole = u / 100u;
            uint32_t frac = (uint32_t)(u % 100u);
            size_t pos = 0;
            if (neg && (whole > 0 || frac > 0)) tmp[pos++] = '-';
            pos += format_i64_raw((int64_t)whole, tmp + pos);
            if (frac != 0) {
                tmp[pos++] = '.';
                tmp[pos++] = AXON_DIGITS200[frac * 2];
                char d2 = AXON_DIGITS200[frac * 2 + 1];
                if (d2 != '0') tmp[pos++] = d2; /* NOSONAR - S134 */
            }
            return buf_put_bytes(b, tmp, pos);
        }
    }
    int n = snprintf(tmp, sizeof(tmp), "%.15g", v);
    if (n < 0) return false;
    return buf_put_bytes(b, tmp, (size_t)n);
}

static bool buf_put_varu32(axon_buffer_t *b, uint32_t v) {
    uint8_t tmp[5];
    size_t n = 0;
    while (v >= 0x80u) {
        tmp[n++] = (uint8_t)((v & 0x7Fu) | 0x80u);
        v >>= 7;
    }
    tmp[n++] = (uint8_t)v;
    return buf_put_bytes(b, tmp, n);
}

static bool buf_put_varu64(axon_buffer_t *b, uint64_t v) {
    uint8_t tmp[10];
    size_t n = 0;
    while (v >= 0x80u) {
        tmp[n++] = (uint8_t)((v & 0x7Fu) | 0x80u);
        v >>= 7;
    }
    tmp[n++] = (uint8_t)v;
    return buf_put_bytes(b, tmp, n);
}

static bool buf_put_zigzag32(axon_buffer_t *b, int32_t v) {
    uint32_t zz = ((uint32_t)v << 1) ^ (uint32_t)(v >> 31);
    return buf_put_varu32(b, zz);
}

static bool buf_put_zigzag64(axon_buffer_t *b, int64_t v) {
    uint64_t zz = ((uint64_t)v << 1) ^ (uint64_t)(v >> 63);
    return buf_put_varu64(b, zz);
}

static bool buf_put_le32(axon_buffer_t *b, uint32_t v) {
    uint8_t tmp[4];
    tmp[0] = (uint8_t)(v & 0xFFu);
    tmp[1] = (uint8_t)((v >> 8) & 0xFFu);
    tmp[2] = (uint8_t)((v >> 16) & 0xFFu);
    tmp[3] = (uint8_t)((v >> 24) & 0xFFu);
    return buf_put_bytes(b, tmp, 4);
}

static bool buf_put_le64(axon_buffer_t *b, uint64_t v) {
    uint8_t tmp[8];
    for (int i = 0; i < 8; i++) tmp[i] = (uint8_t)((v >> (i * 8)) & 0xFFu);
    return buf_put_bytes(b, tmp, 8);
}

static bool buf_put_bin_str(axon_buffer_t *b, const char *s, size_t len) {
    if (len > UINT32_MAX) return false;
    if (!buf_put_varu32(b, (uint32_t)len)) return false;
    return buf_put_bytes(b, s, len);
}

/* =========================================================================
 * Options & Status Helpers
 * ========================================================================= */

axon_parse_options_t axon_parse_options_default(void) {
    axon_parse_options_t o;
    o.strict = false;
    return o;
}

axon_serialize_options_t axon_serialize_options_v1(void) {
    axon_serialize_options_t o;
    memset(&o, 0, sizeof(o));
    o.delimiter = '|';
    return o;
}

axon_serialize_options_t axon_serialize_options_v2_compact(void) {
    axon_serialize_options_t o;
    memset(&o, 0, sizeof(o));
    o.delimiter = ',';
    o.auto_column_defaults = true;
    o.enable_delta_integers = true;
    o.enable_delta_timestamps = true;
    o.enable_dictionaries = true;
    o.enable_repeat_marker = true;
    o.omit_default_string_type = true;
    o.omit_trailing_defaults = true;
    return o;
}

axon_binary_options_t axon_binary_options_default(void) {
    axon_binary_options_t o;
    o.use_int32_when_fits = true;
    o.delta_encode_ints = true;
    o.delta_encode_dates = true;
    return o;
}

const char *axon_status_str(axon_status_t status) {
    switch (status) {
        case AXON_OK: return "OK";
        case AXON_ERR_INVALID_ARG: return "Invalid argument";
        case AXON_ERR_OOM: return "Out of memory";
        case AXON_ERR_SYNTAX: return "Syntax error";
        case AXON_ERR_UNKNOWN_SCHEMA: return "Unknown schema";
        case AXON_ERR_UNKNOWN_TYPE: return "Unknown type code";
        case AXON_ERR_TYPE_MISMATCH: return "Type mismatch";
        case AXON_ERR_NULL_VIOLATION: return "Null value in non-nullable field";
        case AXON_ERR_ROW_COUNT_MISMATCH: return "Row count mismatch";
        case AXON_ERR_COL_COUNT_MISMATCH: return "Column count mismatch";
        case AXON_ERR_INVALID_BINARY: return "Invalid binary payload";
        case AXON_ERR_UNSUPPORTED_VERSION: return "Unsupported binary version";
        case AXON_ERR_UNSUPPORTED_COMPRESSION: return "Unsupported binary compression";
        case AXON_ERR_UNSUPPORTED_KIND: return "Unsupported binary column kind";
        case AXON_ERR_EOF: return "Unexpected end of input";
        default: return "Unknown error";
    }
}

/* =========================================================================
 * Timestamp Utilities (Howard Hinnant O(1) Civil Calendar)
 * ========================================================================= */

static int64_t days_from_civil(int y, unsigned m, unsigned d) {
    y -= (m <= 2) ? 1 : 0;
    const int era = (y >= 0 ? y : y - 399) / 400;
    const unsigned yoe = (unsigned)(y - era * 400);
    const unsigned doy = (153u * (m + (m > 2 ? (unsigned)-3 : 9u)) + 2u) / 5u + d - 1u;
    const unsigned doe = yoe * 365u + yoe / 4u - yoe / 100u + doy;
    return (int64_t)era * 146097 + (int64_t)doe - 719468;
}

static void civil_from_days(int64_t z, int *out_y, int *out_m, int *out_d) {
    z += 719468;
    const int64_t era = (z >= 0 ? z : z - 146096) / 146097;
    const uint64_t doe = (uint64_t)(z - era * 146097);
    const uint64_t yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    const int64_t y = (int64_t)yoe + era * 400;
    const uint64_t doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    const uint64_t mp = (5 * doy + 2) / 153;
    const uint64_t d = doy - (153 * mp + 2) / 5 + 1;
    const uint64_t m = mp + (mp < 10 ? 3 : (uint64_t)-9);
    *out_y = (int)(y + (m <= 2 ? 1 : 0));
    *out_m = (int)m;
    *out_d = (int)d;
}

axon_timestamp_t axon_timestamp_from_unix_ms(int64_t unix_ms) {
    axon_timestamp_t ts;
    ts.ticks = unix_ms * AXON_TICKS_PER_MS + AXON_UNIX_EPOCH_TICKS;
    ts.kind = (uint8_t)AXON_DT_UTC;
    return ts;
}

int64_t axon_timestamp_to_unix_ms(axon_timestamp_t ts) {
    int64_t rel = ts.ticks - AXON_UNIX_EPOCH_TICKS;
    if (rel >= 0) return rel / AXON_TICKS_PER_MS;
    return (rel - (AXON_TICKS_PER_MS - 1)) / AXON_TICKS_PER_MS;
}

axon_timestamp_t axon_timestamp_from_ymd_hms( /* NOSONAR - S107 */
    int year,
    int month,
    int day,
    int hour,
    int minute,
    int second,
    int32_t subsec_ticks,
    axon_dt_kind_t kind) {
    int64_t days = days_from_civil(year, (unsigned)month, (unsigned)day);
    int64_t secs = days * INT64_C(86400) + (int64_t)hour * 3600 + (int64_t)minute * 60 + (int64_t)second;
    axon_timestamp_t ts;
    ts.ticks = (secs + AXON_UNIX_EPOCH_SECS) * AXON_TICKS_PER_SEC + (int64_t)subsec_ticks;
    ts.kind = (uint8_t)kind;
    return ts;
}

static void timestamp_to_parts( /* NOSONAR - S107 */
    axon_timestamp_t ts,
    int *year, int *month, int *day,
    int *hour, int *minute, int *second,
    int32_t *subsec_ticks) {
    int64_t total_ticks = ts.ticks - AXON_UNIX_EPOCH_TICKS;
    int64_t total_secs = total_ticks / AXON_TICKS_PER_SEC;
    int64_t rem_ticks = total_ticks % AXON_TICKS_PER_SEC;
    if (rem_ticks < 0) {
        rem_ticks += AXON_TICKS_PER_SEC;
        total_secs -= 1;
    }
    int64_t days = total_secs / 86400;
    int64_t sec_of_day = total_secs % 86400;
    if (sec_of_day < 0) {
        sec_of_day += 86400;
        days -= 1;
    }
    civil_from_days(days, year, month, day);
    *hour = (int)(sec_of_day / 3600);
    *minute = (int)((sec_of_day % 3600) / 60);
    *second = (int)(sec_of_day % 60);
    *subsec_ticks = (int32_t)rem_ticks;
}

static void put_2digits(char *dst, int v) {
    dst[0] = AXON_DIGITS200[v * 2];
    dst[1] = AXON_DIGITS200[v * 2 + 1];
}

size_t axon_timestamp_format_iso8601(axon_timestamp_t ts, char *out_buf, size_t out_cap) {
    int y;
    int mo;
    int d;
    int h;
    int mi;
    int s;
    int32_t sub;
    timestamp_to_parts(ts, &y, &mo, &d, &h, &mi, &s, &sub);
    char tmp[40];
    if (y < 0) y = 0;
    if (y > 9999) y = 9999;
    put_2digits(tmp + 0, y / 100);
    put_2digits(tmp + 2, y % 100);
    tmp[4] = '-';
    put_2digits(tmp + 5, mo);
    tmp[7] = '-';
    put_2digits(tmp + 8, d);
    tmp[10] = 'T';
    put_2digits(tmp + 11, h);
    tmp[13] = ':';
    put_2digits(tmp + 14, mi);
    tmp[16] = ':';
    put_2digits(tmp + 17, s);
    size_t pos = 19;
    if (sub > 0) {
        tmp[pos++] = '.';
        char frac[8];
        int32_t v = sub;
        for (int i = 6; i >= 0; i--) {
            frac[i] = (char)('0' + (v % 10));
            v /= 10;
        }
        int end = 7;
        while (end > 3 && frac[end - 1] == '0') end--;
        memcpy(tmp + pos, frac, (size_t)end);
        pos += (size_t)end;
    }
    if (ts.kind == (uint8_t)AXON_DT_UTC) {
        tmp[pos++] = 'Z';
    }
    if (out_buf && out_cap > 0) {
        size_t copy = pos < out_cap - 1 ? pos : out_cap - 1;
        memcpy(out_buf, tmp, copy);
        out_buf[copy] = '\0';
    }
    return pos;
}

static bool parse_uint_digits(const char *s, size_t n, int *out) {
    int v = 0;
    for (size_t i = 0; i < n; i++) {
        unsigned char c = (unsigned char)s[i];
        if (c < '0' || c > '9') return false;
        v = v * 10 + (c - '0');
    }
    *out = v;
    return true;
}

static bool parse_i64_strict(const char *s, size_t len, int64_t *out) {
    if (!s || len == 0) return false;
    size_t i = 0;
    bool neg = false;
    if (s[i] == '-') {
        neg = true;
        i++;
    } else if (s[i] == '+') {
        i++;
    }
    if (i >= len) return false;
    uint64_t acc = 0;
    uint64_t limit = neg ? ((uint64_t)INT64_MAX + 1u) : (uint64_t)INT64_MAX;
    for (; i < len; i++) {
        unsigned char c = (unsigned char)s[i];
        if (c < '0' || c > '9') return false;
        uint64_t d = (uint64_t)(c - '0');
        if (acc > (limit - d) / 10u) return false;
        acc = acc * 10u + d;
    }
    if (neg) {
        if (acc == (uint64_t)INT64_MAX + 1u) *out = INT64_MIN;
        else *out = -(int64_t)acc;
    } else {
        *out = (int64_t)acc;
    }
    return true;
}

static const double AXON_POW10[16] = {
    1.0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7,
    1e8, 1e9, 1e10, 1e11, 1e12, 1e13, 1e14, 1e15
};

static bool parse_f64_strict(const char *s, size_t len, double *out) { /* NOSONAR - S3776 */
    if (!s || len == 0) return false;
    /* Fast IEEE-754 exact path for <= 15 digit fixed decimals (no exponent) */
    if (len <= 18) {
        size_t i = 0;
        bool neg = false;
        if (s[0] == '-') { neg = true; i = 1; }
        else if (s[0] == '+') { i = 1; }
        uint64_t mant = 0;
        unsigned digits = 0;
        unsigned frac = 0;
        bool seen_dot = false;
        bool fast_ok = (i < len);
        for (; i < len; i++) { /* NOSONAR - S924 */
            unsigned char c = (unsigned char)s[i];
            if (c >= '0' && c <= '9') {
                if (digits < 15) { /* NOSONAR - S134 */
                    mant = mant * 10u + (uint64_t)(c - '0');
                    digits++;
                    if (seen_dot) frac++;
                } else {
                    fast_ok = false;
                    break;
                }
            } else if (c == '.' && !seen_dot) {
                seen_dot = true;
            } else {
                fast_ok = false;
                break;
            }
        }
        if (fast_ok && digits > 0 && frac <= 15) {
            double v = (frac == 0) ? (double)mant : ((double)mant / AXON_POW10[frac]);
            *out = neg ? -v : v;
            return true;
        }
    }
    if (len == 3 && memcmp(s, "NaN", 3) == 0) { *out = NAN; return true; }
    if (len == 8 && memcmp(s, "Infinity", 8) == 0) { *out = INFINITY; return true; }
    if (len == 9 && memcmp(s, "-Infinity", 9) == 0) { *out = -INFINITY; return true; }
    char stack_buf[64];
    char *buf = stack_buf;
    if (len >= sizeof(stack_buf)) {
        buf = (char *)malloc(len + 1);
        if (!buf) return false;
    }
    memcpy(buf, s, len);
    buf[len] = '\0';
    errno = 0;
    char *end = NULL;
    double v = strtod(buf, &end);
    bool ok = (end == buf + len) && (errno != ERANGE || isinf(v) || v == 0.0);
    if (buf != stack_buf) free(buf);
    if (!ok) return false;
    *out = v;
    return true;
}

bool axon_timestamp_parse_iso8601(const char *s, size_t len, axon_timestamp_t *out_ts) { /* NOSONAR - S3776 */
    if (!s || !out_ts || len < 10) return false;
    int y;
    int mo;
    int d;
    if (s[4] != '-' || s[7] != '-') return false;
    if (!parse_uint_digits(s + 0, 4, &y) ||
        !parse_uint_digits(s + 5, 2, &mo) ||
        !parse_uint_digits(s + 8, 2, &d)) return false;
    if (mo < 1 || mo > 12 || d < 1 || d > 31) return false;

    int h = 0;
    int mi = 0;
    int sec = 0;
    int32_t sub = 0;
    axon_dt_kind_t kind = AXON_DT_UNSPECIFIED;
    int tz_offset_secs = 0;
    bool has_tz = false;

    if (len == 10) {
        *out_ts = axon_timestamp_from_ymd_hms(y, mo, d, 0, 0, 0, 0, AXON_DT_UTC);
        return true;
    }
    if (len < 19 || (s[10] != 'T' && s[10] != 't' && s[10] != ' ')) return false;
    if (s[13] != ':' || s[16] != ':') return false;
    if (!parse_uint_digits(s + 11, 2, &h) ||
        !parse_uint_digits(s + 14, 2, &mi) ||
        !parse_uint_digits(s + 17, 2, &sec)) return false;
    if (h > 23 || mi > 59 || sec > 59) return false;

    size_t pos = 19;
    if (pos < len && s[pos] == '.') {
        pos++;
        int scale = 1000000;
        size_t digits = 0;
        while (pos < len && s[pos] >= '0' && s[pos] <= '9') {
            if (scale > 0) {
                sub += (int32_t)(s[pos] - '0') * scale;
                scale /= 10;
            }
            pos++;
            digits++;
        }
        if (digits == 0) return false;
    }

    if (pos < len) {
        if (s[pos] == 'Z' || s[pos] == 'z') {
            kind = AXON_DT_UTC;
            pos++;
        } else if (s[pos] == '+' || s[pos] == '-') {
            int sign = (s[pos] == '-') ? -1 : 1;
            pos++;
            int tzh = 0;
            int tzm = 0;
            if (pos + 5 == len && s[pos + 2] == ':') {
                if (!parse_uint_digits(s + pos, 2, &tzh) || !parse_uint_digits(s + pos + 3, 2, &tzm)) return false; /* NOSONAR - S134 */
                pos += 5;
            } else if (pos + 4 == len) {
                if (!parse_uint_digits(s + pos, 2, &tzh) || !parse_uint_digits(s + pos + 2, 2, &tzm)) return false; /* NOSONAR - S134 */
                pos += 4;
            } else {
                return false;
            }
            if (tzh > 23 || tzm > 59) return false;
            tz_offset_secs = sign * (tzh * 3600 + tzm * 60);
            has_tz = true;
            kind = AXON_DT_UTC;
        }
    }
    if (pos != len) return false;

    axon_timestamp_t ts = axon_timestamp_from_ymd_hms(y, mo, d, h, mi, sec, sub, kind);
    if (has_tz) {
        ts.ticks -= (int64_t)tz_offset_secs * AXON_TICKS_PER_SEC;
    }
    *out_ts = ts;
    return true;
}

static bool parse_base_date(const char *s, size_t len, axon_timestamp_t *out) {
    int y;
    int m;
    int d;
    if (len == 6) {
        if (!parse_uint_digits(s, 2, &y) || !parse_uint_digits(s + 2, 2, &m) || !parse_uint_digits(s + 4, 2, &d))
            return false;
        y += 2000;
    } else if (len == 8) {
        if (!parse_uint_digits(s, 4, &y) || !parse_uint_digits(s + 4, 2, &m) || !parse_uint_digits(s + 6, 2, &d))
            return false;
    } else if (len == 10 && s[4] == '-' && s[7] == '-') {
        if (!parse_uint_digits(s, 4, &y) || !parse_uint_digits(s + 5, 2, &m) || !parse_uint_digits(s + 8, 2, &d))
            return false;
    } else {
        return false;
    }
    if (m < 1 || m > 12 || d < 1 || d > 31) return false;
    *out = axon_timestamp_from_ymd_hms(y, m, d, 0, 0, 0, 0, AXON_DT_UTC);
    return true;
}

static bool parse_compact_timestamp( /* NOSONAR - S3776 */
    const char *s, size_t len,
    bool has_base, axon_timestamp_t base_date,
    axon_timestamp_t *out) {
    if (len == 0) return false;

    /* Full ISO-8601 */
    if (len >= 10 && s[4] == '-' && s[7] == '-') {
        return axon_timestamp_parse_iso8601(s, len, out);
    }

    /* Compact HH:mm:ss[.fff] relative to base_date */
    if (has_base && len >= 8 && s[2] == ':' && s[5] == ':') {
        int h;
        int mi;
        int sec;
        if (!parse_uint_digits(s, 2, &h) || !parse_uint_digits(s + 3, 2, &mi) || !parse_uint_digits(s + 6, 2, &sec))
            return false;
        if (h > 23 || mi > 59 || sec > 59) return false;
        int32_t sub = 0;
        size_t pos = 8;
        if (pos < len && s[pos] == '.') {
            pos++;
            int scale = 1000000;
            while (pos < len && s[pos] >= '0' && s[pos] <= '9') {
                if (scale > 0) { sub += (int32_t)(s[pos] - '0') * scale; scale /= 10; } /* NOSONAR - S134 */
                pos++;
            }
        }
        if (pos < len && (s[pos] == 'Z' || s[pos] == 'z')) pos++;
        if (pos != len) return false;
        out->ticks = base_date.ticks + ((int64_t)h * 3600 + (int64_t)mi * 60 + sec) * AXON_TICKS_PER_SEC + sub;
        out->kind = (uint8_t)AXON_DT_UTC;
        return true;
    }

    /* Compact days+sec or days relative to base_date (C# / Rust v2 format) */
    if (has_base) {
        const char *plus = (const char *)memchr(s, '+', len);
        if (plus && plus > s) {
            int64_t days = 0;
            int64_t secs = 0;
            size_t dlen = (size_t)(plus - s);
            size_t slen = len - dlen - 1;
            if (parse_i64_strict(s, dlen, &days) && parse_i64_strict(plus + 1, slen, &secs)) {
                out->ticks = base_date.ticks + days * AXON_TICKS_PER_DAY + secs * AXON_TICKS_PER_SEC;
                out->kind = (uint8_t)AXON_DT_UTC;
                return true;
            }
        }
        if (len != 12 && len != 6) {
            int64_t days = 0;
            if (parse_i64_strict(s, len, &days)) {
                out->ticks = base_date.ticks + days * AXON_TICKS_PER_DAY;
                out->kind = (uint8_t)AXON_DT_UTC;
                return true;
            }
        }
    }

    /* Compact yyMMddHHmmss (12 digits) or yyMMdd (6 digits) */
    if (len == 12) {
        int y;
        int mo;
        int d;
        int h;
        int mi;
        int sec;
        if (parse_uint_digits(s, 2, &y) && parse_uint_digits(s + 2, 2, &mo) &&
            parse_uint_digits(s + 4, 2, &d) && parse_uint_digits(s + 6, 2, &h) &&
            parse_uint_digits(s + 8, 2, &mi) && parse_uint_digits(s + 10, 2, &sec) &&
            mo >= 1 && mo <= 12 && d >= 1 && d <= 31 && h <= 23 && mi <= 59 && sec <= 59) {
            *out = axon_timestamp_from_ymd_hms(2000 + y, mo, d, h, mi, sec, 0, AXON_DT_UTC);
            return true;
        }
    }
    if (len == 6) {
        int y;
        int mo;
        int d;
        if (parse_uint_digits(s, 2, &y) && parse_uint_digits(s + 2, 2, &mo) && parse_uint_digits(s + 4, 2, &d) &&
            mo >= 1 && mo <= 12 && d >= 1 && d <= 31) {
            *out = axon_timestamp_from_ymd_hms(2000 + y, mo, d, 0, 0, 0, 0, AXON_DT_UTC);
            return true;
        }
    }
    if (has_base) {
        int64_t days = 0;
        if (parse_i64_strict(s, len, &days)) {
            out->ticks = base_date.ticks + days * AXON_TICKS_PER_DAY;
            out->kind = (uint8_t)AXON_DT_UTC;
            return true;
        }
    }
    return false;
}

/* =========================================================================
 * Document Builder & Accessor API
 * ========================================================================= */

axon_document_t *axon_document_create(void) {
    axon_document_t *doc = (axon_document_t *)calloc(1, sizeof(axon_document_t));
    if (!doc) return NULL;
    doc->_arena = arena_create();
    if (!doc->_arena) {
        free(doc);
        return NULL;
    }
    return doc;
}

void axon_document_free(axon_document_t *doc) {
    if (!doc) return;
    free(doc->schemas);
    free(doc->blocks);
    arena_destroy((axon_arena_t *)doc->_arena);
    free(doc);
}

static axon_status_t doc_append_schema(axon_document_t *doc, const axon_schema_t *s) {
    axon_schema_t *next = (axon_schema_t *)realloc(doc->schemas, (doc->schema_count + 1) * sizeof(axon_schema_t));
    if (!next) return AXON_ERR_OOM;
    doc->schemas = next;
    doc->schemas[doc->schema_count++] = *s;
    return AXON_OK;
}

static axon_status_t doc_append_block(axon_document_t *doc, const axon_block_t *b, axon_block_t **out_ptr) {
    axon_block_t *next = (axon_block_t *)realloc(doc->blocks, (doc->block_count + 1) * sizeof(axon_block_t));
    if (!next) return AXON_ERR_OOM;
    doc->blocks = next;
    doc->blocks[doc->block_count] = *b;
    if (out_ptr) *out_ptr = &doc->blocks[doc->block_count];
    doc->block_count++;
    return AXON_OK;
}

axon_block_t *axon_document_add_block( /* NOSONAR - S3776 */
    axon_document_t *doc,
    const char *name,
    const axon_field_def_t *fields,
    size_t col_count,
    size_t row_count) {
    if (!doc || !name || (col_count > 0 && !fields)) return NULL;
    axon_arena_t *a = (axon_arena_t *)doc->_arena;

    axon_block_t b;
    memset(&b, 0, sizeof(b));
    b.schema.name = arena_strdup_len(a, name, strlen(name));
    if (!b.schema.name.data) return NULL;
    b.schema.expected_row_count = (int64_t)row_count;
    b.schema.delimiter = '|';
    b.schema.version = 1;
    b.schema.field_count = col_count;

    if (col_count > 0) {
        b.schema.fields = (axon_field_def_t *)arena_calloc(a, col_count, sizeof(axon_field_def_t));
        if (!b.schema.fields) return NULL;
        for (size_t c = 0; c < col_count; c++) {
            b.schema.fields[c] = fields[c];
            size_t nlen = fields[c].name.len;
            if (nlen == 0 && fields[c].name.data) nlen = strlen(fields[c].name.data);
            b.schema.fields[c].name = arena_strdup_len(a, fields[c].name.data, nlen);
            if (!b.schema.fields[c].name.data) return NULL;
            if (fields[c].has_default && !fields[c].default_is_null && fields[c].default_raw.data) {
                size_t dlen = fields[c].default_raw.len ? fields[c].default_raw.len : strlen(fields[c].default_raw.data);
                b.schema.fields[c].default_raw = arena_strdup_len(a, fields[c].default_raw.data, dlen);
            }
            if (fields[c].dict_count > 0 && fields[c].dict_values) {
                b.schema.fields[c].dict_values = (axon_string_t *)arena_calloc(a, fields[c].dict_count, sizeof(axon_string_t));
                if (!b.schema.fields[c].dict_values) return NULL; /* NOSONAR - S134 */
                for (size_t k = 0; k < fields[c].dict_count; k++) { /* NOSONAR - S134 */
                    b.schema.fields[c].dict_values[k] = arena_strdup_len(
                        a, fields[c].dict_values[k].data, fields[c].dict_values[k].len);
                }
            }
        }
    }

    b.row_count = row_count;
    b.col_count = col_count;
    if (row_count > 0 && col_count > 0) {
        if (row_count > SIZE_MAX / col_count) return NULL;
        size_t total = row_count * col_count;
        b.cells = (axon_value_t *)arena_calloc(a, total, sizeof(axon_value_t));
        if (!b.cells) return NULL;
        for (size_t r = 0; r < row_count; r++) {
            for (size_t c = 0; c < col_count; c++) {
                b.cells[r * col_count + c].type = b.schema.fields[c].type;
                b.cells[r * col_count + c].is_null = true;
            }
        }
    }

    if (doc_append_schema(doc, &b.schema) != AXON_OK) return NULL;
    axon_block_t *ptr = NULL;
    if (doc_append_block(doc, &b, &ptr) != AXON_OK) return NULL;
    return ptr;
}

axon_status_t axon_block_set_null(axon_block_t *block, size_t row, size_t col) {
    if (!block || row >= block->row_count || col >= block->col_count) return AXON_ERR_INVALID_ARG;
    axon_value_t *cell = &block->cells[row * block->col_count + col];
    memset(cell, 0, sizeof(*cell));
    cell->type = block->schema.fields[col].type;
    cell->is_null = true;
    return AXON_OK;
}

axon_status_t axon_block_set_string(
    axon_document_t *doc, axon_block_t *block, size_t row, size_t col,
    const char *s, size_t len) {
    if (!doc || !block || row >= block->row_count || col >= block->col_count) return AXON_ERR_INVALID_ARG;
    axon_value_t *cell = &block->cells[row * block->col_count + col];
    cell->type = AXON_TYPE_STRING;
    cell->is_null = false;
    cell->v.str = arena_strdup_len((axon_arena_t *)doc->_arena, s ? s : "", len);
    return cell->v.str.data ? AXON_OK : AXON_ERR_OOM;
}

axon_status_t axon_block_set_int(axon_block_t *block, size_t row, size_t col, int64_t val) {
    if (!block || row >= block->row_count || col >= block->col_count) return AXON_ERR_INVALID_ARG;
    axon_value_t *cell = &block->cells[row * block->col_count + col];
    cell->type = AXON_TYPE_INT;
    cell->is_null = false;
    cell->v.i64 = val;
    return AXON_OK;
}

axon_status_t axon_block_set_double(axon_block_t *block, size_t row, size_t col, double val) {
    if (!block || row >= block->row_count || col >= block->col_count) return AXON_ERR_INVALID_ARG;
    axon_value_t *cell = &block->cells[row * block->col_count + col];
    cell->type = (block->schema.fields[col].type == AXON_TYPE_DECIMAL) ? AXON_TYPE_DECIMAL : AXON_TYPE_FLOAT;
    cell->is_null = false;
    cell->v.f64 = val;
    return AXON_OK;
}

axon_status_t axon_block_set_bool(axon_block_t *block, size_t row, size_t col, bool val) {
    if (!block || row >= block->row_count || col >= block->col_count) return AXON_ERR_INVALID_ARG;
    axon_value_t *cell = &block->cells[row * block->col_count + col];
    cell->type = AXON_TYPE_BOOL;
    cell->is_null = false;
    cell->v.b = val;
    return AXON_OK;
}

axon_status_t axon_block_set_timestamp(axon_block_t *block, size_t row, size_t col, axon_timestamp_t ts) {
    if (!block || row >= block->row_count || col >= block->col_count) return AXON_ERR_INVALID_ARG;
    axon_value_t *cell = &block->cells[row * block->col_count + col];
    cell->type = AXON_TYPE_TIMESTAMP;
    cell->is_null = false;
    cell->v.ts = ts;
    return AXON_OK;
}

axon_status_t axon_block_set_row_null(axon_document_t *doc, axon_block_t *block, size_t row, bool is_null) {
    if (!doc || !block || row >= block->row_count) return AXON_ERR_INVALID_ARG;
    if (!block->row_nulls) {
        if (!is_null) return AXON_OK;
        block->row_nulls = (bool *)arena_calloc((axon_arena_t *)doc->_arena, block->row_count, sizeof(bool));
        if (!block->row_nulls) return AXON_ERR_OOM;
    }
    block->row_nulls[row] = is_null;
    return AXON_OK;
}

const axon_block_t *axon_doc_get_block(const axon_document_t *doc, size_t index) {
    if (!doc || index >= doc->block_count) return NULL;
    return &doc->blocks[index];
}

const axon_block_t *axon_doc_find_block(const axon_document_t *doc, const char *name) {
    if (!doc || !name) return NULL;
    size_t nlen = strlen(name);
    for (size_t i = 0; i < doc->block_count; i++) {
        if (doc->blocks[i].schema.name.len == nlen &&
            memcmp(doc->blocks[i].schema.name.data, name, nlen) == 0) {
            return &doc->blocks[i];
        }
    }
    return NULL;
}

int axon_block_find_col(const axon_block_t *block, const char *col_name) {
    if (!block || !col_name) return -1;
    size_t nlen = strlen(col_name);
    for (size_t c = 0; c < block->col_count; c++) {
        if (block->schema.fields[c].name.len == nlen &&
            memcmp(block->schema.fields[c].name.data, col_name, nlen) == 0) {
            return (int)c;
        }
    }
    return -1;
}

const axon_value_t *axon_block_get_cell(const axon_block_t *block, size_t row, size_t col) {
    if (!block || row >= block->row_count || col >= block->col_count) return NULL;
    return &block->cells[row * block->col_count + col];
}

bool axon_block_is_row_null(const axon_block_t *block, size_t row) {
    if (!block || row >= block->row_count || !block->row_nulls) return false;
    return block->row_nulls[row];
}

bool axon_value_as_string(const axon_value_t *val, const char **out_str, size_t *out_len) {
    if (!val || val->is_null || val->type != AXON_TYPE_STRING) return false;
    if (out_str) *out_str = val->v.str.data;
    if (out_len) *out_len = val->v.str.len;
    return true;
}

bool axon_value_as_int(const axon_value_t *val, int64_t *out_val) {
    if (!val || val->is_null || val->type != AXON_TYPE_INT) return false;
    if (out_val) *out_val = val->v.i64;
    return true;
}

bool axon_value_as_double(const axon_value_t *val, double *out_val) {
    if (!val || val->is_null || (val->type != AXON_TYPE_FLOAT && val->type != AXON_TYPE_DECIMAL)) return false;
    if (out_val) *out_val = val->v.f64;
    return true;
}

bool axon_value_as_bool(const axon_value_t *val, bool *out_val) {
    if (!val || val->is_null || val->type != AXON_TYPE_BOOL) return false;
    if (out_val) *out_val = val->v.b;
    return true;
}

bool axon_value_as_timestamp(const axon_value_t *val, axon_timestamp_t *out_val) {
    if (!val || val->is_null || val->type != AXON_TYPE_TIMESTAMP) return false;
    if (out_val) *out_val = val->v.ts;
    return true;
}

/* =========================================================================
 * Text Parser Helpers
 * ========================================================================= */

static void trim_span(const char **p, size_t *len) {
    const char *s = *p;
    size_t l = *len;
    while (l > 0 && (s[0] == ' ' || s[0] == '\t' || s[0] == '\r')) { s++; l--; }
    while (l > 0 && (s[l - 1] == ' ' || s[l - 1] == '\t' || s[l - 1] == '\r')) { l--; }
    *p = s;
    *len = l;
}

static bool parse_type_code(const char *s, size_t len, axon_type_t *out) {
    if (len != 1) return false;
    char c = (char)toupper((unsigned char)s[0]);
    switch (c) {
        case 'S': *out = AXON_TYPE_STRING; return true;
        case 'I': *out = AXON_TYPE_INT; return true;
        case 'F': *out = AXON_TYPE_FLOAT; return true;
        case 'D': *out = AXON_TYPE_DECIMAL; return true;
        case 'B': *out = AXON_TYPE_BOOL; return true;
        case 'T': *out = AXON_TYPE_TIMESTAMP; return true;
        default: return false;
    }
}

static char unescape_ch(char c) {
    switch (c) {
        case 'n': return '\n';
        case 'r': return '\r';
        case 't': return '\t';
        default: return c;
    }
}

static axon_string_t unescape_to_arena(axon_arena_t *a, const char *s, size_t len, bool strip_quotes) {
    if (strip_quotes && len >= 2 && s[0] == '"' && s[len - 1] == '"') {
        s++;
        len -= 2;
    }
    const char *bs = (len > 0) ? (const char *)memchr(s, '\\', len) : NULL;
    if (!bs) {
        return arena_strdup_len(a, s, len);
    }
    char *dst = (char *)arena_alloc(a, len + 1);
    axon_string_t out = { NULL, 0 };
    if (!dst) return out;
    size_t w = 0;
    size_t i = 0;
    while (i < len) {
        if (s[i] == '\\' && i + 1 < len) {
            dst[w++] = unescape_ch(s[i + 1]);
            i += 2;
        } else {
            dst[w++] = s[i++];
        }
    }
    dst[w] = '\0';
    out.data = dst;
    out.len = w;
    return out;
}

typedef struct span_slice {
    const char *ptr;
    size_t len;
} span_slice_t;

static bool split_header_items(const char *src, size_t len, span_slice_t **out_items, size_t *out_count) { /* NOSONAR - S3776 */
    size_t cap = 16;
    size_t cnt = 0;
    span_slice_t *items = (span_slice_t *)malloc(cap * sizeof(span_slice_t));
    if (!items) return false;

    size_t start = 0;
    int bracket_depth = 0;
    bool in_quotes = false;
    bool esc = false;

    for (size_t i = 0; i <= len; i++) {
        bool at_end = (i == len);
        char c = at_end ? '\0' : src[i];
        if (!at_end) {
            if (esc) { esc = false; continue; }
            if (c == '\\') { esc = true; continue; }
            if (c == '"') { in_quotes = !in_quotes; continue; }
            if (!in_quotes) {
                if (c == '[') { bracket_depth++; continue; } /* NOSONAR - S134 */
                if (c == ']' && bracket_depth > 0) { bracket_depth--; continue; } /* NOSONAR - S134 */
            }
        }
        if (at_end || (!in_quotes && bracket_depth == 0 && c == ',')) {
            if (cnt == cap) {
                cap *= 2;
                span_slice_t *next = (span_slice_t *)realloc(items, cap * sizeof(span_slice_t));
                if (!next) { free(items); return false; } /* NOSONAR - S134 */
                items = next;
            }
            items[cnt].ptr = src + start;
            items[cnt].len = i - start;
            cnt++;
            start = i + 1;
        }
    }
    *out_items = items;
    *out_count = cnt;
    return true;
}

static axon_status_t parse_field_def( /* NOSONAR - S3776 */
    axon_arena_t *a,
    const char *raw, size_t raw_len,
    bool ultra, bool is_v2,
    axon_field_def_t *out) {
    trim_span(&raw, &raw_len);
    if (raw_len == 0) return AXON_ERR_SYNTAX;
    memset(out, 0, sizeof(*out));

    /* Find optional '=default' outside brackets/quotes */
    const char *main_p = raw;
    size_t main_len = raw_len;
    {
        int bdepth = 0;
        bool inq = false;
        bool esc = false;
        for (size_t i = 0; i < raw_len; i++) {
            char c = raw[i];
            if (esc) { esc = false; continue; }
            if (c == '\\') { esc = true; continue; }
            if (c == '"') { inq = !inq; continue; }
            if (!inq) {
                if (c == '[') bdepth++;
                else if (c == ']' && bdepth > 0) bdepth--;
                else if (c == '=' && bdepth == 0) {
                    main_p = raw;
                    main_len = i;
                    const char *dp = raw + i + 1;
                    size_t dlen = raw_len - i - 1;
                    trim_span(&dp, &dlen);
                    out->has_default = true;
                    if (dlen == 1 && dp[0] == '_') { /* NOSONAR - S134 */
                        out->default_is_null = true;
                    } else {
                        out->default_raw = unescape_to_arena(a, dp, dlen, true);
                        if (!out->default_raw.data) return AXON_ERR_OOM;
                    }
                    break;
                }
            }
        }
    }
    trim_span(&main_p, &main_len);

    /* Find optional inline dictionary '[v0,v1,...]' at end of main_p */
    if (main_len >= 2 && main_p[main_len - 1] == ']') {
        const char *lb = (const char *)memchr(main_p, '[', main_len);
        if (lb) {
            const char *dbody = lb + 1;
            size_t dbody_len = (size_t)((main_p + main_len - 1) - dbody);
            if (dbody_len > 0) {
                span_slice_t *ditems = NULL;
                size_t dcnt = 0;
                if (!split_header_items(dbody, dbody_len, &ditems, &dcnt)) return AXON_ERR_OOM; /* NOSONAR - S134 */
                out->dict_values = (axon_string_t *)arena_calloc(a, dcnt, sizeof(axon_string_t));
                if (!out->dict_values) { free(ditems); return AXON_ERR_OOM; } /* NOSONAR - S134 */
                for (size_t k = 0; k < dcnt; k++) { /* NOSONAR - S134 */
                    out->dict_values[k] = unescape_to_arena(a, ditems[k].ptr, ditems[k].len, true);
                    if (!out->dict_values[k].data) { free(ditems); return AXON_ERR_OOM; }
                }
                out->dict_count = dcnt;
                free(ditems);
            }
            main_len = (size_t)(lb - main_p);
            trim_span(&main_p, &main_len);
        }
    }

    const char *colon = (const char *)memchr(main_p, ':', main_len);
    if (colon && colon > main_p) {
        const char *np = main_p;
        size_t nlen = (size_t)(colon - main_p);
        trim_span(&np, &nlen);
        const char *tp = colon + 1;
        size_t tlen = (size_t)((main_p + main_len) - tp);
        trim_span(&tp, &tlen);
        if (tlen > 0 && tp[tlen - 1] == '?') { out->is_nullable = true; tlen--; }
        if (tlen > 0 && tp[tlen - 1] == '+') { out->is_delta = true; tlen--; }
        if (tlen > 0 && tp[tlen - 1] == '?') { out->is_nullable = true; tlen--; }
        if (!parse_type_code(tp, tlen, &out->type)) return AXON_ERR_UNKNOWN_TYPE;
        out->name = arena_strdup_len(a, np, nlen);
        return out->name.data ? AXON_OK : AXON_ERR_OOM;
    }

    if (ultra || is_v2 || out->dict_count > 0 || out->has_default) {
        const char *np = main_p;
        size_t nlen = main_len;
        bool is_null = ultra;
        if (nlen > 0 && np[nlen - 1] == '?') { is_null = true; nlen--; }
        out->name = arena_strdup_len(a, np, nlen);
        out->type = AXON_TYPE_STRING;
        out->is_nullable = is_null;
        return out->name.data ? AXON_OK : AXON_ERR_OOM;
    }

    return AXON_ERR_SYNTAX;
}

static bool is_valid_delim(char c) {
    return c == '|' || c == ',' || c == '\t' || c == ';';
}

static axon_status_t parse_compact_header( /* NOSONAR - S3776 */
    axon_arena_t *a,
    const char *line, size_t len,
    axon_schema_t *out) {
    memset(out, 0, sizeof(*out));
    out->expected_row_count = -1;
    out->delimiter = '|';
    out->version = 1;

    if (len > 0 && line[0] == '`') { line++; len--; }

    const char *bstart = (const char *)memchr(line, '[', len);
    if (!bstart) return AXON_ERR_SYNTAX;
    const char *bend = (const char *)memchr(bstart + 1, ']', (size_t)((line + len) - (bstart + 1)));
    if (!bend) return AXON_ERR_SYNTAX;

    const char *name_p = line;
    size_t name_len = (size_t)(bstart - line);
    trim_span(&name_p, &name_len);
    if (name_len == 0) return AXON_ERR_SYNTAX;
    out->name = arena_strdup_len(a, name_p, name_len);
    if (!out->name.data) return AXON_ERR_OOM;

    /* Parse bracket metadata: [N], [N,delim], [N,v2@yyMMdd], [N,v2,@yyMMdd], [N,\t,v2@yyMMdd] */
    const char *meta = bstart + 1;
    size_t meta_len = (size_t)(bend - meta);

    /* 1. Optional @yyMMdd / @yyyyMMdd suffix */
    const char *at = (const char *)memchr(meta, '@', meta_len);
    if (at) {
        const char *dp = at + 1;
        size_t dlen = (size_t)((meta + meta_len) - dp);
        /* Check if a trailing delimiter follows the date e.g. @240101, */
        if (dlen > 0 && is_valid_delim(dp[dlen - 1])) {
            out->delimiter = dp[dlen - 1];
            dlen--;
        }
        trim_span(&dp, &dlen);
        if (!parse_base_date(dp, dlen, &out->base_date)) return AXON_ERR_SYNTAX;
        out->has_base_date = true;
        meta_len = (size_t)(at - meta);
    }

    /* Trim trailing separator before @ (e.g. "500,v2,") */
    while (meta_len > 0 && (meta[meta_len - 1] == ' ')) meta_len--;
    if (meta_len > 0 && (meta[meta_len - 1] == ',' || meta[meta_len - 1] == ';' ||
                         meta[meta_len - 1] == '|' || meta[meta_len - 1] == '\t')) {
        /* Keep delimiter hint unless v2 follows */
        char trail = meta[meta_len - 1];
        if (meta_len >= 3 && meta[meta_len - 3] == 'v' && meta[meta_len - 2] == '2') {
            out->delimiter = trail;
            meta_len--;
        } else if (meta_len == 1 || (meta_len >= 2 && meta[meta_len - 2] != 'v')) {
            /* e.g. [10,,] or [10,\t] handled below */
        }
    }

    /* 2. Optional v2 marker */
    if (meta_len >= 2 && meta[meta_len - 2] == 'v' && meta[meta_len - 1] == '2') {
        out->version = 2;
        meta_len -= 2;
        if (meta_len > 0 && is_valid_delim(meta[meta_len - 1])) {
            out->delimiter = meta[meta_len - 1];
            meta_len--;
            /* Handle explicit [N,\t,v2] or [N,|,v2] or [N,;,v2] */
            if (meta_len > 0 && is_valid_delim(meta[meta_len - 1])) {
                out->delimiter = meta[meta_len - 1];
                meta_len--;
                if (meta_len > 0 && meta[meta_len - 1] == ',') meta_len--; /* NOSONAR - S134 */
            } else if (meta_len >= 2 && meta[meta_len - 2] == '\\' && meta[meta_len - 1] == 't') {
                out->delimiter = '\t';
                meta_len -= 2;
                if (meta_len > 0 && meta[meta_len - 1] == ',') meta_len--; /* NOSONAR - S134 */
            }
        }
    }

    /* 3. Optional trailing delimiter on count: [N,], [N,,], [N,\t], [N,;], [N,|] */
    if (meta_len >= 2 && meta[meta_len - 2] == '\\' && meta[meta_len - 1] == 't') {
        out->delimiter = '\t';
        meta_len -= 2;
        if (meta_len > 0 && meta[meta_len - 1] == ',') meta_len--;
    } else if (meta_len > 0 && is_valid_delim(meta[meta_len - 1])) {
        out->delimiter = meta[meta_len - 1];
        meta_len--;
        if (meta_len > 0 && meta[meta_len - 1] == ',') meta_len--;
    }

    /* 4. Optional row count */
    trim_span(&meta, &meta_len);
    if (meta_len > 0) {
        int64_t cnt = 0;
        if (!parse_i64_strict(meta, meta_len, &cnt) || cnt < 0) return AXON_ERR_SYNTAX;
        out->expected_row_count = cnt;
    }

    /* Parse fields inside (...) or {...} */
    const char *rest = bend + 1;
    size_t rest_len = (size_t)((line + len) - rest);
    const char *pstart = (const char *)memchr(rest, '(', rest_len);
    const char *cstart = (const char *)memchr(rest, '{', rest_len);
    bool ultra = (cstart != NULL) && (pstart == NULL || cstart < pstart);
    const char *fstart = ultra ? cstart : pstart;
    if (!fstart) return AXON_ERR_SYNTAX;
    char close_ch = ultra ? '}' : ')';
    const char *fend = NULL;
    for (size_t k = rest_len; k > 0; k--) {
        if (rest[k - 1] == close_ch) { fend = rest + k - 1; break; }
    }
    if (!fend || fend <= fstart) return AXON_ERR_SYNTAX;

    span_slice_t *fparts = NULL;
    size_t fcnt = 0;
    if (!split_header_items(fstart + 1, (size_t)(fend - (fstart + 1)), &fparts, &fcnt))
        return AXON_ERR_OOM;

    out->fields = (axon_field_def_t *)arena_calloc(a, fcnt, sizeof(axon_field_def_t));
    if (!out->fields) { free(fparts); return AXON_ERR_OOM; }

    size_t actual_cols = 0;
    for (size_t c = 0; c < fcnt; c++) {
        const char *fp = fparts[c].ptr;
        size_t fl = fparts[c].len;
        trim_span(&fp, &fl);
        if (fl == 0) continue;
        axon_status_t st = parse_field_def(a, fp, fl, ultra, out->version == 2, &out->fields[actual_cols]);
        if (st != AXON_OK) { free(fparts); return st; }
        actual_cols++;
    }
    free(fparts);
    out->field_count = actual_cols;
    return AXON_OK;
}

typedef struct raw_cell {
    const char *ptr;
    size_t len;
    bool was_quoted;
} raw_cell_t;

static size_t split_row_cells(
    const char *line, size_t len, char delim,
    raw_cell_t *out_cells, size_t max_cells) {
    size_t count = 0;
    size_t start = 0;
    bool in_quotes = false;
    bool esc = false;

    for (size_t i = 0; i <= len; i++) {
        bool at_end = (i == len);
        char c = at_end ? '\0' : line[i];
        if (!at_end) {
            if (esc) { esc = false; continue; }
            if (c == '\\') { esc = true; continue; }
            if (c == '"') { in_quotes = !in_quotes; continue; }
        }
        if (at_end || (!in_quotes && c == delim)) {
            if (count < max_cells) {
                const char *cp = line + start;
                size_t clen = i - start;
                bool quoted = (clen >= 2 && cp[0] == '"' && cp[clen - 1] == '"');
                out_cells[count].ptr = cp;
                out_cells[count].len = clen;
                out_cells[count].was_quoted = quoted;
            }
            count++;
            start = i + 1;
        }
    }
    return count;
}

static axon_status_t parse_typed_cell( /* NOSONAR - S107, S3776 */
    axon_arena_t *a,
    const axon_schema_t *schema,
    const axon_field_def_t *field,
    const char *s, size_t len, bool was_quoted,
    bool has_prev_delta, int64_t *delta_acc,
    axon_value_t *out) {
    memset(out, 0, sizeof(*out));
    out->type = field->type;

    if (!was_quoted && len == 1 && s[0] == '_') {
        out->is_null = true;
        return AXON_OK;
    }

    /* Inline dictionary resolution (works for any field with dict_values) */
    if (field->dict_count > 0 && !was_quoted) {
        int64_t idx = -1;
        if (parse_i64_strict(s, len, &idx) && idx >= 0 && (size_t)idx < field->dict_count) {
            s = field->dict_values[idx].data;
            len = field->dict_values[idx].len;
        }
    }

    switch (field->type) {
        case AXON_TYPE_STRING:
            out->v.str = unescape_to_arena(a, s, len, was_quoted);
            return out->v.str.data ? AXON_OK : AXON_ERR_OOM;

        case AXON_TYPE_INT: {
            int64_t v = 0;
            if (!parse_i64_strict(s, len, &v)) return AXON_ERR_TYPE_MISMATCH;
            if (field->is_delta && has_prev_delta) {
                v = *delta_acc + v;
            }
            *delta_acc = v;
            out->v.i64 = v;
            return AXON_OK;
        }

        case AXON_TYPE_FLOAT:
        case AXON_TYPE_DECIMAL: {
            double v = 0.0;
            if (!parse_f64_strict(s, len, &v)) return AXON_ERR_TYPE_MISMATCH;
            out->v.f64 = v;
            return AXON_OK;
        }

        case AXON_TYPE_BOOL:
            if (len == 1 && (s[0] == '1' || s[0] == 't' || s[0] == 'T')) { out->v.b = true; return AXON_OK; }
            if (len == 1 && (s[0] == '0' || s[0] == 'f' || s[0] == 'F')) { out->v.b = false; return AXON_OK; }
            if (len == 4 && memcmp(s, "true", 4) == 0) { out->v.b = true; return AXON_OK; }
            if (len == 5 && memcmp(s, "false", 5) == 0) { out->v.b = false; return AXON_OK; }
            return AXON_ERR_TYPE_MISMATCH;

        case AXON_TYPE_TIMESTAMP: {
            if (field->is_delta && has_prev_delta) {
                /* Signed integer delta in seconds relative to previous timestamp */
                int64_t delta_sec = 0;
                if (parse_i64_strict(s, len, &delta_sec) && len != 12 && len != 6) {
                    out->v.ts.ticks = *delta_acc + delta_sec * AXON_TICKS_PER_SEC;
                    out->v.ts.kind = (uint8_t)AXON_DT_UTC;
                    *delta_acc = out->v.ts.ticks;
                    return AXON_OK;
                }
            }
            axon_timestamp_t ts;
            if (!parse_compact_timestamp(s, len, schema->has_base_date, schema->base_date, &ts))
                return AXON_ERR_TYPE_MISMATCH;
            *delta_acc = ts.ticks;
            out->v.ts = ts;
            return AXON_OK;
        }

        default:
            return AXON_ERR_UNKNOWN_TYPE;
    }
}

static bool line_is_compact_header(const char *s, size_t len) {
    if (len < 5) return false;
    if (s[0] == '`') return true;
    const char *lb = (const char *)memchr(s, '[', len);
    if (!lb || lb == s) return false;
    const char *rb = (const char *)memchr(lb + 1, ']', (size_t)((s + len) - (lb + 1)));
    if (!rb) return false;
    const char *after = rb + 1;
    size_t rem = (size_t)((s + len) - after);
    return (rem >= 2 && ((after[0] == '(' && s[len - 1] == ')') || (after[0] == '{' && s[len - 1] == '}')));
}

static size_t next_line_end(const char *input, size_t input_len, size_t pos) {
    const char *nl = (pos < input_len) ? (const char *)memchr(input + pos, '\n', input_len - pos) : NULL;
    return nl ? (size_t)(nl - input) : input_len;
}

axon_status_t axon_parse( /* NOSONAR - S3776 */
    const char *input,
    size_t input_len,
    const axon_parse_options_t *opts,
    axon_document_t **out_doc) {
    if (!input || !out_doc) return AXON_ERR_INVALID_ARG;
    *out_doc = NULL;
    axon_parse_options_t o = opts ? *opts : axon_parse_options_default();

    axon_document_t *doc = axon_document_create();
    if (!doc) return AXON_ERR_OOM;
    axon_arena_t *arena = (axon_arena_t *)doc->_arena;

    size_t pos = 0;
    /* Skip UTF-8 BOM if present */
    if (input_len >= 3 && (uint8_t)input[0] == 0xEF && (uint8_t)input[1] == 0xBB && (uint8_t)input[2] == 0xBF) {
        pos = 3;
    }

    while (pos < input_len) {
        size_t le = next_line_end(input, input_len, pos);
        const char *lp = input + pos;
        size_t ll = le - pos;
        pos = (le < input_len) ? le + 1 : input_len;
        trim_span(&lp, &ll);
        if (ll == 0) continue;

        /* Legacy @schema block */
        if (ll >= 7 && memcmp(lp, "@schema", 7) == 0 && (ll == 7 || lp[7] == ' ' || lp[7] == '\t')) {
            const char *np = lp + 7;
            size_t nl = ll - 7;
            trim_span(&np, &nl);
            if (nl == 0) { axon_document_free(doc); return AXON_ERR_SYNTAX; }

            axon_schema_t sc;
            memset(&sc, 0, sizeof(sc));
            sc.name = arena_strdup_len(arena, np, nl);
            sc.expected_row_count = -1;
            sc.delimiter = '|';
            sc.version = 1;

            size_t fcap = 8;
            size_t fcnt = 0;
            axon_field_def_t *ftmp = (axon_field_def_t *)malloc(fcap * sizeof(axon_field_def_t));
            if (!ftmp) { axon_document_free(doc); return AXON_ERR_OOM; }

            while (pos < input_len) {
                size_t sle = next_line_end(input, input_len, pos);
                const char *slp = input + pos;
                size_t sll = sle - pos;
                pos = (sle < input_len) ? sle + 1 : input_len;
                trim_span(&slp, &sll);
                if (sll == 0) continue; /* NOSONAR - S134 */
                if (sll == 4 && memcmp(slp, "@end", 4) == 0) break; /* NOSONAR - S134 */
                if (fcnt == fcap) { /* NOSONAR - S134 */
                    fcap *= 2;
                    axon_field_def_t *nf = (axon_field_def_t *)realloc(ftmp, fcap * sizeof(axon_field_def_t));
                    if (!nf) { free(ftmp); axon_document_free(doc); return AXON_ERR_OOM; }
                    ftmp = nf;
                }
                axon_status_t st = parse_field_def(arena, slp, sll, false, false, &ftmp[fcnt]);
                if (st != AXON_OK) { free(ftmp); axon_document_free(doc); return st; } /* NOSONAR - S134 */
                fcnt++;
            }
            sc.fields = (axon_field_def_t *)arena_calloc(arena, fcnt ? fcnt : 1, sizeof(axon_field_def_t));
            if (!sc.fields) { free(ftmp); axon_document_free(doc); return AXON_ERR_OOM; }
            if (fcnt > 0) memcpy(sc.fields, ftmp, fcnt * sizeof(axon_field_def_t));
            sc.field_count = fcnt;
            free(ftmp);

            if (doc_append_schema(doc, &sc) != AXON_OK) { axon_document_free(doc); return AXON_ERR_OOM; }
            continue;
        }

        /* Legacy @data block or Compact header block */
        bool is_legacy_data = (ll >= 5 && memcmp(lp, "@data", 5) == 0 && (ll == 5 || lp[5] == ' ' || lp[5] == '\t'));
        bool is_compact = !is_legacy_data && line_is_compact_header(lp, ll);
        if (!is_legacy_data && !is_compact) continue;

        axon_schema_t schema;
        if (is_legacy_data) {
            const char *dp = lp + 5;
            size_t dl = ll - 5;
            trim_span(&dp, &dl);
            const char *lb = (const char *)memchr(dp, '[', dl);
            const char *sname = dp;
            size_t sname_len = lb ? (size_t)(lb - dp) : dl;
            trim_span(&sname, &sname_len);

            const axon_schema_t *found = NULL;
            for (size_t k = 0; k < doc->schema_count; k++) {
                if (doc->schemas[k].name.len == sname_len && /* NOSONAR - S134 */
                    memcmp(doc->schemas[k].name.data, sname, sname_len) == 0) {
                    found = &doc->schemas[k];
                    break;
                }
            }
            if (!found) { axon_document_free(doc); return AXON_ERR_UNKNOWN_SCHEMA; }
            schema = *found;
            if (lb) {
                const char *rb = (const char *)memchr(lb + 1, ']', (size_t)((dp + dl) - (lb + 1)));
                if (rb && rb > lb + 1) { /* NOSONAR - S134 */
                    int64_t cnt = 0;
                    if (parse_i64_strict(lb + 1, (size_t)(rb - (lb + 1)), &cnt)) {
                        schema.expected_row_count = cnt;
                    }
                }
            }
        } else {
            axon_status_t st = parse_compact_header(arena, lp, ll, &schema);
            if (st != AXON_OK) { axon_document_free(doc); return st; }
            if (doc_append_schema(doc, &schema) != AXON_OK) { axon_document_free(doc); return AXON_ERR_OOM; }
        }

        /* Collect rows */
        size_t col_count = schema.field_count;
        size_t row_cap = (schema.expected_row_count > 0) ? (size_t)schema.expected_row_count : 16;
        size_t row_count = 0;
        axon_value_t *cells = (col_count > 0)
            ? (axon_value_t *)malloc(row_cap * col_count * sizeof(axon_value_t))
            : NULL;
        if (col_count > 0 && !cells) { axon_document_free(doc); return AXON_ERR_OOM; }

        int64_t *delta_acc = (col_count > 0) ? (int64_t *)calloc(col_count, sizeof(int64_t)) : NULL;
        bool *has_delta = (col_count > 0) ? (bool *)calloc(col_count, sizeof(bool)) : NULL;
        raw_cell_t *rcells = (col_count > 0) ? (raw_cell_t *)malloc((col_count + 4) * sizeof(raw_cell_t)) : NULL;
        if (col_count > 0 && (!delta_acc || !has_delta || !rcells)) {
            free(cells); free(delta_acc); free(has_delta); free(rcells);
            axon_document_free(doc);
            return AXON_ERR_OOM;
        }

        while (pos < input_len) { /* NOSONAR - S924 */
            size_t line_start = pos;
            size_t rle = next_line_end(input, input_len, pos);
            const char *rlp = input + pos;
            size_t rll = rle - pos;
            /* Strip trailing \r only (preserve leading/trailing spaces inside unquoted cells unless blank line) */
            while (rll > 0 && rlp[rll - 1] == '\r') rll--;

            const char *tp = rlp;
            size_t tl = rll;
            trim_span(&tp, &tl);
            if (tl == 0) {
                pos = (rle < input_len) ? rle + 1 : input_len;
                continue;
            }
            if ((is_legacy_data && tl == 4 && memcmp(tp, "@end", 4) == 0) ||
                (!is_legacy_data && tl == 1 && tp[0] == '~')) {
                pos = (rle < input_len) ? rle + 1 : input_len;
                break;
            }
            if (!is_legacy_data && (tp[0] == '`' || (tl >= 7 && memcmp(tp, "@schema", 7) == 0) ||
                                    (tl >= 5 && memcmp(tp, "@data", 5) == 0))) {
                pos = line_start; /* Leave next header for outer loop */
                break;
            }

            pos = (rle < input_len) ? rle + 1 : input_len;

            if (row_count == row_cap) {
                row_cap *= 2;
                axon_value_t *nc = (axon_value_t *)realloc(cells, row_cap * col_count * sizeof(axon_value_t));
                if (!nc) { /* NOSONAR - S134 */
                    free(cells); free(delta_acc); free(has_delta); free(rcells);
                    axon_document_free(doc);
                    return AXON_ERR_OOM;
                }
                cells = nc;
            }

            size_t parsed_cols = split_row_cells(rlp, rll, schema.delimiter, rcells, col_count + 4);
            if (o.strict && schema.version == 1 && parsed_cols != col_count) {
                free(cells); free(delta_acc); free(has_delta); free(rcells);
                axon_document_free(doc);
                return AXON_ERR_COL_COUNT_MISMATCH;
            }

            axon_value_t *row_out = cells + row_count * col_count;
            const axon_value_t *prev_row = (row_count > 0) ? (cells + (row_count - 1) * col_count) : NULL;

            for (size_t c = 0; c < col_count; c++) {
                const axon_field_def_t *f = &schema.fields[c];
                bool omitted = (c >= parsed_cols);
                const char *cp = omitted ? "" : rcells[c].ptr;
                size_t clen = omitted ? 0 : rcells[c].len;
                bool quoted = omitted ? false : rcells[c].was_quoted;

                /* v2 repeat marker '^' */
                if (!quoted && schema.version == 2 && clen == 1 && cp[0] == '^' && prev_row) { /* NOSONAR - S134 */
                    row_out[c] = prev_row[c];
                    if (!row_out[c].is_null) {
                        if (f->type == AXON_TYPE_INT) { delta_acc[c] = row_out[c].v.i64; has_delta[c] = true; }
                        else if (f->type == AXON_TYPE_TIMESTAMP) { delta_acc[c] = row_out[c].v.ts.ticks; has_delta[c] = true; }
                    }
                    continue;
                }

                /* Empty unquoted cell handling */
                if (!quoted && clen == 0) { /* NOSONAR - S134 */
                    /* v2 I+ implicit +1 when after first value */
                    if (schema.version == 2 && f->is_delta && f->type == AXON_TYPE_INT && has_delta[c]) {
                        delta_acc[c] += 1;
                        row_out[c].type = AXON_TYPE_INT;
                        row_out[c].is_null = false;
                        row_out[c].v.i64 = delta_acc[c];
                        continue;
                    }
                    if (f->has_default) {
                        if (f->default_is_null) {
                            memset(&row_out[c], 0, sizeof(row_out[c]));
                            row_out[c].type = f->type;
                            row_out[c].is_null = true;
                        } else {
                            axon_status_t st = parse_typed_cell(
                                arena, &schema, f,
                                f->default_raw.data, f->default_raw.len, false,
                                has_delta[c], &delta_acc[c], &row_out[c]);
                            if (st != AXON_OK) {
                                free(cells); free(delta_acc); free(has_delta); free(rcells);
                                axon_document_free(doc);
                                return st;
                            }
                            if (!row_out[c].is_null) has_delta[c] = true;
                        }
                        continue;
                    }
                    if (f->type == AXON_TYPE_STRING) {
                        row_out[c].type = AXON_TYPE_STRING;
                        row_out[c].is_null = false;
                        row_out[c].v.str = arena_strdup_len(arena, "", 0);
                        continue;
                    }
                    memset(&row_out[c], 0, sizeof(row_out[c]));
                    row_out[c].type = f->type;
                    row_out[c].is_null = true;
                    continue;
                }

                axon_status_t st = parse_typed_cell(
                    arena, &schema, f,
                    cp, clen, quoted,
                    has_delta[c], &delta_acc[c], &row_out[c]);
                if (st != AXON_OK) { /* NOSONAR - S134 */
                    free(cells); free(delta_acc); free(has_delta); free(rcells);
                    axon_document_free(doc);
                    return st;
                }
                if (!row_out[c].is_null) { /* NOSONAR - S134 */
                    has_delta[c] = true;
                } else if (o.strict && !f->is_nullable) {
                    free(cells); free(delta_acc); free(has_delta); free(rcells);
                    axon_document_free(doc);
                    return AXON_ERR_NULL_VIOLATION;
                }
            }
            row_count++;
        }

        if (o.strict && schema.expected_row_count >= 0 && (int64_t)row_count != schema.expected_row_count) {
            free(cells); free(delta_acc); free(has_delta); free(rcells);
            axon_document_free(doc);
            return AXON_ERR_ROW_COUNT_MISMATCH;
        }

        axon_block_t blk;
        memset(&blk, 0, sizeof(blk));
        blk.schema = schema;
        blk.row_count = row_count;
        blk.col_count = col_count;
        if (row_count > 0 && col_count > 0) {
            size_t total_cells = row_count * col_count;
            blk.cells = (axon_value_t *)arena_alloc(arena, total_cells * sizeof(axon_value_t));
            if (!blk.cells) {
                free(cells); free(delta_acc); free(has_delta); free(rcells);
                axon_document_free(doc);
                return AXON_ERR_OOM;
            }
            memcpy(blk.cells, cells, total_cells * sizeof(axon_value_t));
        }

        free(cells);
        free(delta_acc);
        free(has_delta);
        free(rcells);

        if (doc_append_block(doc, &blk, NULL) != AXON_OK) {
            axon_document_free(doc);
            return AXON_ERR_OOM;
        }
    }

    *out_doc = doc;
    return AXON_OK;
}

/* =========================================================================
 * Text Serializer (AXON v1 & v2.0 CompactLlm)
 * ========================================================================= */

static char type_to_code(axon_type_t t) {
    switch (t) {
        case AXON_TYPE_STRING: return 'S';
        case AXON_TYPE_INT: return 'I';
        case AXON_TYPE_FLOAT: return 'F';
        case AXON_TYPE_DECIMAL: return 'D';
        case AXON_TYPE_BOOL: return 'B';
        case AXON_TYPE_TIMESTAMP: return 'T';
        default: return 'S';
    }
}

static bool string_needs_quote(const char *s, size_t len, char delim, bool is_v2) {
    if (len == 0) return false;
    if (len == 1 && s[0] == '_') return true;
    if (is_v2 && len == 1 && s[0] == '^') return true;
    if (s[0] == ' ' || s[0] == '\t' || s[len - 1] == ' ' || s[len - 1] == '\t') return true;
    for (size_t i = 0; i < len; i++) {
        char c = s[i];
        if (c == delim || c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t')
            return true;
    }
    return false;
}

static bool buf_put_escaped_string(axon_buffer_t *b, const char *s, size_t len, char delim, bool is_v2) {
    if (!string_needs_quote(s, len, delim, is_v2)) {
        return buf_put_bytes(b, s, len);
    }
    if (!buf_put_byte(b, '"')) return false;
    for (size_t i = 0; i < len; i++) {
        char c = s[i];
        switch (c) {
            case '"':  if (!buf_put_bytes(b, "\\\"", 2)) return false; break;
            case '\\': if (!buf_put_bytes(b, "\\\\", 2)) return false; break;
            case '\n': if (!buf_put_bytes(b, "\\n", 2)) return false; break;
            case '\r': if (!buf_put_bytes(b, "\\r", 2)) return false; break;
            case '\t': if (!buf_put_bytes(b, "\\t", 2)) return false; break;
            default:   if (!buf_put_byte(b, (uint8_t)c)) return false; break;
        }
    }
    return buf_put_byte(b, '"');
}

static bool buf_put_header_val(axon_buffer_t *b, const char *s, size_t len) {
    bool need_q = (len == 0 || (len == 1 && s[0] == '_'));
    if (!need_q) {
        for (size_t i = 0; i < len; i++) {
            char c = s[i];
            if (c == ',' || c == ']' || c == '[' || c == ')' || c == '}' || c == '=' ||
                c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t') {
                need_q = true;
                break;
            }
        }
    }
    if (!need_q) return buf_put_bytes(b, s, len);
    return buf_put_escaped_string(b, s, len, ',', false);
}

static bool values_equal(const axon_value_t *a, const axon_value_t *b) {
    if (a->is_null && b->is_null) return true;
    if (a->is_null != b->is_null) return false;
    if (a->type != b->type) return false;
    switch (a->type) {
        case AXON_TYPE_STRING:
            return a->v.str.len == b->v.str.len &&
                   (a->v.str.len == 0 || memcmp(a->v.str.data, b->v.str.data, a->v.str.len) == 0);
        case AXON_TYPE_INT: return a->v.i64 == b->v.i64;
        case AXON_TYPE_FLOAT:
        case AXON_TYPE_DECIMAL: return a->v.f64 == b->v.f64;
        case AXON_TYPE_BOOL: return a->v.b == b->v.b;
        case AXON_TYPE_TIMESTAMP: return a->v.ts.ticks == b->v.ts.ticks;
        default: return false;
    }
}

axon_status_t axon_serialize( /* NOSONAR - S3776 */
    const axon_block_t *block,
    const axon_serialize_options_t *opts,
    axon_buffer_t *out_buf) {
    if (!block || !out_buf) return AXON_ERR_INVALID_ARG;
    memset(out_buf, 0, sizeof(*out_buf));
    axon_serialize_options_t o = opts ? *opts : axon_serialize_options_v1();
    char delim = o.delimiter ? o.delimiter : '|';

    if (!buf_reserve(out_buf, block->row_count * (block->col_count * 12 + 4) + 128)) return AXON_ERR_OOM;

    if (!o.omit_backtick && !buf_put_byte(out_buf, '`')) goto oom;
    if (!buf_put_bytes(out_buf, block->schema.name.data, block->schema.name.len)) goto oom;
    if (!buf_put_byte(out_buf, '[')) goto oom;
    if (!buf_put_i64(out_buf, (int64_t)block->row_count)) goto oom;
    if (delim != '|' && !buf_put_byte(out_buf, (uint8_t)delim)) goto oom;
    if (!buf_put_byte(out_buf, ']')) goto oom;
    if (!buf_put_byte(out_buf, o.use_curly_braces ? '{' : '(')) goto oom;

    for (size_t c = 0; c < block->col_count; c++) { /* NOSONAR - S924 */
        if (c > 0 && !buf_put_byte(out_buf, ',')) goto oom;
        const axon_field_def_t *f = &block->schema.fields[c];
        if (!buf_put_bytes(out_buf, f->name.data, f->name.len)) goto oom;
        if (!buf_put_byte(out_buf, ':')) goto oom;
        if (!buf_put_byte(out_buf, (uint8_t)type_to_code(f->type))) goto oom;
        if (f->is_nullable && !buf_put_byte(out_buf, '?')) goto oom;
    }
    if (!buf_put_byte(out_buf, o.use_curly_braces ? '}' : ')')) goto oom;
    if (!buf_put_byte(out_buf, '\n')) goto oom;

    for (size_t r = 0; r < block->row_count; r++) {
        for (size_t c = 0; c < block->col_count; c++) { /* NOSONAR - S924 */
            if (c > 0 && !buf_put_byte(out_buf, (uint8_t)delim)) goto oom;
            const axon_value_t *cell = &block->cells[r * block->col_count + c];
            if (cell->is_null) {
                if (!buf_put_byte(out_buf, '_')) goto oom; /* NOSONAR - S134 */
                continue;
            }
            switch (cell->type) {
                case AXON_TYPE_STRING:
                    if (!buf_put_escaped_string(out_buf, cell->v.str.data, cell->v.str.len, delim, false)) goto oom; /* NOSONAR - S134 */
                    break;
                case AXON_TYPE_INT:
                    if (!buf_put_i64(out_buf, cell->v.i64)) goto oom; /* NOSONAR - S134 */
                    break;
                case AXON_TYPE_FLOAT:
                case AXON_TYPE_DECIMAL:
                    if (!buf_put_f64(out_buf, cell->v.f64)) goto oom; /* NOSONAR - S134 */
                    break;
                case AXON_TYPE_BOOL:
                    if (!buf_put_byte(out_buf, cell->v.b ? '1' : '0')) goto oom; /* NOSONAR - S134 */
                    break;
                case AXON_TYPE_TIMESTAMP: {
                    char tbuf[40];
                    size_t tn = axon_timestamp_format_iso8601(cell->v.ts, tbuf, sizeof(tbuf));
                    if (!buf_put_bytes(out_buf, tbuf, tn)) goto oom; /* NOSONAR - S134 */
                    break;
                }
            }
        }
        if (!buf_put_byte(out_buf, '\n')) goto oom;
    }
    if (!buf_put_bytes(out_buf, "~\n", 2)) goto oom;
    buf_nul_terminate(out_buf);
    return AXON_OK;

oom:
    axon_buffer_free(out_buf);
    return AXON_ERR_OOM;
}

typedef struct v2_col_plan {
    bool use_delta;
    bool use_dict;
    axon_string_t dict[16];
    size_t dict_count;
    bool has_default;
    bool default_is_null;
    axon_value_t default_val;
    int default_dict_idx;
    bool has_nulls;
} v2_col_plan_t;

static int find_in_dict(const v2_col_plan_t *plan, const axon_string_t *s) {
    for (size_t i = 0; i < plan->dict_count; i++) {
        if (plan->dict[i].len == s->len && (s->len == 0 || memcmp(plan->dict[i].data, s->data, s->len) == 0))
            return (int)i;
    }
    return -1;
}

axon_status_t axon_serialize_v2_compact( /* NOSONAR - S3776 */
    const axon_block_t *block,
    const axon_serialize_options_t *opts,
    axon_buffer_t *out_buf) {
    if (!block || !out_buf) return AXON_ERR_INVALID_ARG;
    memset(out_buf, 0, sizeof(*out_buf));
    axon_serialize_options_t o = opts ? *opts : axon_serialize_options_v2_compact();
    char delim = o.delimiter ? o.delimiter : ',';
    size_t R = block->row_count;
    size_t C = block->col_count;

    v2_col_plan_t *plans = (C > 0) ? (v2_col_plan_t *)calloc(C, sizeof(v2_col_plan_t)) : NULL;
    if (C > 0 && !plans) return AXON_ERR_OOM;

    /* Detect base date across timestamp columns */
    bool has_base_date = false;
    int64_t min_ts_ticks = INT64_MAX;
    if (o.enable_delta_timestamps) {
        for (size_t c = 0; c < C; c++) {
            if (block->schema.fields[c].type != AXON_TYPE_TIMESTAMP) continue;
            for (size_t r = 0; r < R; r++) {
                const axon_value_t *v = &block->cells[r * C + c];
                if (!v->is_null && v->v.ts.ticks < min_ts_ticks) { /* NOSONAR - S134 */
                    min_ts_ticks = v->v.ts.ticks;
                    has_base_date = true;
                }
            }
        }
    }
    axon_timestamp_t base_date = { 0, (uint8_t)AXON_DT_UTC };
    int base_y = 0;
    int base_mo = 0;
    int base_d = 0;
    if (has_base_date) {
        int h;
        int mi;
        int s;
        int32_t sub;
        axon_timestamp_t tmp_ts = { min_ts_ticks, (uint8_t)AXON_DT_UTC };
        timestamp_to_parts(tmp_ts, &base_y, &base_mo, &base_d, &h, &mi, &s, &sub);
        if (base_y >= 2000 && base_y <= 2099) {
            base_date = axon_timestamp_from_ymd_hms(base_y, base_mo, base_d, 0, 0, 0, 0, AXON_DT_UTC);
        } else {
            has_base_date = false;
        }
    }

    /* Analyze each column */
    for (size_t c = 0; c < C; c++) {
        const axon_field_def_t *f = &block->schema.fields[c];
        v2_col_plan_t *p = &plans[c];
        p->default_dict_idx = -1;

        size_t null_cnt = 0;
        size_t non_null_cnt = 0;
        for (size_t r = 0; r < R; r++) {
            if (block->cells[r * C + c].is_null) null_cnt++;
            else non_null_cnt++;
        }
        p->has_nulls = (null_cnt > 0) || f->is_nullable;

        /* Delta integers: benefit when non-null >= 3 and most deltas are small */
        if (o.enable_delta_integers && f->type == AXON_TYPE_INT && non_null_cnt >= 3) {
            int64_t prev = 0;
            bool first = true;
            size_t small_deltas = 0;
            for (size_t r = 0; r < R; r++) {
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                if (!first) { /* NOSONAR - S134 */
                    int64_t d = v->v.i64 - prev;
                    if (d >= -999 && d <= 999) small_deltas++;
                }
                prev = v->v.i64;
                first = false;
            }
            if (small_deltas * 2 >= (non_null_cnt - 1)) {
                p->use_delta = true;
            }
        }

        /* Delta timestamps: whole-second UTC timestamps with >= 2 values */
        if (o.enable_delta_timestamps && f->type == AXON_TYPE_TIMESTAMP && non_null_cnt >= 2) {
            bool all_whole = true;
            for (size_t r = 0; r < R; r++) {
                const axon_value_t *v = &block->cells[r * C + c];
                if (!v->is_null && (v->v.ts.ticks % AXON_TICKS_PER_SEC) != 0) { /* NOSONAR - S134 */
                    all_whole = false;
                    break;
                }
            }
            if (all_whole) p->use_delta = true;
        }

        /* Inline dictionary for low-cardinality string columns */
        if (o.enable_dictionaries && f->type == AXON_TYPE_STRING && R >= 4) {
            bool ok = true;
            size_t counts[16];
            memset(counts, 0, sizeof(counts));
            size_t total_str_bytes = 0;
            for (size_t r = 0; r < R; r++) {
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                total_str_bytes += v->v.str.len;
                int idx = find_in_dict(p, &v->v.str);
                if (idx < 0) { /* NOSONAR - S134 */
                    if (p->dict_count >= 16) { ok = false; break; }
                    idx = (int)p->dict_count;
                    p->dict[p->dict_count++] = v->v.str;
                }
                counts[idx]++;
            }
            if (ok && p->dict_count >= 2 && p->dict_count * 2 <= non_null_cnt) {
                size_t dict_header_bytes = 2;
                for (size_t k = 0; k < p->dict_count; k++) dict_header_bytes += p->dict[k].len + 1; /* NOSONAR - S134 */
                size_t encoded_bytes = non_null_cnt * 2;
                if (dict_header_bytes + encoded_bytes < total_str_bytes) { /* NOSONAR - S134 */
                    p->use_dict = true;
                }
            }
            if (!p->use_dict) p->dict_count = 0;
        }

        /* Majority default detection (skip delta columns) */
        if (o.auto_column_defaults && !p->use_delta && R >= 3) {
            /* Boyer-Moore candidate */
            const axon_value_t *cand = NULL;
            size_t votes = 0;
            for (size_t r = 0; r < R; r++) {
                const axon_value_t *v = &block->cells[r * C + c];
                if (votes == 0) { cand = v; votes = 1; } /* NOSONAR - S134 */
                else if (values_equal(cand, v)) votes++;
                else votes--;
            }
            if (cand) {
                size_t freq = 0;
                for (size_t r = 0; r < R; r++) { /* NOSONAR - S134 */
                    if (values_equal(cand, &block->cells[r * C + c])) freq++;
                }
                /* Must appear in >= 40% of rows and >= 2 times */
                if (freq >= 2 && freq * 10 >= R * 4) { /* NOSONAR - S134 */
                    if (cand->is_null) {
                        p->has_default = true;
                        p->default_is_null = true;
                    } else if ((f->type == AXON_TYPE_BOOL || f->type == AXON_TYPE_INT ||
                                f->type == AXON_TYPE_STRING || f->type == AXON_TYPE_FLOAT ||
                                f->type == AXON_TYPE_DECIMAL) &&
                               !(f->type == AXON_TYPE_STRING && cand->v.str.len == 0)) {
                        /* Skip empty-string default since empty cell is already "" */
                        p->has_default = true;
                        p->default_is_null = false;
                        p->default_val = *cand;
                        if (p->use_dict) p->default_dict_idx = find_in_dict(p, &cand->v.str);
                    }
                }
            }
        }
    }

    if (!buf_reserve(out_buf, R * (C * 8 + 4) + 256)) goto oom;

    /* Emit v2 header */
    if (!o.omit_backtick && !buf_put_byte(out_buf, '`')) goto oom;
    if (!buf_put_bytes(out_buf, block->schema.name.data, block->schema.name.len)) goto oom;
    if (!buf_put_byte(out_buf, '[')) goto oom;
    if (!buf_put_i64(out_buf, (int64_t)R)) goto oom;
    if (!buf_put_byte(out_buf, (uint8_t)delim)) goto oom;
    if (!buf_put_bytes(out_buf, "v2", 2)) goto oom;
    if (has_base_date) {
        char dbuf[8];
        dbuf[0] = '@';
        put_2digits(dbuf + 1, base_y % 100);
        put_2digits(dbuf + 3, base_mo);
        put_2digits(dbuf + 5, base_d);
        if (!buf_put_bytes(out_buf, dbuf, 7)) goto oom;
    }
    if (!buf_put_byte(out_buf, ']')) goto oom;
    if (!buf_put_byte(out_buf, o.use_curly_braces ? '{' : '(')) goto oom;

    for (size_t c = 0; c < C; c++) { /* NOSONAR - S924 */
        if (c > 0 && !buf_put_byte(out_buf, ',')) goto oom;
        const axon_field_def_t *f = &block->schema.fields[c];
        const v2_col_plan_t *p = &plans[c];
        if (!buf_put_bytes(out_buf, f->name.data, f->name.len)) goto oom;

        bool emit_type = !(o.omit_default_string_type && f->type == AXON_TYPE_STRING && !p->use_delta);
        if (emit_type) {
            if (!buf_put_byte(out_buf, ':')) goto oom;
            if (!buf_put_byte(out_buf, (uint8_t)type_to_code(f->type))) goto oom;
            if (p->use_delta && !buf_put_byte(out_buf, '+')) goto oom;
            if (p->has_nulls && !buf_put_byte(out_buf, '?')) goto oom;
        } else if (p->has_nulls && !buf_put_byte(out_buf, '?')) {
            goto oom;
        }

        if (p->use_dict) {
            if (!buf_put_byte(out_buf, '[')) goto oom;
            for (size_t k = 0; k < p->dict_count; k++) { /* NOSONAR - S924 */
                if (k > 0 && !buf_put_byte(out_buf, ',')) goto oom; /* NOSONAR - S134 */
                if (!buf_put_header_val(out_buf, p->dict[k].data, p->dict[k].len)) goto oom; /* NOSONAR - S134 */
            }
            if (!buf_put_byte(out_buf, ']')) goto oom;
        }

        if (p->has_default) {
            if (!buf_put_byte(out_buf, '=')) goto oom;
            if (p->default_is_null) {
                if (!buf_put_byte(out_buf, '_')) goto oom; /* NOSONAR - S134 */
            } else if (p->use_dict && p->default_dict_idx >= 0) {
                if (!buf_put_i64(out_buf, p->default_dict_idx)) goto oom; /* NOSONAR - S134 */
            } else {
                switch (p->default_val.type) { /* NOSONAR - S134 */
                    case AXON_TYPE_STRING:
                        if (!buf_put_header_val(out_buf, p->default_val.v.str.data, p->default_val.v.str.len)) goto oom;
                        break;
                    case AXON_TYPE_INT:
                        if (!buf_put_i64(out_buf, p->default_val.v.i64)) goto oom;
                        break;
                    case AXON_TYPE_FLOAT:
                    case AXON_TYPE_DECIMAL:
                        if (!buf_put_f64(out_buf, p->default_val.v.f64)) goto oom;
                        break;
                    case AXON_TYPE_BOOL:
                        if (!buf_put_byte(out_buf, p->default_val.v.b ? '1' : '0')) goto oom;
                        break;
                    default: break;
                }
            }
        }
    }
    if (!buf_put_byte(out_buf, o.use_curly_braces ? '}' : ')')) goto oom;
    if (!buf_put_byte(out_buf, '\n')) goto oom;

    /* Emit rows */
    int64_t *delta_prev = (C > 0) ? (int64_t *)calloc(C, sizeof(int64_t)) : NULL;
    bool *has_delta_prev = (C > 0) ? (bool *)calloc(C, sizeof(bool)) : NULL;
    if (C > 0 && (!delta_prev || !has_delta_prev)) {
        free(delta_prev); free(has_delta_prev);
        goto oom;
    }

    for (size_t r = 0; r < R; r++) {
        size_t last_non_empty = 0;
        bool any_non_empty = false;

        /* Determine last column that emits non-empty content for trailing default omission */
        size_t emit_cols = C;
        if (o.omit_trailing_defaults && C > 0) {
            while (emit_cols > 0) {
                size_t c = emit_cols - 1;
                const v2_col_plan_t *p = &plans[c];
                const axon_value_t *v = &block->cells[r * C + c];
                bool is_empty_cell = false;
                if (p->has_default) { /* NOSONAR - S134 */
                    if (p->default_is_null && v->is_null) is_empty_cell = true;
                    else if (!p->default_is_null && !v->is_null && values_equal(v, &p->default_val)) is_empty_cell = true;
                } else if (p->use_delta && block->schema.fields[c].type == AXON_TYPE_INT &&
                           !v->is_null && has_delta_prev[c] && v->v.i64 == delta_prev[c] + 1) {
                    is_empty_cell = true;
                }
                if (is_empty_cell) emit_cols--; /* NOSONAR - S134 */
                else break;
            }
            (void)last_non_empty;
            (void)any_non_empty;
        }

        for (size_t c = 0; c < C; c++) { /* NOSONAR - S924 */
            const v2_col_plan_t *p = &plans[c];
            const axon_value_t *cell = &block->cells[r * C + c];
            const axon_value_t *prev = (r > 0) ? &block->cells[(r - 1) * C + c] : NULL;

            if (c >= emit_cols) {
                /* Still advance delta state if an omitted trailing cell was an I+ implicit +1 */
                if (!cell->is_null && p->use_delta && block->schema.fields[c].type == AXON_TYPE_INT) { /* NOSONAR - S134 */
                    delta_prev[c] = cell->v.i64;
                    has_delta_prev[c] = true;
                }
                continue;
            }

            if (c > 0 && !buf_put_byte(out_buf, (uint8_t)delim)) {
                free(delta_prev); free(has_delta_prev);
                goto oom;
            }

            /* Check default match -> emit empty cell */
            if (p->has_default &&
                ((p->default_is_null && cell->is_null) ||
                 (!p->default_is_null && !cell->is_null && values_equal(cell, &p->default_val)))) {
                continue;
            }

            if (cell->is_null) {
                if (!buf_put_byte(out_buf, '_')) { free(delta_prev); free(has_delta_prev); goto oom; } /* NOSONAR - S134 */
                continue;
            }

            /* Check repeat marker '^' (when it saves bytes vs direct emission) */
            if (o.enable_repeat_marker && prev && !p->use_delta && values_equal(cell, prev)) {
                bool worth_repeat = false;
                if (cell->type == AXON_TYPE_STRING && !p->use_dict && cell->v.str.len > 1) worth_repeat = true; /* NOSONAR - S134 */
                else if (cell->type == AXON_TYPE_TIMESTAMP) worth_repeat = true;
                else if (cell->type == AXON_TYPE_FLOAT || cell->type == AXON_TYPE_DECIMAL) worth_repeat = true;
                else if (cell->type == AXON_TYPE_INT && (cell->v.i64 < 0 || cell->v.i64 > 9)) worth_repeat = true;
                if (worth_repeat) { /* NOSONAR - S134 */
                    if (!buf_put_byte(out_buf, '^')) { free(delta_prev); free(has_delta_prev); goto oom; }
                    continue;
                }
            }

            /* Dict string */
            if (p->use_dict) {
                int idx = find_in_dict(p, &cell->v.str);
                if (!buf_put_i64(out_buf, idx)) { free(delta_prev); free(has_delta_prev); goto oom; } /* NOSONAR - S134 */
                continue;
            }

            switch (cell->type) {
                case AXON_TYPE_STRING:
                    if (cell->v.str.len == 0 && p->has_default) { /* NOSONAR - S134 */
                        if (!buf_put_bytes(out_buf, "\"\"", 2)) { free(delta_prev); free(has_delta_prev); goto oom; }
                    } else if (!buf_put_escaped_string(out_buf, cell->v.str.data, cell->v.str.len, delim, true)) {
                        free(delta_prev); free(has_delta_prev); goto oom;
                    }
                    break;

                case AXON_TYPE_INT:
                    if (p->use_delta && has_delta_prev[c]) { /* NOSONAR - S134 */
                        int64_t d = cell->v.i64 - delta_prev[c];
                        delta_prev[c] = cell->v.i64;
                        if (d != 1 && !buf_put_i64(out_buf, d)) {
                            free(delta_prev); free(has_delta_prev); goto oom;
                        }
                    } else {
                        delta_prev[c] = cell->v.i64;
                        has_delta_prev[c] = true;
                        if (!buf_put_i64(out_buf, cell->v.i64)) { free(delta_prev); free(has_delta_prev); goto oom; }
                    }
                    break;

                case AXON_TYPE_FLOAT:
                case AXON_TYPE_DECIMAL:
                    if (!buf_put_f64(out_buf, cell->v.f64)) { free(delta_prev); free(has_delta_prev); goto oom; } /* NOSONAR - S134 */
                    break;

                case AXON_TYPE_BOOL:
                    if (!buf_put_byte(out_buf, cell->v.b ? '1' : '0')) { free(delta_prev); free(has_delta_prev); goto oom; } /* NOSONAR - S134 */
                    break;

                case AXON_TYPE_TIMESTAMP:
                    if (p->use_delta && has_delta_prev[c]) { /* NOSONAR - S134 */
                        int64_t dsec = (cell->v.ts.ticks - delta_prev[c]) / AXON_TICKS_PER_SEC;
                        delta_prev[c] = cell->v.ts.ticks;
                        if (!buf_put_i64(out_buf, dsec)) { free(delta_prev); free(has_delta_prev); goto oom; }
                    } else {
                        delta_prev[c] = cell->v.ts.ticks;
                        has_delta_prev[c] = true;
                        if (has_base_date && (cell->v.ts.ticks % AXON_TICKS_PER_SEC) == 0) {
                            int64_t rel_ticks = cell->v.ts.ticks - base_date.ticks;
                            int64_t rel_secs = rel_ticks / AXON_TICKS_PER_SEC;
                            int64_t days = rel_secs / 86400;
                            int64_t rem = rel_secs % 86400;
                            if (rem < 0) { rem += 86400; days -= 1; }
                            if (!buf_put_i64(out_buf, days)) { free(delta_prev); free(has_delta_prev); goto oom; }
                            if (rem != 0 && (!buf_put_byte(out_buf, '+') || !buf_put_i64(out_buf, rem))) {
                                free(delta_prev); free(has_delta_prev); goto oom;
                            }
                        } else {
                            char tbuf[40];
                            size_t tn = axon_timestamp_format_iso8601(cell->v.ts, tbuf, sizeof(tbuf));
                            if (!buf_put_bytes(out_buf, tbuf, tn)) { free(delta_prev); free(has_delta_prev); goto oom; }
                        }
                    }
                    break;
            }
        }
        if (!buf_put_byte(out_buf, '\n')) { free(delta_prev); free(has_delta_prev); goto oom; }
    }

    free(delta_prev);
    free(has_delta_prev);
    free(plans);
    if (!buf_put_bytes(out_buf, "~\n", 2)) goto oom_no_plans;
    buf_nul_terminate(out_buf);
    return AXON_OK;

oom:
    free(plans);
oom_no_plans:
    axon_buffer_free(out_buf);
    return AXON_ERR_OOM;
}

/* =========================================================================
 * Columnar Binary v3 Encoder & Decoder
 * ========================================================================= */

typedef struct bin_reader {
    const uint8_t *data;
    size_t len;
    size_t pos;
} bin_reader_t;

static bool br_read_u8(bin_reader_t *r, uint8_t *out) {
    if (r->pos >= r->len) return false;
    *out = r->data[r->pos++];
    return true;
}

static bool br_read_bytes(bin_reader_t *r, const uint8_t **out, size_t n) {
    if (n > r->len - r->pos) return false;
    *out = r->data + r->pos;
    r->pos += n;
    return true;
}

static bool br_read_varu32(bin_reader_t *r, uint32_t *out) {
    uint32_t res = 0;
    unsigned shift = 0;
    for (int i = 0; i < 5; i++) {
        uint8_t b = 0;
        if (!br_read_u8(r, &b)) return false;
        res |= (uint32_t)(b & 0x7Fu) << shift;
        if ((b & 0x80u) == 0) { *out = res; return true; }
        shift += 7;
    }
    return false;
}

static bool br_read_varu64(bin_reader_t *r, uint64_t *out) {
    uint64_t res = 0;
    unsigned shift = 0;
    for (int i = 0; i < 10; i++) {
        uint8_t b = 0;
        if (!br_read_u8(r, &b)) return false;
        res |= (uint64_t)(b & 0x7Fu) << shift;
        if ((b & 0x80u) == 0) { *out = res; return true; }
        shift += 7;
    }
    return false;
}

static bool br_read_zigzag32(bin_reader_t *r, int32_t *out) {
    uint32_t u = 0;
    if (!br_read_varu32(r, &u)) return false;
    *out = (int32_t)((u >> 1) ^ (0u - (u & 1u)));
    return true;
}

static bool br_read_zigzag64(bin_reader_t *r, int64_t *out) {
    uint64_t u = 0;
    if (!br_read_varu64(r, &u)) return false;
    *out = (int64_t)((u >> 1) ^ (0ULL - (u & 1ULL)));
    return true;
}

static bool br_read_le32(bin_reader_t *r, uint32_t *out) {
    const uint8_t *p = NULL;
    if (!br_read_bytes(r, &p, 4)) return false;
    *out = (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
    return true;
}

static bool br_read_le64(bin_reader_t *r, uint64_t *out) {
    const uint8_t *p = NULL;
    if (!br_read_bytes(r, &p, 8)) return false;
    uint64_t v = 0;
    for (int i = 0; i < 8; i++) v |= ((uint64_t)p[i] << (i * 8));
    *out = v;
    return true;
}

static size_t bitmask_bytes(size_t n) { return (n + 7u) >> 3; }
static bool get_bit(const uint8_t *mask, size_t idx) { return (mask[idx >> 3] & (uint8_t)(1u << (idx & 7u))) != 0; }
static void set_bit(uint8_t *mask, size_t idx) { mask[idx >> 3] |= (uint8_t)(1u << (idx & 7u)); }

axon_status_t axon_binary_encode( /* NOSONAR - S3776 */
    const axon_block_t *block,
    const axon_binary_options_t *opts,
    axon_buffer_t *out_buf) {
    if (!block || !out_buf) return AXON_ERR_INVALID_ARG;
    memset(out_buf, 0, sizeof(*out_buf));
    axon_binary_options_t o = opts ? *opts : axon_binary_options_default();
    size_t R = block->row_count;
    size_t C = block->col_count;

    /* Check row nulls */
    bool has_row_nulls = false;
    size_t live_rows = R;
    if (block->row_nulls) {
        live_rows = 0;
        for (size_t r = 0; r < R; r++) {
            if (block->row_nulls[r]) has_row_nulls = true;
            else live_rows++;
        }
    }

    uint8_t *col_kinds = (C > 0) ? (uint8_t *)calloc(C, 1) : NULL;
    uint8_t *col_flags = (C > 0) ? (uint8_t *)calloc(C, 1) : NULL;
    if (C > 0 && (!col_kinds || !col_flags)) {
        free(col_kinds); free(col_flags);
        return AXON_ERR_OOM;
    }

    /* Inspect each column */
    for (size_t c = 0; c < C; c++) {
        axon_type_t t = block->schema.fields[c].type;
        bool has_nulls = false;
        bool fits_i32 = o.use_int32_when_fits;
        bool whole_sec = true;
        bool uniform_kind = true;
        uint8_t dt_kind = (uint8_t)AXON_DT_UTC;
        bool saw_dt = false;

        for (size_t r = 0; r < R; r++) {
            if (has_row_nulls && block->row_nulls[r]) continue;
            const axon_value_t *v = &block->cells[r * C + c];
            if (v->is_null) {
                has_nulls = true;
                continue;
            }
            if (t == AXON_TYPE_INT && fits_i32) {
                if (v->v.i64 < INT32_MIN || v->v.i64 > INT32_MAX) fits_i32 = false; /* NOSONAR - S134 */
            } else if (t == AXON_TYPE_TIMESTAMP) {
                if ((v->v.ts.ticks % AXON_TICKS_PER_SEC) != 0) whole_sec = false; /* NOSONAR - S134 */
                if (!saw_dt) { dt_kind = v->v.ts.kind; saw_dt = true; } /* NOSONAR - S134 */
                else if (v->v.ts.kind != dt_kind) uniform_kind = false;
            }
        }

        uint8_t flags = has_nulls ? AXON_BIN_COL_HAS_NULLS : 0u;
        uint8_t kind = (uint8_t)AXON_BIN_STRING;
        switch (t) {
            case AXON_TYPE_STRING: kind = (uint8_t)AXON_BIN_STRING; break;
            case AXON_TYPE_INT:
                kind = fits_i32 ? (uint8_t)AXON_BIN_INT32 : (uint8_t)AXON_BIN_INT64;
                if (o.delta_encode_ints) flags |= AXON_BIN_COL_DELTA_ENCODED;
                break;
            case AXON_TYPE_FLOAT:
            case AXON_TYPE_DECIMAL:
                kind = (uint8_t)AXON_BIN_DOUBLE;
                break;
            case AXON_TYPE_BOOL: kind = (uint8_t)AXON_BIN_BOOLEAN; break;
            case AXON_TYPE_TIMESTAMP:
                kind = (uint8_t)AXON_BIN_DATETIME;
                if (o.delta_encode_dates) flags |= AXON_BIN_COL_DELTA_ENCODED;
                if (uniform_kind) flags |= (uint8_t)(AXON_BIN_COL_UNIFORM_DT_KIND | ((dt_kind & 3u) << AXON_BIN_COL_DT_KIND_SHIFT));
                if (whole_sec) flags |= AXON_BIN_COL_WHOLE_SECOND_TICKS;
                break;
        }
        col_kinds[c] = kind;
        col_flags[c] = flags;
    }

    if (!buf_reserve(out_buf, R * (C * 8 + 1) + 128)) goto oom;

    /* Frame header */
    if (!buf_put_byte(out_buf, AXON_BINARY_VERSION_V3)) goto oom;
    if (!buf_put_byte(out_buf, has_row_nulls ? AXON_BIN_FLAG_HAS_ROW_NULLS : 0u)) goto oom;

    /* Schema */
    if (!buf_put_bin_str(out_buf, block->schema.name.data, block->schema.name.len)) goto oom;
    if (!buf_put_varu32(out_buf, (uint32_t)C)) goto oom;
    for (size_t c = 0; c < C; c++) { /* NOSONAR - S924 */
        const axon_field_def_t *f = &block->schema.fields[c];
        if (!buf_put_bin_str(out_buf, f->name.data, f->name.len)) goto oom;
        if (!buf_put_byte(out_buf, col_kinds[c])) goto oom;
        if (!buf_put_byte(out_buf, col_flags[c])) goto oom;
    }

    /* Row count & optional row null mask */
    if (!buf_put_varu32(out_buf, (uint32_t)R)) goto oom;
    if (has_row_nulls) {
        size_t mlen = bitmask_bytes(R);
        uint8_t *rmask = (uint8_t *)calloc(mlen, 1);
        if (!rmask) goto oom;
        for (size_t r = 0; r < R; r++) {
            if (block->row_nulls[r]) set_bit(rmask, r);
        }
        bool ok = buf_put_bytes(out_buf, rmask, mlen);
        free(rmask);
        if (!ok) goto oom;
    }

    /* Column payloads */
    for (size_t c = 0; c < C; c++) { /* NOSONAR - S924 */
        uint8_t kind = col_kinds[c];
        uint8_t flags = col_flags[c];

        if ((flags & AXON_BIN_COL_HAS_NULLS) != 0 && live_rows > 0) {
            size_t mlen = bitmask_bytes(live_rows);
            uint8_t *cmask = (uint8_t *)calloc(mlen, 1);
            if (!cmask) goto oom;
            size_t li = 0;
            for (size_t r = 0; r < R; r++) {
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                if (block->cells[r * C + c].is_null) set_bit(cmask, li); /* NOSONAR - S134 */
                li++;
            }
            bool ok = buf_put_bytes(out_buf, cmask, mlen);
            free(cmask);
            if (!ok) goto oom;
        }

        if (kind == AXON_BIN_STRING) {
            for (size_t r = 0; r < R; r++) {
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                if (!buf_put_bin_str(out_buf, v->v.str.data, v->v.str.len)) goto oom; /* NOSONAR - S134 */
            }
        } else if (kind == AXON_BIN_INT32) {
            bool delta = (flags & AXON_BIN_COL_DELTA_ENCODED) != 0;
            int32_t prev = 0;
            for (size_t r = 0; r < R; r++) { /* NOSONAR - S924 */
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                int32_t cur = (int32_t)v->v.i64;
                if (delta) { /* NOSONAR - S134 */
                    int32_t diff = (int32_t)((uint32_t)cur - (uint32_t)prev);
                    if (!buf_put_zigzag32(out_buf, diff)) goto oom;
                    prev = cur;
                } else {
                    if (!buf_put_le32(out_buf, (uint32_t)cur)) goto oom;
                }
            }
        } else if (kind == AXON_BIN_INT64) {
            bool delta = (flags & AXON_BIN_COL_DELTA_ENCODED) != 0;
            int64_t prev = 0;
            for (size_t r = 0; r < R; r++) { /* NOSONAR - S924 */
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                int64_t cur = v->v.i64;
                if (delta) { /* NOSONAR - S134 */
                    int64_t diff = (int64_t)((uint64_t)cur - (uint64_t)prev);
                    if (!buf_put_zigzag64(out_buf, diff)) goto oom;
                    prev = cur;
                } else {
                    if (!buf_put_le64(out_buf, (uint64_t)cur)) goto oom;
                }
            }
        } else if (kind == AXON_BIN_DOUBLE) {
            for (size_t r = 0; r < R; r++) {
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                uint64_t bits = 0;
                memcpy(&bits, &v->v.f64, 8);
                if (!buf_put_le64(out_buf, bits)) goto oom; /* NOSONAR - S134 */
            }
        } else if (kind == AXON_BIN_BOOLEAN) {
            size_t non_null = 0;
            for (size_t r = 0; r < R; r++) {
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                if (!block->cells[r * C + c].is_null) non_null++; /* NOSONAR - S134 */
            }
            if (non_null > 0) {
                size_t blen = bitmask_bytes(non_null);
                uint8_t *bmask = (uint8_t *)calloc(blen, 1);
                if (!bmask) goto oom; /* NOSONAR - S134 */
                size_t bi = 0;
                for (size_t r = 0; r < R; r++) { /* NOSONAR - S134 */
                    if (has_row_nulls && block->row_nulls[r]) continue;
                    const axon_value_t *v = &block->cells[r * C + c];
                    if (v->is_null) continue;
                    if (v->v.b) set_bit(bmask, bi);
                    bi++;
                }
                bool ok = buf_put_bytes(out_buf, bmask, blen);
                free(bmask);
                if (!ok) goto oom; /* NOSONAR - S134 */
            }
        } else if (kind == AXON_BIN_DATETIME) {
            bool delta = (flags & AXON_BIN_COL_DELTA_ENCODED) != 0;
            bool uniform = (flags & AXON_BIN_COL_UNIFORM_DT_KIND) != 0;
            bool whole = (flags & AXON_BIN_COL_WHOLE_SECOND_TICKS) != 0;
            int64_t prev = 0;
            for (size_t r = 0; r < R; r++) { /* NOSONAR - S924 */
                if (has_row_nulls && block->row_nulls[r]) continue; /* NOSONAR - S134 */
                const axon_value_t *v = &block->cells[r * C + c];
                if (v->is_null) continue; /* NOSONAR - S134 */
                int64_t unit = whole ? (v->v.ts.ticks / AXON_TICKS_PER_SEC) : v->v.ts.ticks;
                if (delta) { /* NOSONAR - S134 */
                    int64_t diff = (int64_t)((uint64_t)unit - (uint64_t)prev);
                    if (!buf_put_zigzag64(out_buf, diff)) goto oom;
                    prev = unit;
                } else {
                    if (!buf_put_le64(out_buf, (uint64_t)unit)) goto oom;
                }
                if (!uniform && !buf_put_byte(out_buf, v->v.ts.kind)) goto oom; /* NOSONAR - S134 */
            }
        }
    }

    free(col_kinds);
    free(col_flags);
    return AXON_OK;

oom:
    free(col_kinds);
    free(col_flags);
    axon_buffer_free(out_buf);
    return AXON_ERR_OOM;
}

static axon_type_t bin_kind_to_axon_type(uint8_t kind, bool *ok) {
    *ok = true;
    switch (kind) {
        case AXON_BIN_STRING: return AXON_TYPE_STRING;
        case AXON_BIN_INT32:
        case AXON_BIN_INT64:
        case 9: case 10: case 11: case 12: case 13: case 14: return AXON_TYPE_INT;
        case AXON_BIN_DOUBLE:
        case AXON_BIN_FLOAT: return AXON_TYPE_FLOAT;
        case AXON_BIN_DECIMAL: return AXON_TYPE_DECIMAL;
        case AXON_BIN_BOOLEAN: return AXON_TYPE_BOOL;
        case AXON_BIN_DATETIME: return AXON_TYPE_TIMESTAMP;
        default: *ok = false; return AXON_TYPE_STRING;
    }
}

axon_status_t axon_binary_decode( /* NOSONAR - S3776 */
    const uint8_t *data,
    size_t data_len,
    axon_document_t **out_doc) {
    if (!data || !out_doc) return AXON_ERR_INVALID_ARG;
    *out_doc = NULL;
    if (data_len < 2) return AXON_ERR_INVALID_BINARY;

    bin_reader_t br = { data, data_len, 0 };
    uint8_t version = 0;
    uint8_t flags = 0;
    if (!br_read_u8(&br, &version) || !br_read_u8(&br, &flags)) return AXON_ERR_INVALID_BINARY;
    if (version != AXON_BINARY_VERSION_V3) return AXON_ERR_UNSUPPORTED_VERSION;
    if ((flags & AXON_BIN_FLAG_COMPRESSION_MASK) != 0) return AXON_ERR_UNSUPPORTED_COMPRESSION;
    bool has_row_nulls = (flags & AXON_BIN_FLAG_HAS_ROW_NULLS) != 0;

    axon_document_t *doc = axon_document_create();
    if (!doc) return AXON_ERR_OOM;
    axon_arena_t *arena = (axon_arena_t *)doc->_arena;

    uint32_t name_len = 0;
    const uint8_t *name_ptr = NULL;
    if (!br_read_varu32(&br, &name_len) || !br_read_bytes(&br, &name_ptr, name_len)) {
        axon_document_free(doc); return AXON_ERR_INVALID_BINARY;
    }

    uint32_t col_count = 0;
    if (!br_read_varu32(&br, &col_count)) { axon_document_free(doc); return AXON_ERR_INVALID_BINARY; }

    axon_schema_t schema;
    memset(&schema, 0, sizeof(schema));
    schema.name = arena_strdup_len(arena, (const char *)name_ptr, name_len);
    schema.delimiter = '|';
    schema.version = 2;
    schema.field_count = col_count;

    uint8_t *col_kinds = NULL;
    uint8_t *col_flags = NULL;
    if (col_count > 0) {
        schema.fields = (axon_field_def_t *)arena_calloc(arena, col_count, sizeof(axon_field_def_t));
        col_kinds = (uint8_t *)calloc(col_count, 1);
        col_flags = (uint8_t *)calloc(col_count, 1);
        if (!schema.fields || !col_kinds || !col_flags) {
            free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_OOM;
        }
        for (uint32_t c = 0; c < col_count; c++) {
            uint32_t clen = 0;
            const uint8_t *cptr = NULL;
            uint8_t kind = 0;
            uint8_t cflags = 0;
            if (!br_read_varu32(&br, &clen) || !br_read_bytes(&br, &cptr, clen) ||
                !br_read_u8(&br, &kind) || !br_read_u8(&br, &cflags)) {
                free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_INVALID_BINARY;
            }
            bool ok = false;
            schema.fields[c].name = arena_strdup_len(arena, (const char *)cptr, clen);
            schema.fields[c].type = bin_kind_to_axon_type(kind, &ok);
            if (!ok) {
                free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_UNSUPPORTED_KIND;
            }
            schema.fields[c].is_nullable = (cflags & AXON_BIN_COL_HAS_NULLS) != 0;
            schema.fields[c].is_delta = (cflags & AXON_BIN_COL_DELTA_ENCODED) != 0;
            col_kinds[c] = kind;
            col_flags[c] = cflags;
        }
    }

    uint32_t row_count = 0;
    if (!br_read_varu32(&br, &row_count)) {
        free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_INVALID_BINARY;
    }
    schema.expected_row_count = (int64_t)row_count;

    axon_block_t blk;
    memset(&blk, 0, sizeof(blk));
    blk.schema = schema;
    blk.row_count = row_count;
    blk.col_count = col_count;

    size_t live_rows = row_count;
    const uint8_t *row_null_mask = NULL;
    if (has_row_nulls && row_count > 0) {
        size_t rmlen = bitmask_bytes(row_count);
        if (!br_read_bytes(&br, &row_null_mask, rmlen)) {
            free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_INVALID_BINARY;
        }
        blk.row_nulls = (bool *)arena_calloc(arena, row_count, sizeof(bool));
        if (!blk.row_nulls) { free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_OOM; }
        live_rows = 0;
        for (size_t r = 0; r < row_count; r++) {
            if (get_bit(row_null_mask, r)) blk.row_nulls[r] = true;
            else live_rows++;
        }
    }

    if (row_count > 0 && col_count > 0) {
        if ((size_t)row_count > SIZE_MAX / (size_t)col_count) {
            free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_OOM;
        }
        blk.cells = (axon_value_t *)arena_calloc(arena, (size_t)row_count * col_count, sizeof(axon_value_t));
        if (!blk.cells) { free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_OOM; }
        for (size_t r = 0; r < row_count; r++) {
            for (size_t c = 0; c < col_count; c++) {
                blk.cells[r * col_count + c].type = schema.fields[c].type;
                blk.cells[r * col_count + c].is_null = true;
            }
        }
    }

    /* Decode each column */
    for (size_t c = 0; c < col_count; c++) { /* NOSONAR - S924 */
        uint8_t kind = col_kinds[c];
        uint8_t cflags = col_flags[c];
        bool has_nulls = (cflags & AXON_BIN_COL_HAS_NULLS) != 0;
        const uint8_t *cmask = NULL;
        if (has_nulls && live_rows > 0 && !br_read_bytes(&br, &cmask, bitmask_bytes(live_rows))) {
            goto bad_bin;
        }

        if (kind == AXON_BIN_BOOLEAN) {
            size_t non_null = 0;
            size_t li = 0;
            for (size_t r = 0; r < row_count; r++) {
                if (blk.row_nulls && blk.row_nulls[r]) continue; /* NOSONAR - S134 */
                if (!cmask || !get_bit(cmask, li)) non_null++; /* NOSONAR - S134 */
                li++;
            }
            const uint8_t *bmask = NULL;
            if (non_null > 0 && !br_read_bytes(&br, &bmask, bitmask_bytes(non_null))) goto bad_bin;
            size_t bi = 0;
            li = 0;
            for (size_t r = 0; r < row_count; r++) {
                if (blk.row_nulls && blk.row_nulls[r]) continue; /* NOSONAR - S134 */
                if (!cmask || !get_bit(cmask, li)) { /* NOSONAR - S134 */
                    axon_value_t *cell = &blk.cells[r * col_count + c];
                    cell->type = AXON_TYPE_BOOL;
                    cell->is_null = false;
                    cell->v.b = get_bit(bmask, bi++);
                }
                li++;
            }
            continue;
        }

        int32_t prev32 = 0;
        int64_t prev64 = 0;
        bool delta = (cflags & AXON_BIN_COL_DELTA_ENCODED) != 0;
        bool uniform_dt = (cflags & AXON_BIN_COL_UNIFORM_DT_KIND) != 0;
        bool whole_sec = (cflags & AXON_BIN_COL_WHOLE_SECOND_TICKS) != 0;
        uint8_t uniform_kind = (uint8_t)((cflags & AXON_BIN_COL_DT_KIND_MASK) >> AXON_BIN_COL_DT_KIND_SHIFT);

        size_t li = 0;
        for (size_t r = 0; r < row_count; r++) { /* NOSONAR - S924 */
            if (blk.row_nulls && blk.row_nulls[r]) continue;
            bool is_null = (cmask != NULL) && get_bit(cmask, li);
            li++;
            if (is_null) continue;

            axon_value_t *cell = &blk.cells[r * col_count + c];
            cell->is_null = false;

            switch (kind) {
                case AXON_BIN_STRING: {
                    uint32_t slen = 0;
                    const uint8_t *sp = NULL;
                    if (!br_read_varu32(&br, &slen) || !br_read_bytes(&br, &sp, slen)) goto bad_bin; /* NOSONAR - S134 */
                    cell->type = AXON_TYPE_STRING;
                    cell->v.str = arena_strdup_len(arena, (const char *)sp, slen);
                    if (!cell->v.str.data) { free(col_kinds); free(col_flags); axon_document_free(doc); return AXON_ERR_OOM; } /* NOSONAR - S134 */
                    break;
                }
                case AXON_BIN_INT32: {
                    int32_t v = 0;
                    if (delta) { /* NOSONAR - S134 */
                        int32_t d = 0;
                        if (!br_read_zigzag32(&br, &d)) goto bad_bin;
                        v = (int32_t)((uint32_t)prev32 + (uint32_t)d);
                        prev32 = v;
                    } else {
                        uint32_t u = 0;
                        if (!br_read_le32(&br, &u)) goto bad_bin;
                        v = (int32_t)u;
                    }
                    cell->type = AXON_TYPE_INT;
                    cell->v.i64 = v;
                    break;
                }
                case AXON_BIN_INT64: {
                    int64_t v = 0;
                    if (delta) { /* NOSONAR - S134 */
                        int64_t d = 0;
                        if (!br_read_zigzag64(&br, &d)) goto bad_bin;
                        v = (int64_t)((uint64_t)prev64 + (uint64_t)d);
                        prev64 = v;
                    } else {
                        uint64_t u = 0;
                        if (!br_read_le64(&br, &u)) goto bad_bin;
                        v = (int64_t)u;
                    }
                    cell->type = AXON_TYPE_INT;
                    cell->v.i64 = v;
                    break;
                }
                case AXON_BIN_DOUBLE: {
                    uint64_t bits = 0;
                    if (!br_read_le64(&br, &bits)) goto bad_bin; /* NOSONAR - S134 */
                    double dv = 0.0;
                    memcpy(&dv, &bits, 8);
                    cell->type = AXON_TYPE_FLOAT;
                    cell->v.f64 = dv;
                    break;
                }
                case AXON_BIN_FLOAT: {
                    uint32_t bits = 0;
                    if (!br_read_le32(&br, &bits)) goto bad_bin; /* NOSONAR - S134 */
                    float fv = 0.0f;
                    memcpy(&fv, &bits, 4);
                    cell->type = AXON_TYPE_FLOAT;
                    cell->v.f64 = (double)fv;
                    break;
                }
                case AXON_BIN_DATETIME: {
                    int64_t unit = 0;
                    if (delta) { /* NOSONAR - S134 */
                        int64_t d = 0;
                        if (!br_read_zigzag64(&br, &d)) goto bad_bin;
                        unit = (int64_t)((uint64_t)prev64 + (uint64_t)d);
                        prev64 = unit;
                    } else {
                        uint64_t u = 0;
                        if (!br_read_le64(&br, &u)) goto bad_bin;
                        unit = (int64_t)u;
                    }
                    uint8_t k = uniform_dt ? uniform_kind : (uint8_t)AXON_DT_UTC;
                    if (!uniform_dt && !br_read_u8(&br, &k)) goto bad_bin; /* NOSONAR - S134 */
                    cell->type = AXON_TYPE_TIMESTAMP;
                    cell->v.ts.ticks = whole_sec ? (unit * AXON_TICKS_PER_SEC) : unit;
                    cell->v.ts.kind = k;
                    break;
                }
                case AXON_BIN_DECIMAL: {
                    uint32_t lo = 0;
                    uint32_t mid = 0;
                    uint32_t hi = 0;
                    uint32_t dflags = 0;
                    if (!br_read_le32(&br, &lo) || !br_read_le32(&br, &mid) || /* NOSONAR - S134 */
                        !br_read_le32(&br, &hi) || !br_read_le32(&br, &dflags)) goto bad_bin;
                    double mag = (double)lo + (double)mid * 4294967296.0 + (double)hi * 18446744073709551616.0;
                    int scale = (int)((dflags >> 16) & 0xFFu);
                    if (scale > 0) mag /= pow(10.0, (double)scale); /* NOSONAR - S134 */
                    if ((dflags & 0x80000000u) != 0) mag = -mag; /* NOSONAR - S134 */
                    cell->type = AXON_TYPE_DECIMAL;
                    cell->v.f64 = mag;
                    break;
                }
                default:
                    free(col_kinds); free(col_flags); axon_document_free(doc);
                    return AXON_ERR_UNSUPPORTED_KIND;
            }
        }
    }

    free(col_kinds);
    free(col_flags);

    if (doc_append_schema(doc, &blk.schema) != AXON_OK ||
        doc_append_block(doc, &blk, NULL) != AXON_OK) {
        axon_document_free(doc);
        return AXON_ERR_OOM;
    }

    *out_doc = doc;
    return AXON_OK;

bad_bin:
    free(col_kinds);
    free(col_flags);
    axon_document_free(doc);
    return AXON_ERR_INVALID_BINARY;
}
