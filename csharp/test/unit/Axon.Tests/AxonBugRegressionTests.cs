using System.Globalization;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonBugRegressionTests
{
    [Fact]
    public void StrictMode_NullableTypesWithNullValues_RoundTripWithoutThrowing()
    {
        var items = new List<NullableSample>
        {
            new()
            {
                Id = 1,
                Name = "Alice",
                OptInt = 42,
                OptDec = 19.99m,
                OptDbl = 3.5,
                OptBool = true,
                OptDate = new DateTime(2025, 6, 15, 10, 30, 0, DateTimeKind.Utc),
                OptGuid = Guid.Parse("11111111-2222-3333-4444-555555555555"),
            },
            new()
            {
                Id = 2,
                Name = null,
                OptInt = null,
                OptDec = null,
                OptDbl = null,
                OptBool = null,
                OptDate = null,
                OptGuid = null,
            },
        };

        var axon = AxonSerializer.Serialize(items);
        var fromDeser = AxonSerializer.Deserialize<NullableSample>(axon, strict: true);
        var fromFast = AxonSerializer.DeserializeFast<NullableSample>(axon, strict: true);
        var (_, blocks) = AxonParser.Parse(axon, strict: true);

        blocks.Should().ContainSingle();
        blocks[0].Count.Should().Be(2);

        foreach (var restored in new[] { fromDeser, fromFast })
        {
            restored.Should().HaveCount(2);
            restored[0].OptInt.Should().Be(42);
            restored[0].OptDec.Should().Be(19.99m);
            restored[0].OptBool.Should().BeTrue();
            restored[0].OptGuid.Should().Be(Guid.Parse("11111111-2222-3333-4444-555555555555"));

            restored[1].Name.Should().BeNull();
            restored[1].OptInt.Should().BeNull();
            restored[1].OptDec.Should().BeNull();
            restored[1].OptDbl.Should().BeNull();
            restored[1].OptBool.Should().BeNull();
            restored[1].OptDate.Should().BeNull();
            restored[1].OptGuid.Should().BeNull();
        }
    }

    [Fact]
    public void FirstColumnSpecialPrefixes_DoNotTruncateOrCorruptBlock()
    {
        var items = new List<StringFirstRow>
        {
            new() { Code = "~tilde", Note = "first" },
            new() { Code = "`backtick", Note = "second" },
            new() { Code = "@directive", Note = "third" },
            new() { Code = "normal", Note = "fourth" },
        };

        var axon = AxonSerializer.Serialize(items);
        var restored = AxonSerializer.Deserialize<StringFirstRow>(axon, strict: true);

        restored.Should().HaveCount(4);
        restored[0].Code.Should().Be("~tilde");
        restored[1].Code.Should().Be("`backtick");
        restored[2].Code.Should().Be("@directive");
        restored[3].Code.Should().Be("normal");
    }

    [Fact]
    public void LiteralUnderscoreString_DistinguishedFromNull()
    {
        var items = new List<StringFirstRow>
        {
            new() { Code = "_", Note = "_" },
            new() { Code = null, Note = null },
            new() { Code = "__", Note = "a_b" },
        };

        var axon = AxonSerializer.Serialize(items);
        var restored = AxonSerializer.Deserialize<StringFirstRow>(axon, strict: true);
        var (_, blocks) = AxonParser.Parse(axon, strict: true);

        restored.Should().HaveCount(3);
        restored[0].Code.Should().Be("_");
        restored[0].Note.Should().Be("_");
        restored[1].Code.Should().BeNull();
        restored[1].Note.Should().BeNull();
        restored[2].Code.Should().Be("__");
        restored[2].Note.Should().Be("a_b");

        blocks[0].Rows[0]["Code"].Should().Be("_");
        blocks[0].Rows[1]["Code"].Should().BeNull();
    }

    [Fact]
    public void LeadingTrailingWhitespaceAndEmptySingleColumn_PreservedFaithfully()
    {
        var items = new List<StringFirstRow>
        {
            new() { Code = "  leading", Note = "trailing  " },
            new() { Code = "  both  ", Note = "   " },
            new() { Code = string.Empty, Note = string.Empty },
        };

        var axon = AxonSerializer.Serialize(items);
        var restored = AxonSerializer.Deserialize<StringFirstRow>(axon, strict: true);

        restored.Should().HaveCount(3);
        restored[0].Code.Should().Be("  leading");
        restored[0].Note.Should().Be("trailing  ");
        restored[1].Code.Should().Be("  both  ");
        restored[1].Note.Should().Be("   ");
        restored[2].Code.Should().Be(string.Empty);
        restored[2].Note.Should().Be(string.Empty);

        var singleCol = new List<SingleStringRow>
        {
            new() { Value = string.Empty },
            new() { Value = "   " },
            new() { Value = null },
            new() { Value = "_" },
        };
        var singleAxon = AxonSerializer.Serialize(singleCol);
        var restoredSingle = AxonSerializer.Deserialize<SingleStringRow>(singleAxon, strict: true);
        restoredSingle.Should().HaveCount(4);
        restoredSingle[0].Value.Should().Be(string.Empty);
        restoredSingle[1].Value.Should().Be("   ");
        restoredSingle[2].Value.Should().BeNull();
        restoredSingle[3].Value.Should().Be("_");
    }

    [Fact]
    public void SerializeTimeSeries_RoundTripsLosslesslyWithTimeOfDayAndTinyValues()
    {
        var baseDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var metrics = new List<MetricRow>
        {
            new() { Timestamp = baseDate, Value = 0.0, PrecisionVal = 0.000001m, Label = "midnight" },
            new() { Timestamp = baseDate.AddDays(1).AddHours(14).AddMinutes(25).AddSeconds(30), Value = 1e-15, PrecisionVal = 123.4500m, Label = "with-time" },
            new() { Timestamp = baseDate.AddDays(2).AddMilliseconds(375), Value = -0.25, PrecisionVal = -0.05m, Label = "subsecond" },
            new() { Timestamp = baseDate.AddDays(-3), Value = 42.125, PrecisionVal = 100m, Label = "before-base" },
        };

        var axon = AxonSerializer.SerializeTimeSeries(metrics, "Metrics", baseDate);
        axon.Should().Contain("@250101");

        var restored = AxonSerializer.Deserialize<MetricRow>(axon, strict: true);
        restored.Should().HaveCount(4);
        restored[0].Timestamp.Should().Be(metrics[0].Timestamp);
        restored[0].Value.Should().Be(0.0);
        restored[1].Timestamp.Should().Be(metrics[1].Timestamp);
        restored[1].Value.Should().Be(1e-15);
        restored[1].PrecisionVal.Should().Be(123.45m);
        restored[2].Timestamp.Should().Be(metrics[2].Timestamp);
        restored[2].Value.Should().Be(-0.25);
        restored[2].PrecisionVal.Should().Be(-0.05m);
        restored[3].Timestamp.Should().Be(metrics[3].Timestamp);
        restored[3].Value.Should().Be(42.125);
    }

    [Fact]
    public void EmptyCollection_SerializesValidEmptyBlockWithHeader()
    {
        var empty = Array.Empty<StringFirstRow>();

        var axon = AxonSerializer.Serialize(empty, "Rows");

        axon.Should().StartWith("`Rows[0](");
        axon.Should().EndWith("\n~");

        var restored = AxonSerializer.Deserialize<StringFirstRow>(axon, strict: true);
        restored.Should().BeEmpty();
    }

    [Fact]
    public void LegacySchemaAndDataDirectives_ParseCorrectly()
    {
        var legacy = """
            @schema User
              id:I
              name:S
              active:B
              age:I?
            @end

            @data User[2]
            1|Alice|1|28
            2|Bob|0|_
            @end
            """;

        var (schemas, blocks) = AxonParser.Parse(legacy, strict: true);
        schemas.Should().ContainSingle();
        schemas[0].Name.Should().Be("User");
        blocks.Should().ContainSingle();
        blocks[0].Count.Should().Be(2);
        blocks[0].Rows[0]["name"].Should().Be("Alice");
        blocks[0].Rows[1]["age"].Should().BeNull();

        var users = AxonSerializer.Deserialize<LegacyUser>(legacy, strict: true);
        users.Should().HaveCount(2);
        users[0].Name.Should().Be("Alice");
        users[0].Age.Should().Be(28);
        users[1].Name.Should().Be("Bob");
        users[1].Age.Should().BeNull();
    }

    [Fact]
    public void LegacyExampleAxon_ParsesMultiSchemaAndDetectsStrictCountMismatch()
    {
        var exampleText = """
            @schema User
            id:I
            name:S
            email:S
            active:B
            age:I?
            country:S?
            @end

            @data User[5]
            1|Alice|alice@example.com|1|28|US
            2|Bob|bob@example.com|0|_|UK
            3|Carol|carol@example.com|1|35|_
            4|Dave|dave@example.com|1|42|CA
            5|Eve|eve@example.com|0|31|AU
            @end

            @schema Order
            id:I
            userId:I
            total:F
            timestamp:T
            @end

            @data Order[4]
            101|1|299.99|2024-11-23T10:30:00Z
            102|2|149.50|2024-11-23T11:15:00Z
            103|1|89.99|2024-11-23T12:00:00Z
            104|3|499.00|2024-11-23T13:45:00Z
            @end

            @schema OrderItem
            orderId:I
            sku:S
            quantity:I
            price:F
            @end

            @data OrderItem[8]
            101|LAPTOP-X1|1|299.99
            102|MOUSE-A2|2|49.99
            102|KEYB-B3|1|49.52
            103|CABLE-C4|3|29.99
            104|MONITOR-D5|1|399.00
            104|STAND-E6|2|49.99
            104|HDMI-F7|1|0.01
            @end
            """;

        var (exSchemas, exBlocks) = AxonParser.Parse(exampleText, strict: false);
        exSchemas.Should().HaveCount(3);
        exBlocks.Should().HaveCount(3);
        exBlocks[0].Count.Should().Be(5);
        exBlocks[1].Count.Should().Be(4);
        exBlocks[2].Count.Should().Be(7);

        var strictExample = () => AxonParser.Parse(exampleText, strict: true);
        strictExample.Should().Throw<AxonParseException>();
    }

    [Fact]
    public void IntegerParsing_HandlesLeadingPlusAndRejectsGarbage()
    {
        var validPlus = """
            `Nums[1](Val:I)
            +42
            ~
            """;
        var (_, plusBlocks) = AxonParser.Parse(validPlus, strict: true);
        plusBlocks[0].Rows[0]["Val"].Should().Be(42L);

        var plusObj = AxonSerializer.Deserialize<IntRow>(validPlus, strict: true);
        plusObj[0].Val.Should().Be(42);

        var garbage = """
            `Nums[1](Val:I)
            abc
            ~
            """;
        var strictAct = () => AxonSerializer.Deserialize<IntRow>(garbage, strict: true);
        strictAct.Should().Throw<AxonParseException>();

        var lenientObj = AxonSerializer.Deserialize<IntRow>(garbage, strict: false);
        lenientObj[0].Val.Should().Be(0);
    }

    [Fact]
    public void HeaderCountMismatchAndUnclosedBracket_ThrowInStrictMode()
    {
        var mismatch = """
            `Nums[3](Val:I)
            1
            2
            ~
            """;

        var parseAct = () => AxonParser.Parse(mismatch, strict: true);
        parseAct.Should().Throw<AxonParseException>();

        var deserAct = () => AxonSerializer.Deserialize<IntRow>(mismatch, strict: true);
        deserAct.Should().Throw<AxonParseException>();

        var unclosed = """
            `Nums[1(Val:I)
            1
            ~
            """;
        var unclosedAct = () => AxonParser.Parse(unclosed, strict: false);
        unclosedAct.Should().Throw<AxonParseException>();
    }

    [Fact]
    public void NullField_OverwritesNonDefaultPropertyInitializer()
    {
        var axon = """
            `Init[1](Id:I,Status:S?)
            1|_
            ~
            """;

        var restored = AxonSerializer.Deserialize<DefaultInitializedRow>(axon, strict: true);
        restored.Should().ContainSingle();
        restored[0].Id.Should().Be(1);
        restored[0].Status.Should().BeNull();
    }

    [Fact]
    public void DateTimeKindUnspecified_PreservesWallClockTimeWithoutTimezoneShift()
    {
        var wallClock = new DateTime(2025, 3, 15, 9, 45, 12, DateTimeKind.Unspecified);
        var utc = new DateTime(2025, 3, 15, 9, 45, 12, DateTimeKind.Utc);
        var items = new List<DateRow>
        {
            new() { When = wallClock },
            new() { When = utc },
        };

        var axon = AxonSerializer.Serialize(items);
        axon.Should().Contain("2025-03-15T09:45:12\n");
        axon.Should().Contain("2025-03-15T09:45:12Z\n");
        axon.Should().NotContain(".0000000");

        var restored = AxonSerializer.Deserialize<DateRow>(axon, strict: true);
        restored[0].When.Should().Be(wallClock);
        restored[0].When.Kind.Should().Be(DateTimeKind.Unspecified);
        restored[1].When.Should().Be(utc);
        restored[1].When.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void SingleQuoteNotEscaped_AndLineEndingsAreLfOnly()
    {
        var items = new List<StringFirstRow>
        {
            new() { Code = "O'Brien", Note = "It's fine" },
        };

        var axon = AxonSerializer.Serialize(items);

        axon.Should().NotContain("\r");
        axon.Should().Contain("O'Brien|It's fine\n");
        axon.Should().NotContain("\\'");

        var restored = AxonSerializer.Deserialize<StringFirstRow>(axon, strict: true);
        restored[0].Code.Should().Be("O'Brien");
        restored[0].Note.Should().Be("It's fine");
    }

    [Fact]
    public void BinarySerializer_RoundTripsWithNullsAndRichTypes()
    {
        var items = new List<NullableSample>
        {
            new()
            {
                Id = 7,
                Name = "Binary",
                OptInt = 99,
                OptDec = 12345.6789m,
                OptDbl = 2.718281828,
                OptBool = false,
                OptDate = new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Utc),
                OptGuid = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            },
            new()
            {
                Id = 8,
                Name = null,
                OptInt = null,
                OptDec = null,
                OptDbl = null,
                OptBool = null,
                OptDate = null,
                OptGuid = null,
            },
        };

        var bytes = AxonBinarySerializer.SerializeBinary(items);
        var restored = AxonBinarySerializer.DeserializeBinary<NullableSample>(bytes);

        restored.Should().HaveCount(2);
        restored[0].Id.Should().Be(7);
        restored[0].Name.Should().Be("Binary");
        restored[0].OptInt.Should().Be(99);
        restored[0].OptDec.Should().Be(12345.6789m);
        restored[0].OptDbl.Should().Be(2.718281828);
        restored[0].OptBool.Should().BeFalse();
        restored[0].OptDate.Should().Be(new DateTime(2026, 2, 10, 8, 0, 0, DateTimeKind.Utc));
        restored[0].OptGuid.Should().Be(Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));

        restored[1].Id.Should().Be(8);
        restored[1].Name.Should().BeNull();
        restored[1].OptInt.Should().BeNull();
        restored[1].OptDec.Should().BeNull();
        restored[1].OptDate.Should().BeNull();
        restored[1].OptGuid.Should().BeNull();
    }

    public sealed class NullableSample
    {
        public int Id { get; set; }

        public string? Name { get; set; }

        public int? OptInt { get; set; }

        public decimal? OptDec { get; set; }

        public double? OptDbl { get; set; }

        public bool? OptBool { get; set; }

        public DateTime? OptDate { get; set; }

        public Guid? OptGuid { get; set; }
    }

    public sealed class StringFirstRow
    {
        public string? Code { get; set; }

        public string? Note { get; set; }
    }

    public sealed class SingleStringRow
    {
        public string? Value { get; set; }
    }

    public sealed class MetricRow
    {
        public DateTime Timestamp { get; set; }

        public double Value { get; set; }

        public decimal PrecisionVal { get; set; }

        public string Label { get; set; } = string.Empty;
    }

    public sealed class LegacyUser
    {
        public int Id { get; set; }

        public string Name { get; set; } = string.Empty;

        public bool Active { get; set; }

        public int? Age { get; set; }
    }

    public sealed class IntRow
    {
        public int Val { get; set; }
    }

    public sealed class DefaultInitializedRow
    {
        public int Id { get; set; }

        public string? Status { get; set; } = "Active";
    }

    public sealed class DateRow
    {
        public DateTime When { get; set; }
    }
}
