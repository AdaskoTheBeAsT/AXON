using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AdaskoTheBeAsT.Interop.Unmanaged;
using Axon;
using Axon.Native;
using BenchmarkDotNet.Attributes;

namespace Axon.Performance;

#pragma warning disable S6640
#pragma warning disable CC0006
/// <summary>
/// Head-to-head BenchmarkDotNet suite comparing Pure C# (<see cref="Utf8String"/> &amp; <see cref="string"/>)
/// against C# + x86-64 Assembly SIMD kernels bridged via <see cref="AxonNativeLibrary"/>
/// (<c>AdaskoTheBeAsT.Interop.Unmanaged</c>).
/// </summary>
[Config(typeof(PerfBenchmarkConfig))]
[MemoryDiagnoser]
[RankColumn]
public unsafe class AxonNativeInteropBenchmarks : IDisposable
{
    private static readonly byte[] V1HeaderPrefix = Encoding.UTF8.GetBytes("`EmployeeUtf8Sg[");
    private static readonly byte[] V1HeaderSuffix = Encoding.UTF8.GetBytes("](id:I,name:S,email:S,department:S,salary:D,yearsExperience:I,active:B)\n");
    private static readonly byte[] BinaryV3HeaderPrefix =
    [
        0x03, 0x00,
        14, (byte)'E', (byte)'m', (byte)'p', (byte)'l', (byte)'o', (byte)'y', (byte)'e', (byte)'e', (byte)'U', (byte)'t', (byte)'f', (byte)'8', (byte)'S', (byte)'g',
        7,
        2, (byte)'I', (byte)'d', 2, 0x02,
        4, (byte)'N', (byte)'a', (byte)'m', (byte)'e', 1, 0x00,
        5, (byte)'E', (byte)'m', (byte)'a', (byte)'i', (byte)'l', 1, 0x00,
        10, (byte)'D', (byte)'e', (byte)'p', (byte)'a', (byte)'r', (byte)'t', (byte)'m', (byte)'e', (byte)'n', (byte)'t', 1, 0x00,
        6, (byte)'S', (byte)'a', (byte)'l', (byte)'a', (byte)'r', (byte)'y', 8, 0x00,
        15, (byte)'Y', (byte)'e', (byte)'a', (byte)'r', (byte)'s', (byte)'E', (byte)'x', (byte)'p', (byte)'e', (byte)'r', (byte)'i', (byte)'e', (byte)'n', (byte)'c', (byte)'e', 2, 0x02,
        6, (byte)'A', (byte)'c', (byte)'t', (byte)'i', (byte)'v', (byte)'e', 6, 0x00,
    ];

    private AxonNativeLibrary _native = null!;
    private UnmanagedScratchBuffer _offsetScratch = null!;
    private UnmanagedScratchBuffer _colScratch = null!;
    private UnmanagedScratchBuffer _outScratch = null!;
    private AxonUtf8Buffer _reusableBuffer = null!;
    private List<EmployeeUtf8Sg> _employeesUtf8 = null!;
    private byte[] _v1Utf8 = null!;
    private ReadOnlyMemory<byte> _v1Utf8Mem;
    private byte[] _binV3Utf8 = null!;
    private ReadOnlyMemory<byte> _binV3Utf8Mem;

    [GlobalSetup]
    public void Setup()
    {
        _native?.Dispose();
        _offsetScratch?.Dispose();
        _colScratch?.Dispose();
        _outScratch?.Dispose();
        _reusableBuffer?.Dispose();
        _native = AxonNativeLibrary.Load();
        _offsetScratch = new UnmanagedScratchBuffer(16384 * sizeof(uint), zeroMemory: false);
        _colScratch = new UnmanagedScratchBuffer(64 * 1024, zeroMemory: false);
        _outScratch = new UnmanagedScratchBuffer(128 * 1024, zeroMemory: false);
        _reusableBuffer = new AxonUtf8Buffer(128 * 1024);

        _employeesUtf8 = TestDataGenerator.GenerateEmployeesUtf8Sg(1000);
        _v1Utf8 = AxonSerializer.SerializeToUtf8Bytes(_employeesUtf8, EmployeeUtf8Sg.AxonTypeInfo);
        _v1Utf8Mem = new ReadOnlyMemory<byte>(_v1Utf8);
        _binV3Utf8 = AxonBinarySerializer.SerializeBinary(_employeesUtf8);
        _binV3Utf8Mem = new ReadOnlyMemory<byte>(_binV3Utf8);
    }

    [GlobalCleanup]
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _outScratch?.Dispose();
            _colScratch?.Dispose();
            _offsetScratch?.Dispose();
            _native?.Dispose();
            _reusableBuffer?.Dispose();
        }
    }

    [Benchmark(Baseline = true, Description = "v1 SER: Pure C# Utf8String (SG, reuse buf)")]
    public int V1SerPureUtf8Reuse()
    {
        _reusableBuffer.Reset();
        AxonSerializer.SerializeTo(_employeesUtf8, _reusableBuffer, EmployeeUtf8Sg.AxonTypeInfo);
        return _reusableBuffer.Length;
    }

    [Benchmark(Description = "v1 SER: C# + Axon.Native ASM (scratch)")]
    public int V1SerAsmScratch()
    {
        var rows = CollectionsMarshal.AsSpan(_employeesUtf8);
        using var outLease = _outScratch.AcquirePointerLease();
        var dst = new Span<byte>((void*)outLease.Pointer, outLease.ByteLength);
        var pos = 0;
        V1HeaderPrefix.AsSpan().CopyTo(dst);
        pos += V1HeaderPrefix.Length;
        pos += _native.FormatInt64(rows.Length, dst[pos..]);
        V1HeaderSuffix.AsSpan().CopyTo(dst[pos..]);
        pos += V1HeaderSuffix.Length;

        for (var i = 0; i < rows.Length; i++)
        {
            var e = rows[i];
            pos += _native.FormatInt64(e.Id, dst[pos..]);
            dst[pos++] = (byte)'|';
            pos += _native.CopyIfClean(e.Name.Span, (byte)'|', dst[pos..]);
            dst[pos++] = (byte)'|';
            pos += _native.CopyIfClean(e.Email.Span, (byte)'|', dst[pos..]);
            dst[pos++] = (byte)'|';
            pos += _native.CopyIfClean(e.Department.Span, (byte)'|', dst[pos..]);
            dst[pos++] = (byte)'|';
            var sal = e.Salary;
            ref readonly var raw = ref Unsafe.As<decimal, DecimalRaw>(ref sal);
            var whole = (long)(raw.Lo64 / 100ul);
            var frac = (int)(raw.Lo64 - ((ulong)whole * 100ul));
            pos += _native.FormatInt64(whole, dst[pos..]);
            dst[pos++] = (byte)'.';
            dst[pos++] = (byte)('0' + (frac / 10));
            dst[pos++] = (byte)('0' + (frac % 10));
            dst[pos++] = (byte)'|';
            pos += _native.FormatInt64(e.YearsExperience, dst[pos..]);
            dst[pos++] = (byte)'|';
            dst[pos++] = e.Active ? (byte)'1' : (byte)'0';
            dst[pos++] = (byte)'\n';
        }

        dst[pos++] = (byte)'~';
        dst[pos++] = (byte)'\n';
        return pos;
    }

    [Benchmark(Description = "v1 PARSE: Pure C# Utf8String (SG, zero-copy)")]
    public IList<EmployeeUtf8Sg> V1ParsePureUtf8() => AxonSerializer.Deserialize(_v1Utf8, EmployeeUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "v1 PARSE: C# + Axon.Native ASM (class, zero-copy)")]
    public List<EmployeeUtf8Sg> V1ParseAsmClass()
    {
        var span = _v1Utf8Mem.Span;
        var hdrEnd = _native.FindLineEnd(span);
        var bodyStart = hdrEnd + 1;
        var bodySpan = span[bodyStart..];
        var bodyMem = _v1Utf8Mem[bodyStart..];

        using var lease = _offsetScratch.AcquirePointerLease();
        var offsetsSpan = new Span<uint>((void*)lease.Pointer, lease.ByteLength / sizeof(uint));
        var totalFields = _native.IndexFields(bodySpan, (byte)'|', offsetsSpan, out _);

        var estRows = totalFields / 7;
        var result = new List<EmployeeUtf8Sg>(estRows);
        CollectionsMarshal.SetCount(result, estRows);
        var outSpan = CollectionsMarshal.AsSpan(result);

        var offsetsPtr = (uint*)lease.Pointer;
        var rowIdx = 0;
        var fIdx = 0;
        var pos = 0;
        var bodyLen = bodySpan.Length;

        fixed (byte* bodyPtr = &MemoryMarshal.GetReference(bodySpan))
        {
            while (pos < bodyLen && rowIdx < estRows && fIdx + 7 <= totalFields)
            {
                if (bodyPtr[pos] == (byte)'~')
                {
                    break;
                }

                var d0 = (int)offsetsPtr[fIdx + 0];
                var d1 = (int)offsetsPtr[fIdx + 1];
                var d2 = (int)offsetsPtr[fIdx + 2];
                var d3 = (int)offsetsPtr[fIdx + 3];
                var d4 = (int)offsetsPtr[fIdx + 4];
                var d5 = (int)offsetsPtr[fIdx + 5];
                var nl = (int)offsetsPtr[fIdx + 6];
                fIdx += 7;

                outSpan[rowIdx++] = new EmployeeUtf8Sg
                {
                    Id = ParsePosInt(bodyPtr + pos, d0 - pos),
                    Name = new Utf8String(bodyMem.Slice(d0 + 1, d1 - d0 - 1)),
                    Email = new Utf8String(bodyMem.Slice(d1 + 1, d2 - d1 - 1)),
                    Department = new Utf8String(bodyMem.Slice(d2 + 1, d3 - d2 - 1)),
                    Salary = ParseFastDecimal(bodyPtr + d3 + 1, d4 - d3 - 1),
                    YearsExperience = ParsePosInt(bodyPtr + d4 + 1, d5 - d4 - 1),
                    Active = bodyPtr[d5 + 1] == (byte)'1',
                };

                pos = nl + 1;
            }
        }

        return result;
    }

    [Benchmark(Description = "BinV3 ENC: Pure C# Utf8String (alloc)")]
    public byte[] BinV3EncPureUtf8() => AxonBinarySerializer.SerializeBinary(_employeesUtf8);

    [Benchmark(Description = "BinV3 ENC: C# + Axon.Native ASM (alloc)")]
    public byte[] BinV3EncAsmAlloc()
    {
        var len = BinV3EncAsmScratch();
        using var outLease = _outScratch.AcquirePointerLease();
        return new ReadOnlySpan<byte>((void*)outLease.Pointer, len).ToArray();
    }

    [Benchmark(Description = "BinV3 ENC: C# + Axon.Native ASM (scratch)")]
    public int BinV3EncAsmScratch()
    {
        var rows = CollectionsMarshal.AsSpan(_employeesUtf8);
        var count = rows.Length;

        using var colLease = _colScratch.AcquirePointerLease();
        using var outLease = _outScratch.AcquirePointerLease();

        var ids = new Span<int>((void*)colLease.Pointer, count);
        var years = new Span<int>((int*)colLease.Pointer + count, count);
        var bools = new Span<byte>((byte*)((int*)colLease.Pointer + (count * 2)), count);

        for (var i = 0; i < count; i++)
        {
            var e = rows[i];
            ids[i] = e.Id;
            years[i] = e.YearsExperience;
            bools[i] = e.Active ? (byte)1 : (byte)0;
        }

        var outBase = (byte*)outLease.Pointer;
        var outCap = outLease.ByteLength;
        var pos = 0;

        BinaryV3HeaderPrefix.AsSpan().CopyTo(new Span<byte>(outBase, outCap));
        pos += BinaryV3HeaderPrefix.Length;
        pos += WriteVarUInt32(outBase + pos, (uint)count);

        pos += _native.EncodeDeltaVarInt32(ids, new Span<byte>(outBase + pos, outCap - pos));
        for (var i = 0; i < count; i++)
        {
            pos = WriteBinStr(outBase, pos, rows[i].Name.Span);
        }

        for (var i = 0; i < count; i++)
        {
            pos = WriteBinStr(outBase, pos, rows[i].Email.Span);
        }

        for (var i = 0; i < count; i++)
        {
            pos = WriteBinStr(outBase, pos, rows[i].Department.Span);
        }

        for (var i = 0; i < count; i++)
        {
            var sal = rows[i].Salary;
            ref readonly var raw = ref Unsafe.As<decimal, DecimalRaw>(ref sal);
            *(ulong*)(outBase + pos) = raw.Lo64;
            *(uint*)(outBase + pos + 8) = raw.Hi32;
            *(int*)(outBase + pos + 12) = raw.Flags;
            pos += 16;
        }

        pos += _native.EncodeDeltaVarInt32(years, new Span<byte>(outBase + pos, outCap - pos));
        pos += _native.PackBooleans(bools, new Span<byte>(outBase + pos, outCap - pos));
        return pos;
    }

    [Benchmark(Description = "BinV3 DEC: Pure C# Utf8String (zero-copy)")]
    public IList<EmployeeUtf8Sg> BinV3DecPureUtf8() => AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(_binV3Utf8);

    [Benchmark(Description = "BinV3 DEC: C# + Axon.Native ASM (class, zero-copy)")]
    public List<EmployeeUtf8Sg> BinV3DecAsmClass()
    {
        var span = _binV3Utf8Mem.Span;
        var pos = SkipBinHeader(span, out var rowCount);

        using var colLease = _colScratch.AcquirePointerLease();
        var ids = new Span<int>((void*)colLease.Pointer, rowCount);
        var years = new Span<int>((int*)colLease.Pointer + rowCount, rowCount);
        var bools = new Span<byte>((byte*)((int*)colLease.Pointer + (rowCount * 2)), rowCount);

        pos += _native.DecodeDeltaVarInt32(span[pos..], ids);

        var result = new List<EmployeeUtf8Sg>(rowCount);
        CollectionsMarshal.SetCount(result, rowCount);
        var outSpan = CollectionsMarshal.AsSpan(result);

        fixed (byte* basePtr = &MemoryMarshal.GetReference(span))
        {
            for (var i = 0; i < rowCount; i++)
            {
                var slen = ReadVarU32(basePtr, ref pos);
                outSpan[i] = new EmployeeUtf8Sg
                {
                    Id = ids[i],
                    Name = new Utf8String(_binV3Utf8Mem.Slice(pos, slen)),
                };
                pos += slen;
            }

            for (var i = 0; i < rowCount; i++)
            {
                var slen = ReadVarU32(basePtr, ref pos);
                outSpan[i].Email = new Utf8String(_binV3Utf8Mem.Slice(pos, slen));
                pos += slen;
            }

            for (var i = 0; i < rowCount; i++)
            {
                var slen = ReadVarU32(basePtr, ref pos);
                outSpan[i].Department = new Utf8String(_binV3Utf8Mem.Slice(pos, slen));
                pos += slen;
            }

            for (var i = 0; i < rowCount; i++)
            {
                DecimalRaw raw;
                raw.Lo64 = *(ulong*)(basePtr + pos);
                raw.Hi32 = *(uint*)(basePtr + pos + 8);
                raw.Flags = *(int*)(basePtr + pos + 12);
                pos += 16;
                outSpan[i].Salary = Unsafe.As<DecimalRaw, decimal>(ref raw);
            }
        }

        pos += _native.DecodeDeltaVarInt32(span[pos..], years);
        _native.UnpackBooleans(span[pos..], bools);

        for (var i = 0; i < rowCount; i++)
        {
            var e = outSpan[i];
            e.YearsExperience = years[i];
            e.Active = bools[i] != 0;
        }

        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ParsePosInt(byte* p, int len)
    {
        var acc = 0;
        for (var i = 0; i < len; i++)
        {
            acc = (acc * 10) + (p[i] - '0');
        }

        return acc;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static decimal ParseFastDecimal(byte* p, int len)
    {
        ulong acc = 0;
        var dot = -1;
        for (var i = 0; i < len; i++)
        {
            var c = p[i];
            if (c == (byte)'.')
            {
                dot = i;
            }
            else
            {
                acc = (acc * 10ul) + (uint)(c - '0');
            }
        }

        var scale = dot >= 0 ? (byte)(len - dot - 1) : (byte)0;
        DecimalRaw raw;
        raw.Flags = scale << 16;
        raw.Hi32 = 0;
        raw.Lo64 = acc;
        return Unsafe.As<DecimalRaw, decimal>(ref raw);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WriteVarUInt32(byte* dst, uint value)
    {
        var n = 0;
        while (value >= 0x80u)
        {
            dst[n++] = (byte)((value & 0x7Fu) | 0x80u);
            value >>= 7;
        }

        dst[n++] = (byte)value;
        return n;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int WriteBinStr(byte* dstBase, int pos, ReadOnlySpan<byte> utf8)
    {
        var len = utf8.Length;
        if (len < 0x80)
        {
            dstBase[pos++] = (byte)len;
        }
        else
        {
            pos += WriteVarUInt32(dstBase + pos, (uint)len);
        }

        fixed (byte* src = &MemoryMarshal.GetReference(utf8))
        {
            Buffer.MemoryCopy(src, dstBase + pos, len, len);
        }

        return pos + len;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ReadVarU32(byte* ptr, ref int pos)
    {
        uint b = ptr[pos++];
        if (b < 0x80u)
        {
            return (int)b;
        }

        var v = b & 0x7Fu;
        var shift = 7;
        while (true)
        {
            b = ptr[pos++];
            v |= (b & 0x7Fu) << shift;
            if (b < 0x80u)
            {
                return (int)v;
            }

            shift += 7;
        }
    }

    private static int SkipBinHeader(ReadOnlySpan<byte> span, out int rowCount)
    {
        var pos = 2;
        fixed (byte* ptr = &MemoryMarshal.GetReference(span))
        {
            var typeNameLen = ReadVarU32(ptr, ref pos);
            pos += typeNameLen;
            var cols = ReadVarU32(ptr, ref pos);
            for (var c = 0; c < cols; c++)
            {
                var colNameLen = ReadVarU32(ptr, ref pos);
                pos += colNameLen + 2;
            }

            rowCount = ReadVarU32(ptr, ref pos);
        }

        return pos;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DecimalRaw
    {
        public int Flags;
        public uint Hi32;
        public ulong Lo64;
    }
}
