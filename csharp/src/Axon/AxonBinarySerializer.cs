using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

/// <summary>
/// High-throughput AXON binary serializer and deserializer.
/// Emits columnar v3 format by default (pooled <see cref="ArrayPool{T}"/> buffers, bit-packed booleans,
/// validity bitmaps, ZigZag+VarInt deltas for integers and timestamps, and optional Zstandard/Brotli/GZip framing),
/// while maintaining full backward read compatibility with legacy v2 binary payloads and offering NativeAOT-safe
/// <see cref="AxonTypeInfo{T}"/> overloads.
/// </summary>
public static class AxonBinarySerializer
{
    private const byte VersionV2 = 2;
    private const byte VersionV3 = 3;
    private const byte FlagCompressionMask = 0x03;
    private const byte FlagHasRowNulls = 1 << 2;
    private const byte FlagAotAxonFrame = 1 << 3;
    private const string ReflectionWarning = "Reflection-based binary AXON serialization inspects properties via reflection. Use the AxonTypeInfo<T> overloads for NativeAOT.";
    private const string DynamicCodeWarning = "Reflection-based binary AXON serialization compiles expression trees. Use the AxonTypeInfo<T> overloads for NativeAOT.";

    /// <summary>
    /// Serializes a sequence of items to AXON binary v3 columnar format.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <returns>Binary v3 columnar representation of the data.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static byte[] SerializeBinary<T>(IEnumerable<T> items) =>
        SerializeBinary(items, AxonCompressionAlgorithm.None);

    /// <summary>
    /// Serializes a sequence of items to AXON binary v3 columnar format with optional wire compression.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="compression">Wire compression algorithm for the v3 frame body.</param>
    /// <param name="quality">Compression quality level (default: 3).</param>
    /// <returns>Binary v3 columnar representation of the data.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static byte[] SerializeBinary<T>(
        IEnumerable<T> items,
        AxonCompressionAlgorithm compression,
        int quality = 3)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items is List<T> list)
        {
            return SerializeBinaryV3Span<T>(CollectionsMarshal.AsSpan(list), compression, quality);
        }

        if (items is T[] array)
        {
            return SerializeBinaryV3Span<T>(array.AsSpan(), compression, quality);
        }

        var materialized = items as List<T> ?? [.. items];
        return SerializeBinaryV3Span<T>(CollectionsMarshal.AsSpan(materialized), compression, quality);
    }

    /// <summary>
    /// Serializes a contiguous span of items to a NativeAOT-safe AXON binary v3 frame using <see cref="AxonTypeInfo{T}"/>
    /// without reflection or dynamic code generation.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The span of items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="compression">Optional wire compression algorithm (defaults to <see cref="AxonCompressionAlgorithm.None"/>).</param>
    /// <param name="quality">Compression quality level (default: 3).</param>
    /// <returns>Binary v3 payload readable by <see cref="DeserializeBinary{T}(ReadOnlySpan{byte}, AxonTypeInfo{T})"/> and <see cref="DeserializeBinary{T}(ReadOnlySpan{byte})"/>.</returns>
    public static byte[] SerializeBinary<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonCompressionAlgorithm compression = AxonCompressionAlgorithm.None,
        int quality = 3)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        using var utf8 = new AxonUtf8Buffer(Math.Max(256, items.Length * Math.Max(1, typeInfo.FieldCount) * 10));
        AxonSerializer.WriteFlatSpanToUtf8Buffer(items, typeInfo, AxonSerializerOptions.CompactLlm, typeInfo.DefaultName, utf8);
        return WrapV3Frame(utf8.WrittenSpan, FlagAotAxonFrame, compression, quality);
    }

    /// <summary>
    /// Serializes a sequence of items to a NativeAOT-safe AXON binary v3 frame using <see cref="AxonTypeInfo{T}"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="compression">Optional wire compression algorithm.</param>
    /// <param name="quality">Compression quality level (default: 3).</param>
    /// <returns>Binary v3 payload.</returns>
    public static byte[] SerializeBinary<T>(
        IEnumerable<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonCompressionAlgorithm compression = AxonCompressionAlgorithm.None,
        int quality = 3)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(typeInfo);

        if (items is List<T> list)
        {
            return SerializeBinary<T>(CollectionsMarshal.AsSpan(list), typeInfo, compression, quality);
        }

        if (items is T[] array)
        {
            return SerializeBinary<T>(array.AsSpan(), typeInfo, compression, quality);
        }

        var materialized = items as List<T> ?? [.. items];
        return SerializeBinary<T>(CollectionsMarshal.AsSpan(materialized), typeInfo, compression, quality);
    }

    /// <summary>
    /// Deserializes AXON binary data (v3 columnar, v3 AOT frame, or legacy v2) back into a list of strongly-typed objects.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="data">The binary payload.</param>
    /// <returns>The deserialized items.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> DeserializeBinary<T>(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return DeserializeBinary<T>(data.AsSpan());
    }

    /// <summary>
    /// Deserializes AXON binary data (v3 columnar, v3 AOT frame, or legacy v2) from a byte span.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="data">The binary payload span.</param>
    /// <returns>The deserialized items.</returns>
    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    public static IList<T> DeserializeBinary<T>(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return [];
        }

        var version = data[0];
        if (version == VersionV3)
        {
            return DeserializeBinaryV3<T>(data);
        }

        if (version == VersionV2)
        {
            return DeserializeBinaryV2<T>(data);
        }

        throw new AxonParseException($"Unsupported AXON binary format version: {version}.");
    }

    /// <summary>
    /// Deserializes an AXON binary v3 AOT payload using <see cref="AxonTypeInfo{T}"/> without reflection.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="data">The binary v3 payload span.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <returns>The deserialized items.</returns>
    public static IList<T> DeserializeBinary<T>(ReadOnlySpan<byte> data, AxonTypeInfo<T> typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (data.IsEmpty)
        {
            return [];
        }

        var reader = new AxonBinaryCodec.BinarySpanReader(data);
        var version = reader.ReadByte();
        if (version != VersionV3)
        {
            throw new AxonParseException($"AOT binary deserialization requires AXON binary v3 format (found v{version}).");
        }

        var flags = reader.ReadByte();
        if ((flags & FlagAotAxonFrame) == 0)
        {
            throw new NotSupportedException("Binary payload was encoded in reflection columnar mode; use DeserializeBinary<T>(ReadOnlySpan<byte>) or encode with SerializeBinary(items, typeInfo).");
        }

        var alg = DecodeCompressionAlgorithm((byte)(flags & FlagCompressionMask));
        if (alg == AxonCompressionAlgorithm.None)
        {
            return AxonSerializer.Deserialize(reader.RemainingSpan, typeInfo);
        }

        _ = reader.ReadVarUInt32();
        var (rented, len) = AxonCompression.DecompressToPooled(reader.RemainingSpan, alg);
        try
        {
            return AxonSerializer.Deserialize(rented.AsSpan(0, len), typeInfo);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static byte[] SerializeBinaryV3Span<T>(
        ReadOnlySpan<T> items,
        AxonCompressionAlgorithm compression,
        int quality)
    {
        var meta = BinaryTypeMeta<T>.Instance;
        var rowCount = items.Length;
        var hasRowNulls = false;
        var liveCount = rowCount;
        var rowMaskLen = AxonBinaryCodec.GetBitMaskByteLength(rowCount);
        byte[]? rentedRowMask = null;

        if (!typeof(T).IsValueType && rowCount > 0)
        {
            for (var r = 0; r < rowCount; r++)
            {
                if (items[r] is null)
                {
                    hasRowNulls = true;
                    break;
                }
            }

            if (hasRowNulls)
            {
                rentedRowMask = ArrayPool<byte>.Shared.Rent(rowMaskLen);
                var maskSpan = rentedRowMask.AsSpan(0, rowMaskLen);
                maskSpan.Clear();
                liveCount = 0;
                for (var r = 0; r < rowCount; r++)
                {
                    if (items[r] is null)
                    {
                        AxonBinaryCodec.SetBit(maskSpan, r);
                    }
                    else
                    {
                        liveCount++;
                    }
                }
            }
        }

        var estCapacity = Math.Max(256, (rowCount * Math.Max(1, meta.Columns.Length) * 6) + 64);
        using var body = new AxonBinaryCodec.PooledByteWriter(estCapacity);
        try
        {
            var rowMask = hasRowNulls ? rentedRowMask.AsSpan(0, rowMaskLen) : ReadOnlySpan<byte>.Empty;
            WriteV3ColumnarBody(body, meta, items, rowMask, hasRowNulls, liveCount);
            byte extraFlags = hasRowNulls ? FlagHasRowNulls : (byte)0;
            return WrapV3Frame(body.WrittenSpan, extraFlags, compression, quality);
        }
        finally
        {
            if (rentedRowMask is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedRowMask);
            }
        }
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static void WriteV3ColumnarBody<T>(
        AxonBinaryCodec.PooledByteWriter body,
        BinaryTypeMeta<T> meta,
        ReadOnlySpan<T> items,
        ReadOnlySpan<byte> rowNullMask,
        bool hasRowNulls,
        int liveCount)
    {
        var columns = meta.Columns;
        var colFlags = new byte[columns.Length];
        for (var c = 0; c < columns.Length; c++)
        {
            colFlags[c] = columns[c].InspectFlags(items, rowNullMask, hasRowNulls);
        }

        body.WriteUtf8String(typeof(T).Name);
        body.WriteVarUInt32((uint)columns.Length);
        for (var c = 0; c < columns.Length; c++)
        {
            body.WriteUtf8String(columns[c].Name);
            body.WriteByte((byte)columns[c].Kind);
            body.WriteByte(colFlags[c]);
        }

        body.WriteVarUInt32((uint)items.Length);
        if (hasRowNulls)
        {
            body.WriteBytes(rowNullMask);
        }

        for (var c = 0; c < columns.Length; c++)
        {
            columns[c].WriteColumn(body, items, rowNullMask, hasRowNulls, liveCount, colFlags[c]);
        }
    }

    private static byte[] WrapV3Frame(
        ReadOnlySpan<byte> body,
        byte extraFlags,
        AxonCompressionAlgorithm compression,
        int quality)
    {
        var flags = (byte)((extraFlags & ~FlagCompressionMask) | ((byte)compression & FlagCompressionMask));
        if (compression == AxonCompressionAlgorithm.None)
        {
            var raw = new byte[2 + body.Length];
            raw[0] = VersionV3;
            raw[1] = flags;
            body.CopyTo(raw.AsSpan(2));
            return raw;
        }

        var compressed = AxonCompression.Compress(body, compression, quality);
        using var envelope = new AxonBinaryCodec.PooledByteWriter(8 + compressed.Length);
        envelope.WriteByte(VersionV3);
        envelope.WriteByte(flags);
        envelope.WriteVarUInt32((uint)body.Length);
        envelope.WriteBytes(compressed);
        return envelope.ToArray();
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static IList<T> DeserializeBinaryV3<T>(ReadOnlySpan<byte> data)
    {
        var reader = new AxonBinaryCodec.BinarySpanReader(data);
        _ = reader.ReadByte(); // VersionV3
        var flags = reader.ReadByte();
        var alg = DecodeCompressionAlgorithm((byte)(flags & FlagCompressionMask));
        var isAotFrame = (flags & FlagAotAxonFrame) != 0;
        var hasRowNulls = (flags & FlagHasRowNulls) != 0;

        if (alg == AxonCompressionAlgorithm.None)
        {
            return isAotFrame
                ? AxonSerializer.Deserialize<T>(reader.RemainingSpan)
                : ReadV3ColumnarBody<T>(reader.RemainingSpan, hasRowNulls);
        }

        _ = reader.ReadVarUInt32(); // uncompressed length
        var (rented, len) = AxonCompression.DecompressToPooled(reader.RemainingSpan, alg);
        try
        {
            var bodySpan = rented.AsSpan(0, len);
            return isAotFrame
                ? AxonSerializer.Deserialize<T>(bodySpan)
                : ReadV3ColumnarBody<T>(bodySpan, hasRowNulls);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static List<T> ReadV3ColumnarBody<T>(ReadOnlySpan<byte> bodyData, bool hasRowNulls)
    {
        var meta = BinaryTypeMeta<T>.Instance;
        if (meta.Factory is null)
        {
            throw new AxonParseException($"Type '{typeof(T).Name}' requires a public parameterless constructor for binary deserialization.");
        }

        var reader = new AxonBinaryCodec.BinarySpanReader(bodyData);
        _ = reader.ReadUtf8String(); // type name
        var fieldCount = checked((int)reader.ReadVarUInt32());
        var incoming = new (AxonBinaryColumnar.IColumnCodec<T>? Target, AxonBinaryColumnar.BinaryTypeKind Kind, byte Flags)[fieldCount];

        for (var i = 0; i < fieldCount; i++)
        {
            var colName = reader.ReadUtf8String();
            var kind = (AxonBinaryColumnar.BinaryTypeKind)reader.ReadByte();
            var colFlags = reader.ReadByte();
            meta.ByName.TryGetValue(colName, out var target);
            incoming[i] = (target, kind, colFlags);
        }

        var rowCount = checked((int)reader.ReadVarUInt32());
        var rowNullMask = hasRowNulls
            ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(rowCount))
            : ReadOnlySpan<byte>.Empty;

        var result = new List<T>(rowCount);
        CollectionsMarshal.SetCount(result, rowCount);
        var span = CollectionsMarshal.AsSpan(result);
        var liveCount = InitializeV3Rows(span, rowNullMask, hasRowNulls, meta.Factory);

        for (var c = 0; c < fieldCount; c++)
        {
            var (target, kind, colFlags) = incoming[c];
            if (target is null)
            {
                AxonBinaryColumnar.SkipColumn(ref reader, kind, liveCount, colFlags);
            }
            else if (target.Kind == kind)
            {
                target.ReadColumn(ref reader, span, rowNullMask, hasRowNulls, liveCount, colFlags);
            }
            else
            {
                AxonBinaryColumnar.ReadColumnIntoBoxed(ref reader, span, rowNullMask, hasRowNulls, liveCount, kind, colFlags, target);
            }
        }

        return result;
    }

    private static int InitializeV3Rows<T>(Span<T> rows, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, Func<T> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (!hasRowNulls)
        {
            if (!typeof(T).IsValueType)
            {
                for (var r = 0; r < rows.Length; r++)
                {
                    rows[r] = factory.Invoke();
                }
            }

            return rows.Length;
        }

        var liveCount = 0;
        for (var r = 0; r < rows.Length; r++)
        {
            if (AxonBinaryCodec.GetBit(rowNullMask, r))
            {
                rows[r] = default!;
            }
            else
            {
                rows[r] = factory.Invoke();
                liveCount++;
            }
        }

        return liveCount;
    }

    private static AxonCompressionAlgorithm DecodeCompressionAlgorithm(byte code) => code switch
    {
        0 => AxonCompressionAlgorithm.None,
        1 => AxonCompressionAlgorithm.Brotli,
        2 => AxonCompressionAlgorithm.GZip,
#if NET11_0_OR_GREATER
        3 => AxonCompressionAlgorithm.Zstandard,
#else
        3 => throw new NotSupportedException("Zstandard binary v3 frames require .NET 11 or later."),
#endif
        _ => throw new AxonParseException($"Unknown compression algorithm code {code} in AXON binary v3 header."),
    };

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private static List<T> DeserializeBinaryV2<T>(ReadOnlySpan<byte> data)
    {
        var meta = BinaryTypeMeta<T>.Instance;
        if (meta.Factory is null)
        {
            throw new AxonParseException($"Type '{typeof(T).Name}' requires a public parameterless constructor for binary deserialization.");
        }

        using var ms = new MemoryStream(data.ToArray(), writable: false);
        using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        _ = reader.ReadByte(); // VersionV2
        _ = reader.ReadString();
        var fieldCount = reader.Read7BitEncodedInt();
        var incoming = new (AxonBinaryColumnar.IColumnCodec<T>? Target, AxonBinaryColumnar.BinaryTypeKind Kind)[fieldCount];

        for (var i = 0; i < fieldCount; i++)
        {
            var colName = reader.ReadString();
            var kind = (AxonBinaryColumnar.BinaryTypeKind)reader.ReadByte();
            meta.ByName.TryGetValue(colName, out var target);
            incoming[i] = (target, kind);
        }

        var rowCount = reader.Read7BitEncodedInt();
        var result = new List<T>(rowCount);

        for (var r = 0; r < rowCount; r++)
        {
            if (reader.ReadBoolean())
            {
                result.Add(default!);
                continue;
            }

            var item = meta.Factory();
            for (var c = 0; c < fieldCount; c++)
            {
                var (target, kind) = incoming[c];
                var value = ReadLegacyV2Value(reader, kind);
                target?.SetBoxed(ref item, value);
            }

            result.Add(item);
        }

        return result;
    }

    private static object? ReadLegacyV2Value(BinaryReader reader, AxonBinaryColumnar.BinaryTypeKind kind)
    {
        if (reader.ReadBoolean())
        {
            return null;
        }

        return kind switch
        {
            AxonBinaryColumnar.BinaryTypeKind.String => reader.ReadString(),
            AxonBinaryColumnar.BinaryTypeKind.Int32 => reader.ReadInt32(),
            AxonBinaryColumnar.BinaryTypeKind.Int64 => reader.ReadInt64(),
            AxonBinaryColumnar.BinaryTypeKind.Double => reader.ReadDouble(),
            AxonBinaryColumnar.BinaryTypeKind.Float => reader.ReadSingle(),
            AxonBinaryColumnar.BinaryTypeKind.Boolean => reader.ReadBoolean(),
            AxonBinaryColumnar.BinaryTypeKind.DateTime => DateTime.FromBinary(reader.ReadInt64()),
            AxonBinaryColumnar.BinaryTypeKind.Decimal => reader.ReadDecimal(),
            AxonBinaryColumnar.BinaryTypeKind.Int16 => reader.ReadInt16(),
            AxonBinaryColumnar.BinaryTypeKind.Byte => reader.ReadByte(),
            AxonBinaryColumnar.BinaryTypeKind.SByte => reader.ReadSByte(),
            AxonBinaryColumnar.BinaryTypeKind.UInt32 => reader.ReadUInt32(),
            AxonBinaryColumnar.BinaryTypeKind.UInt64 => reader.ReadUInt64(),
            AxonBinaryColumnar.BinaryTypeKind.UInt16 => reader.ReadUInt16(),
            AxonBinaryColumnar.BinaryTypeKind.Char => reader.ReadChar(),
            AxonBinaryColumnar.BinaryTypeKind.Guid => new Guid(reader.ReadBytes(16)),
            AxonBinaryColumnar.BinaryTypeKind.DateTimeOffset => new DateTimeOffset(reader.ReadInt64(), TimeSpan.FromTicks(reader.ReadInt64())),
            AxonBinaryColumnar.BinaryTypeKind.DateOnly => DateOnly.FromDayNumber(reader.ReadInt32()),
            AxonBinaryColumnar.BinaryTypeKind.TimeOnly => new TimeOnly(reader.ReadInt64()),
            AxonBinaryColumnar.BinaryTypeKind.TimeSpan => TimeSpan.FromTicks(reader.ReadInt64()),
            AxonBinaryColumnar.BinaryTypeKind.Half => BitConverter.UInt16BitsToHalf(reader.ReadUInt16()),
            _ => reader.ReadString(),
        };
    }

    [RequiresUnreferencedCode(ReflectionWarning)]
    [RequiresDynamicCode(DynamicCodeWarning)]
    private sealed class BinaryTypeMeta<T>
    {
        private BinaryTypeMeta()
        {
            var type = typeof(T);
            var props = AxonTypeSchemaHelper.GetOrderedProperties(type);
            Columns = new AxonBinaryColumnar.IColumnCodec<T>[props.Length];
            ByName = new Dictionary<string, AxonBinaryColumnar.IColumnCodec<T>>(props.Length, StringComparer.OrdinalIgnoreCase);

            for (var i = 0; i < props.Length; i++)
            {
                var p = props[i];
                var fieldName = AxonTypeSchemaHelper.GetFieldName(p, AxonNamingPolicy.None);
                var codec = AxonBinaryColumnar.CreateCodec<T>(p, fieldName);
                Columns[i] = codec;
                ByName[fieldName] = codec;
                ByName.TryAdd(p.Name, codec);
            }

            if (type.IsValueType)
            {
                Factory = static () => default!;
            }
            else
            {
                var ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                Factory = ctor is not null ? Expression.Lambda<Func<T>>(Expression.New(ctor)).Compile() : null;
            }
        }

        public static BinaryTypeMeta<T> Instance { get; } = new();

        public AxonBinaryColumnar.IColumnCodec<T>[] Columns { get; }

        public Dictionary<string, AxonBinaryColumnar.IColumnCodec<T>> ByName { get; }

        public Func<T>? Factory { get; }
    }
}
