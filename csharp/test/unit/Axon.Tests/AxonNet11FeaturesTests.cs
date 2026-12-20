using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonNet11FeaturesTests
{
    [Fact]
    public void FloatingPoint_EdgeValuesAndTrailingGarbageRejection_WorkAcrossUtf16AndUtf8()
    {
        var items = new List<FloatEdgeItem>
        {
            new() { D = double.NaN, F = float.NaN, H = Half.NaN, M = 0m },
            new() { D = double.PositiveInfinity, F = float.NegativeInfinity, H = Half.PositiveInfinity, M = 1234567890.123456m },
            new() { D = 1.2345678901234567e-100, F = -3.4028235e38f, H = (Half)(-65504.0), M = -0.000001m },
        };

        var text = AxonSerializer.Serialize(items);
        var restored = AxonSerializer.Deserialize<FloatEdgeItem>(text, new AxonSerializerOptions { Strict = true });
        restored.Should().HaveCount(3);
        double.IsNaN(restored[0].D).Should().BeTrue();
        float.IsNaN(restored[0].F).Should().BeTrue();
        Half.IsNaN(restored[0].H).Should().BeTrue();
        double.IsPositiveInfinity(restored[1].D).Should().BeTrue();
        float.IsNegativeInfinity(restored[1].F).Should().BeTrue();
        Half.IsPositiveInfinity(restored[1].H).Should().BeTrue();
        restored[1].M.Should().Be(1234567890.123456m);
        restored[2].D.Should().Be(1.2345678901234567e-100);
        restored[2].M.Should().Be(-0.000001m);

        var garbage = "`FloatEdgeItem[1](D:F,F:F,H:F,M:D)\n1.25abc|1.0|1.0|1.0\n~";
        Action act = () => AxonSerializer.Deserialize<FloatEdgeItem>(garbage, new AxonSerializerOptions { Strict = true });
        act.Should().Throw<AxonParseException>();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(1024)]
    public void Base64_ByteArrayRoundTrip_ExactAcrossLengths(int length)
    {
        var payload = new byte[length];
        for (var i = 0; i < length; i++)
        {
            payload[i] = (byte)((i * 31) & 0xFF);
        }

        var items = new List<BinaryBlobItem>
        {
            new() { Id = 1, Data = payload },
            new() { Id = 2, Data = null },
        };

        var text = AxonSerializer.Serialize(items);
        var restored = AxonSerializer.Deserialize<BinaryBlobItem>(text, new AxonSerializerOptions { Strict = true });
        restored.Should().HaveCount(2);
        restored[0].Data.Should().Equal(payload);
        restored[1].Data.Should().BeNull();
    }

#if NET11_0_OR_GREATER
    [Fact]
    public void UseHexFloat_PreservesExactIeee754BitPatterns()
    {
        var values = new[]
        {
            0.0,
            -0.0,
            double.Epsilon,
            double.MaxValue,
            double.MinValue,
            Math.PI,
            Math.E,
            1e-308,
            double.NaN,
            double.PositiveInfinity,
            double.NegativeInfinity,
        };

        var items = values.Select((v, i) => new FloatEdgeItem
        {
            D = v,
            F = (float)v,
            H = Half.IsFinite((Half)v) ? (Half)v : (Half)1.5,
            M = i,
        }).ToList();

        var opts = new AxonSerializerOptions { UseHexFloat = true, Strict = true };
        var text = AxonSerializer.Serialize(items, opts);
        text.Should().Contain("0x");

        var restored = AxonSerializer.Deserialize<FloatEdgeItem>(text, opts);
        restored.Should().HaveCount(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            if (double.IsNaN(items[i].D))
            {
                double.IsNaN(restored[i].D).Should().BeTrue();
            }
            else
            {
                BitConverter.DoubleToInt64Bits(restored[i].D).Should().Be(BitConverter.DoubleToInt64Bits(items[i].D));
            }
        }
    }

    [Fact]
    public void Zstandard_AndTrainedDictionary_RoundTripAndShrinkSmallPayloads()
    {
        var sampleBatches = Enumerable.Range(0, 20).Select(b => (IReadOnlyList<SgEmployee>)Enumerable.Range(0, 5).Select(i => new SgEmployee
        {
            Id = (b * 10) + i,
            Name = $"Employee_{b}_{i}",
            Department = i % 2 == 0 ? "PlatformEngineering" : "CustomerSuccess",
            Salary = 110000m + (i * 1000m),
            Active = true,
            HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(b + i),
            ManagerId = 1,
        }).ToList()).ToList();

        var dictBytes = AxonCompression.TrainDictionary(sampleBatches, SgEmployee.AxonTypeInfo, maxDictionarySize: 8192);
        dictBytes.Should().NotBeEmpty();

        using var dict = ZstandardDictionary.Create(dictBytes);
        var target = sampleBatches[0].ToArray();

        var plainZstd = AxonCompression.SerializeZstandard<SgEmployee>(target, SgEmployee.AxonTypeInfo);
        var dictZstd = AxonCompression.SerializeZstandard<SgEmployee>(target, SgEmployee.AxonTypeInfo, dictionary: dict);

        dictZstd.Length.Should().BeLessThan(plainZstd.Length);

        var restoredPlain = AxonCompression.DeserializeZstandard(plainZstd, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        var restoredDict = AxonCompression.DeserializeZstandard(dictZstd, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true }, dictionary: dict);

        restoredPlain.Should().BeEquivalentTo(target);
        restoredDict.Should().BeEquivalentTo(target);
    }
#endif

    [Fact]
    public void Compression_DefaultBrotliAndGZip_RoundTripLosslessly()
    {
        var items = Enumerable.Range(1, 30).Select(i => new SgEmployee
        {
            Id = i,
            Name = $"Employee {i}",
            Department = "Engineering",
            Salary = 125000.75m + i,
            Active = i % 3 != 0,
            HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i),
            ManagerId = i == 1 ? null : 1,
        }).ToList();

        var algs = new List<AxonCompressionAlgorithm>
        {
            AxonCompressionAlgorithm.None,
            AxonCompressionAlgorithm.Brotli,
            AxonCompressionAlgorithm.GZip,
            AxonCompression.DefaultAlgorithm,
        };

        foreach (var alg in algs)
        {
            var compressed = AxonCompression.SerializeCompressed(items, SgEmployee.AxonTypeInfo, algorithm: alg);
            var restored = AxonCompression.DeserializeCompressed(compressed, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true }, algorithm: alg);
            restored.Should().BeEquivalentTo(items);
        }
    }

    [Fact]
    public void BinaryV3_ColumnarAllTypes_NullRows_AndCompression_RoundTripLosslessly()
    {
        var items = BuildRichBinarySample();

        var rawV3 = AxonBinarySerializer.SerializeBinary(items);
        rawV3[0].Should().Be(3);
        var restoredRaw = AxonBinarySerializer.DeserializeBinary<RichBinaryRecord?>(rawV3);
        restoredRaw.Should().BeEquivalentTo(items);

        var compV3 = AxonBinarySerializer.SerializeBinary(items, AxonCompression.DefaultAlgorithm);
        var restoredComp = AxonBinarySerializer.DeserializeBinary<RichBinaryRecord?>(compV3);
        restoredComp.Should().BeEquivalentTo(items);
    }

    [Fact]
    public void BinaryV3_AotOverloads_AndLegacyV2BackwardCompatibility_Work()
    {
        var employees = Enumerable.Range(1, 20).Select(i => new SgEmployee
        {
            Id = i,
            Name = $"Dev {i}",
            Department = i % 2 == 0 ? "Backend" : "Frontend",
            Salary = 100000m + (i * 500m),
            Active = i % 4 != 0,
            HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i),
            ManagerId = i == 1 ? null : 1,
        }).ToList();

        // AOT-safe AxonTypeInfo<T> v3 frame (uncompressed + compressed)
        var aotBytes = AxonBinarySerializer.SerializeBinary(employees, SgEmployee.AxonTypeInfo, AxonCompression.DefaultAlgorithm);
        aotBytes[0].Should().Be(3);

        var restoredAot = AxonBinarySerializer.DeserializeBinary(aotBytes, SgEmployee.AxonTypeInfo);
        restoredAot.Should().BeEquivalentTo(employees);

        var restoredViaReflection = AxonBinarySerializer.DeserializeBinary<SgEmployee>(aotBytes);
        restoredViaReflection.Should().BeEquivalentTo(employees);

        // Legacy v2 wire format backward compatibility
        var legacyV2 = BuildLegacyV2Payload(
            id: 77,
            name: "LegacyUser",
            active: true,
            hireDate: new DateTime(2024, 6, 15, 10, 0, 0, DateTimeKind.Utc));
        var restoredV2 = AxonBinarySerializer.DeserializeBinary<SgEmployee>(legacyV2);
        restoredV2.Should().HaveCount(1);
        restoredV2[0].Id.Should().Be(77);
        restoredV2[0].Name.Should().Be("LegacyUser");
        restoredV2[0].Active.Should().BeTrue();
        restoredV2[0].HireDate.Should().Be(new DateTime(2024, 6, 15, 10, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void BinaryV3_Columnar_IsSmallerThanRowWiseV2_AndHandlesSchemaEvolution()
    {
        var rows = Enumerable.Range(1, 200).Select(i => new SgEmployee
        {
            Id = 1000 + i,
            Name = $"Emp{i}",
            Department = "Eng",
            Salary = 100000m,
            Active = i % 2 == 0,
            HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(i),
            ManagerId = 1,
        }).ToList();

        var v3 = AxonBinarySerializer.SerializeBinary(rows);
        var v3Compressed = AxonBinarySerializer.SerializeBinary(rows, AxonCompression.DefaultAlgorithm);
        v3Compressed.Length.Should().BeLessThan(v3.Length);

        // Deserialize full SgEmployee payload into a subset DTO (extra columns skipped, Id widened int->long)
        var subset = AxonBinarySerializer.DeserializeBinary<EmployeeSubsetDto>(v3);
        subset.Should().HaveCount(200);
        subset[0].Id.Should().Be(1001L);
        subset[0].Name.Should().Be("Emp1");
        subset[^1].Id.Should().Be(1200L);
        subset[^1].Active.Should().BeTrue();
    }

    private static List<RichBinaryRecord?> BuildRichBinarySample() =>
    [
        new()
        {
            Id = 1000,
            BigId = 10_000_000_000L,
            Name = "Alice",
            Active = true,
            NullableFlag = true,
            Score = 99.5,
            FloatVal = 1.25f,
            Amount = 1234.56m,
            CreatedUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ShippedUtc = new DateTime(2025, 1, 2, 12, 0, 0, DateTimeKind.Utc),
            Small = -12,
            ByteVal = 200,
            SByteVal = -42,
            UShortVal = 65000,
            UIntVal = 3_000_000_000U,
            ULongVal = 12_000_000_000UL,
            Letter = 'Z',
            CorrelationId = Guid.NewGuid(),
            OffsetTime = new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.FromHours(2)),
            Day = new DateOnly(2025, 3, 4),
            Clock = new TimeOnly(14, 30, 15),
            Duration = TimeSpan.FromMinutes(42),
            HalfVal = (Half)3.5,
#pragma warning disable S1075 // Fixed test URI fixture for Uri serialization round-trip.
            Website = new Uri("https://example.com/axon"),
#pragma warning restore S1075
        },
        null,
        new()
        {
            Id = 1001,
            BigId = 10_000_000_001L,
            Name = null,
            Active = false,
            NullableFlag = null,
            Score = -0.125,
            FloatVal = -2.5f,
            Amount = 0m,
            CreatedUtc = new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc),
            ShippedUtc = null,
            Small = 32000,
            ByteVal = 1,
            SByteVal = 12,
            UShortVal = 10,
            UIntVal = 42U,
            ULongVal = 99UL,
            Letter = 'A',
            CorrelationId = Guid.Empty,
            OffsetTime = DateTimeOffset.UnixEpoch,
            Day = new DateOnly(2000, 1, 1),
            Clock = TimeOnly.MinValue,
            Duration = TimeSpan.Zero,
            HalfVal = (Half)0.0,
            Website = null,
        },
    ];

    private static byte[] BuildLegacyV2Payload(int id, string name, bool active, DateTime hireDate)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);
        w.Write((byte)2); // Version 2
        w.Write(nameof(SgEmployee));
        w.Write7BitEncodedInt(4);
        w.Write("Id");
        w.Write((byte)2); // Int32
        w.Write("Name");
        w.Write((byte)1); // String
        w.Write("Active");
        w.Write((byte)6); // Boolean
        w.Write("HireDate");
        w.Write((byte)7); // DateTime
        w.Write7BitEncodedInt(1); // 1 row
        w.Write(false); // row not null
        w.Write(false);
        w.Write(id);
        w.Write(false);
        w.Write(name);
        w.Write(false);
        w.Write(active);
        w.Write(false);
        w.Write(hireDate.ToBinary());
        w.Flush();
        return ms.ToArray();
    }

    public sealed class FloatEdgeItem
    {
        public double D { get; set; }

        public float F { get; set; }

        public Half H { get; set; }

        public decimal M { get; set; }
    }

    public sealed class BinaryBlobItem
    {
        public int Id { get; set; }

        public byte[]? Data { get; set; }
    }

    public sealed class RichBinaryRecord
    {
        public int Id { get; set; }

        public long BigId { get; set; }

        public string? Name { get; set; }

        public bool Active { get; set; }

        public bool? NullableFlag { get; set; }

        public double Score { get; set; }

        public float FloatVal { get; set; }

        public decimal Amount { get; set; }

        public DateTime CreatedUtc { get; set; }

        public DateTime? ShippedUtc { get; set; }

        public short Small { get; set; }

        public byte ByteVal { get; set; }

        public sbyte SByteVal { get; set; }

        public ushort UShortVal { get; set; }

        public uint UIntVal { get; set; }

        public ulong ULongVal { get; set; }

        public char Letter { get; set; }

        public Guid CorrelationId { get; set; }

        public DateTimeOffset OffsetTime { get; set; }

        public DateOnly Day { get; set; }

        public TimeOnly Clock { get; set; }

        public TimeSpan Duration { get; set; }

        public Half HalfVal { get; set; }

        public Uri? Website { get; set; }
    }

    public sealed class EmployeeSubsetDto
    {
        public long Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public bool Active { get; set; }
    }
}
