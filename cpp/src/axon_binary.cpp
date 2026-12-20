#include "axon_parser.hpp"

#include <array>
#include <bit>
#include <charconv>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <format>
#include <limits>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

namespace axon {

namespace {

inline size_t bitmask_byte_len(size_t bit_count) noexcept {
    return (bit_count + 7u) >> 3u;
}

inline void set_bit(uint8_t* mask, size_t idx) noexcept {
    mask[idx >> 3u] |= static_cast<uint8_t>(1u << (idx & 7u)); // NOSONAR
}

inline bool get_bit(const uint8_t* mask, size_t idx) noexcept {
    return (mask[idx >> 3u] & static_cast<uint8_t>(1u << (idx & 7u))) != 0; // NOSONAR
}

inline size_t count_present_bits(const uint8_t* null_mask, size_t total_bits) noexcept {
    const size_t full_bytes = total_bits >> 3u;
    size_t nulls = 0;
    for (size_t i = 0; i < full_bytes; ++i) {
        nulls += static_cast<size_t>(std::popcount(null_mask[i]));
    }
    if (const size_t rem = total_bits & 7u; rem > 0) {
        const auto valid_mask = static_cast<uint8_t>((1u << rem) - 1u);
        nulls += static_cast<size_t>(std::popcount(static_cast<uint8_t>(null_mask[full_bytes] & valid_mask))); // NOSONAR
    }
    return total_bits - nulls;
}

inline uint64_t zigzag_encode(int64_t v) noexcept {
    const auto uv = static_cast<uint64_t>(v);
    const uint64_t sign_mask = v < 0 ? ~uint64_t{0} : uint64_t{0};
    return (uv << 1u) ^ sign_mask;
}

inline int64_t zigzag_decode(uint64_t u) noexcept {
    return static_cast<int64_t>(u >> 1u) ^ -static_cast<int64_t>(u & 1ULL);
}

inline int64_t to_dotnet_binary(time::ParsedTimestamp ts) noexcept {
    const uint64_t ticks_bits = static_cast<uint64_t>(ts.ticks) & 0x3FFF'FFFF'FFFF'FFFFULL;
    const uint64_t kind_bits = static_cast<uint64_t>(ts.kind & 0x03u) << 62u; // NOSONAR
    return static_cast<int64_t>(ticks_bits | kind_bits);
}

inline time::ParsedTimestamp from_dotnet_binary(int64_t raw) noexcept {
    const auto u = static_cast<uint64_t>(raw);
    time::ParsedTimestamp ts;
    ts.ticks = static_cast<int64_t>(u & 0x3FFF'FFFF'FFFF'FFFFULL);
    ts.kind = static_cast<uint8_t>((u >> 62u) & 0x03u);
    return ts;
}

// 96-bit unsigned multiply by 10 + add digit (for exact .NET decimal encoding)
inline bool mul10_add_u96(uint32_t& lo, uint32_t& mid, uint32_t& hi, uint32_t digit) noexcept {
    uint64_t cur = static_cast<uint64_t>(lo) * 10ULL + digit;
    lo = static_cast<uint32_t>(cur & 0xFFFF'FFFFULL);
    uint64_t carry = cur >> 32u;

    cur = static_cast<uint64_t>(mid) * 10ULL + carry;
    mid = static_cast<uint32_t>(cur & 0xFFFF'FFFFULL);
    carry = cur >> 32u;

    cur = static_cast<uint64_t>(hi) * 10ULL + carry;
    if ((cur >> 32u) != 0ULL) {
        return false;
    }
    hi = static_cast<uint32_t>(cur & 0xFFFF'FFFFULL);
    return true;
}

inline std::array<int32_t, 4> double_to_dotnet_decimal_bits(double val) noexcept { // NOSONAR
    if (!std::isfinite(val) || val == 0.0) {
        return {0, 0, 0, 0};
    }

    const bool neg = std::signbit(val);
    const double abs_val = std::abs(val);

    std::array<char, 64> buf{};
    auto [ptr, ec] = std::to_chars(buf.data(), buf.data() + buf.size(), abs_val);
    if (ec != std::errc{}) {
        return {0, 0, 0, 0};
    }
    const std::string_view sv(buf.data(), static_cast<size_t>(ptr - buf.data()));

    // Parse digits + exponent (e.g. "12345.67" or "1.5e-6" or "1e+12")
    uint32_t lo = 0;
    uint32_t mid = 0;
    uint32_t hi = 0;
    int frac_digits = 0;
    bool seen_dot = false;
    int exp10 = 0;

    size_t i = 0;
    while (i < sv.size()) {
        const char c = sv[i];
        if (c == '.') {
            seen_dot = true;
            ++i;
            continue;
        }
        if (c == 'e' || c == 'E') {
            ++i;
            if (i < sv.size() && sv[i] == '+') {
                ++i;
            }
            (void)std::from_chars(sv.data() + i, sv.data() + sv.size(), exp10);
            break;
        }
        if (c >= '0' && c <= '9' && mul10_add_u96(lo, mid, hi, static_cast<uint32_t>(c - '0')) && seen_dot) {
            ++frac_digits;
        }
        ++i;
    }

    int scale = frac_digits - exp10;
    while (scale < 0) {
        if (!mul10_add_u96(lo, mid, hi, 0)) {
            break;
        }
        ++scale;
    }
    if (scale > 28) {
        scale = 28;
    } else if (scale < 0) {
        scale = 0;
    }

    const uint32_t flags = (neg ? 0x8000'0000u : 0u) | (static_cast<uint32_t>(scale) << 16u);
    return {
        static_cast<int32_t>(lo),
        static_cast<int32_t>(mid),
        static_cast<int32_t>(hi),
        static_cast<int32_t>(flags)
    };
}

inline double dotnet_decimal_bits_to_double(const std::array<int32_t, 4>& bits) noexcept {
    static constexpr std::array<double, 29> POW10 = {
        1e0, 1e1, 1e2, 1e3, 1e4, 1e5, 1e6, 1e7, 1e8, 1e9,
        1e10, 1e11, 1e12, 1e13, 1e14, 1e15, 1e16, 1e17, 1e18, 1e19,
        1e20, 1e21, 1e22, 1e23, 1e24, 1e25, 1e26, 1e27, 1e28
    };
    const auto lo = static_cast<uint32_t>(bits[0]);
    const auto mid = static_cast<uint32_t>(bits[1]);
    const auto hi = static_cast<uint32_t>(bits[2]);
    const auto flags = static_cast<uint32_t>(bits[3]);
    const uint32_t scale = (flags >> 16u) & 0xFFu;
    const bool neg = (flags & 0x8000'0000u) != 0u;

    double mag = static_cast<double>(lo)
        + static_cast<double>(mid) * 4294967296.0
        + static_cast<double>(hi) * 18446744073709551616.0;
    if (scale > 0) {
        if (scale < POW10.size()) {
            mag /= POW10[scale];
        } else {
            mag /= std::pow(10.0, static_cast<double>(scale));
        }
    }
    return neg ? -mag : mag;
}

inline AxonType binary_kind_to_axon_type(BinaryTypeKind kind) noexcept {
    switch (kind) {
        case BinaryTypeKind::String:
        case BinaryTypeKind::Char:
        case BinaryTypeKind::Guid:
            return AxonType::String;
        case BinaryTypeKind::Int32:
        case BinaryTypeKind::Int64:
        case BinaryTypeKind::Int16:
        case BinaryTypeKind::Byte:
        case BinaryTypeKind::SByte:
        case BinaryTypeKind::UInt32:
        case BinaryTypeKind::UInt64:
        case BinaryTypeKind::UInt16:
        case BinaryTypeKind::DateOnly:
        case BinaryTypeKind::TimeOnly:
        case BinaryTypeKind::TimeSpan:
            return AxonType::Integer;
        case BinaryTypeKind::Double:
        case BinaryTypeKind::Float:
        case BinaryTypeKind::Half:
            return AxonType::Float;
        case BinaryTypeKind::Decimal:
            return AxonType::Decimal;
        case BinaryTypeKind::Boolean:
            return AxonType::Boolean;
        case BinaryTypeKind::DateTime:
        case BinaryTypeKind::DateTimeOffset:
            return AxonType::Timestamp;
    }
    return AxonType::String;
}

// ============================================================================
// BinaryWriter
// ============================================================================

class BinaryWriter {
public:
    explicit BinaryWriter(std::vector<uint8_t>& buf) noexcept : buf_(buf) {}

    void write_u8(uint8_t v) {
        buf_.push_back(v);
    }

    void write_u32_le(uint32_t v) {
        const size_t pos = buf_.size();
        buf_.resize(pos + 4);
        buf_[pos]     = static_cast<uint8_t>(v & 0xFFu);
        buf_[pos + 1] = static_cast<uint8_t>((v >> 8u) & 0xFFu);
        buf_[pos + 2] = static_cast<uint8_t>((v >> 16u) & 0xFFu);
        buf_[pos + 3] = static_cast<uint8_t>((v >> 24u) & 0xFFu);
    }

    void write_i32_le(int32_t v) {
        write_u32_le(static_cast<uint32_t>(v));
    }

    void write_u64_le(uint64_t v) {
        const size_t pos = buf_.size();
        buf_.resize(pos + 8);
        buf_[pos]     = static_cast<uint8_t>(v & 0xFFULL);
        buf_[pos + 1] = static_cast<uint8_t>((v >> 8u) & 0xFFULL);
        buf_[pos + 2] = static_cast<uint8_t>((v >> 16u) & 0xFFULL);
        buf_[pos + 3] = static_cast<uint8_t>((v >> 24u) & 0xFFULL);
        buf_[pos + 4] = static_cast<uint8_t>((v >> 32u) & 0xFFULL);
        buf_[pos + 5] = static_cast<uint8_t>((v >> 40u) & 0xFFULL);
        buf_[pos + 6] = static_cast<uint8_t>((v >> 48u) & 0xFFULL);
        buf_[pos + 7] = static_cast<uint8_t>((v >> 56u) & 0xFFULL);
    }

    void write_i64_le(int64_t v) {
        write_u64_le(static_cast<uint64_t>(v));
    }

    void write_f64_le(double v) {
        write_u64_le(std::bit_cast<uint64_t>(v));
    }

    void write_var_u32(uint32_t v) {
        while (v >= 0x80u) {
            buf_.push_back(static_cast<uint8_t>((v & 0x7Fu) | 0x80u));
            v >>= 7u;
        }
        buf_.push_back(static_cast<uint8_t>(v));
    }

    void write_var_u64(uint64_t v) {
        while (v >= 0x80ULL) {
            buf_.push_back(static_cast<uint8_t>((v & 0x7FULL) | 0x80ULL));
            v >>= 7u;
        }
        buf_.push_back(static_cast<uint8_t>(v));
    }

    void write_zigzag_i64(int64_t v) {
        write_var_u64(zigzag_encode(v));
    }

    void write_utf8_str(std::string_view sv) {
        write_var_u32(static_cast<uint32_t>(sv.size()));
        if (!sv.empty()) {
            const size_t pos = buf_.size();
            buf_.resize(pos + sv.size());
            std::memcpy(buf_.data() + pos, sv.data(), sv.size());
        }
    }

    size_t reserve_zeroed(size_t count) {
        const size_t start = buf_.size();
        buf_.resize(start + count, 0u);
        return start;
    }

    uint8_t* ptr_at(size_t offset) noexcept {
        return buf_.data() + offset;
    }

private:
    std::vector<uint8_t>& buf_;
};

// ============================================================================
// BinaryReader
// ============================================================================

class BinaryReader {
public:
    explicit BinaryReader(std::span<const uint8_t> data) noexcept
        : data_(data) {}

    uint8_t read_u8() {
        ensure(1);
        return data_[pos_++];
    }

    uint16_t read_u16_le() {
        ensure(2);
        const uint16_t v = static_cast<uint16_t>(data_[pos_])
            | (static_cast<uint16_t>(data_[pos_ + 1]) << 8u);
        pos_ += 2;
        return v;
    }

    int16_t read_i16_le() {
        return static_cast<int16_t>(read_u16_le());
    }

    uint32_t read_u32_le() {
        ensure(4);
        const uint32_t v = static_cast<uint32_t>(data_[pos_])
            | (static_cast<uint32_t>(data_[pos_ + 1]) << 8u)
            | (static_cast<uint32_t>(data_[pos_ + 2]) << 16u)
            | (static_cast<uint32_t>(data_[pos_ + 3]) << 24u);
        pos_ += 4;
        return v;
    }

    int32_t read_i32_le() {
        return static_cast<int32_t>(read_u32_le());
    }

    uint64_t read_u64_le() {
        ensure(8);
        const uint64_t v = static_cast<uint64_t>(data_[pos_])
            | (static_cast<uint64_t>(data_[pos_ + 1]) << 8u)
            | (static_cast<uint64_t>(data_[pos_ + 2]) << 16u)
            | (static_cast<uint64_t>(data_[pos_ + 3]) << 24u)
            | (static_cast<uint64_t>(data_[pos_ + 4]) << 32u)
            | (static_cast<uint64_t>(data_[pos_ + 5]) << 40u)
            | (static_cast<uint64_t>(data_[pos_ + 6]) << 48u)
            | (static_cast<uint64_t>(data_[pos_ + 7]) << 56u);
        pos_ += 8;
        return v;
    }

    int64_t read_i64_le() {
        return static_cast<int64_t>(read_u64_le());
    }

    float read_f32_le() {
        return std::bit_cast<float>(read_u32_le());
    }

    double read_f64_le() {
        return std::bit_cast<double>(read_u64_le());
    }

    uint32_t read_var_u32() {
        if (pos_ < data_.size()) {
            const uint8_t b0 = data_[pos_];
            if (b0 < 0x80u) {
                ++pos_;
                return static_cast<uint32_t>(b0);
            }
        }
        uint32_t result = 0;
        uint32_t shift = 0;
        while (shift < 35u) {
            const uint8_t b = read_u8();
            result |= static_cast<uint32_t>(b & 0x7Fu) << shift; // NOSONAR
            if ((b & 0x80u) == 0u) { // NOSONAR
                return result;
            }
            shift += 7u;
        }
        throw AxonException("Malformed varuint32 in AXON binary v3 stream");
    }

    uint64_t read_var_u64() {
        if (pos_ + 2 <= data_.size()) {
            const uint8_t b0 = data_[pos_];
            if (b0 < 0x80u) {
                ++pos_;
                return static_cast<uint64_t>(b0);
            }
            const uint8_t b1 = data_[pos_ + 1];
            if (b1 < 0x80u) {
                pos_ += 2;
                return static_cast<uint64_t>(b0 & 0x7Fu) | (static_cast<uint64_t>(b1) << 7u); // NOSONAR
            }
        }
        uint64_t result = 0;
        uint32_t shift = 0;
        while (shift < 70u) {
            const uint8_t b = read_u8();
            result |= static_cast<uint64_t>(b & 0x7Fu) << shift; // NOSONAR
            if ((b & 0x80u) == 0u) { // NOSONAR
                return result;
            }
            shift += 7u;
        }
        throw AxonException("Malformed varuint64 in AXON binary v3 stream");
    }

    int64_t read_zigzag_i64() {
        return zigzag_decode(read_var_u64());
    }

    std::span<const uint8_t> read_slice(size_t count) {
        ensure(count);
        auto slice = data_.subspan(pos_, count);
        pos_ += count;
        return slice;
    }

    std::string read_utf8_string() {
        const auto len = static_cast<size_t>(read_var_u32());
        if (len == 0) {
            return {};
        }
        const auto bytes = read_slice(len);
        return std::string(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    }

    double read_decimal_as_double() {
        std::array<int32_t, 4> bits{};
        bits[0] = read_i32_le();
        bits[1] = read_i32_le();
        bits[2] = read_i32_le();
        bits[3] = read_i32_le();
        return dotnet_decimal_bits_to_double(bits);
    }

private:
    void ensure(size_t count) const {
        if (count > data_.size() - pos_) {
            throw AxonException("Unexpected end of AXON binary v3 payload");
        }
    }

    std::span<const uint8_t> data_;
    size_t pos_ = 0;
};

// ============================================================================
// Encode implementation
// ============================================================================

struct BinaryColumnMeta {
    BinaryTypeKind kind = BinaryTypeKind::String;
    uint8_t flags = 0;
};

std::vector<uint8_t> encode_impl( // NOSONAR
    const Schema& schema,
    size_t row_count,
    const std::vector<AxonValue>& cells,
    const BinaryEncodeOptions& options
) {
    const size_t col_count = schema.fields.size();
    std::vector<BinaryColumnMeta> col_meta(col_count);

    // Pre-parsed timestamp cache per timestamp column to avoid double parsing
    std::vector<std::vector<time::ParsedTimestamp>> parsed_ts_cols(col_count);

    for (size_t c = 0; c < col_count; ++c) {
        const AxonType t = schema.fields[c].type;
        bool has_nulls = false;
        bool fits_i32 = options.compact_int32;

        // DateTime inspection state
        bool has_any_ts = false;
        bool uniform_dt_kind = true;
        bool whole_seconds = true;
        uint8_t first_dt_kind = 1;

        if (t == AxonType::Timestamp) {
            parsed_ts_cols[c].resize(row_count);
        }

        for (size_t r = 0; r < row_count; ++r) {
            const auto& v = cells[r * col_count + c];
            if (std::holds_alternative<std::monostate>(v)) {
                has_nulls = true;
                continue;
            }
            if (t == AxonType::Integer && fits_i32) {
                if (const auto* iv = std::get_if<int64_t>(&v)) { // NOSONAR
                    if (*iv < std::numeric_limits<int32_t>::min() || *iv > std::numeric_limits<int32_t>::max()) {
                        fits_i32 = false;
                    }
                }
            } else if (t == AxonType::Timestamp) {
                time::ParsedTimestamp ts;
                ts.ticks = time::UNIX_EPOCH_TICKS;
                ts.kind = 1;
                if (const auto* sv = std::get_if<std::string>(&v)) { // NOSONAR
                    (void)time::try_parse_timestamp(*sv, std::nullopt, ts);
                } else if (const auto* iv = std::get_if<int64_t>(&v)) {
                    ts.ticks = *iv;
                    ts.kind = 1;
                }
                parsed_ts_cols[c][r] = ts;
                if (!has_any_ts) { // NOSONAR
                    first_dt_kind = ts.kind;
                    has_any_ts = true;
                } else if (ts.kind != first_dt_kind) {
                    uniform_dt_kind = false;
                }
                if ((ts.ticks % time::TICKS_PER_SECOND) != 0) { // NOSONAR
                    whole_seconds = false;
                }
            }
        }

        uint8_t cflags = has_nulls ? COL_FLAG_HAS_NULLS : 0u;
        BinaryTypeKind kind = BinaryTypeKind::String;
        switch (t) {
            case AxonType::String:
                kind = BinaryTypeKind::String;
                break;
            case AxonType::Integer:
                kind = fits_i32 ? BinaryTypeKind::Int32 : BinaryTypeKind::Int64;
                if (options.delta_encode_integers) {
                    cflags |= COL_FLAG_DELTA_ENCODED; // NOSONAR
                }
                break;
            case AxonType::Float:
                kind = BinaryTypeKind::Double;
                break;
            case AxonType::Decimal:
                kind = BinaryTypeKind::Decimal;
                break;
            case AxonType::Boolean:
                kind = BinaryTypeKind::Boolean;
                break;
            case AxonType::Timestamp:
                kind = BinaryTypeKind::DateTime;
                if (options.delta_encode_timestamps) {
                    cflags |= COL_FLAG_DELTA_ENCODED; // NOSONAR
                    if (has_any_ts && uniform_dt_kind) { // NOSONAR
                        cflags |= COL_FLAG_UNIFORM_DT_KIND; // NOSONAR
                        cflags |= static_cast<uint8_t>((first_dt_kind & 0x03u) << COL_FLAG_DT_KIND_SHIFT); // NOSONAR
                        if (whole_seconds) {
                            cflags |= COL_FLAG_WHOLE_SECOND_TICKS; // NOSONAR
                        }
                    }
                }
                break;
        }
        col_meta[c] = BinaryColumnMeta{kind, cflags};
    }

    std::vector<uint8_t> out;
    out.reserve(64 + row_count * (col_count * 8 + 2));
    BinaryWriter w(out);

    // Frame header: version = 0x03, flags = 0x00 (uncompressed, no row-level null mask)
    w.write_u8(BINARY_VERSION_V3);
    w.write_u8(0x00);

    // Schema header
    w.write_utf8_str(schema.name);
    w.write_var_u32(static_cast<uint32_t>(col_count));
    for (size_t c = 0; c < col_count; ++c) {
        w.write_utf8_str(schema.fields[c].name);
        w.write_u8(static_cast<uint8_t>(col_meta[c].kind)); // NOSONAR
        w.write_u8(col_meta[c].flags);
    }

    // Row count
    w.write_var_u32(static_cast<uint32_t>(row_count));

    // Column payloads
    for (size_t c = 0; c < col_count; ++c) {
        const BinaryTypeKind kind = col_meta[c].kind;
        const uint8_t cflags = col_meta[c].flags;
        const bool has_nulls = (cflags & COL_FLAG_HAS_NULLS) != 0u; // NOSONAR
        const bool is_delta = (cflags & COL_FLAG_DELTA_ENCODED) != 0u; // NOSONAR

        size_t present_count = row_count;
        if (has_nulls) {
            const size_t mask_off = w.reserve_zeroed(bitmask_byte_len(row_count));
            present_count = 0;
            for (size_t r = 0; r < row_count; ++r) {
                if (std::holds_alternative<std::monostate>(cells[r * col_count + c])) { // NOSONAR
                    set_bit(w.ptr_at(mask_off), r);
                } else {
                    ++present_count;
                }
            }
        }

        switch (kind) {
            case BinaryTypeKind::String: {
                for (size_t r = 0; r < row_count; ++r) {
                    const auto& v = cells[r * col_count + c];
                    if (std::holds_alternative<std::monostate>(v)) { // NOSONAR
                        continue;
                    }
                    if (const auto* sv = std::get_if<std::string>(&v)) { // NOSONAR
                        w.write_utf8_str(*sv);
                    } else {
                        w.write_utf8_str("");
                    }
                }
                break;
            }
            case BinaryTypeKind::Int32: {
                int64_t prev = 0;
                for (size_t r = 0; r < row_count; ++r) {
                    const auto& v = cells[r * col_count + c];
                    if (std::holds_alternative<std::monostate>(v)) { // NOSONAR
                        continue;
                    }
                    int64_t cur = 0;
                    if (const auto* iv = std::get_if<int64_t>(&v)) { // NOSONAR
                        cur = static_cast<int32_t>(*iv);
                    } else if (const auto* dv = std::get_if<double>(&v)) {
                        cur = static_cast<int32_t>(*dv);
                    }
                    if (is_delta) { // NOSONAR
                        w.write_zigzag_i64(cur - prev);
                        prev = cur;
                    } else {
                        w.write_i32_le(static_cast<int32_t>(cur));
                    }
                }
                break;
            }
            case BinaryTypeKind::Int64: {
                int64_t prev = 0;
                for (size_t r = 0; r < row_count; ++r) {
                    const auto& v = cells[r * col_count + c];
                    if (std::holds_alternative<std::monostate>(v)) { // NOSONAR
                        continue;
                    }
                    int64_t cur = 0;
                    if (const auto* iv = std::get_if<int64_t>(&v)) { // NOSONAR
                        cur = *iv;
                    } else if (const auto* dv = std::get_if<double>(&v)) {
                        cur = static_cast<int64_t>(*dv);
                    }
                    if (is_delta) { // NOSONAR
                        const auto diff = static_cast<int64_t>(
                            static_cast<uint64_t>(cur) - static_cast<uint64_t>(prev)
                        );
                        w.write_zigzag_i64(diff);
                        prev = cur;
                    } else {
                        w.write_i64_le(cur);
                    }
                }
                break;
            }
            case BinaryTypeKind::Double: {
                for (size_t r = 0; r < row_count; ++r) {
                    const auto& v = cells[r * col_count + c];
                    if (std::holds_alternative<std::monostate>(v)) { // NOSONAR
                        continue;
                    }
                    double d = 0.0;
                    if (const auto* dv = std::get_if<double>(&v)) { // NOSONAR
                        d = *dv;
                    } else if (const auto* iv = std::get_if<int64_t>(&v)) {
                        d = static_cast<double>(*iv);
                    }
                    w.write_f64_le(d);
                }
                break;
            }
            case BinaryTypeKind::Decimal: {
                for (size_t r = 0; r < row_count; ++r) {
                    const auto& v = cells[r * col_count + c];
                    if (std::holds_alternative<std::monostate>(v)) { // NOSONAR
                        continue;
                    }
                    double d = 0.0;
                    if (const auto* dv = std::get_if<double>(&v)) { // NOSONAR
                        d = *dv;
                    } else if (const auto* iv = std::get_if<int64_t>(&v)) {
                        d = static_cast<double>(*iv);
                    }
                    const auto bits = double_to_dotnet_decimal_bits(d);
                    w.write_i32_le(bits[0]);
                    w.write_i32_le(bits[1]);
                    w.write_i32_le(bits[2]);
                    w.write_i32_le(bits[3]);
                }
                break;
            }
            case BinaryTypeKind::Boolean: {
                const size_t bits_off = w.reserve_zeroed(bitmask_byte_len(present_count));
                size_t p_idx = 0;
                for (size_t r = 0; r < row_count; ++r) {
                    const auto& v = cells[r * col_count + c];
                    if (std::holds_alternative<std::monostate>(v)) { // NOSONAR
                        continue;
                    }
                    bool b = false;
                    if (const auto* bv = std::get_if<bool>(&v)) { // NOSONAR
                        b = *bv;
                    } else if (const auto* iv = std::get_if<int64_t>(&v)) {
                        b = (*iv != 0);
                    }
                    if (b) { // NOSONAR
                        set_bit(w.ptr_at(bits_off), p_idx);
                    }
                    ++p_idx;
                }
                break;
            }
            case BinaryTypeKind::DateTime: {
                const bool uniform = (cflags & COL_FLAG_UNIFORM_DT_KIND) != 0u; // NOSONAR
                const bool whole_sec = (cflags & COL_FLAG_WHOLE_SECOND_TICKS) != 0u; // NOSONAR
                int64_t prev = 0;
                for (size_t r = 0; r < row_count; ++r) {
                    if (std::holds_alternative<std::monostate>(cells[r * col_count + c])) { // NOSONAR
                        continue;
                    }
                    const auto ts = parsed_ts_cols[c][r];
                    if (is_delta) { // NOSONAR
                        int64_t cur = 0;
                        if (uniform) {
                            cur = whole_sec ? (ts.ticks / time::TICKS_PER_SECOND) : ts.ticks;
                        } else {
                            cur = to_dotnet_binary(ts);
                        }
                        const auto diff = static_cast<int64_t>(
                            static_cast<uint64_t>(cur) - static_cast<uint64_t>(prev)
                        );
                        w.write_zigzag_i64(diff);
                        prev = cur;
                    } else {
                        w.write_i64_le(to_dotnet_binary(ts));
                    }
                }
                break;
            }
            default:
                break;
        }
    }

    return out;
}

std::string format_guid_bytes(std::span<const uint8_t> b) {
    static constexpr char HEX[] = "0123456789abcdef";
    // .NET Guid byte layout: Data1 (4 LE), Data2 (2 LE), Data3 (2 LE), Data4 (8 BE)
    static constexpr std::array<int, 16> ORDER = {3, 2, 1, 0, 5, 4, 7, 6, 8, 9, 10, 11, 12, 13, 14, 15};
    std::string s;
    s.reserve(36);
    for (int i = 0; i < 16; ++i) {
        if (i == 4 || i == 6 || i == 8 || i == 10) {
            s.push_back('-');
        }
        const uint8_t v = b[static_cast<size_t>(ORDER[static_cast<size_t>(i)])];
        s.push_back(HEX[(v >> 4u) & 0x0Fu]); // NOSONAR
        s.push_back(HEX[v & 0x0Fu]); // NOSONAR
    }
    return s;
}

double half_bits_to_double(uint16_t h) noexcept {
    const uint32_t sign = (static_cast<uint32_t>(h) & 0x8000u) << 16u;
    const uint32_t exp = (static_cast<uint32_t>(h) >> 10u) & 0x1Fu;
    const uint32_t mant = static_cast<uint32_t>(h) & 0x03FFu;
    uint32_t f32_bits = 0;
    if (exp == 0) {
        if (mant == 0) {
            f32_bits = sign;
        } else {
            // Subnormal
            float f = std::ldexp(static_cast<float>(mant), -24);
            return sign ? -static_cast<double>(f) : static_cast<double>(f);
        }
    } else if (exp == 31) {
        f32_bits = sign | 0x7F80'0000u | (mant << 13u);
    } else {
        f32_bits = sign | ((exp + 112u) << 23u) | (mant << 13u);
    }
    return static_cast<double>(std::bit_cast<float>(f32_bits));
}

} // namespace

// ============================================================================
// AxonBinarySerializer public API
// ============================================================================

std::vector<uint8_t> AxonBinarySerializer::encode(
    const Schema& schema,
    const std::vector<std::map<std::string, AxonValue>>& rows,
    const BinaryEncodeOptions& options
) {
    const FastDataBlock fb = FastDataBlock::from_rows(schema, rows);
    return encode_impl(schema, fb.row_count, fb.cells, options);
}

std::vector<uint8_t> AxonBinarySerializer::encode(
    const Schema& schema,
    const FastDataBlock& block,
    const BinaryEncodeOptions& options
) {
    return encode_impl(schema, block.row_count, block.cells, options);
}

FastDataBlock AxonBinarySerializer::decode_fast(std::span<const uint8_t> data) { // NOSONAR
    if (data.size() < 2) {
        throw AxonException("AXON binary v3 payload too short");
    }

    if (const uint8_t version = data[0]; version != BINARY_VERSION_V3) {
        throw AxonException(std::format("Unsupported AXON binary version: {}", version));
    }

    const uint8_t flags = data[1];
    if (const uint8_t comp_bits = flags & BINARY_FLAG_COMPRESSION_MASK; comp_bits != 0u) { // NOSONAR
        throw AxonException(std::format(
            "Compressed AXON binary v3 frames (algorithm={}) require external decompression",
            comp_bits
        ));
    }

    // Support NativeAOT UTF-8 AXON text frame (bit 3)
    if ((flags & BINARY_FLAG_AOT_AXON_FRAME) != 0u) { // NOSONAR
        const auto body = data.subspan(2);
        const std::string_view text(reinterpret_cast<const char*>(body.data()), body.size());
        auto parsed = AxonParser::parse_fast(text, false);
        if (parsed.data_blocks.empty()) {
            FastDataBlock empty;
            if (!parsed.schemas.empty()) {
                empty.schema = std::move(parsed.schemas[0]);
                empty.schema_name = empty.schema.name;
            }
            return empty;
        }
        return std::move(parsed.data_blocks[0]);
    }

    BinaryReader r(data.subspan(2));

    Schema schema;
    schema.name = r.read_utf8_string();
    const auto col_count = static_cast<size_t>(r.read_var_u32());

    struct ColHeader {
        std::string name;
        BinaryTypeKind kind = BinaryTypeKind::String;
        uint8_t flags = 0;
    };
    std::vector<ColHeader> cols;
    cols.reserve(col_count);
    schema.fields.reserve(col_count);

    for (size_t c = 0; c < col_count; ++c) {
        ColHeader ch;
        ch.name = r.read_utf8_string();
        const uint8_t raw_kind = r.read_u8();
        if (raw_kind < 1u || raw_kind > 21u) {
            throw AxonException(std::format("Unknown AXON binary column type kind: {}", raw_kind));
        }
        ch.kind = static_cast<BinaryTypeKind>(raw_kind);
        ch.flags = r.read_u8();

        FieldDefinition fd;
        fd.name = ch.name;
        fd.type = binary_kind_to_axon_type(ch.kind);
        fd.is_nullable = (ch.flags & COL_FLAG_HAS_NULLS) != 0u; // NOSONAR
        schema.fields.push_back(std::move(fd));
        cols.push_back(std::move(ch));
    }

    const auto row_count = static_cast<size_t>(r.read_var_u32());
    schema.expected_row_count = static_cast<int64_t>(row_count);

    const bool has_row_nulls = (flags & BINARY_FLAG_HAS_ROW_NULLS) != 0u; // NOSONAR
    std::span<const uint8_t> row_null_mask;
    size_t live_count = row_count;
    if (has_row_nulls) {
        row_null_mask = r.read_slice(bitmask_byte_len(row_count));
        live_count = count_present_bits(row_null_mask.data(), row_count);
    }

    FastDataBlock block;
    block.schema_name = schema.name;
    block.count = row_count;
    block.row_count = row_count;
    block.schema = std::move(schema);
    block.cells.resize(row_count * col_count);

    for (size_t c = 0; c < col_count; ++c) {
        const BinaryTypeKind kind = cols[c].kind;
        const uint8_t cflags = cols[c].flags;
        const bool has_nulls = (cflags & COL_FLAG_HAS_NULLS) != 0u; // NOSONAR
        const bool is_delta = (cflags & COL_FLAG_DELTA_ENCODED) != 0u; // NOSONAR

        std::span<const uint8_t> col_null_mask;
        size_t present_count = live_count;
        if (has_nulls) {
            col_null_mask = r.read_slice(bitmask_byte_len(live_count));
            present_count = count_present_bits(col_null_mask.data(), live_count);
        }

        if (kind == BinaryTypeKind::Boolean) {
            const auto bool_bits = r.read_slice(bitmask_byte_len(present_count));
            size_t live_idx = 0;
            size_t p_idx = 0;
            for (size_t row = 0; row < row_count; ++row) {
                if (has_row_nulls && get_bit(row_null_mask.data(), row)) { // NOSONAR
                    continue;
                }
                const bool is_null = has_nulls && get_bit(col_null_mask.data(), live_idx);
                ++live_idx;
                if (!is_null) { // NOSONAR
                    block.cells[row * col_count + c] = get_bit(bool_bits.data(), p_idx++);
                }
            }
            continue;
        }

        int64_t prev_delta = 0;
        size_t live_idx = 0;
        for (size_t row = 0; row < row_count; ++row) {
            if (has_row_nulls && get_bit(row_null_mask.data(), row)) {
                continue;
            }
            const bool is_null = has_nulls && get_bit(col_null_mask.data(), live_idx);
            ++live_idx;
            if (is_null) {
                continue;
            }

            AxonValue& dst = block.cells[row * col_count + c];
            using enum BinaryTypeKind;
            switch (kind) {
                case String:
                    dst = r.read_utf8_string();
                    break;
                case Int32:
                    if (is_delta) { // NOSONAR
                        prev_delta = static_cast<int64_t>(
                            static_cast<uint64_t>(prev_delta) + static_cast<uint64_t>(r.read_zigzag_i64())
                        );
                        dst = static_cast<int64_t>(static_cast<int32_t>(prev_delta));
                    } else {
                        dst = static_cast<int64_t>(r.read_i32_le());
                    }
                    break;
                case Int64:
                    if (is_delta) { // NOSONAR
                        prev_delta = static_cast<int64_t>(
                            static_cast<uint64_t>(prev_delta) + static_cast<uint64_t>(r.read_zigzag_i64())
                        );
                        dst = prev_delta;
                    } else {
                        dst = r.read_i64_le();
                    }
                    break;
                case Double:
                    dst = r.read_f64_le();
                    break;
                case Float:
                    dst = static_cast<double>(r.read_f32_le());
                    break;
                case Decimal:
                    dst = r.read_decimal_as_double();
                    break;
                case DateTime: {
                    time::ParsedTimestamp ts;
                    if (is_delta) { // NOSONAR
                        prev_delta = static_cast<int64_t>(
                            static_cast<uint64_t>(prev_delta) + static_cast<uint64_t>(r.read_zigzag_i64())
                        );
                        if ((cflags & COL_FLAG_UNIFORM_DT_KIND) != 0u) { // NOSONAR
                            ts.kind = static_cast<uint8_t>((cflags >> COL_FLAG_DT_KIND_SHIFT) & 0x03u); // NOSONAR
                            ts.ticks = (cflags & COL_FLAG_WHOLE_SECOND_TICKS) != 0u // NOSONAR
                                ? prev_delta * time::TICKS_PER_SECOND
                                : prev_delta;
                        } else {
                            ts = from_dotnet_binary(prev_delta);
                        }
                    } else {
                        ts = from_dotnet_binary(r.read_i64_le());
                    }
                    dst = time::format_iso8601(ts);
                    break;
                }
                case Int16:
                    dst = static_cast<int64_t>(r.read_i16_le());
                    break;
                case Byte:
                    dst = static_cast<int64_t>(r.read_u8());
                    break;
                case SByte:
                    dst = static_cast<int64_t>(static_cast<int8_t>(r.read_u8()));
                    break;
                case UInt32:
                    dst = static_cast<int64_t>(r.read_u32_le());
                    break;
                case UInt64:
                    dst = static_cast<int64_t>(r.read_u64_le());
                    break;
                case UInt16:
                    dst = static_cast<int64_t>(r.read_u16_le());
                    break;
                case Char: {
                    const uint16_t ch = r.read_u16_le();
                    dst = std::string(1, static_cast<char>(ch & 0xFFu));
                    break;
                }
                case Guid:
                    dst = format_guid_bytes(r.read_slice(16));
                    break;
                case DateTimeOffset: {
                    const int64_t ticks = r.read_i64_le();
                    const int64_t offset_ticks = r.read_i64_le();
                    time::ParsedTimestamp ts;
                    ts.ticks = ticks - offset_ticks;
                    ts.kind = 1;
                    dst = time::format_iso8601(ts);
                    break;
                }
                case DateOnly:
                    dst = static_cast<int64_t>(r.read_i32_le());
                    break;
                case TimeOnly:
                case TimeSpan:
                    dst = r.read_i64_le();
                    break;
                case Half:
                    dst = half_bits_to_double(r.read_u16_le());
                    break;
                case Boolean:
                    break;
            }
        }
    }

    return block;
}

BinaryDecodeResult AxonBinarySerializer::decode(std::span<const uint8_t> data) {
    FastDataBlock fb = decode_fast(data);
    BinaryDecodeResult res;
    res.schema = fb.schema;
    res.data_block = fb.to_data_block();
    return res;
}

} // namespace axon
