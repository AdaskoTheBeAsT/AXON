using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Axon;

/// <summary>
/// High-performance, validated UTF-8 span parsers using 8-byte/4-byte SWAR integer parsing,
/// civil-date tick caching, and .NET 11 hex-float support.
/// </summary>
internal static class AxonFastParsingUtf8
{
    private const NumberStyles FloatStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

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
    public static bool TryParseInt64(ReadOnlySpan<byte> s, out long value)
    {
        if (!TryConsumeSign(s, out var start, out var negative))
        {
            value = 0;
            return false;
        }

        if (s.Length - start > 18)
        {
            return Utf8Parser.TryParse(s, out value, out var consumed) && consumed == s.Length;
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
    public static bool TryParseInt32(ReadOnlySpan<byte> s, out int value)
    {
        if (!TryConsumeSign(s, out var start, out var negative))
        {
            value = 0;
            return false;
        }

        if (s.Length - start > 9)
        {
            return Utf8Parser.TryParse(s, out value, out var consumed) && consumed == s.Length;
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
    public static bool TryParseUInt32(ReadOnlySpan<byte> s, out uint value) =>
        Utf8Parser.TryParse(s, out value, out var consumed) && consumed == s.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseUInt64(ReadOnlySpan<byte> s, out ulong value) =>
        Utf8Parser.TryParse(s, out value, out var consumed) && consumed == s.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseDecimal(ReadOnlySpan<byte> s, out decimal value)
    {
        var len = s.Length;
        if (len == 0)
        {
            value = 0m;
            return false;
        }

        ref var src = ref MemoryMarshal.GetReference(s);
        var d0 = (uint)(src - (byte)'0');
        if (d0 <= 9u && len <= 19)
        {
            if (len >= 4
                && Unsafe.Add(ref src, len - 3) == (byte)'.'
                && TryParseUnsignedScale2DecimalUtf8(ref src, start: 0, len, d0, out value))
            {
                return true;
            }

            return TryParseDecimalGeneralUtf8(s, ref src, start: 0, negative: false, out value);
        }

        return TryParseDecimalSignedOrFallbackUtf8(s, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseInt32Fast(ref byte src, int start, int len, out int value)
    {
        if (len <= 0)
        {
            value = 0;
            return false;
        }

        var b0 = Unsafe.Add(ref src, start);
        var d0 = (uint)(b0 - (byte)'0');
        if (d0 <= 9u && len <= 9)
        {
            var acc = (int)d0;
            for (var i = 1; i < len; i++)
            {
                var d = (uint)(Unsafe.Add(ref src, start + i) - (byte)'0');
                if (d > 9u)
                {
                    value = 0;
                    return false;
                }

                acc = (acc * 10) + (int)d;
            }

            value = acc;
            return true;
        }

        return TryParseInt32(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseInt64Fast(ref byte src, int start, int len, out long value)
    {
        if (len <= 0)
        {
            value = 0;
            return false;
        }

        var b0 = Unsafe.Add(ref src, start);
        var d0 = (uint)(b0 - (byte)'0');
        if (d0 <= 9u && len <= 18)
        {
            long acc = d0;
            for (var i = 1; i < len; i++)
            {
                var d = (uint)(Unsafe.Add(ref src, start + i) - (byte)'0');
                if (d > 9u)
                {
                    value = 0;
                    return false;
                }

                acc = (acc * 10L) + d;
            }

            value = acc;
            return true;
        }

        return TryParseInt64(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseDecimalFast(ref byte src, int start, int len, out decimal value)
    {
        if (len <= 0)
        {
            value = 0m;
            return false;
        }

        var b0 = Unsafe.Add(ref src, start);
        var d0 = (uint)(b0 - (byte)'0');
        if (d0 <= 9u && len <= 19)
        {
            if (len >= 4
                && Unsafe.Add(ref src, start + len - 3) == (byte)'.'
                && TryParseUnsignedScale2DecimalUtf8(ref src, start, len, d0, out value))
            {
                return true;
            }

            return TryParseUnsignedDecimalGeneral(ref src, start, len, d0, out value);
        }

        return TryParseDecimal(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseBoolFast(ref byte src, int start, int len, out bool value)
    {
        if (len == 1)
        {
            var b = Unsafe.Add(ref src, start);
            if (b == (byte)'1')
            {
                value = true;
                return true;
            }

            if (b == (byte)'0')
            {
                value = false;
                return true;
            }
        }

        return TryParseBoolean(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), strict: true, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal MakeDecimal(ulong lo64, uint hi32, bool negative, int scale)
    {
        if (BitConverter.IsLittleEndian)
        {
            AxonDecimalRaw raw = default;
            raw.Flags = (scale << 16) | (negative ? int.MinValue : 0);
            raw.Hi32 = hi32;
            raw.Lo64 = lo64;
            return Unsafe.As<AxonDecimalRaw, decimal>(ref raw);
        }

        return new decimal((int)(uint)lo64, (int)(uint)(lo64 >> 32), (int)hi32, negative, (byte)scale);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseDouble(ReadOnlySpan<byte> s, out double value)
    {
#if NET11_0_OR_GREATER
        if (IsHexFloatLiteral(s))
        {
            return double.TryParse(s, NumberStyles.HexFloat | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
#endif
        return double.TryParse(s, FloatStyles, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseFloat(ReadOnlySpan<byte> s, out float value)
    {
#if NET11_0_OR_GREATER
        if (IsHexFloatLiteral(s))
        {
            return float.TryParse(s, NumberStyles.HexFloat | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
#endif
        return float.TryParse(s, FloatStyles, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseHalf(ReadOnlySpan<byte> s, out Half value)
    {
#if NET11_0_OR_GREATER
        if (IsHexFloatLiteral(s))
        {
            return Half.TryParse(s, NumberStyles.HexFloat | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
#endif
        return Half.TryParse(s, FloatStyles, CultureInfo.InvariantCulture, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseBoolean(ReadOnlySpan<byte> s, bool strict, out bool value)
    {
        if (s.Length == 1)
        {
            var b = s[0];
            if (b is (byte)'1' or (byte)'T' or (byte)'t')
            {
                value = true;
                return true;
            }

            if (b is (byte)'0' or (byte)'F' or (byte)'f')
            {
                value = false;
                return true;
            }
        }

        if (s.SequenceEqual("true"u8) || s.SequenceEqual("TRUE"u8) || s.SequenceEqual("True"u8))
        {
            value = true;
            return true;
        }

        if (s.SequenceEqual("false"u8) || s.SequenceEqual("FALSE"u8) || s.SequenceEqual("False"u8))
        {
            value = false;
            return true;
        }

        value = false;
        return !strict;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseTimestamp(ReadOnlySpan<byte> s, DateTime? baseDate, out DateTime value)
    {
        if (baseDate.HasValue && TryParseRelativeTimestamp(s, baseDate.Value, out value))
        {
            return true;
        }

        if (TryParseIso8601Fast(s, out value))
        {
            return true;
        }

        return TryParseTimestampFallback(s, baseDate, out value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryParseDateTimeOffset(ReadOnlySpan<byte> s, DateTime? baseDate, out DateTimeOffset value)
    {
        if (baseDate.HasValue && TryParseRelativeTimestamp(s, baseDate.Value, out var relDt))
        {
            value = new DateTimeOffset(DateTime.SpecifyKind(relDt, DateTimeKind.Utc), TimeSpan.Zero);
            return true;
        }

        if (TryParseIso8601Fast(s, out var dt) && s[^1] == (byte)'Z')
        {
            value = new DateTimeOffset(dt, TimeSpan.Zero);
            return true;
        }

        if (Utf8Parser.TryParse(s, out value, out var consumed, 'O') && consumed == s.Length)
        {
            return true;
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryParseIso8601Fast(ReadOnlySpan<byte> s, out DateTime value)
    {
        var len = s.Length;
        if (len < 10)
        {
            value = default;
            return false;
        }

        ref var r = ref MemoryMarshal.GetReference(s);
        if (Unsafe.Add(ref r, 4) != (byte)'-' || Unsafe.Add(ref r, 7) != (byte)'-')
        {
            value = default;
            return false;
        }

        if (!TryRead4DigitsSwar(ref r, 0, out var year)
            || !TryRead2Digits(ref r, 5, out var month)
            || !TryRead2Digits(ref r, 8, out var day)
            || !TryComputeDateTicks(year, month, day, out var dateTicks))
        {
            value = default;
            return false;
        }

        if (len == 10)
        {
            value = new DateTime(dateTicks, DateTimeKind.Unspecified);
            return true;
        }

        return TryParseIso8601TimePart(s, ref r, dateTicks, out value);
    }

#if NET11_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsHexFloatLiteral(ReadOnlySpan<byte> s)
    {
        var offset = (s.Length > 0 && s[0] is (byte)'-' or (byte)'+') ? 1 : 0;
        return s.Length - offset >= 3 && s[offset] == (byte)'0' && s[offset + 1] is (byte)'x' or (byte)'X';
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseUnsignedScale2DecimalUtf8(ref byte src, int start, int len, uint d0, out decimal value)
    {
        var intEnd = len - 3;
        ulong acc = d0;
        for (var i = 1; i < intEnd; i++)
        {
            var d = (uint)(Unsafe.Add(ref src, start + i) - (byte)'0');
            if (d > 9u)
            {
                value = 0m;
                return false;
            }

            acc = (acc * 10ul) + d;
        }

        var f1 = (uint)(Unsafe.Add(ref src, start + len - 2) - (byte)'0');
        var f2 = (uint)(Unsafe.Add(ref src, start + len - 1) - (byte)'0');
        if (f1 > 9u || f2 > 9u)
        {
            value = 0m;
            return false;
        }

        value = MakeDecimal((acc * 100ul) + (f1 * 10ul) + f2, 0u, negative: false, scale: 2);
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseDecimalSignedOrFallbackUtf8(ReadOnlySpan<byte> s, out decimal value)
    {
        if (!TryConsumeSign(s, out var start, out var negative))
        {
            value = 0m;
            return false;
        }

        if (s.Length - start > 19)
        {
            // Allow 29 digits plus a decimal point. Short integer parts use the framework parser.
            if (s.Length - start <= 30 && BitConverter.IsLittleEndian
                && s[start] != (byte)'.' && s[start + 1] != (byte)'.'
                && TryParseLongDecimalUtf8(s, start, negative, out value))
            {
                return true;
            }

            return decimal.TryParse(s, FloatStyles, CultureInfo.InvariantCulture, out value);
        }

        return TryParseDecimalGeneralUtf8(s, ref MemoryMarshal.GetReference(s), start, negative, out value);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseLongDecimalUtf8(ReadOnlySpan<byte> s, int start, bool negative, out decimal value)
    {
        value = default;
        ref var src = ref MemoryMarshal.GetReference(s);
        if (!TryRead8DigitsSwar(ref src, start, out var first) || !TryRead8DigitsSwar(ref src, start + 8, out var second))
        {
            return false;
        }

        var leading = ((ulong)first * 100_000_000UL) + (uint)second;
        ulong trailing = 0;
        ulong power = 1;
        var dotPos = -1;
        for (var i = start + 16; i < s.Length; i++)
        {
            var b = s[i];
            var digit = (uint)(b - (byte)'0');
            if (digit <= 9u)
            {
                trailing = (trailing * 10UL) + digit;
                power *= 10UL;
            }
            else if (b == (byte)'.' && dotPos < 0)
            {
                dotPos = i;
            }
            else
            {
                return false;
            }
        }

        var coefficient = ((UInt128)leading * power) + trailing;
        var high = (ulong)(coefficient >> 64);
        if (high > uint.MaxValue)
        {
            // Let the framework handle coefficients that need scale reduction or overflow handling.
            return false;
        }

        var scale = dotPos < 0 ? 0 : s.Length - dotPos - 1;
        value = MakeDecimal((ulong)coefficient, (uint)high, negative, scale);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseDecimalGeneralUtf8(ReadOnlySpan<byte> s, ref byte src, int start, bool negative, out decimal value)
    {
        var len = s.Length;
        ulong acc = 0ul;
        var digits = 0;
        var dotPos = -1;

        for (var i = start; i < len; i++)
        {
            var b = Unsafe.Add(ref src, i);
            var d = (uint)(b - (byte)'0');
            if (d <= 9u)
            {
                acc = (acc * 10ul) + d;
                digits++;
            }
            else if (b == (byte)'.' && dotPos < 0)
            {
                dotPos = i;
            }
            else
            {
                return decimal.TryParse(s, FloatStyles, CultureInfo.InvariantCulture, out value);
            }
        }

        if (digits == 0 || digits > 18)
        {
            return decimal.TryParse(s, FloatStyles, CultureInfo.InvariantCulture, out value);
        }

        var scale = dotPos >= 0 ? len - dotPos - 1 : 0;
        value = MakeDecimal(acc, 0u, negative, scale);
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryParseUnsignedDecimalGeneral(ref byte src, int start, int len, uint d0, out decimal value)
    {
        ulong acc = d0;
        var digits = 1;
        var dotPos = -1;
        for (var i = 1; i < len; i++)
        {
            var b = Unsafe.Add(ref src, start + i);
            var d = (uint)(b - (byte)'0');
            if (d <= 9u)
            {
                acc = (acc * 10ul) + d;
                digits++;
            }
            else if (b == (byte)'.' && dotPos < 0)
            {
                dotPos = i;
            }
            else
            {
                return TryParseDecimal(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
            }
        }

        if (digits <= 18)
        {
            var scale = dotPos >= 0 ? len - dotPos - 1 : 0;
            value = MakeDecimal(acc, 0u, negative: false, scale);
            return true;
        }

        return TryParseDecimal(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    private static bool TryParseTimestampFallback(ReadOnlySpan<byte> s, DateTime? baseDate, out DateTime value)
    {
        if (s.Length <= 64)
        {
            Span<char> chars = stackalloc char[64];
            for (var i = 0; i < s.Length; i++)
            {
                chars[i] = (char)s[i];
            }

            return AxonFastParsing.TryParseTimestamp(chars[..s.Length], baseDate, out value);
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseIso8601TimePart(ReadOnlySpan<byte> s, ref byte r, long dateTicks, out DateTime value)
    {
        var len = s.Length;
        var sep = Unsafe.Add(ref r, 10);
        if (len < 19 || (sep != (byte)'T' && sep != (byte)' ') || Unsafe.Add(ref r, 13) != (byte)':' || Unsafe.Add(ref r, 16) != (byte)':')
        {
            value = default;
            return false;
        }

        if (!TryRead2Digits(ref r, 11, out var hour) || hour > 23
            || !TryRead2Digits(ref r, 14, out var minute) || minute > 59
            || !TryRead2Digits(ref r, 17, out var second) || second > 59)
        {
            value = default;
            return false;
        }

        var idx = 19;
        var fractionTicks = 0L;
        if (idx < len && Unsafe.Add(ref r, idx) == (byte)'.' && !TryParseFractionalTicks(ref r, len, ref idx, out fractionTicks))
        {
            value = default;
            return false;
        }

        var totalTicks = dateTicks
            + (hour * TimeSpan.TicksPerHour)
            + (minute * TimeSpan.TicksPerMinute)
            + (second * TimeSpan.TicksPerSecond)
            + fractionTicks;

        if (idx == len)
        {
            value = new DateTime(totalTicks, DateTimeKind.Unspecified);
            return true;
        }

        if (idx == len - 1 && Unsafe.Add(ref r, idx) == (byte)'Z')
        {
            value = new DateTime(totalTicks, DateTimeKind.Utc);
            return true;
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseFractionalTicks(ref byte r, int len, ref int idx, out long fractionTicks)
    {
        idx++;
        var scale = 1_000_000L;
        fractionTicks = 0L;
        var digitCount = 0;

        while (idx < len)
        {
            var d = (uint)(Unsafe.Add(ref r, idx) - (byte)'0');
            if (d > 9u)
            {
                break;
            }

            if (scale > 0)
            {
                fractionTicks += d * scale;
                scale /= 10;
            }

            digitCount++;
            idx++;
        }

        return digitCount > 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseRelativeTimestamp(ReadOnlySpan<byte> s, DateTime baseDate, out DateTime value)
    {
        if (s.IsEmpty || s[0] < (byte)'0' || s[0] > (byte)'9')
        {
            value = default;
            return false;
        }

        var plusIdx = s.IndexOf((byte)'+');
        if (plusIdx < 0)
        {
            if (TryParseInt64(s, out var days))
            {
                value = DateTime.SpecifyKind(baseDate.Date.AddDays(days), DateTimeKind.Utc);
                return true;
            }

            value = default;
            return false;
        }

        if (TryParseInt64(s[..plusIdx], out var d) && TryParseInt64(s[(plusIdx + 1)..], out var sec))
        {
            value = DateTime.SpecifyKind(baseDate.Date.AddDays(d).AddSeconds(sec), DateTimeKind.Utc);
            return true;
        }

        value = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryConsumeSign(ReadOnlySpan<byte> s, out int start, out bool negative)
    {
        var len = s.Length;
        if (len == 0)
        {
            start = 0;
            negative = false;
            return false;
        }

        var first = MemoryMarshal.GetReference(s);
        if (first == (byte)'-')
        {
            negative = true;
            start = 1;
            return len > 1;
        }

        negative = false;
        if (first == (byte)'+')
        {
            start = 1;
            return len > 1;
        }

        start = 0;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryParseUnsignedSwar64(ref byte r, int i, int len, out long acc)
    {
        acc = 0L;
        while (i + 8 <= len)
        {
            if (!TryRead8DigitsSwar(ref r, i, out var chunk8))
            {
                return false;
            }

            acc = (acc * 100_000_000L) + chunk8;
            i += 8;
        }

        if (i + 4 <= len)
        {
            if (!TryRead4DigitsSwar(ref r, i, out var chunk4))
            {
                return false;
            }

            acc = (acc * 10000L) + chunk4;
            i += 4;
        }

        while (i < len)
        {
            var d = (uint)(Unsafe.Add(ref r, i) - (byte)'0');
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
    private static bool TryParseUnsignedSwar32(ref byte r, int i, int len, out int acc)
    {
        acc = 0;
        if (i + 8 <= len)
        {
            if (!TryRead8DigitsSwar(ref r, i, out var chunk8))
            {
                return false;
            }

            acc = chunk8;
            i += 8;
        }
        else if (i + 4 <= len)
        {
            if (!TryRead4DigitsSwar(ref r, i, out var chunk4))
            {
                return false;
            }

            acc = chunk4;
            i += 4;
        }

        while (i < len)
        {
            var d = (uint)(Unsafe.Add(ref r, i) - (byte)'0');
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
    private static bool TryRead8DigitsSwar(ref byte r, int offset, out int value)
    {
        if (BitConverter.IsLittleEndian)
        {
            var raw = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref r, offset));
            var check = ((raw & 0xF0F0_F0F0_F0F0_F0F0UL) ^ 0x3030_3030_3030_3030UL)
                | (((raw + 0x0606_0606_0606_0606UL) & 0xF0F0_F0F0_F0F0_F0F0UL) ^ 0x3030_3030_3030_3030UL);
            if (check != 0UL)
            {
                value = 0;
                return false;
            }

            var d = raw - 0x3030_3030_3030_3030UL;
            d = ((d * 10UL) + (d >> 8)) & 0x00FF_00FF_00FF_00FFUL;
            d = ((d * 100UL) + (d >> 16)) & 0x0000_FFFF_0000_FFFFUL;
            value = (int)(((d * 10000UL) + (d >> 32)) & 0xFFFF_FFFFUL);
            return true;
        }

        if (TryRead4DigitsSwar(ref r, offset, out var hi) && TryRead4DigitsSwar(ref r, offset + 4, out var lo))
        {
            value = (hi * 10000) + lo;
            return true;
        }

        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryRead4DigitsSwar(ref byte r, int offset, out int value)
    {
        if (BitConverter.IsLittleEndian)
        {
            var raw = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref r, offset));
            var check = ((raw & 0xF0F0_F0F0u) ^ 0x3030_3030u)
                | (((raw + 0x0606_0606u) & 0xF0F0_F0F0u) ^ 0x3030_3030u);
            if (check != 0u)
            {
                value = 0;
                return false;
            }

            var d = raw - 0x3030_3030u;
            d = ((d * 10u) + (d >> 8)) & 0x00FF_00FFu;
            value = (int)(((d * 100u) + (d >> 16)) & 0xFFFFu);
            return true;
        }

        var d0 = (uint)(Unsafe.Add(ref r, offset) - (byte)'0');
        var d1 = (uint)(Unsafe.Add(ref r, offset + 1) - (byte)'0');
        var d2 = (uint)(Unsafe.Add(ref r, offset + 2) - (byte)'0');
        var d3 = (uint)(Unsafe.Add(ref r, offset + 3) - (byte)'0');
        if (d0 > 9u || d1 > 9u || d2 > 9u || d3 > 9u)
        {
            value = 0;
            return false;
        }

        value = (int)((d0 * 1000u) + (d1 * 100u) + (d2 * 10u) + d3);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryRead2Digits(ref byte r, int offset, out int value)
    {
        var d0 = (uint)(Unsafe.Add(ref r, offset) - (byte)'0');
        var d1 = (uint)(Unsafe.Add(ref r, offset + 1) - (byte)'0');
        if (d0 > 9u || d1 > 9u)
        {
            value = 0;
            return false;
        }

        value = (int)((d0 * 10u) + d1);
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryComputeDateTicks(int year, int month, int day, out long ticks)
    {
        if (year == _cachedYear && month == _cachedMonth && day == _cachedDay && _cachedDayTicks != 0)
        {
            ticks = _cachedDayTicks;
            return true;
        }

        if ((uint)(year - 1) > 9998u || (uint)(month - 1) > 11u)
        {
            ticks = 0;
            return false;
        }

        var isLeap = (year % 4 == 0) && ((year % 100 != 0) || (year % 400 == 0));
        var daysTable = isLeap ? DaysToMonth366 : DaysToMonth365;
        var daysInMonth = daysTable[month] - daysTable[month - 1];
        if ((uint)(day - 1) >= (uint)daysInMonth)
        {
            ticks = 0;
            return false;
        }

        var y = year - 1;
        var n = (y * 365) + (y / 4) - (y / 100) + (y / 400) + daysTable[month - 1] + day - 1;
        ticks = n * TimeSpan.TicksPerDay;
        _cachedYear = year;
        _cachedMonth = month;
        _cachedDay = day;
        _cachedDayTicks = ticks;
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct AxonDecimalRaw
    {
        public int Flags;
        public uint Hi32;
        public ulong Lo64;
    }
}
