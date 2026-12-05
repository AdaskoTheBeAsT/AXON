using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Axon;

/// <summary>
/// A lightweight, zero-copy-capable native UTF-8 string value type backed by <see cref="ReadOnlyMemory{T}"/>.
/// Avoids UTF-16 transcoding on both serialization and deserialization, and slices directly into the
/// source UTF-8 or Binary v3 input buffer without per-string heap allocations.
/// </summary>
[DebuggerDisplay("{ToString()}")]
[JsonConverter(typeof(Utf8StringJsonConverter))]
public readonly struct Utf8String : IEquatable<Utf8String>, IComparable<Utf8String>, IUtf8SpanFormattable, ISpanFormattable
{
    private readonly ReadOnlyMemory<byte> _memory;

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct wrapping an existing UTF-8 memory slice (zero-copy).
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded byte memory.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(ReadOnlyMemory<byte> utf8Bytes)
    {
        _memory = utf8Bytes;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct wrapping a UTF-8 byte array (zero-copy).
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded byte array, or <c>null</c> for <see cref="Empty"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(byte[]? utf8Bytes)
    {
        _memory = utf8Bytes is { Length: > 0 } ? new ReadOnlyMemory<byte>(utf8Bytes) : ReadOnlyMemory<byte>.Empty;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct by copying a UTF-8 byte span into an owned buffer.
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded bytes to copy.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(ReadOnlySpan<byte> utf8Bytes)
    {
        _memory = utf8Bytes.IsEmpty ? ReadOnlyMemory<byte>.Empty : utf8Bytes.ToArray();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct by UTF-8 encoding a CLR <see cref="string"/>.
    /// </summary>
    /// <param name="text">The string to encode, or <c>null</c> for <see cref="Empty"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(string? text)
    {
        _memory = string.IsNullOrEmpty(text) ? ReadOnlyMemory<byte>.Empty : Encoding.UTF8.GetBytes(text);
    }

    /// <summary>
    /// Gets the empty <see cref="Utf8String"/> instance.
    /// </summary>
    public static Utf8String Empty => default;

    /// <summary>
    /// Gets an ordinal <see cref="IEqualityComparer{T}"/> that also supports zero-allocation
    /// <see cref="ReadOnlySpan{T}"/> alternate dictionary lookups.
    /// </summary>
    public static OrdinalComparer Ordinal => OrdinalComparer.Instance;

    /// <summary>
    /// Gets the underlying UTF-8 byte span.
    /// </summary>
    public ReadOnlySpan<byte> Span
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _memory.Span;
    }

    /// <summary>
    /// Gets the underlying UTF-8 byte memory.
    /// </summary>
    public ReadOnlyMemory<byte> Memory
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _memory;
    }

    /// <summary>
    /// Gets the length of the string in UTF-8 bytes.
    /// </summary>
    public int ByteLength
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _memory.Length;
    }

    /// <summary>
    /// Gets a value indicating whether this string contains zero bytes.
    /// </summary>
    public bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _memory.IsEmpty;
    }

    /// <summary>
    /// Implicitly views a <see cref="Utf8String"/> as a <see cref="ReadOnlySpan{T}"/> of UTF-8 bytes.
    /// </summary>
    /// <param name="value">The value to view.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator ReadOnlySpan<byte>(Utf8String value) => value.AsSpan();

    /// <summary>
    /// Implicitly views a <see cref="Utf8String"/> as a <see cref="ReadOnlyMemory{T}"/> of UTF-8 bytes.
    /// </summary>
    /// <param name="value">The value to view.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator ReadOnlyMemory<byte>(Utf8String value) => value.AsMemory();

    /// <summary>
    /// Explicitly decodes a <see cref="Utf8String"/> into a UTF-16 CLR <see cref="string"/>.
    /// </summary>
    /// <param name="value">The UTF-8 string value.</param>
    public static explicit operator string(Utf8String value) => value.ToString();

    /// <summary>
    /// Explicitly encodes a CLR <see cref="string"/> into a <see cref="Utf8String"/>.
    /// </summary>
    /// <param name="value">The CLR string value.</param>
    public static explicit operator Utf8String(string? value) => FromString(value);

    /// <summary>
    /// Determines whether two <see cref="Utf8String"/> values have identical UTF-8 byte sequences.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns><c>true</c> if equal; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator ==(Utf8String left, Utf8String right) => left.Equals(right);

    /// <summary>
    /// Determines whether two <see cref="Utf8String"/> values differ.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns><c>true</c> if not equal; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator !=(Utf8String left, Utf8String right) => !left.Equals(right);

    /// <summary>
    /// Determines whether <paramref name="left"/> precedes <paramref name="right"/> in ordinal UTF-8 byte order.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns><c>true</c> if <paramref name="left"/> is less than <paramref name="right"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <(Utf8String left, Utf8String right) => left.CompareTo(right) < 0;

    /// <summary>
    /// Determines whether <paramref name="left"/> precedes or equals <paramref name="right"/> in ordinal UTF-8 byte order.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns><c>true</c> if <paramref name="left"/> is less than or equal to <paramref name="right"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator <=(Utf8String left, Utf8String right) => left.CompareTo(right) <= 0;

    /// <summary>
    /// Determines whether <paramref name="left"/> follows <paramref name="right"/> in ordinal UTF-8 byte order.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns><c>true</c> if <paramref name="left"/> is greater than <paramref name="right"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >(Utf8String left, Utf8String right) => left.CompareTo(right) > 0;

    /// <summary>
    /// Determines whether <paramref name="left"/> follows or equals <paramref name="right"/> in ordinal UTF-8 byte order.
    /// </summary>
    /// <param name="left">The left operand.</param>
    /// <param name="right">The right operand.</param>
    /// <returns><c>true</c> if <paramref name="left"/> is greater than or equal to <paramref name="right"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool operator >=(Utf8String left, Utf8String right) => left.CompareTo(right) >= 0;

    /// <summary>
    /// Creates a zero-copy <see cref="Utf8String"/> over an existing <see cref="ReadOnlyMemory{T}"/> slice.
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 byte memory.</param>
    /// <returns>The <see cref="Utf8String"/> value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String FromUtf8(ReadOnlyMemory<byte> utf8Bytes) => new(utf8Bytes);

    /// <summary>
    /// Creates an owned <see cref="Utf8String"/> by copying a UTF-8 byte span.
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 byte span.</param>
    /// <returns>The owned <see cref="Utf8String"/> value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String FromUtf8(ReadOnlySpan<byte> utf8Bytes) => new(utf8Bytes);

    /// <summary>
    /// Encodes a CLR <see cref="string"/> into a <see cref="Utf8String"/>.
    /// </summary>
    /// <param name="text">The string to encode.</param>
    /// <returns>The encoded <see cref="Utf8String"/> value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String FromString(string? text) => new(text);

    /// <summary>
    /// Encodes a nullable CLR <see cref="string"/> into a nullable <see cref="Utf8String"/>, preserving <c>null</c>.
    /// </summary>
    /// <param name="text">The nullable string to encode.</param>
    /// <returns><c>null</c> when <paramref name="text"/> is <c>null</c>; otherwise the encoded <see cref="Utf8String"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String? FromNullableString(string? text) => text is null ? null : new Utf8String(text);

    /// <summary>
    /// Returns the underlying UTF-8 byte span.
    /// </summary>
    /// <returns>The UTF-8 byte span.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> AsSpan() => _memory.Span;

    /// <summary>
    /// Returns the underlying UTF-8 byte memory.
    /// </summary>
    /// <returns>The UTF-8 byte memory.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlyMemory<byte> AsMemory() => _memory;

    /// <summary>
    /// Detaches this <see cref="Utf8String"/> from a larger backing buffer by copying into an exact-sized <see cref="byte"/> array
    /// if necessary. Returns <c>this</c> without allocating if already empty or exact-sized.
    /// </summary>
    /// <returns>An owned <see cref="Utf8String"/>.</returns>
    public Utf8String ToOwned()
    {
        if (_memory.IsEmpty)
        {
            return Empty;
        }

        if (MemoryMarshal.TryGetArray(_memory, out var seg)
            && seg.Array is not null
            && seg.Offset == 0
            && seg.Count == seg.Array.Length)
        {
            return this;
        }

        return new Utf8String(_memory.Span.ToArray());
    }

    /// <summary>
    /// Compares this <see cref="Utf8String"/> to another for ordinal byte equality.
    /// </summary>
    /// <param name="other">The other <see cref="Utf8String"/>.</param>
    /// <returns><c>true</c> if equal; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(Utf8String other) => _memory.Span.SequenceEqual(other._memory.Span);

    /// <summary>
    /// Compares this <see cref="Utf8String"/> to a UTF-8 byte span (such as a <c>"..."u8</c> literal) for ordinal byte equality.
    /// </summary>
    /// <param name="other">The UTF-8 byte span to compare against.</param>
    /// <returns><c>true</c> if equal; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(ReadOnlySpan<byte> other) => _memory.Span.SequenceEqual(other);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Utf8String other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.AddBytes(_memory.Span);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Compares this <see cref="Utf8String"/> with another in ordinal UTF-8 byte order (identical to UTF-32 code-point order).
    /// </summary>
    /// <param name="other">The other <see cref="Utf8String"/>.</param>
    /// <returns>A signed integer indicating relative order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(Utf8String other) => _memory.Span.SequenceCompareTo(other._memory.Span);

    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        var src = _memory.Span;
        if (src.Length > utf8Destination.Length)
        {
            bytesWritten = 0;
            return false;
        }

        src.CopyTo(utf8Destination);
        bytesWritten = src.Length;
        return true;
    }

    /// <inheritdoc/>
    public bool TryFormat(Span<char> destination, out int charsWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        var src = _memory.Span;
        if (src.IsEmpty)
        {
            charsWritten = 0;
            return true;
        }

        if (Encoding.UTF8.TryGetChars(src, destination, out charsWritten))
        {
            return true;
        }

        charsWritten = 0;
        return false;
    }

    /// <inheritdoc/>
    string IFormattable.ToString(string? format, IFormatProvider? formatProvider) => ToString();

    /// <inheritdoc/>
    public override string ToString() => _memory.IsEmpty ? string.Empty : Encoding.UTF8.GetString(_memory.Span);

    /// <summary>
    /// Ordinal equality comparer for <see cref="Utf8String"/> supporting zero-allocation
    /// <see cref="Dictionary{TKey, TValue}.GetAlternateLookup{TAlternateKey}"/> with <see cref="ReadOnlySpan{T}"/>.
    /// </summary>
    public sealed class OrdinalComparer : IEqualityComparer<Utf8String>, IAlternateEqualityComparer<ReadOnlySpan<byte>, Utf8String>
    {
        internal static readonly OrdinalComparer Instance = new();

        private OrdinalComparer()
        {
        }

        /// <inheritdoc/>
        public bool Equals(Utf8String x, Utf8String y) => x.Span.SequenceEqual(y.Span);

        /// <inheritdoc/>
        public int GetHashCode(Utf8String obj) => obj.GetHashCode();

        /// <inheritdoc/>
        public bool Equals(ReadOnlySpan<byte> alternate, Utf8String other) => alternate.SequenceEqual(other.Span);

        /// <inheritdoc/>
        public int GetHashCode(ReadOnlySpan<byte> alternate)
        {
            HashCode hash = default;
            hash.AddBytes(alternate);
            return hash.ToHashCode();
        }

        /// <inheritdoc/>
        public Utf8String Create(ReadOnlySpan<byte> alternate) => new(alternate);
    }

    /// <summary>
    /// JSON converter for <see cref="Utf8String"/> supporting both reflection and <see cref="System.Text.Json.Serialization.JsonSerializerContext"/> source generation.
    /// </summary>
    public sealed class Utf8StringJsonConverter : JsonConverter<Utf8String>
    {
        /// <inheritdoc/>
        public override Utf8String Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return Empty;
            }

            if (!reader.HasValueSequence && !reader.ValueIsEscaped)
            {
                return new Utf8String(reader.ValueSpan);
            }

            return new Utf8String(reader.GetString());
        }

        /// <inheritdoc/>
        public override void Write(Utf8JsonWriter writer, Utf8String value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Span);
    }
}
