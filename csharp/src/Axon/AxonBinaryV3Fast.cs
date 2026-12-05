using System.Buffers.Binary;
using System.ComponentModel;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace Axon;

/// <summary>
/// Low-level register-resident binary v3 columnar wire primitives used by source-generated
/// <see cref="AxonTypeInfo{T}"/> codecs and <see cref="AxonBinaryCodec"/>.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class AxonBinaryV3Fast
{
    public const byte ColFlagHasNulls = 1 << 0;
    public const byte ColFlagDeltaEncoded = 1 << 1;
    public const byte ColFlagUniformDateTimeKind = 1 << 2;
    public const byte ColFlagWholeSecondTicks = 1 << 5;
    public const int DateTimeKindShift = 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBitMaskByteLength(int bitCount) => (bitCount + 7) >> 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetBit(Span<byte> mask, int index) =>
        Unsafe.Add(ref MemoryMarshal.GetReference(mask), index >> 3) |= (byte)(1 << (index & 7));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetBitAt(ref byte mask, int index) =>
        Unsafe.Add(ref mask, index >> 3) |= (byte)(1 << (index & 7));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GetBit(ReadOnlySpan<byte> mask, int index) =>
        (Unsafe.Add(ref MemoryMarshal.GetReference(mask), index >> 3) & (1 << (index & 7))) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GetBitAt(ref byte mask, int index) =>
        (Unsafe.Add(ref mask, index >> 3) & (1 << (index & 7))) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int CountPresent(ReadOnlySpan<byte> nullMask, int liveCount)
    {
        var fullBytes = liveCount >> 3;
        var nulls = 0;
        ref var ptr = ref MemoryMarshal.GetReference(nullMask);
        var i = 0;
        while (i + 8 <= fullBytes)
        {
            nulls += BitOperations.PopCount(Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref ptr, i)));
            i += 8;
        }

        while (i < fullBytes)
        {
            nulls += BitOperations.PopCount(Unsafe.Add(ref ptr, i));
            i++;
        }

        var rem = liveCount & 7;
        if (rem != 0)
        {
            var last = Unsafe.Add(ref ptr, fullBytes) & ((1 << rem) - 1);
            nulls += BitOperations.PopCount((uint)last);
        }

        return liveCount - nulls;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte EnsureWriteCapacity(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, int additional)
    {
        if (additional > cap - pos)
        {
            return ref buffer.GrowAndGetReference(pos, additional, out cap);
        }

        return ref buf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte ReserveZeroed(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, int count, scoped out int start)
    {
        if (count == 0)
        {
            start = pos;
            return ref buf;
        }

        ref var activeBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, count);
        start = pos;
        Unsafe.InitBlockUnaligned(ref Unsafe.Add(ref activeBuf, start), 0, (uint)count);
        pos = start + count;
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteRawBytes(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, scoped ReadOnlySpan<byte> bytes)
    {
        var len = bytes.Length;
        if (len == 0)
        {
            return ref buf;
        }

        ref var activeBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, len);
        Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref activeBuf, pos), ref MemoryMarshal.GetReference(bytes), (uint)len);
        pos += len;
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteByte(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, byte value)
    {
        ref var activeBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, 1);
        Unsafe.Add(ref activeBuf, pos++) = value;
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteVarUInt32(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, uint value)
    {
        ref var activeBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, 5);
        WriteVarUInt32At(ref activeBuf, ref pos, value);
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteVarUInt32At(ref byte buf, ref int pos, uint value)
    {
        if (value < 0x80u)
        {
            Unsafe.Add(ref buf, pos++) = (byte)value;
            return;
        }

        WriteVarUInt32MultiByteAt(ref buf, ref pos, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteZigZagInt64(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, long delta)
    {
        ref var activeBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, 10);
        WriteZigZagInt64At(ref activeBuf, ref pos, delta);
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteZigZagInt64At(ref byte buf, ref int pos, long delta)
    {
        var zz = (ulong)((delta << 1) ^ (delta >> 63));
        if (zz < 0x80UL)
        {
            Unsafe.Add(ref buf, pos++) = (byte)zz;
            return;
        }

        WriteVarUInt64MultiByteAt(ref buf, ref pos, zz);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteDeltaInt32Chunk(
        AxonUtf8Buffer buffer,
        ref byte buf,
        scoped ref int pos,
        scoped ref int cap,
        scoped ReadOnlySpan<int> chunk,
        scoped ref long prev)
    {
        var maxBytes = chunk.Length * 5;
        ref var activeBuf = ref maxBytes > cap - pos
            ? ref buffer.GrowAndGetReference(pos, maxBytes, out cap)
            : ref buf;

        var dst = MemoryMarshal.CreateSpan(ref Unsafe.Add(ref activeBuf, pos), maxBytes);
        pos += AxonSimdKernels.EncodeDeltaVarInt32(chunk, dst, ref prev);
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteInt16At(ref byte buf, ref int pos, short value)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref buf, pos), value);
        }
        else
        {
            BinaryPrimitives.WriteInt16LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 2), value);
        }

        pos += 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteUInt16At(ref byte buf, ref int pos, ushort value)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref buf, pos), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 2), value);
        }

        pos += 2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteInt32At(ref byte buf, ref int pos, int value)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref buf, pos), value);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 4), value);
        }

        pos += 4;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteUInt32At(ref byte buf, ref int pos, uint value)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref buf, pos), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 4), value);
        }

        pos += 4;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteInt64At(ref byte buf, ref int pos, long value)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref buf, pos), value);
        }
        else
        {
            BinaryPrimitives.WriteInt64LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 8), value);
        }

        pos += 8;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteUInt64At(ref byte buf, ref int pos, ulong value)
    {
        if (BitConverter.IsLittleEndian)
        {
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref buf, pos), value);
        }
        else
        {
            BinaryPrimitives.WriteUInt64LittleEndian(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 8), value);
        }

        pos += 8;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteSingleAt(ref byte buf, ref int pos, float value) =>
        WriteInt32At(ref buf, ref pos, BitConverter.SingleToInt32Bits(value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteDoubleAt(ref byte buf, ref int pos, double value) =>
        WriteInt64At(ref buf, ref pos, BitConverter.DoubleToInt64Bits(value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteHalfAt(ref byte buf, ref int pos, Half value) =>
        WriteUInt16At(ref buf, ref pos, BitConverter.HalfToUInt16Bits(value));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteDecimalAt(ref byte buf, ref int pos, decimal value)
    {
        ref var dst = ref Unsafe.Add(ref buf, pos);
        if (BitConverter.IsLittleEndian)
        {
            ref readonly var raw = ref Unsafe.As<decimal, AxonFastParsingUtf8.AxonDecimalRaw>(ref value);
            Unsafe.WriteUnaligned(ref dst, raw.Lo64);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, 8), raw.Hi32);
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, 12), raw.Flags);
        }
        else
        {
            WriteDecimalBigEndian(ref dst, value);
        }

        pos += 16;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteGuidAt(ref byte buf, ref int pos, Guid value)
    {
        _ = value.TryWriteBytes(MemoryMarshal.CreateSpan(ref Unsafe.Add(ref buf, pos), 16));
        pos += 16;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void WriteDateTimeOffsetAt(ref byte buf, ref int pos, DateTimeOffset value)
    {
        WriteInt64At(ref buf, ref pos, value.Ticks);
        WriteInt64At(ref buf, ref pos, value.Offset.Ticks);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteUtf8Bytes(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, scoped ReadOnlySpan<byte> utf8)
    {
        var len = utf8.Length;
        if (len == 0)
        {
            ref var zBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, 1);
            Unsafe.Add(ref zBuf, pos++) = 0;
            return ref zBuf;
        }

        ref var activeBuf = ref len + 5 > cap - pos
            ? ref buffer.GrowAndGetReference(pos, len + 5, out cap)
            : ref buf;

        if ((uint)len < 0x80u)
        {
            Unsafe.Add(ref activeBuf, pos++) = (byte)len;
        }
        else
        {
            WriteVarUInt32MultiByteAt(ref activeBuf, ref pos, (uint)len);
        }

        CopyShortBytes(ref MemoryMarshal.GetReference(utf8), ref Unsafe.Add(ref activeBuf, pos), len);
        pos += len;
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteUtf8String(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            ref var zBuf = ref EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, 1);
            Unsafe.Add(ref zBuf, pos++) = 0;
            return ref zBuf;
        }

        if (value.Length <= 42)
        {
            var maxBytes = (value.Length * 3) + 1;
            ref var activeBuf = ref maxBytes > cap - pos
                ? ref buffer.GrowAndGetReference(pos, maxBytes, out cap)
                : ref buf;

            var written = Encoding.UTF8.GetBytes(value.AsSpan(), MemoryMarshal.CreateSpan(ref Unsafe.Add(ref activeBuf, pos + 1), maxBytes - 1));
            Unsafe.Add(ref activeBuf, pos) = (byte)written;
            pos += written + 1;
            return ref activeBuf;
        }

        return ref WriteUtf8StringLong(buffer, ref buf, ref pos, ref cap, value);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte InspectDateTimeFlags(bool hasAny, bool uniformKind, DateTimeKind firstKind, bool wholeSeconds, bool hasNulls)
    {
        byte flags = ColFlagDeltaEncoded;
        if (hasNulls)
        {
            flags |= ColFlagHasNulls;
        }

        if (hasAny && uniformKind)
        {
            flags |= ColFlagUniformDateTimeKind;
            flags |= (byte)(((int)firstKind & 0x03) << DateTimeKindShift);
            if (wholeSeconds)
            {
                flags |= ColFlagWholeSecondTicks;
            }
        }

        return flags;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ref byte WriteDateTimeDelta(
        AxonUtf8Buffer buffer,
        ref byte buf,
        scoped ref int pos,
        scoped ref int cap,
        DateTime dt,
        byte colFlags,
        scoped ref long prev)
    {
        long current;
        if ((colFlags & ColFlagUniformDateTimeKind) != 0)
        {
            current = (colFlags & ColFlagWholeSecondTicks) != 0
                ? dt.Ticks / TimeSpan.TicksPerSecond
                : dt.Ticks;
        }
        else
        {
            current = dt.ToBinary();
        }

        var delta = unchecked(current - prev);
        prev = current;
        return ref WriteZigZagInt64(buffer, ref buf, ref pos, ref cap, delta);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EnsureAvailable(int pos, int count, int srcLen)
    {
        if (count < 0 || (uint)(pos + count) > (uint)srcLen || pos + count < pos)
        {
            ThrowUnexpectedEnd();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static byte ReadByte(ref byte src, int srcLen, ref int pos)
    {
        if ((uint)pos >= (uint)srcLen)
        {
            ThrowUnexpectedEnd();
        }

        return Unsafe.Add(ref src, pos++);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short ReadInt16Unchecked(ref byte src, ref int pos)
    {
        var val = BitConverter.IsLittleEndian
            ? Unsafe.ReadUnaligned<short>(ref Unsafe.Add(ref src, pos))
            : BinaryPrimitives.ReadInt16LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 2));
        pos += 2;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort ReadUInt16Unchecked(ref byte src, ref int pos)
    {
        var val = BitConverter.IsLittleEndian
            ? Unsafe.ReadUnaligned<ushort>(ref Unsafe.Add(ref src, pos))
            : BinaryPrimitives.ReadUInt16LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 2));
        pos += 2;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ReadInt32Unchecked(ref byte src, ref int pos)
    {
        var val = BitConverter.IsLittleEndian
            ? Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref src, pos))
            : BinaryPrimitives.ReadInt32LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 4));
        pos += 4;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadUInt32Unchecked(ref byte src, ref int pos)
    {
        var val = BitConverter.IsLittleEndian
            ? Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, pos))
            : BinaryPrimitives.ReadUInt32LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 4));
        pos += 4;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ReadInt64Unchecked(ref byte src, ref int pos)
    {
        var val = BitConverter.IsLittleEndian
            ? Unsafe.ReadUnaligned<long>(ref Unsafe.Add(ref src, pos))
            : BinaryPrimitives.ReadInt64LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 8));
        pos += 8;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ReadUInt64Unchecked(ref byte src, ref int pos)
    {
        var val = BitConverter.IsLittleEndian
            ? Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, pos))
            : BinaryPrimitives.ReadUInt64LittleEndian(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 8));
        pos += 8;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ReadSingleUnchecked(ref byte src, ref int pos) =>
        BitConverter.Int32BitsToSingle(ReadInt32Unchecked(ref src, ref pos));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ReadDoubleUnchecked(ref byte src, ref int pos) =>
        BitConverter.Int64BitsToDouble(ReadInt64Unchecked(ref src, ref pos));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Half ReadHalfUnchecked(ref byte src, ref int pos) =>
        BitConverter.UInt16BitsToHalf(ReadUInt16Unchecked(ref src, ref pos));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal ReadDecimalUnchecked(ref byte src)
    {
        if (BitConverter.IsLittleEndian)
        {
            AxonFastParsingUtf8.AxonDecimalRaw raw;
            raw.Lo64 = Unsafe.ReadUnaligned<ulong>(ref src);
            raw.Hi32 = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, 8));
            var flags = Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref src, 12));
            if (((uint)flags & 0x7F00_FFFFu) != 0u || (((uint)flags >> 16) & 0xFFu) > 28u)
            {
                ThrowInvalidDecimal();
            }

            raw.Flags = flags;
            return Unsafe.As<AxonFastParsingUtf8.AxonDecimalRaw, decimal>(ref raw);
        }

        return ReadDecimalBigEndian(ref src);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static decimal ReadDecimal(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 16, srcLen);
        var val = ReadDecimalUnchecked(ref Unsafe.Add(ref src, pos));
        pos += 16;
        return val;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Guid ReadGuidUnchecked(ref byte src, ref int pos)
    {
        var guid = new Guid(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, pos), 16));
        pos += 16;
        return guid;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTimeOffset ReadDateTimeOffsetUnchecked(ref byte src, ref int pos)
    {
        var ticks = ReadInt64Unchecked(ref src, ref pos);
        var offsetTicks = ReadInt64Unchecked(ref src, ref pos);
        return new DateTimeOffset(ticks, TimeSpan.FromTicks(offsetTicks));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static short ReadInt16(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 2, srcLen);
        return ReadInt16Unchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ushort ReadUInt16(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 2, srcLen);
        return ReadUInt16Unchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int ReadInt32(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 4, srcLen);
        return ReadInt32Unchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadUInt32(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 4, srcLen);
        return ReadUInt32Unchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ReadInt64(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 8, srcLen);
        return ReadInt64Unchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ReadUInt64(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 8, srcLen);
        return ReadUInt64Unchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float ReadSingle(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 4, srcLen);
        return ReadSingleUnchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double ReadDouble(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 8, srcLen);
        return ReadDoubleUnchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Half ReadHalf(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 2, srcLen);
        return ReadHalfUnchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Guid ReadGuid(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 16, srcLen);
        return ReadGuidUnchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTimeOffset ReadDateTimeOffset(ref byte src, int srcLen, ref int pos)
    {
        EnsureAvailable(pos, 16, srcLen);
        return ReadDateTimeOffsetUnchecked(ref src, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ReadVarUInt32(ref byte src, int srcLen, ref int pos)
    {
        if ((uint)pos >= (uint)srcLen)
        {
            ThrowUnexpectedEnd();
        }

        uint b = Unsafe.Add(ref src, pos++);
        return b < 0x80u ? b : ReadVarUInt32Slow(b, ref src, srcLen, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ReadVarUInt64(ref byte src, int srcLen, ref int pos)
    {
        if ((uint)pos >= (uint)srcLen)
        {
            ThrowUnexpectedEnd();
        }

        ulong b = Unsafe.Add(ref src, pos++);
        return b < 0x80UL ? b : ReadVarUInt64Slow(b, ref src, srcLen, ref pos);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ReadZigZagInt64(ref byte src, int srcLen, ref int pos)
    {
        var zz = ReadVarUInt64(ref src, srcLen, ref pos);
        return (long)(zz >> 1) ^ -(long)(zz & 1UL);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string ReadUtf8String(ref byte src, int srcLen, ref int pos)
    {
        var byteLen = checked((int)ReadVarUInt32(ref src, srcLen, ref pos));
        if (byteLen == 0)
        {
            return string.Empty;
        }

        var start = pos;
        var next = start + byteLen;
        if ((uint)next > (uint)srcLen || next < start)
        {
            ThrowUnexpectedEnd();
        }

        pos = next;
        return Encoding.UTF8.GetString(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), byteLen));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String ReadUtf8StringValueMem(ReadOnlyMemory<byte> memory, ref byte src, int srcLen, ref int pos)
    {
        if ((uint)pos >= (uint)srcLen)
        {
            ThrowUnexpectedEnd();
        }

        uint b = Unsafe.Add(ref src, pos++);
        var byteLen = b < 0x80u ? (int)b : checked((int)ReadVarUInt32Slow(b, ref src, srcLen, ref pos));
        if (byteLen == 0)
        {
            return Utf8String.Empty;
        }

        var start = pos;
        var next = start + byteLen;
        if ((uint)next > (uint)srcLen || next < start)
        {
            ThrowUnexpectedEnd();
        }

        pos = next;
        return new Utf8String(memory.Slice(start, byteLen));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String ReadUtf8StringValueNoMem(ref byte src, int srcLen, ref int pos)
    {
        if ((uint)pos >= (uint)srcLen)
        {
            ThrowUnexpectedEnd();
        }

        uint b = Unsafe.Add(ref src, pos++);
        var byteLen = b < 0x80u ? (int)b : checked((int)ReadVarUInt32Slow(b, ref src, srcLen, ref pos));
        if (byteLen == 0)
        {
            return Utf8String.Empty;
        }

        var start = pos;
        var next = start + byteLen;
        if ((uint)next > (uint)srcLen || next < start)
        {
            ThrowUnexpectedEnd();
        }

        pos = next;
        return new Utf8String(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), byteLen));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Utf8String ReadUtf8StringValue(ReadOnlyMemory<byte> memory, ref byte src, int srcLen, ref int pos) =>
        !memory.IsEmpty
            ? ReadUtf8StringValueMem(memory, ref src, srcLen, ref pos)
            : ReadUtf8StringValueNoMem(ref src, srcLen, ref pos);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static DateTime ReadDateTime(ref byte src, int srcLen, ref int pos, byte colFlags, ref long prev)
    {
        if ((colFlags & ColFlagDeltaEncoded) == 0)
        {
            return DateTime.FromBinary(ReadInt64(ref src, srcLen, ref pos));
        }

        prev = unchecked(prev + ReadZigZagInt64(ref src, srcLen, ref pos));
        if ((colFlags & ColFlagUniformDateTimeKind) != 0)
        {
            var kind = (DateTimeKind)((colFlags >> DateTimeKindShift) & 0x03);
            var ticks = (colFlags & ColFlagWholeSecondTicks) != 0
                ? prev * TimeSpan.TicksPerSecond
                : prev;
            return new DateTime(ticks, kind);
        }

        return DateTime.FromBinary(prev);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> ReadBytesSlice(ref byte src, int srcLen, scoped ref int pos, int count)
    {
        EnsureAvailable(pos, count, srcLen);
        var start = pos;
        pos += count;
        return MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref src, start), count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<byte> ReadUtf8StringSpan(ref byte src, int srcLen, scoped ref int pos)
    {
        var byteLen = checked((int)ReadVarUInt32(ref src, srcLen, ref pos));
        return ReadBytesSlice(ref src, srcLen, ref pos, byteLen);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SkipUtf8String(ref byte src, int srcLen, ref int pos)
    {
        var byteLen = checked((int)ReadVarUInt32(ref src, srcLen, ref pos));
        EnsureAvailable(pos, byteLen, srcLen);
        pos += byteLen;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool EqualsAsciiIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a == b)
            {
                continue;
            }

            if ((uint)(a - 'A') <= ('Z' - 'A'))
            {
                a = (byte)(a + 32);
            }

            if ((uint)(b - 'A') <= ('Z' - 'A'))
            {
                b = (byte)(b + 32);
            }

            if (a != b)
            {
                return false;
            }
        }

        return true;
    }

    public static void SkipColumn(ref byte src, int srcLen, ref int pos, byte kind, int liveCount, byte colFlags)
    {
        var presentCount = liveCount;
        if ((colFlags & ColFlagHasNulls) != 0)
        {
            var mask = ReadBytesSlice(ref src, srcLen, ref pos, GetBitMaskByteLength(liveCount));
            presentCount = CountPresent(mask, liveCount);
        }

        if (kind == (byte)AxonBinaryColumnar.BinaryTypeKind.Boolean)
        {
            var bytes = GetBitMaskByteLength(presentCount);
            EnsureAvailable(pos, bytes, srcLen);
            pos += bytes;
            return;
        }

        if (kind == (byte)AxonBinaryColumnar.BinaryTypeKind.String)
        {
            for (var i = 0; i < presentCount; i++)
            {
                SkipUtf8String(ref src, srcLen, ref pos);
            }

            return;
        }

        if ((colFlags & ColFlagDeltaEncoded) != 0
            && kind is (byte)AxonBinaryColumnar.BinaryTypeKind.Int32
                or (byte)AxonBinaryColumnar.BinaryTypeKind.Int64
                or (byte)AxonBinaryColumnar.BinaryTypeKind.DateTime)
        {
            for (var i = 0; i < presentCount; i++)
            {
                _ = ReadVarUInt64(ref src, srcLen, ref pos);
            }

            return;
        }

        var fixedWidth = GetFixedWidth(kind);
        var skipBytes = checked(presentCount * fixedWidth);
        EnsureAvailable(pos, skipBytes, srcLen);
        pos += skipBytes;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static uint ReadVarUInt32Slow(uint firstByte, ref byte src, int srcLen, ref int pos)
    {
        var result = firstByte & 0x7Fu;
        var shift = 7;
        while (shift < 35)
        {
            if ((uint)pos >= (uint)srcLen)
            {
                ThrowUnexpectedEnd();
            }

            uint b = Unsafe.Add(ref src, pos++);
            result |= (b & 0x7Fu) << shift;
            if (b < 0x80u)
            {
                return result;
            }

            shift += 7;
        }

        throw new AxonParseException("Malformed varint32 in AXON binary stream.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowUnexpectedEnd() =>
        throw new AxonParseException("Unexpected end of AXON binary payload.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void CopyShortBytes(ref byte src, ref byte dst, int len)
    {
        if (len <= 32)
        {
            if (len >= 16)
            {
                Vector128.LoadUnsafe(ref src).StoreUnsafe(ref dst);
                Vector128.LoadUnsafe(ref Unsafe.Add(ref src, len - 16)).StoreUnsafe(ref Unsafe.Add(ref dst, len - 16));
                return;
            }

            if (len >= 8)
            {
                Unsafe.WriteUnaligned(ref dst, Unsafe.ReadUnaligned<ulong>(ref src));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, len - 8), Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref src, len - 8)));
                return;
            }

            if (len >= 4)
            {
                Unsafe.WriteUnaligned(ref dst, Unsafe.ReadUnaligned<uint>(ref src));
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref dst, len - 4), Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref src, len - 4)));
                return;
            }

            for (var i = 0; i < len; i++)
            {
                Unsafe.Add(ref dst, i) = Unsafe.Add(ref src, i);
            }

            return;
        }

        Unsafe.CopyBlockUnaligned(ref dst, ref src, (uint)len);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteVarUInt32MultiByteAt(ref byte buf, ref int pos, uint value)
    {
        while (value >= 0x80u)
        {
            Unsafe.Add(ref buf, pos++) = (byte)((value & 0x7Fu) | 0x80u);
            value >>= 7;
        }

        Unsafe.Add(ref buf, pos++) = (byte)value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteVarUInt64MultiByteAt(ref byte buf, ref int pos, ulong value)
    {
        while (value >= 0x80UL)
        {
            Unsafe.Add(ref buf, pos++) = (byte)((value & 0x7FUL) | 0x80UL);
            value >>= 7;
        }

        Unsafe.Add(ref buf, pos++) = (byte)value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref byte WriteUtf8StringLong(AxonUtf8Buffer buffer, ref byte buf, scoped ref int pos, scoped ref int cap, string value)
    {
        var byteCount = Encoding.UTF8.GetByteCount(value);
        ref var activeBuf = ref byteCount + 5 > cap - pos
            ? ref buffer.GrowAndGetReference(pos, byteCount + 5, out cap)
            : ref buf;

        WriteVarUInt32At(ref activeBuf, ref pos, (uint)byteCount);
        pos += Encoding.UTF8.GetBytes(value.AsSpan(), MemoryMarshal.CreateSpan(ref Unsafe.Add(ref activeBuf, pos), byteCount));
        return ref activeBuf;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void WriteDecimalBigEndian(ref byte dst, decimal value)
    {
        Span<int> bits = stackalloc int[4];
        _ = decimal.GetBits(value, bits);
        var span = MemoryMarshal.CreateSpan(ref dst, 16);
        BinaryPrimitives.WriteInt32LittleEndian(span, bits[0]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], bits[1]);
        BinaryPrimitives.WriteInt32LittleEndian(span[8..], bits[2]);
        BinaryPrimitives.WriteInt32LittleEndian(span[12..], bits[3]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static decimal ReadDecimalBigEndian(ref byte src)
    {
        var span = MemoryMarshal.CreateReadOnlySpan(ref src, 16);
        Span<int> bits =
        [
            BinaryPrimitives.ReadInt32LittleEndian(span),
            BinaryPrimitives.ReadInt32LittleEndian(span[4..]),
            BinaryPrimitives.ReadInt32LittleEndian(span[8..]),
            BinaryPrimitives.ReadInt32LittleEndian(span[12..]),
        ];
        return new decimal(bits);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ulong ReadVarUInt64Slow(ulong firstByte, ref byte src, int srcLen, ref int pos)
    {
        var result = firstByte & 0x7FUL;
        var shift = 7;
        while (shift < 70)
        {
            if ((uint)pos >= (uint)srcLen)
            {
                ThrowUnexpectedEnd();
            }

            ulong b = Unsafe.Add(ref src, pos++);
            result |= (b & 0x7FUL) << shift;
            if (b < 0x80UL)
            {
                return result;
            }

            shift += 7;
        }

        throw new AxonParseException("Malformed varint64 in AXON binary stream.");
    }

    private static int GetFixedWidth(byte kind) => (AxonBinaryColumnar.BinaryTypeKind)kind switch
    {
        AxonBinaryColumnar.BinaryTypeKind.Byte or AxonBinaryColumnar.BinaryTypeKind.SByte or AxonBinaryColumnar.BinaryTypeKind.Boolean => 1,
        AxonBinaryColumnar.BinaryTypeKind.Int16 or AxonBinaryColumnar.BinaryTypeKind.UInt16 or AxonBinaryColumnar.BinaryTypeKind.Char or AxonBinaryColumnar.BinaryTypeKind.Half => 2,
        AxonBinaryColumnar.BinaryTypeKind.Int32 or AxonBinaryColumnar.BinaryTypeKind.UInt32 or AxonBinaryColumnar.BinaryTypeKind.Float or AxonBinaryColumnar.BinaryTypeKind.DateOnly => 4,
        AxonBinaryColumnar.BinaryTypeKind.Int64 or AxonBinaryColumnar.BinaryTypeKind.UInt64 or AxonBinaryColumnar.BinaryTypeKind.Double or AxonBinaryColumnar.BinaryTypeKind.DateTime or AxonBinaryColumnar.BinaryTypeKind.TimeOnly or AxonBinaryColumnar.BinaryTypeKind.TimeSpan => 8,
        AxonBinaryColumnar.BinaryTypeKind.Decimal or AxonBinaryColumnar.BinaryTypeKind.Guid or AxonBinaryColumnar.BinaryTypeKind.DateTimeOffset => 16,
        _ => 1,
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidDecimal() =>
        throw new AxonParseException("Malformed decimal value in AXON binary payload.");
}
