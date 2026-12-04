using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace Axon;

/// <summary>
/// High-performance pooled UTF-8 byte buffer for zero-transcode AXON serialization directly to UTF-8 bytes,
/// <see cref="IBufferWriter{T}"/>, and <see cref="Stream"/> destinations.
/// </summary>
public sealed class AxonUtf8Buffer : IDisposable
{
    private byte[] _buffer;
    private int _pos;

    /// <summary>
    /// Initializes a new instance of the <see cref="AxonUtf8Buffer"/> class.
    /// </summary>
    /// <param name="initialCapacity">Initial rented buffer capacity in bytes.</param>
    public AxonUtf8Buffer(int initialCapacity = 4096)
    {
        _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, initialCapacity));
        _pos = 0;
    }

    /// <summary>
    /// Gets the current number of written UTF-8 bytes.
    /// </summary>
    public int Length => _pos;

    /// <summary>
    /// Gets the written UTF-8 byte span.
    /// </summary>
    public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _pos);

    /// <summary>
    /// Gets or sets a value indicating whether floating-point values are formatted as exact IEEE-754 hex floats (on .NET 11+).
    /// </summary>
    public bool UseHexFloat { get; set; }

    private static ReadOnlySpan<byte> Digits00To99 =>
        "00010203040506070809"u8 +
        "10111213141516171819"u8 +
        "20212223242526272829"u8 +
        "30313233343536373839"u8 +
        "40414243444546474849"u8 +
        "50515253545556575859"u8 +
        "60616263646566676869"u8 +
        "70717273747576777879"u8 +
        "80818283848586878889"u8 +
        "90919293949596979899"u8;

    /// <summary>
    /// Ensures at least <paramref name="required"/> additional bytes fit in the rented buffer.
    /// </summary>
    /// <param name="required">The required additional byte capacity.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureCapacity(int required)
    {
        if (_pos + required > _buffer.Length)
        {
            Grow(required);
        }
    }

    /// <summary>
    /// Writes a compact AXON block header into the UTF-8 buffer.
    /// </summary>
    /// <param name="name">The schema/block name.</param>
    /// <param name="count">The row count.</param>
    /// <param name="delimiter">The field delimiter byte.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="fieldsSuffixUtf8">The pre-encoded UTF-8 <c>(field:T,...)\n</c> suffix.</param>
    public void WriteHeader(string name, int count, byte delimiter, DateTime? baseDate, ReadOnlySpan<byte> fieldsSuffixUtf8)
    {
        EnsureCapacity((name.Length * 3) + fieldsSuffixUtf8.Length + 32);
        WriteByteUnchecked((byte)'`');
        WriteRawAsciiOrUtf8(name.AsSpan());
        WriteByteUnchecked((byte)'[');
        WriteInt32(count);
        if (delimiter != (byte)'|')
        {
            WriteByte(delimiter);
        }

        if (baseDate.HasValue)
        {
            WriteByte((byte)',');
            WriteByte((byte)'@');
            var dt = baseDate.Value;
            EnsureCapacity(6);
            ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
            Write2Digits(ref dst, 0, dt.Year % 100);
            Write2Digits(ref dst, 2, dt.Month);
            Write2Digits(ref dst, 4, dt.Day);
            _pos += 6;
        }

        WriteByte((byte)']');
        WriteRaw(fieldsSuffixUtf8);
    }

    /// <summary>
    /// Appends a single byte.
    /// </summary>
    /// <param name="value">The byte to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByte(byte value)
    {
        if (_pos >= _buffer.Length)
        {
            Grow(1);
        }

        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = value;
    }

    /// <summary>
    /// Appends a single byte assuming capacity was already reserved via <see cref="EnsureCapacity"/>.
    /// </summary>
    /// <param name="value">The byte to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByteUnchecked(byte value) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = value;

    /// <summary>
    /// Appends the AXON null sentinel (<c>_</c>).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNull() => WriteByte((byte)'_');

    /// <summary>
    /// Appends the AXON null sentinel (<c>_</c>) assuming capacity was already reserved.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullUnchecked() =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = (byte)'_';

    /// <summary>
    /// Appends a raw UTF-8 byte span.
    /// </summary>
    /// <param name="bytes">The bytes to append.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteRaw(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        EnsureCapacity(bytes.Length);
        bytes.CopyTo(_buffer.AsSpan(_pos));
        _pos += bytes.Length;
    }

    /// <summary>
    /// Appends a boolean (<c>1</c> or <c>0</c>) assuming capacity was already reserved.
    /// </summary>
    /// <param name="value">The boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBoolUnchecked(bool value) =>
        Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = value ? (byte)'1' : (byte)'0';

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
    /// Writes a 32-bit signed integer assuming at least 11 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteInt32Unchecked(int value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        if ((uint)value < 10u)
        {
            dst = (byte)('0' + value);
            _pos++;
            return;
        }

        if ((uint)value < 100u)
        {
            Write2Digits(ref dst, 0, value);
            _pos += 2;
            return;
        }

        uint mag;
        if (value < 0)
        {
            dst = (byte)'-';
            _pos++;
            dst = ref Unsafe.Add(ref dst, 1);
            mag = unchecked((uint)-value);
        }
        else
        {
            mag = (uint)value;
        }

        _pos += WriteUInt32Core(ref dst, mag);
    }

    /// <summary>
    /// Writes a nullable 32-bit signed integer assuming at least 11 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The nullable integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt32Unchecked(int? value)
    {
        if (!value.HasValue)
        {
            WriteNullUnchecked();
            return;
        }

        WriteInt32Unchecked(value.Value);
    }

    /// <summary>
    /// Writes a 64-bit signed integer assuming at least 20 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteInt64Unchecked(long value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        if ((ulong)value < 10ul)
        {
            dst = (byte)('0' + value);
            _pos++;
            return;
        }

        ulong mag;
        if (value < 0)
        {
            dst = (byte)'-';
            _pos++;
            dst = ref Unsafe.Add(ref dst, 1);
            mag = unchecked((ulong)-value);
        }
        else
        {
            mag = (ulong)value;
        }

        _pos += mag <= uint.MaxValue ? WriteUInt32Core(ref dst, (uint)mag) : WriteUInt64General(ref dst, mag);
    }

    /// <summary>
    /// Writes a nullable 64-bit signed integer assuming at least 20 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The nullable 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt64Unchecked(long? value)
    {
        if (!value.HasValue)
        {
            WriteNullUnchecked();
            return;
        }

        WriteInt64Unchecked(value.Value);
    }

    /// <summary>
    /// Writes a 32-bit unsigned integer assuming at least 10 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The unsigned integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt32Unchecked(uint value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        _pos += WriteUInt32Core(ref dst, value);
    }

    /// <summary>
    /// Writes a 64-bit unsigned integer assuming at least 20 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The unsigned 64-bit integer value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt64Unchecked(ulong value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        _pos += value <= uint.MaxValue ? WriteUInt32Core(ref dst, (uint)value) : WriteUInt64General(ref dst, value);
    }

    /// <summary>
    /// Writes an ISO-8601 <see cref="DateTime"/> assuming at least 32 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The date/time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteDateTimeUnchecked(DateTime value)
    {
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        var written = FormatIso8601Core(value, ref dst);
        if (value.Kind == DateTimeKind.Utc)
        {
            Unsafe.Add(ref dst, written++) = (byte)'Z';
        }

        _pos += written;
    }

    /// <summary>
    /// Writes a nullable <see cref="DateTime"/> assuming at least 32 bytes of capacity were reserved.
    /// </summary>
    /// <param name="value">The nullable date/time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateTimeUnchecked(DateTime? value)
    {
        if (!value.HasValue)
        {
            WriteNullUnchecked();
            return;
        }

        WriteDateTimeUnchecked(value.Value);
    }

    /// <summary>
    /// Writes a string field encoded directly to UTF-8 with fused single-pass SIMD ASCII validation and transcoding.
    /// </summary>
    /// <param name="value">The string value.</param>
    /// <param name="delimiter">The active ASCII delimiter byte.</param>
    /// <param name="isFirstField">Whether this is the first column in the row.</param>
    /// <param name="isOnlyField">Whether this is the only column in the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public void WriteString(string? value, byte delimiter, bool isFirstField = false, bool isOnlyField = false)
    {
        if (value is null)
        {
            WriteNull();
            return;
        }

        if (value.Length == 0)
        {
            if (isOnlyField)
            {
                WriteRaw("\"\""u8);
            }

            return;
        }

        var span = value.AsSpan();
        var len = span.Length;
        var first = span[0];
        if ((len == 1 && first == '_')
            || (isFirstField && first is '~' or '@' or '`')
            || char.IsWhiteSpace(first)
            || char.IsWhiteSpace(span[len - 1]))
        {
            WriteUtf8Slow(span, delimiter, quote: true);
            return;
        }

        EnsureCapacity(len);
        if (TryWriteCleanAsciiSimd(span, delimiter))
        {
            return;
        }

        WriteUtf8Slow(span, delimiter, quote: false);
    }

    /// <summary>
    /// Writes a 32-bit signed integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteInt32(int value)
    {
        EnsureCapacity(11);
        WriteInt32Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 32-bit signed integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt32(int? value)
    {
        if (!value.HasValue)
        {
            WriteNull();
            return;
        }

        WriteInt32(value.Value);
    }

    /// <summary>
    /// Writes a 64-bit signed integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteInt64(long value)
    {
        EnsureCapacity(20);
        WriteInt64Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 64-bit signed integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt64(long? value)
    {
        if (!value.HasValue)
        {
            WriteNull();
            return;
        }

        WriteInt64(value.Value);
    }

    /// <summary>
    /// Writes a 16-bit signed integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteInt16(short value) => WriteInt32(value);

    /// <summary>
    /// Writes a nullable 16-bit signed integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableInt16(short? value)
    {
        if (value.HasValue)
        {
            WriteInt32(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes an unsigned byte value as a decimal integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteByteValue(byte value)
    {
        EnsureCapacity(3);
        WriteUInt32Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable unsigned byte value as a decimal integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableByteValue(byte? value)
    {
        if (value.HasValue)
        {
            WriteByteValue(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a signed byte value.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteSByte(sbyte value) => WriteInt32(value);

    /// <summary>
    /// Writes a nullable signed byte value.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableSByte(sbyte? value)
    {
        if (value.HasValue)
        {
            WriteInt32(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a 16-bit unsigned integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt16(ushort value)
    {
        EnsureCapacity(5);
        WriteUInt32Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 16-bit unsigned integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUInt16(ushort? value)
    {
        if (value.HasValue)
        {
            WriteUInt16(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a 32-bit unsigned integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt32(uint value)
    {
        EnsureCapacity(10);
        WriteUInt32Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 32-bit unsigned integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUInt32(uint? value)
    {
        if (value.HasValue)
        {
            WriteUInt32(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a 64-bit unsigned integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUInt64(ulong value)
    {
        EnsureCapacity(20);
        WriteUInt64Unchecked(value);
    }

    /// <summary>
    /// Writes a nullable 64-bit unsigned integer.
    /// </summary>
    /// <param name="value">The value to write.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableUInt64(ulong? value)
    {
        if (value.HasValue)
        {
            WriteUInt64(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a boolean (<c>1</c> or <c>0</c>).
    /// </summary>
    /// <param name="value">The boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteBool(bool value) => WriteByte(value ? (byte)'1' : (byte)'0');

    /// <summary>
    /// Writes a nullable boolean.
    /// </summary>
    /// <param name="value">The nullable boolean value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableBool(bool? value)
    {
        if (!value.HasValue)
        {
            WriteNull();
            return;
        }

        WriteBool(value.Value);
    }

    /// <summary>
    /// Writes a double-precision floating-point value.
    /// </summary>
    /// <param name="value">The double value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDouble(double value)
    {
        EnsureCapacity(32);
#if NET11_0_OR_GREATER
        if (UseHexFloat && value.TryFormat(_buffer.AsSpan(_pos), out var hexWritten, "x", CultureInfo.InvariantCulture))
        {
            _pos += hexWritten;
            return;
        }
#endif
        if (value.TryFormat(_buffer.AsSpan(_pos), out var written, default, CultureInfo.InvariantCulture))
        {
            _pos += written;
            return;
        }

        WriteRawAsciiOrUtf8(value.ToString(CultureInfo.InvariantCulture).AsSpan());
    }

    /// <summary>
    /// Writes a nullable double-precision floating-point value.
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a single-precision floating-point value.
    /// </summary>
    /// <param name="value">The float value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteFloat(float value)
    {
        EnsureCapacity(24);
#if NET11_0_OR_GREATER
        if (UseHexFloat && value.TryFormat(_buffer.AsSpan(_pos), out var hexWritten, "x", CultureInfo.InvariantCulture))
        {
            _pos += hexWritten;
            return;
        }
#endif
        if (value.TryFormat(_buffer.AsSpan(_pos), out var written, default, CultureInfo.InvariantCulture))
        {
            _pos += written;
            return;
        }

        WriteRawAsciiOrUtf8(value.ToString(CultureInfo.InvariantCulture).AsSpan());
    }

    /// <summary>
    /// Writes a nullable single-precision floating-point value.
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="Half"/> floating-point value.
    /// </summary>
    /// <param name="value">The half value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteHalf(Half value)
    {
        EnsureCapacity(20);
#if NET11_0_OR_GREATER
        ReadOnlySpan<char> format = UseHexFloat ? "x" : default;
        if (value.TryFormat(_buffer.AsSpan(_pos), out var written, format, CultureInfo.InvariantCulture))
        {
            _pos += written;
            return;
        }
#else
        if (((float)value).TryFormat(_buffer.AsSpan(_pos), out var written, "G5", CultureInfo.InvariantCulture))
        {
            _pos += written;
            return;
        }
#endif
        WriteRawAsciiOrUtf8(value.ToString(CultureInfo.InvariantCulture).AsSpan());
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="decimal"/> value.
    /// </summary>
    /// <param name="value">The decimal value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDecimal(decimal value)
    {
        EnsureCapacity(32);
        if (Utf8Formatter.TryFormat(value, _buffer.AsSpan(_pos), out var written))
        {
            _pos += written;
            return;
        }

        WriteRawAsciiOrUtf8(value.ToString(CultureInfo.InvariantCulture).AsSpan());
    }

    /// <summary>
    /// Writes a nullable <see cref="decimal"/> value.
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="DateTime"/> in ISO-8601 format.
    /// </summary>
    /// <param name="value">The date/time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDateTime(DateTime value)
    {
        EnsureCapacity(32);
        WriteDateTimeUnchecked(value);
    }

    /// <summary>
    /// Writes a nullable <see cref="DateTime"/>.
    /// </summary>
    /// <param name="value">The nullable date/time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateTime(DateTime? value)
    {
        if (value.HasValue)
        {
            WriteDateTime(value.Value);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="DateTimeOffset"/> in ISO-8601 format with explicit offset or <c>Z</c>.
    /// </summary>
    /// <param name="value">The date/time offset value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteDateTimeOffset(DateTimeOffset value)
    {
        EnsureCapacity(36);
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);
        var written = FormatIso8601Core(value.DateTime, ref dst);
        var offset = value.Offset;
        if (offset == TimeSpan.Zero)
        {
            Unsafe.Add(ref dst, written++) = (byte)'Z';
        }
        else
        {
            Unsafe.Add(ref dst, written++) = offset < TimeSpan.Zero ? (byte)'-' : (byte)'+';
            var abs = offset.Duration();
            Write2Digits(ref dst, written, abs.Hours);
            Unsafe.Add(ref dst, written + 2) = (byte)':';
            Write2Digits(ref dst, written + 3, abs.Minutes);
            written += 5;
        }

        _pos += written;
    }

    /// <summary>
    /// Writes a nullable <see cref="DateTimeOffset"/>.
    /// </summary>
    /// <param name="value">The nullable date/time offset value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableDateTimeOffset(DateTimeOffset? value)
    {
        if (value.HasValue)
        {
            WriteDateTimeOffset(value.Value);
        }
        else
        {
            WriteNull();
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
        Unsafe.Add(ref dst, 4) = (byte)'-';
        Write2Digits(ref dst, 5, value.Month);
        Unsafe.Add(ref dst, 7) = (byte)'-';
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="TimeOnly"/> value.
    /// </summary>
    /// <param name="value">The time value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTimeOnly(TimeOnly value)
    {
        EnsureCapacity(20);
        if (value.TryFormat(_buffer.AsSpan(_pos), out var written, "O", CultureInfo.InvariantCulture))
        {
            _pos += written;
            return;
        }

        WriteRawAsciiOrUtf8(value.ToString("O", CultureInfo.InvariantCulture).AsSpan());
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="TimeSpan"/> value in invariant constant format.
    /// </summary>
    /// <param name="value">The time span value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteTimeSpan(TimeSpan value)
    {
        EnsureCapacity(32);
        if (Utf8Formatter.TryFormat(value, _buffer.AsSpan(_pos), out var written, 'c'))
        {
            _pos += written;
            return;
        }

        WriteRawAsciiOrUtf8(value.ToString("c", CultureInfo.InvariantCulture).AsSpan());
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="Guid"/> value in standard hyphenated format.
    /// </summary>
    /// <param name="value">The GUID value.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteGuid(Guid value)
    {
        EnsureCapacity(36);
        Utf8Formatter.TryFormat(value, _buffer.AsSpan(_pos), out var written);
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
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="char"/> value with proper AXON escaping.
    /// </summary>
    /// <param name="value">The character value.</param>
    /// <param name="delimiter">The active delimiter byte.</param>
    /// <param name="isFirstField">Whether this is the first column in the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteCharValue(char value, byte delimiter, bool isFirstField = false)
    {
        if (value < 0x80 && value >= 0x20 && value != delimiter && value != '"' && value != '\\' && value != '_' && !char.IsWhiteSpace(value) && !(isFirstField && value is '~' or '@' or '`'))
        {
            WriteByte((byte)value);
            return;
        }

        Span<char> one = [value];
        WriteUtf8Slow(one, delimiter, quote: true);
    }

    /// <summary>
    /// Writes a nullable <see cref="char"/> value.
    /// </summary>
    /// <param name="value">The nullable character value.</param>
    /// <param name="delimiter">The active delimiter byte.</param>
    /// <param name="isFirstField">Whether this is the first column in the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableCharValue(char? value, byte delimiter, bool isFirstField = false)
    {
        if (value.HasValue)
        {
            WriteCharValue(value.Value, delimiter, isFirstField);
        }
        else
        {
            WriteNull();
        }
    }

    /// <summary>
    /// Writes a <see cref="Uri"/> value.
    /// </summary>
    /// <param name="value">The URI value.</param>
    /// <param name="delimiter">The active delimiter byte.</param>
    /// <param name="isFirstField">Whether this is the first column in the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteUri(Uri? value, byte delimiter, bool isFirstField = false) =>
        WriteString(value?.OriginalString, delimiter, isFirstField);

    /// <summary>
    /// Writes an enum value by name.
    /// </summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="value">The enum value.</param>
    /// <param name="delimiter">The active delimiter byte.</param>
    /// <param name="isFirstField">Whether this is the first column in the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteEnum<TEnum>(TEnum value, byte delimiter, bool isFirstField = false)
        where TEnum : struct, Enum =>
        WriteString(value.ToString(), delimiter, isFirstField);

    /// <summary>
    /// Writes a nullable enum value by name.
    /// </summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="value">The nullable enum value.</param>
    /// <param name="delimiter">The active delimiter byte.</param>
    /// <param name="isFirstField">Whether this is the first column in the row.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteNullableEnum<TEnum>(TEnum? value, byte delimiter, bool isFirstField = false)
        where TEnum : struct, Enum
    {
        if (!value.HasValue)
        {
            WriteNull();
            return;
        }

        WriteString(value.Value.ToString(), delimiter, isFirstField);
    }

    /// <summary>
    /// Writes a nullable byte array directly as Base64 UTF-8 bytes (or <c>_</c> for <c>null</c>).
    /// </summary>
    /// <param name="bytes">The raw binary payload.</param>
    public void WriteBytes(byte[]? bytes)
    {
        if (bytes is null)
        {
            WriteNull();
            return;
        }

        WriteBytes(bytes.AsSpan());
    }

    /// <summary>
    /// Writes a byte span directly as zero-allocation Base64 UTF-8 bytes.
    /// </summary>
    /// <param name="bytes">The raw binary payload.</param>
    public void WriteBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        var encodedLen = Base64.GetMaxEncodedToUtf8Length(bytes.Length);
        EnsureCapacity(encodedLen);
        Base64.EncodeToUtf8(bytes, _buffer.AsSpan(_pos), out _, out var written, isFinalBlock: true);
        _pos += written;
    }

    /// <summary>
    /// Writes a lossless time-series relative timestamp (<c>days</c> or <c>days+seconds</c>) when lossless;
    /// otherwise falls back to full ISO-8601.
    /// </summary>
    /// <param name="dt">The timestamp to format.</param>
    /// <param name="baseDate">The midnight base date declared in the block header.</param>
    public void WriteTimeSeriesDateTime(DateTime dt, DateTime baseDate)
    {
        var normalized = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : dt;
        var deltaTicks = normalized.Ticks - baseDate.Date.Ticks;
        if (deltaTicks >= 0 && (deltaTicks % TimeSpan.TicksPerSecond) == 0 && dt.Kind != DateTimeKind.Unspecified)
        {
            var totalSec = deltaTicks / TimeSpan.TicksPerSecond;
            var days = totalSec / 86400;
            var secOfDay = totalSec % 86400;
            WriteInt64(days);
            if (secOfDay != 0)
            {
                WriteByte((byte)'+');
                WriteInt64(secOfDay);
            }

            return;
        }

        WriteDateTime(dt);
    }

    /// <summary>
    /// Writes a compact lossless <see cref="double"/> (omitting leading zero before decimal point).
    /// </summary>
    /// <param name="value">The double value.</param>
    public void WriteCompactDouble(double value)
    {
        Span<byte> tmp = stackalloc byte[32];
        if (!value.TryFormat(tmp, out var written, default, CultureInfo.InvariantCulture))
        {
            WriteDouble(value);
            return;
        }

        WriteTrimmedLeadingZero(tmp[..written]);
    }

    /// <summary>
    /// Writes a compact lossless <see cref="decimal"/> (trimming trailing fractional zeros and leading zero).
    /// </summary>
    /// <param name="value">The decimal value.</param>
    public void WriteCompactDecimal(decimal value)
    {
        Span<byte> tmp = stackalloc byte[32];
        if (!Utf8Formatter.TryFormat(value, tmp, out var written))
        {
            WriteDecimal(value);
            return;
        }

        var span = tmp[..written];
        var dot = span.IndexOf((byte)'.');
        if (dot >= 0)
        {
            var end = written;
            while (end > dot + 1 && span[end - 1] == (byte)'0')
            {
                end--;
            }

            if (end == dot + 1)
            {
                end = dot;
            }

            span = span[..end];
        }

        WriteTrimmedLeadingZero(span);
    }

    /// <summary>
    /// Allocates and returns a new <see cref="byte"/> array containing the written UTF-8 output.
    /// </summary>
    /// <returns>The UTF-8 byte array.</returns>
    public byte[] ToByteArray() => _pos == 0 ? [] : _buffer.AsSpan(0, _pos).ToArray();

    /// <summary>
    /// Copies the written UTF-8 output into an <see cref="IBufferWriter{T}"/>.
    /// </summary>
    /// <param name="writer">The destination buffer writer.</param>
    public void CopyTo(IBufferWriter<byte> writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (_pos == 0)
        {
            return;
        }

        var dest = writer.GetSpan(_pos);
        _buffer.AsSpan(0, _pos).CopyTo(dest);
        writer.Advance(_pos);
    }

    /// <summary>
    /// Copies the written UTF-8 output into a <see cref="Stream"/>.
    /// </summary>
    /// <param name="stream">The destination stream.</param>
    public void CopyTo(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (_pos > 0)
        {
            stream.Write(_buffer, 0, _pos);
        }
    }

    /// <summary>
    /// Returns the rented byte buffer to <see cref="ArrayPool{T}.Shared"/>.
    /// </summary>
    public void Dispose()
    {
        var buf = _buffer;
        if (buf.Length > 0)
        {
            _buffer = [];
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    internal void WriteCharsAsUtf8(ReadOnlySpan<char> chars)
    {
        if (chars.IsEmpty)
        {
            return;
        }

        var maxBytes = Encoding.UTF8.GetMaxByteCount(chars.Length);
        EnsureCapacity(maxBytes);
        _pos += Encoding.UTF8.GetBytes(chars, _buffer.AsSpan(_pos));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write2Digits(ref byte dst, int offset, int value)
    {
        ref var table = ref MemoryMarshal.GetReference(Digits00To99);
        var idx = value * 2;
        Unsafe.Add(ref dst, offset) = Unsafe.Add(ref table, idx);
        Unsafe.Add(ref dst, offset + 1) = Unsafe.Add(ref table, idx + 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Write4Digits(ref byte dst, int offset, int value)
    {
        var hi = (int)(((uint)value * 5243u) >> 19);
        var lo = value - (hi * 100);
        Write2Digits(ref dst, offset, hi);
        Write2Digits(ref dst, offset + 2, lo);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int WriteUInt32Core(ref byte dst, uint value)
    {
        if (value < 10u)
        {
            dst = (byte)('0' + value);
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
            dst = (byte)('0' + q);
            Write2Digits(ref dst, 1, (int)(value - (q * 100u)));
            return 3;
        }

        if (value < 10000u)
        {
            Write4Digits(ref dst, 0, (int)value);
            return 4;
        }

        return WriteUInt64General(ref dst, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static int WriteUInt64General(ref byte dst, ulong value)
    {
        Span<byte> tmp = stackalloc byte[20];
        ref var tmpRef = ref MemoryMarshal.GetReference(tmp);
        var p = 20;

        while (value >= 100ul)
        {
#if NET11_0_OR_GREATER
            var q = Math.BigMul(value >> 2, 0x28F5_C28F_5C28_F5C3UL, out _) >> 2;
            var r = (int)(value - (q * 100ul));
#else
            var q = value / 100ul;
            var r = (int)(value - (q * 100ul));
#endif
            value = q;
            p -= 2;
            Write2Digits(ref tmpRef, p, r);
        }

        if (value >= 10ul)
        {
            p -= 2;
            Write2Digits(ref tmpRef, p, (int)value);
        }
        else
        {
            Unsafe.Add(ref tmpRef, --p) = (byte)('0' + value);
        }

        var len = 20 - p;
        Unsafe.CopyBlockUnaligned(ref dst, ref Unsafe.Add(ref tmpRef, p), (uint)len);
        return len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static int FormatIso8601Core(DateTime dt, ref byte dst)
    {
        var ticks = dt.Ticks;
        var totalDays = (int)(ticks / TimeSpan.TicksPerDay);
        var dayTicks = ticks - (totalDays * TimeSpan.TicksPerDay);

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
        Unsafe.Add(ref dst, 4) = (byte)'-';
        Write2Digits(ref dst, 5, month);
        Unsafe.Add(ref dst, 7) = (byte)'-';
        Write2Digits(ref dst, 8, day);
        Unsafe.Add(ref dst, 10) = (byte)'T';
        Write2Digits(ref dst, 11, hour);
        Unsafe.Add(ref dst, 13) = (byte)':';
        Write2Digits(ref dst, 14, minute);
        Unsafe.Add(ref dst, 16) = (byte)':';
        Write2Digits(ref dst, 17, second);

        return fraction == 0 ? 19 : WriteFractionalTicks(ref dst, fraction);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WriteFractionalTicks(ref byte dst, int fraction)
    {
        Unsafe.Add(ref dst, 19) = (byte)'.';
        var written = 20;
        var divisor = 1_000_000;
        while (fraction > 0)
        {
            var digit = fraction / divisor;
            Unsafe.Add(ref dst, written++) = (byte)('0' + digit);
            fraction -= digit * divisor;
            divisor /= 10;
        }

        return written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryTranscodeAsciiVector256(ref char src, ref byte dst, int len, byte delimiter)
    {
        var vDelim = Vector256.Create(delimiter);
        var vQuote = Vector256.Create((byte)'"');
        var vSlash = Vector256.Create((byte)'\\');
        var vSpace = Vector256.Create((byte)0x20);
        var vAsciiLimit = Vector256.Create((byte)0x80);

        var limit = len - 32;
        var i = 0;
        while (i <= limit)
        {
            if (!TryTranscodeChunk32(ref src, ref dst, i, vDelim, vQuote, vSlash, vSpace, vAsciiLimit))
            {
                return false;
            }

            i += 32;
        }

        if (i < len && !TryTranscodeChunk32(ref src, ref dst, limit, vDelim, vQuote, vSlash, vSpace, vAsciiLimit))
        {
            return false;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryTranscodeChunk32(
        ref char src,
        ref byte dst,
        int offset,
        Vector256<byte> vDelim,
        Vector256<byte> vQuote,
        Vector256<byte> vSlash,
        Vector256<byte> vSpace,
        Vector256<byte> vAsciiLimit)
    {
#if NET11_0_OR_GREATER
        var b0 = Vector256.LoadUnsafe(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref src, offset)));
        var b1 = Vector256.LoadUnsafe(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref src, offset + 16)));
        var low = Vector256.UnzipEven(b0, b1);
        var high = Vector256.UnzipOdd(b0, b1);
        var bad = high
            | Vector256.GreaterThanOrEqual(low, vAsciiLimit)
            | Vector256.Equals(low, vDelim)
            | Vector256.Equals(low, vQuote)
            | Vector256.Equals(low, vSlash)
            | Vector256.LessThan(low, vSpace);
        if (bad != Vector256<byte>.Zero)
        {
            return false;
        }

        low.StoreUnsafe(ref Unsafe.Add(ref dst, offset));
        return true;
#else
        var u0 = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, offset)));
        var u1 = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, offset + 16)));
        if (((u0 | u1) & Vector256.Create((ushort)0xFF80)) != Vector256<ushort>.Zero)
        {
            return false;
        }

        var low = Vector256.Narrow(u0, u1);
        var bad = Vector256.Equals(low, vDelim)
            | Vector256.Equals(low, vQuote)
            | Vector256.Equals(low, vSlash)
            | Vector256.LessThan(low, vSpace)
            | Vector256.GreaterThanOrEqual(low, vAsciiLimit);
        if (bad != Vector256<byte>.Zero)
        {
            return false;
        }

        low.StoreUnsafe(ref Unsafe.Add(ref dst, offset));
        return true;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryTranscodeAsciiVector128(ref char src, ref byte dst, int len, byte delimiter)
    {
        var vDelim = Vector128.Create(delimiter);
        var vQuote = Vector128.Create((byte)'"');
        var vSlash = Vector128.Create((byte)'\\');
        var vSpace = Vector128.Create((byte)0x20);
        var vAsciiLimit = Vector128.Create((byte)0x80);

        var limit = len - 16;
        var i = 0;
        while (i <= limit)
        {
            if (!TryTranscodeChunk16(ref src, ref dst, i, vDelim, vQuote, vSlash, vSpace, vAsciiLimit))
            {
                return false;
            }

            i += 16;
        }

        if (i < len && !TryTranscodeChunk16(ref src, ref dst, limit, vDelim, vQuote, vSlash, vSpace, vAsciiLimit))
        {
            return false;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryTranscodeChunk16(
        ref char src,
        ref byte dst,
        int offset,
        Vector128<byte> vDelim,
        Vector128<byte> vQuote,
        Vector128<byte> vSlash,
        Vector128<byte> vSpace,
        Vector128<byte> vAsciiLimit)
    {
#if NET11_0_OR_GREATER
        var b0 = Vector128.LoadUnsafe(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref src, offset)));
        var b1 = Vector128.LoadUnsafe(ref Unsafe.As<char, byte>(ref Unsafe.Add(ref src, offset + 8)));
        var low = Vector128.UnzipEven(b0, b1);
        var high = Vector128.UnzipOdd(b0, b1);
        var bad = high
            | Vector128.GreaterThanOrEqual(low, vAsciiLimit)
            | Vector128.Equals(low, vDelim)
            | Vector128.Equals(low, vQuote)
            | Vector128.Equals(low, vSlash)
            | Vector128.LessThan(low, vSpace);
        if (bad != Vector128<byte>.Zero)
        {
            return false;
        }

        low.StoreUnsafe(ref Unsafe.Add(ref dst, offset));
        return true;
#else
        var u0 = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, offset)));
        var u1 = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, offset + 8)));
        if (((u0 | u1) & Vector128.Create((ushort)0xFF80)) != Vector128<ushort>.Zero)
        {
            return false;
        }

        var low = Vector128.Narrow(u0, u1);
        var bad = Vector128.Equals(low, vDelim)
            | Vector128.Equals(low, vQuote)
            | Vector128.Equals(low, vSlash)
            | Vector128.LessThan(low, vSpace)
            | Vector128.GreaterThanOrEqual(low, vAsciiLimit);
        if (bad != Vector128<byte>.Zero)
        {
            return false;
        }

        low.StoreUnsafe(ref Unsafe.Add(ref dst, offset));
        return true;
#endif
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryTranscodeAsciiScalar(ref char src, ref byte dst, int len, byte delimiter)
    {
        for (var i = 0; i < len; i++)
        {
            var c = Unsafe.Add(ref src, i);
            if (c >= 0x80 || c < 0x20 || c == delimiter || c == '"' || c == '\\')
            {
                return false;
            }

            Unsafe.Add(ref dst, i) = (byte)c;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private bool TryWriteCleanAsciiSimd(ReadOnlySpan<char> span, byte delimiter)
    {
        var len = span.Length;
        ref var src = ref MemoryMarshal.GetReference(span);
        ref var dst = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos);

        bool clean;
        if (Vector256.IsHardwareAccelerated && len >= 32)
        {
            clean = TryTranscodeAsciiVector256(ref src, ref dst, len, delimiter);
        }
        else if (Vector128.IsHardwareAccelerated && len >= 16)
        {
            clean = TryTranscodeAsciiVector128(ref src, ref dst, len, delimiter);
        }
        else
        {
            clean = TryTranscodeAsciiScalar(ref src, ref dst, len, delimiter);
        }

        if (clean)
        {
            _pos += len;
            return true;
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteUtf8Slow(ReadOnlySpan<char> span, byte delimiter, bool quote)
    {
        var maxBytes = Encoding.UTF8.GetMaxByteCount(span.Length);
        var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var utf8Len = Encoding.UTF8.GetBytes(span, rented);
            var utf8 = rented.AsSpan(0, utf8Len);
            EnsureCapacity((utf8Len * 2) + 2);

            if (quote)
            {
                WriteByteUnchecked((byte)'"');
            }

            for (var i = 0; i < utf8.Length; i++)
            {
                WriteEscapedByte(utf8[i], delimiter, quote);
            }

            if (quote)
            {
                WriteByteUnchecked((byte)'"');
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteEscapedByte(byte b, byte delimiter, bool quote)
    {
        switch (b)
        {
            case (byte)'\\':
                WriteByteUnchecked((byte)'\\');
                WriteByteUnchecked((byte)'\\');
                break;
            case (byte)'\n':
                WriteByteUnchecked((byte)'\\');
                WriteByteUnchecked((byte)'n');
                break;
            case (byte)'\r':
                WriteByteUnchecked((byte)'\\');
                WriteByteUnchecked((byte)'r');
                break;
            case (byte)'\t':
                WriteByteUnchecked((byte)'\\');
                WriteByteUnchecked((byte)'t');
                break;
            case (byte)'"':
                WriteByteUnchecked((byte)'\\');
                WriteByteUnchecked((byte)'"');
                break;
            default:
                if (b == delimiter && !quote)
                {
                    WriteByteUnchecked((byte)'\\');
                }

                WriteByteUnchecked(b);
                break;
        }
    }

    private void WriteRawAsciiOrUtf8(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
        {
            return;
        }

        var maxBytes = Encoding.UTF8.GetMaxByteCount(span.Length);
        EnsureCapacity(maxBytes);
        _pos += Encoding.UTF8.GetBytes(span, _buffer.AsSpan(_pos));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteTrimmedLeadingZero(ReadOnlySpan<byte> span)
    {
        if (span.Length >= 2 && span[0] == (byte)'0' && span[1] == (byte)'.')
        {
            WriteRaw(span[1..]);
        }
        else if (span.Length >= 3 && span[0] == (byte)'-' && span[1] == (byte)'0' && span[2] == (byte)'.')
        {
            WriteByte((byte)'-');
            WriteRaw(span[2..]);
        }
        else
        {
            WriteRaw(span);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Grow(int required)
    {
        var newSize = Math.Max(_buffer.Length * 2, _pos + required);
        var next = ArrayPool<byte>.Shared.Rent(newSize);
        _buffer.AsSpan(0, _pos).CopyTo(next);
        var old = _buffer;
        _buffer = next;
        ArrayPool<byte>.Shared.Return(old);
    }
}
