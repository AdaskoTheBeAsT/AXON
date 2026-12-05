using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Axon;

/// <summary>
/// Zero-dependency span-based wire compression helpers for AXON UTF-8 and binary payloads.
/// Uses native .NET 11 <c>ZstandardEncoder</c>/<c>ZstandardDecoder</c>/<c>ZstandardDictionary</c> on <c>net11.0+</c>,
/// with native <see cref="BrotliEncoder"/>/<see cref="BrotliDecoder"/> and <see cref="GZipStream"/> across all TFMs.
/// </summary>
public static class AxonCompression
{
    private const int DefaultQuality = 3;
#if NET11_0_OR_GREATER
    private const int MaxTrustedDecompressedSize = 256 * 1024 * 1024;
#endif

    /// <summary>
    /// Gets the default wire compression algorithm for the current runtime
    /// (<c>Zstandard</c> on .NET 11+, <see cref="AxonCompressionAlgorithm.Brotli"/> on .NET 10).
    /// </summary>
    public static AxonCompressionAlgorithm DefaultAlgorithm =>
#if NET11_0_OR_GREATER
        AxonCompressionAlgorithm.Zstandard;
#else
        AxonCompressionAlgorithm.Brotli;
#endif

    /// <summary>
    /// Compresses a raw byte span using the specified compression algorithm.
    /// </summary>
    /// <param name="data">The uncompressed bytes.</param>
    /// <param name="algorithm">The compression algorithm (defaults to <see cref="DefaultAlgorithm"/>).</param>
    /// <param name="quality">The compression quality level (default: 3).</param>
    /// <returns>The compressed byte array.</returns>
    public static byte[] Compress(
        ReadOnlySpan<byte> data,
        AxonCompressionAlgorithm? algorithm = null,
        int quality = DefaultQuality)
    {
        var alg = algorithm ?? DefaultAlgorithm;
        return alg switch
        {
            AxonCompressionAlgorithm.None => data.ToArray(),
            AxonCompressionAlgorithm.Brotli => CompressBrotli(data, ClampBrotliQuality(quality)),
            AxonCompressionAlgorithm.GZip => CompressGZip(data, quality),
#if NET11_0_OR_GREATER
            AxonCompressionAlgorithm.Zstandard => CompressZstandard(data, quality),
#endif
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), alg, "Unsupported compression algorithm."),
        };
    }

    /// <summary>
    /// Decompresses a compressed byte span using the specified compression algorithm.
    /// </summary>
    /// <param name="compressed">The compressed bytes.</param>
    /// <param name="algorithm">The compression algorithm (defaults to <see cref="DefaultAlgorithm"/>).</param>
    /// <returns>The decompressed byte array.</returns>
    public static byte[] Decompress(
        ReadOnlySpan<byte> compressed,
        AxonCompressionAlgorithm? algorithm = null)
    {
        var alg = algorithm ?? DefaultAlgorithm;
        return alg switch
        {
            AxonCompressionAlgorithm.None => compressed.ToArray(),
            AxonCompressionAlgorithm.Brotli => DecompressBrotli(compressed),
            AxonCompressionAlgorithm.GZip => DecompressGZip(compressed),
#if NET11_0_OR_GREATER
            AxonCompressionAlgorithm.Zstandard => DecompressZstandard(compressed),
#endif
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), alg, "Unsupported compression algorithm."),
        };
    }

    /// <summary>
    /// Serializes a span of items into UTF-8 AXON and compresses the result without allocating an intermediate byte array.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional AXON serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="algorithm">Optional compression algorithm (defaults to <see cref="DefaultAlgorithm"/>).</param>
    /// <param name="quality">The compression quality level (default: 3).</param>
    /// <returns>The compressed UTF-8 AXON payload.</returns>
    public static byte[] SerializeCompressed<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null,
        AxonCompressionAlgorithm? algorithm = null,
        int quality = DefaultQuality)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;
        using var utf8Buf = new AxonUtf8Buffer(Math.Max(256, items.Length * Math.Max(1, typeInfo.FieldCount) * 12));
        AxonSerializer.WriteFlatSpanToUtf8Buffer(items, typeInfo, opts, blockName, utf8Buf);
        return Compress(utf8Buf.WrittenSpan, algorithm, quality);
    }

    /// <summary>
    /// Serializes a sequence of items into UTF-8 AXON and compresses the result.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional AXON serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="algorithm">Optional compression algorithm (defaults to <see cref="DefaultAlgorithm"/>).</param>
    /// <param name="quality">The compression quality level (default: 3).</param>
    /// <returns>The compressed UTF-8 AXON payload.</returns>
    public static byte[] SerializeCompressed<T>(
        IEnumerable<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null,
        AxonCompressionAlgorithm? algorithm = null,
        int quality = DefaultQuality)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(typeInfo);

        if (items is List<T> list)
        {
            return SerializeCompressed<T>(CollectionsMarshal.AsSpan(list), typeInfo, options, name, algorithm, quality);
        }

        if (items is T[] array)
        {
            return SerializeCompressed<T>(array.AsSpan(), typeInfo, options, name, algorithm, quality);
        }

        var materialized = items as List<T> ?? [.. items];
        return SerializeCompressed<T>(CollectionsMarshal.AsSpan(materialized), typeInfo, options, name, algorithm, quality);
    }

    /// <summary>
    /// Decompresses a compressed UTF-8 AXON payload and deserializes it using an AOT-safe <see cref="AxonTypeInfo{T}"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="compressed">The compressed UTF-8 AXON payload.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional AXON deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <param name="algorithm">Optional compression algorithm (defaults to <see cref="DefaultAlgorithm"/>).</param>
    /// <returns>The deserialized items.</returns>
    public static IList<T> DeserializeCompressed<T>(
        ReadOnlySpan<byte> compressed,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null,
        AxonCompressionAlgorithm? algorithm = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (compressed.IsEmpty)
        {
            return [];
        }

        var alg = algorithm ?? DefaultAlgorithm;
        if (alg == AxonCompressionAlgorithm.None)
        {
            return AxonSerializer.Deserialize(compressed, typeInfo, options, blockName);
        }

        var (rented, length) = DecompressToPooled(compressed, alg);
        try
        {
            return AxonSerializer.Deserialize(rented.AsSpan(0, length), typeInfo, options, blockName);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

#if NET11_0_OR_GREATER
    /// <summary>
    /// Compresses a raw byte span using native .NET 11 Zstandard compression with an optional pre-trained dictionary.
    /// </summary>
    /// <param name="data">The uncompressed bytes.</param>
    /// <param name="quality">The Zstandard compression quality level (default: 3).</param>
    /// <param name="dictionary">Optional pre-trained <see cref="ZstandardDictionary"/>.</param>
    /// <returns>The Zstandard-compressed bytes.</returns>
    public static byte[] CompressZstandard(
        ReadOnlySpan<byte> data,
        int quality = DefaultQuality,
        ZstandardDictionary? dictionary = null)
    {
        var clamped = Math.Clamp(quality, ZstandardCompressionOptions.MinQuality, ZstandardCompressionOptions.MaxQuality);
        var maxLen = checked((int)ZstandardEncoder.GetMaxCompressedLength(data.Length));
        var rented = ArrayPool<byte>.Shared.Rent(Math.Max(64, maxLen));
        try
        {
            var written = CompressZstandardCore(data, rented, clamped, dictionary);
            return rented.AsSpan(0, written).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Decompresses a Zstandard-compressed byte span with an optional pre-trained dictionary.
    /// </summary>
    /// <param name="compressed">The Zstandard-compressed bytes.</param>
    /// <param name="dictionary">Optional pre-trained <see cref="ZstandardDictionary"/>.</param>
    /// <returns>The decompressed bytes.</returns>
    public static byte[] DecompressZstandard(
        ReadOnlySpan<byte> compressed,
        ZstandardDictionary? dictionary = null)
    {
        if (compressed.IsEmpty)
        {
            return [];
        }

        var (rented, length) = DecompressZstandardToPooled(compressed, dictionary);
        try
        {
            return rented.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Serializes items into UTF-8 AXON and compresses the payload using native .NET 11 Zstandard
    /// with an optional pre-trained <see cref="ZstandardDictionary"/>.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="items">The items to serialize.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional AXON serialization options.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="quality">The Zstandard quality level (default: 3).</param>
    /// <param name="dictionary">Optional pre-trained <see cref="ZstandardDictionary"/>.</param>
    /// <returns>The Zstandard-compressed UTF-8 AXON payload.</returns>
    public static byte[] SerializeZstandard<T>(
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null,
        int quality = DefaultQuality,
        ZstandardDictionary? dictionary = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;
        using var utf8Buf = new AxonUtf8Buffer(Math.Max(256, items.Length * Math.Max(1, typeInfo.FieldCount) * 12));
        AxonSerializer.WriteFlatSpanToUtf8Buffer(items, typeInfo, opts, blockName, utf8Buf);
        return CompressZstandard(utf8Buf.WrittenSpan, quality, dictionary);
    }

    /// <summary>
    /// Decompresses a Zstandard-compressed UTF-8 AXON payload and deserializes it using an AOT-safe <see cref="AxonTypeInfo{T}"/>.
    /// </summary>
    /// <typeparam name="T">The target type.</typeparam>
    /// <param name="compressed">The Zstandard-compressed UTF-8 AXON bytes.</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional AXON deserialization options.</param>
    /// <param name="blockName">Optional block name filter.</param>
    /// <param name="dictionary">Optional pre-trained <see cref="ZstandardDictionary"/>.</param>
    /// <returns>The deserialized items.</returns>
    public static IList<T> DeserializeZstandard<T>(
        ReadOnlySpan<byte> compressed,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? blockName = null,
        ZstandardDictionary? dictionary = null)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (compressed.IsEmpty)
        {
            return [];
        }

        var (rented, length) = DecompressZstandardToPooled(compressed, dictionary);
        try
        {
            return AxonSerializer.Deserialize(rented.AsSpan(0, length), typeInfo, options, blockName);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Trains raw Zstandard dictionary bytes from representative AXON sample batches for a schema.
    /// Pass the returned bytes to <see cref="ZstandardDictionary.Create(ReadOnlySpan{byte})"/> to construct a reusable dictionary.
    /// </summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="sampleBatches">Representative batches of items (at least 5 batches recommended).</param>
    /// <param name="typeInfo">The compile-time or prebuilt type info.</param>
    /// <param name="options">Optional AXON serialization options matching production payloads.</param>
    /// <param name="name">Optional schema/block name.</param>
    /// <param name="maxDictionarySize">Maximum dictionary size in bytes (default: 16,384).</param>
    /// <returns>The trained Zstandard dictionary bytes.</returns>
    public static byte[] TrainDictionary<T>(
        IReadOnlyList<IReadOnlyList<T>> sampleBatches,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions? options = null,
        string? name = null,
        int maxDictionarySize = 16384)
    {
        ArgumentNullException.ThrowIfNull(sampleBatches);
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (sampleBatches.Count == 0)
        {
            throw new ArgumentException("At least one sample batch is required to train a dictionary.", nameof(sampleBatches));
        }

        var opts = options ?? AxonSerializerOptions.Default;
        var blockName = name ?? typeInfo.DefaultName;
        var lengths = new int[sampleBatches.Count];
        using var combined = new AxonUtf8Buffer(Math.Max(4096, sampleBatches.Count * 1024));

        for (var i = 0; i < sampleBatches.Count; i++)
        {
            var start = combined.WrittenSpan.Length;
            var batch = sampleBatches[i];
            if (batch is List<T> concreteList)
            {
                AxonSerializer.WriteFlatSpanToUtf8Buffer<T>(CollectionsMarshal.AsSpan(concreteList), typeInfo, opts, blockName, combined);
            }
            else if (batch is T[] concreteArray)
            {
                AxonSerializer.WriteFlatSpanToUtf8Buffer<T>(concreteArray.AsSpan(), typeInfo, opts, blockName, combined);
            }
            else
            {
                var tmp = batch.ToArray();
                AxonSerializer.WriteFlatSpanToUtf8Buffer<T>(tmp.AsSpan(), typeInfo, opts, blockName, combined);
            }

            lengths[i] = combined.WrittenSpan.Length - start;
        }

        return ZstandardDictionary.Train(combined.WrittenSpan, lengths, maxDictionarySize);
    }
#endif

    internal static (byte[] Buffer, int Length) DecompressToPooled(ReadOnlySpan<byte> compressed, AxonCompressionAlgorithm algorithm) =>
        algorithm switch
        {
            AxonCompressionAlgorithm.Brotli => DecompressBrotliToPooled(compressed),
            AxonCompressionAlgorithm.GZip => DecompressGZipToPooled(compressed),
#if NET11_0_OR_GREATER
            AxonCompressionAlgorithm.Zstandard => DecompressZstandardToPooled(compressed, dictionary: null),
#endif
            _ => throw new AxonParseException($"Unsupported compression algorithm '{algorithm}'."),
        };

    private static int ClampBrotliQuality(int quality) => Math.Clamp(quality, 0, 11);

#if !NET11_0_OR_GREATER
    private static CompressionLevel MapGZipLevel(int quality) => quality switch
    {
        <= 1 => CompressionLevel.Fastest,
        >= 9 => CompressionLevel.SmallestSize,
        _ => CompressionLevel.Optimal,
    };
#endif

    private static byte[] CompressBrotli(ReadOnlySpan<byte> data, int quality)
    {
        var maxLen = BrotliEncoder.GetMaxCompressedLength(data.Length);
        var rented = ArrayPool<byte>.Shared.Rent(Math.Max(64, maxLen));
        try
        {
            if (BrotliEncoder.TryCompress(data, rented, out var written, quality, window: 22))
            {
                return rented.AsSpan(0, written).ToArray();
            }

            return CompressBrotliStreaming(data, quality);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static byte[] CompressBrotliStreaming(ReadOnlySpan<byte> data, int quality)
    {
        using var encoder = new BrotliEncoder(quality, window: 22);
        using var output = new MemoryStream(Math.Max(64, data.Length / 2));
        var chunk = ArrayPool<byte>.Shared.Rent(16384);
        try
        {
            var remaining = data;
            while (true)
            {
                var status = encoder.Compress(remaining, chunk, out var consumed, out var written, isFinalBlock: true);
                if (written > 0)
                {
                    output.Write(chunk, 0, written);
                }

                remaining = remaining[consumed..];
                if (status == OperationStatus.Done)
                {
                    break;
                }

                if (status == OperationStatus.InvalidData)
                {
                    throw new InvalidDataException("Brotli compression failed.");
                }
            }

            return output.ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
        }
    }

    private static byte[] DecompressBrotli(ReadOnlySpan<byte> compressed)
    {
        if (compressed.IsEmpty)
        {
            return [];
        }

        var (rented, length) = DecompressBrotliToPooled(compressed);
        try
        {
            return rented.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static (byte[] Buffer, int Length) DecompressBrotliToPooled(ReadOnlySpan<byte> compressed)
    {
        using var decoder = default(BrotliDecoder);
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, compressed.Length * 4));
        var totalWritten = 0;
        var remaining = compressed;

        try
        {
            while (true)
            {
                var status = decoder.Decompress(remaining, buffer.AsSpan(totalWritten), out var consumed, out var written);
                totalWritten += written;
                remaining = remaining[consumed..];

                if (status == OperationStatus.Done)
                {
                    return (buffer, totalWritten);
                }

                if (status == OperationStatus.DestinationTooSmall)
                {
                    buffer = GrowPooledBuffer(buffer, totalWritten);
                    continue;
                }

                throw new InvalidDataException($"Brotli decompression failed with status {status}.");
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    private static byte[] CompressGZip(ReadOnlySpan<byte> data, int quality)
    {
#if NET11_0_OR_GREATER
        var clamped = Math.Clamp(quality, 0, 9);
        var maxLen = checked((int)GZipEncoder.GetMaxCompressedLength(data.Length));
        var rented = ArrayPool<byte>.Shared.Rent(Math.Max(64, maxLen));
        try
        {
            if (GZipEncoder.TryCompress(data, rented, out var written, clamped))
            {
                return rented.AsSpan(0, written).ToArray();
            }

            throw new InvalidDataException("GZip compression failed.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
#else
        var level = MapGZipLevel(quality);
        using var ms = new MemoryStream(Math.Max(64, data.Length / 2));
        using (var gzip = new GZipStream(ms, level, leaveOpen: true))
        {
            gzip.Write(data);
        }

        return ms.ToArray();
#endif
    }

    private static byte[] DecompressGZip(ReadOnlySpan<byte> compressed)
    {
        if (compressed.IsEmpty)
        {
            return [];
        }

        var (rented, length) = DecompressGZipToPooled(compressed);
        try
        {
            return rented.AsSpan(0, length).ToArray();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

#if NET11_0_OR_GREATER
    private static (byte[] Buffer, int Length) DecompressGZipToPooled(ReadOnlySpan<byte> compressed)
    {
        using var decoder = new GZipDecoder();
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, compressed.Length * 4));
        var totalWritten = 0;
        var remaining = compressed;

        try
        {
            while (true)
            {
                var status = decoder.Decompress(remaining, buffer.AsSpan(totalWritten), out var consumed, out var written);
                totalWritten += written;
                remaining = remaining[consumed..];

                if (status == OperationStatus.Done)
                {
                    return (buffer, totalWritten);
                }

                if (status == OperationStatus.DestinationTooSmall)
                {
                    buffer = GrowPooledBuffer(buffer, totalWritten);
                    continue;
                }

                throw new InvalidDataException($"GZip decompression failed with status {status}.");
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }
#else
    private static (byte[] Buffer, int Length) DecompressGZipToPooled(ReadOnlySpan<byte> compressed)
    {
        var inputCopy = ArrayPool<byte>.Shared.Rent(compressed.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, compressed.Length * 4));
        try
        {
            compressed.CopyTo(inputCopy);
            using var ms = new MemoryStream(inputCopy, 0, compressed.Length, writable: false);
            using var gzip = new GZipStream(ms, CompressionMode.Decompress, leaveOpen: false);
            var totalRead = 0;

            while (true)
            {
                if (totalRead == buffer.Length)
                {
                    buffer = GrowPooledBuffer(buffer, totalRead);
                }

                var read = gzip.Read(buffer, totalRead, buffer.Length - totalRead);
                if (read == 0)
                {
                    return (buffer, totalRead);
                }

                totalRead += read;
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(inputCopy);
        }
    }
#endif

#if NET11_0_OR_GREATER
    private static int CompressZstandardCore(
        ReadOnlySpan<byte> source,
        Span<byte> destination,
        int quality,
        ZstandardDictionary? dictionary)
    {
        if (dictionary is null)
        {
            if (ZstandardEncoder.TryCompress(source, destination, out var written, quality, ZstandardCompressionOptions.DefaultWindowLog2))
            {
                return written;
            }
        }
        else
        {
            var opts = new ZstandardCompressionOptions
            {
                Quality = quality,
                Dictionary = dictionary,
            };
            using var encoder = new ZstandardEncoder(opts);
            encoder.SetSourceLength(source.Length);
            var status = encoder.Compress(source, destination, out _, out var written, isFinalBlock: true);
            if (status == OperationStatus.Done)
            {
                return written;
            }
        }

        throw new InvalidDataException("Zstandard compression failed.");
    }

    private static (byte[] Buffer, int Length) DecompressZstandardToPooled(
        ReadOnlySpan<byte> compressed,
        ZstandardDictionary? dictionary)
    {
        if (ZstandardDecoder.TryGetMaxDecompressedLength(compressed, out var maxLen)
            && maxLen is >= 0 and <= MaxTrustedDecompressedSize)
        {
            var fastBuf = ArrayPool<byte>.Shared.Rent(Math.Max(1, (int)maxLen));
            var ok = dictionary is null
                ? ZstandardDecoder.TryDecompress(compressed, fastBuf.AsSpan(0, (int)maxLen), out var written)
                : ZstandardDecoder.TryDecompress(compressed, fastBuf.AsSpan(0, (int)maxLen), out written, dictionary);
            if (ok)
            {
                return (fastBuf, written);
            }

            ArrayPool<byte>.Shared.Return(fastBuf);
        }

        return DecompressZstandardStreamingToPooled(compressed, dictionary);
    }

    private static (byte[] Buffer, int Length) DecompressZstandardStreamingToPooled(
        ReadOnlySpan<byte> compressed,
        ZstandardDictionary? dictionary)
    {
        using var decoder = dictionary is not null ? new ZstandardDecoder(dictionary) : new ZstandardDecoder();
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(256, compressed.Length * 4));
        var totalWritten = 0;
        var remaining = compressed;

        try
        {
            while (true)
            {
                var status = decoder.Decompress(remaining, buffer.AsSpan(totalWritten), out var consumed, out var written);
                totalWritten += written;
                remaining = remaining[consumed..];

                if (status == OperationStatus.Done)
                {
                    return (buffer, totalWritten);
                }

                if (status == OperationStatus.DestinationTooSmall)
                {
                    buffer = GrowPooledBuffer(buffer, totalWritten);
                    continue;
                }

                throw new InvalidDataException($"Zstandard decompression failed with status {status}.");
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }
#endif

    private static byte[] GrowPooledBuffer(byte[] current, int validLength)
    {
        var next = ArrayPool<byte>.Shared.Rent(checked(current.Length * 2));
        current.AsSpan(0, validLength).CopyTo(next);
        ArrayPool<byte>.Shared.Return(current);
        return next;
    }
}
