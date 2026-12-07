using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Axon;

/// <summary>
/// A lightweight, zero-copy-capable native UTF-8 string value type backed directly by a GC-tracked
/// <see cref="byte"/> array slice (or <see cref="MemoryManager{T}"/> on the cold path).
/// Avoids UTF-16 transcoding on both serialization and deserialization, and slices directly into the
/// source UTF-8 or Binary v3 input buffer without per-string heap allocations.
/// </summary>
[DebuggerDisplay("{ToString()}")]
[JsonConverter(typeof(Utf8StringJsonConverter))]
public readonly struct Utf8String : IEquatable<Utf8String>, IComparable<Utf8String>, IUtf8SpanFormattable, ISpanFormattable
{
    private const int MemoryManagerBit = int.MinValue;
    private const int OffsetMask = int.MaxValue;

    // 16 bytes on x64 (same size as ReadOnlyMemory<byte>):
    // - _length == 0 -> empty (_owner is null, _start is 0)
    // - _start >= 0  -> _owner is byte[], offset is _start (zero MethodTable dereference on .Span)
    // - _start < 0   -> _owner is MemoryManager<byte>, offset is (_start & OffsetMask)
    private readonly object? _owner;
    private readonly int _start;
    private readonly int _length;

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct wrapping an existing UTF-8 memory slice (zero-copy).
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded byte memory.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(ReadOnlyMemory<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
        {
            _owner = null;
            _start = 0;
            _length = 0;
            return;
        }

        if (MemoryMarshal.TryGetArray(utf8Bytes, out var seg))
        {
            _owner = seg.Array;
            _start = seg.Offset;
            _length = seg.Count;
            return;
        }

        this = FromNonArrayMemory(utf8Bytes);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct wrapping a UTF-8 byte array (zero-copy).
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded byte array, or <c>null</c> for <see cref="Empty"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(byte[]? utf8Bytes)
    {
        if (utf8Bytes is { Length: > 0 })
        {
            _owner = utf8Bytes;
            _start = 0;
            _length = utf8Bytes.Length;
        }
        else
        {
            _owner = null;
            _start = 0;
            _length = 0;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct wrapping a slice of an existing UTF-8 byte array (zero-copy).
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded byte array, or <c>null</c> when <paramref name="start"/> and <paramref name="length"/> are both zero.</param>
    /// <param name="start">The zero-based byte offset in <paramref name="utf8Bytes"/> at which the slice begins.</param>
    /// <param name="length">The number of UTF-8 bytes in the slice.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(byte[]? utf8Bytes, int start, int length)
    {
        if (utf8Bytes is null)
        {
            if ((start | length) != 0)
            {
                throw CreateSliceOutOfRange(start, length, 0);
            }

            _owner = null;
            _start = 0;
            _length = 0;
            return;
        }

        if ((ulong)(uint)start + (ulong)(uint)length > (ulong)(uint)utf8Bytes.Length)
        {
            throw CreateSliceOutOfRange(start, length, utf8Bytes.Length);
        }

        if (length == 0)
        {
            _owner = null;
            _start = 0;
            _length = 0;
            return;
        }

        _owner = utf8Bytes;
        _start = start;
        _length = length;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct by copying a UTF-8 byte span into an owned buffer.
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 encoded bytes to copy.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(ReadOnlySpan<byte> utf8Bytes)
    {
        if (utf8Bytes.IsEmpty)
        {
            _owner = null;
            _start = 0;
            _length = 0;
        }
        else
        {
            _owner = utf8Bytes.ToArray();
            _start = 0;
            _length = utf8Bytes.Length;
        }
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Utf8String"/> struct by UTF-8 encoding a CLR <see cref="string"/>.
    /// </summary>
    /// <param name="text">The string to encode, or <c>null</c> for <see cref="Empty"/>.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            _owner = null;
            _start = 0;
            _length = 0;
        }
        else
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            _owner = bytes;
            _start = 0;
            _length = bytes.Length;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Utf8String(object? owner, int start, int length)
    {
        _owner = owner;
        _start = start;
        _length = length;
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
        get
        {
            var owner = _owner;
            if (owner is null)
            {
                return default;
            }

            var start = _start;
            if (start >= 0)
            {
                return MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Unsafe.As<byte[]>(owner)), (nint)(uint)start),
                    _length);
            }

            return GetMemoryManagerSpan(owner, start, _length);
        }
    }

    /// <summary>
    /// Gets the underlying UTF-8 byte memory.
    /// </summary>
    public ReadOnlyMemory<byte> Memory
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            var owner = _owner;
            if (owner is null)
            {
                return ReadOnlyMemory<byte>.Empty;
            }

            var start = _start;
            if (start >= 0)
            {
                return new ReadOnlyMemory<byte>(Unsafe.As<byte[]>(owner), start, _length);
            }

            return GetMemoryManagerMemory(owner, start, _length);
        }
    }

    /// <summary>
    /// Gets the length of the string in UTF-8 bytes.
    /// </summary>
    public int ByteLength
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _length;
    }

    /// <summary>
    /// Gets a value indicating whether this string contains zero bytes.
    /// </summary>
    public bool IsEmpty
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _length == 0;
    }

    /// <summary>
    /// Implicitly views a <see cref="Utf8String"/> as a <see cref="ReadOnlySpan{T}"/> of UTF-8 bytes.
    /// </summary>
    /// <param name="value">The value to view.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator ReadOnlySpan<byte>(Utf8String value) => value.Span;

    /// <summary>
    /// Implicitly views a <see cref="Utf8String"/> as a <see cref="ReadOnlyMemory{T}"/> of UTF-8 bytes.
    /// </summary>
    /// <param name="value">The value to view.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static implicit operator ReadOnlyMemory<byte>(Utf8String value) => value.Memory;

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
    /// Creates a zero-copy <see cref="Utf8String"/> over a slice of an existing UTF-8 byte array.
    /// </summary>
    /// <param name="utf8Bytes">The UTF-8 byte array, or <c>null</c> when <paramref name="start"/> and <paramref name="length"/> are both zero.</param>
    /// <param name="start">The zero-based byte offset in <paramref name="utf8Bytes"/> at which the slice begins.</param>
    /// <param name="length">The number of UTF-8 bytes in the slice.</param>
    /// <returns>The <see cref="Utf8String"/> value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String FromUtf8(byte[]? utf8Bytes, int start, int length) => new(utf8Bytes, start, length);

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
    /// Resolves the backing owner and tagged base offset of a <see cref="ReadOnlyMemory{T}"/> once per batch
    /// so generated parsers can slice zero-copy <see cref="Utf8String"/> values without per-field bounds or type checks.
    /// </summary>
    /// <param name="memory">The source UTF-8 memory.</param>
    /// <param name="baseStart">The resolved base offset (sign bit set when backed by <see cref="MemoryManager{T}"/>).</param>
    /// <returns>The resolved <see cref="byte"/> array or <see cref="MemoryManager{T}"/> owner, or <c>null</c> if empty or unresolved.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object? ResolveMemorySource(ReadOnlyMemory<byte> memory, out int baseStart)
    {
        if (memory.IsEmpty)
        {
            baseStart = 0;
            return null;
        }

        if (MemoryMarshal.TryGetArray(memory, out var seg))
        {
            baseStart = seg.Offset;
            return seg.Array;
        }

        if (MemoryMarshal.TryGetMemoryManager<byte, MemoryManager<byte>>(memory, out var manager, out var start, out _))
        {
            baseStart = start | MemoryManagerBit;
            return manager;
        }

        baseStart = 0;
        return null;
    }

    /// <summary>
    /// Creates a zero-copy <see cref="Utf8String"/> from a pre-resolved backing owner and bounds-checked slice coordinates.
    /// </summary>
    /// <param name="owner">The resolved owner from <see cref="ResolveMemorySource"/>.</param>
    /// <param name="start">The tagged start offset (<c>baseStart + relativeOffset</c>).</param>
    /// <param name="length">The validated byte length.</param>
    /// <returns>The sliced <see cref="Utf8String"/> value.</returns>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String CreateFromResolvedSourceUnchecked(object owner, int start, int length) =>
        length == 0 ? default : new Utf8String(owner, start, length);

    /// <summary>
    /// Returns the underlying UTF-8 byte span.
    /// </summary>
    /// <returns>The UTF-8 byte span.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlySpan<byte> AsSpan() => Span;

    /// <summary>
    /// Returns the underlying UTF-8 byte memory.
    /// </summary>
    /// <returns>The UTF-8 byte memory.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ReadOnlyMemory<byte> AsMemory() => Memory;

    /// <summary>
    /// Detaches this <see cref="Utf8String"/> from a larger backing buffer by copying into an exact-sized <see cref="byte"/> array
    /// if necessary. Returns <c>this</c> without allocating if already empty or exact-sized.
    /// </summary>
    /// <returns>An owned <see cref="Utf8String"/>.</returns>
    public Utf8String ToOwned()
    {
        if (_length == 0)
        {
            return Empty;
        }

        if (_start == 0 && _length == Unsafe.As<byte[]>(_owner!).Length)
        {
            return this;
        }

        return new Utf8String(Span.ToArray());
    }

    /// <summary>
    /// Compares this <see cref="Utf8String"/> to another for ordinal byte equality.
    /// </summary>
    /// <param name="other">The other <see cref="Utf8String"/>.</param>
    /// <returns><c>true</c> if equal; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(Utf8String other) => Span.SequenceEqual(other.Span);

    /// <summary>
    /// Compares this <see cref="Utf8String"/> to a UTF-8 byte span (such as a <c>"..."u8</c> literal) for ordinal byte equality.
    /// </summary>
    /// <param name="other">The UTF-8 byte span to compare against.</param>
    /// <returns><c>true</c> if equal; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Equals(ReadOnlySpan<byte> other) => Span.SequenceEqual(other);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Utf8String other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        hash.AddBytes(Span);
        return hash.ToHashCode();
    }

    /// <summary>
    /// Compares this <see cref="Utf8String"/> with another in ordinal UTF-8 byte order (identical to UTF-32 code-point order).
    /// </summary>
    /// <param name="other">The other <see cref="Utf8String"/>.</param>
    /// <returns>A signed integer indicating relative order.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int CompareTo(Utf8String other) => Span.SequenceCompareTo(other.Span);

    /// <inheritdoc/>
    public bool TryFormat(Span<byte> utf8Destination, out int bytesWritten, ReadOnlySpan<char> format, IFormatProvider? provider)
    {
        var src = Span;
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
        var src = Span;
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
    public override string ToString() => _length == 0 ? string.Empty : Encoding.UTF8.GetString(Span);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ArgumentOutOfRangeException CreateSliceOutOfRange(int start, int length, int arrayLength) =>
        new((uint)start > (uint)arrayLength ? nameof(start) : nameof(length));

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Utf8String FromNonArrayMemory(ReadOnlyMemory<byte> utf8Bytes)
    {
        if (MemoryMarshal.TryGetMemoryManager<byte, MemoryManager<byte>>(utf8Bytes, out var manager, out var start, out var length))
        {
            return new Utf8String(manager, start | MemoryManagerBit, length);
        }

        var copy = utf8Bytes.Span.ToArray();
        return new Utf8String(copy, 0, copy.Length);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ReadOnlySpan<byte> GetMemoryManagerSpan(object owner, int start, int length) =>
        ((MemoryManager<byte>)owner).GetSpan().Slice(start & OffsetMask, length);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ReadOnlyMemory<byte> GetMemoryManagerMemory(object owner, int start, int length) =>
        ((MemoryManager<byte>)owner).Memory.Slice(start & OffsetMask, length);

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
