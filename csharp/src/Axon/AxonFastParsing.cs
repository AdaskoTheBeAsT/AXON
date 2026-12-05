using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Axon;

/// <summary>
/// High-performance, validated span parsers for AXON primitive values using SWAR and date-tick caching.
/// </summary>
internal static class AxonFastParsing
{
    [ThreadStatic]
    private static int _cachedYear;

    [ThreadStatic]
    private static int _cachedMonth;

    [ThreadStatic]
    private static int _cachedDay;

    [ThreadStatic]
    private static long _cachedDayTicks;

    private static ReadOnlySpan<int> DaysToMonth365 => [0, 31, 59, 90, 120, 151, 181, 212, 243, 273, 304, 334, 365];

    private static ReadOnlySpan<int> DaysToMonth366 => [0, 31, 60, 91, 121, 152, 182, 213, 244, 274, 305, 335, 366];

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseInt64(ReadOnlySpan<char> s, out long value)
    {
        if (!TryConsumeSign(s, out var start, out var negative))
        {
            value = 0;
            return false;
        }

        if (s.Length - start > 18)
        {
            return long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        if (!TryParseUnsignedSwar64(ref MemoryMarshal.GetReference(s), start, s.Length, out var acc))
        {
            value = 0;
            return false;
        }

        value = negative ? -acc : acc;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseInt32(ReadOnlySpan<char> s, out int value)
    {
        if (!TryConsumeSign(s, out var start, out var negative))
        {
            value = 0;
            return false;
        }

        if (s.Length - start > 9)
        {
            return int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        if (!TryParseUnsignedSwar32(ref MemoryMarshal.GetReference(s), start, s.Length, out var acc))
        {
            value = 0;
            return false;
        }

        value = negative ? -acc : acc;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseUInt64(ReadOnlySpan<char> s, out ulong value) =>
        ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseUInt32(ReadOnlySpan<char> s, out uint value) =>
        uint.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseBoolean(ReadOnlySpan<char> s, bool strict, out bool value)
    {
        if (s.Length == 1)
        {
            switch (s[0])
            {
                case '1':
                case '+':
                    value = true;
                    return true;
                case '0':
                case '-':
                    value = false;
                    return true;
                default:
                    value = false;
                    return !strict;
            }
        }

        if (!strict)
        {
            if (s.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                value = true;
                return true;
            }

            if (s.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                value = false;
                return true;
            }

            value = s.Length > 0 && s[0] is '1' or '+';
            return true;
        }

        value = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseDouble(ReadOnlySpan<char> s, out double value)
    {
#if NET11_0_OR_GREATER
        if (s.Length >= 3 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X'))
        {
            return double.TryParse(s, NumberStyles.HexFloat, CultureInfo.InvariantCulture, out value);
        }

        if (s.Length >= 4 && (s[0] == '-' || s[0] == '+') && s[1] == '0' && (s[2] == 'x' || s[2] == 'X'))
        {
            return double.TryParse(s, NumberStyles.HexFloat | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
#endif
        return double.TryParse(s, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseFloat(ReadOnlySpan<char> s, out float value)
    {
#if NET11_0_OR_GREATER
        if (s.Length >= 3 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X'))
        {
            return float.TryParse(s, NumberStyles.HexFloat, CultureInfo.InvariantCulture, out value);
        }

        if (s.Length >= 4 && (s[0] == '-' || s[0] == '+') && s[1] == '0' && (s[2] == 'x' || s[2] == 'X'))
        {
            return float.TryParse(s, NumberStyles.HexFloat | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
#endif
        return float.TryParse(s, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseHalf(ReadOnlySpan<char> s, out Half value)
    {
#if NET11_0_OR_GREATER
        if (s.Length >= 3 && s[0] == '0' && (s[1] == 'x' || s[1] == 'X'))
        {
            return Half.TryParse(s, NumberStyles.HexFloat, CultureInfo.InvariantCulture, out value);
        }

        if (s.Length >= 4 && (s[0] == '-' || s[0] == '+') && s[1] == '0' && (s[2] == 'x' || s[2] == 'X'))
        {
            return Half.TryParse(s, NumberStyles.HexFloat | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
#endif
        return Half.TryParse(s, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseDecimal(ReadOnlySpan<char> s, out decimal value)
    {
        var len = s.Length;
        if (len == 0)
        {
            value = 0m;
            return false;
        }

        ref var src = ref MemoryMarshal.GetReference(s);
        var d0 = (uint)(src - '0');
        if (d0 <= 9u && len <= 19)
        {
            if (len >= 4
                && Unsafe.Add(ref src, len - 3) == '.'
                && TryParseUnsignedScale2Decimal(ref src, len, d0, out value))
            {
                return true;
            }

            return TryParseDecimalGeneral(s, ref src, start: 0, negative: false, out value);
        }

        return TryParseDecimalSignedOrFallback(s, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseTimestamp(ReadOnlySpan<char> s, DateTime? baseDate, out DateTime value)
    {
        if (baseDate.HasValue && TryParseRelativeOrCompactTimestamp(s, baseDate.Value, out value))
        {
            return true;
        }

        if (TryParseIso8601Fast(s, out value))
        {
            return true;
        }

        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseDateTimeOffset(ReadOnlySpan<char> s, DateTime? baseDate, out DateTimeOffset value)
    {
        if (baseDate.HasValue && TryParseRelativeOrCompactTimestamp(s, baseDate.Value, out var dt))
        {
            value = new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
            return true;
        }

        if (TryParseIso8601Fast(s, out var fastDt) && fastDt.Kind == DateTimeKind.Utc)
        {
            value = new DateTimeOffset(fastDt, TimeSpan.Zero);
            return true;
        }

        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseIso8601Fast(ReadOnlySpan<char> s, out DateTime value)
    {
        // Fast path for yyyy-MM-ddTHH:mm:ss[.<1..7 digits>][Z]
        var len = s.Length;
        if (len < 19 || len > 28)
        {
            value = default;
            return false;
        }

        ref var r = ref MemoryMarshal.GetReference(s);
        if (Unsafe.Add(ref r, 4) != '-'
            || Unsafe.Add(ref r, 7) != '-'
            || (Unsafe.Add(ref r, 10) != 'T' && Unsafe.Add(ref r, 10) != 't' && Unsafe.Add(ref r, 10) != ' ')
            || Unsafe.Add(ref r, 13) != ':'
            || Unsafe.Add(ref r, 16) != ':')
        {
            value = default;
            return false;
        }

        if (!TryRead4DigitsSwar(ref r, 0, out var year)
            || !TryRead2DigitsSwar(ref r, 5, out var month)
            || !TryRead2DigitsSwar(ref r, 8, out var day)
            || !TryRead2DigitsSwar(ref r, 11, out var hour)
            || !TryRead2DigitsSwar(ref r, 14, out var minute)
            || !TryRead2DigitsSwar(ref r, 17, out var second))
        {
            value = default;
            return false;
        }

        if (!TryParseIso8601Tail(ref r, len, out var extraTicks, out var kind)
            || (uint)(year - 1) >= 9999u
            || (uint)(month - 1) >= 12u
            || (uint)(day - 1) >= 31u
            || (uint)hour >= 24u
            || (uint)minute >= 60u
            || (uint)second >= 60u)
        {
            value = default;
            return false;
        }

        if (!TryComputeDateTicks(year, month, day, out var dayTicks))
        {
            value = default;
            return false;
        }

        var timeTicks = ((hour * 3600L) + (minute * 60L) + second) * TimeSpan.TicksPerSecond;
        value = new DateTime(dayTicks + timeTicks + extraTicks, kind);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseBaseDate(ReadOnlySpan<char> s, out DateTime baseDate)
    {
        if (s.Length == 6
            && TryRead2DigitsSwar(ref MemoryMarshal.GetReference(s), 0, out var yy)
            && TryRead2DigitsSwar(ref MemoryMarshal.GetReference(s), 2, out var mm)
            && TryRead2DigitsSwar(ref MemoryMarshal.GetReference(s), 4, out var dd)
            && mm is >= 1 and <= 12
            && dd >= 1
            && TryComputeDateTicks(2000 + yy, mm, dd, out var ticks6))
        {
            baseDate = new DateTime(ticks6, DateTimeKind.Utc);
            return true;
        }

        if (s.Length == 8
            && TryRead4DigitsSwar(ref MemoryMarshal.GetReference(s), 0, out var yyyy)
            && TryRead2DigitsSwar(ref MemoryMarshal.GetReference(s), 4, out var m8)
            && TryRead2DigitsSwar(ref MemoryMarshal.GetReference(s), 6, out var d8)
            && m8 is >= 1 and <= 12
            && d8 >= 1
            && TryComputeDateTicks(yyyy, m8, d8, out var ticks8))
        {
            baseDate = new DateTime(ticks8, DateTimeKind.Utc);
            return true;
        }

        baseDate = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryComputeDateTicks(int year, int month, int day, out long dayTicks)
    {
        if (year == _cachedYear && month == _cachedMonth && day == _cachedDay && _cachedYear != 0)
        {
            dayTicks = _cachedDayTicks;
            return true;
        }

        var isLeap = (year & 3) == 0 && (year % 100 != 0 || year % 400 == 0);
        var daysTable = isLeap ? DaysToMonth366 : DaysToMonth365;
        var daysInMonth = daysTable[month] - daysTable[month - 1];
        if (day < 1 || day > daysInMonth)
        {
            dayTicks = 0L;
            return false;
        }

        var y = year - 1;
        var totalDays = (y * 365) + (y / 4) - (y / 100) + (y / 400) + daysTable[month - 1] + day - 1;
        dayTicks = totalDays * TimeSpan.TicksPerDay;
        _cachedYear = year;
        _cachedMonth = month;
        _cachedDay = day;
        _cachedDayTicks = dayTicks;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseIso8601Tail(ref char r, int len, out long extraTicks, out DateTimeKind kind)
    {
        extraTicks = 0L;
        kind = DateTimeKind.Unspecified;
        var pos = 19;

        if (pos < len && Unsafe.Add(ref r, pos) == '.')
        {
            pos++;
            var scale = 1_000_000L;
            var fracCount = 0;
            while (pos < len && fracCount < 7)
            {
                var d = (uint)(Unsafe.Add(ref r, pos) - '0');
                if (d > 9u)
                {
                    break;
                }

                extraTicks += d * scale;
                scale /= 10L;
                pos++;
                fracCount++;
            }

            if (fracCount == 0)
            {
                return false;
            }
        }

        if (pos < len)
        {
            var tail = Unsafe.Add(ref r, pos);
            if ((tail == 'Z' || tail == 'z') && pos + 1 == len)
            {
                kind = DateTimeKind.Utc;
                return true;
            }

            return false;
        }

        return true;
    }

    private static bool TryParseRelativeOrCompactTimestamp(ReadOnlySpan<char> s, DateTime baseDate, out DateTime value)
    {
        if (s.IsEmpty)
        {
            value = default;
            return false;
        }

        var plusIdx = s.IndexOf('+');
        if (plusIdx > 0
            && TryParseInt32(s[..plusIdx], out var dayPart)
            && TryParseInt64(s[(plusIdx + 1)..], out var secPart))
        {
            value = baseDate.AddDays(dayPart).AddSeconds(secPart);
            return true;
        }

        if (TryParseInt32(s, out var days))
        {
            if (s.Length == 6 && s[0] != '-' && TryParseBaseDate(s, out var compactDate))
            {
                value = compactDate;
                return true;
            }

            value = baseDate.AddDays(days);
            return true;
        }

        if (s.Length == 12)
        {
            ref var r = ref MemoryMarshal.GetReference(s);
            if (TryRead2DigitsSwar(ref r, 0, out var yy)
                && TryRead2DigitsSwar(ref r, 2, out var mm)
                && TryRead2DigitsSwar(ref r, 4, out var dd)
                && TryRead2DigitsSwar(ref r, 6, out var hh)
                && TryRead2DigitsSwar(ref r, 8, out var mi)
                && TryRead2DigitsSwar(ref r, 10, out var ss)
                && mm is >= 1 and <= 12
                && hh < 24 && mi < 60 && ss < 60
                && TryComputeDateTicks(2000 + yy, mm, dd, out var dayTicks))
            {
                var timeTicks = ((hh * 3600L) + (mi * 60L) + ss) * TimeSpan.TicksPerSecond;
                value = new DateTime(dayTicks + timeTicks, DateTimeKind.Utc);
                return true;
            }
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryRead2DigitsSwar(ref char r, int offset, out int value)
    {
        if (BitConverter.IsLittleEndian)
        {
            // Load 2 UTF-16 chars as uint32: low 16 bits = d0, high 16 bits = d1
            var raw = Unsafe.ReadUnaligned<uint>(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref r, offset)));
            var diff = raw - 0x0030_0030u;
            var check = (diff + 0x0006_0006u) | diff;
            if ((check & 0xFFF0_FFF0u) != 0u)
            {
                value = 0;
                return false;
            }

            value = ((int)(diff & 0xFFFFu) * 10) + (int)(diff >> 16);
            return true;
        }

        var d0 = (uint)(Unsafe.Add(ref r, offset) - '0');
        var d1 = (uint)(Unsafe.Add(ref r, offset + 1) - '0');
        if (d0 > 9u || d1 > 9u)
        {
            value = 0;
            return false;
        }

        value = (int)((d0 * 10u) + d1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseUnsignedScale2Decimal(ref char src, int len, uint d0, out decimal value)
    {
        var intEnd = len - 3;
        ulong acc = d0;
        for (var i = 1; i < intEnd; i++)
        {
            var d = (uint)(Unsafe.Add(ref src, i) - '0');
            if (d > 9u)
            {
                value = 0m;
                return false;
            }

            acc = (acc * 10UL) + d;
        }

        var f1 = (uint)(Unsafe.Add(ref src, len - 2) - '0');
        var f2 = (uint)(Unsafe.Add(ref src, len - 1) - '0');
        if (f1 > 9u || f2 > 9u)
        {
            value = 0m;
            return false;
        }

        value = AxonFastParsingUtf8.MakeDecimal((acc * 100UL) + (f1 * 10UL) + f2, 0u, negative: false, scale: 2);
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseDecimalSignedOrFallback(ReadOnlySpan<char> s, out decimal value)
    {
        if (!TryConsumeSign(s, out var start, out var negative))
        {
            value = 0m;
            return false;
        }

        if (s.Length - start > 19)
        {
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        return TryParseDecimalGeneral(s, ref MemoryMarshal.GetReference(s), start, negative, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseDecimalGeneral(ReadOnlySpan<char> s, ref char src, int start, bool negative, out decimal value)
    {
        var len = s.Length;
        ulong acc = 0UL;
        var digits = 0;
        var dotPos = -1;

        for (var i = start; i < len; i++)
        {
            var c = Unsafe.Add(ref src, i);
            var d = (uint)(c - '0');
            if (d <= 9u)
            {
                acc = (acc * 10UL) + d;
                digits++;
            }
            else if (c == '.' && dotPos < 0)
            {
                dotPos = i;
            }
            else
            {
                return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
            }
        }

        if (digits == 0 || digits > 18)
        {
            return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        var scale = dotPos >= 0 ? len - dotPos - 1 : 0;
        value = AxonFastParsingUtf8.MakeDecimal(acc, 0u, negative, scale);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryConsumeSign(ReadOnlySpan<char> s, out int start, out bool negative)
    {
        var len = s.Length;
        if (len == 0)
        {
            start = 0;
            negative = false;
            return false;
        }

        var first = MemoryMarshal.GetReference(s);
        if (first == '-')
        {
            negative = true;
            start = 1;
            return len > 1;
        }

        negative = false;
        if (first == '+')
        {
            start = 1;
            return len > 1;
        }

        start = 0;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseUnsignedSwar64(ref char r, int i, int len, out long acc)
    {
        acc = 0L;
        while (i + 4 <= len)
        {
            if (!TryRead4DigitsSwar(ref r, i, out var chunk))
            {
                return false;
            }

            acc = (acc * 10000L) + chunk;
            i += 4;
        }

        while (i < len)
        {
            var d = (uint)(Unsafe.Add(ref r, i) - '0');
            if (d > 9u)
            {
                return false;
            }

            acc = (acc * 10L) + d;
            i++;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseUnsignedSwar32(ref char r, int i, int len, out int acc)
    {
        acc = 0;
        while (i + 4 <= len)
        {
            if (!TryRead4DigitsSwar(ref r, i, out var chunk))
            {
                return false;
            }

            acc = (acc * 10000) + chunk;
            i += 4;
        }

        while (i < len)
        {
            var d = (uint)(Unsafe.Add(ref r, i) - '0');
            if (d > 9u)
            {
                return false;
            }

            acc = (acc * 10) + (int)d;
            i++;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryRead4DigitsSwar(ref char r, int offset, out int value)
    {
        if (BitConverter.IsLittleEndian)
        {
            // Load 4 UTF-16 chars as uint64: lanes 0..3 = d0..d3
            var raw = Unsafe.ReadUnaligned<ulong>(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref r, offset)));
            var diff = raw - 0x0030_0030_0030_0030UL;
            var check = (diff + 0x0006_0006_0006_0006UL) | diff;
            if ((check & 0xFFF0_FFF0_FFF0_FFF0UL) != 0UL)
            {
                value = 0;
                return false;
            }

            var d0 = (int)(diff & 0xFFFFUL);
            var d1 = (int)((diff >> 16) & 0xFFFFUL);
            var d2 = (int)((diff >> 32) & 0xFFFFUL);
            var d3 = (int)(diff >> 48);
            value = (d0 * 1000) + (d1 * 100) + (d2 * 10) + d3;
            return true;
        }

        var c0 = (uint)(Unsafe.Add(ref r, offset) - '0');
        var c1 = (uint)(Unsafe.Add(ref r, offset + 1) - '0');
        var c2 = (uint)(Unsafe.Add(ref r, offset + 2) - '0');
        var c3 = (uint)(Unsafe.Add(ref r, offset + 3) - '0');
        if (c0 > 9u || c1 > 9u || c2 > 9u || c3 > 9u)
        {
            value = 0;
            return false;
        }

        value = (int)((c0 * 1000u) + (c1 * 100u) + (c2 * 10u) + c3);
        return true;
    }
}
