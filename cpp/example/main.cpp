#include "axon_parser.hpp"
#include <iomanip>
#include <iostream>

namespace {

void print_value(const axon::AxonValue& value) {
    std::visit([](const auto& v) {
        using T = std::decay_t<decltype(v)>;
        if constexpr (std::is_same_v<T, std::monostate>) {
            std::cout << "null";
        } else if constexpr (std::is_same_v<T, std::string>) {
            std::cout << v;
        } else if constexpr (std::is_same_v<T, bool>) {
            std::cout << (v ? "true" : "false");
        } else {
            std::cout << v;
        }
    }, value);
}

const char* type_name(axon::AxonType t) {
    switch (t) {
        case axon::AxonType::String:    return "String";
        case axon::AxonType::Integer:   return "Integer";
        case axon::AxonType::Float:     return "Float";
        case axon::AxonType::Boolean:   return "Boolean";
        case axon::AxonType::Timestamp: return "Timestamp";
        case axon::AxonType::Decimal:   return "Decimal";
    }
    return "Unknown";
}

} // namespace

int main() {
    try {
        // ====================================================================
        // 1. Legacy @schema / @data format (100% backwards compatible)
        // ====================================================================
        std::cout << "=== 1. Legacy @schema / @data ===\n";
        const std::string legacy_data = R"(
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

        auto legacy_result = axon::AxonParser::parse(legacy_data);
        std::cout << "Parsed " << legacy_result.schemas.size() << " schema(s) and "
                  << legacy_result.data_blocks.size() << " data block(s)\n";

        for (const auto& schema : legacy_result.schemas) {
            std::cout << "Schema: " << schema.name << "\n";
            for (const auto& field : schema.fields) {
                std::cout << "  - " << field.name << ": " << type_name(field.type)
                          << (field.is_nullable ? "?" : "") << "\n";
            }
        }
        for (const auto& block : legacy_result.data_blocks) {
            for (const auto& row : block.rows) {
                std::cout << "  ";
                for (const auto& [k, v] : row) {
                    std::cout << k << "=";
                    print_value(v);
                    std::cout << " ";
                }
                std::cout << "\n";
            }
        }

        // ====================================================================
        // 2. AXON v2.0 CompactLlm (auto @yyMMdd, I+, T+, [dict], =default)
        // ====================================================================
        std::cout << "\n=== 2. AXON v2.0 CompactLlm ===\n";
        axon::Schema event_schema;
        event_schema.name = "AuditEvent";
        event_schema.fields = {
            {"id", axon::AxonType::Integer, false},
            {"actor", axon::AxonType::String, false},
            {"service", axon::AxonType::String, false},
            {"ok", axon::AxonType::Boolean, false},
            {"latency_ms", axon::AxonType::Float, false},
            {"ts", axon::AxonType::Timestamp, false},
        };

        std::vector<std::map<std::string, axon::AxonValue>> events;
        const std::vector<std::string> services = {
            "Authentication", "Authentication", "BillingService", "Authentication",
            "BillingService", "Authentication", "Authentication", "BillingService"
        };
        for (size_t i = 0; i < services.size(); ++i) {
            const int sec = static_cast<int>(i * 10);
            char ts_buf[32];
            ts_buf[0] = '\0';
            axon::time::ParsedTimestamp ts;
            ts.ticks = axon::time::days_from_civil_0001(2025, 1, 15) * axon::time::TICKS_PER_DAY
                + (9 * 3600 + sec) * axon::time::TICKS_PER_SECOND;
            ts.kind = 1;
            const size_t n = axon::time::format_iso8601_into(ts, ts_buf);

            events.push_back({
                {"id", static_cast<int64_t>(1001 + i)},
                {"actor", std::string("svc-worker")},
                {"service", services[i]},
                {"ok", i != 4},
                {"latency_ms", 1.25 + static_cast<double>(i) * 0.5},
                {"ts", std::string(ts_buf, n)},
            });
        }

        const std::string v1_text = axon::AxonSerializer::serialize(event_schema, events);
        const std::string v2_text = axon::AxonSerializer::serialize_compact_llm(event_schema, events);

        std::cout << "AXON v1 size: " << v1_text.size() << " bytes\n";
        std::cout << "AXON v2 CompactLlm size: " << v2_text.size() << " bytes\n";
        std::cout << "--- v2 CompactLlm payload ---\n" << v2_text << "\n-----------------------------\n";

        auto v2_parsed = axon::AxonParser::parse(v2_text, true);
        std::cout << "Decoded " << v2_parsed.data_blocks[0].rows.size()
                  << " rows from v2 CompactLlm; row[0] ts="
                  << std::get<std::string>(v2_parsed.data_blocks[0].rows[0].at("ts"))
                  << ", row[7] id="
                  << std::get<int64_t>(v2_parsed.data_blocks[0].rows[7].at("id"))
                  << ", service="
                  << std::get<std::string>(v2_parsed.data_blocks[0].rows[7].at("service")) << "\n";

        // ====================================================================
        // 3. Columnar Binary v3 (C#/Rust/TS/C wire compatible)
        // ====================================================================
        std::cout << "\n=== 3. Columnar Binary v3 ===\n";
        const auto bin = axon::AxonBinarySerializer::encode(event_schema, events);
        const auto decoded = axon::AxonBinarySerializer::decode(bin);

        std::cout << "Binary v3 size: " << bin.size() << " bytes (magic=0x"
                  << std::hex << std::setw(2) << std::setfill('0') << static_cast<int>(bin[0])
                  << std::dec << ")\n";
        std::cout << "Decoded schema '" << decoded.schema.name << "' with "
                  << decoded.schema.fields.size() << " columns and "
                  << decoded.data_block.rows.size() << " rows\n";
        std::cout << "Row[4] ok=" << (std::get<bool>(decoded.data_block.rows[4].at("ok")) ? "true" : "false")
                  << ", ts=" << std::get<std::string>(decoded.data_block.rows[4].at("ts")) << "\n";

    } catch (const std::exception& e) {
        std::cerr << "Error: " << e.what() << "\n";
        return 1;
    }

    return 0;
}
