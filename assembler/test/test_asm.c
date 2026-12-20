#if !defined(_WIN32) && !defined(_POSIX_C_SOURCE)
#  define _POSIX_C_SOURCE 200809L
#endif

#ifndef AXON_ASM_STATIC
#define AXON_ASM_STATIC
#endif
#include "axon_asm.h"

#include <assert.h>
#include <inttypes.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#  define WIN32_LEAN_AND_MEAN
#  include <Windows.h>
static double now_seconds(void) {
    static LARGE_INTEGER freq = {0};
    LARGE_INTEGER t;
    if (freq.QuadPart == 0) QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&t);
    return (double)t.QuadPart / (double)freq.QuadPart;
}
#else
#  include <time.h>
static double now_seconds(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec + (double)ts.tv_nsec * 1e-9;
}
#endif

static const char* tier_name(uint32_t tier) {
    switch (tier) {
        case AXON_ISA_AVX512: return "AVX-512BW+VL (64B/iter)";
        case AXON_ISA_AVX2:   return "AVX2+BMI1+POPCNT (32B/iter)";
        case AXON_ISA_SSE42:  return "SSE4.2 (16B/iter)";
        default:              return "Scalar (1B/iter)";
    }
}

static void print_caps(uint64_t caps) {
    if (caps & AXON_CPU_SSE2)          printf(" SSE2");
    if (caps & AXON_CPU_SSSE3)         printf(" SSSE3");
    if (caps & AXON_CPU_SSE41)         printf(" SSE4.1");
    if (caps & AXON_CPU_SSE42)         printf(" SSE4.2");
    if (caps & AXON_CPU_POPCNT)        printf(" POPCNT");
    if (caps & AXON_CPU_PCLMULQDQ)     printf(" PCLMULQDQ");
    if (caps & AXON_CPU_AVX)           printf(" AVX");
    if (caps & AXON_CPU_AVX2)          printf(" AVX2");
    if (caps & AXON_CPU_BMI1)          printf(" BMI1");
    if (caps & AXON_CPU_BMI2)          printf(" BMI2");
    if (caps & AXON_CPU_FMA)           printf(" FMA");
    if (caps & AXON_CPU_AVX512F)       printf(" AVX512F");
    if (caps & AXON_CPU_AVX512BW)      printf(" AVX512BW");
    if (caps & AXON_CPU_AVX512VL)      printf(" AVX512VL");
    if (caps & AXON_CPU_AVX512VBMI)    printf(" AVX512VBMI");
    if (caps & AXON_CPU_AVX_VNNI)      printf(" AVX-VNNI");
    if (caps & AXON_CPU_AMD_LZCNT)     printf(" LZCNT");
    if (caps & AXON_CPU_AMD_SSE4A)     printf(" SSE4a(AMD)");
    if (caps & AXON_CPU_AMD_PREFETCHW) printf(" PREFETCHW");
    if (caps & AXON_CPU_INTEL_HYBRID)  printf(" Intel-Hybrid");
    printf("\n");
}

static void verify_all_tiers(uint64_t hw_caps) {
    uint64_t tiers[] = {
        AXON_CPU_NONE,
        AXON_CPU_SSE42 | AXON_CPU_POPCNT,
        AXON_CPU_AVX2 | AXON_CPU_BMI1 | AXON_CPU_POPCNT,
        AXON_ISA_AUTO
    };
    const char* names[] = { "Scalar", "SSE4.2", "AVX2+BMI1", "AUTO" };

    const char* sample =
        "1001|Alice Johnson|alice.johnson@engineering.example.com|Engineering|142500.50|1|2024-06-15T10:30:00Z\n"
        "1002|Bob \"The Builder\"|bob@ops.example.com|Operations|118000.00|0|2024-06-16T11:45:00Z\n"
        "1003|Carol\\|Smith|carol@product.example.com|Product|131250.75|1|2024-06-17T08:15:00Z\n";
    size_t slen = strlen(sample);
    size_t expected_nl = (size_t)(strchr(sample, '\n') - sample);

    for (int t = 0; t < 4; t++) {
        uint64_t flags = tiers[t];
        size_t nl = axon_asm_find_line_end((const uint8_t*)sample, slen, flags);
        assert(nl == expected_nl);

        size_t rows = axon_asm_count_rows((const uint8_t*)sample, slen, flags);
        assert(rows == 3);

        /* Clean string vs escaped strings */
        const char* clean = "EngineeringDepartmentWithLongIdentifierForAvx2Testing1234567890";
        const char* dirty = "EngineeringDepartmentWithLongIdentifierForAvx2Testing|PipeInside";
        assert(axon_asm_needs_escape((const uint8_t*)clean, strlen(clean), '|', flags) == 0);
        assert(axon_asm_needs_escape((const uint8_t*)dirty, strlen(dirty), '|', flags) == 1);

        /* First row: 6 pipe delimiters, no special chars */
        uint32_t offsets[16];
        int32_t has_spec = -1;
        size_t dcnt = axon_asm_index_row_delims(
            (const uint8_t*)sample, expected_nl, '|', offsets, 16, &has_spec, flags);
        assert(dcnt == 6);
        assert(has_spec == 0);
        assert(offsets[0] == 4);
        assert(offsets[1] == 18);

        /* Second row: contains quotes -> has_spec == 1 */
        const char* row2 = sample + expected_nl + 1;
        size_t row2_len = (size_t)(strchr(row2, '\n') - row2);
        dcnt = axon_asm_index_row_delims(
            (const uint8_t*)row2, row2_len, '|', offsets, 16, &has_spec, flags);
        assert(dcnt == 6);
        assert(has_spec == 1);

        /* find_delim_or_special */
        size_t first_d = axon_asm_find_delim_or_special((const uint8_t*)sample, slen, '|', flags);
        assert(first_d == 4);

        /* copy_if_clean: clean short & long strings vs dirty */
        uint8_t copy_buf[128];
        assert(axon_asm_copy_if_clean((const uint8_t*)clean, strlen(clean), '|', copy_buf, flags) == strlen(clean));
        assert(memcmp(copy_buf, clean, strlen(clean)) == 0);
        assert(axon_asm_copy_if_clean((const uint8_t*)"Alice Smith", 11, '|', copy_buf, flags) == 11);
        assert(memcmp(copy_buf, "Alice Smith", 11) == 0);
        assert(axon_asm_copy_if_clean((const uint8_t*)dirty, strlen(dirty), '|', copy_buf, flags) == (size_t)-1);

        /* index_fields expects 22 markers across 3 rows (7, 7, and 8 including escaped delimiter) */
        uint32_t foffsets[32];
        int32_t fspec = -1;
        size_t fcnt = axon_asm_index_fields((const uint8_t*)sample, slen, '|', foffsets, 32, &fspec, flags);
        assert(fcnt == 22);
        assert(fspec == 1);
        assert(foffsets[0] == 4);
        assert(foffsets[6] == expected_nl);

        /* pack_bools & unpack_bools round-trip across non-multiple-of-32 count */
        uint8_t b_in[73];
        uint8_t b_out[73];
        uint8_t b_packed[16];
        for (int bi = 0; bi < 73; bi++) b_in[bi] = (uint8_t)((bi * 7 + 1) % 3 != 0);
        size_t pbytes = axon_asm_pack_bools(b_in, 73, b_packed, flags);
        assert(pbytes == 10);
        memset(b_out, 0xCC, sizeof(b_out));
        axon_asm_unpack_bools(b_packed, 73, b_out);
        assert(memcmp(b_in, b_out, 73) == 0);

        printf("  [PASS] Tier %-10s -> active: %s\n", names[t], tier_name(axon_asm_select_tier(flags)));
    }
    (void)hw_caps;
}

static void verify_int_and_binary_kernels(void) {
    int64_t values[] = {
        0, 1, -1, 42, -42, 99, 100, 101, 9999, 10000,
        123456789012345LL, -98765432109876LL,
        INT64_MAX, INT64_MIN
    };
    size_t n = sizeof(values) / sizeof(values[0]);
    uint8_t buf[32];

    for (size_t i = 0; i < n; i++) {
        size_t len = axon_asm_format_i64(values[i], buf);
        buf[len] = 0;
        char ref[32];
        int ref_len = snprintf(ref, sizeof(ref), "%" PRId64, values[i]);
        assert((int)len == ref_len);
        assert(memcmp(buf, ref, len) == 0);

        int64_t parsed = 0;
        int32_t ok = axon_asm_parse_i64(buf, len, &parsed);
        assert(ok == 1);
        assert(parsed == values[i]);
    }

    /* Invalid & overflow cases */
    int64_t dummy = 0;
    assert(axon_asm_parse_i64((const uint8_t*)"", 0, &dummy) == 0);
    assert(axon_asm_parse_i64((const uint8_t*)"-", 1, &dummy) == 0);
    assert(axon_asm_parse_i64((const uint8_t*)"12x3", 4, &dummy) == 0);
    assert(axon_asm_parse_i64((const uint8_t*)"9223372036854775808", 19, &dummy) == 0);
    assert(axon_asm_parse_i64((const uint8_t*)"-9223372036854775809", 20, &dummy) == 0);
    assert(axon_asm_parse_i64((const uint8_t*)"+12345", 6, &dummy) == 1 && dummy == 12345);
    printf("  [PASS] axon_asm_parse_i64 & axon_asm_format_i64 (including INT64_MIN/MAX & overflow)\n");

    /* Binary v3 columnar ZigZag + Delta + VarInt round-trip */
    int64_t seq[1024];
    int64_t dec[1024];
    uint8_t wire[1024 * 10];
    for (int i = 0; i < 1024; i++) {
        seq[i] = (i % 7 == 0) ? (1000000LL + i * 13LL) : (1000000LL - i * 5LL);
    }
    seq[1022] = INT64_MAX / 2;
    seq[1023] = INT64_MIN / 2;

    size_t encoded = axon_asm_zigzag_delta_encode_i64(seq, 1024, wire, sizeof(wire));
    assert(encoded > 0 && encoded < 4000);
    size_t consumed = axon_asm_zigzag_delta_decode_i64(wire, encoded, dec, 1024);
    assert(consumed == encoded);
    assert(memcmp(seq, dec, sizeof(seq)) == 0);

    /* Int32 columnar ZigZag + Delta + VarInt round-trip including INT32_MIN/MAX & AVX2 edge cases */
    int32_t seq32[1024];
    int32_t dec32[1024];
    for (int i = 0; i < 1024; i++) seq32[i] = 1000 + i * 3 - (i % 7) * 5;
    seq32[15] = INT32_MAX;
    seq32[16] = INT32_MIN;
    seq32[17] = INT32_MAX;
    seq32[500] = INT32_MAX - 400;
    for (int i = 501; i < 520; i++) seq32[i] = seq32[i - 1] + 20;
    seq32[520] = INT32_MIN + 400;
    for (int i = 521; i < 540; i++) seq32[i] = seq32[i - 1] - 20;
    seq32[1022] = INT32_MAX;
    seq32[1023] = INT32_MIN;
    size_t enc32 = axon_asm_zigzag_delta_encode_i32(seq32, 1024, wire, sizeof(wire));
    assert(enc32 > 0 && enc32 < 3000);
    size_t con32 = axon_asm_zigzag_delta_decode_i32(wire, enc32, dec32, 1024);
    assert(con32 == enc32);
    assert(memcmp(seq32, dec32, sizeof(seq32)) == 0);

    /* Test small & boundary counts + overflow/truncation guards */
    const size_t counts32[] = { 1, 7, 8, 9, 10, 16, 17, 31, 32, 33, 64, 65, 1000 };
    for (size_t ci = 0; ci < sizeof(counts32) / sizeof(counts32[0]); ci++) {
        size_t cnt = counts32[ci];
        size_t e = axon_asm_zigzag_delta_encode_i32(seq32, cnt, wire, sizeof(wire));
        assert(e > 0);
        memset(dec32, 0xCC, cnt * sizeof(int32_t));
        size_t d = axon_asm_zigzag_delta_decode_i32(wire, e, dec32, cnt);
        assert(d == e);
        assert(memcmp(seq32, dec32, cnt * sizeof(int32_t)) == 0);
        assert(axon_asm_zigzag_delta_encode_i32(seq32, cnt, wire, e - 1) == 0);
        assert(axon_asm_zigzag_delta_decode_i32(wire, e - 1, dec32, cnt) == 0);
    }

    /* Pack & unpack booleans across all AVX2/64/32/8/tail lengths */
    const size_t bool_counts[] = { 1, 7, 8, 15, 16, 31, 32, 33, 63, 64, 65, 95, 96, 97, 1000 };
    uint8_t b_src[1024];
    uint8_t b_dst[1024];
    uint8_t b_pk[160];
    for (size_t i = 0; i < 1024; i++) b_src[i] = (uint8_t)(((i * 37 + 13) % 5) != 0);
    for (size_t bi = 0; bi < sizeof(bool_counts) / sizeof(bool_counts[0]); bi++) {
        size_t cnt = bool_counts[bi];
        size_t p = axon_asm_pack_bools(b_src, cnt, b_pk, AXON_ISA_AUTO);
        assert(p == ((cnt + 7) >> 3));
        memset(b_dst, 0xCC, cnt);
        axon_asm_unpack_bools(b_pk, cnt, b_dst);
        assert(memcmp(b_src, b_dst, cnt) == 0);
    }
    printf("  [PASS] axon_asm_zigzag_delta_encode/decode_i64 (%zu B) & i32 (%zu B) + AVX2 edge cases\n", encoded, enc32);
}

static int cmp_double(const void* a, const void* b) {
    double da = *(const double*)a;
    double db = *(const double*)b;
    return (da > db) - (da < db);
}

static void benchmark_isa_tiers(void) {
    /* Generate ~88 KB realistic 1,000-row AXON UTF-8 payload */
    size_t cap = 128 * 1024;
    uint8_t* payload = (uint8_t*)malloc(cap);
    size_t pos = 0;
    for (int i = 0; i < 1000; i++) {
        pos += (size_t)snprintf((char*)payload + pos, cap - pos,
            "%d|Employee_%d|emp%d@company.example.com|Engineering|%d.50|%d|2024-06-15T10:30:00Z\n",
            i + 1, i, i, 75000 + (i % 50) * 1000, i & 1);
    }

    printf("\n=== x86-64 Assembly Raw SIMD Micro-Kernels (1,000-row payload, %zu bytes) ===\n", pos);
    uint64_t flags_list[] = {
        AXON_CPU_NONE,
        AXON_CPU_SSE42 | AXON_CPU_POPCNT,
        AXON_CPU_AVX2 | AXON_CPU_BMI1 | AXON_CPU_POPCNT
    };
    const char* label_list[] = { "Scalar", "SSE4.2", "AVX2+BMI1" };
    const int iters = 20000;
    uint32_t offsets[16384];
    int32_t has_spec = 0;

    for (int t = 0; t < 3; t++) {
        uint64_t f = flags_list[t];
        volatile size_t sink = 0; /* NOSONAR - S3687: single-threaded benchmark DCE barrier */
        for (int w = 0; w < 500; w++) sink += axon_asm_count_rows(payload, pos, f);

        double cnt_samples[5];
        double idx_samples[5];
        for (int s = 0; s < 5; s++) {
            double t0 = now_seconds();
            for (int r = 0; r < iters; r++) {
                sink += axon_asm_count_rows(payload, pos, f);
            }
            cnt_samples[s] = ((now_seconds() - t0) / iters) * 1e6;

            t0 = now_seconds();
            for (int r = 0; r < iters; r++) {
                sink += axon_asm_index_row_delims(payload, pos, '|', offsets, 16384, &has_spec, f);
            }
            idx_samples[s] = ((now_seconds() - t0) / iters) * 1e6;
        }
        qsort(cnt_samples, 5, sizeof(double), cmp_double);
        qsort(idx_samples, 5, sizeof(double), cmp_double);
        double cnt_us = cnt_samples[2];
        double idx_us = idx_samples[2];
        double gbps_cnt = ((double)pos / (cnt_us * 1e-6)) / 1e9;
        double gbps_idx = ((double)pos / (idx_us * 1e-6)) / 1e9;

        printf("  %-10s | count_rows: %6.2f us (%6.2f GB/s) | index_delims: %6.2f us (%5.2f GB/s) [sink=%zu]\n",
            label_list[t], cnt_us, gbps_cnt, idx_us, gbps_idx, sink & 1);
    }

    free(payload);
}

/* ============================================================================
 * End-to-End 1,000-Employee AXON Benchmark Driven by x86-64 Assembly Kernels
 * Exact 7-column Employee schema:
 *   id:I, name:S, email:S, department:S, salary:D (cents-exact), yearsExperience:I, active:B
 * Emits wire-compatible AXON v1 UTF-8 and AXON Binary v3 columnar frames.
 * ============================================================================ */

typedef struct EmpSlice {
    const uint8_t* ptr;
    uint32_t len;
} EmpSlice;

typedef struct EmpRow {
    int64_t  id;
    EmpSlice name;
    EmpSlice email;
    EmpSlice department;
    int64_t  salary_cents; /* exact 2-decimal fixed-point (salary * 100) */
    int64_t  years_exp;
    uint8_t  active;
} EmpRow;

static inline uint8_t* write_varu32(uint8_t* p, uint32_t v) {
    while (v >= 0x80u) {
        *p++ = (uint8_t)((v & 0x7Fu) | 0x80u);
        v >>= 7;
    }
    *p++ = (uint8_t)v;
    return p;
}

static inline const uint8_t* read_varu32(const uint8_t* p, const uint8_t* end, uint32_t* out) {
    if (!p || !end) return NULL;
    uint32_t v = 0;
    unsigned shift = 0;
    while (p < end) {
        uint8_t b = *p++;
        v |= (uint32_t)(b & 0x7Fu) << shift;
        if ((b & 0x80u) == 0) {
            *out = v;
            return p;
        }
        shift += 7;
    }
    return NULL;
}

static inline uint8_t* write_bin_str(uint8_t* p, const uint8_t* s, uint32_t len) {
    if (len < 0x80u) {
        *p++ = (uint8_t)len;
    } else {
        p = write_varu32(p, len);
    }
    memcpy(p, s, len);
    return p + len;
}

static size_t asm_v1_serialize_employees(
    const EmpRow* rows,
    size_t count,
    uint8_t* out_buf,
    uint64_t isa_flags)
{
    static const char kHeader[] =
        "`Employee[1000](id:I,name:S,email:S,department:S,salary:D,yearsExperience:I,active:B)\n";
    uint8_t* p = out_buf;
    memcpy(p, kHeader, sizeof(kHeader) - 1);
    p += sizeof(kHeader) - 1;

    for (size_t i = 0; i < count; i++) {
        const EmpRow* r = &rows[i];

        /* id */
        p += axon_asm_format_i64(r->id, p);
        *p++ = '|';

        /* name (fused SIMD/LUT validate + copy) */
        size_t n = axon_asm_copy_if_clean(r->name.ptr, r->name.len, '|', p, isa_flags);
        if (n != (size_t)-1) p += n;
        *p++ = '|';

        /* email */
        n = axon_asm_copy_if_clean(r->email.ptr, r->email.len, '|', p, isa_flags);
        if (n != (size_t)-1) p += n;
        *p++ = '|';

        /* department */
        n = axon_asm_copy_if_clean(r->department.ptr, r->department.len, '|', p, isa_flags);
        if (n != (size_t)-1) p += n;
        *p++ = '|';

        /* salary (exact 2 decimal places via axon_asm_format_i64) */
        int64_t whole = r->salary_cents / 100;
        int64_t frac  = r->salary_cents % 100;
        p += axon_asm_format_i64(whole, p);
        *p++ = '.';
        *p++ = (uint8_t)('0' + (frac / 10));
        *p++ = (uint8_t)('0' + (frac % 10));
        *p++ = '|';

        /* yearsExperience */
        p += axon_asm_format_i64(r->years_exp, p);
        *p++ = '|';

        /* active */
        *p++ = r->active ? '1' : '0';
        *p++ = '\n';
    }

    *p++ = '~';
    *p++ = '\n';
    return (size_t)(p - out_buf);
}

static size_t asm_v1_parse_employees(
    const uint8_t* data,
    size_t len,
    EmpRow* out_rows,
    size_t max_rows,
    uint32_t* scratch_fields,
    size_t max_fields,
    uint64_t isa_flags)
{
    /* Skip header line using SIMD find_line_end */
    size_t hdr_end = axon_asm_find_line_end(data, len, isa_flags);
    if (hdr_end >= len) return 0;

    const uint8_t* body = data + hdr_end + 1;
    size_t body_len = len - (hdr_end + 1);

    /* Single-pass AVX2 structural indexer: emits ALL '|' AND '\n' offsets in one pass! */
    int32_t has_spec = 0;
    size_t total_fields = axon_asm_index_fields(
        body, body_len, '|', scratch_fields, max_fields, &has_spec, isa_flags);
    (void)has_spec;

    size_t row_idx = 0;
    size_t f_idx = 0;
    size_t pos = 0;

    while (pos < body_len && row_idx < max_rows) { /* NOSONAR - S924: terminator and bounds early exit */
        if (body[pos] == '~') break;
        if (f_idx + 7 > total_fields) break;

        uint32_t d0 = scratch_fields[f_idx + 0];
        uint32_t d1 = scratch_fields[f_idx + 1];
        uint32_t d2 = scratch_fields[f_idx + 2];
        uint32_t d3 = scratch_fields[f_idx + 3];
        uint32_t d4 = scratch_fields[f_idx + 4];
        uint32_t d5 = scratch_fields[f_idx + 5];
        uint32_t nl = scratch_fields[f_idx + 6];
        f_idx += 7;

        EmpRow* r = &out_rows[row_idx++];
        axon_asm_parse_i64(body + pos, d0 - pos, &r->id);

        r->name.ptr       = body + d0 + 1;
        r->name.len       = d1 - (d0 + 1);
        r->email.ptr      = body + d1 + 1;
        r->email.len      = d2 - (d1 + 1);
        r->department.ptr = body + d2 + 1;
        r->department.len = d3 - (d2 + 1);

        /* Parse salary cents (e.g. 142500.50) via axon_asm_parse_i64 */
        const uint8_t* sp = body + d3 + 1;
        uint32_t slen = d4 - (d3 + 1);
        int64_t whole = 0;
        if (slen >= 4 && sp[slen - 3] == '.') {
            axon_asm_parse_i64(sp, slen - 3, &whole);
            r->salary_cents = whole * 100 + (int64_t)(sp[slen - 2] - '0') * 10 + (int64_t)(sp[slen - 1] - '0');
        } else {
            axon_asm_parse_i64(sp, slen, &whole);
            r->salary_cents = whole * 100;
        }

        axon_asm_parse_i64(body + d4 + 1, d5 - (d4 + 1), &r->years_exp);
        r->active = (body[d5 + 1] == '1') ? 1u : 0u;

        pos = nl + 1;
    }

    return row_idx;
}

static size_t asm_binv3_encode_employees( /* NOSONAR - S107: benchmark encoder scratch buffers */
    const EmpRow* rows,
    size_t count,
    uint8_t* out_buf,
    size_t out_cap,
    int64_t* col_ids,
    int64_t* col_years,
    double* col_salaries,
    uint8_t* col_bools)
{
    /* Wire-compatible AXON Binary v3 columnar frame header */
    static const uint8_t kBinHeader[] = {
        0x03, 0x00,                                           /* v3, flags=0 */
        8, 'E','m','p','l','o','y','e','e',                   /* schema name */
        7,                                                    /* 7 columns */
        2, 'i','d',                                 3, 0x02,  /* INT64 | DELTA */
        4, 'n','a','m','e',                         1, 0x00,  /* STRING */
        5, 'e','m','a','i','l',                     1, 0x00,  /* STRING */
        10,'d','e','p','a','r','t','m','e','n','t', 1, 0x00,  /* STRING */
        6, 's','a','l','a','r','y',                 4, 0x00,  /* DOUBLE */
        15,'y','e','a','r','s','E','x','p','e','r','i','e','n','c','e', 3, 0x02, /* INT64 | DELTA */
        6, 'a','c','t','i','v','e',                 6, 0x00   /* BOOLEAN */
    };

    uint8_t* p = out_buf;
    const uint8_t* end = out_buf + out_cap;
    memcpy(p, kBinHeader, sizeof(kBinHeader));
    p += sizeof(kBinHeader);
    p = write_varu32(p, (uint32_t)count);

    /* Extract numeric & bool columns for contiguous assembly encoding */
    for (size_t i = 0; i < count; i++) {
        col_ids[i]      = rows[i].id;
        col_years[i]    = rows[i].years_exp;
        col_salaries[i] = (double)rows[i].salary_cents * 0.01;
        col_bools[i]    = rows[i].active;
    }

    /* Col 0: id (ASM ZigZag + Delta + VarInt) */
    p += axon_asm_zigzag_delta_encode_i64(col_ids, count, p, (size_t)(end - p));

    /* Col 1: name */
    for (size_t i = 0; i < count; i++) {
        p = write_bin_str(p, rows[i].name.ptr, rows[i].name.len);
    }

    /* Col 2: email */
    for (size_t i = 0; i < count; i++) {
        p = write_bin_str(p, rows[i].email.ptr, rows[i].email.len);
    }

    /* Col 3: department */
    for (size_t i = 0; i < count; i++) {
        p = write_bin_str(p, rows[i].department.ptr, rows[i].department.len);
    }

    /* Col 4: salary (IEEE-754 little-endian double[]) */
    size_t sal_bytes = count * sizeof(double);
    memcpy(p, col_salaries, sal_bytes);
    p += sal_bytes;

    /* Col 5: yearsExperience (ASM ZigZag + Delta + VarInt) */
    p += axon_asm_zigzag_delta_encode_i64(col_years, count, p, (size_t)(end - p));

    /* Col 6: active (AVX2 bit-packed bools via axon_asm_pack_bools) */
    p += axon_asm_pack_bools(col_bools, count, p, AXON_ISA_AUTO);

    return (size_t)(p - out_buf);
}

static size_t asm_binv3_decode_employees(
    const uint8_t* data,
    size_t len,
    EmpRow* out_rows,
    size_t max_rows,
    int64_t* col_ids,
    int64_t* col_years,
    uint8_t* col_bools)
{
    const uint8_t* p = data;
    const uint8_t* end = data + len;
    if (len < 4 || p[0] != 0x03) return 0;
    p += 2; /* version + flags */

    /* Skip schema header */
    uint32_t sname_len = 0;
    uint32_t col_count = 0;
    uint32_t row_count = 0;
    p = read_varu32(p, end, &sname_len);
    if (!p || (size_t)(end - p) < sname_len) return 0;
    p += sname_len;
    p = read_varu32(p, end, &col_count);
    if (!p) return 0;
    for (uint32_t c = 0; c < col_count; c++) {
        uint32_t flen = 0;
        p = read_varu32(p, end, &flen);
        if (!p || (size_t)(end - p) < flen + 2) return 0;
        p += flen + 2; /* name + kind + flags */
    }
    p = read_varu32(p, end, &row_count);
    if (!p) return 0;
    if (row_count > max_rows) row_count = (uint32_t)max_rows;

    /* Col 0: id (ASM ZigZag + Delta + VarInt decode) */
    size_t c0 = axon_asm_zigzag_delta_decode_i64(p, (size_t)(end - p), col_ids, row_count);
    if (c0 == 0 && row_count > 0) return 0;
    p += c0;

    /* Col 1: name (zero-copy slice) */
    for (uint32_t i = 0; i < row_count; i++) {
        if (p >= end) return 0;
        uint32_t sl = *p++;
        if (sl >= 0x80u) { p--; p = read_varu32(p, end, &sl); if (!p) return 0; }
        if ((size_t)(end - p) < sl) return 0;
        out_rows[i].name.ptr = p;
        out_rows[i].name.len = sl;
        p += sl;
    }

    /* Col 2: email (zero-copy slice) */
    for (uint32_t i = 0; i < row_count; i++) {
        if (p >= end) return 0;
        uint32_t sl = *p++;
        if (sl >= 0x80u) { p--; p = read_varu32(p, end, &sl); if (!p) return 0; }
        if ((size_t)(end - p) < sl) return 0;
        out_rows[i].email.ptr = p;
        out_rows[i].email.len = sl;
        p += sl;
    }

    /* Col 3: department (zero-copy slice) */
    for (uint32_t i = 0; i < row_count; i++) {
        if (p >= end) return 0;
        uint32_t sl = *p++;
        if (sl >= 0x80u) { p--; p = read_varu32(p, end, &sl); if (!p) return 0; }
        if ((size_t)(end - p) < sl) return 0;
        out_rows[i].department.ptr = p;
        out_rows[i].department.len = sl;
        p += sl;
    }

    /* Col 4: salary (IEEE-754 double[]) */
    const double* sals = (const double*)p;
    p += (size_t)row_count * sizeof(double);

    /* Col 5: yearsExperience (ASM ZigZag + Delta + VarInt decode) */
    size_t c5 = axon_asm_zigzag_delta_decode_i64(p, (size_t)(end - p), col_years, row_count);
    if (c5 == 0 && row_count > 0) return 0;
    p += c5;

    /* Col 6: active (unpacked via axon_asm_unpack_bools) */
    axon_asm_unpack_bools(p, row_count, col_bools);

    for (uint32_t i = 0; i < row_count; i++) {
        out_rows[i].id           = col_ids[i];
        out_rows[i].salary_cents = (int64_t)(sals[i] * 100.0 + 0.5);
        out_rows[i].years_exp    = col_years[i];
        out_rows[i].active       = col_bools[i];
    }

    return row_count;
}

static void benchmark_1000_employees_asm(void) { /* NOSONAR - S3776: end-to-end benchmark driver */
    static const char* kFirst[] = {
        "Alice","Bob","Carol","Dave","Eve","Frank","Grace","Henry","Ivy","Jack",
        "Kate","Leo","Mia","Noah","Olivia","Peter","Quinn","Rose","Sam","Tina"
    };
    static const char* kLast[] = {
        "Smith","Johnson","Williams","Brown","Jones","Garcia","Miller","Davis",
        "Rodriguez","Martinez","Hernandez","Lopez","Gonzalez","Wilson","Anderson"
    };
    static const char* kDept[] = {
        "Engineering","Sales","Marketing","Finance","HR","Operations","Legal","Support"
    };

    const size_t N = 1000;
    EmpRow* src = (EmpRow*)calloc(N, sizeof(EmpRow));
    EmpRow* dst = (EmpRow*)calloc(N, sizeof(EmpRow));
    char* str_arena = (char*)malloc(128 * 1024);
    size_t arena_pos = 0;

    /* Deterministic 1,000-Employee dataset matching the cross-language 7-column schema */
    uint32_t rng = 42u;
    for (size_t i = 0; i < N; i++) {
        rng = rng * 1664525u + 1013904223u;
        const char* fn = kFirst[(rng >> 16) % 20u];
        rng = rng * 1664525u + 1013904223u;
        const char* ln = kLast[(rng >> 16) % 15u];
        rng = rng * 1664525u + 1013904223u;
        const char* dp = kDept[(rng >> 16) % 8u];
        rng = rng * 1664525u + 1013904223u;
        int64_t sal_cents = 5000000LL + (int64_t)((rng >> 8) % 15000000u);
        rng = rng * 1664525u + 1013904223u;
        int64_t yrs = 1 + (int64_t)((rng >> 16) % 29u);
        rng = rng * 1664525u + 1013904223u;
        uint8_t act = ((rng >> 16) % 10u) != 0 ? 1u : 0u;

        char* np = str_arena + arena_pos;
        int nlen = snprintf(np, 64, "%s %s", fn, ln);
        arena_pos += (size_t)nlen + 1;

        char* ep = str_arena + arena_pos;
        int elen = snprintf(ep, 96, "%s.%s@example.com", fn, ln);
        for (int k = 0; k < elen; k++) {
            if (ep[k] >= 'A' && ep[k] <= 'Z') ep[k] = (char)(ep[k] + 32);
        }
        arena_pos += (size_t)elen + 1;

        src[i].id             = (int64_t)(i + 1);
        src[i].name.ptr       = (const uint8_t*)np;
        src[i].name.len       = (uint32_t)nlen;
        src[i].email.ptr      = (const uint8_t*)ep;
        src[i].email.len      = (uint32_t)elen;
        src[i].department.ptr = (const uint8_t*)dp;
        src[i].department.len = (uint32_t)strlen(dp);
        src[i].salary_cents   = sal_cents;
        src[i].years_exp      = yrs;
        src[i].active         = act;
    }

    uint8_t* v1_buf  = (uint8_t*)malloc(128 * 1024);
    uint8_t* bin_buf = (uint8_t*)malloc(128 * 1024);
    uint32_t* scratch_fields = (uint32_t*)malloc(16384 * sizeof(uint32_t));
    int64_t* col_ids   = (int64_t*)malloc(N * sizeof(int64_t));
    int64_t* col_years = (int64_t*)malloc(N * sizeof(int64_t));
    double*  col_sals  = (double*)malloc(N * sizeof(double));
    uint8_t* col_bools = (uint8_t*)malloc(N);

    /* Lossless round-trip verification */
    size_t v1_len  = asm_v1_serialize_employees(src, N, v1_buf, AXON_ISA_AUTO);
    size_t v1_rows = asm_v1_parse_employees(v1_buf, v1_len, dst, N, scratch_fields, 16384, AXON_ISA_AUTO);
    assert(v1_rows == N);
    for (size_t i = 0; i < N; i++) {
        assert(dst[i].id == src[i].id);
        assert(dst[i].name.len == src[i].name.len && memcmp(dst[i].name.ptr, src[i].name.ptr, src[i].name.len) == 0);
        assert(dst[i].email.len == src[i].email.len && memcmp(dst[i].email.ptr, src[i].email.ptr, src[i].email.len) == 0);
        assert(dst[i].department.len == src[i].department.len && memcmp(dst[i].department.ptr, src[i].department.ptr, src[i].department.len) == 0);
        assert(dst[i].salary_cents == src[i].salary_cents);
        assert(dst[i].years_exp == src[i].years_exp);
        assert(dst[i].active == src[i].active);
    }

    size_t bin_len  = asm_binv3_encode_employees(src, N, bin_buf, 128 * 1024, col_ids, col_years, col_sals, col_bools);
    memset(dst, 0, N * sizeof(EmpRow));
    size_t bin_rows = asm_binv3_decode_employees(bin_buf, bin_len, dst, N, col_ids, col_years, col_bools);
    assert(bin_rows == N);
    for (size_t i = 0; i < N; i++) {
        assert(dst[i].id == src[i].id);
        assert(dst[i].name.len == src[i].name.len && memcmp(dst[i].name.ptr, src[i].name.ptr, src[i].name.len) == 0);
        assert(dst[i].email.len == src[i].email.len && memcmp(dst[i].email.ptr, src[i].email.ptr, src[i].email.len) == 0);
        assert(dst[i].department.len == src[i].department.len && memcmp(dst[i].department.ptr, src[i].department.ptr, src[i].department.len) == 0);
        assert(dst[i].salary_cents == src[i].salary_cents);
        assert(dst[i].years_exp == src[i].years_exp);
        assert(dst[i].active == src[i].active);
    }

    const int iters = 5000;
    volatile size_t sink = 0; /* NOSONAR - S3687: single-threaded benchmark DCE barrier */
    for (int w = 0; w < 200; w++) {
        sink += asm_v1_serialize_employees(src, N, v1_buf, AXON_ISA_AUTO);
        sink += asm_v1_parse_employees(v1_buf, v1_len, dst, N, scratch_fields, 16384, AXON_ISA_AUTO);
        sink += asm_binv3_encode_employees(src, N, bin_buf, 128 * 1024, col_ids, col_years, col_sals, col_bools);
        sink += asm_binv3_decode_employees(bin_buf, bin_len, dst, N, col_ids, col_years, col_bools);
    }

    double s_v1_ser[5];
    double s_v1_par[5];
    double s_b3_enc[5];
    double s_b3_dec[5];
    for (int r = 0; r < 5; r++) {
        double t0 = now_seconds();
        for (int k = 0; k < iters; k++)
            sink += asm_v1_serialize_employees(src, N, v1_buf, AXON_ISA_AUTO);
        s_v1_ser[r] = ((now_seconds() - t0) / iters) * 1e6;

        t0 = now_seconds();
        for (int k = 0; k < iters; k++)
            sink += asm_v1_parse_employees(v1_buf, v1_len, dst, N, scratch_fields, 16384, AXON_ISA_AUTO);
        s_v1_par[r] = ((now_seconds() - t0) / iters) * 1e6;

        t0 = now_seconds();
        for (int k = 0; k < iters; k++)
            sink += asm_binv3_encode_employees(src, N, bin_buf, 128 * 1024, col_ids, col_years, col_sals, col_bools);
        s_b3_enc[r] = ((now_seconds() - t0) / iters) * 1e6;

        t0 = now_seconds();
        for (int k = 0; k < iters; k++)
            sink += asm_binv3_decode_employees(bin_buf, bin_len, dst, N, col_ids, col_years, col_bools);
        s_b3_dec[r] = ((now_seconds() - t0) / iters) * 1e6;
    }

    qsort(s_v1_ser, 5, sizeof(double), cmp_double);
    qsort(s_v1_par, 5, sizeof(double), cmp_double);
    qsort(s_b3_enc, 5, sizeof(double), cmp_double);
    qsort(s_b3_dec, 5, sizeof(double), cmp_double);

    printf("\n=== x86-64 Assembly End-to-End 1,000-Employee Benchmark (7 cols, zero-copy) ===\n");
    printf("  Payload sizes:  v1 UTF-8 = %zu B | Binary v3 = %zu B [verified lossless, sink=%zu]\n",
        v1_len, bin_len, sink & 1);
    printf("  v1 Serialize:       %6.2f us (%6.2f GB/s)\n", s_v1_ser[2], ((double)v1_len  / (s_v1_ser[2] * 1e-6)) / 1e9);
    printf("  v1 Parse:           %6.2f us (%6.2f GB/s)\n", s_v1_par[2], ((double)v1_len  / (s_v1_par[2] * 1e-6)) / 1e9);
    printf("  Binary v3 Encode:   %6.2f us (%6.2f GB/s)\n", s_b3_enc[2], ((double)bin_len / (s_b3_enc[2] * 1e-6)) / 1e9);
    printf("  Binary v3 Decode:   %6.2f us (%6.2f GB/s)\n", s_b3_dec[2], ((double)bin_len / (s_b3_dec[2] * 1e-6)) / 1e9);

    free(col_bools);
    free(col_sals);
    free(col_years);
    free(col_ids);
    free(scratch_fields);
    free(bin_buf);
    free(v1_buf);
    free(str_arena);
    free(dst);
    free(src);
}

int main(void) {
    AxonCpuInfo info;
    axon_asm_detect_cpu(&info);
    uint64_t caps = axon_asm_get_capabilities();

    printf("=== AXON x86-64 Assembly CPU Detection ===\n");
    printf("  Vendor:     %s (id=%u)\n", info.vendor_string, info.vendor_id);
    printf("  Brand:      %s\n", info.brand_string);
    printf("  Best Tier:  %s\n", tier_name(info.best_isa_tier));
    printf("  Caps Mask:  0x%016" PRIX64 "\n", caps);
    printf("  Features:  ");
    print_caps(caps);

    printf("\n=== Functional Verification Across ISA Tiers ===\n");
    verify_all_tiers(caps);
    verify_int_and_binary_kernels();
    benchmark_isa_tiers();
    benchmark_1000_employees_asm();

    printf("\nAll x86-64 assembly tests passed!\n");
    return 0;
}
