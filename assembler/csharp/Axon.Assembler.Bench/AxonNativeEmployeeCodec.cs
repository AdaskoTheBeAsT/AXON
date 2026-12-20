using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AdaskoTheBeAsT.Interop.Unmanaged;
using Axon;
using Axon.Native;

namespace Axon.Assembler.Bench;

/// <summary>
/// C# wrapper combining <see cref="AxonNativeLibrary"/> (x86-64 SIMD assembly via
/// <c>AdaskoTheBeAsT.Interop.Unmanaged</c>) and <see cref="UnmanagedScratchBuffer"/>
/// for wire-compatible AXON v1 UTF-8 and Columnar Binary v3 Employee serialization/deserialization.
/// </summary>
#pragma warning disable S6640 // Native x86-64 SIMD interop benchmark requires unsafe pointer access.
public sealed unsafe class AxonNativeEmployeeCodec : IDisposable
#pragma warning restore S6640
{
    private static readonly byte[] V1HeaderPrefix = Encoding.UTF8.GetBytes("`EmployeeUtf8Sg[");
    private static readonly byte[] V1HeaderSuffix = Encoding.UTF8.GetBytes("](id:I,name:S,email:S,department:S,salary:D,yearsExperience:I,active:B)\n");

    // Exact byte-for-byte AXON Binary v3 columnar header matching AxonBinarySerializer.SerializeBinary<EmployeeUtf8Sg>
    private static readonly byte[] BinaryV3HeaderPrefix =
    [
        0x03, 0x00, // Version 3, flags = 0 (uncompressed, no row nulls)
        14, (byte)'E', (byte)'m', (byte)'p', (byte)'l', (byte)'o', (byte)'y', (byte)'e', (byte)'e', (byte)'U', (byte)'t', (byte)'f', (byte)'8', (byte)'S', (byte)'g',
        7, // 7 columns
        2, (byte)'I', (byte)'d', 2, 0x02, // Int32 | ColFlagDeltaEncoded
        4, (byte)'N', (byte)'a', (byte)'m', (byte)'e', 1, 0x00, // String
        5, (byte)'E', (byte)'m', (byte)'a', (byte)'i', (byte)'l', 1, 0x00, // String
        10, (byte)'D', (byte)'e', (byte)'p', (byte)'a', (byte)'r', (byte)'t', (byte)'m', (byte)'e', (byte)'n', (byte)'t', 1, 0x00, // String
        6, (byte)'S', (byte)'a', (byte)'l', (byte)'a', (byte)'r', (byte)'y', 8, 0x00, // Decimal (16B LE)
        15, (byte)'Y', (byte)'e', (byte)'a', (byte)'r', (byte)'s', (byte)'E', (byte)'x', (byte)'p', (byte)'e', (byte)'r', (byte)'i', (byte)'e', (byte)'n', (byte)'c', (byte)'e', 2, 0x02, // Int32 | ColFlagDeltaEncoded
        6, (byte)'A', (byte)'c', (byte)'t', (byte)'i', (byte)'v', (byte)'e', 6, 0x00, // Boolean (bit-packed)
    ];

    private readonly AxonNativeLibrary _native;
    private readonly UnmanagedScratchBuffer _fieldOffsetScratch; // uint[16384] = 64 KB
    private readonly UnmanagedScratchBuffer _columnScratch;      // int[4096] + int[4096] + byte[4096]
    private readonly UnmanagedScratchBuffer _outputScratch;      // 128 KB reusable unmanaged output buffer
    private bool _disposed;

    public AxonNativeEmployeeCodec(AxonNativeLibrary native)
    {
        _native = native;
        _fieldOffsetScratch = new UnmanagedScratchBuffer(16384 * sizeof(uint), zeroMemory: false);
        _columnScratch = new UnmanagedScratchBuffer(64 * 1024, zeroMemory: false);
        _outputScratch = new UnmanagedScratchBuffer(128 * 1024, zeroMemory: false);
    }

    public AxonNativeLibrary Native => _native;

    /// <summary>
    /// Serializes <paramref name="employees"/> to AXON v1 UTF-8 using x86-64 ASM leaf kernels
    /// (<c>axon_asm_format_i64</c> and <c>axon_asm_copy_if_clean</c>) into the reusable <see cref="UnmanagedScratchBuffer"/>.
    /// </summary>
    public int SerializeV1ToScratch(List<EmployeeUtf8Sg> employees)
    {
        var rows = CollectionsMarshal.AsSpan(employees);
        using var outLease = _outputScratch.AcquirePointerLease();
        var dst = new Span<byte>((void*)outLease.Pointer, outLease.ByteLength);
        return SerializeV1Core(rows, dst);
    }

    public byte[] SerializeV1Alloc(List<EmployeeUtf8Sg> employees)
    {
        var len = SerializeV1ToScratch(employees);
        using var outLease = _outputScratch.AcquirePointerLease();
        return new ReadOnlySpan<byte>((void*)outLease.Pointer, len).ToArray();
    }

    public int SerializeV1StructsToScratch(ReadOnlySpan<EmployeeUtf8Struct> rows)
    {
        using var outLease = _outputScratch.AcquirePointerLease();
        var dst = new Span<byte>((void*)outLease.Pointer, outLease.ByteLength);
        return SerializeV1StructsCore(rows, dst);
    }

    /// <summary>
    /// Deserializes AXON v1 UTF-8 into managed <see cref="EmployeeUtf8Sg"/> class instances using
    /// single-pass AVX2 <c>axon_asm_index_fields</c> into <see cref="UnmanagedScratchBuffer"/> + zero-copy <see cref="Utf8String"/> slices.
    /// </summary>
    public List<EmployeeUtf8Sg> DeserializeV1(ReadOnlyMemory<byte> utf8Memory)
    {
        var span = utf8Memory.Span;
        var hdrEnd = _native.FindLineEnd(span);
        if (hdrEnd >= span.Length)
        {
            return [];
        }

        var bodyStart = hdrEnd + 1;
        var bodySpan = span[bodyStart..];
        var bodyMem = utf8Memory[bodyStart..];

        using var offsetLease = _fieldOffsetScratch.AcquirePointerLease();
        var maxOffsets = offsetLease.ByteLength / sizeof(uint);
        var offsetsSpan = new Span<uint>((void*)offsetLease.Pointer, maxOffsets);
        var totalFields = _native.IndexFields(bodySpan, (byte)'|', offsetsSpan, out var hasSpecial);
        if (hasSpecial)
        {
            return (List<EmployeeUtf8Sg>)AxonSerializer.Deserialize(utf8Memory, EmployeeUtf8Sg.AxonTypeInfo);
        }

        var estRows = totalFields / 7;
        var result = new List<EmployeeUtf8Sg>(estRows);
        CollectionsMarshal.SetCount(result, estRows);
        var outSpan = CollectionsMarshal.AsSpan(result);

        var offsetsPtr = (uint*)offsetLease.Pointer;
        var rowIdx = 0;
        var fIdx = 0;
        var pos = 0;
        var bodyLen = bodySpan.Length;

        if (MemoryMarshal.TryGetArray(bodyMem, out var bodySeg) && bodySeg.Array is { } bodyArr)
        {
            var bodyBase = bodySeg.Offset;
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
                        Id = ParsePositiveInt32(bodyPtr + pos, d0 - pos),
                        Name = new Utf8String(bodyArr, bodyBase + d0 + 1, d1 - d0 - 1),
                        Email = new Utf8String(bodyArr, bodyBase + d1 + 1, d2 - d1 - 1),
                        Department = new Utf8String(bodyArr, bodyBase + d2 + 1, d3 - d2 - 1),
                        Salary = ParseFastDecimal(bodyPtr + d3 + 1, d4 - d3 - 1),
                        YearsExperience = ParsePositiveInt32(bodyPtr + d4 + 1, d5 - d4 - 1),
                        Active = bodyPtr[d5 + 1] == (byte)'1',
                    };

                    pos = nl + 1;
                }
            }
        }
        else
        {
            rowIdx = DeserializeV1NonArray(bodyMem, bodySpan, offsetsPtr, totalFields, outSpan);
        }

        if (rowIdx != estRows)
        {
            CollectionsMarshal.SetCount(result, rowIdx);
        }

        return result;
    }

    /// <summary>
    /// Zero-GC deserialization of AXON v1 UTF-8 into pre-allocated <see cref="EmployeeUtf8Struct"/> span using
    /// single-pass AVX2 <c>axon_asm_index_fields</c> into <see cref="UnmanagedScratchBuffer"/>.
    /// </summary>
    public int DeserializeV1Structs(ReadOnlyMemory<byte> utf8Memory, Span<EmployeeUtf8Struct> destination)
    {
        var span = utf8Memory.Span;
        var hdrEnd = _native.FindLineEnd(span);
        if (hdrEnd >= span.Length)
        {
            return 0;
        }

        var bodyStart = hdrEnd + 1;
        var bodySpan = span[bodyStart..];
        var bodyMem = utf8Memory[bodyStart..];

        using var offsetLease = _fieldOffsetScratch.AcquirePointerLease();
        var maxOffsets = offsetLease.ByteLength / sizeof(uint);
        var offsetsSpan = new Span<uint>((void*)offsetLease.Pointer, maxOffsets);
        var totalFields = _native.IndexFields(bodySpan, (byte)'|', offsetsSpan, out _);

        var offsetsPtr = (uint*)offsetLease.Pointer;
        var rowIdx = 0;
        var fIdx = 0;
        var pos = 0;
        var bodyLen = bodySpan.Length;
        var maxRows = destination.Length;

        if (MemoryMarshal.TryGetArray(bodyMem, out var bodySeg) && bodySeg.Array is { } bodyArr)
        {
            var bodyBase = bodySeg.Offset;
            fixed (byte* bodyPtr = &MemoryMarshal.GetReference(bodySpan))
            {
                while (pos < bodyLen && rowIdx < maxRows && fIdx + 7 <= totalFields)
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

                    ref var dst = ref destination[rowIdx++];
                    dst.Id = ParsePositiveInt32(bodyPtr + pos, d0 - pos);
                    dst.Name = new Utf8String(bodyArr, bodyBase + d0 + 1, d1 - d0 - 1);
                    dst.Email = new Utf8String(bodyArr, bodyBase + d1 + 1, d2 - d1 - 1);
                    dst.Department = new Utf8String(bodyArr, bodyBase + d2 + 1, d3 - d2 - 1);
                    dst.Salary = ParseFastDecimal(bodyPtr + d3 + 1, d4 - d3 - 1);
                    dst.YearsExperience = ParsePositiveInt32(bodyPtr + d4 + 1, d5 - d4 - 1);
                    dst.Active = bodyPtr[d5 + 1] == (byte)'1';

                    pos = nl + 1;
                }
            }
        }
        else
        {
            rowIdx = DeserializeV1StructsNonArray(bodyMem, bodySpan, offsetsPtr, totalFields, destination);
        }

        return rowIdx;
    }

    /// <summary>
    /// Encodes <paramref name="employees"/> into a byte-for-byte identical AXON Binary v3 columnar payload
    /// using x86-64 ASM <c>axon_asm_zigzag_delta_encode_i32</c> and AVX2 <c>axon_asm_pack_bools</c>.
    /// </summary>
    public int SerializeBinaryV3ToScratch(List<EmployeeUtf8Sg> employees)
    {
        var rows = CollectionsMarshal.AsSpan(employees);
        var count = rows.Length;

        using var colLease = _columnScratch.AcquirePointerLease();
        using var outLease = _outputScratch.AcquirePointerLease();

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

        // Col 0: Id via x86-64 ASM ZigZag + Delta + VarInt32
        pos += _native.EncodeDeltaVarInt32(ids, new Span<byte>(outBase + pos, outCap - pos));

        // Col 1: Name
        for (var i = 0; i < count; i++)
        {
            pos = WriteBinaryUtf8String(outBase, pos, rows[i].Name.Span);
        }

        // Col 2: Email
        for (var i = 0; i < count; i++)
        {
            pos = WriteBinaryUtf8String(outBase, pos, rows[i].Email.Span);
        }

        // Col 3: Department
        for (var i = 0; i < count; i++)
        {
            pos = WriteBinaryUtf8String(outBase, pos, rows[i].Department.Span);
        }

        // Col 4: Salary (16-byte LE [Lo32, Mid32, Hi32, Flags])
        for (var i = 0; i < count; i++)
        {
            var sal = rows[i].Salary;
            ref readonly var raw = ref Unsafe.As<decimal, DecimalRaw>(ref sal);
            *(ulong*)(outBase + pos) = raw.Lo64;
            *(uint*)(outBase + pos + 8) = raw.Hi32;
            *(int*)(outBase + pos + 12) = raw.Flags;
            pos += 16;
        }

        // Col 5: YearsExperience via x86-64 ASM ZigZag + Delta + VarInt32
        pos += _native.EncodeDeltaVarInt32(years, new Span<byte>(outBase + pos, outCap - pos));

        // Col 6: Active via AVX2 ASM bit-packer
        pos += _native.PackBooleans(bools, new Span<byte>(outBase + pos, outCap - pos));

        return pos;
    }

    public byte[] SerializeBinaryV3Alloc(List<EmployeeUtf8Sg> employees)
    {
        var len = SerializeBinaryV3ToScratch(employees);
        using var outLease = _outputScratch.AcquirePointerLease();
        return new ReadOnlySpan<byte>((void*)outLease.Pointer, len).ToArray();
    }

    /// <summary>
    /// Decodes an AXON Binary v3 columnar payload into managed <see cref="EmployeeUtf8Sg"/> objects using
    /// x86-64 ASM <c>axon_asm_zigzag_delta_decode_i32</c> and <c>axon_asm_unpack_bools</c>.
    /// </summary>
#pragma warning disable S3776 // Hot-path native SIMD columnar decoder keeps decode stages inline.
    public List<EmployeeUtf8Sg> DeserializeBinaryV3(ReadOnlyMemory<byte> data)
#pragma warning restore S3776
    {
        var span = data.Span;
        var pos = SkipBinaryV3Header(span, out var rowCount);

        using var colLease = _columnScratch.AcquirePointerLease();
        var ids = new Span<int>((void*)colLease.Pointer, rowCount);
        var years = new Span<int>((int*)colLease.Pointer + rowCount, rowCount);
        var bools = new Span<byte>((byte*)((int*)colLease.Pointer + (rowCount * 2)), rowCount);

        // Col 0: Id (1 ASM call for entire column!)
        pos += _native.DecodeDeltaVarInt32(span[pos..], ids);

        var result = new List<EmployeeUtf8Sg>(rowCount);
        CollectionsMarshal.SetCount(result, rowCount);
        var outSpan = CollectionsMarshal.AsSpan(result);

        var hasDataArr = MemoryMarshal.TryGetArray(data, out var dataSeg) && dataSeg.Array is not null;
        var dataArr = dataSeg.Array;
        var dataBase = dataSeg.Offset;

        fixed (byte* basePtr = &MemoryMarshal.GetReference(span))
        {
            if (hasDataArr)
            {
                // Col 1: Name + allocate EmployeeUtf8Sg instances
                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    outSpan[i] = new EmployeeUtf8Sg
                    {
                        Id = ids[i],
                        Name = new Utf8String(dataArr!, dataBase + pos, slen),
                    };
                    pos += slen;
                }

                // Col 2: Email
                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    outSpan[i].Email = new Utf8String(dataArr!, dataBase + pos, slen);
                    pos += slen;
                }

                // Col 3: Department
                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    outSpan[i].Department = new Utf8String(dataArr!, dataBase + pos, slen);
                    pos += slen;
                }
            }
            else
            {
                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    outSpan[i] = new EmployeeUtf8Sg
                    {
                        Id = ids[i],
                        Name = new Utf8String(data.Slice(pos, slen)),
                    };
                    pos += slen;
                }

                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    outSpan[i].Email = new Utf8String(data.Slice(pos, slen));
                    pos += slen;
                }

                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    outSpan[i].Department = new Utf8String(data.Slice(pos, slen));
                    pos += slen;
                }
            }

            // Col 4: Salary (16B LE direct struct reconstruction)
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

        // Col 5: YearsExperience (1 ASM call for entire column!)
        pos += _native.DecodeDeltaVarInt32(span[pos..], years);

        // Col 6: Active (1 ASM call for entire column!)
        _native.UnpackBooleans(span[pos..], bools);

        for (var i = 0; i < rowCount; i++)
        {
            var e = outSpan[i];
            e.YearsExperience = years[i];
            e.Active = bools[i] != 0;
        }

        return result;
    }

    /// <summary>
    /// Zero-GC Binary v3 decode into pre-allocated <see cref="EmployeeUtf8Struct"/> span using
    /// x86-64 ASM <c>axon_asm_zigzag_delta_decode_i32</c> and <c>axon_asm_unpack_bools</c>.
    /// </summary>
#pragma warning disable S3776 // Hot-path native SIMD columnar struct decoder keeps decode stages inline.
    public int DeserializeBinaryV3Structs(ReadOnlyMemory<byte> data, Span<EmployeeUtf8Struct> destination)
#pragma warning restore S3776
    {
        var span = data.Span;
        var pos = SkipBinaryV3Header(span, out var rowCount);
        if (rowCount > destination.Length)
        {
            rowCount = destination.Length;
        }

        using var colLease = _columnScratch.AcquirePointerLease();
        var ids = new Span<int>((void*)colLease.Pointer, rowCount);
        var years = new Span<int>((int*)colLease.Pointer + rowCount, rowCount);
        var bools = new Span<byte>((byte*)((int*)colLease.Pointer + (rowCount * 2)), rowCount);

        pos += _native.DecodeDeltaVarInt32(span[pos..], ids);

        var hasDataArr = MemoryMarshal.TryGetArray(data, out var dataSeg) && dataSeg.Array is not null;
        var dataArr = dataSeg.Array;
        var dataBase = dataSeg.Offset;

        fixed (byte* basePtr = &MemoryMarshal.GetReference(span))
        {
            if (hasDataArr)
            {
                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    destination[i].Id = ids[i];
                    destination[i].Name = new Utf8String(dataArr!, dataBase + pos, slen);
                    pos += slen;
                }

                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    destination[i].Email = new Utf8String(dataArr!, dataBase + pos, slen);
                    pos += slen;
                }

                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    destination[i].Department = new Utf8String(dataArr!, dataBase + pos, slen);
                    pos += slen;
                }
            }
            else
            {
                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    destination[i].Id = ids[i];
                    destination[i].Name = new Utf8String(data.Slice(pos, slen));
                    pos += slen;
                }

                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    destination[i].Email = new Utf8String(data.Slice(pos, slen));
                    pos += slen;
                }

                for (var i = 0; i < rowCount; i++)
                {
                    var slen = ReadVarUInt32Fast(basePtr, ref pos);
                    destination[i].Department = new Utf8String(data.Slice(pos, slen));
                    pos += slen;
                }
            }

            for (var i = 0; i < rowCount; i++)
            {
                DecimalRaw raw;
                raw.Lo64 = *(ulong*)(basePtr + pos);
                raw.Hi32 = *(uint*)(basePtr + pos + 8);
                raw.Flags = *(int*)(basePtr + pos + 12);
                pos += 16;
                destination[i].Salary = Unsafe.As<DecimalRaw, decimal>(ref raw);
            }
        }

        pos += _native.DecodeDeltaVarInt32(span[pos..], years);
        _native.UnpackBooleans(span[pos..], bools);

        for (var i = 0; i < rowCount; i++)
        {
            destination[i].YearsExperience = years[i];
            destination[i].Active = bools[i] != 0;
        }

        return rowCount;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _fieldOffsetScratch.Dispose();
        _columnScratch.Dispose();
        _outputScratch.Dispose();
    }

    private int SerializeV1Core(ReadOnlySpan<EmployeeUtf8Sg> rows, Span<byte> dst)
    {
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

            pos += FormatDecimalViaAsm(e.Salary, dst[pos..]);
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

    private int SerializeV1StructsCore(ReadOnlySpan<EmployeeUtf8Struct> rows, Span<byte> dst)
    {
        var pos = 0;
        V1HeaderPrefix.AsSpan().CopyTo(dst);
        pos += V1HeaderPrefix.Length;
        pos += _native.FormatInt64(rows.Length, dst[pos..]);
        V1HeaderSuffix.AsSpan().CopyTo(dst[pos..]);
        pos += V1HeaderSuffix.Length;

        for (var i = 0; i < rows.Length; i++)
        {
            ref readonly var e = ref rows[i];
            pos += _native.FormatInt64(e.Id, dst[pos..]);
            dst[pos++] = (byte)'|';

            pos += _native.CopyIfClean(e.Name.Span, (byte)'|', dst[pos..]);
            dst[pos++] = (byte)'|';

            pos += _native.CopyIfClean(e.Email.Span, (byte)'|', dst[pos..]);
            dst[pos++] = (byte)'|';

            pos += _native.CopyIfClean(e.Department.Span, (byte)'|', dst[pos..]);
            dst[pos++] = (byte)'|';

            pos += FormatDecimalViaAsm(e.Salary, dst[pos..]);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FormatDecimalViaAsm(decimal value, Span<byte> dst)
    {
        ref readonly var raw = ref Unsafe.As<decimal, DecimalRaw>(ref value);
        var scale = (raw.Flags >> 16) & 0xFF;
        if (raw.Hi32 == 0 && raw.Flags >= 0 && scale == 2)
        {
            var whole = (long)(raw.Lo64 / 100ul);
            var frac = (int)(raw.Lo64 - ((ulong)whole * 100ul));
            var n = _native.FormatInt64(whole, dst);
            dst[n] = (byte)'.';
            dst[n + 1] = (byte)('0' + (frac / 10));
            dst[n + 2] = (byte)('0' + (frac % 10));
            return n + 3;
        }

        if (raw.Hi32 == 0 && raw.Flags >= 0 && scale == 0)
        {
            return _native.FormatInt64((long)raw.Lo64, dst);
        }

        System.Buffers.Text.Utf8Formatter.TryFormat(value, dst, out var written);
        return written;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int DeserializeV1NonArray(ReadOnlyMemory<byte> bodyMem, ReadOnlySpan<byte> bodySpan, uint* offsetsPtr, int totalFields, Span<EmployeeUtf8Sg> outSpan)
    {
        var rowIdx = 0;
        var fIdx = 0;
        var pos = 0;
        var bodyLen = bodySpan.Length;
        fixed (byte* bodyPtr = &MemoryMarshal.GetReference(bodySpan))
        {
            while (pos < bodyLen && rowIdx < outSpan.Length && fIdx + 7 <= totalFields)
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
                    Id = ParsePositiveInt32(bodyPtr + pos, d0 - pos),
                    Name = new Utf8String(bodyMem.Slice(d0 + 1, d1 - d0 - 1)),
                    Email = new Utf8String(bodyMem.Slice(d1 + 1, d2 - d1 - 1)),
                    Department = new Utf8String(bodyMem.Slice(d2 + 1, d3 - d2 - 1)),
                    Salary = ParseFastDecimal(bodyPtr + d3 + 1, d4 - d3 - 1),
                    YearsExperience = ParsePositiveInt32(bodyPtr + d4 + 1, d5 - d4 - 1),
                    Active = bodyPtr[d5 + 1] == (byte)'1',
                };

                pos = nl + 1;
            }
        }

        return rowIdx;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int DeserializeV1StructsNonArray(ReadOnlyMemory<byte> bodyMem, ReadOnlySpan<byte> bodySpan, uint* offsetsPtr, int totalFields, Span<EmployeeUtf8Struct> destination)
    {
        var rowIdx = 0;
        var fIdx = 0;
        var pos = 0;
        var bodyLen = bodySpan.Length;
        fixed (byte* bodyPtr = &MemoryMarshal.GetReference(bodySpan))
        {
            while (pos < bodyLen && rowIdx < destination.Length && fIdx + 7 <= totalFields)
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

                ref var dst = ref destination[rowIdx++];
                dst.Id = ParsePositiveInt32(bodyPtr + pos, d0 - pos);
                dst.Name = new Utf8String(bodyMem.Slice(d0 + 1, d1 - d0 - 1));
                dst.Email = new Utf8String(bodyMem.Slice(d1 + 1, d2 - d1 - 1));
                dst.Department = new Utf8String(bodyMem.Slice(d2 + 1, d3 - d2 - 1));
                dst.Salary = ParseFastDecimal(bodyPtr + d3 + 1, d4 - d3 - 1);
                dst.YearsExperience = ParsePositiveInt32(bodyPtr + d4 + 1, d5 - d4 - 1);
                dst.Active = bodyPtr[d5 + 1] == (byte)'1';

                pos = nl + 1;
            }
        }

        return rowIdx;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ParsePositiveInt32(byte* p, int len)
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
    private static int WriteBinaryUtf8String(byte* dstBase, int pos, ReadOnlySpan<byte> utf8)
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
    private static int ReadVarUInt32Fast(byte* ptr, ref int pos)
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

    private static int SkipBinaryV3Header(ReadOnlySpan<byte> span, out int rowCount)
    {
        var pos = 2; // version(3) + flags
        fixed (byte* ptr = &MemoryMarshal.GetReference(span))
        {
            var typeNameLen = ReadVarUInt32Fast(ptr, ref pos);
            pos += typeNameLen;
            var colCount = ReadVarUInt32Fast(ptr, ref pos);
            for (var c = 0; c < colCount; c++)
            {
                var colNameLen = ReadVarUInt32Fast(ptr, ref pos);
                pos += colNameLen + 2; // name + kind + colFlags
            }

            rowCount = ReadVarUInt32Fast(ptr, ref pos);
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
