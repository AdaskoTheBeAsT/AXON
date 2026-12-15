using System.Runtime;
using Axon;
using Axon.Native;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Reports;

namespace Axon.Assembler.Bench;

public sealed class AssemblerBenchConfig : ManualConfig
{
    public AssemblerBenchConfig()
    {
        AddJob(Job.ShortRun
            .WithWarmupCount(3)
            .WithIterationCount(8)
            .WithGcServer(GCSettings.IsServerGC)
            .WithId("ShortRun"));

        SummaryStyle = SummaryStyle.Default.WithRatioStyle(RatioStyle.Trend);
    }
}

[MemoryDiagnoser]
[RankColumn]
public class AssemblerVsPureCSharpBenchmarks : IDisposable
{
    private const int EmployeeCount = 1000;

    private AxonNativeLibrary _native = null!;
    private AxonNativeEmployeeCodec _asmCodec = null!;
    private AxonUtf8Buffer _reusableBuffer = null!;
    private List<EmployeeSg> _stringRows = null!;
    private List<EmployeeUtf8Sg> _utf8Rows = null!;
    private EmployeeUtf8Struct[] _structRows = null!;
    private EmployeeUtf8Struct[] _structDst = null!;
    private EmployeeUtf8StructSg[] _structSgRows = null!;
    private EmployeeUtf8StructSg[] _structSgDst = null!;
    private byte[] _v1Utf8Bytes = null!;
    private ReadOnlyMemory<byte> _v1Utf8Mem;
    private byte[] _binV3Utf8Bytes = null!;
    private ReadOnlyMemory<byte> _binV3Utf8Mem;
    private byte[] _binV3StrBytes = null!;

    [GlobalSetup]
    public void Setup()
    {
        _native = AxonNativeLibrary.Load();
        _asmCodec = new AxonNativeEmployeeCodec(_native);
        _reusableBuffer = new AxonUtf8Buffer(128 * 1024);

        (_stringRows, _utf8Rows, _structRows, _structSgRows) = EmployeeDataset.Generate(EmployeeCount, seed: 42);
        _structDst = new EmployeeUtf8Struct[EmployeeCount];
        _structSgDst = new EmployeeUtf8StructSg[EmployeeCount];

        _v1Utf8Bytes = AxonSerializer.SerializeToUtf8Bytes(_utf8Rows, EmployeeUtf8Sg.AxonTypeInfo);
        _v1Utf8Mem = new ReadOnlyMemory<byte>(_v1Utf8Bytes);
        _binV3Utf8Bytes = AxonBinarySerializer.SerializeBinary(_utf8Rows);
        _binV3Utf8Mem = new ReadOnlyMemory<byte>(_binV3Utf8Bytes);
        _binV3StrBytes = AxonBinarySerializer.SerializeBinary(_stringRows);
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
            _asmCodec?.Dispose();
            _native?.Dispose();
            _reusableBuffer?.Dispose();
        }
    }

    // --- AXON v1 UTF-8 Serialize ---

    [Benchmark(Description = "v1 SER: Pure C# string (SG, alloc)")]
    public byte[] V1SerPureString() => AxonSerializer.SerializeToUtf8Bytes(_stringRows, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "v1 SER: Pure C# Utf8String (SG, alloc)")]
    public byte[] V1SerPureUtf8Alloc() => AxonSerializer.SerializeToUtf8Bytes(_utf8Rows, EmployeeUtf8Sg.AxonTypeInfo);

    [Benchmark(Baseline = true, Description = "v1 SER: Pure C# Utf8String (SG, reuse buf)")]
    public int V1SerPureUtf8Reuse()
    {
        _reusableBuffer.Reset();
        AxonSerializer.SerializeTo(_utf8Rows, _reusableBuffer, EmployeeUtf8Sg.AxonTypeInfo);
        return _reusableBuffer.Length;
    }

    [Benchmark(Description = "v1 SER: Pure C# Utf8String struct (SG, reuse buf)")]
    public int V1SerPureUtf8StructReuse()
    {
        _reusableBuffer.Reset();
        AxonSerializer.SerializeTo((ReadOnlySpan<EmployeeUtf8StructSg>)_structSgRows, _reusableBuffer, EmployeeUtf8StructSg.AxonTypeInfo);
        return _reusableBuffer.Length;
    }

    [Benchmark(Description = "v1 SER: C# + ASM Wrapper (class, scratch)")]
    public int V1SerAsmClassScratch() => _asmCodec.SerializeV1ToScratch(_utf8Rows);

    [Benchmark(Description = "v1 SER: C# + ASM Wrapper (struct, scratch)")]
    public int V1SerAsmStructScratch() => _asmCodec.SerializeV1StructsToScratch(_structRows);

    // --- AXON v1 UTF-8 Parse ---

    [Benchmark(Description = "v1 PARSE: Pure C# string (SG)")]
    public IList<EmployeeSg> V1ParsePureString() => AxonSerializer.Deserialize(_v1Utf8Bytes, EmployeeSg.AxonTypeInfo);

    [Benchmark(Description = "v1 PARSE: Pure C# Utf8String (SG, zero-copy)")]
    public IList<EmployeeUtf8Sg> V1ParsePureUtf8() => AxonSerializer.Deserialize(_v1Utf8Bytes, EmployeeUtf8Sg.AxonTypeInfo);

    [Benchmark(Description = "v1 PARSE: Pure C# Utf8String struct (SG, zero-GC)")]
    public int V1ParsePureUtf8Struct() => AxonSerializer.Deserialize(_v1Utf8Mem, _structSgDst.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo);

    [Benchmark(Description = "v1 PARSE: C# + ASM Wrapper (class, zero-copy)")]
    public List<EmployeeUtf8Sg> V1ParseAsmClass() => _asmCodec.DeserializeV1(_v1Utf8Mem);

    [Benchmark(Description = "v1 PARSE: C# + ASM Wrapper (struct, zero-GC)")]
    public int V1ParseAsmStruct() => _asmCodec.DeserializeV1Structs(_v1Utf8Mem, _structDst);

    // --- AXON Binary v3 Encode ---

    [Benchmark(Description = "BinV3 ENC: Pure C# string (SG, alloc)")]
    public byte[] BinV3EncPureString() => AxonBinarySerializer.SerializeBinary(_stringRows);

    [Benchmark(Description = "BinV3 ENC: Pure C# Utf8String (SG, alloc)")]
    public byte[] BinV3EncPureUtf8() => AxonBinarySerializer.SerializeBinary(_utf8Rows);

    [Benchmark(Description = "BinV3 ENC: Pure C# Utf8String (SG, reuse buf)")]
    public int BinV3EncPureUtf8Reuse()
    {
        _reusableBuffer.Reset();
        AxonBinarySerializer.SerializeBinaryTo(_utf8Rows, _reusableBuffer, EmployeeUtf8Sg.AxonTypeInfo);
        return _reusableBuffer.Length;
    }

    [Benchmark(Description = "BinV3 ENC: Pure C# Utf8String struct (SG, reuse buf)")]
    public int BinV3EncPureUtf8StructReuse()
    {
        _reusableBuffer.Reset();
        AxonBinarySerializer.SerializeBinaryTo((ReadOnlySpan<EmployeeUtf8StructSg>)_structSgRows, _reusableBuffer, EmployeeUtf8StructSg.AxonTypeInfo);
        return _reusableBuffer.Length;
    }

    [Benchmark(Description = "BinV3 ENC: C# + ASM Wrapper (class, alloc)")]
    public byte[] BinV3EncAsmClassAlloc() => _asmCodec.SerializeBinaryV3Alloc(_utf8Rows);

    [Benchmark(Description = "BinV3 ENC: C# + ASM Wrapper (class, scratch)")]
    public int BinV3EncAsmClassScratch() => _asmCodec.SerializeBinaryV3ToScratch(_utf8Rows);

    // --- AXON Binary v3 Decode ---

    [Benchmark(Description = "BinV3 DEC: Pure C# string (SG)")]
    public IList<EmployeeSg> BinV3DecPureString() => AxonBinarySerializer.DeserializeBinary<EmployeeSg>(_binV3StrBytes);

    [Benchmark(Description = "BinV3 DEC: Pure C# Utf8String (SG, zero-copy)")]
    public IList<EmployeeUtf8Sg> BinV3DecPureUtf8() => AxonBinarySerializer.DeserializeBinary<EmployeeUtf8Sg>(_binV3Utf8Bytes);

    [Benchmark(Description = "BinV3 DEC: Pure C# Utf8String struct (SG, zero-GC)")]
    public int BinV3DecPureUtf8Struct() => AxonBinarySerializer.DeserializeBinary(_binV3Utf8Mem, _structSgDst.AsSpan(), EmployeeUtf8StructSg.AxonTypeInfo);

    [Benchmark(Description = "BinV3 DEC: C# + ASM Wrapper (class, zero-copy)")]
    public List<EmployeeUtf8Sg> BinV3DecAsmClass() => _asmCodec.DeserializeBinaryV3(_binV3Utf8Mem);

    [Benchmark(Description = "BinV3 DEC: C# + ASM Wrapper (struct, zero-GC)")]
    public int BinV3DecAsmStruct() => _asmCodec.DeserializeBinaryV3Structs(_binV3Utf8Mem, _structDst);
}

[MemoryDiagnoser]
[RankColumn]
public class AssemblerMicroKernelBenchmarks : IDisposable
{
    private AxonNativeLibrary _native = null!;
    private byte[] _v1Bytes = null!;
    private int[] _ids = null!;
    private int[] _decIds = null!;
    private byte[] _wire = null!;
    private int _wireLen;
    private byte[] _bools = null!;
    private byte[] _packed = null!;
    private byte[] _unpacked = null!;

    [GlobalSetup]
    public void Setup()
    {
        _native = AxonNativeLibrary.Load();
        var (_, utf8Rows, _, _) = EmployeeDataset.Generate(1000, seed: 42);
        _v1Bytes = AxonSerializer.SerializeToUtf8Bytes(utf8Rows, EmployeeUtf8Sg.AxonTypeInfo);

        _ids = new int[utf8Rows.Count];
        _decIds = new int[utf8Rows.Count];
        _bools = new byte[utf8Rows.Count];
        for (var i = 0; i < utf8Rows.Count; i++)
        {
            _ids[i] = utf8Rows[i].Id;
            _bools[i] = utf8Rows[i].Active ? (byte)1 : (byte)0;
        }

        _wire = new byte[utf8Rows.Count * 6];
        _wireLen = _native.EncodeDeltaVarInt32(_ids, _wire);
        _packed = new byte[(utf8Rows.Count + 7) >> 3];
        _unpacked = new byte[utf8Rows.Count];
        _native.PackBooleans(_bools, _packed);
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
            _native?.Dispose();
        }
    }

    [Benchmark(Description = "CountRows (64KB): Pure C# Span.Count")]
    public int CountRowsPureCSharp() => _v1Bytes.AsSpan().Count((byte)'\n');

    [Benchmark(Description = "CountRows (64KB): ASM AVX2 (Axon.Native)")]
    public int CountRowsAsm() => _native.CountRows(_v1Bytes);

    [Benchmark(Description = "DeltaVarInt32 Enc (1K): Pure C# Scalar")]
    public int DeltaEncPureCSharpScalar() => PureCsEncodeDeltaInt32(_ids, _wire);

    [Benchmark(Description = "DeltaVarInt32 Enc (1K): Pure C# SIMD (AxonSimdKernels)")]
    public int DeltaEncPureCSharpSimd() => AxonSimdKernels.EncodeDeltaVarInt32(_ids, _wire);

    [Benchmark(Description = "DeltaVarInt32 Enc (1K): ASM x64 (Axon.Native)")]
    public int DeltaEncAsm() => _native.EncodeDeltaVarInt32(_ids, _wire);

    [Benchmark(Description = "DeltaVarInt32 Dec (1K): Pure C# Scalar")]
    public int DeltaDecPureCSharpScalar() => PureCsDecodeDeltaInt32(_wire.AsSpan(0, _wireLen), _decIds);

    [Benchmark(Description = "DeltaVarInt32 Dec (1K): Pure C# SIMD (AxonSimdKernels)")]
    public int DeltaDecPureCSharpSimd() => AxonSimdKernels.DecodeDeltaVarInt32(_wire.AsSpan(0, _wireLen), _decIds);

    [Benchmark(Description = "DeltaVarInt32 Dec (1K): ASM x64 (Axon.Native)")]
    public int DeltaDecAsm() => _native.DecodeDeltaVarInt32(_wire.AsSpan(0, _wireLen), _decIds);

    [Benchmark(Description = "PackBooleans (1K): Pure C# Scalar")]
    public int PackBoolsPureCSharpScalar() => PureCsPackBools(_bools, _packed);

    [Benchmark(Description = "PackBooleans (1K): Pure C# SIMD (AxonSimdKernels)")]
    public int PackBoolsPureCSharpSimd() => AxonSimdKernels.PackBooleans(_bools, _packed);

    [Benchmark(Description = "PackBooleans (1K): ASM AVX2 (Axon.Native)")]
    public int PackBoolsAsm() => _native.PackBooleans(_bools, _packed);

    [Benchmark(Description = "UnpackBooleans (1K): Pure C# Scalar")]
    public int UnpackBoolsPureCSharpScalar() => PureCsUnpackBools(_packed, _unpacked);

    [Benchmark(Description = "UnpackBooleans (1K): Pure C# SIMD (AxonSimdKernels)")]
    public int UnpackBoolsPureCSharpSimd() => AxonSimdKernels.UnpackBooleans(_packed, _unpacked);

    [Benchmark(Description = "UnpackBooleans (1K): ASM x64 (Axon.Native)")]
    public int UnpackBoolsAsm()
    {
        _native.UnpackBooleans(_packed, _unpacked);
        return _unpacked.Length;
    }

    private static int PureCsEncodeDeltaInt32(ReadOnlySpan<int> input, Span<byte> dst)
    {
        long prev = 0;
        var pos = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var cur = (long)input[i];
            var delta = cur - prev;
            prev = cur;
            var zz = (ulong)((delta << 1) ^ (delta >> 63));
            while (zz >= 0x80ul)
            {
                dst[pos++] = (byte)((zz & 0x7Ful) | 0x80ul);
                zz >>= 7;
            }

            dst[pos++] = (byte)zz;
        }

        return pos;
    }

    private static int PureCsDecodeDeltaInt32(ReadOnlySpan<byte> src, Span<int> dst)
    {
        long prev = 0;
        var pos = 0;
        for (var i = 0; i < dst.Length; i++)
        {
            ulong zz = 0;
            var shift = 0;
            while (true)
            {
                var b = src[pos++];
                zz |= (ulong)(b & 0x7Fu) << shift;
                if (b < 0x80)
                {
                    break;
                }

                shift += 7;
            }

            var delta = (long)((zz >> 1) ^ (0ul - (zz & 1ul)));
            prev += delta;
            dst[i] = unchecked((int)prev);
        }

        return pos;
    }

    private static int PureCsPackBools(ReadOnlySpan<byte> src, Span<byte> dst)
    {
        dst.Clear();
        for (var i = 0; i < src.Length; i++)
        {
            if (src[i] != 0)
            {
                dst[i >> 3] |= (byte)(1 << (i & 7));
            }
        }

        return (src.Length + 7) >> 3;
    }

    private static int PureCsUnpackBools(ReadOnlySpan<byte> packed, Span<byte> dst)
    {
        for (var i = 0; i < dst.Length; i++)
        {
            dst[i] = (byte)((packed[i >> 3] >> (i & 7)) & 1);
        }

        return dst.Length;
    }
}
