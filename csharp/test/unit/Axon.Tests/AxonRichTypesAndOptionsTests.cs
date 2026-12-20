using System.Buffers;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonRichTypesAndOptionsTests
{
    public enum SampleStatus
    {
        Pending = 0,
        Active = 1,
        Archived = 2,
    }

    [Fact]
    public void AllSupportedScalarTypes_RoundTripAccurately()
    {
        var items = new List<AllScalarsModel>
        {
            new()
            {
                Str = "Hello, world|tab\tquote\"slash\\",
                I32 = -123456,
                I64 = 9_000_000_000_000L,
                I16 = -32000,
                U8 = 250,
                I8 = -120,
                U32 = 4_000_000_000u,
                U64 = 18_000_000_000_000_000_000UL,
                U16 = 65000,
                Dec = 12345678901234567890.12345678m,
                Dbl = 19.99,
                Flt = 3.5f,
                Hlf = (Half)1.5f,
                Flag = true,
                Dt = new DateTime(2025, 11, 20, 15, 42, 18, 125, DateTimeKind.Utc),
                Dto = new DateTimeOffset(2025, 11, 20, 15, 42, 18, TimeSpan.FromHours(2)),
                Date = new DateOnly(2025, 11, 20),
                Time = new TimeOnly(15, 42, 18, 500),
                Span = new TimeSpan(1, 2, 3, 4, 500),
                Id = Guid.Parse("12345678-90ab-cdef-1234-567890abcdef"),
                Ch = 'Z',
#pragma warning disable S1075 // Fixed test URI fixture for Uri serialization round-trip.
                Link = new Uri("https://example.com/path?a=1&b=2"),
#pragma warning restore S1075
                Status = SampleStatus.Active,
                OptStatus = SampleStatus.Archived,
            },
        };

        var axon = AxonSerializer.Serialize(items);
        axon.Should().Contain("|19.99|");

        var restored = AxonSerializer.Deserialize<AllScalarsModel>(axon, strict: true);
        restored.Should().ContainSingle();
        restored[0].Should().BeEquivalentTo(items[0]);
        restored[0].Hlf.Should().Be(items[0].Hlf);
        restored[0].Dto.Should().Be(items[0].Dto);
        restored[0].Link.Should().Be(items[0].Link);
    }

    [Fact]
    public void PositionalRecordAndInitOnlyTypes_RoundTripWithoutDefaultConstructor()
    {
        var records = new List<ImmutableRecord>
        {
            new(1, "Alpha", 12.50m, true),
            new(2, "Beta", 99.95m, false),
        };

        var axon = AxonSerializer.Serialize(records);
        var restored = AxonSerializer.Deserialize<ImmutableRecord>(axon, strict: true);
        restored.Should().BeEquivalentTo(records);

        var initItems = new List<InitOnlyClass>
        {
            new() { Id = 10, Label = "InitA" },
            new() { Id = 20, Label = "InitB" },
        };
        var initAxon = AxonSerializer.Serialize(initItems);
        var restoredInit = AxonSerializer.Deserialize<InitOnlyClass>(initAxon, strict: true);
        restoredInit.Should().BeEquivalentTo(initItems);
    }

    [Fact]
    public void DelimitersAndNamingPoliciesAndAttributes_WorkCorrectly()
    {
        var items = new List<AttributedModel>
        {
            new() { FirstName = "Ada", Secret = "hidden", Rank = 1, LastName = "Lovelace" },
            new() { FirstName = "Alan,Jr", Secret = "secret2", Rank = 2, LastName = "Turing\tTab" },
        };

        var commaOptions = new AxonSerializerOptions
        {
            Delimiter = AxonDelimiter.Comma,
            PropertyNamingPolicy = AxonNamingPolicy.SnakeCase,
            Strict = true,
        };

        var commaAxon = AxonSerializer.Serialize(items, commaOptions);
        commaAxon.Should().StartWith("`AttributedModel[2,](rank:I,first:S?,last_name:S?)");
        commaAxon.Should().NotContain("hidden");

        var fromComma = AxonSerializer.Deserialize<AttributedModel>(commaAxon, commaOptions);
        fromComma.Should().HaveCount(2);
        fromComma[0].Rank.Should().Be(1);
        fromComma[0].FirstName.Should().Be("Ada");
        fromComma[0].LastName.Should().Be("Lovelace");
        fromComma[0].Secret.Should().Be("default-secret");
        fromComma[1].FirstName.Should().Be("Alan,Jr");
        fromComma[1].LastName.Should().Be("Turing\tTab");

        var tabOptions = new AxonSerializerOptions
        {
            Delimiter = AxonDelimiter.Tab,
            PropertyNamingPolicy = AxonNamingPolicy.CamelCase,
            Strict = true,
        };
        var tabAxon = AxonSerializer.Serialize(items, tabOptions);
        tabAxon.Should().StartWith("`AttributedModel[2\t](rank:I,first:S?,lastName:S?)");

        var fromTab = AxonSerializer.Deserialize<AttributedModel>(tabAxon, tabOptions);
        fromTab[1].FirstName.Should().Be("Alan,Jr");
        fromTab[1].LastName.Should().Be("Turing\tTab");
    }

    [Fact]
    public void Utf8SpanBufferWriterAndSyncStreamApis_RoundTripCorrectly()
    {
        var items = new[]
        {
            new ImmutableRecord(1, "Stream1", 10.25m, true),
            new ImmutableRecord(2, "Stream2", 20.50m, false),
        };

        var fromSpan = AxonSerializer.Serialize<ImmutableRecord>(items.AsSpan());
        AxonSerializer.Deserialize<ImmutableRecord>(fromSpan.AsSpan()).Should().BeEquivalentTo(items);

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items);
        AxonSerializer.Deserialize<ImmutableRecord>(utf8.AsSpan()).Should().BeEquivalentTo(items);

        var writer = new ArrayBufferWriter<byte>();
        AxonSerializer.SerializeTo(items, writer);
        Encoding.UTF8.GetString(writer.WrittenSpan).Should().Be(fromSpan);

        using var syncStream = new MemoryStream();
        AxonSerializer.Serialize(syncStream, items);
        syncStream.Position = 0;
        AxonSerializer.Deserialize<ImmutableRecord>(syncStream).Should().BeEquivalentTo(items);
    }

    [Fact]
    public async Task AsyncStreamApis_RoundTripCorrectly()
    {
        var items = new[]
        {
            new ImmutableRecord(1, "Stream1", 10.25m, true),
            new ImmutableRecord(2, "Stream2", 20.50m, false),
        };

        using var asyncStream = new MemoryStream();
        await AxonSerializer.SerializeAsync(asyncStream, items);
        asyncStream.Position = 0;
        var asyncRestored = await AxonSerializer.DeserializeAsync<ImmutableRecord>(asyncStream);
        asyncRestored.Should().BeEquivalentTo(items);
    }

    public sealed class AllScalarsModel
    {
        public string Str { get; set; } = string.Empty;

        public int I32 { get; set; }

        public long I64 { get; set; }

        public short I16 { get; set; }

        public byte U8 { get; set; }

        public sbyte I8 { get; set; }

        public uint U32 { get; set; }

        public ulong U64 { get; set; }

        public ushort U16 { get; set; }

        public decimal Dec { get; set; }

        public double Dbl { get; set; }

        public float Flt { get; set; }

        public Half Hlf { get; set; }

        public bool Flag { get; set; }

        public DateTime Dt { get; set; }

        public DateTimeOffset Dto { get; set; }

        public DateOnly Date { get; set; }

        public TimeOnly Time { get; set; }

        public TimeSpan Span { get; set; }

        public Guid Id { get; set; }

        public char Ch { get; set; }

        public Uri? Link { get; set; }

        public SampleStatus Status { get; set; }

        public SampleStatus? OptStatus { get; set; }
    }

    public sealed record ImmutableRecord(int Id, string Name, decimal Price, bool Active);

    public sealed class InitOnlyClass
    {
        public int Id { get; init; }

        public string Label { get; init; } = string.Empty;
    }

    public sealed class AttributedModel
    {
        [AxonPropertyOrder(2)]
        [AxonPropertyName("first")]
        public string FirstName { get; set; } = string.Empty;

        [AxonIgnore]
        public string Secret { get; set; } = "default-secret";

        [AxonPropertyOrder(1)]
        public int Rank { get; set; }

        [AxonPropertyOrder(3)]
        public string LastName { get; set; } = string.Empty;
    }
}
