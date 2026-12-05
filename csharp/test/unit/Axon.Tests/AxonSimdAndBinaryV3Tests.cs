using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public partial class AxonSimdAndBinaryV3Tests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1000)]
    public void SimdBooleans_PackAndUnpack_MatchScalarAcrossAllLengths(int count)
    {
        var state = (uint)(1234 + count);
        var srcBytes = new byte[count];
        var srcBools = new bool[count];
        for (var i = 0; i < count; i++)
        {
            var isTrue = (NextPseudoRandom(ref state) & 1u) != 0u;
            srcBools[i] = isTrue;
            if (!isTrue)
            {
                srcBytes[i] = 0;
            }
            else if (i % 3 == 0)
            {
                srcBytes[i] = 0xFF;
            }
            else if (i % 2 == 0)
            {
                srcBytes[i] = 0x02;
            }
            else
            {
                srcBytes[i] = 1;
            }
        }

        var expectedLen = (count + 7) >> 3;
        var packedFromBytes = new byte[expectedLen];
        var packedFromBools = new byte[expectedLen];

        AxonSimdKernels.PackBooleans(srcBytes, packedFromBytes).Should().Be(expectedLen);
        AxonSimdKernels.PackBooleans(srcBools, packedFromBools).Should().Be(expectedLen);
        packedFromBytes.Should().Equal(packedFromBools);

        var unpackedBytes = new byte[count];
        var unpackedBools = new bool[count];
        AxonSimdKernels.UnpackBooleans(packedFromBytes, unpackedBytes).Should().Be(count);
        AxonSimdKernels.UnpackBooleans(packedFromBytes, unpackedBools).Should().Be(count);

        for (var i = 0; i < count; i++)
        {
            var expectedBit = ((packedFromBytes[i >> 3] >> (i & 7)) & 1) != 0;
            expectedBit.Should().Be(srcBools[i]);
            unpackedBytes[i].Should().Be(srcBools[i] ? (byte)1 : (byte)0);
            unpackedBools[i].Should().Be(srcBools[i]);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(64)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(1000)]
    public void SimdDeltaVarInt32_SmallAndExtremeDeltas_RoundTripAndMatchChunkedStreaming(int count)
    {
        var state = (uint)(777 + count);
        var values = new int[count];
        var acc = 10;
        for (var i = 0; i < count; i++)
        {
            if (i % 50 == 17)
            {
                values[i] = (i % 100 == 17) ? int.MaxValue : int.MinValue;
                acc = 0;
            }
            else if (i % 13 == 5)
            {
                values[i] = (int)(NextPseudoRandom(ref state) % 200_000u) - 100_000;
                acc = values[i];
            }
            else
            {
                acc += (int)(NextPseudoRandom(ref state) % 120u) - 60;
                values[i] = acc;
            }
        }

        var wire = new byte[(count * 6) + 16];
        var written = AxonSimdKernels.EncodeDeltaVarInt32(values, wire);

        var decoded = new int[count];
        var consumed = AxonSimdKernels.DecodeDeltaVarInt32(wire.AsSpan(0, written), decoded);
        consumed.Should().Be(written);
        decoded.Should().Equal(values);

        // Verify chunked encoding/decoding with carried prev produces identical wire bytes
        var chunkedWire = new byte[(count * 6) + 16];
        long encPrev = 0;
        var encPos = 0;
        for (var i = 0; i < count; i += 29)
        {
            var n = Math.Min(29, count - i);
            encPos += AxonSimdKernels.EncodeDeltaVarInt32(values.AsSpan(i, n), chunkedWire.AsSpan(encPos), ref encPrev);
        }

        encPos.Should().Be(written);
        chunkedWire.AsSpan(0, encPos).SequenceEqual(wire.AsSpan(0, written)).Should().BeTrue();

        var chunkedDecoded = new int[count];
        long decPrev = 0;
        var decPos = 0;
        for (var i = 0; i < count; i += 31)
        {
            var n = Math.Min(31, count - i);
            decPos += AxonSimdKernels.DecodeDeltaVarInt32(chunkedWire.AsSpan(decPos, encPos - decPos), chunkedDecoded.AsSpan(i, n), ref decPrev);
        }

        decPos.Should().Be(written);
        chunkedDecoded.Should().Equal(values);
    }

    [Fact]
    public void SimdIndexFieldsUtf8_CleanAndSpecialPrefixes_RecordExactOffsetsAndTags()
    {
        var clean = "1|Alice|Engineering|125000.50|1\n2|Bob|Sales|95000.00|0\n3|Carol|HR|88000.25|1\n"u8;
        var tape = new uint[64];
        AxonSimdKernels.TryIndexFieldsUtf8(clean, (byte)'|', tape, out var count).Should().BeTrue();
        count.Should().Be(15);

        for (var i = 0; i < count; i++)
        {
            var off = (int)(tape[i] & AxonSimdKernels.OffsetMask);
            var isLf = (tape[i] & AxonSimdKernels.LineFeedTag) != 0;
            clean[off].Should().Be(isLf ? (byte)'\n' : (byte)'|');
        }

        // Prefix stops cleanly before quote / escape / CR
        var withQuote = Encoding.UTF8.GetBytes("1|Alice|Eng\n2|\"Quoted|Name\"|Sales\n");
        var stoppedAt = AxonSimdKernels.IndexFieldsUtf8Prefix(withQuote, (byte)'|', tape, out var prefixCount);
        stoppedAt.Should().BeLessThan(withQuote.Length);
        stoppedAt.Should().BeGreaterThanOrEqualTo(12);
        prefixCount.Should().BeGreaterThanOrEqualTo(3);

        // Small tape buffer truncates cleanly without overflow
        var tinyTape = new uint[4];
        var tinyEnd = AxonSimdKernels.IndexFieldsUtf8Prefix(clean, (byte)'|', tinyTape, out var tinyCount);
        tinyCount.Should().BeLessThanOrEqualTo(4);
        tinyEnd.Should().BeLessThan(clean.Length);
    }

    [Fact]
    public void StructSourceGen_V1Utf8AndBinaryV3_SpanApisAndReusableBuffer_RoundTrip()
    {
        var source = BuildStructRows(320);
        using var v1Buf = new AxonUtf8Buffer(16384);
        AxonSerializer.SerializeTo((ReadOnlySpan<SgUtf8StructRow>)source, v1Buf, SgUtf8StructRow.AxonTypeInfo);
        var v1Bytes = v1Buf.ToByteArray();

        // Full Span<T> decode from ReadOnlyMemory<byte> (zero-copy Utf8String) and ReadOnlySpan<byte>
        var dstMem = new SgUtf8StructRow[source.Length];
        AxonSerializer.Deserialize(new ReadOnlyMemory<byte>(v1Bytes), dstMem.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(source.Length);
        AssertStructRowsEqual(source, dstMem);

        var dstSpan = new SgUtf8StructRow[source.Length];
        AxonSerializer.Deserialize(v1Bytes.AsSpan(), dstSpan.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(source.Length);
        AssertStructRowsEqual(source, dstSpan);

        // Truncated destination span returns exact capacity
        var smallDst = new SgUtf8StructRow[17];
        AxonSerializer.Deserialize(new ReadOnlyMemory<byte>(v1Bytes), smallDst.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(17);
        AssertStructRowsEqual(source.AsSpan(0, 17), smallDst);

        // Binary v3 reusable buffer + Span<T> decode (Memory and Span)
        using var binBuf = new AxonUtf8Buffer(16384);
        AxonBinarySerializer.SerializeBinaryTo((ReadOnlySpan<SgUtf8StructRow>)source, binBuf, SgUtf8StructRow.AxonTypeInfo);
        var binBytes = binBuf.ToByteArray();

        Array.Clear(dstMem);
        AxonBinarySerializer.DeserializeBinary(new ReadOnlyMemory<byte>(binBytes), dstMem.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(source.Length);
        AssertStructRowsEqual(source, dstMem);

        Array.Clear(dstSpan);
        AxonBinarySerializer.DeserializeBinary(binBytes.AsSpan(), dstSpan.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(source.Length);
        AssertStructRowsEqual(source, dstSpan);
    }

    [Fact]
    public void StructSourceGen_V1TapeFallback_HandlesQuotesEscapesCrLfAndSpecials()
    {
        var rows = new SgUtf8StructRow[]
        {
            new() { Id = 1, Name = Utf8String.FromString("Clean Row"), Department = Utf8String.FromString("Eng"), Salary = 100000.25m, Years = 5, Active = true },
            new() { Id = 2, Name = Utf8String.FromString("Has|Pipe\"Quote\\Slash"), Department = Utf8String.FromString("Line1\nLine2"), Salary = -42.50m, Years = 0, Active = false },
            new() { Id = 3, Name = Utf8String.FromString("_"), Department = Utf8String.Empty, Salary = 0.00001234m, Years = 12, Active = true },
        };

        var bytes = AxonSerializer.SerializeToUtf8Bytes((ReadOnlySpan<SgUtf8StructRow>)rows, SgUtf8StructRow.AxonTypeInfo);
        var crlfBytes = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\n", "\r\n", StringComparison.Ordinal));

        var dst = new SgUtf8StructRow[rows.Length];
        AxonSerializer.Deserialize(new ReadOnlyMemory<byte>(crlfBytes), dst.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(rows.Length);
        AssertStructRowsEqual(rows, dst);
    }

    [Fact]
    public void BinaryV3_SourceGenVsReflection_ByteForByteWireParity_AndCrossTypeDecode()
    {
        var sgRows = BuildClassRows(150);
        var reflRows = sgRows.Select(r => new PlainReflRow
        {
            Id = r.Id,
            Name = r.Name,
            Department = r.Department,
            Salary = r.Salary,
            Years = r.Years,
            Active = r.Active,
        }).ToList();

        var sgBytes = AxonBinarySerializer.SerializeBinary(sgRows, SgUtf8ClassRow.AxonTypeInfo);
        var sgAutoBytes = AxonBinarySerializer.SerializeBinary(sgRows);
        sgAutoBytes.Should().Equal(sgBytes);

        // Cross-type decode: SG class payload -> SG struct Span<T> (hits BinaryV3CanonicalColumnsHeader fast path)
        var structDst = new SgUtf8StructRow[sgRows.Count];
        AxonBinarySerializer.DeserializeBinary(new ReadOnlyMemory<byte>(sgBytes), structDst.AsSpan(), SgUtf8StructRow.AxonTypeInfo)
            .Should().Be(sgRows.Count);
        for (var i = 0; i < sgRows.Count; i++)
        {
            structDst[i].Id.Should().Be(sgRows[i].Id);
            structDst[i].Name.Should().Be(sgRows[i].Name);
            structDst[i].Department.Should().Be(sgRows[i].Department);
            structDst[i].Salary.Should().Be(sgRows[i].Salary);
            structDst[i].Years.Should().Be(sgRows[i].Years);
            structDst[i].Active.Should().Be(sgRows[i].Active);
        }

        // Reflection -> SG and SG -> Reflection cross-interoperability
        var reflBytes = AxonBinarySerializer.SerializeBinary(reflRows);
        var decodedSgFromRefl = AxonBinarySerializer.DeserializeBinary(reflBytes, SgUtf8ClassRow.AxonTypeInfo);
        decodedSgFromRefl.Should().BeEquivalentTo(sgRows);

        var decodedReflFromSg = AxonBinarySerializer.DeserializeBinary<PlainReflRow>(sgBytes);
        decodedReflFromSg.Should().BeEquivalentTo(reflRows);
    }

    [Fact]
    public void BinaryV3_SourceGenNullableRowsAndDateTimeModes_RoundTripWithCompression()
    {
        var items = new List<SgNullableRichRow>
        {
            new()
            {
                Id = 1,
                Tag = "alpha",
                Code = Utf8String.FromString("A1"),
                Amount = 12345.67m,
                Flag = true,
                WhenUtc = new DateTime(2026, 4, 10, 12, 30, 0, DateTimeKind.Utc),
                Count = 42,
            },
            null!,
            new()
            {
                Id = 2,
                Tag = null,
                Code = null,
                Amount = null,
                Flag = null,
                WhenUtc = null,
                Count = null,
            },
            new()
            {
                Id = 3,
                Tag = "gamma",
                Code = Utf8String.Empty,
                Amount = -0.05m,
                Flag = false,
                WhenUtc = new DateTime(2026, 4, 11, 8, 15, 30, DateTimeKind.Utc),
                Count = -7,
            },
        };

        foreach (var alg in new[] { AxonCompressionAlgorithm.None, AxonCompressionAlgorithm.GZip, AxonCompressionAlgorithm.Brotli, AxonCompression.DefaultAlgorithm })
        {
            var bytes = AxonBinarySerializer.SerializeBinary(items, SgNullableRichRow.AxonTypeInfo, alg);
            var restored = AxonBinarySerializer.DeserializeBinary(bytes, SgNullableRichRow.AxonTypeInfo);
            restored.Should().HaveCount(4);
            restored[1].Should().BeNull();
            restored[0].Should().BeEquivalentTo(items[0]);
            restored[2].Should().BeEquivalentTo(items[2]);
            restored[3].Should().BeEquivalentTo(items[3]);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(64)]
    [InlineData(4096)]
    [InlineData(65536)]
    public void Compression_GZipAndDefault_RoundTripAcrossPayloadSizes(int size)
    {
        var payload = new byte[size];
        var state = (uint)(99 + size);
        for (var i = 0; i < size; i++)
        {
            payload[i] = (i & 3) == 0 ? (byte)NextPseudoRandom(ref state) : (byte)('A' + (i % 26));
        }

        var gz = AxonCompression.Compress(payload, AxonCompressionAlgorithm.GZip);
        AxonCompression.Decompress(gz, AxonCompressionAlgorithm.GZip).Should().Equal(payload);

        var def = AxonCompression.Compress(payload, AxonCompression.DefaultAlgorithm);
        AxonCompression.Decompress(def, AxonCompression.DefaultAlgorithm).Should().Equal(payload);
    }

    [Fact]
    public void ValidateUtf16Strict_AcceptsValidSurrogatePairs_AndRejectsLoneSurrogates()
    {
        AxonSimdRowScanner.ValidateUtf16Strict("Hello AXON 🚀 Łódź".AsSpan());

        var loneHigh = new[] { 'A', '\uD800', 'B' };
        Action highAct = () => AxonSimdRowScanner.ValidateUtf16Strict(loneHigh);
        highAct.Should().Throw<AxonParseException>();

        var loneLow = new[] { 'A', '\uDC00', 'B' };
        Action lowAct = () => AxonSimdRowScanner.ValidateUtf16Strict(loneLow);
        lowAct.Should().Throw<AxonParseException>();
    }

    [Fact]
    public void BinaryV3_SourceGen_ForcesMultipleBufferGrows_RoundTripsWithoutHeapCorruption()
    {
        var longDesc = new string('x', 180);
        var rows = new List<SgUtf8ClassRow>(400);
        for (var i = 0; i < 400; i++)
        {
            rows.Add(new SgUtf8ClassRow
            {
                Id = 10_000_000 + i,
                Name = Utf8String.FromString($"repo-{i}-{longDesc}"),
                Department = Utf8String.FromString($"https://github.com/org-{i}/project-{i}/{longDesc}"),
                Salary = 50_000.25m + (i * 19.75m),
                Years = (i * 37) % 1000,
                Active = (i & 1) == 0,
            });
        }

        byte[] payload;
        using (var tinyBuf = new AxonUtf8Buffer(256))
        {
            AxonBinarySerializer.SerializeBinaryTo(rows, tinyBuf, SgUtf8ClassRow.AxonTypeInfo);
            payload = tinyBuf.ToByteArray();
        }

        ForceHeapIntegrityCheck();

        var decoded = AxonBinarySerializer.DeserializeBinary(payload, SgUtf8ClassRow.AxonTypeInfo);
        decoded.Should().HaveCount(rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            decoded[i].Id.Should().Be(rows[i].Id);
            decoded[i].Name.Should().Be(rows[i].Name);
            decoded[i].Department.Should().Be(rows[i].Department);
            decoded[i].Salary.Should().Be(rows[i].Salary);
            decoded[i].Years.Should().Be(rows[i].Years);
            decoded[i].Active.Should().Be(rows[i].Active);
        }
    }

    [Fact]
    public void BinaryV3_SourceGenNullableRich_ForcesMultipleBufferGrows_RoundTripsWithoutHeapCorruption()
    {
        var longDesc = new string('x', 180);
        var richRows = new List<SgNullableRichRow>(150);
        var baseUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 150; i++)
        {
            richRows.Add(new SgNullableRichRow
            {
                Id = i + 1,
                Tag = i % 5 == 0 ? null : $"tag-{i}-{longDesc}",
                Code = i % 4 == 0 ? null : Utf8String.FromString($"code-{i}-{longDesc}"),
                Amount = i % 3 == 0 ? null : 100.50m + i,
                Flag = i % 3 == 0 ? null : (i % 2 == 0),
                WhenUtc = i % 4 == 0 ? null : baseUtc.AddMinutes(i * 15),
                Count = i % 5 == 0 ? null : i * 11,
            });
        }

        byte[] richPayload;
        using (var tinyRichBuf = new AxonUtf8Buffer(256))
        {
            AxonBinarySerializer.SerializeBinaryTo(richRows, tinyRichBuf, SgNullableRichRow.AxonTypeInfo);
            richPayload = tinyRichBuf.ToByteArray();
        }

        ForceHeapIntegrityCheck();

        var decodedRich = AxonBinarySerializer.DeserializeBinary(richPayload, SgNullableRichRow.AxonTypeInfo);
        decodedRich.Should().HaveCount(richRows.Count);
        for (var i = 0; i < richRows.Count; i++)
        {
            decodedRich[i].Id.Should().Be(richRows[i].Id);
            decodedRich[i].Tag.Should().Be(richRows[i].Tag);
            decodedRich[i].Code.Should().Be(richRows[i].Code);
            decodedRich[i].Amount.Should().Be(richRows[i].Amount);
            decodedRich[i].Flag.Should().Be(richRows[i].Flag);
            decodedRich[i].WhenUtc.Should().Be(richRows[i].WhenUtc);
            decodedRich[i].Count.Should().Be(richRows[i].Count);
        }
    }

    [Fact]
    public void Utf8Buffer_WriteDecimalAtAndWriteUtf8StringAt_GrowPropagatesActiveBufferRef()
    {
        using var decBuf = new AxonUtf8Buffer(256);
        ref var raw = ref decBuf.GetBufferReference(out var pos, out var cap);
        var fillerLen = cap - 4;
        for (var i = 0; i < fillerLen; i++)
        {
            System.Runtime.CompilerServices.Unsafe.Add(ref raw, pos++) = (byte)'A';
        }

        raw = ref AxonUtf8Buffer.WriteDecimalAt(decBuf, ref raw, ref pos, ref cap, decimal.MaxValue);
        System.Runtime.CompilerServices.Unsafe.Add(ref raw, pos++) = (byte)'!';
        decBuf.SetPosition(pos);

        ForceHeapIntegrityCheck();
        var decResult = System.Text.Encoding.UTF8.GetString(decBuf.WrittenSpan);
        decResult.Should().Be(new string('A', fillerLen) + decimal.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture) + "!");

        using var strBuf = new AxonUtf8Buffer(256);
        ref var sraw = ref strBuf.GetBufferReference(out var spos, out var scap);
        var sFillerLen = scap - 4;
        for (var i = 0; i < sFillerLen; i++)
        {
            System.Runtime.CompilerServices.Unsafe.Add(ref sraw, spos++) = (byte)'B';
        }

        var tricky = Utf8String.FromString(" lead|\"quote\"\\tail ");
        sraw = ref AxonUtf8Buffer.WriteUtf8StringAt(strBuf, ref sraw, ref spos, ref scap, tricky, (byte)'|', isFirstField: false, isOnlyField: false);
        System.Runtime.CompilerServices.Unsafe.Add(ref sraw, spos++) = (byte)'#';
        strBuf.SetPosition(spos);

        ForceHeapIntegrityCheck();
        var strResult = System.Text.Encoding.UTF8.GetString(strBuf.WrittenSpan);
        strResult.Should().StartWith(new string('B', sFillerLen) + "\"");
        strResult.Should().EndWith("#");
    }

    private static void ForceHeapIntegrityCheck()
    {
#pragma warning disable S1215
        GC.Collect(2, GCCollectionMode.Forced, blocking: true);
#pragma warning restore S1215
    }

    private static uint NextPseudoRandom(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    private static SgUtf8StructRow[] BuildStructRows(int count)
    {
        var rows = new SgUtf8StructRow[count];
        for (var i = 0; i < count; i++)
        {
            rows[i] = new SgUtf8StructRow
            {
                Id = i + 1,
                Name = Utf8String.FromString($"Employee {i + 1}"),
                Department = Utf8String.FromString(i % 2 == 0 ? "Engineering" : "Operations"),
                Salary = 50000.00m + (i * 137.25m),
                Years = (i % 25) + 1,
                Active = (i % 7) != 0,
            };
        }

        return rows;
    }

    private static List<SgUtf8ClassRow> BuildClassRows(int count)
    {
        var rows = new List<SgUtf8ClassRow>(count);
        for (var i = 0; i < count; i++)
        {
            rows.Add(new SgUtf8ClassRow
            {
                Id = i + 1,
                Name = Utf8String.FromString($"Employee {i + 1}"),
                Department = Utf8String.FromString(i % 2 == 0 ? "Engineering" : "Operations"),
                Salary = 50000.00m + (i * 137.25m),
                Years = (i % 25) + 1,
                Active = (i % 7) != 0,
            });
        }

        return rows;
    }

    private static void AssertStructRowsEqual(ReadOnlySpan<SgUtf8StructRow> expected, ReadOnlySpan<SgUtf8StructRow> actual)
    {
        actual.Length.Should().Be(expected.Length);
        for (var i = 0; i < expected.Length; i++)
        {
            actual[i].Id.Should().Be(expected[i].Id);
            actual[i].Name.Should().Be(expected[i].Name);
            actual[i].Department.Should().Be(expected[i].Department);
            actual[i].Salary.Should().Be(expected[i].Salary);
            actual[i].Years.Should().Be(expected[i].Years);
            actual[i].Active.Should().Be(expected[i].Active);
        }
    }

    [AxonSerializable]
    public partial struct SgUtf8StructRow
    {
        public int Id { get; set; }

        public Utf8String Name { get; set; }

        public Utf8String Department { get; set; }

        public decimal Salary { get; set; }

        public int Years { get; set; }

        public bool Active { get; set; }
    }

    [AxonSerializable]
    public sealed partial class SgUtf8ClassRow
    {
        public int Id { get; set; }

        public Utf8String Name { get; set; }

        public Utf8String Department { get; set; }

        public decimal Salary { get; set; }

        public int Years { get; set; }

        public bool Active { get; set; }
    }

    public sealed class PlainReflRow
    {
        public int Id { get; set; }

        public Utf8String Name { get; set; }

        public Utf8String Department { get; set; }

        public decimal Salary { get; set; }

        public int Years { get; set; }

        public bool Active { get; set; }
    }

    [AxonSerializable]
    public sealed partial class SgNullableRichRow
    {
        public int Id { get; set; }

        public string? Tag { get; set; }

        public Utf8String? Code { get; set; }

        public decimal? Amount { get; set; }

        public bool? Flag { get; set; }

        public DateTime? WhenUtc { get; set; }

        public int? Count { get; set; }
    }
}
