#include "axon_parser.hpp"

#include <algorithm>
#include <array>
#include <charconv>
#include <cmath>
#include <cstring>
#include <functional>
#include <limits>
#include <unordered_map>
#include <unordered_set>

namespace axon {

// ============================================================================
// Timestamp utilities (Howard Hinnant O(1) civil calendar, .NET 100ns ticks)
// ============================================================================

namespace time {

namespace {

constexpr int64_t DAYS_0001_TO_1970 = 719'162LL;

constexpr std::array<int, 13> DAYS_TO_MONTH_365 = {
    0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365
};
constexpr std::array<int, 13> DAYS_TO_MONTH_366 = {
    0, 31, 60, 91, 121, 152, 182, 213, 244, 274, 305, 335, 366
};

inline bool is_leap_year(int year) noexcept {
    return (year % 4 == 0) && (year % 100 != 0 || year % 400 == 0);
}

inline bool read_2_digits(std::string_view sv, size_t off, int& out) noexcept {
    if (off + 2 > sv.size()) {
        return false;
    }
    const unsigned d0 = static_cast<unsigned char>(sv[off]) - static_cast<unsigned>('0');
    const unsigned d1 = static_cast<unsigned char>(sv[off + 1]) - static_cast<unsigned>('0');
    if (d0 > 9u || d1 > 9u) {
        return false;
    }
    out = static_cast<int>(d0 * 10u + d1);
    return true;
}

inline bool read_4_digits(std::string_view sv, size_t off, int& out) noexcept {
    int hi = 0;
    int lo = 0;
    if (!read_2_digits(sv, off, hi) || !read_2_digits(sv, off + 2, lo)) {
        return false;
    }
    out = hi * 100 + lo;
    return true;
}

inline bool parse_i64_sv(std::string_view sv, int64_t& out) noexcept {
    if (sv.empty()) {
        return false;
    }
    if (sv.front() == '+') {
        sv.remove_prefix(1);
        if (sv.empty()) {
            return false;
        }
    }
    const char* begin = sv.data();
    const char* end = sv.data() + sv.size();
    auto [ptr, ec] = std::from_chars(begin, end, out);
    return ec == std::errc{} && ptr == end;
}

inline void write_2_digits(char* p, int v) noexcept {
    p[0] = static_cast<char>('0' + (v / 10));
    p[1] = static_cast<char>('0' + (v % 10));
}

inline void write_4_digits(char* p, int v) noexcept {
    write_2_digits(p, v / 100);
    write_2_digits(p + 2, v % 100);
}

inline bool parse_frac_ticks(std::string_view sv, size_t& pos, int64_t& extra_ticks) noexcept {
    extra_ticks = 0;
    if (pos >= sv.size() || sv[pos] != '.') {
        return true;
    }
    pos++;
    int64_t scale = 1'000'000LL;
    int count = 0;
    while (pos < sv.size() && count < 7) {
        const unsigned d = static_cast<unsigned char>(sv[pos]) - static_cast<unsigned>('0');
        if (d > 9u) {
            break;
        }
        extra_ticks += static_cast<int64_t>(d) * scale;
        scale /= 10;
        pos++;
        count++;
    }
    // Consume any extra sub-100ns digits if present (e.g. nanoseconds)
    while (pos < sv.size() && static_cast<unsigned>(static_cast<unsigned char>(sv[pos]) - '0') <= 9u) {
        pos++;
        count++;
    }
    return count > 0;
}

} // namespace

bool is_valid_ymd(int year, int month, int day) noexcept {
    if (year < 1 || year > 9999 || month < 1 || month > 12 || day < 1) {
        return false;
    }
    const auto& tbl = is_leap_year(year) ? DAYS_TO_MONTH_366 : DAYS_TO_MONTH_365;
    const int dim = tbl[static_cast<size_t>(month)] - tbl[static_cast<size_t>(month - 1)];
    return day <= dim;
}

int64_t days_from_civil_0001(int year, int month, int day) noexcept {
    const int y = year - 1;
    const auto& tbl = is_leap_year(year) ? DAYS_TO_MONTH_366 : DAYS_TO_MONTH_365;
    return static_cast<int64_t>(y) * 365 + (y / 4) - (y / 100) + (y / 400)
        + tbl[static_cast<size_t>(month - 1)] + (day - 1);
}

CivilDate civil_from_days_0001(int64_t days) noexcept {
    // Convert 0001-01-01 based days to 1970-01-01 based days and apply Howard Hinnant's algorithm.
    const int64_t z = (days - DAYS_0001_TO_1970) + 719'468LL;
    const int64_t era = (z >= 0 ? z : z - 146'096LL) / 146'097LL;
    const auto doe = static_cast<uint64_t>(z - era * 146'097LL);
    const uint64_t yoe = (doe - doe / 1460u + doe / 36524u - doe / 146096u) / 365u;
    int64_t y = static_cast<int64_t>(yoe) + era * 400LL;
    const uint64_t doy = doe - (365u * yoe + yoe / 4u - yoe / 100u);
    const uint64_t mp = (5u * doy + 2u) / 153u;
    const uint64_t d = doy - (153u * mp + 2u) / 5u + 1u;
    const uint64_t m = mp < 10u ? mp + 3u : mp - 9u;
    y += (m <= 2u) ? 1 : 0;
    return CivilDate{static_cast<int>(y), static_cast<int>(m), static_cast<int>(d)};
}

bool try_parse_base_date(std::string_view sv, int64_t& out_day_ticks) noexcept {
    int year = 0;
    int month = 0;
    int day = 0;
    if (sv.size() == 6) {
        int yy = 0;
        if (!read_2_digits(sv, 0, yy) || !read_2_digits(sv, 2, month) || !read_2_digits(sv, 4, day)) {
            return false;
        }
        year = 2000 + yy;
    } else if (sv.size() == 8) {
        if (!read_4_digits(sv, 0, year) || !read_2_digits(sv, 4, month) || !read_2_digits(sv, 6, day)) {
            return false;
        }
    } else {
        return false;
    }
    if (!is_valid_ymd(year, month, day)) {
        return false;
    }
    out_day_ticks = days_from_civil_0001(year, month, day) * TICKS_PER_DAY;
    return true;
}

bool try_parse_iso8601(std::string_view sv, ParsedTimestamp& out) noexcept { // NOSONAR
    if (sv.size() < 19 || sv.size() > 35) {
        return false;
    }
    if (sv[4] != '-' || sv[7] != '-' || (sv[10] != 'T' && sv[10] != 't' && sv[10] != ' ')
        || sv[13] != ':' || sv[16] != ':') {
        return false;
    }
    int year = 0;
    int month = 0;
    int day = 0;
    int hour = 0;
    int minute = 0;
    int second = 0;
    if (!read_4_digits(sv, 0, year) || !read_2_digits(sv, 5, month) || !read_2_digits(sv, 8, day)
        || !read_2_digits(sv, 11, hour) || !read_2_digits(sv, 14, minute) || !read_2_digits(sv, 17, second)) {
        return false;
    }
    if (!is_valid_ymd(year, month, day) || hour >= 24 || minute >= 60 || second >= 60) {
        return false;
    }
    size_t pos = 19;
    int64_t extra_ticks = 0;
    if (!parse_frac_ticks(sv, pos, extra_ticks)) {
        return false;
    }
    uint8_t kind = 0;
    int64_t tz_offset_ticks = 0;
    if (pos < sv.size()) {
        const char tail = sv[pos];
        if ((tail == 'Z' || tail == 'z') && pos + 1 == sv.size()) {
            kind = 1;
        } else if ((tail == '+' || tail == '-') && pos + 6 == sv.size() && sv[pos + 3] == ':') {
            int tz_h = 0;
            int tz_m = 0;
            if (!read_2_digits(sv, pos + 1, tz_h) || !read_2_digits(sv, pos + 4, tz_m)
                || tz_h > 23 || tz_m > 59) {
                return false;
            }
            const int64_t off_sec = static_cast<int64_t>(tz_h) * 3600 + static_cast<int64_t>(tz_m) * 60;
            tz_offset_ticks = (tail == '+' ? -off_sec : off_sec) * TICKS_PER_SECOND;
            kind = 1;
        } else {
            return false;
        }
    }
    const int64_t day_ticks = days_from_civil_0001(year, month, day) * TICKS_PER_DAY;
    const int64_t time_ticks = (static_cast<int64_t>(hour) * 3600 + static_cast<int64_t>(minute) * 60 + second)
        * TICKS_PER_SECOND;
    out.ticks = day_ticks + time_ticks + extra_ticks + tz_offset_ticks;
    out.kind = kind;
    return true;
}

bool try_parse_timestamp(std::string_view sv, std::optional<int64_t> base_date_ticks, ParsedTimestamp& out) noexcept { // NOSONAR
    if (sv.empty()) {
        return false;
    }

    // 1. Full ISO-8601
    if (sv.size() >= 19 && sv[4] == '-' && sv[7] == '-') {
        return try_parse_iso8601(sv, out);
    }

    // 2. Relative / compact formats when base_date_ticks is present
    if (base_date_ticks.has_value()) {
        const int64_t base = *base_date_ticks;

        // 2a. HH:mm:ss[.fff...] relative to base date
        if (sv.size() >= 8 && sv[2] == ':' && sv[5] == ':') {
            int hh = 0;
            int mm = 0;
            int ss = 0;
            if (read_2_digits(sv, 0, hh) && read_2_digits(sv, 3, mm) && read_2_digits(sv, 6, ss)
                && hh < 24 && mm < 60 && ss < 60) {
                size_t pos = 8;
                int64_t extra_ticks = 0;
                if (parse_frac_ticks(sv, pos, extra_ticks) // NOSONAR
                    && (pos == sv.size() || (pos + 1 == sv.size() && (sv[pos] == 'Z' || sv[pos] == 'z')))) {
                    const int64_t tod = (static_cast<int64_t>(hh) * 3600 + static_cast<int64_t>(mm) * 60 + ss)
                        * TICKS_PER_SECOND;
                    out.ticks = base + tod + extra_ticks;
                    out.kind = 1;
                    return true;
                }
            }
        }

        // 2b. days+seconds (e.g. "0+3600", "5+43200")
        if (const size_t plus_pos = sv.find('+'); plus_pos != std::string_view::npos && plus_pos > 0) {
            int64_t day_part = 0;
            int64_t sec_part = 0;
            if (parse_i64_sv(sv.substr(0, plus_pos), day_part)
                && parse_i64_sv(sv.substr(plus_pos + 1), sec_part)) {
                out.ticks = base + day_part * TICKS_PER_DAY + sec_part * TICKS_PER_SECOND;
                out.kind = 1;
                return true;
            }
        }

        // 2c. 12-digit compact yyMMddHHmmss
        if (sv.size() == 12) {
            int yy = 0;
            int mo = 0;
            int dd = 0;
            int hh = 0;
            int mi = 0;
            int ss = 0;
            if (read_2_digits(sv, 0, yy) && read_2_digits(sv, 2, mo) && read_2_digits(sv, 4, dd)
                && read_2_digits(sv, 6, hh) && read_2_digits(sv, 8, mi) && read_2_digits(sv, 10, ss)
                && is_valid_ymd(2000 + yy, mo, dd) && hh < 24 && mi < 60 && ss < 60) {
                const int64_t dticks = days_from_civil_0001(2000 + yy, mo, dd) * TICKS_PER_DAY;
                const int64_t tticks = (static_cast<int64_t>(hh) * 3600 + static_cast<int64_t>(mi) * 60 + ss)
                    * TICKS_PER_SECOND;
                out.ticks = dticks + tticks;
                out.kind = 1;
                return true;
            }
        }

        // 2d. 6-digit compact yyMMdd OR integer day offset relative to base_date
        int64_t days = 0;
        if (parse_i64_sv(sv, days)) {
            if (sv.size() == 6 && sv[0] != '-' && sv[0] != '+') {
                int64_t compact_day_ticks = 0;
                if (try_parse_base_date(sv, compact_day_ticks)) { // NOSONAR
                    out.ticks = compact_day_ticks;
                    out.kind = 1;
                    return true;
                }
            }
            out.ticks = base + days * TICKS_PER_DAY;
            out.kind = 1;
            return true;
        }
    }

    // 3. Date-only ISO yyyy-MM-dd
    if (sv.size() == 10 && sv[4] == '-' && sv[7] == '-') {
        int year = 0;
        int month = 0;
        int day = 0;
        if (read_4_digits(sv, 0, year) && read_2_digits(sv, 5, month) && read_2_digits(sv, 8, day)
            && is_valid_ymd(year, month, day)) {
            out.ticks = days_from_civil_0001(year, month, day) * TICKS_PER_DAY;
            out.kind = 1;
            return true;
        }
    }

    return false;
}

size_t format_iso8601_into(ParsedTimestamp ts, char* buf) noexcept {
    int64_t days = ts.ticks / TICKS_PER_DAY;
    int64_t rem = ts.ticks % TICKS_PER_DAY;
    if (rem < 0) {
        rem += TICKS_PER_DAY;
        days -= 1;
    }

    const CivilDate cd = civil_from_days_0001(days);
    const int64_t total_sec = rem / TICKS_PER_SECOND;
    const int64_t frac = rem % TICKS_PER_SECOND;
    const auto hour = static_cast<int>(total_sec / 3600);
    const auto minute = static_cast<int>((total_sec % 3600) / 60);
    const auto second = static_cast<int>(total_sec % 60);

    write_4_digits(buf, cd.year);
    buf[4] = '-';
    write_2_digits(buf + 5, cd.month);
    buf[7] = '-';
    write_2_digits(buf + 8, cd.day);
    buf[10] = 'T';
    write_2_digits(buf + 11, hour);
    buf[13] = ':';
    write_2_digits(buf + 14, minute);
    buf[16] = ':';
    write_2_digits(buf + 17, second);

    size_t pos = 19;
    if (frac != 0) {
        buf[pos++] = '.';
        std::array<char, 7> fbuf{};
        int64_t f = frac;
        for (int i = 6; i >= 0; --i) {
            fbuf[static_cast<size_t>(i)] = static_cast<char>('0' + (f % 10));
            f /= 10;
        }
        int flen = 7;
        while (flen > 1 && fbuf[static_cast<size_t>(flen - 1)] == '0') {
            --flen;
        }
        std::memcpy(buf + pos, fbuf.data(), static_cast<size_t>(flen));
        pos += static_cast<size_t>(flen);
    }

    if (ts.kind == 1) {
        buf[pos++] = 'Z';
    }
    return pos;
}

std::string format_iso8601(ParsedTimestamp ts) {
    std::array<char, 32> buf{};
    const size_t n = format_iso8601_into(ts, buf.data());
    return std::string(buf.data(), n);
}

} // namespace time

// ============================================================================
// FastDataBlock conversions
// ============================================================================

DataBlock FastDataBlock::to_data_block() const {
    DataBlock db;
    db.schema_name = schema_name;
    db.count = count;
    db.schema = schema;
    const size_t cols = schema.fields.size();
    db.rows.reserve(row_count);
    for (size_t r = 0; r < row_count; ++r) {
        std::map<std::string, AxonValue> row; // NOSONAR
        const size_t base = r * cols;
        for (size_t c = 0; c < cols; ++c) {
            row.try_emplace(schema.fields[c].name, cells[base + c]);
        }
        db.rows.push_back(std::move(row));
    }
    return db;
}

FastDataBlock FastDataBlock::from_rows(
    const Schema& schema,
    const std::vector<std::map<std::string, AxonValue>>& rows
) {
    FastDataBlock fb;
    fb.schema_name = schema.name;
    fb.count = rows.size();
    fb.row_count = rows.size();
    fb.schema = schema;
    const size_t cols = schema.fields.size();
    fb.cells.resize(rows.size() * cols);
    for (size_t r = 0; r < rows.size(); ++r) {
        const auto& row = rows[r];
        const size_t base = r * cols;
        for (size_t c = 0; c < cols; ++c) {
            auto it = row.find(schema.fields[c].name);
            if (it != row.end()) {
                fb.cells[base + c] = it->second;
            } else {
                fb.cells[base + c] = std::monostate{};
            }
        }
    }
    return fb;
}

// ============================================================================
// Internal parsing & serialization helpers
// ============================================================================

namespace {

struct TransparentStringHash {
    using is_transparent = void;
    size_t operator()(std::string_view sv) const noexcept {
        return std::hash<std::string_view>{}(sv);
    }
};

using StringSet = std::unordered_set<std::string, TransparentStringHash, std::equal_to<>>;
using SchemaMap = std::unordered_map<std::string, Schema, TransparentStringHash, std::equal_to<>>;

inline bool is_ascii_space(char c) noexcept {
    return c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '\v' || c == '\f';
}

inline std::string_view trim_sv(std::string_view sv) noexcept {
    size_t start = 0;
    while (start < sv.size() && is_ascii_space(sv[start])) {
        ++start;
    }
    size_t end = sv.size();
    while (end > start && is_ascii_space(sv[end - 1])) {
        --end;
    }
    return sv.substr(start, end - start);
}

inline bool is_blank_row(std::string_view line, char delimiter) noexcept {
    if (line.empty()) {
        return true;
    }
    return std::ranges::none_of(line, [delimiter](char c) noexcept {
        return c == delimiter || !is_ascii_space(c);
    });
}

inline bool read_next_raw_line(std::string_view input, size_t& pos, std::string_view& out) noexcept {
    if (pos >= input.size()) {
        return false;
    }
    const size_t start = pos;
    const char* base = input.data();
    const size_t n = input.size();
    while (pos < n && base[pos] != '\n' && base[pos] != '\r') {
        ++pos;
    }
    out = input.substr(start, pos - start);
    if (pos < n) {
        if (base[pos] == '\r' && pos + 1 < n && base[pos + 1] == '\n') {
            pos += 2;
        } else {
            pos += 1;
        }
    }
    return true;
}

inline bool is_block_end(std::string_view raw_line, bool is_legacy) noexcept {
    if (is_legacy) {
        return trim_sv(raw_line) == "@end";
    }
    if (raw_line.empty()) {
        return false;
    }
    const auto t = trim_sv(raw_line);
    return t.size() == 1 && t[0] == '~';
}

inline char unescape_char(char c) noexcept {
    switch (c) {
        case 'n': return '\n';
        case 'r': return '\r';
        case 't': return '\t';
        case '\\': return '\\';
        case '"': return '"';
        default: return c;
    }
}

inline bool parse_int64_fast(std::string_view sv, int64_t& out) noexcept {
    if (sv.empty()) {
        return false;
    }
    if (sv.front() == '+') {
        sv.remove_prefix(1);
        if (sv.empty()) {
            return false;
        }
    }
    const char* begin = sv.data();
    const char* end = sv.data() + sv.size();
    auto [ptr, ec] = std::from_chars(begin, end, out);
    return ec == std::errc{} && ptr == end;
}

inline bool parse_double_fast(std::string_view sv, double& out) noexcept {
    if (sv.empty()) {
        return false;
    }
    if (sv.front() == '+') {
        sv.remove_prefix(1);
        if (sv.empty()) {
            return false;
        }
    }
    const char* begin = sv.data();
    const char* end = sv.data() + sv.size();
    auto [ptr, ec] = std::from_chars(begin, end, out);
    if (ec == std::errc{} && ptr == end) {
        return true;
    }
    // Fallback for leading-dot compact forms like ".5" or "-.5" if a platform's from_chars rejects them.
    if (sv.size() < 60 && ((sv[0] == '.') || (sv.size() >= 2 && sv[0] == '-' && sv[1] == '.'))) {
        std::array<char, 64> buf{};
        size_t len = 0;
        if (sv[0] == '-') {
            buf[len++] = '-';
            buf[len++] = '0';
            std::memcpy(buf.data() + len, sv.data() + 1, sv.size() - 1);
            len += sv.size() - 1;
        } else {
            buf[len++] = '0';
            std::memcpy(buf.data() + len, sv.data(), sv.size());
            len += sv.size();
        }
        auto [p2, ec2] = std::from_chars(buf.data(), buf.data() + len, out);
        return ec2 == std::errc{} && p2 == buf.data() + len;
    }
    return false;
}

inline bool parse_bool_fast(std::string_view sv, bool strict, bool& out) noexcept {
    if (sv.size() == 1) {
        switch (sv[0]) {
            case '1':
            case '+':
            case 't':
            case 'T':
                out = true;
                return true;
            case '0':
            case '-':
            case 'f':
            case 'F':
                out = false;
                return true;
            default:
                out = false;
                return !strict;
        }
    }
    if (!strict) {
        if (sv.size() == 4
            && (sv[0] == 't' || sv[0] == 'T')
            && (sv[1] == 'r' || sv[1] == 'R')
            && (sv[2] == 'u' || sv[2] == 'U')
            && (sv[3] == 'e' || sv[3] == 'E')) {
            out = true;
            return true;
        }
        if (sv.size() == 5
            && (sv[0] == 'f' || sv[0] == 'F')
            && (sv[1] == 'a' || sv[1] == 'A')
            && (sv[2] == 'l' || sv[2] == 'L')
            && (sv[3] == 's' || sv[3] == 'S')
            && (sv[4] == 'e' || sv[4] == 'E')) {
            out = false;
            return true;
        }
        out = !sv.empty() && (sv[0] == '1' || sv[0] == '+');
        return true;
    }
    out = false;
    return false;
}

inline AxonType parse_type_code(char c) {
    using enum AxonType;
    switch (c) {
        case 'S': case 's': return String;
        case 'I': case 'i': return Integer;
        case 'F': case 'f': return Float;
        case 'D': case 'd': return Decimal;
        case 'B': case 'b': return Boolean;
        case 'T': case 't': return Timestamp;
        default:
            throw AxonException(std::string("Unknown AXON type code: ") + c);
    }
}

inline char get_type_code(AxonType t) noexcept {
    using enum AxonType;
    switch (t) {
        case String:    return 'S';
        case Integer:   return 'I';
        case Float:     return 'F';
        case Decimal:   return 'D';
        case Boolean:   return 'B';
        case Timestamp: return 'T';
    }
    return 'S';
}

inline void append_int64(std::string& out, int64_t val) {
    std::array<char, 32> buf{};
    auto [ptr, ec] = std::to_chars(buf.data(), buf.data() + buf.size(), val);
    if (ec == std::errc{}) {
        out.append(buf.data(), static_cast<size_t>(ptr - buf.data()));
    }
}

inline void append_double(std::string& out, double val) {
    std::array<char, 64> buf{};
    auto [ptr, ec] = std::to_chars(buf.data(), buf.data() + buf.size(), val);
    if (ec == std::errc{}) {
        out.append(buf.data(), static_cast<size_t>(ptr - buf.data()));
    }
}

inline int count_i64_digits(int64_t v) noexcept {
    if (v == 0) {
        return 1;
    }
    int count = v < 0 ? 1 : 0;
    uint64_t u = v < 0 ? static_cast<uint64_t>(-(v + 1)) + 1ULL : static_cast<uint64_t>(v);
    while (u > 0) {
        u /= 10;
        ++count;
    }
    return count;
}

inline bool try_checked_sub(int64_t a, int64_t b, int64_t& res) noexcept {
    if ((b > 0 && a < std::numeric_limits<int64_t>::min() + b)
        || (b < 0 && a > std::numeric_limits<int64_t>::max() + b)) {
        res = 0;
        return false;
    }
    res = a - b;
    return true;
}

inline int64_t checked_add_delta(int64_t prev, int64_t delta, const std::string& field_name, bool strict) {
    if ((delta > 0 && prev > std::numeric_limits<int64_t>::max() - delta)
        || (delta < 0 && prev < std::numeric_limits<int64_t>::min() - delta)) {
        if (strict) {
            throw AxonException("Integer delta overflow in field '" + field_name + "'");
        }
        return static_cast<int64_t>(static_cast<uint64_t>(prev) + static_cast<uint64_t>(delta));
    }
    return prev + delta;
}

// ----------------------------------------------------------------------------
// Zero-copy fast-path RowReader
// ----------------------------------------------------------------------------

class RowReader {
public:
    RowReader(std::string_view line, char delimiter, std::string& scratch) noexcept
        : line_(line)
        , delimiter_(delimiter)
        , scratch_(scratch)
        , finished_(line.empty()) {}

    bool next(std::string_view& out, bool& was_quoted_or_escaped, bool strict) {
        if (finished_) {
            out = {};
            was_quoted_or_escaped = false;
            return false;
        }
        const size_t n = line_.size();
        if (pos_ >= n) {
            finished_ = true;
            out = {};
            was_quoted_or_escaped = false;
            return true;
        }

        const char* p = line_.data();
        const size_t start = pos_;

        // Fast path: scan unquoted, unescaped field directly into string_view.
        size_t i = start;
        while (i < n) {
            const char c = p[i];
            if (c == delimiter_) {
                out = line_.substr(start, i - start);
                was_quoted_or_escaped = false;
                pos_ = i + 1;
                return true;
            }
            if (c == '"' || c == '\\') {
                return read_slow(start, out, was_quoted_or_escaped, strict);
            }
            ++i;
        }

        out = line_.substr(start, n - start);
        was_quoted_or_escaped = false;
        pos_ = n;
        finished_ = true;
        return true;
    }

    [[nodiscard]] bool is_at_end() const noexcept {
        return finished_;
    }

private:
    bool read_slow(size_t start, std::string_view& out, bool& was_quoted_or_escaped, bool strict) { // NOSONAR
        scratch_.clear();
        was_quoted_or_escaped = true;
        const size_t n = line_.size();
        const char* p = line_.data();
        size_t i = start;

        if (p[i] == '"') {
            ++i;
            bool closed = false;
            while (i < n) {
                const char c = p[i++];
                if (c == '\\') {
                    if (i < n) { // NOSONAR
                        scratch_.push_back(unescape_char(p[i++]));
                    } else if (strict) {
                        throw AxonException("Trailing escape in quoted AXON field");
                    }
                } else if (c == '"') {
                    closed = true;
                    break;
                } else {
                    scratch_.push_back(c);
                }
            }
            if (strict && !closed) {
                throw AxonException("Unterminated quoted AXON field");
            }
            // Advance to next delimiter or end of line
            while (i < n && p[i] != delimiter_) {
                if (strict && !is_ascii_space(p[i])) {
                    throw AxonException("Unexpected trailing characters after quoted AXON field");
                }
                ++i;
            }
            if (i < n && p[i] == delimiter_) {
                pos_ = i + 1;
            } else {
                pos_ = n;
                finished_ = true;
            }
            out = scratch_;
            return true;
        }

        // Unquoted field containing backslash escapes or embedded quotes
        bool in_quotes = false;
        while (i < n) {
            const char c = p[i++];
            if (c == '\\') {
                if (i < n) {
                    scratch_.push_back(unescape_char(p[i++]));
                } else if (strict) {
                    throw AxonException("Trailing escape in AXON field");
                }
            } else if (c == '"') {
                in_quotes = !in_quotes;
            } else if (c == delimiter_ && !in_quotes) {
                pos_ = i;
                out = scratch_;
                return true;
            } else {
                scratch_.push_back(c);
            }
        }

        pos_ = n;
        finished_ = true;
        out = scratch_;
        return true;
    }

    std::string_view line_;
    char delimiter_;
    std::string& scratch_;
    size_t pos_ = 0;
    bool finished_;
};

// ----------------------------------------------------------------------------
// Header parsing helpers
// ----------------------------------------------------------------------------

bool is_supported_delimiter(char c) noexcept {
    return c == '|' || c == ',' || c == '\t' || c == ';';
}

bool ends_with_v2_token(std::string_view sv) noexcept {
    if (sv.size() < 2) {
        return false;
    }
    const char a = sv[sv.size() - 2];
    if (const char b = sv[sv.size() - 1]; (a != 'v' && a != 'V') || b != '2') {
        return false;
    }
    if (sv.size() == 2) {
        return true;
    }
    const char prev = sv[sv.size() - 3];
    return prev == ',' || prev == '|' || prev == '\t' || prev == ';';
}

void parse_bracket_metadata( // NOSONAR
    std::string_view bracket_sv,
    std::string_view full_header,
    bool strict,
    int64_t& expected_count,
    char& delimiter,
    std::optional<int64_t>& base_date_ticks,
    std::string& base_date_str,
    int& version
) {
    expected_count = -1;
    delimiter = '|';
    base_date_ticks = std::nullopt;
    base_date_str.clear();
    version = 1;

    if (bracket_sv.empty()) {
        return;
    }

    std::string_view work = bracket_sv;

    // 1. Extract @yyMMdd or @yyyyMMdd suffix
    if (const size_t at_pos = work.find('@'); at_pos != std::string_view::npos) {
        const std::string_view date_sv = work.substr(at_pos + 1);
        if (int64_t dt_ticks = 0; time::try_parse_base_date(date_sv, dt_ticks)) {
            base_date_ticks = dt_ticks;
            base_date_str.assign(date_sv);
        } else if (strict) {
            throw AxonException("Invalid base date in AXON header: " + std::string(full_header));
        }
        work = work.substr(0, at_pos);
    }

    // 2. Extract optional v2 tag (with optional trailing delimiter after v2)
    char trailing_delim = '\0';
    if (work.size() >= 3 && is_supported_delimiter(work.back())) {
        const auto before_delim = work.substr(0, work.size() - 1);
        if (ends_with_v2_token(before_delim)) {
            trailing_delim = work.back();
            work = before_delim;
        }
    }
    if (ends_with_v2_token(work)) {
        version = 2;
        if (trailing_delim != '\0') {
            delimiter = trailing_delim;
        }
        work.remove_suffix(2);
    }

    // 3. Extract optional delimiter (supports literal char OR two-char "\t" escape, plus "[N,delim]")
    if (work.size() >= 2 && work[work.size() - 2] == '\\' && work[work.size() - 1] == 't') {
        delimiter = '\t';
        work.remove_suffix(2);
        if (!work.empty() && work.back() == ',') {
            work.remove_suffix(1);
        }
    } else if (!work.empty() && is_supported_delimiter(work.back())) {
        const char d = work.back();
        // If we had "[N;v2]" where ';' was solely a v2 separator vs "[N,;]" / "[N;]"
        // Prompt explicitly lists ';' as a delimiter, so treat ';' as delimiter unless trailing_delim already set.
        if (trailing_delim == '\0') {
            delimiter = d;
        }
        work.remove_suffix(1);
        // Handle "[N,delim]" where comma separates count and explicit delimiter (e.g. "[10,|]", "[10,;]", "[10,,]")
        if (!work.empty() && work.back() == ',') {
            work.remove_suffix(1);
        }
    }

    // 4. Parse row count
    work = trim_sv(work);
    if (!work.empty()) {
        int64_t cnt = -1;
        if (parse_int64_fast(work, cnt) && cnt >= 0) {
            expected_count = cnt;
        } else if (strict) {
            throw AxonException("Invalid row count in AXON header: " + std::string(full_header));
        }
    }
}

size_t find_matching_header_close(std::string_view sv, size_t open_idx, char close_char) noexcept {
    bool in_quotes = false;
    int bracket_depth = 0;
    size_t i = open_idx + 1;
    while (i < sv.size()) {
        const char c = sv[i];
        if (in_quotes) {
            if (c == '\\') {
                i += 2;
                continue;
            }
            if (c == '"') {
                in_quotes = false;
            }
            ++i;
            continue;
        }
        if (c == '"') {
            in_quotes = true;
        } else if (c == '[') {
            ++bracket_depth;
        } else if (c == ']' && bracket_depth > 0) {
            --bracket_depth;
        } else if (c == close_char && bracket_depth == 0) {
            return i;
        }
        ++i;
    }
    return std::string_view::npos;
}

std::string unescape_header_token(std::string_view sv, bool strict) {
    if (sv.size() >= 2 && sv.front() == '"' && sv.back() == '"') {
        std::string res;
        res.reserve(sv.size() - 2);
        size_t i = 1;
        while (i + 1 < sv.size()) {
            const char c = sv[i++];
            if (c == '\\') {
                if (i < sv.size() - 1) { // NOSONAR
                    res.push_back(unescape_char(sv[i++]));
                } else if (strict) {
                    throw AxonException("Invalid escape in AXON header token");
                }
            } else {
                res.push_back(c);
            }
        }
        return res;
    }
    if (sv.find('\\') == std::string_view::npos) { // NOSONAR
        return std::string(sv);
    }
    std::string res;
    res.reserve(sv.size());
    size_t i = 0;
    while (i < sv.size()) {
        if (sv[i] == '\\' && i + 1 < sv.size()) {
            res.push_back(unescape_char(sv[i + 1]));
            i += 2;
        } else {
            res.push_back(sv[i]);
            ++i;
        }
    }
    return res;
}

std::vector<std::string> parse_header_dictionary(std::string_view fd, size_t& idx, bool strict) {
    // Precondition: idx points to opening '['
    const size_t close_idx = find_matching_header_close(fd, idx, ']');
    if (close_idx == std::string_view::npos) {
        throw AxonException("Unterminated dictionary in AXON field definition: " + std::string(fd));
    }
    const std::string_view inner = fd.substr(idx + 1, close_idx - idx - 1);
    std::vector<std::string> dict;
    bool in_quotes = false;
    size_t start = 0;
    size_t i = 0;
    while (i <= inner.size()) {
        if (i < inner.size()) {
            const char c = inner[i];
            if (in_quotes) {
                if (c == '\\') { // NOSONAR
                    i += 2;
                    continue;
                }
                if (c == '"') { // NOSONAR
                    in_quotes = false;
                }
                ++i;
                continue;
            }
            if (c == '"') {
                in_quotes = true;
                ++i;
                continue;
            }
            if (c != ',') {
                ++i;
                continue;
            }
        }
        const auto item = trim_sv(inner.substr(start, i - start));
        dict.push_back(unescape_header_token(item, strict));
        start = i + 1;
        ++i;
    }
    idx = close_idx + 1;
    return dict;
}

void parse_field_def( // NOSONAR
    std::string_view fd,
    bool ultra,
    int version,
    std::vector<FieldDefinition>& fields,
    StringSet& seen_names,
    bool strict
) {
    size_t idx = 0;
    const size_t len = fd.size();
    while (idx < len && fd[idx] != ':' && fd[idx] != '?' && fd[idx] != '[' && fd[idx] != '=') {
        ++idx;
    }

    const std::string_view name_sv = trim_sv(fd.substr(0, idx));
    if (name_sv.empty()) {
        throw AxonException("Empty field name in AXON header: " + std::string(fd));
    }
    std::string field_name(name_sv);
    if (!seen_names.insert(field_name).second) {
        throw AxonException("Duplicate field name in AXON header: " + field_name);
    }

    FieldDefinition def;
    def.name = std::move(field_name);
    def.type = AxonType::String;
    def.is_nullable = (ultra && version < 2 && idx == len);

    if (idx < len && fd[idx] == ':') {
        ++idx;
        while (idx < len && is_ascii_space(fd[idx])) {
            ++idx;
        }
        if (idx >= len) {
            throw AxonException("Missing type after ':' in AXON field: " + std::string(fd));
        }
        def.type = parse_type_code(fd[idx++]);
        while (idx < len && (fd[idx] == '+' || fd[idx] == '?')) {
            if (fd[idx] == '+') {
                def.is_delta = true;
            } else {
                def.is_nullable = true;
            }
            ++idx;
        }
    } else if (idx < len && fd[idx] == '?') {
        def.is_nullable = true;
        ++idx;
    } else if (version < 2 && !ultra && idx == len && strict) {
        throw AxonException("Missing type specification for v1 field: " + std::string(fd));
    }

    if (idx < len && fd[idx] == '[') {
        def.dictionary = parse_header_dictionary(fd, idx, strict);
        if (idx < len && fd[idx] == '?') {
            def.is_nullable = true;
            ++idx;
        }
    }

    if (idx < len && fd[idx] == '=') {
        def.has_default = true;
        if (const std::string_view def_sv = trim_sv(fd.substr(idx + 1)); def_sv == "_") {
            def.default_raw = std::nullopt;
        } else {
            def.default_raw = unescape_header_token(def_sv, strict);
        }
        idx = len;
    }

    if (strict && idx < len && !trim_sv(fd.substr(idx)).empty()) {
        throw AxonException("Unexpected trailing characters in AXON field: " + std::string(fd));
    }

    fields.push_back(std::move(def));
}

bool looks_like_compact_header(std::string_view trimmed) noexcept {
    if (trimmed.size() < 4) {
        return false;
    }
    if (trimmed[0] == '`') {
        return true;
    }
    if (trimmed[0] == '@' || trimmed[0] == '~') {
        return false;
    }
    // Check Identifier[...]{...} or Identifier[...](...)
    const size_t b_start = trimmed.find('[');
    if (b_start == std::string_view::npos || b_start == 0) {
        return false;
    }
    for (size_t i = 0; i < b_start; ++i) {
        const char c = trimmed[i];
        const bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')
            || (c >= '0' && c <= '9') || c == '_' || c == '.' || c == '-';
        if (!ok) {
            return false;
        }
    }
    const size_t b_end = trimmed.find(']', b_start + 1);
    if (b_end == std::string_view::npos || b_end + 1 >= trimmed.size()) {
        return false;
    }
    const auto after = trim_sv(trimmed.substr(b_end + 1));
    if (after.size() < 2) {
        return false;
    }
    return (after.front() == '{' && after.back() == '}')
        || (after.front() == '(' && after.back() == ')');
}

Schema parse_compact_header(std::string_view header, bool strict) { // NOSONAR
    std::string_view h = header;
    if (!h.empty() && h.front() == '`') {
        h.remove_prefix(1);
    }
    const size_t b_start = h.find('[');
    if (b_start == std::string_view::npos || b_start == 0) {
        throw AxonException("Invalid AXON compact header: " + std::string(header));
    }
    const std::string_view name_sv = trim_sv(h.substr(0, b_start));
    if (name_sv.empty()) {
        throw AxonException("Empty schema name in AXON header: " + std::string(header));
    }
    const size_t b_end = h.find(']', b_start + 1);
    if (b_end == std::string_view::npos) {
        throw AxonException("Missing ']' in AXON header: " + std::string(header));
    }

    Schema schema;
    schema.name.assign(name_sv);
    parse_bracket_metadata(
        h.substr(b_start + 1, b_end - b_start - 1),
        header,
        strict,
        schema.expected_row_count,
        schema.delimiter,
        schema.base_date_ticks,
        schema.base_date_str,
        schema.version
    );

    const std::string_view after = h.substr(b_end + 1);
    const size_t p_start = after.find('(');
    const size_t c_start = after.find('{');
    const bool ultra = (c_start != std::string_view::npos)
        && (p_start == std::string_view::npos || c_start < p_start);
    const size_t f_start = ultra ? c_start : p_start;
    const char close_char = ultra ? '}' : ')';
    const size_t f_end = (f_start != std::string_view::npos)
        ? find_matching_header_close(after, f_start, close_char)
        : std::string_view::npos;

    if (f_start == std::string_view::npos || f_end == std::string_view::npos || f_end <= f_start) {
        throw AxonException("Invalid field list in AXON header: " + std::string(header));
    }

    const std::string_view fields_sv = after.substr(f_start + 1, f_end - f_start - 1);
    StringSet seen_names;
    bool in_quotes = false;
    int bracket_depth = 0;
    size_t start = 0;
    size_t i = 0;
    while (i <= fields_sv.size()) {
        if (i < fields_sv.size()) {
            const char c = fields_sv[i];
            if (in_quotes) {
                if (c == '\\') { // NOSONAR
                    i += 2;
                    continue;
                }
                if (c == '"') { // NOSONAR
                    in_quotes = false;
                }
                ++i;
                continue;
            }
            if (c == '"') {
                in_quotes = true;
                ++i;
                continue;
            }
            if (c == '[') {
                ++bracket_depth;
                ++i;
                continue;
            }
            if (c == ']' && bracket_depth > 0) {
                --bracket_depth;
                ++i;
                continue;
            }
            if (c != ',' || bracket_depth != 0) {
                ++i;
                continue;
            }
        }
        if (const auto fd = trim_sv(fields_sv.substr(start, i - start)); !fd.empty()) {
            parse_field_def(fd, ultra, schema.version, schema.fields, seen_names, strict);
        }
        start = i + 1;
        ++i;
    }

    if (strict && (schema.fields.empty() || in_quotes || bracket_depth != 0)) {
        throw AxonException("Malformed field list in AXON header: " + std::string(header));
    }
    return schema;
}

Schema parse_legacy_schema(std::string_view input, size_t& pos, std::string_view header_line, bool strict) {
    const std::string_view name_sv = trim_sv(header_line.substr(7));
    if (name_sv.empty()) {
        throw AxonException("Missing schema name in @schema directive");
    }
    Schema schema;
    schema.name.assign(name_sv);
    StringSet seen_names;
    std::string_view raw_line;
    while (read_next_raw_line(input, pos, raw_line)) {
        const auto trimmed = trim_sv(raw_line);
        if (trimmed.empty()) {
            continue;
        }
        if (trimmed == "@end") {
            break;
        }
        parse_field_def(trimmed, false, 1, schema.fields, seen_names, strict);
    }
    return schema;
}

Schema resolve_legacy_data_header(
    std::string_view directive_line,
    const SchemaMap& legacy_schemas,
    bool strict
) {
    const std::string_view rest = trim_sv(directive_line.substr(5));
    const size_t b_start = rest.find('[');
    std::string name;
    int64_t expected_count = -1;
    char delimiter = '|';
    std::optional<int64_t> base_date_ticks;
    std::string base_date_str;
    int version = 1;

    if (b_start != std::string_view::npos) {
        name.assign(trim_sv(rest.substr(0, b_start)));
        const size_t b_end = rest.find(']', b_start + 1);
        if (b_end == std::string_view::npos) {
            throw AxonException("Invalid @data header: " + std::string(directive_line));
        }
        parse_bracket_metadata(
            rest.substr(b_start + 1, b_end - b_start - 1),
            directive_line,
            strict,
            expected_count,
            delimiter,
            base_date_ticks,
            base_date_str,
            version
        );
    } else {
        name.assign(rest);
    }

    auto it = legacy_schemas.find(name);
    if (it == legacy_schemas.end()) {
        throw AxonException("Schema not found: " + name);
    }

    Schema s = it->second;
    s.expected_row_count = expected_count;
    s.delimiter = delimiter;
    s.base_date_ticks = base_date_ticks;
    s.base_date_str = std::move(base_date_str);
    s.version = version;
    return s;
}

// ----------------------------------------------------------------------------
// Scalar value parsing
// ----------------------------------------------------------------------------

AxonValue parse_resolved_value(
    std::string_view sv,
    const FieldDefinition& field,
    std::optional<int64_t> base_date_ticks,
    bool strict
) {
    if (sv.empty()) {
        return field.type == AxonType::String ? AxonValue(std::string()) : AxonValue(std::monostate{});
    }
    switch (field.type) {
        case AxonType::String:
            return std::string(sv);
        case AxonType::Integer: {
            if (int64_t v = 0; parse_int64_fast(sv, v)) {
                return v;
            }
            if (strict) {
                throw AxonException("Invalid integer '" + std::string(sv) + "' for field '" + field.name + "'");
            }
            return int64_t{0};
        }
        case AxonType::Float:
        case AxonType::Decimal: {
            if (double v = 0.0; parse_double_fast(sv, v)) {
                return v;
            }
            if (strict) {
                throw AxonException("Invalid float/decimal '" + std::string(sv) + "' for field '" + field.name + "'");
            }
            return 0.0;
        }
        case AxonType::Boolean: {
            if (bool b = false; parse_bool_fast(sv, strict, b)) {
                return b;
            }
            throw AxonException("Invalid boolean '" + std::string(sv) + "' for field '" + field.name + "'");
        }
        case AxonType::Timestamp: {
            if (base_date_ticks.has_value()) {
                if (time::ParsedTimestamp ts; time::try_parse_timestamp(sv, base_date_ticks, ts)) {
                    return time::format_iso8601(ts);
                }
                if (strict) {
                    throw AxonException("Invalid timestamp '" + std::string(sv) + "' for field '" + field.name + "'");
                }
            }
            return std::string(sv);
        }
    }
    return std::string(sv);
}

// ----------------------------------------------------------------------------
// Block row decoding (v1 fast path + v2 stateful decoder)
// ----------------------------------------------------------------------------

struct V2DecodeState {
    const Schema& schema;
    std::vector<int64_t> prev_ints;
    std::vector<bool> has_prev_int;
    std::vector<time::ParsedTimestamp> prev_ts;
    std::vector<bool> has_prev_ts;
    std::vector<int64_t> prev_ts_deltas;
    std::vector<bool> has_prev_ts_delta;
    size_t row_index = 0;

    explicit V2DecodeState(const Schema& s)
        : schema(s)
        , prev_ints(s.fields.size(), 0)
        , has_prev_int(s.fields.size(), false)
        , prev_ts(s.fields.size())
        , has_prev_ts(s.fields.size(), false)
        , prev_ts_deltas(s.fields.size(), 0)
        , has_prev_ts_delta(s.fields.size(), false) {}

    std::string resolve_dict_token(std::string_view token, const FieldDefinition& field, bool strict) const {
        if (int64_t idx = -1; parse_int64_fast(token, idx) && idx >= 0 && static_cast<size_t>(idx) < field.dictionary.size()) {
            return field.dictionary[static_cast<size_t>(idx)];
        }
        if (strict) {
            throw AxonException(
                "Invalid dictionary index '" + std::string(token) + "' for field '" + field.name + "'"
            );
        }
        return std::string(token);
    }

    AxonValue resolve_empty_cell(size_t fi, const FieldDefinition& field, bool strict) { // NOSONAR
        if (field.is_delta && field.type == AxonType::Integer) {
            int64_t next = 0;
            if (!has_prev_int[fi]) {
                if (strict) {
                    throw AxonException("Delta integer field '" + field.name + "' requires an initial anchor");
                }
                next = 0;
            } else {
                next = checked_add_delta(prev_ints[fi], 1, field.name, strict);
            }
            prev_ints[fi] = next;
            has_prev_int[fi] = true;
            return next;
        }

        if (field.is_delta && field.type == AxonType::Timestamp) {
            if (!has_prev_ts[fi] || !has_prev_ts_delta[fi]) {
                if (strict) {
                    throw AxonException("Delta timestamp field '" + field.name + "' requires anchor and initial delta");
                }
                return std::monostate{};
            }
            time::ParsedTimestamp next = prev_ts[fi];
            next.ticks += prev_ts_deltas[fi] * time::TICKS_PER_SECOND;
            prev_ts[fi] = next;
            return time::format_iso8601(next);
        }

        if (field.has_default) {
            if (!field.default_raw.has_value()) {
                if (strict && !field.is_nullable) {
                    throw AxonException("Field '" + field.name + "' is not nullable");
                }
                return std::monostate{};
            }
            if (!field.dictionary.empty()) {
                return resolve_dict_token(*field.default_raw, field, strict);
            }
            return parse_resolved_value(*field.default_raw, field, schema.base_date_ticks, strict);
        }

        if (field.type == AxonType::String) {
            return std::string();
        }

        if (field.is_nullable || !strict) {
            return std::monostate{};
        }

        throw AxonException("Field '" + field.name + "' is not nullable");
    }

    AxonValue resolve_cell( // NOSONAR
        size_t fi,
        bool has_token,
        std::string_view span,
        bool quoted,
        bool strict,
        const std::vector<AxonValue>& cells,
        size_t col_count
    ) {
        using enum AxonType;
        const auto& field = schema.fields[fi];

        if (!has_token) {
            if (const bool can_omit = field.has_default
                    || (field.is_delta && field.type == Integer && has_prev_int[fi])
                    || (field.is_delta && field.type == Timestamp && has_prev_ts[fi] && has_prev_ts_delta[fi])
                    || field.type == String
                    || field.is_nullable;
                !can_omit && strict) {
                throw AxonException("Row has too few fields (missing '" + field.name + "')");
            }
            return resolve_empty_cell(fi, field, strict);
        }

        if (!quoted && span.size() == 1 && span[0] == '^') {
            if (row_index == 0) {
                if (strict) {
                    throw AxonException("Repeat marker '^' cannot appear on first row");
                }
                return std::monostate{};
            }
            return cells[(row_index - 1) * col_count + fi];
        }

        if (!quoted && span.size() == 1 && span[0] == '_') {
            if (strict && !field.is_nullable) {
                throw AxonException("Field '" + field.name + "' is not nullable");
            }
            return std::monostate{};
        }

        if (!quoted && span.empty()) {
            return resolve_empty_cell(fi, field, strict);
        }

        if (!field.dictionary.empty()) {
            return resolve_dict_token(span, field, strict);
        }

        if (field.is_delta && field.type == Integer) {
            int64_t parsed = 0;
            if (!parse_int64_fast(span, parsed)) {
                if (strict) {
                    throw AxonException("Invalid integer delta '" + std::string(span) + "'");
                }
                parsed = 0;
            }
            const int64_t actual = has_prev_int[fi]
                ? checked_add_delta(prev_ints[fi], parsed, field.name, strict)
                : parsed;
            prev_ints[fi] = actual;
            has_prev_int[fi] = true;
            return actual;
        }

        if (field.is_delta && field.type == Timestamp) {
            if (const bool is_absolute_form = !has_prev_ts[fi]
                    || span.find('T') != std::string_view::npos // NOSONAR
                    || span.find('t') != std::string_view::npos // NOSONAR
                    || span.find(':') != std::string_view::npos // NOSONAR
                    || (span.find('+') != std::string_view::npos && span.find('+') > 0); // NOSONAR
                is_absolute_form) {
                if (time::ParsedTimestamp ts; time::try_parse_timestamp(span, schema.base_date_ticks, ts)) {
                    prev_ts[fi] = ts;
                    has_prev_ts[fi] = true;
                    has_prev_ts_delta[fi] = false;
                    return time::format_iso8601(ts);
                }
                if (strict) {
                    throw AxonException("Invalid timestamp '" + std::string(span) + "'");
                }
                return std::string(span);
            }

            if (int64_t delta_sec = 0; parse_int64_fast(span, delta_sec)) {
                time::ParsedTimestamp next = prev_ts[fi];
                next.ticks += delta_sec * time::TICKS_PER_SECOND;
                prev_ts[fi] = next;
                prev_ts_deltas[fi] = delta_sec;
                has_prev_ts_delta[fi] = true;
                return time::format_iso8601(next);
            }
            if (strict) {
                throw AxonException("Invalid timestamp delta '" + std::string(span) + "'");
            }
            return std::string(span);
        }

        return parse_resolved_value(span, field, schema.base_date_ticks, strict);
    }
};

void parse_block_rows_fast( // NOSONAR
    std::string_view input,
    size_t& pos,
    const Schema& schema,
    FastDataBlock& block,
    bool is_legacy,
    bool strict,
    std::string& scratch
) {
    const size_t col_count = schema.fields.size();
    if (schema.expected_row_count > 0) {
        block.cells.reserve(static_cast<size_t>(schema.expected_row_count) * col_count);
    }

    const bool is_v2 = schema.has_v2_features();
    std::optional<V2DecodeState> v2_state;
    if (is_v2) {
        v2_state.emplace(schema);
    }

    std::string_view raw_line;
    size_t row_count = 0;
    while (read_next_raw_line(input, pos, raw_line)) {
        if (is_block_end(raw_line, is_legacy)) {
            break;
        }
        if (is_blank_row(raw_line, schema.delimiter)) {
            continue;
        }

        RowReader reader(raw_line, schema.delimiter, scratch);
        if (is_v2) {
            for (size_t c = 0; c < col_count; ++c) {
                std::string_view token;
                bool quoted = false;
                const bool has_token = reader.next(token, quoted, strict);
                block.cells.push_back(v2_state->resolve_cell(c, has_token, token, quoted, strict, block.cells, col_count));
            }
            if (strict && !reader.is_at_end()) {
                throw AxonException("AXON v2 row has too many fields");
            }
            v2_state->row_index++;
        } else {
            size_t c = 0;
            std::string_view token;
            bool quoted = false;
            while (c < col_count && reader.next(token, quoted, strict)) {
                const auto& field = schema.fields[c];
                if (!quoted && token.size() == 1 && token[0] == '_') { // NOSONAR
                    if (strict && !field.is_nullable) {
                        throw AxonException("Field '" + field.name + "' is not nullable");
                    }
                    block.cells.emplace_back(std::monostate{});
                } else if (!quoted && token.empty()) {
                    if (strict && field.type != AxonType::String && !field.is_nullable) {
                        throw AxonException("Field '" + field.name + "' is not nullable");
                    }
                    if (field.type == AxonType::String) {
                        block.cells.emplace_back(std::string());
                    } else {
                        block.cells.emplace_back(std::monostate{});
                    }
                } else {
                    block.cells.push_back(parse_resolved_value(token, field, schema.base_date_ticks, strict));
                }
                ++c;
            }
            if (strict) {
                if (c < col_count) { // NOSONAR
                    throw AxonException("AXON row has too few fields");
                }
                if (!reader.is_at_end()) { // NOSONAR
                    throw AxonException("AXON row has too many fields");
                }
            }
            while (c < col_count) {
                block.cells.emplace_back(std::monostate{});
                ++c;
            }
        }

        ++row_count;
    }

    if (strict && schema.expected_row_count >= 0
        && row_count != static_cast<size_t>(schema.expected_row_count)) {
        throw AxonException("Row count mismatch for '" + schema.name + "'");
    }

    block.row_count = row_count;
    block.count = schema.expected_row_count >= 0 ? static_cast<size_t>(schema.expected_row_count) : row_count;
}

// ----------------------------------------------------------------------------
// Serializer helpers (v1 & v2 CompactLlm)
// ----------------------------------------------------------------------------

bool needs_cell_quoting(
    std::string_view sv,
    char delim,
    bool is_first,
    bool is_only,
    bool is_v2,
    bool has_default
) noexcept {
    if (sv.empty()) {
        return is_only || (is_v2 && has_default);
    }
    if (sv.size() == 1 && sv[0] == '_') {
        return true;
    }
    if (is_v2 && sv.size() == 1 && sv[0] == '^') {
        return true;
    }
    if (is_first && (sv == "~" || sv == "@end" || sv.starts_with("@schema") || sv.starts_with("@data"))) {
        return true;
    }
    if (is_ascii_space(sv.front()) || is_ascii_space(sv.back())) {
        return true;
    }
    return std::ranges::any_of(sv, [delim](char c) noexcept {
        return c == delim || c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t';
    });
}

void write_escaped_quoted(std::string& out, std::string_view sv) {
    out.push_back('"');
    for (char c : sv) {
        switch (c) {
            case '\\': out.append(R"(\\)", 2); break;
            case '"':  out.append(R"(\")", 2); break;
            case '\n': out.append("\\n", 2); break;
            case '\r': out.append("\\r", 2); break;
            case '\t': out.append("\\t", 2); break;
            default:   out.push_back(c); break;
        }
    }
    out.push_back('"');
}

void write_string_cell(
    std::string& out,
    std::string_view sv,
    char delim,
    bool is_first,
    bool is_only,
    bool is_v2,
    bool has_default
) {
    if (!needs_cell_quoting(sv, delim, is_first, is_only, is_v2, has_default)) {
        out.append(sv);
        return;
    }
    write_escaped_quoted(out, sv);
}

bool needs_header_quoting(std::string_view sv) noexcept {
    if (sv.empty()) {
        return true;
    }
    if (sv.size() == 1 && (sv[0] == '_' || sv[0] == '^')) {
        return true;
    }
    if (is_ascii_space(sv.front()) || is_ascii_space(sv.back())) {
        return true;
    }
    return std::ranges::any_of(sv, [](char c) noexcept {
        return c == ',' || c == ']' || c == ')' || c == '}' || c == '[' || c == '('
            || c == '=' || c == '"' || c == '\\' || c == '\n' || c == '\r' || c == '\t';
    });
}

size_t measure_header_value_len(std::string_view sv) noexcept {
    if (!needs_header_quoting(sv)) {
        return sv.size();
    }
    size_t len = 2;
    for (char c : sv) {
        len += (c == '\\' || c == '"' || c == '\n' || c == '\r' || c == '\t') ? 2u : 1u;
    }
    return len;
}

void write_header_value(std::string& out, std::string_view sv) {
    if (!needs_header_quoting(sv)) {
        out.append(sv);
        return;
    }
    write_escaped_quoted(out, sv);
}

void write_base_date_6(std::string& out, int64_t day_ticks) {
    const auto cd = time::civil_from_days_0001(day_ticks / time::TICKS_PER_DAY);
    const int yy = cd.year % 100;
    std::array<char, 6> buf{};
    buf[0] = static_cast<char>('0' + (yy / 10));
    buf[1] = static_cast<char>('0' + (yy % 10));
    buf[2] = static_cast<char>('0' + (cd.month / 10));
    buf[3] = static_cast<char>('0' + (cd.month % 10));
    buf[4] = static_cast<char>('0' + (cd.day / 10));
    buf[5] = static_cast<char>('0' + (cd.day % 10));
    out.append(buf.data(), buf.size());
}

bool try_parse_utc_whole_second(std::string_view sv, time::ParsedTimestamp& out) noexcept {
    if (sv.size() == 20 && sv[19] == 'Z' && time::try_parse_iso8601(sv, out)
        && out.kind == 1 && (out.ticks % time::TICKS_PER_SECOND) == 0) {
        return true;
    }
    return false;
}

std::string format_relative_date(int64_t ts_ticks, int64_t base_day_ticks) {
    const int64_t delta_ticks = ts_ticks - base_day_ticks;
    int64_t days = delta_ticks / time::TICKS_PER_DAY;
    int64_t rem = delta_ticks % time::TICKS_PER_DAY;
    if (rem < 0) {
        rem += time::TICKS_PER_DAY;
        --days;
    }
    const int64_t secs = rem / time::TICKS_PER_SECOND;
    std::string s;
    append_int64(s, days);
    if (secs != 0) {
        s.push_back('+');
        append_int64(s, secs);
    }
    return s;
}

void write_relative_date(std::string& out, int64_t ts_ticks, int64_t base_day_ticks, bool force_plus) {
    const int64_t delta_ticks = ts_ticks - base_day_ticks;
    int64_t days = delta_ticks / time::TICKS_PER_DAY;
    int64_t rem = delta_ticks % time::TICKS_PER_DAY;
    if (rem < 0) {
        rem += time::TICKS_PER_DAY;
        --days;
    }
    const int64_t secs = rem / time::TICKS_PER_SECOND;
    append_int64(out, days);
    if (secs != 0 || force_plus) {
        out.push_back('+');
        append_int64(out, secs);
    }
}

size_t measure_relative_date_len(int64_t ts_ticks, int64_t base_day_ticks) noexcept {
    const int64_t delta_ticks = ts_ticks - base_day_ticks;
    int64_t days = delta_ticks / time::TICKS_PER_DAY;
    int64_t rem = delta_ticks % time::TICKS_PER_DAY;
    if (rem < 0) {
        rem += time::TICKS_PER_DAY;
        --days;
    }
    const int64_t secs = rem / time::TICKS_PER_SECOND;
    const auto dlen = static_cast<size_t>(count_i64_digits(days));
    return secs == 0 ? dlen : dlen + 1 + static_cast<size_t>(count_i64_digits(secs));
}

void write_trimmed_leading_zero(std::string& out, std::string_view sv) {
    if (sv.size() > 2 && sv[0] == '0' && sv[1] == '.') {
        out.append(sv.substr(1));
        return;
    }
    if (sv.size() > 3 && sv[0] == '-' && sv[1] == '0' && sv[2] == '.') {
        out.push_back('-');
        out.append(sv.substr(2));
        return;
    }
    out.append(sv);
}

std::string format_scalar_canonical(const AxonValue& val, AxonType type) { // NOSONAR
    std::string out;
    if (std::holds_alternative<std::monostate>(val)) {
        return out;
    }
    switch (type) {
        case AxonType::String:
        case AxonType::Timestamp:
            if (const auto* s = std::get_if<std::string>(&val)) {
                return *s;
            }
            if (const auto* i = std::get_if<int64_t>(&val)) {
                append_int64(out, *i);
                return out;
            }
            if (const auto* d = std::get_if<double>(&val)) {
                append_double(out, *d);
                return out;
            }
            if (const auto* b = std::get_if<bool>(&val)) {
                return *b ? "1" : "0";
            }
            return out;
        case AxonType::Integer:
            if (const auto* i = std::get_if<int64_t>(&val)) { // NOSONAR
                append_int64(out, *i);
            } else if (const auto* d = std::get_if<double>(&val)) {
                append_int64(out, static_cast<int64_t>(*d));
            } else if (const auto* b = std::get_if<bool>(&val)) {
                out.push_back(*b ? '1' : '0');
            } else if (const auto* s = std::get_if<std::string>(&val)) {
                return *s;
            }
            return out;
        case AxonType::Float:
        case AxonType::Decimal:
            if (const auto* d = std::get_if<double>(&val)) { // NOSONAR
                append_double(out, *d);
            } else if (const auto* i = std::get_if<int64_t>(&val)) {
                append_int64(out, *i);
            } else if (const auto* s = std::get_if<std::string>(&val)) {
                return *s;
            }
            return out;
        case AxonType::Boolean:
            if (const auto* b = std::get_if<bool>(&val)) { // NOSONAR
                out.push_back(*b ? '1' : '0');
            } else if (const auto* i = std::get_if<int64_t>(&val)) {
                out.push_back(*i != 0 ? '1' : '0');
            } else if (const auto* s = std::get_if<std::string>(&val)) {
                bool bv = false;
                parse_bool_fast(*s, false, bv);
                out.push_back(bv ? '1' : '0');
            }
            return out;
    }
    return out;
}

void write_v1_cell(
    std::string& out,
    const AxonValue& val,
    AxonType type,
    char delim,
    bool is_first,
    bool is_only
) {
    if (std::holds_alternative<std::monostate>(val)) {
        out.push_back('_');
        return;
    }
    using enum AxonType;
    switch (type) {
        case String:
            if (const auto* s = std::get_if<std::string>(&val)) {
                write_string_cell(out, *s, delim, is_first, is_only, false, false);
                return;
            }
            break;
        case Integer:
            if (const auto* i = std::get_if<int64_t>(&val)) {
                append_int64(out, *i);
                return;
            }
            break;
        case Float:
        case Decimal:
            if (const auto* d = std::get_if<double>(&val)) {
                append_double(out, *d);
                return;
            }
            break;
        case Boolean:
            if (const auto* b = std::get_if<bool>(&val)) {
                out.push_back(*b ? '1' : '0');
                return;
            }
            break;
        case Timestamp:
            if (const auto* s = std::get_if<std::string>(&val)) {
                out.append(*s);
                return;
            }
            break;
    }
    const std::string fallback = format_scalar_canonical(val, type);
    if (type == String) {
        write_string_cell(out, fallback, delim, is_first, is_only, false, false);
    } else {
        out.append(fallback);
    }
}

struct V2ColumnPlan {
    const FieldDefinition* field = nullptr;
    bool is_delta = false;
    bool has_default = false;
    std::optional<std::string> default_raw;  // nullopt => default is null (`=_`)
    int default_dict_index = -1;
    std::vector<std::string> dict_values;

    [[nodiscard]] int find_dict_index(std::string_view sv) const noexcept {
        for (size_t i = 0; i < dict_values.size(); ++i) {
            if (dict_values[i] == sv) {
                return static_cast<int>(i);
            }
        }
        return -1;
    }
};

constexpr size_t MIN_ROWS_FOR_DEFAULTS = 3;
constexpr size_t MIN_ROWS_FOR_DELTA = 3;
constexpr int64_t MAX_TS_DELTA_SECONDS = 10'000'000LL;

std::string serialize_v1_impl(
    const Schema& schema,
    size_t row_count,
    const std::vector<AxonValue>& cells,
    const SerializerOptions& options
) {
    const size_t col_count = schema.fields.size();
    std::string out;
    out.reserve(64 + row_count * (col_count * 12 + 2));

    if (options.include_backtick) {
        out.push_back('`');
    }
    out.append(schema.name);
    out.push_back('[');
    append_int64(out, static_cast<int64_t>(row_count));
    if (options.delimiter != '|') {
        out.push_back(options.delimiter);
    }
    out.push_back(']');
    out.push_back(options.use_braces ? '{' : '(');
    for (size_t c = 0; c < col_count; ++c) {
        if (c > 0) {
            out.push_back(',');
        }
        const auto& f = schema.fields[c];
        out.append(f.name);
        out.push_back(':');
        out.push_back(get_type_code(f.type));
        if (f.is_nullable) {
            out.push_back('?');
        }
    }
    out.push_back(options.use_braces ? '}' : ')');
    out.push_back('\n');

    for (size_t r = 0; r < row_count; ++r) {
        const size_t base = r * col_count;
        for (size_t c = 0; c < col_count; ++c) {
            if (c > 0) {
                out.push_back(options.delimiter);
            }
            write_v1_cell(out, cells[base + c], schema.fields[c].type, options.delimiter, c == 0, col_count == 1);
        }
        out.push_back('\n');
    }

    if (options.include_terminator) {
        out.push_back('~');
    }
    return out;
}

std::string serialize_v2_impl( // NOSONAR
    const Schema& schema,
    size_t row_count,
    const std::vector<AxonValue>& cells,
    const SerializerOptions& options
) {
    using enum AxonType;
    const size_t col_count = schema.fields.size();
    const char delim = options.delimiter;

    // 1. Pre-format canonical cell strings into a flat arena for analysis & encoding.
    const size_t total_cells = row_count * col_count;
    std::string arena;
    arena.reserve(total_cells * 10);
    std::vector<size_t> cell_off(total_cells, 0);
    std::vector cell_len(total_cells, int32_t{-1});  // -1 => null

    for (size_t r = 0; r < row_count; ++r) {
        const size_t base = r * col_count;
        for (size_t c = 0; c < col_count; ++c) {
            const auto& v = cells[base + c];
            if (std::holds_alternative<std::monostate>(v)) {
                cell_len[base + c] = -1;
                continue;
            }
            const size_t start = arena.size();
            if (const AxonType t = schema.fields[c].type; t == String || t == Timestamp) {
                if (const auto* s = std::get_if<std::string>(&v)) { // NOSONAR
                    arena.append(*s);
                } else {
                    arena.append(format_scalar_canonical(v, t));
                }
            } else if (t == Integer) {
                if (const auto* iv = std::get_if<int64_t>(&v)) { // NOSONAR
                    append_int64(arena, *iv);
                } else {
                    arena.append(format_scalar_canonical(v, t));
                }
            } else if (t == Float || t == Decimal) {
                if (const auto* dv = std::get_if<double>(&v)) { // NOSONAR
                    append_double(arena, *dv);
                } else {
                    arena.append(format_scalar_canonical(v, t));
                }
            } else if (t == Boolean) {
                if (const auto* bv = std::get_if<bool>(&v)) { // NOSONAR
                    arena.push_back(*bv ? '1' : '0');
                } else {
                    arena.append(format_scalar_canonical(v, t));
                }
            }
            cell_off[base + c] = start;
            cell_len[base + c] = static_cast<int32_t>(arena.size() - start);
        }
    }

    auto cell_sv = [&](size_t r, size_t c) noexcept {
        const size_t idx = r * col_count + c;
        return std::string_view(arena.data() + cell_off[idx], static_cast<size_t>(cell_len[idx]));
    };

    // 2. Find multi-column @yyMMdd base date across Timestamp columns.
    std::optional<int64_t> base_date_ticks;
    if (options.enable_multi_column_timestamps && row_count > 0) {
        int64_t min_day_ticks = std::numeric_limits<int64_t>::max();
        bool found = false;
        for (size_t c = 0; c < col_count; ++c) {
            if (schema.fields[c].type != Timestamp) {
                continue;
            }
            for (size_t r = 0; r < row_count; ++r) {
                if (cell_len[r * col_count + c] < 19) { // NOSONAR
                    continue;
                }
                time::ParsedTimestamp ts;
                if (try_parse_utc_whole_second(cell_sv(r, c), ts)) { // NOSONAR
                    const int64_t day_ticks = (ts.ticks / time::TICKS_PER_DAY) * time::TICKS_PER_DAY;
                    const auto cd = time::civil_from_days_0001(day_ticks / time::TICKS_PER_DAY);
                    if (cd.year >= 2000 && cd.year <= 2099) {
                        if (day_ticks < min_day_ticks) {
                            min_day_ticks = day_ticks;
                        }
                        found = true;
                    }
                }
            }
        }
        if (found) {
            base_date_ticks = min_day_ticks;
        }
    }

    // 3. Analyze columns to build optimal v2 column plans.
    std::vector<V2ColumnPlan> plans(col_count);
    for (size_t c = 0; c < col_count; ++c) {
        auto& plan = plans[c];
        plan.field = &schema.fields[c];
        const AxonType type = plan.field->type;

        if (row_count == 0) {
            continue;
        }

        // 3a. Timestamp delta (T+)
        if (type == Timestamp && options.enable_multi_column_timestamps
            && base_date_ticks.has_value() && row_count >= MIN_ROWS_FOR_DELTA) {
            int64_t base_chars = 0;
            int64_t delta_chars = 0;
            bool has_prev = false;
            bool has_prev_delta = false;
            int64_t prev_ticks = 0;
            int64_t prev_delta_sec = 0;
            size_t delta_hits = 0;
            for (size_t r = 0; r < row_count; ++r) {
                const int32_t len = cell_len[r * col_count + c];
                if (len < 0) { // NOSONAR
                    base_chars += 1;
                    delta_chars += 1;
                    continue;
                }
                time::ParsedTimestamp ts;
                if (!try_parse_utc_whole_second(cell_sv(r, c), ts)) { // NOSONAR
                    base_chars += len;
                    delta_chars += len;
                    continue;
                }
                const auto rel_len = static_cast<int64_t>(measure_relative_date_len(ts.ticks, *base_date_ticks));
                base_chars += rel_len;
                if (!has_prev) { // NOSONAR
                    delta_chars += rel_len;
                    prev_ticks = ts.ticks;
                    has_prev = true;
                    continue;
                }
                const int64_t dticks = ts.ticks - prev_ticks;
                const int64_t dsec = dticks / time::TICKS_PER_SECOND;
                prev_ticks = ts.ticks;
                if ((dticks % time::TICKS_PER_SECOND) == 0 && std::abs(dsec) < MAX_TS_DELTA_SECONDS) { // NOSONAR
                    const bool repeated = has_prev_delta && dsec == prev_delta_sec && col_count > 1;
                    prev_delta_sec = dsec;
                    has_prev_delta = true;
                    ++delta_hits;
                    delta_chars += repeated ? 0 : count_i64_digits(dsec);
                } else {
                    has_prev_delta = false;
                    delta_chars += rel_len + 2;
                }
            }
            if (delta_hits >= MIN_ROWS_FOR_DELTA - 1 && delta_chars + 3 < base_chars) {
                plan.is_delta = true;
            }
        }

        // 3b. Integer delta (I+)
        if (type == Integer && options.enable_delta_integers && row_count >= MIN_ROWS_FOR_DELTA) {
            int64_t raw_chars = 0;
            int64_t delta_chars = 0;
            bool has_prev = false;
            int64_t prev = 0;
            size_t non_null = 0;
            bool valid = true;
            for (size_t r = 0; r < row_count; ++r) { // NOSONAR
                const int32_t len = cell_len[r * col_count + c];
                if (len < 0) { // NOSONAR
                    raw_chars += 1;
                    delta_chars += 1;
                    continue;
                }
                int64_t cur = 0;
                if (!parse_int64_fast(cell_sv(r, c), cur)) { // NOSONAR
                    valid = false;
                    break;
                }
                raw_chars += len;
                ++non_null;
                if (!has_prev) { // NOSONAR
                    delta_chars += len;
                    prev = cur;
                    has_prev = true;
                    continue;
                }
                int64_t delta = 0;
                if (!try_checked_sub(cur, prev, delta)) { // NOSONAR
                    valid = false;
                    break;
                }
                prev = cur;
                delta_chars += (delta == 1 && col_count > 1) ? 0 : count_i64_digits(delta);
            }
            if (valid && non_null >= MIN_ROWS_FOR_DELTA && delta_chars + 2 < raw_chars) {
                plan.is_delta = true;
            }
        }

        // 3c. Low-cardinality String dictionary ([v0,v1,...]) — zero-allocation flat scan
        if (type == String && options.enable_column_dictionaries
            && row_count >= options.min_rows_for_dictionary) {
            std::vector<std::pair<std::string_view, size_t>> ordered;
            ordered.reserve(options.max_dictionary_entries);
            size_t null_count = 0;
            int64_t raw_non_null_chars = 0;
            bool too_many = false;
            for (size_t r = 0; r < row_count; ++r) {
                const int32_t len = cell_len[r * col_count + c];
                if (len < 0) { // NOSONAR
                    ++null_count;
                    continue;
                }
                raw_non_null_chars += len;
                const std::string_view sv = cell_sv(r, c);
                bool found = false;
                for (auto& [key, count] : ordered) { // NOSONAR
                    if (key == sv) {
                        ++count;
                        found = true;
                        break;
                    }
                }
                if (!found) { // NOSONAR
                    if (ordered.size() >= options.max_dictionary_entries) {
                        too_many = true;
                        break;
                    }
                    ordered.emplace_back(sv, 1);
                }
            }
            if (!too_many && ordered.size() >= 2) {
                std::ranges::sort(ordered, [](const auto& a, const auto& b) {
                    if (a.second != b.second) { // NOSONAR
                        return a.second > b.second;
                    }
                    return a.first < b.first;
                });

                int64_t header_cost = 2; // '[' and ']'
                int64_t dict_cell_cost = 0;
                for (size_t i = 0; i < ordered.size(); ++i) { // NOSONAR
                    if (i > 0) {
                        header_cost += 1;
                    }
                    header_cost += static_cast<int64_t>(measure_header_value_len(ordered[i].first));
                    dict_cell_cost += static_cast<int64_t>(ordered[i].second) * (i < 10 ? 1 : 2);
                }

                const bool allow_def = options.auto_column_defaults;
                const bool def_null = allow_def && null_count >= MIN_ROWS_FOR_DEFAULTS && null_count * 2 >= row_count;
                const bool def_zero = allow_def && !def_null
                    && ordered[0].second >= MIN_ROWS_FOR_DEFAULTS && ordered[0].second * 2 >= row_count;
                if (def_zero) { // NOSONAR
                    dict_cell_cost -= static_cast<int64_t>(ordered[0].second);
                    header_cost += 2; // "=0"
                } else if (def_null) {
                    header_cost += 2; // "=_"
                }

                const int64_t best_plain_saved = (allow_def && ordered[0].second * 2 >= row_count)
                    ? static_cast<int64_t>(ordered[0].second * ordered[0].first.size())
                        - static_cast<int64_t>(measure_header_value_len(ordered[0].first)) - 1
                    : 0;
                const int64_t plain_net_cost = raw_non_null_chars - std::max<int64_t>(0, best_plain_saved);
                const int64_t dict_net_cost = header_cost + dict_cell_cost - (def_null ? static_cast<int64_t>(null_count) : 0);

                if (dict_net_cost + 8 < plain_net_cost) { // NOSONAR
                    plan.dict_values.reserve(ordered.size());
                    std::ranges::for_each(ordered, [&](const auto& entry) {
                        plan.dict_values.emplace_back(entry.first);
                    });
                    if (def_null) {
                        plan.has_default = true;
                        plan.default_raw = std::nullopt;
                    } else if (def_zero) {
                        plan.has_default = true;
                        plan.default_raw = "0";
                        plan.default_dict_index = 0;
                    }
                }
            }
        }

        // 3d. Auto column default (=val or =_) — O(N) Boyer-Moore majority vote (zero heap allocations!)
        if (options.auto_column_defaults && !plan.is_delta && plan.dict_values.empty()
            && row_count >= MIN_ROWS_FOR_DEFAULTS) {
            size_t null_count = 0;
            bool has_cand = false;
            std::string_view cand_sv;
            size_t cand_votes = 0;
            bool has_last = false;
            std::string_view last_sv;

            for (size_t r = 0; r < row_count; ++r) {
                if (const int32_t len = cell_len[r * col_count + c]; len < 0) { // NOSONAR
                    ++null_count;
                    continue;
                }
                const std::string_view sv = cell_sv(r, c);
                has_last = true;
                last_sv = sv;
                if (!has_cand || cand_votes == 0) { // NOSONAR
                    cand_sv = sv;
                    cand_votes = 1;
                    has_cand = true;
                } else if (cand_sv == sv) {
                    ++cand_votes;
                } else {
                    --cand_votes;
                }
            }

            size_t cand_count = 0;
            size_t last_count = 0;
            const bool check_last = has_last && (!has_cand || last_sv != cand_sv);
            if (has_cand) {
                for (size_t r = 0; r < row_count; ++r) { // NOSONAR
                    if (cell_len[r * col_count + c] < 0) {
                        continue;
                    }
                    const std::string_view sv = cell_sv(r, c);
                    if (sv == cand_sv) {
                        ++cand_count;
                    } else if (check_last && sv == last_sv) {
                        ++last_count;
                    }
                }
            }

            std::string_view win_sv = cand_sv;
            size_t win_count = cand_count;
            if (check_last && last_count > win_count) {
                win_sv = last_sv;
                win_count = last_count;
            }

            bool best_is_null = null_count >= win_count && null_count > 0;
            size_t best_count = best_is_null ? null_count : win_count;
            std::string best_val;
            if (!best_is_null && best_count * 2 >= row_count && best_count >= MIN_ROWS_FOR_DEFAULTS) {
                const bool is_ts_base = (type == Timestamp && base_date_ticks.has_value());
                time::ParsedTimestamp ts;
                if (is_ts_base && try_parse_utc_whole_second(win_sv, ts)) { // NOSONAR
                    best_val = format_relative_date(ts.ticks, *base_date_ticks);
                } else if (type == Float || type == Decimal) {
                    write_trimmed_leading_zero(best_val, win_sv);
                } else {
                    best_val.assign(win_sv);
                }
            }

            if (best_count * 2 >= row_count && best_count >= MIN_ROWS_FOR_DEFAULTS
                && (best_is_null || !best_val.empty())) {
                const size_t clen = best_is_null ? 1u : best_val.size();
                const size_t hlen = 1u + (best_is_null ? 1u : measure_header_value_len(best_val));
                if (best_count * clen > hlen) { // NOSONAR
                    plan.has_default = true;
                    if (best_is_null) {
                        plan.default_raw = std::nullopt;
                    } else {
                        plan.default_raw = std::move(best_val);
                    }
                }
            }
        }
    }

    // 4. Write AXON v2.0 header
    std::string out;
    out.reserve(128 + row_count * (col_count * 6 + 2));

    if (options.include_backtick) {
        out.push_back('`');
    }
    out.append(schema.name);
    out.push_back('[');
    append_int64(out, static_cast<int64_t>(row_count));
    out.push_back(delim);
    out.append("v2", 2);
    if (base_date_ticks.has_value()) {
        out.push_back('@');
        write_base_date_6(out, *base_date_ticks);
    }
    out.push_back(']');
    out.push_back(options.use_braces ? '{' : '(');

    for (size_t c = 0; c < col_count; ++c) {
        if (c > 0) {
            out.push_back(',');
        }
        const auto& plan = plans[c];
        const auto& f = *plan.field;
        out.append(f.name);
        if (!(f.type == String && options.omit_default_string_type)) {
            out.push_back(':');
            out.push_back(get_type_code(f.type));
            if (plan.is_delta) {
                out.push_back('+');
            }
        }
        if (f.is_nullable) {
            out.push_back('?');
        }
        if (!plan.dict_values.empty()) {
            out.push_back('[');
            for (size_t i = 0; i < plan.dict_values.size(); ++i) {
                if (i > 0) { // NOSONAR
                    out.push_back(',');
                }
                write_header_value(out, plan.dict_values[i]);
            }
            out.push_back(']');
        }
        if (plan.has_default) {
            out.push_back('=');
            if (!plan.default_raw.has_value()) {
                out.push_back('_');
            } else {
                write_header_value(out, *plan.default_raw);
            }
        }
    }

    out.push_back(options.use_braces ? '}' : ')');
    out.push_back('\n');

    if (row_count == 0 || col_count == 0) {
        if (options.include_terminator) {
            out.push_back('~');
        }
        return out;
    }

    // 5. Write AXON v2.0 rows
    std::vector<int64_t> prev_ints(col_count, 0);
    std::vector<bool> has_prev_int(col_count, false);
    std::vector<int64_t> prev_ts(col_count, 0);
    std::vector<bool> has_prev_ts(col_count, false);
    std::vector<int64_t> prev_ts_deltas(col_count, 0);
    std::vector<bool> has_prev_ts_delta(col_count, false);

    std::string row_scratch;
    row_scratch.reserve(256);
    std::vector<size_t> cell_starts(col_count, 0);
    std::vector<size_t> cell_lens(col_count, 0);

    auto same_as_prev = [&](size_t r, size_t c, bool is_null, std::string_view cur_sv) noexcept {
        if (r == 0) {
            return false;
        }
        const size_t pidx = (r - 1) * col_count + c;
        const int32_t plen = cell_len[pidx];
        if (is_null) {
            return plen < 0;
        }
        if (plen < 0 || static_cast<size_t>(plen) != cur_sv.size()) {
            return false;
        }
        return std::string_view(arena.data() + cell_off[pidx], static_cast<size_t>(plen)) == cur_sv;
    };

    for (size_t r = 0; r < row_count; ++r) {
        row_scratch.clear();
        int64_t last_non_empty = -1;

        for (size_t c = 0; c < col_count; ++c) {
            cell_starts[c] = row_scratch.size();
            const auto& plan = plans[c];
            const size_t idx = r * col_count + c;
            const int32_t len = cell_len[idx];
            const bool is_null = len < 0;
            const std::string_view sv = is_null
                ? std::string_view{}
                : std::string_view(arena.data() + cell_off[idx], static_cast<size_t>(len));

            if (plan.is_delta && plan.field->type == Integer) {
                if (is_null) { // NOSONAR
                    row_scratch.push_back('_');
                } else {
                    int64_t cur = 0;
                    parse_int64_fast(sv, cur);
                    if (!has_prev_int[c]) {
                        append_int64(row_scratch, cur);
                        prev_ints[c] = cur;
                        has_prev_int[c] = true;
                    } else {
                        const int64_t delta = cur - prev_ints[c];
                        prev_ints[c] = cur;
                        if (delta != 1 || col_count == 1) {
                            append_int64(row_scratch, delta);
                        }
                    }
                }
            } else if (plan.is_delta && plan.field->type == Timestamp) {
                if (is_null) { // NOSONAR
                    row_scratch.push_back('_');
                } else {
                    time::ParsedTimestamp ts;
                    if (!try_parse_utc_whole_second(sv, ts)) {
                        row_scratch.append(sv);
                        has_prev_ts_delta[c] = false;
                    } else if (!has_prev_ts[c]) {
                        write_relative_date(row_scratch, ts.ticks, *base_date_ticks, false);
                        prev_ts[c] = ts.ticks;
                        has_prev_ts[c] = true;
                        has_prev_ts_delta[c] = false;
                    } else {
                        const int64_t dticks = ts.ticks - prev_ts[c];
                        const int64_t dsec = dticks / time::TICKS_PER_SECOND;
                        prev_ts[c] = ts.ticks;
                        if ((dticks % time::TICKS_PER_SECOND) == 0 && std::abs(dsec) < MAX_TS_DELTA_SECONDS) {
                            if (!(has_prev_ts_delta[c] && dsec == prev_ts_deltas[c] && col_count > 1)) {
                                append_int64(row_scratch, dsec);
                                prev_ts_deltas[c] = dsec;
                                has_prev_ts_delta[c] = true;
                            }
                        } else {
                            has_prev_ts_delta[c] = false;
                            write_relative_date(row_scratch, ts.ticks, *base_date_ticks, true);
                        }
                    }
                }
            } else if (!plan.dict_values.empty()) {
                if (is_null) { // NOSONAR
                    if (!(plan.has_default && !plan.default_raw.has_value())) {
                        row_scratch.push_back('_');
                    }
                } else {
                    const int d_idx = plan.find_dict_index(sv);
                    if (!(plan.has_default && plan.default_dict_index == d_idx)) {
                        if (options.enable_repeat_marker && r > 0 && d_idx >= 10
                            && same_as_prev(r, c, false, sv)) {
                            row_scratch.push_back('^');
                        } else {
                            append_int64(row_scratch, d_idx);
                        }
                    }
                }
            } else {
                // General cell
                if (is_null) { // NOSONAR
                    if (!(plan.has_default && !plan.default_raw.has_value())) {
                        row_scratch.push_back('_');
                    }
                } else {
                    std::string formatted_ts;
                    std::string_view logical = sv;
                    bool is_compact_num = false;
                    if (plan.field->type == Timestamp && base_date_ticks.has_value()) {
                        time::ParsedTimestamp ts;
                        if (try_parse_utc_whole_second(sv, ts)) {
                            formatted_ts = format_relative_date(ts.ticks, *base_date_ticks);
                            logical = formatted_ts;
                        }
                    } else if (plan.field->type == Float || plan.field->type == Decimal) {
                        is_compact_num = true;
                    }

                    std::string compact_buf;
                    std::string_view cmp_logical = logical;
                    if (is_compact_num) {
                        if (logical.size() > 2 && logical[0] == '0' && logical[1] == '.') {
                            cmp_logical = logical.substr(1);
                        } else if (logical.size() > 3 && logical[0] == '-' && logical[1] == '0' && logical[2] == '.') {
                            compact_buf.reserve(logical.size() - 1);
                            compact_buf.push_back('-');
                            compact_buf.append(logical.substr(2));
                            cmp_logical = compact_buf;
                        }
                    }

                    const bool matches_default = plan.has_default && plan.default_raw.has_value()
                        && cmp_logical == *plan.default_raw;
                    if (!matches_default) {
                        const size_t wire_start = row_scratch.size();
                        if (plan.field->type == String) {
                            write_string_cell(row_scratch, logical, delim, c == 0, col_count == 1, true, plan.has_default);
                        } else if (is_compact_num) {
                            row_scratch.append(cmp_logical);
                        } else {
                            row_scratch.append(logical);
                        }
                        const size_t wire_len = row_scratch.size() - wire_start;
                        if (options.enable_repeat_marker && r > 0 && wire_len > 1
                            && same_as_prev(r, c, false, sv)) {
                            row_scratch.resize(wire_start);
                            row_scratch.push_back('^');
                        }
                    }
                }
            }

            cell_lens[c] = row_scratch.size() - cell_starts[c];
            if (cell_lens[c] > 0) {
                last_non_empty = static_cast<int64_t>(c);
            }
        }

        // Flush encoded row
        const size_t emit_count = options.omit_trailing_defaults
            ? static_cast<size_t>(last_non_empty + 1)
            : col_count;

        if (emit_count == 0) {
            if (col_count >= 2) {
                out.push_back(delim);
            } else if (plans[0].has_default) {
                if (!plans[0].default_raw.has_value()) { // NOSONAR
                    out.push_back('_');
                } else {
                    write_string_cell(out, *plans[0].default_raw, delim, true, true, true, true);
                }
            } else {
                out.append("\"\"", 2);
            }
            out.push_back('\n');
            continue;
        }

        for (size_t c = 0; c < emit_count; ++c) {
            if (c > 0) {
                out.push_back(delim);
            }
            if (cell_lens[c] > 0) {
                out.append(row_scratch.data() + cell_starts[c], cell_lens[c]);
            }
        }
        out.push_back('\n');
    }

    if (options.include_terminator) {
        out.push_back('~');
    }
    return out;
}

} // namespace

// ============================================================================
// AxonParser public API
// ============================================================================

FastParseResult AxonParser::parse_fast(std::string_view input, bool strict) {
    FastParseResult result;
    SchemaMap legacy_schemas;
    std::string scratch;
    scratch.reserve(128);

    size_t pos = 0;
    std::string_view line;
    while (read_next_raw_line(input, pos, line)) {
        const auto trimmed = trim_sv(line);
        if (trimmed.empty()) {
            continue;
        }

        if (trimmed.starts_with("@schema") && (trimmed.size() == 7 || is_ascii_space(trimmed[7]))) {
            Schema schema = parse_legacy_schema(input, pos, trimmed, strict);
            legacy_schemas[schema.name] = schema;
            result.schemas.push_back(std::move(schema));
        } else if (trimmed.starts_with("@data") && (trimmed.size() == 5 || is_ascii_space(trimmed[5]))) {
            Schema schema = resolve_legacy_data_header(trimmed, legacy_schemas, strict);
            FastDataBlock block;
            block.schema_name = schema.name;
            block.schema = schema;
            parse_block_rows_fast(input, pos, schema, block, true, strict, scratch);
            result.data_blocks.push_back(std::move(block));
        } else if (looks_like_compact_header(trimmed)) {
            Schema schema = parse_compact_header(trimmed, strict);
            FastDataBlock block;
            block.schema_name = schema.name;
            block.schema = schema;
            parse_block_rows_fast(input, pos, schema, block, false, strict, scratch);
            result.schemas.push_back(std::move(schema));
            result.data_blocks.push_back(std::move(block));
        }
    }

    return result;
}

ParseResult AxonParser::parse(std::string_view input, bool strict) {
    FastParseResult fast = parse_fast(input, strict);
    ParseResult result;
    result.schemas = std::move(fast.schemas);
    result.data_blocks.reserve(fast.data_blocks.size());
    for (const auto& fb : fast.data_blocks) {
        result.data_blocks.push_back(fb.to_data_block());
    }
    return result;
}

// ============================================================================
// AxonSerializer public API
// ============================================================================

std::string AxonSerializer::serialize(
    const Schema& schema,
    const std::vector<std::map<std::string, AxonValue>>& rows,
    const SerializerOptions& options
) {
    const FastDataBlock fb = FastDataBlock::from_rows(schema, rows);
    return serialize_v1_impl(schema, fb.row_count, fb.cells, options);
}

std::string AxonSerializer::serialize(
    const Schema& schema,
    const FastDataBlock& block,
    const SerializerOptions& options
) {
    return serialize_v1_impl(schema, block.row_count, block.cells, options);
}

std::string AxonSerializer::serialize_compact_llm(
    const Schema& schema,
    const std::vector<std::map<std::string, AxonValue>>& rows,
    const SerializerOptions& options
) {
    const FastDataBlock fb = FastDataBlock::from_rows(schema, rows);
    return serialize_v2_impl(schema, fb.row_count, fb.cells, options);
}

std::string AxonSerializer::serialize_compact_llm(
    const Schema& schema,
    const FastDataBlock& block,
    const SerializerOptions& options
) {
    return serialize_v2_impl(schema, block.row_count, block.cells, options);
}

} // namespace axon
