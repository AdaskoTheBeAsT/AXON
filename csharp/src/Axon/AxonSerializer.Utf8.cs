using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

public static partial class AxonSerializer
{
    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="ReadOnlyMemory{T}"/> directly into a
    /// caller-owned <see cref="Span{T}"/> with zero managed heap allocations when targeting structs with
    /// <see cref="Utf8String"/> fields.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The caller-owned UTF-8 encoded AXON byte memory.</param>
    /// <param name="destination">The pre-allocated destination span receiving deserialized rows.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The number of rows written into <paramref name="destination"/>.</returns>
    public static int Deserialize<T>(
        ReadOnlyMemory<byte> utf8Axon,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (utf8Axon.IsEmpty || destination.IsEmpty)
        {
            return 0;
        }

        var opts = options ?? AxonSerializerOptions.Default;
        if (typeInfo.SupportsNativeUtf8)
        {
            return DeserializeUtf8ToSpanMemoryCore(utf8Axon, destination, typeInfo, blockName, opts);
        }

        var list = Deserialize(utf8Axon, typeInfo, opts, blockName);
        var count = Math.Min(list.Count, destination.Length);
        for (var i = 0; i < count; i++)
        {
            destination[i] = list[i];
        }

        return count;
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="ReadOnlySpan{T}"/> directly into a
    /// caller-owned <see cref="Span{T}"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON byte span.</param>
    /// <param name="destination">The pre-allocated destination span receiving deserialized rows.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The number of rows written into <paramref name="destination"/>.</returns>
    public static int Deserialize<T>(
        ReadOnlySpan<byte> utf8Axon,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (utf8Axon.IsEmpty || destination.IsEmpty)
        {
            return 0;
        }

        var opts = options ?? AxonSerializerOptions.Default;
        if (typeInfo.SupportsNativeUtf8)
        {
            return DeserializeUtf8ToSpanCore(utf8Axon, destination, typeInfo, blockName, opts);
        }

        var list = Deserialize(utf8Axon, typeInfo, opts, blockName);
        var count = Math.Min(list.Count, destination.Length);
        for (var i = 0; i < count; i++)
        {
            destination[i] = list[i];
        }

        return count;
    }

    /// <summary>
    /// Deserializes UTF-8 encoded AXON bytes from a <see cref="byte"/> array directly into a
    /// caller-owned <see cref="Span{T}"/> with zero-copy <see cref="Utf8String"/> slicing.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON byte array.</param>
    /// <param name="destination">The pre-allocated destination span receiving deserialized rows.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The number of rows written into <paramref name="destination"/>.</returns>
    public static int Deserialize<T>(
        byte[] utf8Axon,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(utf8Axon);
        return Deserialize(new ReadOnlyMemory<byte>(utf8Axon), destination, typeInfo, options, blockName);
    }

    /// <summary>
    /// Deserializes UTF-8 AXON bytes from a potentially multi-segment <see cref="ReadOnlySequence{T}"/>
    /// using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// Single-segment sequences execute with zero copies; multi-segment sequences stream via
    /// <c>ReadOnlySequenceStream</c> on .NET 11 and later.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON byte sequence.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(
        ReadOnlySequence<byte> utf8Axon,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (utf8Axon.IsEmpty)
        {
            return [];
        }

        if (utf8Axon.IsSingleSegment)
        {
            return Deserialize(utf8Axon.First, typeInfo, options, blockName);
        }

        var opts = options ?? AxonSerializerOptions.Default;
#if NET11_0_OR_GREATER
        if (typeInfo.SupportsNativeUtf8)
        {
            using var seqStream = new ReadOnlySequenceStream(utf8Axon);
            return DeserializeUtf8StreamCore(seqStream, typeInfo, opts, blockName);
        }
#endif
        var totalLen = checked((int)utf8Axon.Length);
        var rented = ArrayPool<byte>.Shared.Rent(totalLen);
        try
        {
            utf8Axon.CopyTo(rented);
            return Deserialize(rented.AsSpan(0, totalLen), typeInfo, opts, blockName);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Deserializes UTF-8 AXON bytes from a potentially multi-segment <see cref="ReadOnlySequence{T}"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="utf8Axon">The UTF-8 encoded AXON byte sequence.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> Deserialize<T>(
        ReadOnlySequence<byte> utf8Axon,
        AxonSerializerOptions? options = null,
        string? blockName = null)
    {
        if (utf8Axon.IsEmpty)
        {
            return [];
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var typeInfo = ResolveTypeInfo<T>();
        if (!(opts.DecomposeNested && typeInfo.HasNestedProperties))
        {
            return Deserialize(utf8Axon, typeInfo, opts, blockName);
        }

        var totalLen = checked((int)utf8Axon.Length);
        var rented = ArrayPool<byte>.Shared.Rent(totalLen);
        try
        {
            utf8Axon.CopyTo(rented);
            return Deserialize<T>(rented.AsSpan(0, totalLen), opts, blockName);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Deserializes UTF-8 AXON content from a <see cref="Stream"/> using an AOT-safe <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="stream">The source UTF-8 stream.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <returns>The list of deserialized objects.</returns>
    public static IList<T> Deserialize<T>(
        Stream stream,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);

        var opts = options ?? AxonSerializerOptions.Default;
        if (typeInfo.SupportsNativeUtf8)
        {
            return DeserializeUtf8StreamCore(stream, typeInfo, opts, blockName);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var text = reader.ReadToEnd();
        return Deserialize(text.AsSpan(), typeInfo, opts, blockName);
    }

    /// <summary>
    /// Asynchronously streams deserialized objects row-by-row from a UTF-8 AXON <see cref="Stream"/>
    /// using an AOT-safe <see cref="AxonTypeInfo{T}"/> without loading the entire stream into memory.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="stream">The source UTF-8 stream.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>An asynchronous sequence of deserialized items.</returns>
    [SuppressMessage("Usage", "VSTHRD200:Use \"Async\" suffix for async methods", Justification = "Matches System.Text.Json.JsonSerializer.DeserializeAsyncEnumerable naming convention.")]
    public static IAsyncEnumerable<T> DeserializeAsyncEnumerable<T>(
        Stream stream,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(typeInfo);

        return DeserializeAsyncEnumerableCoreAsync(stream, typeInfo, options ?? AxonSerializerOptions.Default, blockName, cancellationToken);
    }

    /// <summary>
    /// Asynchronously streams deserialized objects row-by-row from a UTF-8 AXON <see cref="Stream"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="stream">The source UTF-8 stream.</param>
    /// <param name="options">Optional deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>An asynchronous sequence of deserialized items.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    [SuppressMessage("Usage", "VSTHRD200:Use \"Async\" suffix for async methods", Justification = "Matches System.Text.Json.JsonSerializer.DeserializeAsyncEnumerable naming convention.")]
    public static IAsyncEnumerable<T> DeserializeAsyncEnumerable<T>(
        Stream stream,
        AxonSerializerOptions? options = null,
        string? blockName = null,
        CancellationToken cancellationToken = default) =>
        DeserializeAsyncEnumerable(stream, ResolveTypeInfo<T>(), options, blockName, cancellationToken);

    private static async IAsyncEnumerable<T> DeserializeAsyncEnumerableCoreAsync<T>(
        Stream stream,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions opts,
        string? blockName,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var strict = opts.Strict;
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, bufferSize: 16384, leaveOpen: true);
        using var stringCache = opts.DeduplicateStrings ? new AxonStringCache() : null;
        char[]? scratch = null;
        var state = new StreamBlockState();

        try
        {
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (!TryHandleAsyncStreamLine(line, typeInfo, blockName, strict, stringCache, ref scratch, state, out var item))
                {
                    continue;
                }

                yield return item;
            }

            if (state.CurrentSchema is not null)
            {
                ValidateStreamedBlockCount(state.CurrentSchema, state.CurrentMatched, strict, state.BlockRows);
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<char>.Shared.Return(scratch);
            }
        }
    }

#pragma warning disable S107 // Internal streaming line parser avoids allocating per-line parameter wrappers.
    private static bool TryHandleAsyncStreamLine<T>(
        string line,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        AxonStringCache? stringCache,
        ref char[]? scratch,
        StreamBlockState state,
        out T item)
#pragma warning restore S107
    {
        item = default!;
        var span = line.AsSpan();
        var trimmed = span.Trim();
        if (trimmed.IsEmpty)
        {
            return false;
        }

        if (state.CurrentSchema is null)
        {
            if (trimmed[0] == '`')
            {
                state.BeginBlock(AxonParser.ParseCompactHeader(trimmed, strict), typeInfo, blockName, stringCache);
            }

            return false;
        }

        if (AxonParser.IsBlockEnd(span, isLegacy: false))
        {
            ValidateStreamedBlockCount(state.CurrentSchema, state.CurrentMatched, strict, state.BlockRows);
            state.EndBlock();
            return false;
        }

        if (!state.CurrentMatched)
        {
            return false;
        }

        item = state.V2State is not null
            ? AxonV2Decoder.ReadSingleStreamedRow(span, state.V2State, state.CanonicalSchema!, typeInfo, state.ColumnMap, strict, ref scratch, stringCache)
            : ReadSingleLineForAsyncStream(span, state.CurrentSchema, typeInfo, state.ColumnMap, strict, ref scratch, stringCache);
        state.BlockRows++;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static byte[] SerializeFlatSpanUtf8<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName)
    {
        using var buffer = new AxonUtf8Buffer(EstimateCollectionCapacity(items.Length, typeInfo.FieldCount))
        {
            UseHexFloat = options.UseHexFloat,
        };
        WriteFlatSpanUtf8(items, typeInfo, options, blockName, buffer);
        return buffer.ToByteArray();
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void WriteFlatSpanUtf8<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName,
        AxonUtf8Buffer buffer)
    {
        buffer.UseHexFloat = options.UseHexFloat;
        var delim = (byte)options.Delimiter;
        buffer.WriteHeader(blockName, items.Length, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffixUtf8(options.PropertyNamingPolicy));
        typeInfo.WriteRowsUtf8(buffer, items, delim);
        buffer.WriteByte((byte)'~');
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void WriteFlatReadOnlyListUtf8<T>(
        IReadOnlyList<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName,
        AxonUtf8Buffer buffer)
    {
        buffer.UseHexFloat = options.UseHexFloat;
        var delim = (byte)options.Delimiter;
        var count = items.Count;
        buffer.WriteHeader(blockName, count, delim, baseDate: null, typeInfo.GetFieldsHeaderSuffixUtf8(options.PropertyNamingPolicy));
        for (var i = 0; i < count; i++)
        {
            typeInfo.WriteRowUtf8(buffer, items[i], delim);
            buffer.WriteByte((byte)'\n');
        }

        buffer.WriteByte((byte)'~');
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SkipLocalsInit]
    private static List<T> DeserializeUtf8FlatCore<T>(
        ReadOnlySpan<byte> utf8Input,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        AxonSerializerOptions options,
        bool firstOnly)
    {
        if (utf8Input.Length >= 3 && utf8Input[0] == 0xEF && utf8Input[1] == 0xBB && utf8Input[2] == 0xBF)
        {
            utf8Input = utf8Input[3..];
        }

        var strict = options.Strict;
        if (strict)
        {
            AxonSimdRowScanner.ValidateUtf8Strict(utf8Input);
        }

        var result = new List<T>();
        byte[]? scratch = null;
        using var stringCache = options.DeduplicateStrings ? new AxonStringCache() : null;
        var pos = 0;

        try
        {
            while (pos < utf8Input.Length)
            {
                var trimmed = AxonSimdRowScanner.TrimAsciiWhitespace(AxonSimdRowScanner.ReadNextUtf8RawLine(utf8Input, ref pos));
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                if (trimmed[0] == (byte)'@')
                {
                    return DeserializeUtf8ViaCharFallback(utf8Input, typeInfo, blockName, options, firstOnly);
                }

                if (trimmed[0] == (byte)'`' && ReadMatchedUtf8Block(utf8Input, trimmed, ref pos, typeInfo, blockName, strict, firstOnly, result, ref scratch, stringCache))
                {
                    return result;
                }
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }

        return result;
    }

#pragma warning disable S107 // Hot-path UTF-8 block reader passes ref spans and cursors directly.
    private static bool ReadMatchedUtf8Block<T>(
        ReadOnlySpan<byte> utf8Input,
        ReadOnlySpan<byte> trimmedHeader,
        ref int pos,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        if (TryReadFastUtf8Block(default, utf8Input, trimmedHeader, ref pos, typeInfo, blockName, strict, firstOnly, result, ref scratch, stringCache, out var done))
        {
            return done;
        }

        var schema = ParseCompactHeaderUtf8(trimmedHeader, strict);
        if (blockName is not null && !schema.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase))
        {
            SkipUtf8BlockRows(utf8Input, ref pos);
            return false;
        }

        ReserveListCapacity(result, firstOnly, schema.ExpectedRowCount);
        stringCache?.Clear();
        var columnMap = typeInfo.CreateColumnMap(schema);
        var blockRows = schema.HasV2Features
            ? ReadV2Utf8BlockRows(default, utf8Input, ref pos, schema, typeInfo, columnMap, strict, firstOnly, result, stringCache)
            : typeInfo.ReadRowsUtf8(utf8Input, ref pos, schema, isLegacy: false, columnMap, strict, firstOnly, result, ref scratch, stringCache);

        if (firstOnly && blockRows > 0)
        {
            return true;
        }

        ValidateStreamedBlockCount(schema, matched: true, strict, blockRows);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SkipLocalsInit]
    private static List<T> DeserializeUtf8FlatMemoryCore<T>(
        ReadOnlyMemory<byte> utf8Input,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        AxonSerializerOptions options,
        bool firstOnly)
    {
        var span = utf8Input.Span;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            utf8Input = utf8Input[3..];
            span = utf8Input.Span;
        }

        var strict = options.Strict;
        if (strict)
        {
            AxonSimdRowScanner.ValidateUtf8Strict(span);
        }

        var result = new List<T>();
        byte[]? scratch = null;
        using var stringCache = options.DeduplicateStrings ? new AxonStringCache() : null;
        var pos = 0;

        try
        {
            while (pos < span.Length)
            {
                var trimmed = AxonSimdRowScanner.TrimAsciiWhitespace(AxonSimdRowScanner.ReadNextUtf8RawLine(span, ref pos));
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                if (trimmed[0] == (byte)'@')
                {
                    return DeserializeUtf8ViaCharFallback(span, typeInfo, blockName, options, firstOnly);
                }

                if (trimmed[0] == (byte)'`' && ReadMatchedUtf8MemoryBlock(utf8Input, span, trimmed, ref pos, typeInfo, blockName, strict, firstOnly, result, ref scratch, stringCache))
                {
                    return result;
                }
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }

        return result;
    }

#pragma warning disable S107 // Hot-path UTF-8 memory block reader passes ref spans and cursors directly.
    private static bool ReadMatchedUtf8MemoryBlock<T>(
        ReadOnlyMemory<byte> utf8Memory,
        ReadOnlySpan<byte> utf8Span,
        ReadOnlySpan<byte> trimmedHeader,
        ref int pos,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        if (TryReadFastUtf8Block(utf8Memory, utf8Span, trimmedHeader, ref pos, typeInfo, blockName, strict, firstOnly, result, ref scratch, stringCache, out var done))
        {
            return done;
        }

        var schema = ParseCompactHeaderUtf8(trimmedHeader, strict);
        if (blockName is not null && !schema.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase))
        {
            SkipUtf8BlockRows(utf8Span, ref pos);
            return false;
        }

        ReserveListCapacity(result, firstOnly, schema.ExpectedRowCount);
        stringCache?.Clear();
        var columnMap = typeInfo.CreateColumnMap(schema);
        var blockRows = schema.HasV2Features
            ? ReadV2Utf8BlockRows(utf8Memory, utf8Span, ref pos, schema, typeInfo, columnMap, strict, firstOnly, result, stringCache)
            : typeInfo.ReadRowsUtf8(utf8Memory, ref pos, schema, isLegacy: false, columnMap, strict, firstOnly, result, ref scratch, stringCache);

        if (firstOnly && blockRows > 0)
        {
            return true;
        }

        ValidateStreamedBlockCount(schema, matched: true, strict, blockRows);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReserveListCapacity<T>(List<T> result, bool firstOnly, int expectedRowCount)
    {
        if (!firstOnly && expectedRowCount > 0)
        {
            var needed = result.Count + Math.Min(expectedRowCount, 1_000_000);
            if (result.Capacity < needed)
            {
                result.Capacity = needed;
            }
        }
    }

#pragma warning disable S107 // Hot-path UTF-8 fast block dispatch passes ref spans and cursors directly.
    private static bool TryReadFastUtf8Block<T>(
        ReadOnlyMemory<byte> utf8Memory,
        ReadOnlySpan<byte> utf8Span,
        ReadOnlySpan<byte> trimmedHeader,
        ref int pos,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache,
        out bool done)
#pragma warning restore S107
    {
        done = false;
        if (!TryMatchFastHeaderUtf8(trimmedHeader, typeInfo, blockName, out var expectedRowCount, out var delimiter, out var nameUtf8))
        {
            return false;
        }

        ReserveListCapacity(result, firstOnly, expectedRowCount);
        stringCache?.Clear();
        var fastRows = !utf8Memory.IsEmpty
            ? typeInfo.ReadRowsUtf8Fast(utf8Memory, ref pos, delimiter, expectedRowCount, typeInfo.DefaultNullableMask, strict, firstOnly, result, ref scratch, stringCache)
            : typeInfo.ReadRowsUtf8Fast(utf8Span, ref pos, delimiter, expectedRowCount, typeInfo.DefaultNullableMask, strict, firstOnly, result, ref scratch, stringCache);

        if (fastRows < 0)
        {
            return false;
        }

        if (firstOnly && fastRows > 0)
        {
            done = true;
            return true;
        }

        if (strict && expectedRowCount >= 0 && fastRows != expectedRowCount)
        {
            ThrowFastRowCountMismatch(nameUtf8, expectedRowCount, fastRows);
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DeserializeUtf8ToSpanMemoryCore<T>(
        ReadOnlyMemory<byte> utf8Input,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        AxonSerializerOptions options)
    {
        var span = utf8Input.Span;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            utf8Input = utf8Input[3..];
            span = utf8Input.Span;
        }

        return DeserializeUtf8ToSpanLoop(utf8Input, span, destination, typeInfo, blockName, options);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DeserializeUtf8ToSpanCore<T>(
        ReadOnlySpan<byte> utf8Input,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        AxonSerializerOptions options)
    {
        if (utf8Input.Length >= 3 && utf8Input[0] == 0xEF && utf8Input[1] == 0xBB && utf8Input[2] == 0xBF)
        {
            utf8Input = utf8Input[3..];
        }

        return DeserializeUtf8ToSpanLoop(default, utf8Input, destination, typeInfo, blockName, options);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SkipLocalsInit]
    private static int DeserializeUtf8ToSpanLoop<T>(
        ReadOnlyMemory<byte> utf8Memory,
        ReadOnlySpan<byte> span,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        AxonSerializerOptions options)
    {
        var strict = options.Strict;
        if (strict)
        {
            AxonSimdRowScanner.ValidateUtf8Strict(span);
        }

        byte[]? scratch = null;
        using var stringCache = options.DeduplicateStrings ? new AxonStringCache() : null;
        var pos = 0;
        var totalWritten = 0;

        try
        {
            while (pos < span.Length && totalWritten < destination.Length)
            {
                var trimmed = AxonSimdRowScanner.TrimAsciiWhitespace(AxonSimdRowScanner.ReadNextUtf8RawLine(span, ref pos));
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                if (trimmed[0] == (byte)'@')
                {
                    var fallback = DeserializeUtf8ViaCharFallback(span, typeInfo, blockName, options, firstOnly: false);
                    var copyCount = Math.Min(fallback.Count, destination.Length);
                    CollectionsMarshal.AsSpan(fallback).Slice(0, copyCount).CopyTo(destination);
                    return copyCount;
                }

                if (trimmed[0] == (byte)'`')
                {
                    totalWritten += ReadMatchedUtf8BlockToSpan(utf8Memory, span, trimmed, ref pos, destination[totalWritten..], typeInfo, blockName, strict, ref scratch, stringCache);
                }
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }
        }

        return totalWritten;
    }

#pragma warning disable S107 // Zero-GC span-target UTF-8 block reader passes spans directly.
    private static int ReadMatchedUtf8BlockToSpan<T>(
        ReadOnlyMemory<byte> utf8Memory,
        ReadOnlySpan<byte> utf8Span,
        ReadOnlySpan<byte> trimmedHeader,
        ref int pos,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        ref byte[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        if (TryMatchFastHeaderUtf8(trimmedHeader, typeInfo, blockName, out var expectedRowCount, out var delimiter, out var nameUtf8))
        {
            stringCache?.Clear();
            var fastRows = !utf8Memory.IsEmpty
                ? typeInfo.ReadRowsUtf8ToSpan(utf8Memory, ref pos, delimiter, typeInfo.DefaultNullableMask, strict, destination, ref scratch, stringCache)
                : typeInfo.ReadRowsUtf8ToSpan(utf8Span, ref pos, delimiter, typeInfo.DefaultNullableMask, strict, destination, ref scratch, stringCache);

            if (fastRows >= 0)
            {
                if (strict && expectedRowCount >= 0 && fastRows < destination.Length && fastRows != expectedRowCount)
                {
                    ThrowFastRowCountMismatch(nameUtf8, expectedRowCount, fastRows);
                }

                return fastRows;
            }
        }

        return ReadSchemaUtf8BlockToSpan(utf8Memory, utf8Span, trimmedHeader, ref pos, destination, typeInfo, blockName, strict, ref scratch, stringCache);
    }

#pragma warning disable S107 // Zero-GC schema-mapped UTF-8 block reader passes spans directly.
    private static int ReadSchemaUtf8BlockToSpan<T>(
        ReadOnlyMemory<byte> utf8Memory,
        ReadOnlySpan<byte> utf8Span,
        ReadOnlySpan<byte> trimmedHeader,
        ref int pos,
        Span<T> destination,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        ref byte[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        var schema = ParseCompactHeaderUtf8(trimmedHeader, strict);
        if (blockName is not null && !schema.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase))
        {
            SkipUtf8BlockRows(utf8Span, ref pos);
            return 0;
        }

        stringCache?.Clear();
        var columnMap = typeInfo.CreateColumnMap(schema);
        if (schema.HasV2Features)
        {
            var tmp = new List<T>();
            _ = ReadV2Utf8BlockRows(utf8Memory, utf8Span, ref pos, schema, typeInfo, columnMap, strict, firstOnly: false, tmp, stringCache);
            var copy = Math.Min(tmp.Count, destination.Length);
            CollectionsMarshal.AsSpan(tmp).Slice(0, copy).CopyTo(destination);
            ValidateStreamedBlockCount(schema, matched: true, strict, tmp.Count);
            return copy;
        }

        var written = 0;
        var reader = AxonUtf8RowReader.CreateBlockReader(utf8Memory, utf8Span, pos, (byte)schema.Delimiter, scratch, stringCache);
        try
        {
            while (written < destination.Length && reader.TryStartNextBlockRow(isLegacy: false))
            {
                destination[written++] = typeInfo.ReadRowUtf8(ref reader, columnMap, schema, strict);
            }
        }
        finally
        {
            scratch = reader.ScratchBuffer;
            pos = reader.Position;
        }

        if (written < destination.Length)
        {
            ValidateStreamedBlockCount(schema, matched: true, strict, written);
        }

        return written;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    private static bool TryMatchFastHeaderUtf8<T>(
        ReadOnlySpan<byte> trimmedHeader,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        out int expectedRowCount,
        out byte delimiter,
        out ReadOnlySpan<byte> nameUtf8)
    {
        expectedRowCount = -1;
        delimiter = (byte)'|';
        nameUtf8 = default;

        if (trimmedHeader.Length < 6 || trimmedHeader[0] != (byte)'`')
        {
            return false;
        }

        var openBracket = trimmedHeader.IndexOf((byte)'[');
        if (openBracket <= 1)
        {
            return false;
        }

        var closeBracket = trimmedHeader[(openBracket + 1)..].IndexOf((byte)']');
        if (closeBracket < 0)
        {
            return false;
        }

        closeBracket += openBracket + 1;
        if (closeBracket + 1 >= trimmedHeader.Length)
        {
            return false;
        }

        nameUtf8 = trimmedHeader.Slice(1, openBracket - 1);
        if (nameUtf8[0] <= (byte)' ' || nameUtf8[^1] <= (byte)' ')
        {
            return false;
        }

        if (blockName is not null && !EqualsAsciiIgnoreCase(nameUtf8, blockName))
        {
            return false;
        }

        var suffix = trimmedHeader[(closeBracket + 1)..];
        if (!MatchesCanonicalHeaderSuffixUtf8(suffix, typeInfo))
        {
            return false;
        }

        return TryParseSimpleBracketMetadataUtf8(
            trimmedHeader.Slice(openBracket + 1, closeBracket - openBracket - 1),
            out expectedRowCount,
            out delimiter);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool MatchesCanonicalHeaderSuffixUtf8<T>(ReadOnlySpan<byte> suffix, AxonTypeInfo<T> typeInfo)
    {
        return MatchesSuffix(suffix, typeInfo.GetFieldsHeaderSuffixUtf8(AxonNamingPolicy.CamelCase))
            || MatchesSuffix(suffix, typeInfo.GetFieldsHeaderSuffixUtf8(AxonNamingPolicy.None))
            || MatchesSuffix(suffix, typeInfo.GetFieldsHeaderSuffixUtf8(AxonNamingPolicy.SnakeCase));

        static bool MatchesSuffix(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected)
        {
            if (!expected.IsEmpty && expected[^1] == (byte)'\n')
            {
                expected = expected[..^1];
            }

            return actual.SequenceEqual(expected);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool TryParseSimpleBracketMetadataUtf8(ReadOnlySpan<byte> bracket, out int expectedRowCount, out byte delimiter)
    {
        delimiter = (byte)'|';
        if (bracket.IsEmpty)
        {
            expectedRowCount = -1;
            return true;
        }

        var end = bracket.Length;
        var last = bracket[end - 1];
        if (last is (byte)'|' or (byte)',' or (byte)';' or (byte)'\t')
        {
            delimiter = last;
            end--;
        }

        if (end == 0)
        {
            expectedRowCount = -1;
            return true;
        }

        if (end > 9)
        {
            expectedRowCount = -1;
            return false;
        }

        var count = 0;
        for (var i = 0; i < end; i++)
        {
            var d = (uint)(bracket[i] - (byte)'0');
            if (d > 9u)
            {
                expectedRowCount = -1;
                return false;
            }

            count = (count * 10) + (int)d;
        }

        expectedRowCount = count;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EqualsAsciiIgnoreCase(ReadOnlySpan<byte> utf8, string expected)
    {
        if (utf8.Length != expected.Length)
        {
            return false;
        }

        for (var i = 0; i < utf8.Length; i++)
        {
            var a = utf8[i];
            var b = expected[i];
            if (a >= 0x80 || b >= 0x80)
            {
                return false;
            }

            if (a != b && (a | 0x20) != (b | 0x20))
            {
                return false;
            }

            if (a != b && ((uint)((a | 0x20) - 'a') > ('z' - 'a')))
            {
                return false;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowFastRowCountMismatch(ReadOnlySpan<byte> nameUtf8, int expected, int actual) =>
        throw new AxonParseException(
            $"Row count mismatch for '{Encoding.UTF8.GetString(nameUtf8)}': declared {expected}, actual {actual}.");

    private static List<T> DeserializeUtf8ViaCharFallback<T>(
        ReadOnlySpan<byte> utf8Input,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        AxonSerializerOptions options,
        bool firstOnly)
    {
        var charCount = Encoding.UTF8.GetCharCount(utf8Input);
        var rented = ArrayPool<char>.Shared.Rent(charCount);
        try
        {
            var written = Encoding.UTF8.GetChars(utf8Input, rented);
            return DeserializeFlatCore(rented.AsSpan(0, written), typeInfo, blockName, options.Strict, firstOnly, options.DeduplicateStrings);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

#pragma warning disable S3776, S107 // Hot-path v2 UTF-8 row loop passes spans and state directly.
    private static int ReadV2Utf8BlockRows<T>(
        ReadOnlyMemory<byte> utf8Memory,
        ReadOnlySpan<byte> utf8Input,
        ref int pos,
        Schema schema,
        AxonTypeInfo<T> typeInfo,
        int[]? columnMap,
        bool strict,
        bool firstOnly,
        List<T> result,
        AxonStringCache? stringCache)
#pragma warning restore S3776, S107
    {
        AxonV2Utf8Decoder? direct = null;
        if (columnMap is null && schema.Delimiter is ',' or '|' or '\t'
            && typeInfo.SupportsCompactUtf8(schema)
            && Array.TrueForAll(schema.Fields, field => field.DictionaryValues is null || field.Type == AxonType.String))
        {
            direct = new AxonV2Utf8Decoder(schema);
        }

        AxonV2Decoder.AxonV2RowState? state = null;
        var canonicalSchema = AxonV2Decoder.CreateCanonicalSchema(schema);
        char[]? charScratch = null;
        byte[]? byteScratch = null;
        var blockRows = 0;

        try
        {
            while (AxonSimdRowScanner.TryReadNextUtf8BlockRowRange(utf8Input, ref pos, isLegacy: false, out var start, out var length))
            {
                var line = utf8Input.Slice(start, length);
                if (direct is not null && direct.TryReadRow(line, utf8Memory.IsEmpty ? default : utf8Memory.Slice(start, length), strict, ref byteScratch))
                {
                    var reader = new AxonUtf8RowReader(direct.Columns, stringCache);
                    result.Add(typeInfo.ReadRowUtf8(ref reader, columnMap, canonicalSchema, strict));
                }
                else
                {
                    state ??= direct?.CreateLegacyState() ?? new AxonV2Decoder.AxonV2RowState(schema);
                    direct = null;
                    result.Add(ReadV2SingleUtf8Line(line, state, canonicalSchema, typeInfo, columnMap, strict, ref charScratch, stringCache));
                }

                blockRows++;
                if (firstOnly)
                {
                    break;
                }
            }
        }
        finally
        {
            if (byteScratch is not null)
            {
                ArrayPool<byte>.Shared.Return(byteScratch);
            }

            if (charScratch is not null)
            {
                ArrayPool<char>.Shared.Return(charScratch);
            }
        }

        return blockRows;
    }

#pragma warning disable S107 // Hot-path v2 single-line decoder passes spans and scratch directly.
    private static T ReadV2SingleUtf8Line<T>(
        ReadOnlySpan<byte> rawUtf8Line,
        AxonV2Decoder.AxonV2RowState state,
        Schema canonicalSchema,
        AxonTypeInfo<T> typeInfo,
        int[]? columnMap,
        bool strict,
        ref char[]? charScratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        if (rawUtf8Line.Length <= 512)
        {
            Span<char> stackChars = stackalloc char[512];
            var written = Encoding.UTF8.GetChars(rawUtf8Line, stackChars);
            return AxonV2Decoder.ReadSingleStreamedRow(stackChars[..written], state, canonicalSchema, typeInfo, columnMap, strict, ref charScratch, stringCache);
        }

        var rented = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetCharCount(rawUtf8Line));
        try
        {
            var written = Encoding.UTF8.GetChars(rawUtf8Line, rented);
            return AxonV2Decoder.ReadSingleStreamedRow(rented.AsSpan(0, written), state, canonicalSchema, typeInfo, columnMap, strict, ref charScratch, stringCache);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    private static List<T> DeserializeUtf8StreamCore<T>(
        Stream stream,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string? blockName)
    {
        var strict = options.Strict;
        var result = new List<T>();
        var readBuf = ArrayPool<byte>.Shared.Rent(16384);
        byte[]? scratch = null;
        char[]? charScratch = null;
        using var stringCache = options.DeduplicateStrings ? new AxonStringCache() : null;
        var buffered = 0;
        var isFirstChunk = true;
        var state = new StreamBlockState();

        try
        {
            while (true)
            {
                EnsureStreamReadRoom(ref readBuf, buffered);
                var bytesRead = stream.Read(readBuf, buffered, readBuf.Length - buffered);
                buffered += bytesRead;
                var eof = bytesRead == 0;
                StripLeadingUtf8Bom(readBuf, ref buffered, ref isFirstChunk);

                var consumed = ProcessStreamedUtf8Lines(
                    readBuf.AsSpan(0, buffered),
                    eof,
                    typeInfo,
                    blockName,
                    strict,
                    result,
                    ref scratch,
                    ref charScratch,
                    stringCache,
                    state);
                CompactStreamBuffer(readBuf, ref buffered, consumed);
                if (eof)
                {
                    break;
                }
            }

            if (state.CurrentSchema is not null)
            {
                ValidateStreamedBlockCount(state.CurrentSchema, state.CurrentMatched, strict, state.BlockRows);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(readBuf);
            if (scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(scratch);
            }

            if (charScratch is not null)
            {
                ArrayPool<char>.Shared.Return(charScratch);
            }
        }

        return result;
    }

    private static void EnsureStreamReadRoom(ref byte[] readBuf, int buffered)
    {
        if (buffered < readBuf.Length)
        {
            return;
        }

        var next = ArrayPool<byte>.Shared.Rent(readBuf.Length * 2);
        Buffer.BlockCopy(readBuf, 0, next, 0, buffered);
        ArrayPool<byte>.Shared.Return(readBuf);
        readBuf = next;
    }

    private static void StripLeadingUtf8Bom(byte[] readBuf, ref int buffered, ref bool isFirstChunk)
    {
        if (isFirstChunk && buffered >= 3 && readBuf[0] == 0xEF && readBuf[1] == 0xBB && readBuf[2] == 0xBF)
        {
            Buffer.BlockCopy(readBuf, 3, readBuf, 0, buffered - 3);
            buffered -= 3;
        }

        isFirstChunk = false;
    }

    private static void CompactStreamBuffer(byte[] readBuf, ref int buffered, int consumed)
    {
        if (consumed <= 0)
        {
            return;
        }

        var rem = buffered - consumed;
        if (rem > 0)
        {
            Buffer.BlockCopy(readBuf, consumed, readBuf, 0, rem);
        }

        buffered = rem;
    }

#pragma warning disable S107 // Streaming UTF-8 chunk processor passes scratch buffers by ref.
    private static int ProcessStreamedUtf8Lines<T>(
        ReadOnlySpan<byte> data,
        bool isEof,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        List<T> result,
        ref byte[]? scratch,
        ref char[]? charScratch,
        AxonStringCache? stringCache,
        StreamBlockState state)
#pragma warning restore S107
    {
        var pos = 0;
        while (pos < data.Length)
        {
            var remaining = data[pos..];
            var nl = remaining.IndexOf((byte)'\n');
            if (nl < 0)
            {
                if (!isEof)
                {
                    break;
                }

                var tailLine = remaining.Length > 0 && remaining[^1] == (byte)'\r' ? remaining[..^1] : remaining;
                ProcessSingleStreamedUtf8Line(tailLine, typeInfo, blockName, strict, result, ref scratch, ref charScratch, stringCache, state);
                return data.Length;
            }

            var line = nl > 0 && remaining[nl - 1] == (byte)'\r' ? remaining[..(nl - 1)] : remaining[..nl];
            pos += nl + 1;
            ProcessSingleStreamedUtf8Line(line, typeInfo, blockName, strict, result, ref scratch, ref charScratch, stringCache, state);
        }

        return pos;
    }

#pragma warning disable S107 // Streaming UTF-8 line processor passes scratch buffers by ref.
    private static void ProcessSingleStreamedUtf8Line<T>(
        ReadOnlySpan<byte> line,
        AxonTypeInfo<T> typeInfo,
        string? blockName,
        bool strict,
        List<T> result,
        ref byte[]? scratch,
        ref char[]? charScratch,
        AxonStringCache? stringCache,
        StreamBlockState state)
#pragma warning restore S107
    {
        if (strict)
        {
            AxonSimdRowScanner.ValidateUtf8Strict(line);
        }

        var trimmed = AxonSimdRowScanner.TrimAsciiWhitespace(line);
        if (trimmed.IsEmpty)
        {
            return;
        }

        if (state.CurrentSchema is null)
        {
            if (trimmed[0] == (byte)'`')
            {
                state.BeginBlock(ParseCompactHeaderUtf8(trimmed, strict), typeInfo, blockName, stringCache);
            }

            return;
        }

        if (AxonSimdRowScanner.IsUtf8BlockEnd(line, isLegacy: false))
        {
            ValidateStreamedBlockCount(state.CurrentSchema, state.CurrentMatched, strict, state.BlockRows);
            state.EndBlock();
            return;
        }

        if (!state.CurrentMatched)
        {
            return;
        }

        if (state.V2State is not null)
        {
            result.Add(ReadV2SingleUtf8Line(line, state.V2State, state.CanonicalSchema!, typeInfo, state.ColumnMap, strict, ref charScratch, stringCache));
            state.BlockRows++;
            return;
        }

        var reader = new AxonUtf8RowReader(line, (byte)state.CurrentSchema.Delimiter, scratch, stringCache);
        result.Add(typeInfo.ReadRowUtf8(ref reader, state.ColumnMap, state.CurrentSchema, strict));
        scratch = reader.ScratchBuffer;
        state.BlockRows++;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T ReadSingleLineForAsyncStream<T>(
        ReadOnlySpan<char> line,
        Schema schema,
        AxonTypeInfo<T> typeInfo,
        int[]? columnMap,
        bool strict,
        ref char[]? scratch,
        AxonStringCache? stringCache)
    {
        var reader = new AxonRowReader(line, schema.Delimiter, scratch, stringCache);
        var item = typeInfo.ReadRow(ref reader, columnMap, schema, strict);
        scratch = reader.ScratchBuffer;
        return item;
    }

    private static void ValidateStreamedBlockCount(Schema schema, bool matched, bool strict, int blockRows)
    {
        if (matched && strict && schema.ExpectedRowCount >= 0 && blockRows != schema.ExpectedRowCount)
        {
            throw new AxonParseException(
                $"Row count mismatch for '{schema.Name}': declared {schema.ExpectedRowCount}, actual {blockRows}.");
        }
    }

    private static Schema ParseCompactHeaderUtf8(ReadOnlySpan<byte> trimmedHeader, bool strict)
    {
        if (trimmedHeader.Length <= 512)
        {
            Span<char> stackChars = stackalloc char[512];
            var written = Encoding.UTF8.GetChars(trimmedHeader, stackChars);
            return AxonParser.ParseCompactHeader(stackChars[..written], strict);
        }

        var rented = ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetCharCount(trimmedHeader));
        try
        {
            var written = Encoding.UTF8.GetChars(trimmedHeader, rented);
            return AxonParser.ParseCompactHeader(rented.AsSpan(0, written), strict);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SkipUtf8BlockRows(ReadOnlySpan<byte> input, ref int pos)
    {
        var len = input.Length;
        while (pos < len)
        {
            var rawLine = AxonSimdRowScanner.ReadNextUtf8RawLine(input, ref pos);
            if (!rawLine.IsEmpty && AxonSimdRowScanner.IsUtf8BlockEnd(rawLine, isLegacy: false))
            {
                return;
            }
        }
    }

    private sealed class StreamBlockState
    {
        public Schema? CurrentSchema { get; set; }

        public int[]? ColumnMap { get; set; }

        public bool CurrentMatched { get; set; }

        public int BlockRows { get; set; }

        public AxonV2Decoder.AxonV2RowState? V2State { get; set; }

        public Schema? CanonicalSchema { get; set; }

        public void BeginBlock<T>(Schema schema, AxonTypeInfo<T> typeInfo, string? blockName, AxonStringCache? stringCache)
        {
            CurrentSchema = schema;
            CurrentMatched = blockName is null || schema.Name.Equals(blockName, StringComparison.OrdinalIgnoreCase);
            ColumnMap = CurrentMatched ? typeInfo.CreateColumnMap(schema) : null;
            V2State = CurrentMatched && schema.HasV2Features ? new AxonV2Decoder.AxonV2RowState(schema) : null;
            CanonicalSchema = V2State is not null ? AxonV2Decoder.CreateCanonicalSchema(schema) : null;
            stringCache?.Clear();
            BlockRows = 0;
        }

        public void EndBlock()
        {
            CurrentSchema = null;
            ColumnMap = null;
            V2State = null;
            CanonicalSchema = null;
            CurrentMatched = false;
            BlockRows = 0;
        }
    }
}
