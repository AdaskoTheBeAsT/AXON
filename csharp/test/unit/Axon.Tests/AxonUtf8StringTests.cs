using System.Buffers;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public partial class AxonUtf8StringTests
{
    [Fact]
    public void Utf8String_ValueSemantics_EqualityOrderingAndJsonRoundTrip()
    {
        var empty = Utf8String.Empty;
        empty.IsEmpty.Should().BeTrue();
        empty.ByteLength.Should().Be(0);
        empty.ToString().Should().BeEmpty();

        var a = Utf8String.FromString("Alice");
        var b = Utf8String.FromUtf8("Alice"u8);
        var c = Utf8String.FromString("Bob");

        a.Equals(b).Should().BeTrue();
        (a == b).Should().BeTrue();
        (a != c).Should().BeTrue();
        a.Equals("Alice"u8).Should().BeTrue();
        a.GetHashCode().Should().Be(b.GetHashCode());
        (a < c).Should().BeTrue();
        (c > a).Should().BeTrue();
        (a <= b).Should().BeTrue();
        (a >= b).Should().BeTrue();
        ((string)a).Should().Be("Alice");
        ((Utf8String)"Alice").Should().Be(a);
        Utf8String.FromNullableString(null).Should().BeNull();
        Utf8String.FromNullableString("Hi").Should().Be(Utf8String.FromString("Hi"));

        var dict = new Dictionary<Utf8String, int>(Utf8String.Ordinal)
        {
            [a] = 1,
            [c] = 2,
        };
        var lookup = dict.GetAlternateLookup<ReadOnlySpan<byte>>();
        lookup["Alice"u8].Should().Be(1);
        lookup["Bob"u8].Should().Be(2);
        lookup.TryGetValue("Missing"u8, out _).Should().BeFalse();

        var json = JsonSerializer.Serialize(a);
        json.Should().Be("\"Alice\"");
        JsonSerializer.Deserialize<Utf8String>(json).Should().Be(a);
    }

    [Fact]
    public void SourceGenUtf8String_ZeroCopySlicesSourceBuffer_AndToOwnedDetaches()
    {
        var items = new List<SgUtf8Employee>
        {
            new()
            {
                Id = 1,
                Name = Utf8String.FromString("Alice Smith"),
                Department = Utf8String.FromString("Engineering"),
                Nickname = Utf8String.FromString("Ally"),
                Salary = 123456.78m,
                Active = true,
            },
            new()
            {
                Id = 2,
                Name = Utf8String.FromString("Bob Jones"),
                Department = Utf8String.FromString("Finance"),
                Nickname = null,
                Salary = 98765.43m,
                Active = false,
            },
        };

        var payload = AxonSerializer.SerializeToUtf8Bytes(items, SgUtf8Employee.AxonTypeInfo);
        var restored = AxonSerializer.Deserialize(payload, SgUtf8Employee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });

        restored.Should().HaveCount(2);
        restored[0].Id.Should().Be(1);
        restored[0].Name.Equals("Alice Smith"u8).Should().BeTrue();
        restored[0].Department.Equals("Engineering"u8).Should().BeTrue();
        restored[0].Nickname.Should().Be(Utf8String.FromString("Ally"));
        restored[0].Salary.Should().Be(123456.78m);
        restored[0].Active.Should().BeTrue();

        restored[1].Id.Should().Be(2);
        restored[1].Name.Equals("Bob Jones"u8).Should().BeTrue();
        restored[1].Nickname.Should().BeNull();
        restored[1].Salary.Should().Be(98765.43m);
        restored[1].Active.Should().BeFalse();

        var ownedCopy = restored[0].Name.ToOwned();

        // Mutate the backing payload in place to prove zero-copy aliasing on unescaped fields.
        var idx = payload.AsSpan().IndexOf("Alice Smith"u8);
        idx.Should().BeGreaterThan(0);
        payload[idx] = (byte)'Z';

        restored[0].Name.Equals("Zlice Smith"u8).Should().BeTrue();
        ownedCopy.Equals("Alice Smith"u8).Should().BeTrue();
    }

    [Fact]
    public void Utf8String_EscapingNullsMultibyteAndDelimiters_RoundTripSourceGen()
    {
        var items = CreateEdgeCaseEmployees();

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items, SgUtf8Employee.AxonTypeInfo);
        AxonSerializer.Deserialize(utf8, SgUtf8Employee.AxonTypeInfo, new AxonSerializerOptions { Strict = true })
            .Should().BeEquivalentTo(items);

        var mid = utf8.Length / 2;
        var firstSeg = new ByteMemorySegment(utf8.AsMemory(0, mid));
        var lastSeg = firstSeg.Append(utf8.AsMemory(mid));
        var seq = new ReadOnlySequence<byte>(firstSeg, 0, lastSeg, lastSeg.Memory.Length);
        AxonSerializer.Deserialize(seq, SgUtf8Employee.AxonTypeInfo, new AxonSerializerOptions { Strict = true })
            .Should().BeEquivalentTo(items);

        var text = AxonSerializer.Serialize(items, SgUtf8Employee.AxonTypeInfo);
        AxonSerializer.Deserialize(text, SgUtf8Employee.AxonTypeInfo, new AxonSerializerOptions { Strict = true })
            .Should().BeEquivalentTo(items);

        var commaOpts = new AxonSerializerOptions { Delimiter = AxonDelimiter.Comma, Strict = true };
        var commaUtf8 = AxonSerializer.SerializeToUtf8Bytes(items, SgUtf8Employee.AxonTypeInfo, commaOpts);
        AxonSerializer.Deserialize(commaUtf8, SgUtf8Employee.AxonTypeInfo, commaOpts).Should().BeEquivalentTo(items);
    }

    [Fact]
    public void Utf8String_EscapingNullsMultibyte_RoundTripReflection()
    {
        var reflItems = CreateEdgeCaseEmployees().Select(x => new ReflUtf8Employee
        {
            Id = x.Id,
            Name = x.Name,
            Department = x.Department,
            Nickname = x.Nickname,
            Salary = x.Salary,
            Active = x.Active,
        }).ToList();

        var reflUtf8 = AxonSerializer.SerializeToUtf8Bytes(reflItems);
        AxonSerializer.Deserialize<ReflUtf8Employee>(reflUtf8, new AxonSerializerOptions { Strict = true })
            .Should().BeEquivalentTo(reflItems);

        var reflText = AxonSerializer.Serialize(reflItems);
        AxonSerializer.Deserialize<ReflUtf8Employee>(reflText, new AxonSerializerOptions { Strict = true })
            .Should().BeEquivalentTo(reflItems);
    }

    [Fact]
    public void Utf8String_V2CompactLlm_RoundTripsWithDictionaryCompression()
    {
        var items = new List<SgUtf8Employee>();
        for (var i = 0; i < 40; i++)
        {
            items.Add(new SgUtf8Employee
            {
                Id = i + 1,
                Name = Utf8String.FromString(i % 2 == 0 ? "Alice Smith" : "Bob Jones"),
                Department = Utf8String.FromString("Engineering Department"),
                Nickname = i % 3 == 0 ? null : Utf8String.FromString("Team Lead"),
                Salary = 100000m + i,
                Active = i % 2 == 0,
            });
        }

        var v2Bytes = AxonSerializer.SerializeToUtf8Bytes(items, SgUtf8Employee.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var restored = AxonSerializer.Deserialize(v2Bytes, SgUtf8Employee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(items);
    }

    [Fact]
    public void Utf8String_BinaryV3Columnar_ZeroCopyAndCompressed_RoundTripExact()
    {
        var items = new List<SgUtf8Employee>
        {
            new() { Id = 1, Name = Utf8String.FromString("Alice"), Department = Utf8String.FromString("Engineering"), Nickname = Utf8String.FromString("A1"), Salary = 150000.25m, Active = true },
            new() { Id = 2, Name = Utf8String.FromString("Łódź 🚀"), Department = Utf8String.FromString("Engineering"), Nickname = null, Salary = 89000.00m, Active = false },
            new() { Id = 3, Name = Utf8String.Empty, Department = Utf8String.FromString("Finance"), Nickname = Utf8String.Empty, Salary = 112000.50m, Active = true },
        };

        var bin = AxonBinarySerializer.SerializeBinary(items);
        var restored = AxonBinarySerializer.DeserializeBinary<SgUtf8Employee>(bin);
        restored.Should().BeEquivalentTo(items);

        // Verify zero-copy slicing on uncompressed Binary v3 buffer.
        var ownedName = restored[0].Name.ToOwned();
        var idx = bin.AsSpan().IndexOf("Alice"u8);
        idx.Should().BeGreaterThan(0);
        bin[idx] = (byte)'X';
        restored[0].Name.Equals("Xlice"u8).Should().BeTrue();
        ownedName.Equals("Alice"u8).Should().BeTrue();

        var algorithms = new List<AxonCompressionAlgorithm>
        {
            AxonCompressionAlgorithm.GZip,
            AxonCompressionAlgorithm.Brotli,
        };
#if NET11_0_OR_GREATER
        algorithms.Add(AxonCompressionAlgorithm.Zstandard);
#endif
        foreach (var alg in algorithms)
        {
            var compressed = AxonBinarySerializer.SerializeBinary(items, alg);
            var decompressed = AxonBinarySerializer.DeserializeBinary<SgUtf8Employee>(compressed);
            decompressed.Should().BeEquivalentTo(items);
        }
    }

    [Fact]
    public void Utf8String_PositionalRecordAndReorderedColumns_WorkCorrectly()
    {
        var records = new List<SgUtf8Product>
        {
            new(10, Utf8String.FromString("SKU-10"), Utf8String.FromString("Widget"), 19.99m),
            new(20, Utf8String.FromString("SKU-20"), null, 49.50m),
        };

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(records, SgUtf8Product.AxonTypeInfo);
        AxonSerializer.Deserialize(utf8, SgUtf8Product.AxonTypeInfo, new AxonSerializerOptions { Strict = true }).Should().BeEquivalentTo(records);

        var reordered = Encoding.UTF8.GetBytes("`SgUtf8Product[1](Price:D,Note:S?,Sku:S,Id:I)\n77.25|Special|SKU-99|99\n~");
        var mapped = AxonSerializer.Deserialize(reordered, SgUtf8Product.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        mapped.Should().ContainSingle();
        mapped[0].Should().Be(new SgUtf8Product(99, Utf8String.FromString("SKU-99"), Utf8String.FromString("Special"), 77.25m));
    }

    [Fact]
    public void WireCompatibility_StringAndUtf8StringModels_AreInterchangeable()
    {
        var strModels = new List<StringCompatRow>
        {
            new() { Id = 1, Name = "Alice", Department = "Engineering", Nickname = "Al", Salary = 125000.50m, Active = true },
            new() { Id = 2, Name = "Bob", Department = "Sales", Nickname = null, Salary = 90000.00m, Active = false },
        };

        var strUtf8 = AxonSerializer.SerializeToUtf8Bytes(strModels);
        var asUtf8Model = AxonSerializer.Deserialize(strUtf8, SgUtf8Employee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        asUtf8Model.Should().HaveCount(2);
        asUtf8Model[0].Name.ToString().Should().Be("Alice");
        asUtf8Model[1].Nickname.Should().BeNull();

        var backToBytes = AxonSerializer.SerializeToUtf8Bytes(asUtf8Model, SgUtf8Employee.AxonTypeInfo);
        var backToStrModel = AxonSerializer.Deserialize<StringCompatRow>(backToBytes, new AxonSerializerOptions { Strict = true });
        backToStrModel.Should().BeEquivalentTo(strModels);

        var strBin = AxonBinarySerializer.SerializeBinary(strModels);
        var utf8FromBin = AxonBinarySerializer.DeserializeBinary<SgUtf8Employee>(strBin);
        utf8FromBin[0].Name.ToString().Should().Be("Alice");
        utf8FromBin[1].Nickname.Should().BeNull();

        var utf8Bin = AxonBinarySerializer.SerializeBinary(utf8FromBin);
        var strFromBin = AxonBinarySerializer.DeserializeBinary<StringCompatRow>(utf8Bin);
        strFromBin.Should().BeEquivalentTo(strModels);
    }

    private static List<SgUtf8Employee> CreateEdgeCaseEmployees() =>
    [
        new()
        {
            Id = 1,
            Name = Utf8String.FromString("Pipe|Comma,Tab\tSlash\\Quote\"New\nLine\rEnd"),
            Department = Utf8String.FromString("_"),
            Nickname = Utf8String.FromString("~tilde leading"),
            Salary = 0.05m,
            Active = true,
        },
        new()
        {
            Id = 2,
            Name = Utf8String.FromString("  leading and trailing  "),
            Department = Utf8String.FromString("Łódź 🚀 東京 Zażółć"),
            Nickname = Utf8String.Empty,
            Salary = -42.50m,
            Active = false,
        },
        new()
        {
            Id = 3,
            Name = Utf8String.Empty,
            Department = Utf8String.FromString("Support"),
            Nickname = null,
            Salary = 1000000.00m,
            Active = true,
        },
    ];

    [AxonSerializable]
    public sealed partial class SgUtf8Employee
    {
        public int Id { get; set; }

        public Utf8String Name { get; set; }

        public Utf8String Department { get; set; }

        public Utf8String? Nickname { get; set; }

        public decimal Salary { get; set; }

        public bool Active { get; set; }
    }

    [AxonSerializable]
    public sealed partial record SgUtf8Product(int Id, Utf8String Sku, Utf8String? Note, decimal Price);

    public sealed class ReflUtf8Employee
    {
        public int Id { get; set; }

        public Utf8String Name { get; set; }

        public Utf8String Department { get; set; }

        public Utf8String? Nickname { get; set; }

        public decimal Salary { get; set; }

        public bool Active { get; set; }
    }

    public sealed class StringCompatRow
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public string Department { get; set; } = string.Empty;

        public string? Nickname { get; set; }

        public decimal Salary { get; set; }

        public bool Active { get; set; }
    }

    private sealed class ByteMemorySegment : ReadOnlySequenceSegment<byte>
    {
        public ByteMemorySegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public ByteMemorySegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteMemorySegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length,
            };
            Next = next;
            return next;
        }
    }
}
