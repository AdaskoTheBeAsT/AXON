using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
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
    public static void SetBit(Span<byte> mask, int index) => mask[index >> 3] |= (byte)(1 << (index & 7));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool GetBit(ReadOnlySpan<byte> mask, int index) => (mask[index >> 3] & (1 << (index & 7))) != 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong ZigZagEncode(long value) => (ulong)((value << 1) ^ (value >> 63));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long ZigZagDecode(ulong value) => (long)(value >> 1) ^ -(long)(value & 1UL);

    internal ref struct BinarySpanReader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _pos;

        public BinarySpanReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _pos = 0;
        }

        public readonly int Remaining => _data.Length - _pos;

        public readonly ReadOnlySpan<byte> RemainingSpan => _data[_pos..];

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public byte ReadByte()
        {
            EnsureAvailable(1);
            return _data[_pos++];
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public sbyte ReadSByte() => unchecked((sbyte)ReadByte());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public short ReadInt16()
        {
            EnsureAvailable(2);
            var val = BinaryPrimitives.ReadInt16LittleEndian(_data[_pos..]);
            _pos += 2;
            return val;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ushort ReadUInt16()
        {
            EnsureAvailable(2);
            var val = BinaryPrimitives.ReadUInt16LittleEndian(_data[_pos..]);
            _pos += 2;
            return val;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int ReadInt32()
        {
            EnsureAvailable(4);
            var val = BinaryPrimitives.ReadInt32LittleEndian(_data[_pos..]);
            _pos += 4;
            return val;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadUInt32()
        {
            EnsureAvailable(4);
            var val = BinaryPrimitives.ReadUInt32LittleEndian(_data[_pos..]);
            _pos += 4;
            return val;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long ReadInt64()
        {
            EnsureAvailable(8);
            var val = BinaryPrimitives.ReadInt64LittleEndian(_data[_pos..]);
            _pos += 8;
            return val;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadUInt64()
        {
            EnsureAvailable(8);
            var val = BinaryPrimitives.ReadUInt64LittleEndian(_data[_pos..]);
            _pos += 8;
            return val;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float ReadSingle() => BitConverter.Int32BitsToSingle(ReadInt32());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double ReadDouble() => BitConverter.Int64BitsToDouble(ReadInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Half ReadHalf() => BitConverter.UInt16BitsToHalf(ReadUInt16());

        public decimal ReadDecimal()
        {
            EnsureAvailable(16);
            var src = _data[_pos..];
            Span<int> bits =
            [
                BinaryPrimitives.ReadInt32LittleEndian(src),
                BinaryPrimitives.ReadInt32LittleEndian(src[4..]),
                BinaryPrimitives.ReadInt32LittleEndian(src[8..]),
                BinaryPrimitives.ReadInt32LittleEndian(src[12..]),
            ];
            _pos += 16;
            return new decimal(bits);
        }

        public Guid ReadGuid()
        {
            EnsureAvailable(16);
            var guid = new Guid(_data.Slice(_pos, 16));
            _pos += 16;
            return guid;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public uint ReadVarUInt32()
        {
            uint result = 0;
            var shift = 0;
            while (shift < 35)
            {
                var b = ReadByte();
                result |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return result;
                }

                shift += 7;
            }

            throw new AxonParseException("Malformed varint32 in AXON binary stream.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong ReadVarUInt64()
        {
            ulong result = 0;
            var shift = 0;
            while (shift < 70)
            {
                var b = ReadByte();
                result |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return result;
                }

                shift += 7;
            }

            throw new AxonParseException("Malformed varint64 in AXON binary stream.");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public long ReadZigZagInt64() => ZigZagDecode(ReadVarUInt64());

        public string ReadUtf8String()
        {
            var byteLen = checked((int)ReadVarUInt32());
            if (byteLen == 0)
            {
                return string.Empty;
            }

            EnsureAvailable(byteLen);
            var str = Encoding.UTF8.GetString(_data.Slice(_pos, byteLen));
            _pos += byteLen;
            return str;
        }

        public ReadOnlySpan<byte> ReadSlice(int count)
        {
            EnsureAvailable(count);
            var slice = _data.Slice(_pos, count);
            _pos += count;
            return slice;
        }

        public void SkipBytes(int count)
        {
            EnsureAvailable(count);
            _pos += count;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly void EnsureAvailable(int count)
        {
            if (count < 0 || _pos + count > _data.Length)
            {
                throw new AxonParseException("Unexpected end of AXON binary payload.");
            }
        }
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
        public void EnsureCapacity(int additional)
        {
            var required = _pos + additional;
            if (required > _buffer.Length)
            {
                Grow(required);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteByte(byte value)
        {
            EnsureCapacity(1);
            _buffer[_pos++] = value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteSByte(sbyte value) => WriteByte(unchecked((byte)value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteInt16(short value)
        {
            EnsureCapacity(2);
            BinaryPrimitives.WriteInt16LittleEndian(_buffer.AsSpan(_pos), value);
            _pos += 2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUInt16(ushort value)
        {
            EnsureCapacity(2);
            BinaryPrimitives.WriteUInt16LittleEndian(_buffer.AsSpan(_pos), value);
            _pos += 2;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteInt32(int value)
        {
            EnsureCapacity(4);
            BinaryPrimitives.WriteInt32LittleEndian(_buffer.AsSpan(_pos), value);
            _pos += 4;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUInt32(uint value)
        {
            EnsureCapacity(4);
            BinaryPrimitives.WriteUInt32LittleEndian(_buffer.AsSpan(_pos), value);
            _pos += 4;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteInt64(long value)
        {
            EnsureCapacity(8);
            BinaryPrimitives.WriteInt64LittleEndian(_buffer.AsSpan(_pos), value);
            _pos += 8;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteUInt64(ulong value)
        {
            EnsureCapacity(8);
            BinaryPrimitives.WriteUInt64LittleEndian(_buffer.AsSpan(_pos), value);
            _pos += 8;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteSingle(float value) => WriteInt32(BitConverter.SingleToInt32Bits(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteDouble(double value) => WriteInt64(BitConverter.DoubleToInt64Bits(value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteHalf(Half value) => WriteUInt16(BitConverter.HalfToUInt16Bits(value));

        public void WriteDecimal(decimal value)
        {
            Span<int> bits = stackalloc int[4];
            _ = decimal.GetBits(value, bits);
            EnsureCapacity(16);
            var dst = _buffer.AsSpan(_pos);
            BinaryPrimitives.WriteInt32LittleEndian(dst, bits[0]);
            BinaryPrimitives.WriteInt32LittleEndian(dst[4..], bits[1]);
            BinaryPrimitives.WriteInt32LittleEndian(dst[8..], bits[2]);
            BinaryPrimitives.WriteInt32LittleEndian(dst[12..], bits[3]);
            _pos += 16;
        }

        public void WriteGuid(Guid value)
        {
            EnsureCapacity(16);
            _ = value.TryWriteBytes(_buffer.AsSpan(_pos, 16));
            _pos += 16;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteVarUInt32(uint value)
        {
            EnsureCapacity(5);
            while (value >= 0x80U)
            {
                _buffer[_pos++] = (byte)(value | 0x80U);
                value >>= 7;
            }

            _buffer[_pos++] = (byte)value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteVarUInt64(ulong value)
        {
            EnsureCapacity(10);
            while (value >= 0x80UL)
            {
                _buffer[_pos++] = (byte)(value | 0x80UL);
                value >>= 7;
            }

            _buffer[_pos++] = (byte)value;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void WriteZigZagInt64(long value) => WriteVarUInt64(ZigZagEncode(value));

        public void WriteUtf8String(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                WriteByte(0);
                return;
            }

            var byteCount = Encoding.UTF8.GetByteCount(value);
            WriteVarUInt32((uint)byteCount);
            EnsureCapacity(byteCount);
            _pos += Encoding.UTF8.GetBytes(value, _buffer.AsSpan(_pos, byteCount));
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            if (bytes.IsEmpty)
            {
                return;
            }

            EnsureCapacity(bytes.Length);
            bytes.CopyTo(_buffer.AsSpan(_pos));
            _pos += bytes.Length;
        }

        public Span<byte> ReserveZeroed(int count)
        {
            EnsureCapacity(count);
            var slice = _buffer.AsSpan(_pos, count);
            slice.Clear();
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
