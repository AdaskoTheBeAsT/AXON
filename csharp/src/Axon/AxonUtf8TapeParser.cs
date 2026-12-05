using System.Buffers.Text;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

/// <summary>
/// High-performance field parsing helpers invoked by source-generated SIMD offset-tape deserializers.
/// Any non-trivial field (null sentinel in strict non-nullable column, malformed literal, overflow) returns
/// <c>false</c> so the caller hands off cleanly at the exact row offset to <see cref="AxonUtf8RowReader"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class AxonUtf8TapeParser
{
    /// <summary>
    /// Checks if <paramref name="pos"/> is positioned at a compact block terminator (<c>~</c>) line,
    /// advancing <paramref name="pos"/> past the terminator line if matched.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="len">Total byte length of the UTF-8 input span.</param>
    /// <param name="pos">Current byte offset, updated past the terminator line when returning <c>true</c>.</param>
    /// <returns><c>true</c> if a compact block terminator was consumed; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryConsumeCompactBlockEnd(ref byte src, int len, ref int pos)
    {
        var p = pos;
        if (p >= len || Unsafe.Add(ref src, p) != (byte)'~')
        {
            return false;
        }

        var next = p + 1;
        if (next == len)
        {
            pos = len;
            return true;
        }

        var b1 = Unsafe.Add(ref src, next);
        if (b1 == (byte)'\n')
        {
            pos = next + 1;
            return true;
        }

        if (b1 == (byte)'\r')
        {
            pos = (next + 1 < len && Unsafe.Add(ref src, next + 1) == (byte)'\n') ? next + 2 : next + 1;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Reads a non-null <see cref="Utf8String"/> field from the SIMD offset tape.
    /// </summary>
    /// <param name="memory">Optional backing memory for zero-copy slicing.</param>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed UTF-8 string.</param>
    /// <returns><c>true</c> on clean fast-path parse; <c>false</c> to hand off to <see cref="AxonUtf8RowReader"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadUtf8String(ReadOnlyMemory<byte> memory, ref byte src, int start, int len, out Utf8String value)
    {
        if (len == 0)
        {
            value = Utf8String.Empty;
            return true;
        }

        if (len == 1 && Unsafe.Add(ref src, start) == (byte)'_')
        {
            value = default;
            return false;
        }

        value = !memory.IsEmpty
            ? new Utf8String(memory.Slice(start, len))
            : new Utf8String(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len));
        return true;
    }

    /// <summary>
    /// Reads a nullable <see cref="Utf8String"/> field from the SIMD offset tape.
    /// </summary>
    /// <param name="memory">Optional backing memory for zero-copy slicing.</param>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable UTF-8 string.</param>
    /// <returns><c>true</c> on clean fast-path parse; <c>false</c> to hand off.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableUtf8String(ReadOnlyMemory<byte> memory, ref byte src, int start, int len, bool schemaNullable, bool strict, out Utf8String? value)
    {
        if (len == 0)
        {
            value = Utf8String.Empty;
            return true;
        }

        if (len == 1 && Unsafe.Add(ref src, start) == (byte)'_')
        {
            if (strict && !schemaNullable)
            {
                value = null;
                return false;
            }

            value = null;
            return true;
        }

        value = !memory.IsEmpty
            ? new Utf8String(memory.Slice(start, len))
            : new Utf8String(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len));
        return true;
    }

    /// <summary>
    /// Reads a CLR <see cref="string"/> field from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="stringCache">Optional string deduplication cache.</param>
    /// <param name="value">The decoded string or <c>null</c>.</param>
    /// <returns><c>true</c> on clean fast-path parse; <c>false</c> to hand off.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadString(ref byte src, int start, int len, bool schemaNullable, bool strict, AxonStringCache? stringCache, out string? value)
    {
        if (len == 0)
        {
            value = string.Empty;
            return true;
        }

        if (len == 1 && Unsafe.Add(ref src, start) == (byte)'_')
        {
            if (strict && !schemaNullable)
            {
                value = null;
                return false;
            }

            value = null;
            return true;
        }

        var span = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len);
        value = stringCache is not null ? stringCache.GetOrAddUtf8(span) : Encoding.UTF8.GetString(span);
        return true;
    }

    /// <summary>
    /// Reads a 32-bit signed integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed integer.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadInt32(ref byte src, int start, int len, out int value) =>
        AxonFastParsingUtf8.TryParseInt32Fast(ref src, start, len, out value);

    /// <summary>
    /// Reads a nullable 32-bit signed integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable integer.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableInt32(ref byte src, int start, int len, bool schemaNullable, bool strict, out int? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseInt32Fast(ref src, start, len, out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads a 64-bit signed integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed integer.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadInt64(ref byte src, int start, int len, out long value) =>
        AxonFastParsingUtf8.TryParseInt64Fast(ref src, start, len, out value);

    /// <summary>
    /// Reads a nullable 64-bit signed integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable integer.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableInt64(ref byte src, int start, int len, bool schemaNullable, bool strict, out long? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseInt64Fast(ref src, start, len, out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads a 16-bit signed integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadInt16(ref byte src, int start, int len, out short value)
    {
        if (AxonFastParsingUtf8.TryParseInt32Fast(ref src, start, len, out var v) && v is >= short.MinValue and <= short.MaxValue)
        {
            value = (short)v;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Reads an unsigned byte from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadByte(ref byte src, int start, int len, out byte value)
    {
        if (AxonFastParsingUtf8.TryParseInt32Fast(ref src, start, len, out var v) && (uint)v <= byte.MaxValue)
        {
            value = (byte)v;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Reads a signed byte from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadSByte(ref byte src, int start, int len, out sbyte value)
    {
        if (AxonFastParsingUtf8.TryParseInt32Fast(ref src, start, len, out var v) && v is >= sbyte.MinValue and <= sbyte.MaxValue)
        {
            value = (sbyte)v;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Reads a 16-bit unsigned integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadUInt16(ref byte src, int start, int len, out ushort value)
    {
        if (AxonFastParsingUtf8.TryParseInt32Fast(ref src, start, len, out var v) && (uint)v <= ushort.MaxValue)
        {
            value = (ushort)v;
            return true;
        }

        value = 0;
        return false;
    }

    /// <summary>
    /// Reads a 32-bit unsigned integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadUInt32(ref byte src, int start, int len, out uint value)
    {
        if (len <= 0)
        {
            value = 0u;
            return false;
        }

        return AxonFastParsingUtf8.TryParseUInt32(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    /// <summary>
    /// Reads a 64-bit unsigned integer from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadUInt64(ref byte src, int start, int len, out ulong value)
    {
        if (len <= 0)
        {
            value = 0ul;
            return false;
        }

        return AxonFastParsingUtf8.TryParseUInt64(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    /// <summary>
    /// Reads a <see cref="decimal"/> from the SIMD offset tape using direct <c>DecimalRaw</c> construction.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed decimal value.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadDecimal(ref byte src, int start, int len, out decimal value) =>
        AxonFastParsingUtf8.TryParseDecimalFast(ref src, start, len, out value);

    /// <summary>
    /// Reads a nullable <see cref="decimal"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable decimal.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableDecimal(ref byte src, int start, int len, bool schemaNullable, bool strict, out decimal? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseDecimalFast(ref src, start, len, out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads a <see cref="double"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed double.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadDouble(ref byte src, int start, int len, out double value)
    {
        if (len <= 0)
        {
            value = 0d;
            return false;
        }

        return AxonFastParsingUtf8.TryParseDouble(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    /// <summary>
    /// Reads a nullable <see cref="double"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable double.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableDouble(ref byte src, int start, int len, bool schemaNullable, bool strict, out double? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseDouble(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads a <see cref="float"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed float.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadFloat(ref byte src, int start, int len, out float value)
    {
        if (len <= 0)
        {
            value = 0f;
            return false;
        }

        return AxonFastParsingUtf8.TryParseFloat(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    /// <summary>
    /// Reads a nullable <see cref="float"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable float.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableFloat(ref byte src, int start, int len, bool schemaNullable, bool strict, out float? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseFloat(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads a <see cref="bool"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed boolean.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadBool(ref byte src, int start, int len, out bool value) =>
        AxonFastParsingUtf8.TryParseBoolFast(ref src, start, len, out value);

    /// <summary>
    /// Reads a nullable <see cref="bool"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable boolean.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableBool(ref byte src, int start, int len, bool schemaNullable, bool strict, out bool? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseBoolFast(ref src, start, len, out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads an ISO-8601 <see cref="DateTime"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed timestamp.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadDateTime(ref byte src, int start, int len, out DateTime value)
    {
        if (len <= 0)
        {
            value = default;
            return false;
        }

        return AxonFastParsingUtf8.TryParseIso8601Fast(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out value);
    }

    /// <summary>
    /// Reads a nullable ISO-8601 <see cref="DateTime"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable timestamp.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableDateTime(ref byte src, int start, int len, bool schemaNullable, bool strict, out DateTime? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        if (AxonFastParsingUtf8.TryParseIso8601Fast(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len), out var v))
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>
    /// Reads a <see cref="Guid"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="value">The parsed GUID.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadGuid(ref byte src, int start, int len, out Guid value)
    {
        if (len <= 0)
        {
            value = Guid.Empty;
            return false;
        }

        var span = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len);
        return Utf8Parser.TryParse(span, out value, out var consumed) && consumed == len;
    }

    /// <summary>
    /// Reads a nullable <see cref="Guid"/> from the SIMD offset tape.
    /// </summary>
    /// <param name="src">Reference to the start of the UTF-8 input span.</param>
    /// <param name="start">Field start byte offset.</param>
    /// <param name="len">Field byte length.</param>
    /// <param name="schemaNullable">Whether schema allows null.</param>
    /// <param name="strict">Whether strict validation is enabled.</param>
    /// <param name="value">The parsed nullable GUID.</param>
    /// <returns><c>true</c> if parsed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryReadNullableGuid(ref byte src, int start, int len, bool schemaNullable, bool strict, out Guid? value)
    {
        if (IsNullOrEmpty(ref src, start, len))
        {
            value = null;
            return !strict || schemaNullable;
        }

        var span = MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), len);
        if (Utf8Parser.TryParse(span, out Guid v, out var consumed) && consumed == len)
        {
            value = v;
            return true;
        }

        value = null;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNullOrEmpty(ref byte src, int start, int len) =>
        len == 0 || (len == 1 && Unsafe.Add(ref src, start) == (byte)'_');
}
