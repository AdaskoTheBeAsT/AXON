#include "axon.hpp"

#include <chrono>
#include <cmath>
#include <cstdint>
#include <format>
#include <iostream>
#include <random>
#include <sstream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {

struct TestStats {
    int passed = 0;
    int failed = 0;
};

TestStats& test_stats() noexcept {
    static TestStats stats;
    return stats;
}

void check_impl(bool cond, const char* expr, int line) {
    auto& stats = test_stats();
    if (cond) {
        ++stats.passed;
    } else {
        ++stats.failed;
        std::cerr << "[FAIL] line " << line << ": " << expr << "\n";
    }
}

#define CHECK(expr) check_impl(static_cast<bool>(expr), #expr, __LINE__) // NOSONAR - S6190: macro stringifies assertion expression

bool approx_eq(double a, double b, double eps = 1e-9) {
    return std::abs(a - b) <= eps;
}

void test_legacy_and_empty_inputs() {
    // Regression test: empty and whitespace-only inputs (old trim() had UB on empty string!)
    {
        auto r_empty = axon::AxonParser::parse("");
        CHECK(r_empty.schemas.empty());
        CHECK(r_empty.data_blocks.empty());

        auto r_ws = axon::AxonParser::parse("   \r\n\t  \n  ");
        CHECK(r_ws.schemas.empty());
        CHECK(r_ws.data_blocks.empty());
    }

    const std::string legacy = R"(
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
)";

    auto res = axon::AxonParser::parse(legacy, true);
    CHECK(res.schemas.size() == 1);
    CHECK(res.data_blocks.size() == 1);
    CHECK(res.schemas[0].name == "User");
    CHECK(res.schemas[0].fields.size() == 5);
    CHECK(res.data_blocks[0].count == 3);
    CHECK(res.data_blocks[0].rows.size() == 3);
    CHECK(std::get<int64_t>(res.data_blocks[0].rows[0].at("id")) == 1);
    CHECK(std::get<std::string>(res.data_blocks[0].rows[0].at("name")) == "Alice");
    CHECK(std::get<bool>(res.data_blocks[0].rows[0].at("active")) == true);
    CHECK(std::get<int64_t>(res.data_blocks[0].rows[0].at("age")) == 28);
    CHECK(std::holds_alternative<std::monostate>(res.data_blocks[0].rows[1].at("age")));
    CHECK(std::get<bool>(res.data_blocks[0].rows[1].at("active")) == false);
    CHECK(std::get<int64_t>(res.data_blocks[0].rows[2].at("age")) == 35);
}

void test_v1_headers_delimiters_and_escaping() {
    // 1. Standard v1 with backtick + braces
    {
        const std::string input =
            "`Item[2]{id:I,name:S,price:D,active:B}\n"
            "10|\"Pipe | and \\\"quotes\\\"\"|19.99|1\n"
            "20|Line1\\nLine2\\tTab\\\\Backslash\\|Pipe|0.5|0\n"
            "~\n";
        auto r = axon::AxonParser::parse(input, true);
        CHECK(r.schemas.size() == 1);
        CHECK(r.data_blocks.size() == 1);
        const auto& rows = r.data_blocks[0].rows;
        CHECK(rows.size() == 2);
        CHECK(std::get<int64_t>(rows[0].at("id")) == 10);
        CHECK(std::get<std::string>(rows[0].at("name")) == "Pipe | and \"quotes\"");
        CHECK(approx_eq(std::get<double>(rows[0].at("price")), 19.99));
        CHECK(std::get<bool>(rows[0].at("active")) == true);

        CHECK(std::get<int64_t>(rows[1].at("id")) == 20);
        CHECK(std::get<std::string>(rows[1].at("name")) == "Line1\nLine2\tTab\\Backslash|Pipe");
        CHECK(approx_eq(std::get<double>(rows[1].at("price")), 0.5));
        CHECK(std::get<bool>(rows[1].at("active")) == false);
    }

    // 2. Comma, Tab, and Semicolon delimiters with Name[N,delim]{...}
    {
        const std::string comma_in =
            "Csv[2,,]{id:I,label:S}\n"
            "1,\"a,b\"\n"
            "2,plain\n"
            "~\n";
        auto rc = axon::AxonParser::parse(comma_in, true);
        CHECK(rc.data_blocks.size() == 1);
        CHECK(rc.schemas[0].delimiter == ',');
        CHECK(std::get<std::string>(rc.data_blocks[0].rows[0].at("label")) == "a,b");

        const std::string tab_in =
            "Tsv[2,\t]{id:I,label:S}\n"
            "1\tfirst\n"
            "2\tsecond\n"
            "~\n";
        auto rt = axon::AxonParser::parse(tab_in, true);
        CHECK(rt.data_blocks.size() == 1);
        CHECK(rt.schemas[0].delimiter == '\t');
        CHECK(std::get<std::string>(rt.data_blocks[0].rows[1].at("label")) == "second");

        const std::string semi_in =
            "Ssv[2,;]{id:I,label:S}\n"
            "1;alpha\n"
            "2;\"beta;gamma\"\n"
            "~\n";
        auto rs = axon::AxonParser::parse(semi_in, true);
        CHECK(rs.data_blocks.size() == 1);
        CHECK(rs.schemas[0].delimiter == ';');
        CHECK(std::get<std::string>(rs.data_blocks[0].rows[1].at("label")) == "beta;gamma");
    }

    // 3. Quoted "_" and "^" vs null, and empty string ""
    {
        const std::string edge =
            "`Edge[3]{a:S?,b:S?}\n"
            "\"_\"|\"^\"\n"
            "_|\"\"\n"
            "hello|world\n"
            "~\n";
        auto r = axon::AxonParser::parse(edge, true);
        const auto& rows = r.data_blocks[0].rows;
        CHECK(std::get<std::string>(rows[0].at("a")) == "_");
        CHECK(std::get<std::string>(rows[0].at("b")) == "^");
        CHECK(std::holds_alternative<std::monostate>(rows[1].at("a")));
        CHECK(std::get<std::string>(rows[1].at("b")) == "");
    }
}

void test_v2_handcrafted_wire_format() {
    // Test exact prompt syntax: Name[N,v2@yyMMdd]{id:I+,name:S,dept:S[Eng,Ops],active:B=1,ts:T+}
    const std::string v2_wire =
        "Staff[5,v2@250115]{id:I+,name:S,dept:S[Eng,Ops]=0,active:B=1,note:S?=_,ts:T+}\n"
        "100,Alice,,,first,09:00:00\n"
        ",Bob,1,0,,60\n"
        ",^,0,,\"hi, there\",\n"
        "10,Carol,1,,_,12:30:45.250\n"
        ",Dave,,1,ok,15\n"
        "~\n";

    auto res = axon::AxonParser::parse(v2_wire, true);
    CHECK(res.schemas.size() == 1);
    CHECK(res.schemas[0].version == 2);
    CHECK(res.schemas[0].base_date_str == "250115");
    CHECK(res.data_blocks.size() == 1);
    const auto& rows = res.data_blocks[0].rows;
    CHECK(rows.size() == 5);

    // Row 0
    CHECK(std::get<int64_t>(rows[0].at("id")) == 100);
    CHECK(std::get<std::string>(rows[0].at("name")) == "Alice");
    CHECK(std::get<std::string>(rows[0].at("dept")) == "Eng");
    CHECK(std::get<bool>(rows[0].at("active")) == true);
    CHECK(std::get<std::string>(rows[0].at("note")) == "first");
    CHECK(std::get<std::string>(rows[0].at("ts")) == "2025-01-15T09:00:00Z");

    // Row 1: id empty -> +1 (101), dept=1 -> Ops, active=0, note empty -> default null, ts delta +60s
    CHECK(std::get<int64_t>(rows[1].at("id")) == 101);
    CHECK(std::get<std::string>(rows[1].at("name")) == "Bob");
    CHECK(std::get<std::string>(rows[1].at("dept")) == "Ops");
    CHECK(std::get<bool>(rows[1].at("active")) == false);
    CHECK(std::holds_alternative<std::monostate>(rows[1].at("note")));
    CHECK(std::get<std::string>(rows[1].at("ts")) == "2025-01-15T09:01:00Z");

    // Row 2: id empty -> +1 (102), name="^" -> Bob, dept=0 -> Eng, active empty -> default 1, ts empty -> repeat +60s
    CHECK(std::get<int64_t>(rows[2].at("id")) == 102);
    CHECK(std::get<std::string>(rows[2].at("name")) == "Bob");
    CHECK(std::get<std::string>(rows[2].at("dept")) == "Eng");
    CHECK(std::get<bool>(rows[2].at("active")) == true);
    CHECK(std::get<std::string>(rows[2].at("note")) == "hi, there");
    CHECK(std::get<std::string>(rows[2].at("ts")) == "2025-01-15T09:02:00Z");

    // Row 3: id delta +10 -> 112, ts compact HH:mm:ss.fff -> 2025-01-15T12:30:45.25Z
    CHECK(std::get<int64_t>(rows[3].at("id")) == 112);
    CHECK(std::get<std::string>(rows[3].at("name")) == "Carol");
    CHECK(std::get<std::string>(rows[3].at("dept")) == "Ops");
    CHECK(std::holds_alternative<std::monostate>(rows[3].at("note")));
    CHECK(std::get<std::string>(rows[3].at("ts")) == "2025-01-15T12:30:45.25Z");

    // Row 4: id empty -> 113, ts delta +15s -> 2025-01-15T12:31:00.25Z
    CHECK(std::get<int64_t>(rows[4].at("id")) == 113);
    CHECK(std::get<std::string>(rows[4].at("dept")) == "Eng");
    CHECK(std::get<std::string>(rows[4].at("ts")) == "2025-01-15T12:31:00.25Z");
}

void test_v2_serializer_auto_features_and_roundtrip() {
    axon::Schema schema;
    schema.name = "Telemetry";
    schema.fields = {
        {"id", axon::AxonType::Integer, false},
        {"host", axon::AxonType::String, false},
        {"region", axon::AxonType::String, false},
        {"ok", axon::AxonType::Boolean, false},
        {"load", axon::AxonType::Float, false},
        {"price", axon::AxonType::Decimal, true},
        {"ts", axon::AxonType::Timestamp, false},
    };

    const std::vector<std::string> regions = {"us-east-1", "eu-west-1", "ap-south-1"};
    std::vector<std::map<std::string, axon::AxonValue>> rows;
    const int64_t base_ticks = axon::time::days_from_civil_0001(2025, 3, 20) * axon::time::TICKS_PER_DAY;

    for (int i = 0; i < 30; ++i) {
        axon::time::ParsedTimestamp ts;
        ts.ticks = base_ticks + static_cast<int64_t>(i * 30) * axon::time::TICKS_PER_SECOND;
        ts.kind = 1;

        axon::AxonValue price_val = (i % 5 == 0) ? axon::AxonValue(std::monostate{}) : axon::AxonValue(0.25 + i * 1.5);
        rows.push_back({
            {"id", static_cast<int64_t>(1000 + i)},
            {"host", i < 20 ? std::string("prod-api-01") : std::string("prod-api-02")},
            {"region", regions[static_cast<size_t>(i % 3)]},
            {"ok", i != 13},
            {"load", (i % 4 == 0) ? 0.5 : -0.25},
            {"price", price_val},
            {"ts", axon::time::format_iso8601(ts)},
        });
    }

    const std::string v1 = axon::AxonSerializer::serialize(schema, rows);
    const std::string v2 = axon::AxonSerializer::serialize_compact_llm(schema, rows);

    // Verify v2 auto-detected key compact features in header
    const auto header_end = v2.find('\n');
    const std::string header = v2.substr(0, header_end);
    CHECK(header.find(",v2@250320") != std::string::npos);
    CHECK(header.find("id:I+") != std::string::npos);
    CHECK(header.find("ts:T+") != std::string::npos);
    CHECK(header.find("ok:B=1") != std::string::npos);
    CHECK(header.find("region[") != std::string::npos);
    CHECK(v2.size() < v1.size());

    // Round-trip both v1 and v2 and assert exact equality
    auto p1 = axon::AxonParser::parse(v1, true);
    auto p2 = axon::AxonParser::parse(v2, true);
    CHECK(p1.data_blocks[0].rows.size() == rows.size());
    CHECK(p2.data_blocks[0].rows.size() == rows.size());

    for (size_t r = 0; r < rows.size(); ++r) {
        const auto& exp = rows[r];
        const auto& got1 = p1.data_blocks[0].rows[r];
        const auto& got2 = p2.data_blocks[0].rows[r];
        CHECK(std::get<int64_t>(got1.at("id")) == std::get<int64_t>(exp.at("id")));
        CHECK(std::get<int64_t>(got2.at("id")) == std::get<int64_t>(exp.at("id")));
        CHECK(std::get<std::string>(got2.at("host")) == std::get<std::string>(exp.at("host")));
        CHECK(std::get<std::string>(got2.at("region")) == std::get<std::string>(exp.at("region")));
        CHECK(std::get<bool>(got2.at("ok")) == std::get<bool>(exp.at("ok")));
        CHECK(approx_eq(std::get<double>(got2.at("load")), std::get<double>(exp.at("load"))));
        CHECK(std::get<std::string>(got2.at("ts")) == std::get<std::string>(exp.at("ts")));
        if (std::holds_alternative<std::monostate>(exp.at("price"))) {
            CHECK(std::holds_alternative<std::monostate>(got2.at("price")));
        } else {
            CHECK(approx_eq(std::get<double>(got2.at("price")), std::get<double>(exp.at("price"))));
        }
    }
}

void test_binary_v3_wire_format_and_interop() {
    // 1. Round-trip all core AXON types + nulls + sub-second and whole-second timestamps + negative values
    axon::Schema schema;
    schema.name = "Order";
    schema.fields = {
        {"id", axon::AxonType::Integer, false},
        {"code", axon::AxonType::String, true},
        {"amount", axon::AxonType::Decimal, true},
        {"weight", axon::AxonType::Float, false},
        {"paid", axon::AxonType::Boolean, true},
        {"created_at", axon::AxonType::Timestamp, true},
    };

    std::vector<std::map<std::string, axon::AxonValue>> rows = {
        {
            {"id", int64_t{1000}},
            {"code", std::string("ORD-1")},
            {"amount", 12345.67},
            {"weight", 1.5},
            {"paid", true},
            {"created_at", std::string("2025-01-15T10:00:00Z")},
        },
        {
            {"id", int64_t{1001}},
            {"code", std::monostate{}},
            {"amount", -42.5},
            {"weight", -0.125},
            {"paid", false},
            {"created_at", std::monostate{}},
        },
        {
            {"id", int64_t{995}},
            {"code", std::string("ORD-3-\xC3\xA9")},  // NOSONAR - S7040: bounded escape syntax requires C++23 (project targets C++20)
            {"amount", std::monostate{}},
            {"weight", 0.0},
            {"paid", std::monostate{}},
            {"created_at", std::string("2025-01-15T10:05:30Z")},
        },
    };

    const auto bytes = axon::AxonBinarySerializer::encode(schema, rows);
    CHECK(bytes.size() > 16);
    CHECK(bytes[0] == 0x03);  // Version 3
    CHECK(bytes[1] == 0x00);  // Uncompressed, no row nulls

    const auto decoded = axon::AxonBinarySerializer::decode(bytes);
    CHECK(decoded.schema.name == "Order");
    CHECK(decoded.schema.fields.size() == 6);
    CHECK(decoded.data_block.rows.size() == 3);

    CHECK(std::get<int64_t>(decoded.data_block.rows[0].at("id")) == 1000);
    CHECK(std::get<int64_t>(decoded.data_block.rows[1].at("id")) == 1001);
    CHECK(std::get<int64_t>(decoded.data_block.rows[2].at("id")) == 995);

    CHECK(std::get<std::string>(decoded.data_block.rows[0].at("code")) == "ORD-1");
    CHECK(std::holds_alternative<std::monostate>(decoded.data_block.rows[1].at("code")));
    CHECK(std::get<std::string>(decoded.data_block.rows[2].at("code")) == "ORD-3-\xC3\xA9");

    CHECK(approx_eq(std::get<double>(decoded.data_block.rows[0].at("amount")), 12345.67, 1e-6));
    CHECK(approx_eq(std::get<double>(decoded.data_block.rows[1].at("amount")), -42.5, 1e-6));
    CHECK(std::holds_alternative<std::monostate>(decoded.data_block.rows[2].at("amount")));

    CHECK(approx_eq(std::get<double>(decoded.data_block.rows[0].at("weight")), 1.5));
    CHECK(approx_eq(std::get<double>(decoded.data_block.rows[1].at("weight")), -0.125));

    CHECK(std::get<bool>(decoded.data_block.rows[0].at("paid")) == true);
    CHECK(std::get<bool>(decoded.data_block.rows[1].at("paid")) == false);
    CHECK(std::holds_alternative<std::monostate>(decoded.data_block.rows[2].at("paid")));

    CHECK(std::get<std::string>(decoded.data_block.rows[0].at("created_at")) == "2025-01-15T10:00:00Z");
    CHECK(std::holds_alternative<std::monostate>(decoded.data_block.rows[1].at("created_at")));
    CHECK(std::get<std::string>(decoded.data_block.rows[2].at("created_at")) == "2025-01-15T10:05:30Z");

    // 2. Sub-second timestamp ticks round-trip (whole-second flag cleared, full 100ns ticks delta)
    axon::Schema ts_schema;
    ts_schema.name = "TickTest";
    ts_schema.fields = {{"ts", axon::AxonType::Timestamp, false}};
    std::vector<std::map<std::string, axon::AxonValue>> ts_rows = {
        {{"ts", std::string("2024-02-29T23:59:59.123Z")}},
        {{"ts", std::string("2024-03-01T00:00:00.5Z")}},
    };
    auto ts_bin = axon::AxonBinarySerializer::encode(ts_schema, ts_rows);
    auto ts_dec = axon::AxonBinarySerializer::decode(ts_bin);
    CHECK(std::get<std::string>(ts_dec.data_block.rows[0].at("ts")) == "2024-02-29T23:59:59.123Z");
    CHECK(std::get<std::string>(ts_dec.data_block.rows[1].at("ts")) == "2024-03-01T00:00:00.5Z");

    // 3. Hand-crafted C#/Rust-compatible Binary v3 payload with:
    //    - HAS_ROW_NULLS (row 1 is null)
    //    - Int32 delta column
    //    - Float (32-bit LE) column
    //    - Boolean bit-packed column
    //    - DateTime uniform UTC whole-second ticks column
    {
        std::vector<uint8_t> wire;
        auto push_var_u64 = [&](uint64_t v) {
            while (v >= 0x80ULL) {
                wire.push_back(static_cast<uint8_t>((v & 0x7FULL) | 0x80ULL));
                v >>= 7u;
            }
            wire.push_back(static_cast<uint8_t>(v));
        };
        auto push_zz = [&](int64_t v) {
            uint64_t u = (static_cast<uint64_t>(v) << 1u) ^ static_cast<uint64_t>(v < 0 ? ~0ULL : 0ULL);
            push_var_u64(u);
        };
        auto push_str = [&](std::string_view s) {
            push_var_u64(s.size());
            wire.insert(wire.end(), s.begin(), s.end());
        };

        wire.push_back(0x03);                     // version = 3
        wire.push_back(axon::BINARY_FLAG_HAS_ROW_NULLS);  // flags: HAS_ROW_NULLS
        push_str("CrossLang");
        push_var_u64(4);  // 4 columns

        // col 0: id (Int32, DELTA_ENCODED)
        push_str("id");
        wire.push_back(static_cast<uint8_t>(axon::BinaryTypeKind::Int32)); // NOSONAR - S7035: std::to_underlying requires C++23
        wire.push_back(axon::COL_FLAG_DELTA_ENCODED);

        // col 1: score (Float, 0)
        push_str("score");
        wire.push_back(static_cast<uint8_t>(axon::BinaryTypeKind::Float)); // NOSONAR - S7035: std::to_underlying requires C++23
        wire.push_back(0x00);

        // col 2: flag (Boolean, 0)
        push_str("flag");
        wire.push_back(static_cast<uint8_t>(axon::BinaryTypeKind::Boolean)); // NOSONAR - S7035: std::to_underlying requires C++23
        wire.push_back(0x00);

        // col 3: ts column with delta encoding, uniform UTC kind, and whole-second ticks
        push_str("ts");
        wire.push_back(static_cast<uint8_t>(axon::BinaryTypeKind::DateTime)); // NOSONAR - S7035: std::to_underlying requires C++23
        wire.push_back(static_cast<uint8_t>( // NOSONAR - S6022: binary wire protocol operates on uint8_t
            axon::COL_FLAG_DELTA_ENCODED | axon::COL_FLAG_UNIFORM_DT_KIND
            | (1u << axon::COL_FLAG_DT_KIND_SHIFT) | axon::COL_FLAG_WHOLE_SECOND_TICKS
        ));

        push_var_u64(3);     // rowCount = 3
        wire.push_back(0x02); // row_null_mask: bit 1 set -> row 1 is null, liveRows = 2 (rows 0 and 2)

        // col 0 values: 42, 50 (deltas: +42, +8)
        push_zz(42);
        push_zz(8);

        // col 1 values: 2.5f, -1.25f
        for (float f : {2.5f, -1.25f}) {
            const auto bits = std::bit_cast<uint32_t>(f);
            wire.push_back(static_cast<uint8_t>(bits & 0xFFu));
            wire.push_back(static_cast<uint8_t>((bits >> 8u) & 0xFFu));
            wire.push_back(static_cast<uint8_t>((bits >> 16u) & 0xFFu));
            wire.push_back(static_cast<uint8_t>((bits >> 24u) & 0xFFu));
        }

        // col 2 values: true, false -> 0b01 = 0x01
        wire.push_back(0x01);

        // col 3 values: Unix epoch 1970-01-01T00:00:00Z and +3600s (1970-01-01T01:00:00Z)
        push_zz(axon::time::UNIX_EPOCH_SECONDS);
        push_zz(3600);

        auto dec = axon::AxonBinarySerializer::decode(wire);
        CHECK(dec.schema.name == "CrossLang");
        CHECK(dec.data_block.rows.size() == 3);
        CHECK(std::get<int64_t>(dec.data_block.rows[0].at("id")) == 42);
        CHECK(approx_eq(std::get<double>(dec.data_block.rows[0].at("score")), 2.5));
        CHECK(std::get<bool>(dec.data_block.rows[0].at("flag")) == true);
        CHECK(std::get<std::string>(dec.data_block.rows[0].at("ts")) == "1970-01-01T00:00:00Z");

        // Row 1 was null
        CHECK(std::holds_alternative<std::monostate>(dec.data_block.rows[1].at("id")));
        CHECK(std::holds_alternative<std::monostate>(dec.data_block.rows[1].at("ts")));

        // Row 2
        CHECK(std::get<int64_t>(dec.data_block.rows[2].at("id")) == 50);
        CHECK(approx_eq(std::get<double>(dec.data_block.rows[2].at("score")), -1.25));
        CHECK(std::get<bool>(dec.data_block.rows[2].at("flag")) == false);
        CHECK(std::get<std::string>(dec.data_block.rows[2].at("ts")) == "1970-01-01T01:00:00Z");
    }

    // 4. Error handling on truncated / invalid binary payloads
    {
        bool threw = false;
        try {
            std::vector<uint8_t> bad = {0x03};
            (void)axon::AxonBinarySerializer::decode(bad);
        } catch (const axon::AxonException&) {
            threw = true;
        }
        CHECK(threw);

        threw = false;
        try {
            std::vector<uint8_t> bad_ver = {0x99, 0x00};
            (void)axon::AxonBinarySerializer::decode(bad_ver);
        } catch (const axon::AxonException&) {
            threw = true;
        }
        CHECK(threw);
    }
}

void test_empty_and_extreme_values() {
    axon::Schema s;
    s.name = "Extremes";
    s.fields = {
        {"big", axon::AxonType::Integer, false},
        {"label", axon::AxonType::String, false},
    };

    // 0 rows
    {
        std::vector<std::map<std::string, axon::AxonValue>> empty_rows;
        auto v1 = axon::AxonSerializer::serialize(s, empty_rows);
        auto v2 = axon::AxonSerializer::serialize_compact_llm(s, empty_rows);
        auto bin = axon::AxonBinarySerializer::encode(s, empty_rows);

        CHECK(axon::AxonParser::parse(v1, true).data_blocks[0].rows.empty());
        CHECK(axon::AxonParser::parse(v2, true).data_blocks[0].rows.empty());
        CHECK(axon::AxonBinarySerializer::decode(bin).data_block.rows.empty());
    }

    // Extreme int64 values
    {
        std::vector<std::map<std::string, axon::AxonValue>> rows = {
            {{"big", std::numeric_limits<int64_t>::max()}, {"label", std::string("max")}},
            {{"big", std::numeric_limits<int64_t>::min()}, {"label", std::string("min")}},
            {{"big", int64_t{0}}, {"label", std::string("zero")}},
        };
        auto v2 = axon::AxonSerializer::serialize_compact_llm(s, rows);
        auto p2 = axon::AxonParser::parse(v2, true);
        CHECK(std::get<int64_t>(p2.data_blocks[0].rows[0].at("big")) == std::numeric_limits<int64_t>::max());
        CHECK(std::get<int64_t>(p2.data_blocks[0].rows[1].at("big")) == std::numeric_limits<int64_t>::min());
        CHECK(std::get<int64_t>(p2.data_blocks[0].rows[2].at("big")) == 0);

        auto bin = axon::AxonBinarySerializer::encode(s, rows);
        auto dec = axon::AxonBinarySerializer::decode(bin);
        CHECK(std::get<int64_t>(dec.data_block.rows[0].at("big")) == std::numeric_limits<int64_t>::max());
        CHECK(std::get<int64_t>(dec.data_block.rows[1].at("big")) == std::numeric_limits<int64_t>::min());
        CHECK(std::get<int64_t>(dec.data_block.rows[2].at("big")) == 0);
    }
}

void run_employee_benchmark() {
    static const std::vector<std::string> FIRST_NAMES = {
        "Alice", "Bob", "Carol", "Dave", "Eve", "Frank", "Grace", "Henry", "Ivy", "Jack",
        "Kate", "Leo", "Mia", "Noah", "Olivia", "Peter", "Quinn", "Rose", "Sam", "Tina"
    };
    static const std::vector<std::string> LAST_NAMES = {
        "Smith", "Johnson", "Williams", "Brown", "Jones", "Garcia", "Miller", "Davis",
        "Rodriguez", "Martinez", "Hernandez", "Lopez", "Gonzalez", "Wilson", "Anderson"
    };
    static const std::vector<std::string> DEPARTMENTS = {
        "Engineering", "Sales", "Marketing", "Finance", "HR", "Operations", "Legal", "Support"
    };

    axon::Schema schema;
    schema.name = "Employee";
    schema.fields = {
        {"id", axon::AxonType::Integer, false},
        {"name", axon::AxonType::String, false},
        {"email", axon::AxonType::String, false},
        {"department", axon::AxonType::String, false},
        {"salary", axon::AxonType::Decimal, false},
        {"years_experience", axon::AxonType::Integer, false},
        {"active", axon::AxonType::Boolean, false},
    };

    constexpr size_t ROW_COUNT = 1000;
    std::mt19937 rng(42); // NOSONAR - S2245: deterministic synthetic benchmark seed
    std::uniform_int_distribution<size_t> fn_dist(0, FIRST_NAMES.size() - 1);
    std::uniform_int_distribution<size_t> ln_dist(0, LAST_NAMES.size() - 1);
    std::uniform_int_distribution<size_t> dep_dist(0, DEPARTMENTS.size() - 1);
    std::uniform_real_distribution sal_dist(50000.0, 200000.0);
    std::uniform_int_distribution<int64_t> exp_dist(1, 29);
    std::uniform_real_distribution act_dist(0.0, 1.0);

    axon::FastDataBlock fast_employees;
    fast_employees.schema_name = schema.name;
    fast_employees.schema = schema;
    fast_employees.count = ROW_COUNT;
    fast_employees.row_count = ROW_COUNT;
    fast_employees.cells.reserve(ROW_COUNT * schema.fields.size());

    auto to_lower = [](const std::string& s) {
        std::string r = s;
        for (char& c : r) {
            if (c >= 'A' && c <= 'Z') {
                c = static_cast<char>(c - 'A' + 'a');
            }
        }
        return r;
    };

    std::ostringstream json_ss;
    json_ss << "[";
    for (size_t i = 0; i < ROW_COUNT; ++i) {
        const std::string& fn = FIRST_NAMES[fn_dist(rng)];
        const std::string& ln = LAST_NAMES[ln_dist(rng)];
        const std::string name = fn + " " + ln;
        const std::string email = to_lower(fn) + "." + to_lower(ln) + "@example.com";
        const std::string& dept = DEPARTMENTS[dep_dist(rng)];
        const double salary = std::round(sal_dist(rng) * 100.0) / 100.0;
        const int64_t yrs = exp_dist(rng);
        const bool active = act_dist(rng) > 0.1;

        fast_employees.cells.emplace_back(static_cast<int64_t>(i + 1));
        fast_employees.cells.emplace_back(name);
        fast_employees.cells.emplace_back(email);
        fast_employees.cells.emplace_back(dept);
        fast_employees.cells.emplace_back(salary);
        fast_employees.cells.emplace_back(yrs);
        fast_employees.cells.emplace_back(active);

        if (i > 0) {
            json_ss << ",";
        }
        json_ss << std::format(
            R"({{"id":{},"name":"{}","email":"{}","department":"{}","salary":{:.2f},"years_experience":{},"active":{}}})",
            i + 1, name, email, dept, salary, yrs, active ? "true" : "false"
        );
    }
    json_ss << "]";
    const size_t json_bytes = json_ss.str().size();

    const auto map_rows = fast_employees.to_data_block().rows;

    // Verify correctness across all 3 wire formats on 1,000 rows
    const std::string v1_payload = axon::AxonSerializer::serialize(schema, fast_employees);
    const std::string v2_payload = axon::AxonSerializer::serialize_compact_llm(schema, fast_employees);
    const std::vector<uint8_t> bin_payload = axon::AxonBinarySerializer::encode(schema, fast_employees);

    const auto v1_dec = axon::AxonParser::parse_fast(v1_payload, true);
    const auto v2_dec = axon::AxonParser::parse_fast(v2_payload, true);
    const auto bin_dec = axon::AxonBinarySerializer::decode_fast(bin_payload);
    CHECK(v1_dec.data_blocks[0].row_count == ROW_COUNT);
    CHECK(v2_dec.data_blocks[0].row_count == ROW_COUNT);
    CHECK(bin_dec.row_count == ROW_COUNT);
    for (size_t r = 0; r < ROW_COUNT; ++r) {
        CHECK(std::get<int64_t>(v2_dec.data_blocks[0].at(r, 0)) == std::get<int64_t>(fast_employees.at(r, 0)));
        CHECK(std::get<std::string>(v2_dec.data_blocks[0].at(r, 3)) == std::get<std::string>(fast_employees.at(r, 3)));
        CHECK(std::get<bool>(v2_dec.data_blocks[0].at(r, 6)) == std::get<bool>(fast_employees.at(r, 6)));
        CHECK(std::get<int64_t>(bin_dec.at(r, 0)) == std::get<int64_t>(fast_employees.at(r, 0)));
        CHECK(approx_eq(std::get<double>(bin_dec.at(r, 4)), std::get<double>(fast_employees.at(r, 4)), 1e-6));
        CHECK(std::get<bool>(bin_dec.at(r, 6)) == std::get<bool>(fast_employees.at(r, 6)));
    }

    auto bench_us = [](int warmup, int iters, auto&& fn) {
        for (int i = 0; i < warmup; ++i) {
            fn();
        }
        const auto t0 = std::chrono::steady_clock::now();
        for (int i = 0; i < iters; ++i) {
            fn();
        }
        const auto t1 = std::chrono::steady_clock::now();
        const double total_us = std::chrono::duration<double, std::micro>(t1 - t0).count();
        return total_us / static_cast<double>(iters);
    };

    volatile size_t sink = 0; // NOSONAR - S3687: single-threaded benchmark DCE barrier
    constexpr int WARMUP = 20;
    constexpr int ITERS = 200;

    const double v1_ser_fast_us = bench_us(WARMUP, ITERS, [&schema, &fast_employees, &sink]() {
        auto s = axon::AxonSerializer::serialize(schema, fast_employees);
        sink = sink + s.size();
    });
    const double v1_parse_fast_us = bench_us(WARMUP, ITERS, [&v1_payload, &sink]() {
        auto r = axon::AxonParser::parse_fast(v1_payload);
        sink = sink + r.data_blocks[0].row_count;
    });
    const double v1_parse_map_us = bench_us(10, 50, [&v1_payload, &sink]() {
        auto r = axon::AxonParser::parse(v1_payload);
        sink = sink + r.data_blocks[0].rows.size();
    });

    const double v2_ser_fast_us = bench_us(WARMUP, ITERS, [&schema, &fast_employees, &sink]() {
        auto s = axon::AxonSerializer::serialize_compact_llm(schema, fast_employees);
        sink = sink + s.size();
    });
    const double v2_parse_fast_us = bench_us(WARMUP, ITERS, [&v2_payload, &sink]() {
        auto r = axon::AxonParser::parse_fast(v2_payload);
        sink = sink + r.data_blocks[0].row_count;
    });
    const double v2_parse_map_us = bench_us(10, 50, [&v2_payload, &sink]() {
        auto r = axon::AxonParser::parse(v2_payload);
        sink = sink + r.data_blocks[0].rows.size();
    });

    const double bin_enc_fast_us = bench_us(WARMUP, ITERS, [&schema, &fast_employees, &sink]() {
        auto b = axon::AxonBinarySerializer::encode(schema, fast_employees);
        sink = sink + b.size();
    });
    const double bin_dec_fast_us = bench_us(WARMUP, ITERS, [&bin_payload, &sink]() {
        auto r = axon::AxonBinarySerializer::decode_fast(bin_payload);
        sink = sink + r.row_count;
    });
    const double bin_dec_map_us = bench_us(10, 50, [&bin_payload, &sink]() {
        auto r = axon::AxonBinarySerializer::decode(bin_payload);
        sink = sink + r.data_block.rows.size();
    });

    (void)map_rows;
    (void)sink;

    const auto pct_vs_json = [json_bytes](size_t bytes) {
        return 100.0 * (1.0 - static_cast<double>(bytes) / static_cast<double>(json_bytes));
    };

    std::cout << "\n=== 1,000-Row Employee Benchmark (C++20 /O2) ===\n";
    std::cout << "Payload sizes:\n";
    std::cout << std::format("  JSON (minified):      {:8} bytes (baseline)\n", json_bytes);
    std::cout << std::format("  AXON v1 text:         {:8} bytes ({:.1f}% smaller vs JSON)\n", v1_payload.size(), pct_vs_json(v1_payload.size()));
    std::cout << std::format("  AXON v2 CompactLlm:   {:8} bytes ({:.1f}% smaller vs JSON)\n", v2_payload.size(), pct_vs_json(v2_payload.size()));
    std::cout << std::format("  AXON Binary v3:       {:8} bytes ({:.1f}% smaller vs JSON)\n", bin_payload.size(), pct_vs_json(bin_payload.size()));
    std::cout << "\nv2 CompactLlm header:\n  " << v2_payload.substr(0, v2_payload.find('\n')) << "\n";
    std::cout << std::format("\nTimings (average over {} fast / 50 map iterations):\n", ITERS);
    std::cout << std::format("  v1 serialize (fast):         {:8.1f} us\n", v1_ser_fast_us);
    std::cout << std::format("  v1 parse_fast:               {:8.1f} us\n", v1_parse_fast_us);
    std::cout << std::format("  v1 parse (std::map rows):    {:8.1f} us\n", v1_parse_map_us);
    std::cout << std::format("  v2 CompactLlm ser (fast):    {:8.1f} us\n", v2_ser_fast_us);
    std::cout << std::format("  v2 parse_fast:               {:8.1f} us\n", v2_parse_fast_us);
    std::cout << std::format("  v2 parse (std::map rows):    {:8.1f} us\n", v2_parse_map_us);
    std::cout << std::format("  Binary v3 encode (fast):     {:8.1f} us\n", bin_enc_fast_us);
    std::cout << std::format("  Binary v3 decode_fast:       {:8.1f} us\n", bin_dec_fast_us);
    std::cout << std::format("  Binary v3 decode (std::map): {:8.1f} us\n", bin_dec_map_us);
}

} // namespace

int main() {
    try {
        test_legacy_and_empty_inputs();
        test_v1_headers_delimiters_and_escaping();
        test_v2_handcrafted_wire_format();
        test_v2_serializer_auto_features_and_roundtrip();
        test_binary_v3_wire_format_and_interop();
        test_empty_and_extreme_values();
        run_employee_benchmark();
    } catch (const std::exception& e) {
        std::cerr << "[FATAL] Unhandled exception: " << e.what() << "\n";
        return 1;
    }

    const auto& stats = test_stats();
    std::cout << "\n=== Test Summary: " << stats.passed << " passed, " << stats.failed << " failed ===\n";
    return stats.failed == 0 ? 0 : 1;
}
