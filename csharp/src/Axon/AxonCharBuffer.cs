using System.Buffers;
#if NET11_0_OR_GREATER
using System.Buffers.Text;
#endif
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace Axon;

/// <summary>
/// Pooled, zero-boxing character buffer writer used by AXON serializers and source-generated codecs.
/// </summary>
public sealed class AxonCharBuffer : IDisposable
{
    private const string Digits00To99 =
        "00010203040506070809" +
        "10111213141516171819" +
        "20212223242526272829" +
        "30313233343536373839" +
        "40414243444546474849" +
        "50515253545556575859" +
        "60616263646566676869" +
        "70717273747576777879" +
        "80818283848586878889" +
        "90919293949596979899";

    private static readonly SearchValues<char> EscapePipe = SearchValues.Create("|\\\n\r\t\"");
    private static readonly SearchValues<char> EscapeComma = SearchValues.Create(",\\\n\r\t\"");
    private static readonly SearchValues<char> EscapeTab = SearchValues.Create("\t\\\n\r\"");

    private char[] _buffer;
    private int _pos;

    /// <summary>
    /// Initializes a new instance of the <see cref="AxonCharBuffer"/> class.
    /// </summary>
    /// <param name="initialCapacity">The initial rented buffer capacity in characters.</param>
    public AxonCharBuffer(int initialCapacity = 4096)
    {
        _buffer = ArrayPool<char>.Shared.Rent(Math.Max(256, initialCapacity));
        _pos = 0;
    }

    /// <summary>
    /// Gets the current number of written characters.
    /// </summary>
    public int Length => _pos;

    /// <summary>
    /// Gets the written character span.
    /// </summary>
    public ReadOnlySpan<char> WrittenSpan => _buffer.AsSpan(0, _pos);

    /// <summary>
    /// Gets or sets a value indicating whether floating-point numbers are formatted as exact IEEE-754 hex floats (on .NET 11+).
    /// </summary>
    public bool UseHexFloat { get; set; }

    /// <summary>
    /// Appends a single character.
    /// </summary>
    /// <param name="c">The character to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteChar(char c)
    {
        if (_pos >= _buffer.Length)
        {
            Grow(1);
        }

        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = c;
    }

    /// <summary>
    /// Appends the AXON null sentinel (<c>_</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNull() => WriteChar('_');

    /// <summary>
    /// Appends an unescaped raw string.
    /// </summary>
    /// <param name="value">The raw string to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteRaw(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return;
        }

        WriteRaw(value.AsSpan());
    }

    /// <summary>
    /// Appends an unescaped character span.
    /// </summary>
    /// <param name="span">The character span to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteRaw(ReadOnlySpan<char> span)
    {
        var len = span.Length;
        if (len == 0)
        {
            return;
        }

        if (_pos + len > _buffer.Length)
        {
            Grow(len);
        }

        span.CopyTo(_buffer.AsSpan(_pos));
        _pos += len;
    }

    /// <summary>
    /// Writes a compact AXON block header with a pre-baked fields suffix.
    /// </summary>
    /// <param name="name">The schema/block name.</param>
    /// <param name="count">The row count.</param>
    /// <param name="delimiter">The row field delimiter.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="fieldsSuffix">The pre-formatted <c>(field:T,...)\n</c> suffix.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteHeader(string name, int count, char delimiter, DateTime? baseDate, string fieldsSuffix)
    {
        WriteChar('`');
        WriteRaw(name);
        WriteChar('[');
        WriteInt32(count);

        if (delimiter != '|')
        {
            WriteChar(delimiter);
        }

        if (baseDate.HasValue)
        {
            WriteChar('@');
            WriteCompactDate(baseDate.Value);
        }

        WriteChar(']');
        WriteRaw(fieldsSuffix);
    }

    /// <summary>
    /// Ensures at least <paramref name="required"/> additional characters fit in the rented buffer.
    /// </summary>
    /// <param name="required">The required additional capacity in characters.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureCapacity(int required)
    {
        if (_pos + required > _buffer.Length)
        {
            Grow(required);
        }
    }

    /// <summary>
    /// Appends a single character assuming capacity was already reserved via <see cref="EnsureCapacity"/>.
    /// </summary>
    /// <param name="c">The character to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteCharUnchecked(char c) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = c;

    /// <summary>
    /// Appends the AXON null sentinel (<c>_</c>) assuming capacity was already reserved.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullUnchecked() =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = '_';

    /// <summary>
    /// Appends a boolean (<c>1</c> or <c>0</c>) assuming capacity was already reserved.
    /// </summary>
    /// <param name="value">The boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBoolUnchecked(bool value) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = value ? '1' : '0';

    /// <summary>
    /// Appends a nullable boolean assuming capacity was already reserved.
    /// </summary>
    /// <param name="value">The nullable boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableBoolUnchecked(bool? value)
    {
        if (!value.HasValue)
        {
            WriteNullUnchecked();
            return;
        }

        WriteBoolUnchecked(value.Value);
    }

    /// <summary>
    /// Writes a 32-bit signed integer assuming at least 11 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteInt32Unchecked(int value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        if ((uint)value < 10u)
        {
            dst = (char)('0' + value);
            _pos++;
            return;
        }

        if ((uint)value < 100u)
        {
            Write2Digits(ref dst, 0, value);
            _pos += 2;
            return;
        }

        var written = 0;
        uint uval;
#pragma warning disable S2583 // Negative values wrap above 100u under the unsigned fast-path checks above.
        if (value < 0)
#pragma warning restore S2583
        {
            dst = '-';
            written = 1;
            uval = unchecked((uint)(0 - value));
        }
        else
        {
            uval = (uint)value;
        }

        _pos += written + WriteUInt32Core(ref Unsafe.Add(ref dst, written), uval);
    }

    /// <summary>
    /// Writes a nullable 32-bit signed integer assuming at least 11 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The nullable integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt32Unchecked(int? value)
    {
        if (value.HasValue)
        {
            WriteInt32Unchecked(value.Value);
        }
        else
        {
            WriteNullUnchecked();
        }
    }

    /// <summary>
    /// Writes a 64-bit signed integer assuming at least 20 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteInt64Unchecked(long value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        if ((ulong)value < 10UL)
        {
            dst = (char)('0' + (int)value);
            _pos++;
            return;
        }

        var written = 0;
        ulong uval;
#pragma warning disable S2583 // Negative values wrap above 10UL under the unsigned fast-path check above.
        if (value < 0)
#pragma warning restore S2583
        {
            dst = '-';
            written = 1;
            uval = unchecked((ulong)(0L - value));
        }
        else
        {
            uval = (ulong)value;
        }

        _pos += written + WriteUInt64Core(ref Unsafe.Add(ref dst, written), uval);
    }

    /// <summary>
    /// Writes a nullable 64-bit signed integer assuming at least 20 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The nullable 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt64Unchecked(long? value)
    {
        if (value.HasValue)
        {
            WriteInt64Unchecked(value.Value);
        }
        else
        {
            WriteNullUnchecked();
        }
    }

    /// <summary>
    /// Writes a 32-bit unsigned integer assuming at least 10 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The unsigned integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt32Unchecked(uint value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        _pos += WriteUInt32Core(ref dst, value);
    }

    /// <summary>
    /// Writes a 64-bit unsigned integer assuming at least 20 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The unsigned 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt64Unchecked(ulong value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        _pos += WriteUInt64Core(ref dst, value);
    }

    /// <summary>
    /// Writes an exact <see cref="decimal"/> assuming at least 32 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The decimal value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteDecimalUnchecked(decimal value)
    {
        if (!TryReadFastDecimalParts(value, out var flags, out var mantissa))
        {
            WriteDecimalFallback(value);
            return;
        }

        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        _pos += WriteDecimalFastCore(ref dst, flags, mantissa);
    }

    /// <summary>
    /// Writes a nullable <see cref="decimal"/> assuming at least 32 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The nullable decimal value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDecimalUnchecked(decimal? value)
    {
        if (value.HasValue)
        {
            WriteDecimalUnchecked(value.Value);
        }
        else
        {
            WriteNullUnchecked();
        }
    }

    /// <summary>
    /// Writes a <see cref="DateTime"/> assuming at least 28 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The timestamp value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteDateTimeUnchecked(DateTime value)
    {
        var dt = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        var written = FormatIso8601Core(dt, ref dst);
        if (dt.Kind == DateTimeKind.Utc)
        {
            Unsafe.Add(ref dst, written++) = 'Z';
        }

        _pos += written;
    }

    /// <summary>
    /// Writes a nullable <see cref="DateTime"/> assuming at least 28 characters of capacity were already reserved.
    /// </summary>
    /// <param name="value">The nullable timestamp value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateTimeUnchecked(DateTime? value)
    {
        if (value.HasValue)
        {
            WriteDateTimeUnchecked(value.Value);
        }
        else
        {
            WriteNullUnchecked();
        }
    }

    /// <summary>
    /// Writes a nullable or escaped AXON string value using a single-pass fused SIMD scan-and-copy fast path.
    /// </summary>
    /// <param name="value">The string value to write.</param>
    /// <param name="delimiter">The active field delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    /// <param name="isOnlyField"><c>true</c> if the schema has only a single column.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteString(string? value, char delimiter, bool isFirstField, bool isOnlyField = false)
    {
        if (value is null)
        {
            WriteChar('_');
            return;
        }

        var len = value.Length;
        if (len == 0)
        {
            if (isOnlyField)
            {
                EnsureCapacity(2);
                WriteCharUnchecked('"');
                WriteCharUnchecked('"');
            }

            return;
        }

        var span = value.AsSpan();
        if (NeedsQuoting(span, isFirstField))
        {
            WriteEscapedSlow(span, delimiter, quote: true);
            return;
        }

        EnsureCapacity(len);
        if (TryWriteCleanStringSimd(span, delimiter))
        {
            return;
        }

        WriteEscapedSlow(span, delimiter, quote: false);
    }

    /// <summary>
    /// Writes a <see cref="Utf8String"/> value into this UTF-16 buffer.
    /// </summary>
    /// <param name="value">The UTF-8 string value to write.</param>
    /// <param name="delimiter">The active field delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    /// <param name="isOnlyField"><c>true</c> if the schema has only a single column.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUtf8String(Utf8String value, char delimiter, bool isFirstField, bool isOnlyField = false)
    {
        if (value.IsEmpty)
        {
            if (isOnlyField)
            {
                EnsureCapacity(2);
                WriteCharUnchecked('"');
                WriteCharUnchecked('"');
            }

            return;
        }

        WriteString(value.ToString(), delimiter, isFirstField, isOnlyField);
    }

    /// <summary>
    /// Writes a nullable <see cref="Utf8String"/> value into this UTF-16 buffer.
    /// </summary>
    /// <param name="value">The nullable UTF-8 string value to write.</param>
    /// <param name="delimiter">The active field delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    /// <param name="isOnlyField"><c>true</c> if the schema has only a single column.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUtf8String(Utf8String? value, char delimiter, bool isFirstField, bool isOnlyField = false)
    {
        if (!value.HasValue)
        {
            WriteChar('_');
            return;
        }

        WriteUtf8String(value.Value, delimiter, isFirstField, isOnlyField);
    }

    /// <summary>
    /// Writes a <see cref="byte"/> array as Base64 without intermediate string allocations.
    /// </summary>
    /// <param name="value">The byte array value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBytes(byte[]? value)
    {
        if (value is null)
        {
            WriteChar('_');
            return;
        }

        if (value.Length == 0)
        {
            return;
        }

        var needed = ((value.Length + 2) / 3) * 4;
        EnsureCapacity(needed);
#if NET11_0_OR_GREATER
        var written = Base64.EncodeToChars(value.AsSpan(), _buffer.AsSpan(_pos));
        _pos += written;
#else
        Convert.TryToBase64Chars(value.AsSpan(), _buffer.AsSpan(_pos), out var written);
        _pos += written;
#endif
    }

    /// <summary>
    /// Writes a 32-bit signed integer.
    /// </summary>
    /// <param name="value">The integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteInt32(int value)
    {
        EnsureCapacity(11);
        WriteInt32Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 32-bit signed integer.
    /// </summary>
    /// <param name="value">The nullable integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt32(int? value)
    {
        if (value.HasValue)
        {
            WriteInt32(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a 64-bit signed integer.
    /// </summary>
    /// <param name="value">The 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteInt64(long value)
    {
        EnsureCapacity(20);
        WriteInt64Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 64-bit signed integer.
    /// </summary>
    /// <param name="value">The nullable 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt64(long? value)
    {
        if (value.HasValue)
        {
            WriteInt64(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a 32-bit unsigned integer.
    /// </summary>
    /// <param name="value">The unsigned integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt32(uint value)
    {
        EnsureCapacity(10);
        WriteUInt32Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 32-bit unsigned integer.
    /// </summary>
    /// <param name="value">The nullable unsigned integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUInt32(uint? value)
    {
        if (value.HasValue)
        {
            WriteUInt32(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a 64-bit unsigned integer.
    /// </summary>
    /// <param name="value">The unsigned 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt64(ulong value)
    {
        EnsureCapacity(20);
        WriteUInt64Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 64-bit unsigned integer.
    /// </summary>
    /// <param name="value">The nullable unsigned 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUInt64(ulong? value)
    {
        if (value.HasValue)
        {
            WriteUInt64(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a 16-bit signed integer.
    /// </summary>
    /// <param name="value">The short value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteInt16(short value) => WriteInt32(value);

    /// <summary>
    /// Writes a nullable 16-bit signed integer.
    /// </summary>
    /// <param name="value">The nullable short value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt16(short? value)
    {
        if (value.HasValue)
        {
            WriteInt32(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a 16-bit unsigned integer.
    /// </summary>
    /// <param name="value">The ushort value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt16(ushort value) => WriteUInt32(value);

    /// <summary>
    /// Writes a nullable 16-bit unsigned integer.
    /// </summary>
    /// <param name="value">The nullable ushort value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUInt16(ushort? value)
    {
        if (value.HasValue)
        {
            WriteUInt32(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes an unsigned byte.
    /// </summary>
    /// <param name="value">The byte value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByte(byte value) => WriteUInt32(value);

    /// <summary>
    /// Writes a nullable unsigned byte.
    /// </summary>
    /// <param name="value">The nullable byte value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableByte(byte? value)
    {
        if (value.HasValue)
        {
            WriteUInt32(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a signed byte.
    /// </summary>
    /// <param name="value">The sbyte value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSByte(sbyte value) => WriteInt32(value);

    /// <summary>
    /// Writes a nullable signed byte.
    /// </summary>
    /// <param name="value">The nullable sbyte value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableSByte(sbyte? value)
    {
        if (value.HasValue)
        {
            WriteInt32(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a lossless shortest-roundtrip IEEE-754 double (<c>G</c>, or <c>x</c> hex float when <see cref="UseHexFloat"/> is enabled on .NET 11+).
    /// </summary>
    /// <param name="value">The double value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDouble(double value)
    {
#if NET11_0_OR_GREATER
        if (UseHexFloat)
        {
            EnsureCapacity(32);
            value.TryFormat(_buffer.AsSpan(_pos), out var hexWritten, "x", CultureInfo.InvariantCulture);
            _pos += hexWritten;
            return;
        }
#endif
        if (value == 0.0)
        {
            WriteChar('0');
            return;
        }

        EnsureCapacity(32);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, "G", CultureInfo.InvariantCulture);
        _pos += written;
    }

    /// <summary>
    /// Writes a nullable double.
    /// </summary>
    /// <param name="value">The nullable double value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDouble(double? value)
    {
        if (value.HasValue)
        {
            WriteDouble(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a lossless shortest-roundtrip single-precision float (<c>G</c>, or <c>x</c> hex float when <see cref="UseHexFloat"/> is enabled on .NET 11+).
    /// </summary>
    /// <param name="value">The float value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat(float value)
    {
#if NET11_0_OR_GREATER
        if (UseHexFloat)
        {
            EnsureCapacity(24);
            value.TryFormat(_buffer.AsSpan(_pos), out var hexWritten, "x", CultureInfo.InvariantCulture);
            _pos += hexWritten;
            return;
        }
#endif
        if (value == 0.0f)
        {
            WriteChar('0');
            return;
        }

        EnsureCapacity(24);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, "G", CultureInfo.InvariantCulture);
        _pos += written;
    }

    /// <summary>
    /// Writes a nullable float.
    /// </summary>
    /// <param name="value">The nullable float value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableFloat(float? value)
    {
        if (value.HasValue)
        {
            WriteFloat(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes an exact decimal number.
    /// </summary>
    /// <param name="value">The decimal value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDecimal(decimal value)
    {
        EnsureCapacity(32);
        WriteDecimalUnchecked(value);
    }

    /// <summary>
    /// Writes a nullable decimal number.
    /// </summary>
    /// <param name="value">The nullable decimal value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDecimal(decimal? value)
    {
        if (value.HasValue)
        {
            WriteDecimal(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a boolean as <c>1</c> or <c>0</c>.
    /// </summary>
    /// <param name="value">The boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBool(bool value) => WriteChar(value ? '1' : '0');

    /// <summary>
    /// Writes a nullable boolean.
    /// </summary>
    /// <param name="value">The nullable boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableBool(bool? value)
    {
        if (value.HasValue)
        {
            WriteChar(value.Value ? '1' : '0');
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="DateTime"/> in compact, lossless ISO-8601 format without trailing fractional zeros.
    /// Preserves <see cref="DateTimeKind.Unspecified"/> without applying local timezone shifts.
    /// </summary>
    /// <param name="value">The timestamp value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteDateTime(DateTime value)
    {
        var dt = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        EnsureCapacity(28);
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        var written = FormatIso8601Core(dt, ref dst);
        if (dt.Kind == DateTimeKind.Utc)
        {
            Unsafe.Add(ref dst, written++) = 'Z';
        }

        _pos += written;
    }

    /// <summary>
    /// Writes a nullable <see cref="DateTime"/>.
    /// </summary>
    /// <param name="value">The nullable timestamp value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateTime(DateTime? value)
    {
        if (value.HasValue)
        {
            WriteDateTime(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="DateTimeOffset"/> in compact lossless ISO-8601 format.
    /// </summary>
    /// <param name="value">The timestamp offset value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDateTimeOffset(DateTimeOffset value)
    {
        if (value.Offset == TimeSpan.Zero)
        {
            WriteDateTime(DateTime.SpecifyKind(value.UtcDateTime, DateTimeKind.Utc));
            return;
        }

        EnsureCapacity(34);
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        var written = FormatIso8601Core(value.DateTime, ref dst);
        var offset = value.Offset;
        Unsafe.Add(ref dst, written++) = offset < TimeSpan.Zero ? '-' : '+';
        var absOffset = offset < TimeSpan.Zero ? offset.Negate() : offset;
        Write2Digits(ref dst, written, absOffset.Hours);
        Unsafe.Add(ref dst, written + 2) = ':';
        Write2Digits(ref dst, written + 3, absOffset.Minutes);
        _pos += written + 5;
    }

    /// <summary>
    /// Writes a nullable <see cref="DateTimeOffset"/>.
    /// </summary>
    /// <param name="value">The nullable timestamp offset value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateTimeOffset(DateTimeOffset? value)
    {
        if (value.HasValue)
        {
            WriteDateTimeOffset(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="DateOnly"/> as <c>yyyy-MM-dd</c>.
    /// </summary>
    /// <param name="value">The date value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDateOnly(DateOnly value)
    {
        EnsureCapacity(10);
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        Write4Digits(ref dst, 0, value.Year);
        Unsafe.Add(ref dst, 4) = '-';
        Write2Digits(ref dst, 5, value.Month);
        Unsafe.Add(ref dst, 7) = '-';
        Write2Digits(ref dst, 8, value.Day);
        _pos += 10;
    }

    /// <summary>
    /// Writes a nullable <see cref="DateOnly"/>.
    /// </summary>
    /// <param name="value">The nullable date value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateOnly(DateOnly? value)
    {
        if (value.HasValue)
        {
            WriteDateOnly(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="TimeOnly"/> value.
    /// </summary>
    /// <param name="value">The time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTimeOnly(TimeOnly value)
    {
        EnsureCapacity(16);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, "O", CultureInfo.InvariantCulture);
        _pos += TrimTrailingZeroFraction(_buffer, _pos, written);
    }

    /// <summary>
    /// Writes a nullable <see cref="TimeOnly"/> value.
    /// </summary>
    /// <param name="value">The nullable time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableTimeOnly(TimeOnly? value)
    {
        if (value.HasValue)
        {
            WriteTimeOnly(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="TimeSpan"/> value.
    /// </summary>
    /// <param name="value">The time span value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTimeSpan(TimeSpan value)
    {
        EnsureCapacity(26);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, "c", CultureInfo.InvariantCulture);
        _pos += written;
    }

    /// <summary>
    /// Writes a nullable <see cref="TimeSpan"/> value.
    /// </summary>
    /// <param name="value">The nullable time span value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableTimeSpan(TimeSpan? value)
    {
        if (value.HasValue)
        {
            WriteTimeSpan(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="Guid"/> value.
    /// </summary>
    /// <param name="value">The GUID value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteGuid(Guid value)
    {
        EnsureCapacity(36);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, "D");
        _pos += written;
    }

    /// <summary>
    /// Writes a nullable <see cref="Guid"/> value.
    /// </summary>
    /// <param name="value">The nullable GUID value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableGuid(Guid? value)
    {
        if (value.HasValue)
        {
            WriteGuid(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="char"/> value, escaping as needed.
    /// </summary>
    /// <param name="value">The char value.</param>
    /// <param name="delimiter">The active delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteCharValue(char value, char delimiter, bool isFirstField)
    {
        Span<char> tmp = [value];
        var needsQuotes = NeedsQuoting(tmp, isFirstField);
        if (!needsQuotes && tmp.IndexOfAny(GetEscapeSet(delimiter)) < 0)
        {
            WriteChar(value);
            return;
        }

        WriteEscapedSlow(tmp, delimiter, needsQuotes);
    }

    /// <summary>
    /// Writes a nullable <see cref="char"/> value.
    /// </summary>
    /// <param name="value">The nullable char value.</param>
    /// <param name="delimiter">The active delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableCharValue(char? value, char delimiter, bool isFirstField)
    {
        if (value.HasValue)
        {
            WriteCharValue(value.Value, delimiter, isFirstField);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes an enum value by name.
    /// </summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="value">The enum value.</param>
    /// <param name="delimiter">The active delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteEnum<TEnum>(TEnum value, char delimiter, bool isFirstField)
        where TEnum : struct, Enum
    {
        WriteString(value.ToString(), delimiter, isFirstField);
    }

    /// <summary>
    /// Writes a nullable enum value by name.
    /// </summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="value">The nullable enum value.</param>
    /// <param name="delimiter">The active delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableEnum<TEnum>(TEnum? value, char delimiter, bool isFirstField)
        where TEnum : struct, Enum
    {
        if (value.HasValue)
        {
            WriteString(value.Value.ToString(), delimiter, isFirstField);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a <see cref="Uri"/> value.
    /// </summary>
    /// <param name="value">The URI value.</param>
    /// <param name="delimiter">The active delimiter.</param>
    /// <param name="isFirstField"><c>true</c> if this is the first column of the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUri(Uri? value, char delimiter, bool isFirstField) =>
        WriteString(value?.OriginalString, delimiter, isFirstField);

    /// <summary>
    /// Writes a <see cref="Half"/> floating-point value.
    /// </summary>
    /// <param name="value">The half value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteHalf(Half value)
    {
#if NET11_0_OR_GREATER
        EnsureCapacity(24);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, UseHexFloat ? "x" : "G", CultureInfo.InvariantCulture);
        _pos += written;
#else
        WriteFloat((float)value);
#endif
    }

    /// <summary>
    /// Writes a nullable <see cref="Half"/> floating-point value.
    /// </summary>
    /// <param name="value">The nullable half value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableHalf(Half? value)
    {
        if (value.HasValue)
        {
            WriteHalf(value.Value);
        }
        else
        {
            WriteChar('_');
        }
    }

    /// <summary>
    /// Writes a compact lossless double (strips leading zero on <c>(-1, 1)</c> without zeroing small values).
    /// </summary>
    /// <param name="value">The double value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteCompactDouble(double value)
    {
        if (value == 0.0)
        {
            WriteChar('0');
            return;
        }

        Span<char> tmp = stackalloc char[32];
        value.TryFormat(tmp, out var len, "G", CultureInfo.InvariantCulture);
        WriteTrimmedLeadingZero(tmp[..len]);
    }

    /// <summary>
    /// Writes a compact lossless decimal (strips leading zero on <c>(-1, 1)</c> without zeroing small values).
    /// </summary>
    /// <param name="value">The decimal value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteCompactDecimal(decimal value)
    {
        if (value == 0m)
        {
            WriteChar('0');
            return;
        }

        Span<char> tmp = stackalloc char[32];
        int len;
        if (TryReadFastDecimalParts(value, out var flags, out var mantissa))
        {
            len = WriteDecimalFastCore(ref MemoryMarshal.GetReference(tmp), flags, mantissa);
        }
        else
        {
            value.TryFormat(tmp, out len, "G", CultureInfo.InvariantCulture);
        }

        WriteTrimmedLeadingZero(tmp[..len]);
    }

    /// <summary>
    /// Writes a lossless time-series timestamp relative to <paramref name="baseDate"/>.
    /// </summary>
    /// <param name="value">The timestamp value.</param>
    /// <param name="baseDate">The midnight base date declared in the block header.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTimeSeriesDateTime(DateTime value, DateTime baseDate)
    {
        var dt = value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value;
        var days = (int)(dt.Date - baseDate.Date).TotalDays;
        var subSecondTicks = dt.Ticks % TimeSpan.TicksPerSecond;

        if (subSecondTicks != 0 || days is >= 100_000 or <= -100_000)
        {
            WriteDateTime(dt);
            return;
        }

        if (dt.TimeOfDay == TimeSpan.Zero)
        {
            WriteInt32(days);
            return;
        }

        WriteInt32(days);
        WriteChar('+');
        WriteInt64((long)dt.TimeOfDay.TotalSeconds);
    }

    /// <summary>
    /// Writes a compact 6-digit <c>yyMMdd</c> (for years 2000..2099) or 8-digit <c>yyyyMMdd</c> date.
    /// </summary>
    /// <param name="dt">The date value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteCompactDate(DateTime dt)
    {
        if (dt.Year is >= 2000 and <= 2099)
        {
            EnsureCapacity(6);
            ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
            Write2Digits(ref dst, 0, dt.Year - 2000);
            Write2Digits(ref dst, 2, dt.Month);
            Write2Digits(ref dst, 4, dt.Day);
            _pos += 6;
            return;
        }

        EnsureCapacity(8);
        ref var dst8 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        Write4Digits(ref dst8, 0, dt.Year);
        Write2Digits(ref dst8, 4, dt.Month);
        Write2Digits(ref dst8, 6, dt.Day);
        _pos += 8;
    }

    /// <summary>
    /// Appends the written buffer to a <see cref="StringBuilder"/>.
    /// </summary>
    /// <param name="sb">The destination <see cref="StringBuilder"/>.</param>
    public void CopyTo(StringBuilder sb)
    {
        if (_pos > 0)
        {
            sb.Append(_buffer, 0, _pos);
        }
    }

    /// <summary>
    /// Encodes the written characters as UTF-8 into an <see cref="IBufferWriter{T}"/>.
    /// </summary>
    /// <param name="destination">The UTF-8 destination buffer writer.</param>
    public void CopyToUtf8(IBufferWriter<byte> destination)
    {
        if (_pos == 0)
        {
            return;
        }

        var span = WrittenSpan;
        var byteCount = Encoding.UTF8.GetByteCount(span);
        var destSpan = destination.GetSpan(byteCount);
        var written = Encoding.UTF8.GetBytes(span, destSpan);
        destination.Advance(written);
    }

    /// <summary>
    /// Encodes the written characters into a newly allocated UTF-8 byte array.
    /// </summary>
    /// <returns>The UTF-8 encoded byte array.</returns>
    public byte[] ToUtf8Bytes() =>
        _pos == 0 ? [] : Encoding.UTF8.GetBytes(_buffer, 0, _pos);

    /// <summary>
    /// Materializes the written text as a single exact-sized <see cref="string"/>.
    /// </summary>
    /// <returns>The materialized string.</returns>
    public override string ToString() =>
        _pos == 0 ? string.Empty : new string(_buffer, 0, _pos);

    /// <summary>
    /// Returns the rented backing buffer to the shared pool.
    /// </summary>
    public void Dispose()
    {
        var buf = _buffer;
        if (buf.Length > 0)
        {
            _buffer = [];
            ArrayPool<char>.Shared.Return(buf);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Clear() => _pos = 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Truncate(int newLength) => _pos = newLength;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static SearchValues<char> GetEscapeSet(char delimiter) => delimiter switch
    {
        ',' => EscapeComma,
        '\t' => EscapeTab,
        _ => EscapePipe,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool NeedsQuoting(ReadOnlySpan<char> span, bool isFirstField)
    {
        var len = span.Length;
        var first = span[0];
        if (len == 1 && first == '_')
        {
            return true;
        }

        if (char.IsWhiteSpace(first) || char.IsWhiteSpace(span[len - 1]))
        {
            return true;
        }

        if (isFirstField && first is '~' or '`' or '@')
        {
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int FormatIso8601Core(DateTime dt, ref char dst)
    {
        // Single-pass Gregorian date decomposition from ticks (avoids 3x DateTime.GetDatePart calls)
        var ticks = dt.Ticks;
        var totalDays = (int)(ticks / TimeSpan.TicksPerDay);
        var dayTicks = ticks - (totalDays * TimeSpan.TicksPerDay);

        // Hinnant civil-from-days shifted from 0001-01-01 (day 0) to 0000-03-01 epoch
        var z = totalDays + 306;
        var era = z / 146097;
        var doe = z - (era * 146097);
        var yoe = (doe - (doe / 1460) + (doe / 36524) - (doe / 146096)) / 365;
        var year = yoe + (era * 400);
        var doy = doe - ((365 * yoe) + (yoe / 4) - (yoe / 100));
        var mp = ((5 * doy) + 2) / 153;
        var day = doy - (((153 * mp) + 2) / 5) + 1;
        var month = mp < 10 ? mp + 3 : mp - 9;
        if (month <= 2)
        {
            year++;
        }

        var totalSeconds = (int)(dayTicks / TimeSpan.TicksPerSecond);
        var fraction = (int)(dayTicks - (totalSeconds * TimeSpan.TicksPerSecond));
        var hour = totalSeconds / 3600;
        var rem = totalSeconds - (hour * 3600);
        var minute = rem / 60;
        var second = rem - (minute * 60);

        Write4Digits(ref dst, 0, year);
        Unsafe.Add(ref dst, 4) = '-';
        Write2Digits(ref dst, 5, month);
        Unsafe.Add(ref dst, 7) = '-';
        Write2Digits(ref dst, 8, day);
        Unsafe.Add(ref dst, 10) = 'T';
        Write2Digits(ref dst, 11, hour);
        Unsafe.Add(ref dst, 13) = ':';
        Write2Digits(ref dst, 14, minute);
        Unsafe.Add(ref dst, 16) = ':';
        Write2Digits(ref dst, 17, second);

        return fraction == 0 ? 19 : WriteFractionalTicks(ref dst, fraction);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WriteFractionalTicks(ref char dst, int fraction)
    {
        Unsafe.Add(ref dst, 19) = '.';
        var written = 20;
        var divisor = 1_000_000;
        while (fraction > 0)
        {
            var digit = fraction / divisor;
            Unsafe.Add(ref dst, written++) = (char)('0' + digit);
            fraction -= digit * divisor;
            divisor /= 10;
        }

        return written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TrimTrailingZeroFraction(char[] buf, int start, int written)
    {
        var dot = buf.AsSpan(start, written).IndexOf('.');
        if (dot < 0)
        {
            return written;
        }

        var end = written;
        while (end > dot + 1 && buf[start + end - 1] == '0')
        {
            end--;
        }

        if (end == dot + 1)
        {
            end = dot;
        }

        return end;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write2Digits(ref char dst, int offset, int value)
    {
        ref var table = ref MemoryMarshal.GetReference(Digits00To99.AsSpan());
        var pair = Unsafe.ReadUnaligned<uint>(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref table, value * 2)));
        Unsafe.WriteUnaligned(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref dst, offset)), pair);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write4Digits(ref char dst, int offset, int value)
    {
        var hi = (int)(((uint)value * 5243u) >> 19);
        var lo = value - (hi * 100);
        Write2Digits(ref dst, offset, hi);
        Write2Digits(ref dst, offset + 2, lo);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int WriteUInt32Core(ref char dst, uint value)
    {
        if (value < 10u)
        {
            dst = (char)('0' + value);
            return 1;
        }

        if (value < 100u)
        {
            Write2Digits(ref dst, 0, (int)value);
            return 2;
        }

        if (value < 1000u)
        {
            var q = (value * 5243u) >> 19;
            dst = (char)('0' + q);
            Write2Digits(ref dst, 1, (int)(value - (q * 100u)));
            return 3;
        }

        if (value < 10000u)
        {
            Write4Digits(ref dst, 0, (int)value);
            return 4;
        }

        return WriteUInt32General(ref dst, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WriteUInt32General(ref char dst, uint value)
    {
        Span<char> tmp = stackalloc char[10];
        var idx = 10;
        ref var tmpRef = ref MemoryMarshal.GetReference(tmp);
        while (value >= 100u)
        {
            var q = value / 100u;
            var rem = (int)(value - (q * 100u));
            idx -= 2;
            Write2Digits(ref tmpRef, idx, rem);
            value = q;
        }

        if (value >= 10u)
        {
            idx -= 2;
            Write2Digits(ref tmpRef, idx, (int)value);
        }
        else
        {
            Unsafe.Add(ref tmpRef, --idx) = (char)('0' + value);
        }

        var len = 10 - idx;
        Unsafe.CopyBlockUnaligned(
            ref Unsafe.As<char, byte>(ref dst),
            ref Unsafe.As<char, byte>(ref Unsafe.Add(ref tmpRef, idx)),
            (uint)(len * sizeof(char)));
        return len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int WriteUInt64Core(ref char dst, ulong value)
    {
        if (value <= uint.MaxValue)
        {
            return WriteUInt32Core(ref dst, (uint)value);
        }

        return WriteUInt64General(ref dst, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryReadFastDecimalParts(decimal value, out int flags, out ulong mantissa)
    {
        if (BitConverter.IsLittleEndian)
        {
            ref readonly var raw = ref Unsafe.As<decimal, AxonFastParsingUtf8.AxonDecimalRaw>(ref value);
            flags = raw.Flags;
            mantissa = raw.Lo64;
            return raw.Hi32 == 0u;
        }

        return TryReadDecimalPartsBigEndian(value, out flags, out mantissa);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool TryReadDecimalPartsBigEndian(decimal value, out int flags, out ulong mantissa)
    {
        Span<int> bits = stackalloc int[4];
        _ = decimal.GetBits(value, bits);
        flags = bits[3];
        mantissa = ((ulong)(uint)bits[1] << 32) | (uint)bits[0];
        return bits[2] == 0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int WriteDecimalFastCore(ref char dst, int flags, ulong mantissa)
    {
        var scale = (flags >> 16) & 0xFF;
        var written = 0;

        if (flags < 0 && mantissa != 0UL)
        {
            dst = '-';
            written = 1;
            dst = ref Unsafe.Add(ref dst, 1);
        }

        if (scale == 2)
        {
            return written + WriteScale2UInt64(ref dst, mantissa);
        }

        if (scale == 0)
        {
            return written + WriteUInt64Core(ref dst, mantissa);
        }

        return written + WriteScaledUInt64(ref dst, mantissa, scale);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int WriteScale2UInt64(ref char dst, ulong mantissa)
    {
        int intLen;
        int fracPart;
        if (mantissa <= uint.MaxValue)
        {
            var m32 = (uint)mantissa;
            var intPart32 = m32 / 100u;
            fracPart = (int)(m32 - (intPart32 * 100u));
            intLen = WriteUInt32Core(ref dst, intPart32);
        }
        else
        {
            var intPart = mantissa / 100UL;
            fracPart = (int)(mantissa - (intPart * 100UL));
            intLen = WriteUInt64Core(ref dst, intPart);
        }

        Unsafe.Add(ref dst, intLen) = '.';
        Write2Digits(ref dst, intLen + 1, fracPart);
        return intLen + 3;
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static int WriteScaledUInt64(ref char dst, ulong mantissa, int scale)
    {
        Span<char> tmp = stackalloc char[20];
        ref var tmpRef = ref MemoryMarshal.GetReference(tmp);
        var p = 20;
        var value = mantissa;

        while (value >= 100UL)
        {
#if NET11_0_OR_GREATER
            var q = Math.BigMul(value >> 2, 0x28F5_C28F_5C28_F5C3UL, out _) >> 2;
#else
            var q = value / 100UL;
#endif
            var r = (int)(value - (q * 100UL));
            value = q;
            p -= 2;
            Write2Digits(ref tmpRef, p, r);
        }

        if (value >= 10UL)
        {
            p -= 2;
            Write2Digits(ref tmpRef, p, (int)value);
        }
        else
        {
            Unsafe.Add(ref tmpRef, --p) = (char)('0' + (int)value);
        }

        var digitCount = 20 - p;
        if (digitCount > scale)
        {
            var intDigits = digitCount - scale;
            Unsafe.CopyBlockUnaligned(
                ref Unsafe.As<char, byte>(ref dst),
                ref Unsafe.As<char, byte>(ref Unsafe.Add(ref tmpRef, p)),
                (uint)(intDigits * sizeof(char)));
            Unsafe.Add(ref dst, intDigits) = '.';
            Unsafe.CopyBlockUnaligned(
                ref Unsafe.As<char, byte>(ref Unsafe.Add(ref dst, intDigits + 1)),
                ref Unsafe.As<char, byte>(ref Unsafe.Add(ref tmpRef, p + intDigits)),
                (uint)(scale * sizeof(char)));
            return digitCount + 1;
        }

        dst = '0';
        Unsafe.Add(ref dst, 1) = '.';
        var leadingZeros = scale - digitCount;
        for (var z = 0; z < leadingZeros; z++)
        {
            Unsafe.Add(ref dst, 2 + z) = '0';
        }

        Unsafe.CopyBlockUnaligned(
            ref Unsafe.As<char, byte>(ref Unsafe.Add(ref dst, 2 + leadingZeros)),
            ref Unsafe.As<char, byte>(ref Unsafe.Add(ref tmpRef, p)),
            (uint)(digitCount * sizeof(char)));
        return 2 + scale;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WriteUInt64General(ref char dst, ulong value)
    {
        Span<char> tmp = stackalloc char[20];
        var idx = 20;
        ref var tmpRef = ref MemoryMarshal.GetReference(tmp);
        while (value >= 100UL)
        {
#if NET11_0_OR_GREATER
            // Reciprocal multiply by 1/100 using .NET 11 single-instruction x64 Math.BigMul
            var q = Math.BigMul(value >> 2, 0x28F5_C28F_5C28_F5C3UL, out _) >> 2;
#else
            var q = value / 100UL;
#endif
            var rem = (int)(value - (q * 100UL));
            idx -= 2;
            Write2Digits(ref tmpRef, idx, rem);
            value = q;
        }

        if (value >= 10UL)
        {
            idx -= 2;
            Write2Digits(ref tmpRef, idx, (int)value);
        }
        else
        {
            Unsafe.Add(ref tmpRef, --idx) = (char)('0' + (int)value);
        }

        var len = 20 - idx;
        Unsafe.CopyBlockUnaligned(
            ref Unsafe.As<char, byte>(ref dst),
            ref Unsafe.As<char, byte>(ref Unsafe.Add(ref tmpRef, idx)),
            (uint)(len * sizeof(char)));
        return len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryCopyCleanVector256(ref char src, ref char dst, int len, char delimiter)
    {
        var vDelim = Vector256.Create((ushort)delimiter);
        var vQuote = Vector256.Create((ushort)'"');
        var vSlash = Vector256.Create((ushort)'\\');
        var vSpace = Vector256.Create((ushort)0x20);

        var limit = len - Vector256<ushort>.Count;
        var i = 0;
        while (i <= limit)
        {
            var v = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, i)));
            if ((Vector256.Equals(v, vDelim) | Vector256.Equals(v, vQuote) | Vector256.Equals(v, vSlash) | Vector256.LessThan(v, vSpace)) != Vector256<ushort>.Zero)
            {
                return false;
            }

            v.StoreUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref dst, i)));
            i += Vector256<ushort>.Count;
        }

        if (i < len)
        {
            var tail = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, limit)));
            if ((Vector256.Equals(tail, vDelim) | Vector256.Equals(tail, vQuote) | Vector256.Equals(tail, vSlash) | Vector256.LessThan(tail, vSpace)) != Vector256<ushort>.Zero)
            {
                return false;
            }

            tail.StoreUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref dst, limit)));
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryCopyCleanVector128(ref char src, ref char dst, int len, char delimiter)
    {
        var vDelim = Vector128.Create((ushort)delimiter);
        var vQuote = Vector128.Create((ushort)'"');
        var vSlash = Vector128.Create((ushort)'\\');
        var vSpace = Vector128.Create((ushort)0x20);

        var limit = len - Vector128<ushort>.Count;
        var i = 0;
        while (i <= limit)
        {
            var v = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, i)));
            if ((Vector128.Equals(v, vDelim) | Vector128.Equals(v, vQuote) | Vector128.Equals(v, vSlash) | Vector128.LessThan(v, vSpace)) != Vector128<ushort>.Zero)
            {
                return false;
            }

            v.StoreUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref dst, i)));
            i += Vector128<ushort>.Count;
        }

        if (i < len)
        {
            var tail = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, limit)));
            if ((Vector128.Equals(tail, vDelim) | Vector128.Equals(tail, vQuote) | Vector128.Equals(tail, vSlash) | Vector128.LessThan(tail, vSpace)) != Vector128<ushort>.Zero)
            {
                return false;
            }

            tail.StoreUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref dst, limit)));
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryCopyCleanScalar(ref char src, ref char dst, int len, char delimiter)
    {
        for (var i = 0; i < len; i++)
        {
            var c = Unsafe.Add(ref src, i);
            if (c == delimiter || c == '"' || c == '\\' || c < 0x20)
            {
                return false;
            }

            Unsafe.Add(ref dst, i) = c;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private bool TryWriteCleanStringSimd(ReadOnlySpan<char> span, char delimiter)
    {
        var len = span.Length;
        ref var src = ref MemoryMarshal.GetReference(span);
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);

        bool clean;
        if (Vector256.IsHardwareAccelerated && len >= Vector256<ushort>.Count)
        {
            clean = TryCopyCleanVector256(ref src, ref dst, len, delimiter);
        }
        else if (Vector128.IsHardwareAccelerated && len >= Vector128<ushort>.Count)
        {
            clean = TryCopyCleanVector128(ref src, ref dst, len, delimiter);
        }
        else
        {
            clean = TryCopyCleanScalar(ref src, ref dst, len, delimiter);
        }

        if (clean)
        {
            _pos += len;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteEscapedSlow(ReadOnlySpan<char> span, char delimiter, bool quote)
    {
        EnsureCapacity((span.Length * 2) + 2);
        if (quote)
        {
            WriteChar('"');
        }

        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];
            switch (c)
            {
                case '\\':
                    WriteChar('\\');
                    WriteChar('\\');
                    break;
                case '\n':
                    WriteChar('\\');
                    WriteChar('n');
                    break;
                case '\r':
                    WriteChar('\\');
                    WriteChar('r');
                    break;
                case '\t':
                    WriteChar('\\');
                    WriteChar('t');
                    break;
                case '"':
                    WriteChar('\\');
                    WriteChar('"');
                    break;
                default:
                    if (c == delimiter && !quote)
                    {
                        WriteChar('\\');
                    }

                    WriteChar(c);
                    break;
            }
        }

        if (quote)
        {
            WriteChar('"');
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteTrimmedLeadingZero(ReadOnlySpan<char> span)
    {
        if (span.Length >= 2 && span[0] == '0' && span[1] == '.')
        {
            WriteRaw(span[1..]);
        }
        else if (span.Length >= 3 && span[0] == '-' && span[1] == '0' && span[2] == '.')
        {
            WriteChar('-');
            WriteRaw(span[2..]);
        }
        else
        {
            WriteRaw(span);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteDecimalFallback(decimal value)
    {
        EnsureCapacity(32);
        value.TryFormat(_buffer.AsSpan(_pos), out var written, "G", CultureInfo.InvariantCulture);
        _pos += written;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int required)
    {
        var newSize = Math.Max(_buffer.Length * 2, _pos + required);
        var next = ArrayPool<char>.Shared.Rent(newSize);
        _buffer.AsSpan(0, _pos).CopyTo(next);
        ArrayPool<char>.Shared.Return(_buffer);
        _buffer = next;
    }
}
