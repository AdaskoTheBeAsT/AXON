using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Axon;

/// <summary>
/// Pure managed hardware-intrinsics SIMD kernels (AVX-512, AVX2, SSE2/NEON) for AXON boolean bit-packing,
/// UTF-8 structural field indexing, and ZigZag+VarInt delta codecs with zero P/Invoke overhead.
/// </summary>
public static class AxonSimdKernels
{
    /// <summary>
    /// High-bit tag applied by <see cref="TryIndexFieldsUtf8"/> to distinguish line-feed (<c>\n</c>) offsets
    /// from field delimiter offsets within a single <see cref="uint"/> offset tape entry.
    /// </summary>
    public const uint LineFeedTag = 0x8000_0000u;

    /// <summary>
    /// Mask that strips <see cref="LineFeedTag"/> to recover the 0-based byte offset.
    /// </summary>
    public const uint OffsetMask = 0x7FFF_FFFFu;

    /// <summary>
    /// Packs a span of boolean bytes (non-zero = <c>true</c>, zero = <c>false</c>) into a LSB-first bit-packed byte buffer
    /// using AVX-512 (64 bools/iter), AVX2 (32 bools/iter), or Vector128 (16 bools/iter).
    /// </summary>
    /// <param name="source">Source boolean bytes.</param>
    /// <param name="destination">Destination bit-packed buffer (at least <c>(source.Length + 7) &gt;&gt; 3</c> bytes).</param>
    /// <returns>The number of packed bytes written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int PackBooleans(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var len = source.Length;
        var packedLen = (len + 7) >> 3;
        if (packedLen == 0)
        {
            return 0;
        }

        if (destination.Length < packedLen)
        {
            ThrowDestinationTooSmall();
        }

        ref var src = ref MemoryMarshal.GetReference(source);
        ref var dst = ref MemoryMarshal.GetReference(destination);
        var i = 0;
        var dstIdx = 0;

        if (BitConverter.IsLittleEndian)
        {
            if (Vector512.IsHardwareAccelerated && len >= 64)
            {
                PackBooleansVector512(ref src, ref dst, len, ref i, ref dstIdx);
            }

            if (Vector256.IsHardwareAccelerated && len - i >= 32)
            {
                PackBooleansVector256(ref src, ref dst, len, ref i, ref dstIdx);
            }

            if (Vector128.IsHardwareAccelerated && len - i >= 16)
            {
                PackBooleansVector128(ref src, ref dst, len, ref i, ref dstIdx);
            }
        }

        PackBooleansScalar(ref src, ref dst, len, i, dstIdx);
        return packedLen;
    }

    /// <summary>
    /// Packs a span of <see cref="bool"/> values into a LSB-first bit-packed byte buffer using SIMD.
    /// </summary>
    /// <param name="source">Source booleans.</param>
    /// <param name="destination">Destination bit-packed buffer (at least <c>(source.Length + 7) &gt;&gt; 3</c> bytes).</param>
    /// <returns>The number of packed bytes written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int PackBooleans(ReadOnlySpan<bool> source, Span<byte> destination) =>
        PackBooleans(MemoryMarshal.AsBytes(source), destination);

    /// <summary>
    /// Unpacks a LSB-first bit-packed byte buffer into a byte span (<c>0</c> or <c>1</c> per element)
    /// using AVX2 (32 bools/iter) or Vector128 (16 bools/iter).
    /// </summary>
    /// <param name="packed">Source bit-packed bytes.</param>
    /// <param name="destination">Destination boolean byte span.</param>
    /// <returns>The number of boolean bytes written (<c>destination.Length</c>).</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int UnpackBooleans(ReadOnlySpan<byte> packed, Span<byte> destination)
    {
        var len = destination.Length;
        if (len == 0)
        {
            return 0;
        }

        var requiredBytes = (len + 7) >> 3;
        if (packed.Length < requiredBytes)
        {
            ThrowSourceTooSmall();
        }

        ref var src = ref MemoryMarshal.GetReference(packed);
        ref var dst = ref MemoryMarshal.GetReference(destination);
        var outIdx = 0;
        var byteIdx = 0;

        if (BitConverter.IsLittleEndian)
        {
            if (Avx2.IsSupported && len >= 32)
            {
                UnpackBooleansAvx2(ref src, ref dst, len, ref byteIdx, ref outIdx);
            }

            if (Vector128.IsHardwareAccelerated && len - outIdx >= 16)
            {
                UnpackBooleansVector128(ref src, ref dst, len, ref byteIdx, ref outIdx);
            }
        }

        UnpackBooleansScalar(ref src, ref dst, len, byteIdx, outIdx);
        return len;
    }

    /// <summary>
    /// Unpacks a LSB-first bit-packed byte buffer directly into a <see cref="bool"/> span using SIMD.
    /// </summary>
    /// <param name="packed">Source bit-packed bytes.</param>
    /// <param name="destination">Destination boolean span.</param>
    /// <returns>The number of booleans written (<c>destination.Length</c>).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int UnpackBooleans(ReadOnlySpan<byte> packed, Span<bool> destination) =>
        UnpackBooleans(packed, MemoryMarshal.AsBytes(destination));

    /// <summary>
    /// Performs a single-pass SIMD structural scan over a UTF-8 AXON block body, recording every
    /// <paramref name="delimiter"/> offset and every <c>\n</c> offset (tagged with <see cref="LineFeedTag"/>)
    /// into <paramref name="offsets"/>. Returns <c>false</c> if the input contains quotes (<c>"</c>),
    /// escapes (<c>\</c>), carriage returns (<c>\r</c>), or more markers than <paramref name="offsets"/> can hold.
    /// </summary>
    /// <param name="input">The UTF-8 AXON block body bytes.</param>
    /// <param name="delimiter">The ASCII field delimiter byte.</param>
    /// <param name="offsets">Destination offset tape buffer.</param>
    /// <param name="count">Number of structural offsets written.</param>
    /// <returns><c>true</c> if the entire span was indexed cleanly; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryIndexFieldsUtf8(ReadOnlySpan<byte> input, byte delimiter, Span<uint> offsets, out int count) =>
        IndexFieldsUtf8Prefix(input, delimiter, offsets, out count) == input.Length;

    /// <summary>
    /// Scans the longest clean prefix of <paramref name="input"/> (free of quotes, escapes, and carriage returns)
    /// whose structural markers fit in <paramref name="offsets"/>, returning the exact byte offset reached cleanly.
    /// Every delimiter and <c>\n</c> (tagged with <see cref="LineFeedTag"/>) in <c>input[..returnedIndex]</c>
    /// is recorded in <c>offsets[..count]</c>.
    /// </summary>
    /// <param name="input">The UTF-8 AXON block body bytes.</param>
    /// <param name="delimiter">The ASCII field delimiter byte.</param>
    /// <param name="offsets">Destination offset tape buffer.</param>
    /// <param name="count">Number of structural offsets written.</param>
    /// <returns>The exclusive byte index up to which all structural markers were recorded cleanly.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int IndexFieldsUtf8Prefix(ReadOnlySpan<byte> input, byte delimiter, Span<uint> offsets, out int count)
    {
        count = 0;
        var len = input.Length;
        if (len == 0)
        {
            return 0;
        }

        ref var src = ref MemoryMarshal.GetReference(input);
        ref var dst = ref MemoryMarshal.GetReference(offsets);
        var maxOut = offsets.Length;
        var i = 0;

        if (Vector512.IsHardwareAccelerated && len >= 64)
        {
            _ = IndexFieldsVector512(ref src, len, delimiter, ref dst, maxOut, ref i, ref count);
        }

        if (Vector256.IsHardwareAccelerated && len - i >= 32)
        {
            _ = IndexFieldsVector256(ref src, len, delimiter, ref dst, maxOut, ref i, ref count);
        }

        if (Vector128.IsHardwareAccelerated && len - i >= 16)
        {
            _ = IndexFieldsVector128(ref src, len, delimiter, ref dst, maxOut, ref i, ref count);
        }

        _ = IndexFieldsScalar(ref src, len, delimiter, ref dst, maxOut, ref i, ref count);
        return i;
    }

    /// <summary>
    /// Encodes a contiguous span of 32-bit signed integers using AXON Binary v3 ZigZag + VarInt delta encoding,
    /// using an AVX2 8-wide fast path when consecutive signed deltas fit in a single byte (<c>-64..+63</c>).
    /// </summary>
    /// <param name="source">Source integers.</param>
    /// <param name="destination">Destination wire buffer.</param>
    /// <returns>The number of encoded bytes written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int EncodeDeltaVarInt32(ReadOnlySpan<int> source, Span<byte> destination)
    {
        long prev = 0;
        return EncodeDeltaVarInt32(source, destination, ref prev);
    }

    /// <summary>
    /// Encodes a contiguous chunk of 32-bit signed integers using AXON Binary v3 ZigZag + VarInt delta encoding,
    /// carrying <paramref name="previous"/> across chunk boundaries.
    /// </summary>
    /// <param name="source">Source integers.</param>
    /// <param name="destination">Destination wire buffer.</param>
    /// <param name="previous">Running previous value updated on exit.</param>
    /// <returns>The number of encoded bytes written.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int EncodeDeltaVarInt32(ReadOnlySpan<int> source, Span<byte> destination, ref long previous)
    {
        var len = source.Length;
        if (len == 0)
        {
            return 0;
        }

        ref var src = ref MemoryMarshal.GetReference(source);
        ref var dst = ref MemoryMarshal.GetReference(destination);
        var dstLen = destination.Length;
        var pos = 0;
        var i = 0;
        var prev = previous;

        if (Avx2.IsSupported && BitConverter.IsLittleEndian && len >= 9)
        {
            var first = src;
            pos = EncodeOneDeltaScalar(first, prev, ref dst, dstLen, pos);
            prev = first;
            i = 1;
            EncodeDeltaVarInt32Avx2(ref src, len, ref dst, dstLen, ref i, ref pos, ref prev);
        }

        for (; i < len; i++)
        {
            var current = Unsafe.Add(ref src, i);
            pos = EncodeOneDeltaScalar(current, prev, ref dst, dstLen, pos);
            prev = current;
        }

        previous = prev;
        return pos;
    }

    /// <summary>
    /// Decodes AXON Binary v3 ZigZag + VarInt delta-encoded 32-bit signed integers into <paramref name="destination"/>,
    /// using an AVX2 8-wide vectorized prefix-sum fast path when 8 consecutive varints are 1-byte values.
    /// </summary>
    /// <param name="source">Encoded wire bytes.</param>
    /// <param name="destination">Destination integer span.</param>
    /// <returns>The number of bytes consumed from <paramref name="source"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int DecodeDeltaVarInt32(ReadOnlySpan<byte> source, Span<int> destination)
    {
        long prev = 0;
        return DecodeDeltaVarInt32(source, destination, ref prev);
    }

    /// <summary>
    /// Decodes a chunk of AXON Binary v3 ZigZag + VarInt delta-encoded 32-bit signed integers into
    /// <paramref name="destination"/>, carrying <paramref name="previous"/> across chunk boundaries.
    /// </summary>
    /// <param name="source">Encoded wire bytes.</param>
    /// <param name="destination">Destination integer span.</param>
    /// <param name="previous">Running previous value updated on exit.</param>
    /// <returns>The number of bytes consumed from <paramref name="source"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static int DecodeDeltaVarInt32(ReadOnlySpan<byte> source, Span<int> destination, ref long previous)
    {
        var count = destination.Length;
        if (count == 0)
        {
            return 0;
        }

        ref var src = ref MemoryMarshal.GetReference(source);
        ref var dst = ref MemoryMarshal.GetReference(destination);
        var srcLen = source.Length;
        var pos = 0;
        var i = 0;
        var prev = previous;

        if (Avx2.IsSupported && BitConverter.IsLittleEndian && count >= 8)
        {
            DecodeDeltaVarInt32Avx2(ref src, srcLen, ref dst, count, ref i, ref pos, ref prev);
        }

        for (; i < count; i++)
        {
            pos = DecodeOneDeltaScalar(ref src, srcLen, pos, prev, out prev);
            Unsafe.Add(ref dst, i) = unchecked((int)prev);
        }

        previous = prev;
        return pos;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void PackBooleansVector512(ref byte src, ref byte dst, int len, ref int i, ref int dstIdx)
    {
        var zero = Vector512<byte>.Zero;
        var limit = len - 64;
        while (i <= limit)
        {
            var v = Vector512.LoadUnsafe(ref Unsafe.Add(ref src, i));
            var mask = ~Vector512.Equals(v, zero).ExtractMostSignificantBits();
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, dstIdx), mask);
            i += 64;
            dstIdx += 8;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void PackBooleansVector256(ref byte src, ref byte dst, int len, ref int i, ref int dstIdx)
    {
        var zero = Vector256<byte>.Zero;
        var limit = len - 32;
        while (i <= limit)
        {
            var v = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, i));
            var mask = ~Vector256.Equals(v, zero).ExtractMostSignificantBits();
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, dstIdx), mask);
            i += 32;
            dstIdx += 4;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void PackBooleansVector128(ref byte src, ref byte dst, int len, ref int i, ref int dstIdx)
    {
        var zero = Vector128<byte>.Zero;
        var limit = len - 16;
        while (i <= limit)
        {
            var v = Vector128.LoadUnsafe(ref Unsafe.Add(ref src, i));
            var mask = (ushort)~Vector128.Equals(v, zero).ExtractMostSignificantBits();
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, dstIdx), mask);
            i += 16;
            dstIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void PackBooleansScalar(ref byte src, ref byte dst, int len, int i, int dstIdx)
    {
        while (i < len)
        {
            var bits = 0;
            var rem = Math.Min(8, len - i);
            for (var b = 0; b < rem; b++)
            {
                if (Unsafe.Add(ref src, i + b) != 0)
                {
                    bits |= 1 << b;
                }
            }

            Unsafe.Add(ref dst, dstIdx++) = (byte)bits;
            i += rem;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UnpackBooleansAvx2(ref byte src, ref byte dst, int len, ref int byteIdx, ref int outIdx)
    {
        var shufMask = Vector256.Create(0x0000_0000_0000_0000UL, 0x0101_0101_0101_0101UL, 0x0202_0202_0202_0202UL, 0x0303_0303_0303_0303UL).AsByte();
        var bitMask = Vector256.Create(0x8040_2010_0804_0201UL).AsByte();
        var ones = Vector256.Create((byte)1);
        var limit = len - 32;

        while (outIdx <= limit)
        {
            var packed4 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, byteIdx));
            var bcast = Vector256.Create(packed4).AsByte();
            var shuf = Avx2.Shuffle(bcast, shufMask);
            var eq = Vector256.Equals(shuf & bitMask, bitMask);
            (eq & ones).StoreUnsafe(ref Unsafe.Add(ref dst, outIdx));
            outIdx += 32;
            byteIdx += 4;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void UnpackBooleansVector128(ref byte src, ref byte dst, int len, ref int byteIdx, ref int outIdx)
    {
        var shufMask = Vector128.Create(0x0000_0000_0000_0000UL, 0x0101_0101_0101_0101UL).AsByte();
        var bitMask = Vector128.Create(0x8040_2010_0804_0201UL).AsByte();
        var ones = Vector128.Create((byte)1);
        var limit = len - 16;

        while (outIdx <= limit)
        {
            var packed2 = Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref src, byteIdx));
            var bcast = Vector128.Create(packed2).AsByte();
            var shuf = Vector128.Shuffle(bcast, shufMask);
            var eq = Vector128.Equals(shuf & bitMask, bitMask);
            (eq & ones).StoreUnsafe(ref Unsafe.Add(ref dst, outIdx));
            outIdx += 16;
            byteIdx += 2;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void UnpackBooleansScalar(ref byte src, ref byte dst, int len, int byteIdx, int outIdx)
    {
        while (outIdx < len)
        {
            var packedByte = Unsafe.Add(ref src, byteIdx++);
            var rem = Math.Min(8, len - outIdx);
            for (var b = 0; b < rem; b++)
            {
                Unsafe.Add(ref dst, outIdx++) = (byte)((packedByte >> b) & 1);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IndexFieldsVector512(ref byte src, int len, byte delimiter, ref uint dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector512.Create(delimiter);
        var vLf = Vector512.Create((byte)'\n');
        var vQuote = Vector512.Create((byte)'"');
        var vSlash = Vector512.Create((byte)'\\');
        var vCr = Vector512.Create((byte)'\r');
        var limit = len - 64;

        var idx = i;
        var c = count;
        while (idx <= limit)
        {
            var v = Vector512.LoadUnsafe(ref Unsafe.Add(ref src, idx));
            var special = Vector512.Equals(v, vQuote) | Vector512.Equals(v, vSlash) | Vector512.Equals(v, vCr);
            if (special != Vector512<byte>.Zero)
            {
                i = idx;
                count = c;
                return false;
            }

            var delimMask = Vector512.Equals(v, vDelim).ExtractMostSignificantBits();
            var nlMask = Vector512.Equals(v, vLf).ExtractMostSignificantBits();
            var origMask = delimMask | nlMask;
            if (origMask != 0UL)
            {
                if (c + 64 > maxOut && c + BitOperations.PopCount(origMask) > maxOut)
                {
                    i = idx;
                    count = c;
                    return false;
                }

                EmitMask64(ref dst, ref c, idx, origMask, nlMask);
            }

            idx += 64;
        }

        i = idx;
        count = c;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IndexFieldsVector256(ref byte src, int len, byte delimiter, ref uint dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector256.Create(delimiter);
        var vLf = Vector256.Create((byte)'\n');
        var vQuote = Vector256.Create((byte)'"');
        var vSlash = Vector256.Create((byte)'\\');
        var vCr = Vector256.Create((byte)'\r');

        var idx = i;
        var c = count;
        var limit64 = len - 64;
        while (idx <= limit64 && c + 64 <= maxOut)
        {
            var v0 = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, idx));
            var v1 = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, idx + 32));
            var special0 = Vector256.Equals(v0, vQuote) | Vector256.Equals(v0, vSlash) | Vector256.Equals(v0, vCr);
            var special1 = Vector256.Equals(v1, vQuote) | Vector256.Equals(v1, vSlash) | Vector256.Equals(v1, vCr);
            if ((special0 | special1) != Vector256<byte>.Zero)
            {
                break;
            }

            var d0 = Vector256.Equals(v0, vDelim).ExtractMostSignificantBits();
            var n0 = Vector256.Equals(v0, vLf).ExtractMostSignificantBits();
            var d1 = Vector256.Equals(v1, vDelim).ExtractMostSignificantBits();
            var n1 = Vector256.Equals(v1, vLf).ExtractMostSignificantBits();
            var origMask = ((ulong)(d1 | n1) << 32) | (d0 | n0);
            if (origMask != 0UL)
            {
                EmitMask64(ref dst, ref c, idx, origMask, ((ulong)n1 << 32) | n0);
            }

            idx += 64;
        }

        i = idx;
        count = c;
        return IndexFieldsVector256Tail(ref src, len, vDelim, vLf, vQuote, vSlash, vCr, ref dst, maxOut, ref i, ref count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
#pragma warning disable S107 // SIMD tail kernel passes preloaded Vector256 registers directly to avoid reloads.
    private static bool IndexFieldsVector256Tail(
        ref byte src,
        int len,
        Vector256<byte> vDelim,
        Vector256<byte> vLf,
        Vector256<byte> vQuote,
        Vector256<byte> vSlash,
        Vector256<byte> vCr,
        ref uint dst,
        int maxOut,
        ref int i,
        ref int count)
#pragma warning restore S107
    {
        var idx = i;
        var c = count;
        var limit32 = len - 32;
        while (idx <= limit32)
        {
            var v = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, idx));
            if ((Vector256.Equals(v, vQuote) | Vector256.Equals(v, vSlash) | Vector256.Equals(v, vCr)) != Vector256<byte>.Zero)
            {
                i = idx;
                count = c;
                return false;
            }

            var delimMask = Vector256.Equals(v, vDelim).ExtractMostSignificantBits();
            var nlMask = Vector256.Equals(v, vLf).ExtractMostSignificantBits();
            var origMask = delimMask | nlMask;
            if (origMask != 0u)
            {
                if (c + 32 > maxOut && c + BitOperations.PopCount(origMask) > maxOut)
                {
                    i = idx;
                    count = c;
                    return false;
                }

                EmitMask32(ref dst, ref c, idx, origMask, nlMask);
            }

            idx += 32;
        }

        i = idx;
        count = c;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static bool IndexFieldsVector128(ref byte src, int len, byte delimiter, ref uint dst, int maxOut, ref int i, ref int count)
    {
        var vDelim = Vector128.Create(delimiter);
        var vLf = Vector128.Create((byte)'\n');
        var vQuote = Vector128.Create((byte)'"');
        var vSlash = Vector128.Create((byte)'\\');
        var vCr = Vector128.Create((byte)'\r');
        var limit = len - 16;

        var idx = i;
        var c = count;
        while (idx <= limit)
        {
            var v = Vector128.LoadUnsafe(ref Unsafe.Add(ref src, idx));
            var special = Vector128.Equals(v, vQuote) | Vector128.Equals(v, vSlash) | Vector128.Equals(v, vCr);
            if (special != Vector128<byte>.Zero)
            {
                i = idx;
                count = c;
                return false;
            }

            var delimMask = Vector128.Equals(v, vDelim).ExtractMostSignificantBits();
            var nlMask = Vector128.Equals(v, vLf).ExtractMostSignificantBits();
            var origMask = delimMask | nlMask;
            if (origMask != 0u)
            {
                if (c + 16 > maxOut && c + BitOperations.PopCount(origMask) > maxOut)
                {
                    i = idx;
                    count = c;
                    return false;
                }

                EmitMask32(ref dst, ref c, idx, origMask, nlMask);
            }

            idx += 16;
        }

        i = idx;
        count = c;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EmitMask64(ref uint dst, ref int c, int idx, ulong origMask, ulong nlMask)
    {
        var baseC = c;
        var mask = origMask;
        do
        {
            var tz = BitOperations.TrailingZeroCount(mask);
            Unsafe.Add(ref dst, c++) = (uint)(idx + tz);
            mask &= mask - 1UL;
        }
        while (mask != 0UL);

        while (nlMask != 0UL)
        {
            var nlBit = nlMask & (0UL - nlMask);
            Unsafe.Add(ref dst, baseC + BitOperations.PopCount(origMask & (nlBit - 1UL))) |= LineFeedTag;
            nlMask &= nlMask - 1UL;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void EmitMask32(ref uint dst, ref int c, int idx, uint origMask, uint nlMask)
    {
        var baseC = c;
        var mask = origMask;
        do
        {
            var tz = BitOperations.TrailingZeroCount(mask);
            Unsafe.Add(ref dst, c++) = (uint)(idx + tz);
            mask &= mask - 1u;
        }
        while (mask != 0u);

        while (nlMask != 0u)
        {
            var nlBit = nlMask & (0u - nlMask);
            Unsafe.Add(ref dst, baseC + BitOperations.PopCount(origMask & (nlBit - 1u))) |= LineFeedTag;
            nlMask &= nlMask - 1u;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IndexFieldsScalar(ref byte src, int len, byte delimiter, ref uint dst, int maxOut, ref int i, ref int count)
    {
        var idx = i;
        var c = count;
        for (; idx < len; idx++)
        {
            var b = Unsafe.Add(ref src, idx);
            if (b is (byte)'"' or (byte)'\\' or (byte)'\r')
            {
                i = idx;
                count = c;
                return false;
            }

            if (b == delimiter)
            {
                if (c >= maxOut)
                {
                    i = idx;
                    count = c;
                    return false;
                }

                Unsafe.Add(ref dst, c++) = (uint)idx;
            }
            else if (b == (byte)'\n')
            {
                if (c >= maxOut)
                {
                    i = idx;
                    count = c;
                    return false;
                }

                Unsafe.Add(ref dst, c++) = (uint)idx | LineFeedTag;
            }
        }

        i = idx;
        count = c;
        return true;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void EncodeDeltaVarInt32Avx2(ref int src, int len, ref byte dst, int dstLen, ref int index, ref int position, ref long previous)
    {
        var vNot7Bit = Vector256.Create(~0x7F);
        var packMask = Vector256.Create(0x8080_8080_0C08_0400UL, 0x8080_8080_8080_8080UL, 0x8080_8080_0C08_0400UL, 0x8080_8080_8080_8080UL).AsByte();
        var limit = len - 8;
        var dstLimit = dstLen - 8;
        var i = index;
        var pos = position;
        var prev = previous;

        while (i <= limit && pos <= dstLimit)
        {
            var cur = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, i));
            var prevVec = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, i - 1));
            var delta = cur - prevVec;
            var overflow = (cur ^ prevVec) & (cur ^ delta);
            var zz = Vector256.ShiftLeft(delta, 1) ^ Vector256.ShiftRightArithmetic(delta, 31);
            var invalid = (zz & vNot7Bit) | Vector256.LessThan(overflow, Vector256<int>.Zero);

            if (invalid == Vector256<int>.Zero)
            {
                var packed = Avx2.Shuffle(zz.AsByte(), packMask);
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, pos), packed.GetLower().AsUInt32().GetElement(0));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, pos + 4), packed.GetUpper().AsUInt32().GetElement(0));
                prev = Unsafe.Add(ref src, i + 7);
                pos += 8;
                i += 8;
                continue;
            }

            var current = Unsafe.Add(ref src, i);
            pos = EncodeOneDeltaScalar(current, prev, ref dst, dstLen, pos);
            prev = current;
            i++;
        }

        index = i;
        position = pos;
        previous = prev;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int EncodeOneDeltaScalar(int current, long previous, ref byte dst, int dstLen, int pos)
    {
        var delta = current - previous;
        var zz = (ulong)((delta << 1) ^ (delta >> 63));
        if (zz < 0x80UL)
        {
            if (pos >= dstLen)
            {
                ThrowDestinationTooSmall();
            }

            Unsafe.Add(ref dst, pos) = (byte)zz;
            return pos + 1;
        }

        return WriteVarUInt64MultiByte(zz, ref dst, dstLen, pos);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int WriteVarUInt64MultiByte(ulong value, ref byte dst, int dstLen, int pos)
    {
        while (value >= 0x80UL)
        {
            if (pos >= dstLen)
            {
                ThrowDestinationTooSmall();
            }

            Unsafe.Add(ref dst, pos++) = (byte)((value & 0x7FUL) | 0x80UL);
            value >>= 7;
        }

        if (pos >= dstLen)
        {
            ThrowDestinationTooSmall();
        }

        Unsafe.Add(ref dst, pos) = (byte)value;
        return pos + 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void DecodeDeltaVarInt32Avx2(ref byte src, int srcLen, ref int dst, int count, ref int index, ref int position, ref long previous)
    {
        const long SafeMin = int.MinValue + 512L;
        const ulong SafeRange = (ulong)(int.MaxValue - 504L - SafeMin);
        var vOne = Vector256.Create(1);
        var limit = count - 8;
        var srcLimit = srcLen - 8;
        var i = index;
        var pos = position;
        var prev = previous;

        while (i <= limit && pos <= srcLimit)
        {
            var word = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, pos));
            if ((word & 0x8080_8080_8080_8080UL) == 0UL && (ulong)(prev - SafeMin) <= SafeRange)
            {
                var zz = Avx2.ConvertToVector256Int32(Vector128.CreateScalarUnsafe(word).AsByte());
                var d = Vector256.ShiftRightLogical(zz, 1) ^ (Vector256<int>.Zero - (zz & vOne));
                d += Avx2.ShiftLeftLogical128BitLane(d, 4);
                d += Avx2.ShiftLeftLogical128BitLane(d, 8);
                var loSum = Avx2.Shuffle(d.GetLower(), 0xFF);
                var carry = Vector256.Create(Vector128<int>.Zero, loSum);
                var res = d + carry + Vector256.Create((int)prev);
                res.StoreUnsafe(ref Unsafe.Add(ref dst, i));
                prev = res.GetElement(7);
                pos += 8;
                i += 8;
                continue;
            }

            pos = DecodeOneDeltaScalar(ref src, srcLen, pos, prev, out prev);
            Unsafe.Add(ref dst, i++) = unchecked((int)prev);
        }

        index = i;
        position = pos;
        previous = prev;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int DecodeOneDeltaScalar(ref byte src, int srcLen, int pos, long previous, out long next)
    {
        if (pos >= srcLen)
        {
            ThrowUnexpectedEnd();
        }

        ulong zz = Unsafe.Add(ref src, pos++);
        if (zz >= 0x80UL)
        {
            pos = ReadVarUInt64Slow(zz, ref src, srcLen, pos, out zz);
        }

        var delta = (long)(zz >> 1) ^ -(long)(zz & 1UL);
        next = unchecked(previous + delta);
        return pos;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ReadVarUInt64Slow(ulong firstByte, ref byte src, int srcLen, int pos, out ulong value)
    {
        var result = firstByte & 0x7FUL;
        var shift = 7;
        while (shift < 70)
        {
            if (pos >= srcLen)
            {
                ThrowUnexpectedEnd();
            }

            ulong b = Unsafe.Add(ref src, pos++);
            result |= (b & 0x7FUL) << shift;
            if (b < 0x80UL)
            {
                value = result;
                return pos;
            }

            shift += 7;
        }

        throw new AxonParseException("Malformed varint64 in AXON binary stream.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowDestinationTooSmall(string paramName = "destination") =>
        throw new ArgumentException("Destination buffer is too small.", paramName);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowSourceTooSmall(string paramName = "packed") =>
        throw new ArgumentException("Source buffer is too small.", paramName);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowUnexpectedEnd() =>
        throw new AxonParseException("Unexpected end of AXON binary payload.");
}
