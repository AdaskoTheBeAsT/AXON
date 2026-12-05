using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text.Unicode;

namespace Axon;

/// <summary>
/// SIMD bitmask row scanner and UTF-8 line/validation helpers using AVX-512, AVX2, and SSE2/AdvSimd.
/// </summary>
public static class AxonSimdRowScanner
{
    private static readonly SearchValues<byte> Utf8LineBreak = SearchValues.Create("\r\n"u8);

    /// <summary>
    /// Scans a UTF-16 AXON row with SIMD bitmasks and writes every delimiter position into <paramref name="delimPositions"/>.
    /// Returns <c>false</c> if the row contains quotes (<c>"</c>), escapes (<c>\</c>), or more delimiters than <paramref name="delimPositions"/> can hold.
    /// </summary>
    /// <param name="line">The raw row line span.</param>
    /// <param name="delimiter">The field delimiter character.</param>
    /// <param name="delimPositions">Destination buffer receiving 0-based delimiter indices.</param>
    /// <param name="delimCount">The number of delimiter indices written.</param>
    /// <returns><c>true</c> if the row is unquoted/unescaped and all delimiter positions fit; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static bool TrySplitSimpleRow(ReadOnlySpan<char> line, char delimiter, Span<int> delimPositions, out int delimCount)
    {
        var len = line.Length;
        delimCount = 0;
        if (len == 0)
        {
            return true;
        }

        ref var src = ref MemoryMarshal.GetReference(line);
        ref var dst = ref MemoryMarshal.GetReference(delimPositions);
        var maxOut = delimPositions.Length;
        var i = 0;

        if (Vector256.IsHardwareAccelerated && len >= Vector256<ushort>.Count)
        {
            if (!ScanUtf16Vector256(ref src, len, delimiter, ref dst, maxOut, ref i, ref delimCount))
            {
                return false;
            }
        }
        else if (Vector128.IsHardwareAccelerated && len >= Vector128<ushort>.Count && !ScanUtf16Vector128(ref src, len, delimiter, ref dst, maxOut, ref i, ref delimCount))
        {
            return false;
        }

        return ScanUtf16Scalar(ref src, len, delimiter, ref dst, maxOut, i, ref delimCount);
    }

    /// <summary>
    /// Scans a UTF-8 AXON row with SIMD bitmasks (64 bytes/load on AVX-512, 32 on AVX2, 16 on SSE2/NEON)
    /// and writes every delimiter byte offset into <paramref name="delimPositions"/>.
    /// Returns <c>false</c> if the row contains quotes (<c>"</c>), escapes (<c>\</c>), or exceeds buffer capacity.
    /// </summary>
    /// <param name="line">The raw UTF-8 row line span.</param>
    /// <param name="delimiter">The ASCII field delimiter byte.</param>
    /// <param name="delimPositions">Destination buffer receiving 0-based byte offsets of delimiters.</param>
    /// <param name="delimCount">The number of delimiter offsets written.</param>
    /// <returns><c>true</c> if the row is unquoted/unescaped and all delimiter offsets fit; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static bool TrySplitSimpleRowUtf8(ReadOnlySpan<byte> line, byte delimiter, Span<int> delimPositions, out int delimCount)
    {
        var len = line.Length;
        delimCount = 0;
        if (len == 0)
        {
            return true;
        }

        ref var src = ref MemoryMarshal.GetReference(line);
        ref var dst = ref MemoryMarshal.GetReference(delimPositions);
        var maxOut = delimPositions.Length;
        var i = 0;

        if (Vector512.IsHardwareAccelerated && len >= Vector512<byte>.Count && !ScanUtf8Vector512(ref src, len, delimiter, ref dst, maxOut, ref i, ref delimCount))
        {
            return false;
        }

        if (Vector256.IsHardwareAccelerated && len - i >= Vector256<byte>.Count)
        {
            if (!ScanUtf8Vector256(ref src, len, delimiter, ref dst, maxOut, ref i, ref delimCount))
            {
                return false;
            }
        }
        else if (Vector128.IsHardwareAccelerated && len - i >= Vector128<byte>.Count && !ScanUtf8Vector128(ref src, len, delimiter, ref dst, maxOut, ref i, ref delimCount))
        {
            return false;
        }

        return ScanUtf8Scalar(ref src, len, delimiter, ref dst, maxOut, i, ref delimCount);
    }

    /// <summary>
    /// Validates that <paramref name="utf8"/> contains well-formed UTF-8 bytes, throwing an
    /// <see cref="AxonParseException"/> with the exact invalid byte offset on .NET 11 and later.
    /// </summary>
    /// <param name="utf8">The UTF-8 byte span to validate.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ValidateUtf8Strict(ReadOnlySpan<byte> utf8)
    {
#if NET11_0_OR_GREATER
        var invalidIndex = Utf8.IndexOfInvalidSubsequence(utf8);
        if (invalidIndex >= 0)
        {
            ThrowInvalidUtf8(invalidIndex);
        }
#else
        if (!Utf8.IsValid(utf8))
        {
            ThrowInvalidUtf8(-1);
        }
#endif
    }

    /// <summary>
    /// Validates that <paramref name="utf16"/> contains well-formed UTF-16 code units (no unpaired surrogates),
    /// using .NET 11 SIMD <c>Utf16.IndexOfInvalidSubsequence</c> when available.
    /// </summary>
    /// <param name="utf16">The UTF-16 character span to validate.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ValidateUtf16Strict(ReadOnlySpan<char> utf16)
    {
#if NET11_0_OR_GREATER
        var invalidIndex = Utf16.IndexOfInvalidSubsequence(utf16);
        if (invalidIndex >= 0)
        {
            ThrowInvalidUtf16(invalidIndex);
        }
#else
        var i = 0;
        while (i < utf16.Length)
        {
            var c = utf16[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= utf16.Length || !char.IsLowSurrogate(utf16[i + 1]))
                {
                    ThrowInvalidUtf16(i);
                }

                i += 2;
                continue;
            }

            if (char.IsLowSurrogate(c))
            {
                ThrowInvalidUtf16(i);
            }

            i++;
        }
#endif
    }

    /// <summary>
    /// Advances <paramref name="pos"/> to the next non-empty data row in a UTF-8 AXON block.
    /// Returns <c>false</c> when the block terminator (<c>~</c> or <c>@end</c>) or end of input is reached.
    /// </summary>
    /// <param name="input">The full UTF-8 AXON span.</param>
    /// <param name="pos">The current byte offset, updated past the returned line or terminator.</param>
    /// <param name="isLegacy"><c>true</c> for legacy <c>@data</c>/<c>@end</c> blocks; <c>false</c> for compact <c>~</c> blocks.</param>
    /// <param name="rawLine">The raw UTF-8 row line without line breaks.</param>
    /// <returns><c>true</c> if a data row was read; <c>false</c> at end of block or end of input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryReadNextUtf8BlockRow(ReadOnlySpan<byte> input, ref int pos, bool isLegacy, out ReadOnlySpan<byte> rawLine)
    {
        var len = input.Length;
        while (pos < len)
        {
            var line = ReadNextUtf8RawLine(input, ref pos);
            if (line.IsEmpty)
            {
                continue;
            }

            if (IsUtf8BlockEnd(line, isLegacy))
            {
                rawLine = default;
                return false;
            }

            if (line[0] <= (byte)' ' && TrimAsciiWhitespace(line).IsEmpty)
            {
                continue;
            }

            rawLine = line;
            return true;
        }

        rawLine = default;
        return false;
    }

    /// <summary>
    /// Advances <paramref name="pos"/> to the next non-empty data row in a UTF-8 AXON block,
    /// returning the byte start offset and length within <paramref name="input"/> for zero-copy slicing.
    /// </summary>
    /// <param name="input">The full UTF-8 AXON span.</param>
    /// <param name="pos">The current byte offset, updated past the returned line or terminator.</param>
    /// <param name="isLegacy"><c>true</c> for legacy <c>@data</c>/<c>@end</c> blocks; <c>false</c> for compact <c>~</c> blocks.</param>
    /// <param name="lineStart">The 0-based byte start offset of the row line inside <paramref name="input"/>.</param>
    /// <param name="lineLength">The byte length of the row line (excluding line breaks).</param>
    /// <returns><c>true</c> if a data row was read; <c>false</c> at end of block or end of input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryReadNextUtf8BlockRowRange(
        ReadOnlySpan<byte> input,
        ref int pos,
        bool isLegacy,
        out int lineStart,
        out int lineLength)
    {
        var len = input.Length;
        while (pos < len)
        {
            var start = pos;
            var remaining = input[start..];
            var lineEnd = remaining.IndexOfAny(Utf8LineBreak);
            int rawLen;
            if (lineEnd < 0)
            {
                rawLen = remaining.Length;
                pos = len;
            }
            else
            {
                rawLen = lineEnd;
                pos = start + lineEnd + 1;
                if (pos < len && remaining[lineEnd] == (byte)'\r' && input[pos] == (byte)'\n')
                {
                    pos++;
                }
            }

            if (rawLen == 0)
            {
                continue;
            }

            var line = input.Slice(start, rawLen);
            if (IsUtf8BlockEnd(line, isLegacy))
            {
                lineStart = 0;
                lineLength = 0;
                return false;
            }

            if (line[0] <= (byte)' ' && TrimAsciiWhitespace(line).IsEmpty)
            {
                continue;
            }

            lineStart = start;
            lineLength = rawLen;
            return true;
        }

        lineStart = 0;
        lineLength = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<byte> ReadNextUtf8RawLine(ReadOnlySpan<byte> input, ref int pos)
    {
        var remaining = input[pos..];
        var lineEnd = remaining.IndexOfAny(Utf8LineBreak);
        if (lineEnd < 0)
        {
            pos = input.Length;
            return remaining;
        }

        var line = remaining[..lineEnd];
        pos += lineEnd + 1;
        if (pos < input.Length && remaining[lineEnd] == (byte)'\r' && input[pos] == (byte)'\n')
        {
            pos++;
        }

        return line;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsUtf8BlockEnd(ReadOnlySpan<byte> rawLine, bool isLegacy)
    {
        if (isLegacy)
        {
            return TrimAsciiWhitespace(rawLine).SequenceEqual("@end"u8);
        }

        return rawLine.Length >= 1 && rawLine[0] == (byte)'~' && TrimAsciiWhitespace(rawLine).Length == 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<byte> TrimAsciiWhitespace(ReadOnlySpan<byte> span)
    {
        var start = 0;
        var end = span.Length;
        while (start < end && IsAsciiWhitespace(span[start]))
        {
            start++;
        }

        while (end > start && IsAsciiWhitespace(span[end - 1]))
        {
            end--;
        }

        return span.Slice(start, end - start);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsAsciiWhitespace(byte b) =>
        b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EmitMaskBits(uint mask, int chunkBase, ref int dst, int maxOut, ref int count)
    {
        while (mask != 0)
        {
            if (count >= maxOut)
            {
                return false;
            }

            Unsafe.Add(ref dst, count++) = chunkBase + BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EmitMaskBits64(ulong mask, int chunkBase, ref int dst, int maxOut, ref int count)
    {
        while (mask != 0)
        {
            if (count >= maxOut)
            {
                return false;
            }

            Unsafe.Add(ref dst, count++) = chunkBase + BitOperations.TrailingZeroCount(mask);
            mask &= mask - 1;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ScanUtf16Vector256(ref char src, int len, char delimiter, ref int dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector256.Create((ushort)delimiter);
        var vQuote = Vector256.Create((ushort)'"');
        var vSlash = Vector256.Create((ushort)'\\');
        var limit = len - Vector256<ushort>.Count;

        while (i <= limit)
        {
            var v = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, i)));
            if ((Vector256.Equals(v, vQuote) | Vector256.Equals(v, vSlash)) != Vector256<ushort>.Zero)
            {
                return false;
            }

            var mask = Vector256.Equals(v, vDelim).ExtractMostSignificantBits();
            if (mask != 0 && !EmitMaskBits(mask, i, ref dst, maxOut, ref count))
            {
                return false;
            }

            i += Vector256<ushort>.Count;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ScanUtf16Vector128(ref char src, int len, char delimiter, ref int dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector128.Create((ushort)delimiter);
        var vQuote = Vector128.Create((ushort)'"');
        var vSlash = Vector128.Create((ushort)'\\');
        var limit = len - Vector128<ushort>.Count;

        while (i <= limit)
        {
            var v = Vector128.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, i)));
            if ((Vector128.Equals(v, vQuote) | Vector128.Equals(v, vSlash)) != Vector128<ushort>.Zero)
            {
                return false;
            }

            var mask = Vector128.Equals(v, vDelim).ExtractMostSignificantBits();
            if (mask != 0 && !EmitMaskBits(mask, i, ref dst, maxOut, ref count))
            {
                return false;
            }

            i += Vector128<ushort>.Count;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ScanUtf16Scalar(ref char src, int len, char delimiter, ref int dst, int maxOut, int i, ref int count)
    {
        for (; i < len; i++)
        {
            var c = Unsafe.Add(ref src, i);
            if (c is '"' or '\\')
            {
                return false;
            }

            if (c == delimiter)
            {
                if (count >= maxOut)
                {
                    return false;
                }

                Unsafe.Add(ref dst, count++) = i;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ScanUtf8Vector512(ref byte src, int len, byte delimiter, ref int dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector512.Create(delimiter);
        var vQuote = Vector512.Create((byte)'"');
        var vSlash = Vector512.Create((byte)'\\');
        var limit = len - Vector512<byte>.Count;

        while (i <= limit)
        {
            var v = Vector512.LoadUnsafe(ref Unsafe.Add(ref src, i));
            if ((Vector512.Equals(v, vQuote) | Vector512.Equals(v, vSlash)) != Vector512<byte>.Zero)
            {
                return false;
            }

            var mask = Vector512.Equals(v, vDelim).ExtractMostSignificantBits();
            if (mask != 0 && !EmitMaskBits64(mask, i, ref dst, maxOut, ref count))
            {
                return false;
            }

            i += Vector512<byte>.Count;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ScanUtf8Vector256(ref byte src, int len, byte delimiter, ref int dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector256.Create(delimiter);
        var vQuote = Vector256.Create((byte)'"');
        var vSlash = Vector256.Create((byte)'\\');
        var limit = len - Vector256<byte>.Count;

        while (i <= limit)
        {
            var v = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, i));
            if ((Vector256.Equals(v, vQuote) | Vector256.Equals(v, vSlash)) != Vector256<byte>.Zero)
            {
                return false;
            }

            var mask = Vector256.Equals(v, vDelim).ExtractMostSignificantBits();
            if (mask != 0 && !EmitMaskBits(mask, i, ref dst, maxOut, ref count))
            {
                return false;
            }

            i += Vector256<byte>.Count;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool ScanUtf8Vector128(ref byte src, int len, byte delimiter, ref int dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector128.Create(delimiter);
        var vQuote = Vector128.Create((byte)'"');
        var vSlash = Vector128.Create((byte)'\\');
        var limit = len - Vector128<byte>.Count;

        while (i <= limit)
        {
            var v = Vector128.LoadUnsafe(ref Unsafe.Add(ref src, i));
            if ((Vector128.Equals(v, vQuote) | Vector128.Equals(v, vSlash)) != Vector128<byte>.Zero)
            {
                return false;
            }

            var mask = Vector128.Equals(v, vDelim).ExtractMostSignificantBits();
            if (mask != 0 && !EmitMaskBits(mask, i, ref dst, maxOut, ref count))
            {
                return false;
            }

            i += Vector128<byte>.Count;
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool ScanUtf8Scalar(ref byte src, int len, byte delimiter, ref int dst, int maxOut, int i, ref int count)
    {
        for (; i < len; i++)
        {
            var b = Unsafe.Add(ref src, i);
            if (b is (byte)'"' or (byte)'\\')
            {
                return false;
            }

            if (b == delimiter)
            {
                if (count >= maxOut)
                {
                    return false;
                }

                Unsafe.Add(ref dst, count++) = i;
            }
        }

        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidUtf8(int offset) =>
        throw new AxonParseException(
            offset >= 0
                ? $"Invalid UTF-8 byte sequence at byte offset {offset}."
                : "Invalid UTF-8 byte sequence.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidUtf16(int offset) =>
        throw new AxonParseException($"Invalid UTF-16 surrogate sequence at char offset {offset}.");
}
