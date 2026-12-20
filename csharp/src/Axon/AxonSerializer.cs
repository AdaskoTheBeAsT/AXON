using System.Buffers;
using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

/// <summary>
/// High-performance AXON serializer and deserializer supporting compile-time source generation,
/// compiled zero-boxing reflection codecs, relational decomposition, time-series encoding,
/// Span/UTF-8 buffers, and async streams.
/// </summary>
public static partial class AxonSerializer
{
    private const string ReflectionWarning = "Reflection-based AXON serialization requires unreferenced code. Use an AxonTypeInfo<T> generated via [AxonSerializable] for AOT/trimming compatibility.";
    private const string DynamicCodeWarning = "Reflection-based AXON serialization compiles expression trees. Use an AxonTypeInfo<T> generated via [AxonSerializable] for AOT compatibility.";

    private interface IAnyValueWriter<in T>
    {
        void Write(T value, string? name, AxonSerializerOptions options, AxonCharBuffer buffer);
    }

    /// <summary>
    /// Serializes a read-only list of items (including <see cref="List{T}"/> and arrays) to an AXON string using default options.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="name">Optional schema/block name (defaults to <typeparamref name="T"/> name).</param>
    /// <returns>The serialized AXON text, or an empty string if <paramref name="items"/> is <c>null</c>.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static string Serialize<T>(IReadOnlyList<T>? items, string? name = null) =>
        items is null ? string.Empty : SerializeReadOnlyListCore(items, ResolveTypeInfo<T>(), AxonSerializerOptions.Default, name);

    /// <summary>
    /// Serializes a read-only list of items to an AXON string using the specified options.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="options">Serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The serialized AXON text, or an empty string if <paramref name="items"/> is <c>null</c>.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static string Serialize<T>(IReadOnlyList<T>? items, AxonSerializerOptions options, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        return items is null ? string.Empty : SerializeReadOnlyListCore(items, ResolveTypeInfo<T>(), options, name);
    }

    /// <summary>
    /// Serializes a span of items to an AXON string.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items span to serialize.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The serialized AXON text.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static string Serialize<T>(ReadOnlySpan<T> items, AxonSerializerOptions? options = null, string? name = null) =>
        SerializeSpanCore(items, ResolveTypeInfo<T>(), options ?? AxonSerializerOptions.Default, name);

    /// <summary>
    /// Serializes a single value or collection to an AXON string using default options.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The serialized AXON text, or an empty string if <paramref name="value"/> is <c>null</c>.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static string Serialize<T>(T value, string? name = null) =>
        Serialize(value, AxonSerializerOptions.Default, name);

    /// <summary>
    /// Serializes a single value or collection to an AXON string using the specified options.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="options">Serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The serialized AXON text, or an empty string if <paramref name="value"/> is <c>null</c>.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static string Serialize<T>(T value, AxonSerializerOptions options, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (value is null)
        {
            return string.Empty;
        }

        using var buffer = new AxonCharBuffer(EstimateSingleCapacity(value));
        WriteAnyValue(value, name, options, buffer);
        return buffer.ToString();
    }

    /// <summary>
    /// Serializes a sequence of items using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The serialized AXON text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static string Serialize<T>(IEnumerable<T>? items, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (items is null)
        {
            return string.Empty;
        }

        var opts = options ?? AxonSerializerOptions.Default;
        if (items is List<T> list)
        {
            return SerializeFlatSpan(CollectionsMarshal.AsSpan(list), typeInfo, opts, name);
        }

        if (items is T[] array)
        {
            return SerializeFlatSpan(array.AsSpan(), typeInfo, opts, name);
        }

        var materialized = items as IReadOnlyList<T> ?? [.. items];
        var capacity = EstimateCollectionCapacity(materialized.Count, typeInfo.FieldCount);
        using var buffer = new AxonCharBuffer(capacity);
        WriteFlatReadOnlyList(materialized, typeInfo, opts, name ?? typeInfo.DefaultName, buffer);
        return buffer.ToString();
    }

    /// <summary>
    /// Serializes a single object using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The object type.</typeparam>
    /// <param name="value">The object to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The serialized AXON text.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string Serialize<T>(T value, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (value is null)
        {
            return string.Empty;
        }

        var opts = options ?? AxonSerializerOptions.Default;
        using var buffer = new AxonCharBuffer(256) { UseHexFloat = opts.UseHexFloat };
        var delim = (char)opts.Delimiter;
        buffer.WriteHeader(name ?? typeInfo.DefaultName, 1, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffix(opts.PropertyNamingPolicy));
        typeInfo.WriteRow(buffer, value, delim);
        buffer.WriteChar('\n');
        buffer.WriteChar('~');
        return buffer.ToString();
    }

    /// <summary>
    /// Serializes a value or collection as UTF-8 into a <see cref="Stream"/>.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="stream">The destination stream.</param>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static void Serialize<T>(Stream stream, T value, AxonSerializerOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (value is null)
        {
            return;
        }

        using var buffer = new AxonCharBuffer(EstimateSingleCapacity(value));
        WriteAnyValue(value, name, options ?? AxonSerializerOptions.Default, buffer);
        var span = buffer.WrittenSpan;
        var byteCount = Encoding.UTF8.GetByteCount(span);
        var rented = ArrayPool<byte>.Shared.Rent(byteCount);
        try
        {
            var written = Encoding.UTF8.GetBytes(span, rented);
            stream.Write(rented, 0, written);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Asynchronously serializes a value or collection as UTF-8 into a <see cref="Stream"/>.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="stream">The destination stream.</param>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>A task representing the asynchronous write operation.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static async ValueTask SerializeAsync<T>(
        Stream stream,
        T value,
        AxonSerializerOptions? options = null,
        string? name = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (value is null)
        {
            return;
        }

        byte[] rented;
        int written;
        using (var buffer = new AxonCharBuffer(EstimateSingleCapacity(value)))
        {
            WriteAnyValue(value, name, options ?? AxonSerializerOptions.Default, buffer);
            var span = buffer.WrittenSpan;
            var byteCount = Encoding.UTF8.GetByteCount(span);
            rented = ArrayPool<byte>.Shared.Rent(byteCount);
            written = Encoding.UTF8.GetBytes(span, rented);
        }

        try
        {
            await stream.WriteAsync(rented.AsMemory(0, written), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Appends serialized AXON output into an existing <see cref="StringBuilder"/>.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="sb">The destination <see cref="StringBuilder"/>.</param>
    /// <param name="name">Optional schema/block name.</param>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SerializeTo<T>(T value, StringBuilder sb, string? name = null) =>
        SerializeTo(value, sb, AxonSerializerOptions.Default, name);

    /// <summary>
    /// Appends serialized AXON output into an existing <see cref="StringBuilder"/> using the specified options.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="sb">The destination <see cref="StringBuilder"/>.</param>
    /// <param name="options">Serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static void SerializeTo<T>(T value, StringBuilder sb, AxonSerializerOptions options, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(sb);
        ArgumentNullException.ThrowIfNull(options);
        if (value is null)
        {
            return;
        }

        using var buffer = new AxonCharBuffer(EstimateSingleCapacity(value));
        WriteAnyValue(value, name, options, buffer);
        buffer.CopyTo(sb);
    }

    /// <summary>
    /// Writes UTF-8 encoded AXON output into an <see cref="IBufferWriter{T}"/>.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="writer">The destination UTF-8 buffer writer.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static void SerializeTo<T>(T value, IBufferWriter<byte> writer, AxonSerializerOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (value is null)
        {
            return;
        }

        using var buffer = new AxonCharBuffer(EstimateSingleCapacity(value));
        WriteAnyValue(value, name, options ?? AxonSerializerOptions.Default, buffer);
        buffer.CopyToUtf8(writer);
    }

    /// <summary>
    /// Writes UTF-8 encoded AXON output for a sequence directly into a caller-managed <see cref="AxonUtf8Buffer"/>
    /// with zero intermediate buffer copies or allocations.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="buffer">The destination reusable UTF-8 buffer.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    public static void SerializeTo<T>(
        IEnumerable<T>? items,
        AxonUtf8Buffer buffer,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (items is null)
        {
            return;
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;

        if (typeInfo.SupportsNativeUtf8 && !opts.HasV2CompactFeatures)
        {
            if (items is List<T> listUtf8)
            {
                WriteFlatSpanUtf8(CollectionsMarshal.AsSpan(listUtf8), typeInfo, opts, blockName, buffer);
                return;
            }

            if (items is T[] arrayUtf8)
            {
                WriteFlatSpanUtf8(arrayUtf8.AsSpan(), typeInfo, opts, blockName, buffer);
                return;
            }

            var matUtf8 = items as IReadOnlyList<T> ?? [.. items];
            WriteFlatReadOnlyListUtf8(matUtf8, typeInfo, opts, blockName, buffer);
            return;
        }

        var bytes = SerializeToUtf8Bytes(items, typeInfo, opts, blockName);
        buffer.WriteRaw(bytes);
    }

    /// <summary>
    /// Writes UTF-8 encoded AXON output for a contiguous span directly into a caller-managed <see cref="AxonUtf8Buffer"/>
    /// with zero intermediate buffer copies or allocations.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The contiguous span of items to serialize.</param>
    /// <param name="buffer">The destination reusable UTF-8 buffer.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    public static void SerializeTo<T>(
        ReadOnlySpan<T> items,
        AxonUtf8Buffer buffer,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentNullException.ThrowIfNull(typeInfo);

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;

        if (typeInfo.SupportsNativeUtf8 && !opts.HasV2CompactFeatures)
        {
            WriteFlatSpanUtf8(items, typeInfo, opts, blockName, buffer);
            return;
        }

        using var charBuf = new AxonCharBuffer(EstimateCollectionCapacity(items.Length, typeInfo.FieldCount));
        WriteFlatSpan(items, typeInfo, opts, blockName, charBuf);
        buffer.WriteCharsAsUtf8(charBuf.WrittenSpan);
    }

    /// <summary>
    /// Writes UTF-8 encoded AXON output for a sequence into an <see cref="IBufferWriter{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="writer">The destination UTF-8 buffer writer.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    public static void SerializeTo<T>(IEnumerable<T>? items, IBufferWriter<byte> writer, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (items is null)
        {
            return;
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;

        if (typeInfo.SupportsNativeUtf8 && !opts.HasV2CompactFeatures)
        {
            if (items is List<T> listUtf8)
            {
                var span = CollectionsMarshal.AsSpan(listUtf8);
                using var utf8Buf = new AxonUtf8Buffer(EstimateCollectionCapacity(span.Length, typeInfo.FieldCount));
                WriteFlatSpanUtf8(span, typeInfo, opts, blockName, utf8Buf);
                utf8Buf.CopyTo(writer);
                return;
            }

            if (items is T[] arrayUtf8)
            {
                using var utf8Buf = new AxonUtf8Buffer(EstimateCollectionCapacity(arrayUtf8.Length, typeInfo.FieldCount));
                WriteFlatSpanUtf8(arrayUtf8.AsSpan(), typeInfo, opts, blockName, utf8Buf);
                utf8Buf.CopyTo(writer);
                return;
            }

            var matUtf8 = items as IReadOnlyList<T> ?? [.. items];
            using var utf8ListBuf = new AxonUtf8Buffer(EstimateCollectionCapacity(matUtf8.Count, typeInfo.FieldCount));
            WriteFlatReadOnlyListUtf8(matUtf8, typeInfo, opts, blockName, utf8ListBuf);
            utf8ListBuf.CopyTo(writer);
            return;
        }

        if (items is List<T> list)
        {
            var span = CollectionsMarshal.AsSpan(list);
            using var buffer = new AxonCharBuffer(EstimateCollectionCapacity(span.Length, typeInfo.FieldCount));
            WriteFlatSpan(span, typeInfo, opts, blockName, buffer);
            buffer.CopyToUtf8(writer);
            return;
        }

        var materialized = items as IReadOnlyList<T> ?? [.. items];
        using var buf = new AxonCharBuffer(EstimateCollectionCapacity(materialized.Count, typeInfo.FieldCount));
        WriteFlatReadOnlyList(materialized, typeInfo, opts, blockName, buf);
        buf.CopyToUtf8(writer);
    }

    /// <summary>
    /// Serializes a value or collection directly to a UTF-8 byte array.
    /// </summary>
    /// <typeparam name="T">The value or collection type.</typeparam>
    /// <param name="value">The value or collection to serialize.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The UTF-8 encoded AXON bytes.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static byte[] SerializeToUtf8Bytes<T>(T value, AxonSerializerOptions? options = null, string? name = null)
    {
        if (value is null)
        {
            return [];
        }

        using var buffer = new AxonCharBuffer(EstimateSingleCapacity(value));
        WriteAnyValue(value, name, options ?? AxonSerializerOptions.Default, buffer);
        return buffer.ToUtf8Bytes();
    }

    /// <summary>
    /// Serializes a sequence of items directly to a UTF-8 byte array without reflection.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The UTF-8 encoded AXON bytes.</returns>
    public static byte[] SerializeToUtf8Bytes<T>(IEnumerable<T>? items, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (items is null)
        {
            return [];
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;

        if (typeInfo.SupportsNativeUtf8 && !opts.HasV2CompactFeatures)
        {
            if (items is List<T> listUtf8)
            {
                return SerializeFlatSpanUtf8(CollectionsMarshal.AsSpan(listUtf8), typeInfo, opts, blockName);
            }

            if (items is T[] arrayUtf8)
            {
                return SerializeFlatSpanUtf8(arrayUtf8.AsSpan(), typeInfo, opts, blockName);
            }

            var matUtf8 = items as IReadOnlyList<T> ?? [.. items];
            using var utf8Buf = new AxonUtf8Buffer(EstimateCollectionCapacity(matUtf8.Count, typeInfo.FieldCount));
            WriteFlatReadOnlyListUtf8(matUtf8, typeInfo, opts, blockName, utf8Buf);
            return utf8Buf.ToByteArray();
        }

        if (items is List<T> list)
        {
            var span = CollectionsMarshal.AsSpan(list);
            using var buffer = new AxonCharBuffer(EstimateCollectionCapacity(span.Length, typeInfo.FieldCount));
            WriteFlatSpan(span, typeInfo, opts, blockName, buffer);
            return buffer.ToUtf8Bytes();
        }

        var materialized = items as IReadOnlyList<T> ?? [.. items];
        using var buf = new AxonCharBuffer(EstimateCollectionCapacity(materialized.Count, typeInfo.FieldCount));
        WriteFlatReadOnlyList(materialized, typeInfo, opts, blockName, buf);
        return buf.ToUtf8Bytes();
    }

    /// <summary>
    /// Serializes a contiguous span of items directly to a UTF-8 byte array without reflection.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The span of items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <returns>The UTF-8 encoded AXON bytes.</returns>
    public static byte[] SerializeToUtf8Bytes<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;
        using var utf8Buf = new AxonUtf8Buffer(EstimateCollectionCapacity(items.Length, typeInfo.FieldCount));
        WriteFlatSpanToUtf8Buffer(items, typeInfo, opts, blockName, utf8Buf);
        return utf8Buf.ToByteArray();
    }

    /// <summary>
    /// Serializes a time-series sequence with compact lossless relative timestamps (<c>@yyMMdd</c>) and compact numeric formatting.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="baseDate">Optional base date (defaults to the first item's date).</param>
    /// <returns>The lossless time-series AXON text.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string SerializeTimeSeries<T>(IEnumerable<T> items, string? name = null, DateTime? baseDate = null) =>
        SerializeTimeSeries(items, AxonSerializerOptions.Default, name, baseDate);

    /// <summary>
    /// Serializes a time-series sequence with the specified options, compact lossless relative timestamps, and compact numeric formatting.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="options">Serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="baseDate">Optional base date (defaults to the first item's date).</param>
    /// <returns>The lossless time-series AXON text.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static string SerializeTimeSeries<T>(IEnumerable<T> items, AxonSerializerOptions options, string? name = null, DateTime? baseDate = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(options);
        return SerializeTimeSeriesCore(items, ResolveTypeInfo<T>(), options, name, baseDate);
    }

    /// <summary>
    /// Serializes a time-series sequence using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="baseDate">Optional base date.</param>
    /// <returns>The lossless time-series AXON text.</returns>
    public static string SerializeTimeSeries<T>(
        IEnumerable<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null,
        DateTime? baseDate = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return SerializeTimeSeriesCore(items, typeInfo, options ?? AxonSerializerOptions.Default, name, baseDate);
    }

    /// <summary>
    /// Deserializes AXON text into a list of strongly-typed objects.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> Deserialize<T>(string axon, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        var opts = strict ? new AxonSerializerOptions { Strict = true } : AxonSerializerOptions.Default;
        return DeserializeInternal<T>(axon.AsSpan(), blockName: null, opts);
    }

    /// <summary>
    /// Deserializes AXON text into a list of strongly-typed objects using the specified options.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="options">Deserialization options.</param>
    /// <param name="blockName">Optional specific block name to deserialize.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> Deserialize<T>(string axon, AxonSerializerOptions options, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(axon);
        ArgumentNullException.ThrowIfNull(options);
        return DeserializeInternal<T>(axon.AsSpan(), blockName, options);
    }

    /// <summary>
    /// Deserializes a specific named block from AXON text.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="blockName">The name of the block to deserialize.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The list of deserialized objects from the matching block.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> Deserialize<T>(string axon, string blockName, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        ArgumentException.ThrowIfNullOrWhiteSpace(blockName);
        var opts = strict ? new AxonSerializerOptions { Strict = true } : AxonSerializerOptions.Default;
        return DeserializeInternal<T>(axon.AsSpan(), blockName, opts);
    }

    /// <summary>
    /// Deserializes AXON data using a custom row mapper.
    /// </summary>
    /// <typeparam name="T">The mapped result type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="mapper">The mapping function invoked for each row.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The mapped objects.</returns>
    public static IList<T> Deserialize<T>(string axon, Func<DataBlock.Row, T> mapper, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        ArgumentNullException.ThrowIfNull(mapper);

        var (_, blocks) = AxonParser.Parse(axon, strict);
        var totalCount = 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            totalCount += blocks[i].Count;
        }

        var result = new List<T>(totalCount);
        foreach (var block in blocks)
        {
            foreach (var row in block.Rows)
            {
                result.Add(mapper(row));
            }
        }

        return result;
    }

    /// <summary>
    /// Deserializes AXON text from a character span.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input character span.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(ReadOnlySpan<char> axon, AxonSerializerOptions? options = null) =>
        DeserializeInternal<T>(axon, blockName: null, options ?? AxonSerializerOptions.Default);

    /// <summary>
    /// Deserializes a named block from a character span.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input character span.</param>
    /// <param name="blockName">The block name to deserialize.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(ReadOnlySpan<char> axon, string blockName, AxonSerializerOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(blockName);
        return DeserializeInternal<T>(axon, blockName, options ?? AxonSerializerOptions.Default);
    }

    /// <summary>
    /// Deserializes AXON text using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(string axon, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(axon);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeFlatCore(axon.AsSpan(), typeInfo, blockName, options?.Strict ?? false, firstOnly: false, options?.DeduplicateStrings ?? false);
    }

    /// <summary>
    /// Deserializes AXON text using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input character span.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(ReadOnlySpan<char> axon, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeFlatCore(axon, typeInfo, blockName, options?.Strict ?? false, firstOnly: false, options?.DeduplicateStrings ?? false);
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON bytes.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(ReadOnlySpan<byte> utf8Axon, AxonSerializerOptions? options = null, string? blockName = null)
    {
        if (utf8Axon.IsEmpty)
        {
            return [];
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo<T>();
        if (typeInfo.SupportsNativeUtf8 && !(opts.DecomposeNested && typeInfo.HasNestedProperties))
        {
            return DeserializeUtf8FlatCore(utf8Axon, typeInfo, blockName, opts, firstOnly: false);
        }

        if (opts.Strict)
        {
            AxonSimdRowScanner.ValidateUtf8Strict(utf8Axon);
        }

        var charCount = Encoding.UTF8.GetCharCount(utf8Axon);
        var rented = ArrayPool<char>.Shared.Rent(charCount);
        try
        {
            var written = Encoding.UTF8.GetChars(utf8Axon, rented);
            return DeserializeInternal<T>(rented.AsSpan(0, written), blockName, opts);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON bytes.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(ReadOnlySpan<byte> utf8Axon, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (utf8Axon.IsEmpty)
        {
            return [];
        }

        var opts = options ?? AxonSerializerOptions.Default;
        if (typeInfo.SupportsNativeUtf8)
        {
            return DeserializeUtf8FlatCore(utf8Axon, typeInfo, blockName, opts, firstOnly: false);
        }

        if (opts.Strict)
        {
            AxonSimdRowScanner.ValidateUtf8Strict(utf8Axon);
        }

        var charCount = Encoding.UTF8.GetCharCount(utf8Axon);
        var rented = ArrayPool<char>.Shared.Rent(charCount);
        try
        {
            var written = Encoding.UTF8.GetChars(utf8Axon, rented);
            return DeserializeFlatCore(rented.AsSpan(0, written), typeInfo, blockName, opts.Strict, firstOnly: false, opts.DeduplicateStrings);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="ReadOnlyMemory{T}"/>,
    /// enabling zero-copy <see cref="Utf8String"/> slicing directly into <paramref name="utf8Axon"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The caller-owned UTF-8 encoded AXON byte memory.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(ReadOnlyMemory<byte> utf8Axon, AxonSerializerOptions? options = null, string? blockName = null)
    {
        if (utf8Axon.IsEmpty)
        {
            return [];
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo<T>();
        if (typeInfo.SupportsNativeUtf8 && !(opts.DecomposeNested && typeInfo.HasNestedProperties))
        {
            return DeserializeUtf8FlatMemoryCore(utf8Axon, typeInfo, blockName, opts, firstOnly: false);
        }

        return Deserialize<T>(utf8Axon.Span, opts, blockName);
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="ReadOnlyMemory{T}"/> using an AOT-safe
    /// <see cref="AxonTypeInfo{T}"/> without reflection, enabling zero-copy <see cref="Utf8String"/> slicing.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The caller-owned UTF-8 encoded AXON byte memory.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(ReadOnlyMemory<byte> utf8Axon, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (utf8Axon.IsEmpty)
        {
            return [];
        }

        var opts = options ?? AxonSerializerOptions.Default;
        if (typeInfo.SupportsNativeUtf8)
        {
            return DeserializeUtf8FlatMemoryCore(utf8Axon, typeInfo, blockName, opts, firstOnly: false);
        }

        return Deserialize(utf8Axon.Span, typeInfo, opts, blockName);
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="byte"/> array,
    /// enabling zero-copy <see cref="Utf8String"/> slicing directly into <paramref name="utf8Axon"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON byte array.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(byte[] utf8Axon, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Axon);
        return Deserialize<T>(new ReadOnlyMemory<byte>(utf8Axon), options, blockName);
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="byte"/> array using an AOT-safe
    /// <see cref="AxonTypeInfo{T}"/> without reflection, enabling zero-copy <see cref="Utf8String"/> slicing.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON byte array.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(byte[] utf8Axon, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Axon);
        return Deserialize(new ReadOnlyMemory<byte>(utf8Axon), typeInfo, options, blockName);
    }

    /// <summary>
    /// Deserializes UTF-8 AXON content from a <see cref="Stream"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="stream">The source stream.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(Stream stream, AxonSerializerOptions? options = null, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = reader.ReadToEnd();
        return DeserializeInternal<T>(text.AsSpan(), blockName, options ?? AxonSerializerOptions.Default);
    }

    /// <summary>
    /// Asynchronously deserializes UTF-8 AXON content from a <see cref="Stream"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="stream">The source stream.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static async ValueTask<IList<T>> DeserializeAsync<T>(
        Stream stream,
        AxonSerializerOptions? options = null,
        string? blockName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return DeserializeInternal<T>(text.AsSpan(), blockName, options ?? AxonSerializerOptions.Default);
    }

    /// <summary>
    /// Deserializes AXON data to a list of dictionaries.
    /// </summary>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The deserialized rows as dictionaries.</returns>
    public static IList<Dictionary<string, object?>> DeserializeDynamic(string axon, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        return DeserializeDynamic(axon.AsSpan(), strict);
    }

    /// <summary>
    /// Deserializes an AXON character span to a list of dictionaries.
    /// </summary>
    /// <param name="axon">The AXON input span.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The deserialized rows as dictionaries.</returns>
    public static IList<Dictionary<string, object?>> DeserializeDynamic(ReadOnlySpan<char> axon, bool strict = false)
    {
        var (_, blocks) = AxonParser.Parse(axon, strict);
        var totalCount = 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            totalCount += blocks[i].Count;
        }

        var result = new List<Dictionary<string, object?>>(totalCount);
        foreach (var block in blocks)
        {
            foreach (var row in block.Rows)
            {
                var dict = new Dictionary<string, object?>(row.Count, StringComparer.Ordinal);
                foreach (var kvp in row)
                {
                    dict[kvp.Key] = kvp.Value;
                }

                result.Add(dict);
            }
        }

        return result;
    }

    /// <summary>
    /// Deserializes the first row of the first AXON block into a single object.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The first deserialized object, or <c>default</c> when empty.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static T? DeserializeOne<T>(string axon, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        var opts = strict ? new AxonSerializerOptions { Strict = true } : AxonSerializerOptions.Default;
        return DeserializeOne<T>(axon.AsSpan(), opts);
    }

    /// <summary>
    /// Deserializes the first row of the first AXON block from a character span.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input span.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <returns>The first deserialized object, or <c>default</c> when empty.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static T? DeserializeOne<T>(ReadOnlySpan<char> axon, AxonSerializerOptions? options = null)
    {
        var opts = options ?? AxonSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo<T>();
        if (opts.DecomposeNested && typeInfo.HasNestedProperties)
        {
            var items = AxonRelationalSerializer.Deserialize<T>(axon, blockName: null, opts);
            return items.Count > 0 ? items[0] : default;
        }

        var list = DeserializeFlatCore(axon, typeInfo, blockName: null, opts.Strict, firstOnly: true);
        return list.Count > 0 ? list[0] : default;
    }

    /// <summary>
    /// Deserializes the first row using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input span.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <returns>The first deserialized object, or <c>default</c> when empty.</returns>
    public static T? DeserializeOne<T>(ReadOnlySpan<char> axon, AxonTypeInfo<T> typeInfo, AxonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        var list = DeserializeFlatCore(axon, typeInfo, blockName: null, options?.Strict ?? false, firstOnly: true);
        return list.Count > 0 ? list[0] : default;
    }

    /// <summary>
    /// Parses AXON text and returns raw schemas and data blocks.
    /// </summary>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed schemas and data blocks.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static (IReadOnlyList<Schema> Schemas, IReadOnlyList<DataBlock> DataBlocks) DeserializeRaw(string axon, bool strict = false)
        => AxonParser.Parse(axon, strict);

    /// <summary>
    /// Single-pass zero-boxing streaming deserialization.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> DeserializeFast<T>(string axon, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        return DeserializeFlatCore(axon.AsSpan(), ResolveTypeInfo<T>(), blockName: null, strict, firstOnly: false);
    }

    /// <summary>
    /// Single-pass zero-boxing streaming deserialization from a character span.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input span.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> DeserializeFast<T>(ReadOnlySpan<char> axon, bool strict = false) =>
        DeserializeFlatCore(axon, ResolveTypeInfo<T>(), blockName: null, strict, firstOnly: false);

    /// <summary>
    /// Single-pass zero-boxing streaming deserialization for a named block.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="blockName">The block name to deserialize.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The list of deserialized objects from the matching block.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> DeserializeFast<T>(string axon, string blockName, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(axon);
        ArgumentException.ThrowIfNullOrWhiteSpace(blockName);
        return DeserializeFlatCore(axon.AsSpan(), ResolveTypeInfo<T>(), blockName, strict, firstOnly: false);
    }

    /// <summary>
    /// Single-pass zero-boxing streaming deserialization using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input string.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> DeserializeFast<T>(string axon, AxonTypeInfo<T> typeInfo, bool strict = false, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(axon);
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeFlatCore(axon.AsSpan(), typeInfo, blockName, strict, firstOnly: false);
    }

    /// <summary>
    /// Single-pass zero-boxing streaming deserialization using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="axon">The AXON input span.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static IList<T> DeserializeFast<T>(ReadOnlySpan<char> axon, AxonTypeInfo<T> typeInfo, bool strict = false, string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        return DeserializeFlatCore(axon, typeInfo, blockName, strict, firstOnly: false);
    }

    internal static void WriteFlatSpanToUtf8Buffer<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName,
        AxonUtf8Buffer utf8Buf)
    {
        if (typeInfo.SupportsNativeUtf8 && !options.HasV2CompactFeatures)
        {
            utf8Buf.UseHexFloat = options.UseHexFloat;
            var delim = (byte)options.Delimiter;
            utf8Buf.WriteHeader(blockName, items.Length, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffixUtf8(options.PropertyNamingPolicy));
            if (!items.IsEmpty)
            {
                typeInfo.WriteRowsUtf8(utf8Buf, items, delim);
            }

            utf8Buf.WriteByte((byte)'~');
            return;
        }

        using var charBuf = new AxonCharBuffer(EstimateCollectionCapacity(items.Length, typeInfo.FieldCount));
        WriteFlatSpan(items, typeInfo, options, blockName, charBuf);
        utf8Buf.WriteCharsAsUtf8(charBuf.WrittenSpan);
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static AxonTypeInfo<T> ResolveTypeInfo<T>() =>
        AxonTypeInfoRegistry<T>.Default ?? AxonReflectionCodec<T>.Instance;

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string SerializeReadOnlyListCore<T>(IReadOnlyList<T> items, AxonTypeInfo<T> typeInfo, AxonSerializerOptions options, string? name)
    {
        if (options.DecomposeNested && typeInfo.HasNestedProperties)
        {
            var rawList = items as IList ?? items.ToList();
            using var relBuf = new AxonCharBuffer(EstimateCollectionCapacity(items.Count, typeInfo.FieldCount));
            AxonRelationalSerializer.Serialize(typeof(T), rawList, name ?? typeInfo.DefaultName, options, relBuf);
            return relBuf.ToString();
        }

        if (items is List<T> concreteList)
        {
            return SerializeFlatSpan(CollectionsMarshal.AsSpan(concreteList), typeInfo, options, name);
        }

        if (items is T[] array)
        {
            return SerializeFlatSpan(array.AsSpan(), typeInfo, options, name);
        }

        var capacity = EstimateCollectionCapacity(items.Count, typeInfo.FieldCount);
        using var buffer = new AxonCharBuffer(capacity);
        WriteFlatReadOnlyList(items, typeInfo, options, name ?? typeInfo.DefaultName, buffer);
        return buffer.ToString();
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string SerializeSpanCore<T>(ReadOnlySpan<T> items, AxonTypeInfo<T> typeInfo, AxonSerializerOptions options, string? name)
    {
        if (options.DecomposeNested && typeInfo.HasNestedProperties)
        {
            var list = new List<T>(items.Length);
            for (var i = 0; i < items.Length; i++)
            {
                list.Add(items[i]);
            }

            using var relBuf = new AxonCharBuffer(EstimateCollectionCapacity(items.Length, typeInfo.FieldCount));
            AxonRelationalSerializer.Serialize(typeof(T), list, name ?? typeInfo.DefaultName, options, relBuf);
            return relBuf.ToString();
        }

        return SerializeFlatSpan(items, typeInfo, options, name);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string SerializeFlatSpan<T>(ReadOnlySpan<T> items, AxonTypeInfo<T> typeInfo, AxonSerializerOptions options, string? name)
    {
        var capacity = EstimateCollectionCapacity(items.Length, typeInfo.FieldCount);
        using var buffer = new AxonCharBuffer(capacity);
        WriteFlatSpan(items, typeInfo, options, name ?? typeInfo.DefaultName, buffer);
        return buffer.ToString();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void WriteFlatSpan<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName,
        AxonCharBuffer buffer)
    {
        if (options.HasV2CompactFeatures)
        {
            AxonV2Encoder.WriteCompactSpan(buffer, items, typeInfo, options, blockName);
            return;
        }

        buffer.UseHexFloat = options.UseHexFloat;
        var delim = (char)options.Delimiter;
        buffer.WriteHeader(blockName, items.Length, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffix(options.PropertyNamingPolicy));
        typeInfo.WriteRows(buffer, items, delim);
        buffer.WriteChar('~');
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void WriteFlatReadOnlyList<T>(
        IReadOnlyList<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName,
        AxonCharBuffer buffer)
    {
        if (options.HasV2CompactFeatures)
        {
            AxonV2Encoder.WriteCompactList(buffer, items, typeInfo, options, blockName);
            return;
        }

        buffer.UseHexFloat = options.UseHexFloat;
        var delim = (char)options.Delimiter;
        var count = items.Count;
        buffer.WriteHeader(blockName, count, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffix(options.PropertyNamingPolicy));

        for (var i = 0; i < count; i++)
        {
            typeInfo.WriteRow(buffer, items[i], delim);
            buffer.WriteChar('\n');
        }

        buffer.WriteChar('~');
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static void WriteAnyValue<T>(T value, string? name, AxonSerializerOptions options, AxonCharBuffer buffer)
    {
        buffer.UseHexFloat = options.UseHexFloat;
        AnyValueDispatcher<T>.Instance.Write(value, name, options, buffer);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static string SerializeTimeSeriesCore<T>(
        IEnumerable<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string? name,
        DateTime? baseDate)
    {
        var list = items as IReadOnlyList<T> ?? [.. items];
        var delim = (char)options.Delimiter;
        var blockName = name ?? typeInfo.DefaultName;
        var effectiveBase = ResolveEffectiveBaseDate(list, typeInfo, baseDate);

        var capacity = EstimateCollectionCapacity(list.Count, typeInfo.FieldCount);
        using var buffer = new AxonCharBuffer(capacity) { UseHexFloat = options.UseHexFloat };
        buffer.WriteHeader(blockName, list.Count, delim, effectiveBase, typeInfo.GetFieldsHeaderSuffix(options.PropertyNamingPolicy));

        if (list is List<T> concreteList)
        {
            var span = CollectionsMarshal.AsSpan(concreteList);
            for (var i = 0; i < span.Length; i++)
            {
                typeInfo.WriteTimeSeriesRow(buffer, span[i], delim, effectiveBase);
                buffer.WriteChar('\n');
            }
        }
        else
        {
            for (var i = 0; i < list.Count; i++)
            {
                typeInfo.WriteTimeSeriesRow(buffer, list[i], delim, effectiveBase);
                buffer.WriteChar('\n');
            }
        }

        buffer.WriteChar('~');
        return buffer.ToString();
    }

    private static DateTime ResolveEffectiveBaseDate<T>(IReadOnlyList<T> list, AxonTypeInfo<T> typeInfo, DateTime? baseDate)
    {
        if (baseDate.HasValue)
        {
            return baseDate.Value.Date;
        }

        if (list.Count > 0 && typeInfo.HasTimestampField)
        {
            var firstTs = typeInfo.ExtractTimestamp(list[0]);
            if (firstTs.HasValue)
            {
                var dt = firstTs.Value.Kind == DateTimeKind.Local ? firstTs.Value.ToUniversalTime() : firstTs.Value;
                return dt.Date;
            }
        }

        return DateTime.UtcNow.Date;
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static List<T> DeserializeInternal<T>(ReadOnlySpan<char> axon, string? blockName, AxonSerializerOptions options)
    {
        var typeInfo = ResolveTypeInfo<T>();
        if (options.DecomposeNested && typeInfo.HasNestedProperties)
        {
            return AxonRelationalSerializer.Deserialize<T>(axon, blockName, options);
        }

        return DeserializeFlatCore(axon, typeInfo, blockName, options.Strict, firstOnly: false, options.DeduplicateStrings);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SkipLocalsInit]
    private static List<T> DeserializeFlatCore<T>(
        ReadOnlySpan<char> input,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        bool firstOnly,
        bool deduplicateStrings = false)
    {
        var result = new List<T>();
        Dictionary<string, Schema>? legacySchemas = null;
        char[]? scratch = null;
        using var stringCache = deduplicateStrings ? new AxonStringCache() : null;
        var pos = 0;
        var len = input.Length;

        try
        {
            while (pos < len)
            {
                if (!TryReadNextBlockHeader(input, ref pos, strict, ref legacySchemas, out var schema, out var isLegacy))
                {
                    break;
                }

                var matched = blockName is null || schema.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase);
                if (!matched)
                {
                    SkipBlockRows(input, ref pos, isLegacy);
                    continue;
                }

                stringCache?.Clear();
                if (ReadMatchedBlockRows(input, ref pos, schema, isLegacy, typeInfo, strict, firstOnly, result, ref scratch, stringCache))
                {
                    return result;
                }
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<char>.Shared.Return(scratch);
            }
        }

        return result;
    }

#pragma warning disable S3776 // Header scanner handles v1, v2, and legacy @schema/@data directives inline.
    private static bool TryReadNextBlockHeader(
        ReadOnlySpan<char> input,
        ref int pos,
        bool strict,
        ref Dictionary<string, Schema>? legacySchemas,
        [NotNullWhen(true)] out Schema? schema,
        out bool isLegacy)
#pragma warning restore S3776
    {
        var len = input.Length;
        while (pos < len)
        {
            var trimmed = AxonParser.ReadNextRawLine(input, ref pos).Trim();
            if (trimmed.IsEmpty)
            {
                continue;
            }

            if (trimmed[0] == '`')
            {
                schema = AxonParser.ParseCompactHeader(trimmed, strict);
                isLegacy = false;
                return true;
            }

            if (trimmed[0] == '@')
            {
                if (trimmed.StartsWith("@schema", StringComparison.Ordinal) && (trimmed.Length == 7 || char.IsWhiteSpace(trimmed[7])))
                {
                    var parsedSchema = AxonParser.ParseLegacySchema(input, ref pos, trimmed, strict);
                    legacySchemas ??= new Dictionary<string, Schema>(StringComparer.Ordinal);
                    legacySchemas[parsedSchema.Name] = parsedSchema;
                    continue;
                }

                if (trimmed.StartsWith("@data", StringComparison.Ordinal) && (trimmed.Length == 5 || char.IsWhiteSpace(trimmed[5])))
                {
                    schema = AxonParser.ResolveLegacyDataHeader(trimmed, legacySchemas, strict);
                    isLegacy = true;
                    return true;
                }
            }
        }

        schema = null;
        isLegacy = false;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
#pragma warning disable S107 // Hot-path block row reader passes spans and scratch by ref.
    private static bool ReadMatchedBlockRows<T>(
        ReadOnlySpan<char> input,
        ref int pos,
        Schema schema,
        bool isLegacy,
        AxonTypeInfo<T> typeInfo,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref char[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        if (!firstOnly && schema.ExpectedRowCount > 0)
        {
            var needed = result.Count + Math.Min(schema.ExpectedRowCount, 1_000_000);
            if (result.Capacity < needed)
            {
                result.Capacity = needed;
            }
        }

        var columnMap = typeInfo.CreateColumnMap(schema);
        var blockRows = schema.HasV2Features
            ? AxonV2Decoder.ReadV2Rows(input, ref pos, schema, isLegacy, typeInfo, columnMap, strict, firstOnly, result, ref scratch, stringCache)
            : typeInfo.ReadRows(input, ref pos, schema, isLegacy, columnMap, strict, firstOnly, result, ref scratch, stringCache);

        if (firstOnly && blockRows > 0)
        {
            return true;
        }

        if (strict && schema.ExpectedRowCount >= 0 && blockRows != schema.ExpectedRowCount)
        {
            throw new AxonParseException(
                $"Row count mismatch for '{schema.Name}': declared {schema.ExpectedRowCount}, actual {blockRows}.");
        }

        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkipBlockRows(ReadOnlySpan<char> input, ref int pos, bool isLegacy)
    {
        var len = input.Length;
        while (pos < len)
        {
            var rawLine = AxonParser.ReadNextRawLine(input, ref pos);
            if (!rawLine.IsEmpty && AxonParser.IsBlockEnd(rawLine, isLegacy))
            {
                return;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EstimateCollectionCapacity(int count, int fieldCount) =>
        Math.Clamp((count * Math.Max(1, fieldCount) * 14) + 128, 256, 4 * 1024 * 1024);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EstimateSingleCapacity<T>(T value) => value is ICollection col
        ? Math.Clamp((col.Count * 64) + 128, 256, 4 * 1024 * 1024)
        : 512;

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static class AnyValueDispatcher<T>
    {
        public static readonly IAnyValueWriter<T> Instance = Create();

        private static IAnyValueWriter<T> Create()
        {
            var type = typeof(T);
            if (AxonTypeSchemaHelper.IsCollectionType(type, out var elemType) && elemType is not null)
            {
                var writerType = typeof(CollectionAnyWriter<,>).MakeGenericType(type, elemType);
                return (IAnyValueWriter<T>)Activator.CreateInstance(writerType)!;
            }

            return new SingleAnyWriter<T>();
        }
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private sealed class SingleAnyWriter<T> : IAnyValueWriter<T>
    {
        public void Write(T value, string? name, AxonSerializerOptions options, AxonCharBuffer buffer)
        {
            var typeInfo = ResolveTypeInfo<T>();
            var blockName = name ?? typeInfo.DefaultName;

            if (options.DecomposeNested && typeInfo.HasNestedProperties)
            {
                AxonRelationalSerializer.Serialize(typeof(T), new object?[] { value }, blockName, options, buffer);
                return;
            }

            var delim = (char)options.Delimiter;
            buffer.WriteHeader(blockName, 1, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffix(options.PropertyNamingPolicy));
            typeInfo.WriteRow(buffer, value, delim);
            buffer.WriteChar('\n');
            buffer.WriteChar('~');
        }
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private sealed class CollectionAnyWriter<TCollection, TElem> : IAnyValueWriter<TCollection>
    {
        public void Write(TCollection value, string? name, AxonSerializerOptions options, AxonCharBuffer buffer)
        {
            var typeInfo = ResolveTypeInfo<TElem>();
            var blockName = name ?? typeInfo.DefaultName;

            if (options.DecomposeNested && typeInfo.HasNestedProperties)
            {
                var list = value is IList rawList ? rawList : ((IEnumerable<TElem>)value!).ToList();
                AxonRelationalSerializer.Serialize(typeof(TElem), list, blockName, options, buffer);
                return;
            }

            if (value is List<TElem> concreteList)
            {
                WriteFlatSpan(CollectionsMarshal.AsSpan(concreteList), typeInfo, options, blockName, buffer);
                return;
            }

            if (value is TElem[] array)
            {
                WriteFlatSpan(array.AsSpan(), typeInfo, options, blockName, buffer);
                return;
            }

            var roList = value as IReadOnlyList<TElem> ?? ((IEnumerable<TElem>)value!).ToList();
            WriteFlatReadOnlyList(roList, typeInfo, options, blockName, buffer);
        }
    }
}
