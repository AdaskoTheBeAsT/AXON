#define _CRT_SECURE_NO_WARNINGS
#include "axon.h"

#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#include <Windows.h>
static double now_us(void) {
    static LARGE_INTEGER freq = {0};
    if (freq.QuadPart == 0) QueryPerformanceFrequency(&freq);
    LARGE_INTEGER cnt;
    QueryPerformanceCounter(&cnt);
    return (double)cnt.QuadPart * 1000000.0 / (double)freq.QuadPart;
}
#else
#include <time.h>
static double now_us(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (double)ts.tv_sec * 1000000.0 + (double)ts.tv_nsec / 1000.0;
}
#endif

static int g_passed = 0;
static int g_failed = 0;

#define CHECK(cond, msg) do { \
    if (cond) { g_passed++; } \
    else { g_failed++; fprintf(stderr, "FAIL [%s:%d]: %s\n", __FILE__, __LINE__, msg); } \
} while (0)

static void test_legacy_format(void) {
    const char *src =
        "@schema User\n"
        "id:I\n"
        "name:S\n"
        "email:S\n"
        "active:B\n"
        "age:I?\n"
        "@end\n\n"
        "@data User[3]\n"
        "1|Alice|alice@example.com|1|28\n"
        "2|Bob|bob@example.com|0|_\n"
        "3|Carol|carol@example.com|1|35\n"
        "@end\n";

    axon_document_t *doc = NULL;
    axon_status_t st = axon_parse(src, strlen(src), NULL, &doc);
    CHECK(st == AXON_OK, "legacy parse ok");
    CHECK(doc && doc->block_count == 1, "legacy 1 block");
    const axon_block_t *b = axon_doc_get_block(doc, 0);
    CHECK(b && b->row_count == 3 && b->col_count == 5, "legacy 3x5");

    int64_t iv = 0;
    bool bv = false;
    const char *sv = NULL;
    size_t slen = 0;
    CHECK(axon_value_as_int(axon_block_get_cell(b, 0, 0), &iv) && iv == 1, "row0 id=1");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 0, 1), &sv, &slen) && strcmp(sv, "Alice") == 0, "row0 name=Alice");
    CHECK(axon_value_as_bool(axon_block_get_cell(b, 1, 3), &bv) && !bv, "row1 active=false");
    CHECK(axon_block_get_cell(b, 1, 4)->is_null, "row1 age=null");
    CHECK(axon_value_as_int(axon_block_get_cell(b, 2, 4), &iv) && iv == 35, "row2 age=35");
    axon_document_free(doc);
}

static void test_v1_delimiters_and_escaping(void) {
    const char *src =
        "`Item[2,](id:I,name:S,note:S?,price:F)\n"
        "10,\"Hello, \\\"World\\\"\\nLine2\",_,19.99\n"
        "20,\"_\",\"  padded  \",0.5\n"
        "~\n";

    axon_document_t *doc = NULL;
    axon_status_t st = axon_parse(src, strlen(src), NULL, &doc);
    CHECK(st == AXON_OK, "v1 comma parse ok");
    const axon_block_t *b = axon_doc_get_block(doc, 0);
    CHECK(b && b->row_count == 2 && b->schema.delimiter == ',', "v1 2 rows comma");

    const char *sv = NULL;
    size_t slen = 0;
    double dv = 0.0;
    CHECK(axon_value_as_string(axon_block_get_cell(b, 0, 1), &sv, &slen) &&
          strcmp(sv, "Hello, \"World\"\nLine2") == 0, "unescape quotes & newline");
    CHECK(axon_block_get_cell(b, 0, 2)->is_null, "unquoted _ is null");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 1, 1), &sv, &slen) && strcmp(sv, "_") == 0, "quoted \"_\" is literal");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 1, 2), &sv, &slen) && strcmp(sv, "  padded  ") == 0, "quoted whitespace");
    CHECK(axon_value_as_double(axon_block_get_cell(b, 0, 3), &dv) && fabs(dv - 19.99) < 1e-9, "price=19.99");

    /* Round-trip serialize */
    axon_buffer_t out = {0};
    axon_serialize_options_t so = axon_serialize_options_v1();
    so.delimiter = ',';
    CHECK(axon_serialize(b, &so, &out) == AXON_OK, "v1 serialize ok");

    axon_document_t *doc2 = NULL;
    CHECK(axon_parse((const char *)out.data, out.len, NULL, &doc2) == AXON_OK, "v1 reparse ok");
    const axon_block_t *b2 = axon_doc_get_block(doc2, 0);
    CHECK(axon_value_as_string(axon_block_get_cell(b2, 0, 1), &sv, &slen) &&
          strcmp(sv, "Hello, \"World\"\nLine2") == 0, "v1 round-trip string");
    CHECK(axon_value_as_string(axon_block_get_cell(b2, 1, 1), &sv, &slen) && strcmp(sv, "_") == 0, "v1 round-trip literal _");
    CHECK(axon_block_get_cell(b2, 0, 2)->is_null, "v1 round-trip null");

    axon_buffer_free(&out);
    axon_document_free(doc2);
    axon_document_free(doc);
}

static void test_v2_compact_features(void) {
    const char *src =
        "`Event[4,v2@240615](id:I+,dept[Engineering,Ops,Sales]=0,active:B=1,note?=_,ts:T+)\n"
        "1000,,,,0+3600\n"
        ",1,0,outage,60\n"
        "+5,^,,^,120\n"
        ",2,,\"^\",-30\n"
        "~\n";

    axon_document_t *doc = NULL;
    axon_status_t st = axon_parse(src, strlen(src), NULL, &doc);
    CHECK(st == AXON_OK, "v2 parse ok");
    const axon_block_t *b = axon_doc_get_block(doc, 0);
    CHECK(b && b->row_count == 4 && b->schema.version == 2, "v2 4 rows");

    int64_t iv = 0;
    bool bv = false;
    const char *sv = NULL;
    axon_timestamp_t ts;

    /* Row 0: id=1000, dept=Engineering, active=1, note=null, ts=2024-06-15T01:00:00Z */
    CHECK(axon_value_as_int(axon_block_get_cell(b, 0, 0), &iv) && iv == 1000, "v2 r0 id=1000");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 0, 1), &sv, NULL) && strcmp(sv, "Engineering") == 0, "v2 r0 dict default");
    CHECK(axon_value_as_bool(axon_block_get_cell(b, 0, 2), &bv) && bv, "v2 r0 active default true");
    CHECK(axon_block_get_cell(b, 0, 3)->is_null, "v2 r0 note=_ default");
    CHECK(axon_value_as_timestamp(axon_block_get_cell(b, 0, 4), &ts), "v2 r0 ts");
    axon_timestamp_t exp0 = axon_timestamp_from_ymd_hms(2024, 6, 15, 1, 0, 0, 0, AXON_DT_UTC);
    CHECK(ts.ticks == exp0.ticks, "v2 r0 ts ticks exact");

    /* Row 1: id=1001 (+1 implicit), dept=Ops, active=0, note=outage, ts=+60s */
    CHECK(axon_value_as_int(axon_block_get_cell(b, 1, 0), &iv) && iv == 1001, "v2 r1 id=1001");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 1, 1), &sv, NULL) && strcmp(sv, "Ops") == 0, "v2 r1 dept=Ops");
    CHECK(axon_value_as_bool(axon_block_get_cell(b, 1, 2), &bv) && !bv, "v2 r1 active=false");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 1, 3), &sv, NULL) && strcmp(sv, "outage") == 0, "v2 r1 note=outage");
    CHECK(axon_value_as_timestamp(axon_block_get_cell(b, 1, 4), &ts) && ts.ticks == exp0.ticks + 60 * AXON_TICKS_PER_SEC, "v2 r1 ts +60s");

    /* Row 2 verifies delta id 1006, repeated dept Ops, default active true, repeated note outage, and +120s timestamp */
    CHECK(axon_value_as_int(axon_block_get_cell(b, 2, 0), &iv) && iv == 1006, "v2 r2 id=1006");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 2, 1), &sv, NULL) && strcmp(sv, "Ops") == 0, "v2 r2 dept repeat");
    CHECK(axon_value_as_bool(axon_block_get_cell(b, 2, 2), &bv) && bv, "v2 r2 active default");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 2, 3), &sv, NULL) && strcmp(sv, "outage") == 0, "v2 r2 note repeat");
    CHECK(axon_value_as_timestamp(axon_block_get_cell(b, 2, 4), &ts) && ts.ticks == exp0.ticks + 180 * AXON_TICKS_PER_SEC, "v2 r2 ts +180s");

    /* Row 3: id=1007 (+1), dept=Sales, active=default (1), note="^" literal, ts=-30s */
    CHECK(axon_value_as_int(axon_block_get_cell(b, 3, 0), &iv) && iv == 1007, "v2 r3 id=1007");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 3, 1), &sv, NULL) && strcmp(sv, "Sales") == 0, "v2 r3 dept=Sales");
    CHECK(axon_value_as_string(axon_block_get_cell(b, 3, 3), &sv, NULL) && strcmp(sv, "^") == 0, "v2 r3 literal ^");
    CHECK(axon_value_as_timestamp(axon_block_get_cell(b, 3, 4), &ts) && ts.ticks == exp0.ticks + 150 * AXON_TICKS_PER_SEC, "v2 r3 ts +150s");

    /* Auto v2 CompactLlm round-trip */
    axon_buffer_t v2buf = {0};
    CHECK(axon_serialize_v2_compact(b, NULL, &v2buf) == AXON_OK, "v2 auto serialize ok");
    axon_document_t *doc2 = NULL;
    CHECK(axon_parse((const char *)v2buf.data, v2buf.len, NULL, &doc2) == AXON_OK, "v2 auto reparse ok");
    const axon_block_t *b2 = axon_doc_get_block(doc2, 0);
    CHECK(b2 && b2->row_count == 4 && b2->col_count == 5, "v2 round-trip shape");
    CHECK(axon_value_as_int(axon_block_get_cell(b2, 3, 0), &iv) && iv == 1007, "v2 round-trip r3 id");
    CHECK(axon_value_as_string(axon_block_get_cell(b2, 3, 3), &sv, NULL) && strcmp(sv, "^") == 0, "v2 round-trip r3 literal ^");
    CHECK(axon_value_as_timestamp(axon_block_get_cell(b2, 3, 4), &ts) && ts.ticks == exp0.ticks + 150 * AXON_TICKS_PER_SEC, "v2 round-trip r3 ts");

    axon_buffer_free(&v2buf);
    axon_document_free(doc2);
    axon_document_free(doc);
}

static void test_binary_v3_roundtrip(void) {
    axon_document_t *doc = axon_document_create();
    axon_field_def_t fields[6];
    memset(fields, 0, sizeof(fields));
    fields[0].name.data = "id";     fields[0].name.len = 2; fields[0].type = AXON_TYPE_INT;
    fields[1].name.data = "bigId";  fields[1].name.len = 5; fields[1].type = AXON_TYPE_INT; fields[1].is_nullable = true;
    fields[2].name.data = "name";   fields[2].name.len = 4; fields[2].type = AXON_TYPE_STRING; fields[2].is_nullable = true;
    fields[3].name.data = "salary"; fields[3].name.len = 6; fields[3].type = AXON_TYPE_FLOAT;
    fields[4].name.data = "active"; fields[4].name.len = 6; fields[4].type = AXON_TYPE_BOOL;
    fields[5].name.data = "joined"; fields[5].name.len = 6; fields[5].type = AXON_TYPE_TIMESTAMP;

    axon_block_t *b = axon_document_add_block(doc, "Emp", fields, 6, 4);
    CHECK(b != NULL, "add_block ok");

    axon_timestamp_t t0 = axon_timestamp_from_ymd_hms(2024, 6, 15, 10, 30, 0, 0, AXON_DT_UTC);
    for (size_t r = 0; r < 4; r++) {
        if (r == 2) {
            axon_block_set_row_null(doc, b, r, true);
            continue;
        }
        axon_block_set_int(b, r, 0, (int64_t)(1000 + r));
        if (r == 1) axon_block_set_null(b, r, 1);
        else axon_block_set_int(b, r, 1, INT64_C(5000000000) + (int64_t)r * 7);
        if (r == 3) axon_block_set_null(b, r, 2);
        else axon_block_set_string(doc, b, r, 2, r == 0 ? "Alice" : "Bob", r == 0 ? 5 : 3);
        axon_block_set_double(b, r, 3, 100000.5 + (double)r * 1234.25);
        axon_block_set_bool(b, r, 4, (r % 2) == 0);
        axon_timestamp_t tr = { t0.ticks + (int64_t)r * 3600 * AXON_TICKS_PER_SEC, (uint8_t)AXON_DT_UTC };
        axon_block_set_timestamp(b, r, 5, tr);
    }

    axon_buffer_t bin = {0};
    CHECK(axon_binary_encode(b, NULL, &bin) == AXON_OK, "binary v3 encode ok");
    CHECK(bin.len > 10 && bin.data[0] == AXON_BINARY_VERSION_V3, "binary v3 magic byte");
    CHECK((bin.data[1] & AXON_BIN_FLAG_HAS_ROW_NULLS) != 0, "binary v3 row nulls flag");

    /* Reject compressed stream with clear status */
    uint8_t fake_comp[4] = { 0x03, 0x01, 0x00, 0x00 };
    axon_document_t *bad_doc = NULL;
    CHECK(axon_binary_decode(fake_comp, sizeof(fake_comp), &bad_doc) == AXON_ERR_UNSUPPORTED_COMPRESSION,
          "binary v3 rejects compressed");

    axon_document_t *dec = NULL;
    CHECK(axon_binary_decode(bin.data, bin.len, &dec) == AXON_OK, "binary v3 decode ok");
    const axon_block_t *db = axon_doc_get_block(dec, 0);
    CHECK(db && db->row_count == 4 && db->col_count == 6, "binary v3 decoded 4x6");
    CHECK(!axon_block_is_row_null(db, 0) && axon_block_is_row_null(db, 2) && !axon_block_is_row_null(db, 3), "row null bitmap");

    int64_t iv = 0;
    double dv = 0.0;
    bool bv = false;
    const char *sv = NULL;
    axon_timestamp_t ts;

    CHECK(axon_value_as_int(axon_block_get_cell(db, 0, 0), &iv) && iv == 1000, "bin r0 id");
    CHECK(axon_value_as_int(axon_block_get_cell(db, 3, 1), &iv) && iv == INT64_C(5000000021), "bin r3 bigId");
    CHECK(axon_block_get_cell(db, 1, 1)->is_null, "bin r1 bigId null");
    CHECK(axon_value_as_string(axon_block_get_cell(db, 0, 2), &sv, NULL) && strcmp(sv, "Alice") == 0, "bin r0 name");
    CHECK(axon_block_get_cell(db, 3, 2)->is_null, "bin r3 name null");
    CHECK(axon_value_as_double(axon_block_get_cell(db, 1, 3), &dv) && fabs(dv - 101234.75) < 1e-9, "bin r1 salary");
    CHECK(axon_value_as_bool(axon_block_get_cell(db, 0, 4), &bv) && bv, "bin r0 bool true");
    CHECK(axon_value_as_bool(axon_block_get_cell(db, 1, 4), &bv) && !bv, "bin r1 bool false");
    CHECK(axon_value_as_timestamp(axon_block_get_cell(db, 3, 5), &ts) &&
          ts.ticks == t0.ticks + 3 * 3600 * AXON_TICKS_PER_SEC, "bin r3 ts exact");

    axon_buffer_free(&bin);
    axon_document_free(dec);
    axon_document_free(doc);
}

static void run_benchmark_1000_employees(void) {
    const size_t N = 1000;
    const char *depts[4] = { "Engineering", "Product", "Operations", "Sales" };

    axon_document_t *doc = axon_document_create();
    axon_field_def_t fields[7];
    memset(fields, 0, sizeof(fields));
    fields[0].name.data = "id";         fields[0].name.len = 2;  fields[0].type = AXON_TYPE_INT;
    fields[1].name.data = "name";       fields[1].name.len = 4;  fields[1].type = AXON_TYPE_STRING;
    fields[2].name.data = "email";      fields[2].name.len = 5;  fields[2].type = AXON_TYPE_STRING;
    fields[3].name.data = "department"; fields[3].name.len = 10; fields[3].type = AXON_TYPE_STRING;
    fields[4].name.data = "salary";     fields[4].name.len = 6;  fields[4].type = AXON_TYPE_FLOAT;
    fields[5].name.data = "active";     fields[5].name.len = 6;  fields[5].type = AXON_TYPE_BOOL;
    fields[6].name.data = "joined";     fields[6].name.len = 6;  fields[6].type = AXON_TYPE_TIMESTAMP;

    axon_block_t *b = axon_document_add_block(doc, "Employee", fields, 7, N);
    axon_timestamp_t base_ts = axon_timestamp_from_ymd_hms(2024, 1, 1, 9, 0, 0, 0, AXON_DT_UTC);

    char name_buf[64];
    char email_buf[96];
    for (size_t r = 0; r < N; r++) {
        int nlen = snprintf(name_buf, sizeof(name_buf), "Employee %zu", r + 1);
        int elen = snprintf(email_buf, sizeof(email_buf), "employee%zu@company.example.com", r + 1);
        const char *dept = depts[r % 4];
        axon_block_set_int(b, r, 0, (int64_t)(1001 + r));
        axon_block_set_string(doc, b, r, 1, name_buf, (size_t)nlen);
        axon_block_set_string(doc, b, r, 2, email_buf, (size_t)elen);
        axon_block_set_string(doc, b, r, 3, dept, strlen(dept));
        axon_block_set_double(b, r, 4, 85000.0 + (double)(r % 50) * 1250.5);
        axon_block_set_bool(b, r, 5, (r % 5) != 0);
        axon_timestamp_t ts = { base_ts.ticks + (int64_t)r * 3600 * AXON_TICKS_PER_SEC, (uint8_t)AXON_DT_UTC };
        axon_block_set_timestamp(b, r, 6, ts);
    }

    axon_buffer_t v1_buf = {0};
    axon_buffer_t v2_buf = {0};
    axon_buffer_t bin_buf = {0};
    CHECK(axon_serialize(b, NULL, &v1_buf) == AXON_OK, "bench v1 ser");
    CHECK(axon_serialize_v2_compact(b, NULL, &v2_buf) == AXON_OK, "bench v2 ser");
    CHECK(axon_binary_encode(b, NULL, &bin_buf) == AXON_OK, "bench bin ser");

    /* Verify round-trip accuracy */
    axon_document_t *v1_doc = NULL;
    axon_document_t *v2_doc = NULL;
    axon_document_t *bin_doc = NULL;
    CHECK(axon_parse((const char *)v1_buf.data, v1_buf.len, NULL, &v1_doc) == AXON_OK &&
          v1_doc->blocks[0].row_count == N, "bench v1 parse verify");
    CHECK(axon_parse((const char *)v2_buf.data, v2_buf.len, NULL, &v2_doc) == AXON_OK &&
          v2_doc->blocks[0].row_count == N, "bench v2 parse verify");
    CHECK(axon_binary_decode(bin_buf.data, bin_buf.len, &bin_doc) == AXON_OK &&
          bin_doc->blocks[0].row_count == N, "bench bin decode verify");
    axon_document_free(v1_doc);
    axon_document_free(v2_doc);
    axon_document_free(bin_doc);

    const int ITERS = 300;
    double t0;
    double dt;

    /* 1. v1 Serialize */
    t0 = now_us();
    for (int i = 0; i < ITERS; i++) {
        axon_buffer_t tmp = {0};
        axon_serialize(b, NULL, &tmp);
        axon_buffer_free(&tmp);
    }
    dt = (now_us() - t0) / ITERS;
    double v1_ser_us = dt;

    /* 2. v1 Parse */
    t0 = now_us();
    for (int i = 0; i < ITERS; i++) {
        axon_document_t *d = NULL;
        axon_parse((const char *)v1_buf.data, v1_buf.len, NULL, &d);
        axon_document_free(d);
    }
    double v1_parse_us = (now_us() - t0) / ITERS;

    /* 3. v2 CompactLlm Serialize */
    t0 = now_us();
    for (int i = 0; i < ITERS; i++) {
        axon_buffer_t tmp = {0};
        axon_serialize_v2_compact(b, NULL, &tmp);
        axon_buffer_free(&tmp);
    }
    double v2_ser_us = (now_us() - t0) / ITERS;

    /* 4. v2 CompactLlm Parse */
    t0 = now_us();
    for (int i = 0; i < ITERS; i++) {
        axon_document_t *d = NULL;
        axon_parse((const char *)v2_buf.data, v2_buf.len, NULL, &d);
        axon_document_free(d);
    }
    double v2_parse_us = (now_us() - t0) / ITERS;

    /* 5. Binary v3 Encode */
    t0 = now_us();
    for (int i = 0; i < ITERS; i++) {
        axon_buffer_t tmp = {0};
        axon_binary_encode(b, NULL, &tmp);
        axon_buffer_free(&tmp);
    }
    double bin_enc_us = (now_us() - t0) / ITERS;

    /* 6. Binary v3 Decode */
    t0 = now_us();
    for (int i = 0; i < ITERS; i++) {
        axon_document_t *d = NULL;
        axon_binary_decode(bin_buf.data, bin_buf.len, &d);
        axon_document_free(d);
    }
    double bin_dec_us = (now_us() - t0) / ITERS;

    printf("\n=== C11 AXON v2.0 Benchmark (1,000 Employees x 7 cols, %d iters) ===\n", ITERS);
    printf("Payload Sizes:\n");
    printf("  AXON v1 Text:       %zu bytes\n", v1_buf.len);
    printf("  AXON v2 CompactLlm: %zu bytes (%.1f%% vs v1)\n", v2_buf.len, 100.0 * (double)v2_buf.len / (double)v1_buf.len);
    printf("  AXON Binary v3:     %zu bytes (%.1f%% vs v1)\n", bin_buf.len, 100.0 * (double)bin_buf.len / (double)v1_buf.len);
    printf("Throughput:\n");
    printf("  AXON v1 Serialize:        %7.2f us  (%.1f MB/s)\n", v1_ser_us,   (double)v1_buf.len / v1_ser_us);
    printf("  AXON v1 Parse:            %7.2f us  (%.1f MB/s)\n", v1_parse_us, (double)v1_buf.len / v1_parse_us);
    printf("  AXON v2 CompactLlm Ser:   %7.2f us  (%.1f MB/s)\n", v2_ser_us,   (double)v2_buf.len / v2_ser_us);
    printf("  AXON v2 CompactLlm Parse: %7.2f us  (%.1f MB/s)\n", v2_parse_us, (double)v2_buf.len / v2_parse_us);
    printf("  AXON Binary v3 Encode:    %7.2f us  (%.1f MB/s)\n", bin_enc_us,  (double)bin_buf.len / bin_enc_us);
    printf("  AXON Binary v3 Decode:    %7.2f us  (%.1f MB/s)\n", bin_dec_us,  (double)bin_buf.len / bin_dec_us);

    axon_buffer_free(&v1_buf);
    axon_buffer_free(&v2_buf);
    axon_buffer_free(&bin_buf);
    axon_document_free(doc);
}

int main(void) {
    test_legacy_format();
    test_v1_delimiters_and_escaping();
    test_v2_compact_features();
    test_binary_v3_roundtrip();
    run_benchmark_1000_employees();

    printf("\nC11 AXON Tests: %d passed, %d failed\n", g_passed, g_failed);
    return g_failed == 0 ? 0 : 1;
}
