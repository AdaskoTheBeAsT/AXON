using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

/// <summary>
/// Pooled byte buffer writer and zero-copy span reader for AXON binary v3 columnar payloads.
/// </summary>
internal static class AxonBinaryCodec
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int GetBitMaskByteLength(int bitCount) => (bitCount + 7) >> 3;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SetBit(Span<byte> mask, int index) =>
        Unsafe.Add(ref MemoryMarshal.GetReference(mask), index >> 3) |= (byte)(1 << (index & 7));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GetBit(ReadOnlySpan<byte> mask, int index) =>
        (Unsafe.Add(ref MemoryMarshal.GetReference(mask), index >> 3) & (1 << (index & 7))) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ZigZagEncode(long value) => (ulong)((value << 1) ^ (value >> 63));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ZigZagDecode(ulong value) => (long)(value >> 1) ^ -(long)(value & 1UL);

    internal ref struct BinarySpanReader
    {
        private readonly ReadOnlyMemory<byte> _memory;
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;

        public BinarySpanReader(ReadOnlySpan<byte> data)
        {
            _memory = default;
            _data = data;
            _pos = 0;
        }

        public BinarySpanReader(ReadOnlyMemory<byte> memory)
        {
            _memory = memory;
            _data = memory.Span;
            _pos = 0;
        }

        public readonly int Remaining => _data.Length - _pos;

        public readonly ReadOnlySpan<byte> RemainingSpan => _data[_pos..];

        public readonly ReadOnlyMemory<byte> RemainingMemory => _memory.IsEmpty ? default : _memory[_pos..];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte ReadByte()
        {
            EnsureAvailable(1);
            return Unsafe.Add(ref MemoryMarshal.GetReference(_data), _pos++);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public sbyte ReadSByte() => unchecked((sbyte)ReadByte());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public short ReadInt16()
        {
            EnsureAvailable(2);
            return AxonBinaryV3Fast.ReadInt16Unchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort ReadUInt16()
        {
            EnsureAvailable(2);
            return AxonBinaryV3Fast.ReadUInt16Unchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadInt32()
        {
            EnsureAvailable(4);
            return AxonBinaryV3Fast.ReadInt32Unchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadUInt32()
        {
            EnsureAvailable(4);
            return AxonBinaryV3Fast.ReadUInt32Unchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long ReadInt64()
        {
            EnsureAvailable(8);
            return AxonBinaryV3Fast.ReadInt64Unchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadUInt64()
        {
            EnsureAvailable(8);
            return AxonBinaryV3Fast.ReadUInt64Unchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double ReadDouble() => BitConverter.Int64BitsToDouble(ReadInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Half ReadHalf() => BitConverter.UInt16BitsToHalf(ReadUInt16());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public decimal ReadDecimal() =>
            AxonBinaryV3Fast.ReadDecimal(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Guid ReadGuid()
        {
            EnsureAvailable(16);
            return AxonBinaryV3Fast.ReadGuidUnchecked(ref MemoryMarshal.GetReference(_data), ref _pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadVarUInt32() =>
            AxonBinaryV3Fast.ReadVarUInt32(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadVarUInt64() =>
            AxonBinaryV3Fast.ReadVarUInt64(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long ReadZigZagInt64() =>
            AxonBinaryV3Fast.ReadZigZagInt64(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DecodeDeltaInt32Chunk(scoped Span<int> destination, ref long previous) =>
            _pos += AxonSimdKernels.DecodeDeltaVarInt32(_data[_pos..], destination, ref previous);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public string ReadUtf8String() =>
            AxonBinaryV3Fast.ReadUtf8String(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<byte> ReadUtf8StringSpan() =>
            AxonBinaryV3Fast.ReadUtf8StringSpan(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SkipUtf8String() =>
            AxonBinaryV3Fast.SkipUtf8String(ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Utf8String ReadUtf8StringValue() =>
            AxonBinaryV3Fast.ReadUtf8StringValue(_memory, ref MemoryMarshal.GetReference(_data), _data.Length, ref _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<byte> ReadSlice(int count)
        {
            EnsureAvailable(count);
            var slice = _data.Slice(_pos, count);
            _pos += count;
            return slice;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SkipBytes(int count)
        {
            EnsureAvailable(count);
            _pos += count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly void EnsureAvailable(int count) =>
            AxonBinaryV3Fast.EnsureAvailable(_pos, count, _data.Length);
    }

    internal sealed class PooledByteWriter : IDisposable
    {
        private byte[] _buffer;
        private int _pos;

        public PooledByteWriter(int initialCapacity = 512)
        {
            _buffer = ArrayPool<byte>.Shared.Rent(Math.Max(64, initialCapacity));
            _pos = 0;
        }

        public int Length => _pos;

        public ReadOnlySpan<byte> WrittenSpan => _buffer.AsSpan(0, _pos);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReadOnlySpan<byte> WrittenSpanFrom(int offset) => _buffer.AsSpan(offset, _pos - offset);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void EnsureCapacity(int additional)
        {
            var required = _pos + additional;
            if (required > _buffer.Length)
            {
                Grow(required);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Advance(int count) => _pos += count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<byte> GetSpan(int sizeHint)
        {
            EnsureCapacity(sizeHint);
            return _buffer.AsSpan(_pos);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void PatchHeaderBytes(byte b0, byte b1)
        {
            ref var dst = ref MemoryMarshal.GetArrayDataReference(_buffer);
            dst = b0;
            Unsafe.Add(ref dst, 1) = b1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteByte(byte value)
        {
            EnsureCapacity(1);
            Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos++) = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteSByte(sbyte value) => WriteByte(unchecked((byte)value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteInt16(short value)
        {
            EnsureCapacity(2);
            AxonBinaryV3Fast.WriteInt16At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUInt16(ushort value)
        {
            EnsureCapacity(2);
            AxonBinaryV3Fast.WriteUInt16At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteInt32(int value)
        {
            EnsureCapacity(4);
            AxonBinaryV3Fast.WriteInt32At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUInt32(uint value)
        {
            EnsureCapacity(4);
            AxonBinaryV3Fast.WriteUInt32At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteInt64(long value)
        {
            EnsureCapacity(8);
            AxonBinaryV3Fast.WriteInt64At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUInt64(ulong value)
        {
            EnsureCapacity(8);
            AxonBinaryV3Fast.WriteUInt64At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteSingle(float value) => WriteInt32(BitConverter.SingleToInt32Bits(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteDouble(double value) => WriteInt64(BitConverter.DoubleToInt64Bits(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteHalf(Half value) => WriteUInt16(BitConverter.HalfToUInt16Bits(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteDecimal(decimal value)
        {
            EnsureCapacity(16);
            AxonBinaryV3Fast.WriteDecimalAt(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteGuid(Guid value)
        {
            EnsureCapacity(16);
            AxonBinaryV3Fast.WriteGuidAt(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteVarUInt32(uint value)
        {
            EnsureCapacity(5);
            AxonBinaryV3Fast.WriteVarUInt32At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteVarUInt64(ulong value)
        {
            EnsureCapacity(10);
            ref var buf = ref MemoryMarshal.GetArrayDataReference(_buffer);
            if (value < 0x80UL)
            {
                Unsafe.Add(ref buf, _pos++) = (byte)value;
                return;
            }

            WriteVarUInt64MultiByte(ref buf, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteZigZagInt64(long value)
        {
            EnsureCapacity(10);
            AxonBinaryV3Fast.WriteZigZagInt64At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteDeltaInt32Chunk(ReadOnlySpan<int> chunk, ref long previous)
        {
            var maxBytes = chunk.Length * 5;
            EnsureCapacity(maxBytes);
            _pos += AxonSimdKernels.EncodeDeltaVarInt32(chunk, _buffer.AsSpan(_pos, maxBytes), ref previous);
        }

        public void WriteUtf8String(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                WriteByte(0);
                return;
            }

            if (value.Length <= 42)
            {
                var maxBytes = (value.Length * 3) + 1;
                EnsureCapacity(maxBytes);
                var written = Encoding.UTF8.GetBytes(value.AsSpan(), _buffer.AsSpan(_pos + 1, maxBytes - 1));
                Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos) = (byte)written;
                _pos += written + 1;
                return;
            }

            var byteCount = Encoding.UTF8.GetByteCount(value);
            EnsureCapacity(byteCount + 5);
            AxonBinaryV3Fast.WriteVarUInt32At(ref MemoryMarshal.GetArrayDataReference(_buffer), ref _pos, (uint)byteCount);
            _pos += Encoding.UTF8.GetBytes(value.AsSpan(), _buffer.AsSpan(_pos, byteCount));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUtf8Bytes(ReadOnlySpan<byte> utf8)
        {
            var len = utf8.Length;
            if (len == 0)
            {
                WriteByte(0);
                return;
            }

            EnsureCapacity(len + 5);
            ref var buf = ref MemoryMarshal.GetArrayDataReference(_buffer);
            AxonBinaryV3Fast.WriteVarUInt32At(ref buf, ref _pos, (uint)len);
            Unsafe.CopyBlockUnaligned(ref Unsafe.Add(ref buf, _pos), ref MemoryMarshal.GetReference(utf8), (uint)len);
            _pos += len;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            var len = bytes.Length;
            if (len == 0)
            {
                return;
            }

            EnsureCapacity(len);
            Unsafe.CopyBlockUnaligned(
                ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), _pos),
                ref MemoryMarshal.GetReference(bytes),
                (uint)len);
            _pos += len;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<byte> ReserveZeroed(int count)
        {
            EnsureCapacity(count);
            var slice = _buffer.AsSpan(_pos, count);
            slice.Clear();
            _pos += count;
            return slice;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Span<byte> ReserveUninitialized(int count)
        {
            EnsureCapacity(count);
            var slice = _buffer.AsSpan(_pos, count);
            _pos += count;
            return slice;
        }

        public byte[] ToArray() => _pos == 0 ? [] : _buffer.AsSpan(0, _pos).ToArray();

        public void Dispose()
        {
            var buf = _buffer;
            if (buf.Length > 0)
            {
                _buffer = [];
                ArrayPool<byte>.Shared.Return(buf);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void WriteVarUInt64MultiByte(ref byte buf, ulong value)
        {
            while (value >= 0x80UL)
            {
                Unsafe.Add(ref buf, _pos++) = (byte)((value & 0x7FUL) | 0x80UL);
                value >>= 7;
            }

            Unsafe.Add(ref buf, _pos++) = (byte)value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void Grow(int required)
        {
            var newSize = Math.Max(required, _buffer.Length * 2);
            var next = ArrayPool<byte>.Shared.Rent(newSize);
            _buffer.AsSpan(0, _pos).CopyTo(next);
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = next;
        }
    }
}
