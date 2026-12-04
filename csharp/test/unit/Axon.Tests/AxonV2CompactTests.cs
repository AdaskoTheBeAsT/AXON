using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonV2CompactTests
{
    [Fact]
    public void CompactLlm_EmitsV2HeaderFlag_AndRoundTripsLosslessly()
    {
        var baseTime = new DateTime(2025, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        var items = new List<SgEmployee>();
        for (var i = 0; i < 40; i++)
        {
            items.Add(new SgEmployee
            {
                Id = 100 + i,
                Name = i % 5 == 0 ? "Alice, \"The Boss\"" : $"User {i}",
                Department = ResolveDept(i),
                Salary = i % 4 == 0 ? 0.75m : 120000.50m + i,
                Active = i < 35,
                HireDate = baseTime.AddDays(i),
                ManagerId = i < 25 ? null : i,
            });
        }

        var v2 = AxonSerializer.Serialize(items, SgEmployee.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        v2.Should().Contain(",v2");

        var (schemas, blocks) = AxonSerializer.DeserializeRaw(v2, strict: true);
        schemas.Should().HaveCount(1);
        schemas[0].Version.Should().Be(2);
        blocks.Should().HaveCount(1);
        blocks[0].Count.Should().Be(40);

        var restored = AxonSerializer.Deserialize(v2, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(items);

        var utf8Bytes = AxonSerializer.SerializeToUtf8Bytes(items, SgEmployee.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        var restoredUtf8 = AxonSerializer.Deserialize(utf8Bytes, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restoredUtf8.Should().BeEquivalentTo(items);

        using var ms = new MemoryStream(utf8Bytes);
        var restoredStream = AxonSerializer.Deserialize(ms, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restoredStream.Should().BeEquivalentTo(items);
    }

    [Fact]
    public async Task CompactLlm_DeserializeAsyncEnumerable_MatchesSync()
    {
        var baseTime = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var items = Enumerable.Range(0, 25).Select(i => new SgEmployee
        {
            Id = i + 1,
            Name = $"Worker {i}",
            Department = i % 5 == 0 ? "Infra" : "Core",
            Salary = 80000m + i,
            Active = true,
            HireDate = baseTime.AddHours(i),
            ManagerId = i == 0 ? null : 1,
        }).ToList();

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items, SgEmployee.AxonTypeInfo, AxonSerializerOptions.CompactLlm);
        using var ms = new MemoryStream(utf8);
        var streamed = new List<SgEmployee>();
        await foreach (var item in AxonSerializer.DeserializeAsyncEnumerable(ms, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true }))
        {
            streamed.Add(item);
        }

        streamed.Should().BeEquivalentTo(items);
    }

    [Fact]
    public void V2_ColumnDefaults_RepeatMarker_AndEdgeStringLiterals_RoundTrip()
    {
        var records = new List<V2EdgeRecord>
        {
            new() { Id = 1, Tag = "default", Note = "^", Optional = null, Score = 0.25 },
            new() { Id = 2, Tag = "default", Note = "^", Optional = null, Score = -0.25 },
            new() { Id = 3, Tag = string.Empty, Note = "_", Optional = "explicit", Score = 0.0 },
            new() { Id = 4, Tag = "default", Note = "same-long-note", Optional = null, Score = 0.25 },
            new() { Id = 5, Tag = "default", Note = "same-long-note", Optional = null, Score = 0.25 },
            new() { Id = 6, Tag = "custom,val", Note = "same-long-note", Optional = string.Empty, Score = 1.5 },
        };

        var axon = AxonSerializer.Serialize(records, AxonSerializerOptions.CompactLlm);
        axon.Should().Contain(",v2");

        var restored = AxonSerializer.Deserialize<V2EdgeRecord>(axon, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(records);
    }

    [Fact]
    public void V2_HeaderDictionary_SpecialCharacters_AndDefaults_RoundTrip()
    {
        var choices = new[]
        {
            "Alpha, Beta",
            "Bracket]Test",
            "Quote\"Slash\\",
            " leadingSpace ",
            "_",
            "^",
        };

        var rows = new List<V2DictRecord>();
        for (var i = 0; i < 60; i++)
        {
            rows.Add(new V2DictRecord
            {
                Id = 10 + i,
                Category = i < 36 ? choices[0] : choices[i % choices.Length],
                Flag = true,
            });
        }

        var axon = AxonSerializer.Serialize(rows, AxonSerializerOptions.CompactLlm);
        axon.Should().Contain("[");
        axon.Should().Contain(",v2");

        var restored = AxonSerializer.Deserialize<V2DictRecord>(axon, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(rows);
    }

    [Fact]
    public void V2_DeltaIntegers_PositiveNegativeAndGaps_RoundTrip()
    {
        var rows = new List<V2DeltaRecord>
        {
            new() { Seq = 1000, Offset = 50, When = new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc), Updated = new DateTime(2025, 6, 1, 0, 0, 0, 123, DateTimeKind.Utc) },
            new() { Seq = 1001, Offset = 45, When = new DateTime(2025, 6, 2, 0, 0, 0, DateTimeKind.Utc), Updated = new DateTime(2025, 6, 2, 12, 30, 0, DateTimeKind.Utc) },
            new() { Seq = 1002, Offset = 40, When = new DateTime(2025, 6, 3, 0, 0, 0, DateTimeKind.Utc), Updated = new DateTime(2025, 6, 3, 12, 30, 0, DateTimeKind.Unspecified) },
            new() { Seq = 1003, Offset = 40, When = new DateTime(2025, 6, 4, 0, 0, 0, DateTimeKind.Utc), Updated = new DateTime(2025, 6, 4, 12, 30, 0, DateTimeKind.Utc) },
            new() { Seq = 1010, Offset = 100, When = new DateTime(2025, 6, 5, 0, 0, 0, DateTimeKind.Utc), Updated = new DateTime(2025, 6, 5, 12, 30, 0, DateTimeKind.Utc) },
            new() { Seq = 1011, Offset = -20, When = new DateTime(2025, 6, 6, 0, 0, 0, DateTimeKind.Utc), Updated = new DateTime(2025, 6, 6, 12, 30, 0, DateTimeKind.Utc) },
        };

        var axon = AxonSerializer.Serialize(rows, AxonSerializerOptions.CompactLlm);
        axon.Should().Contain(":I+");
        axon.Should().Contain(":T+");

        var restored = AxonSerializer.Deserialize<V2DeltaRecord>(axon, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(rows);
    }

    [Fact]
    public void V2_ManualSpecSyntax_AllFeaturesCombined_ParsesCorrectly()
    {
        var manual = """
            `Items[4,v2@250101](id:I+,name,dept[Eng,Sales]?=0,ts:T+,active:B=1)
            10,Alice,,0
            ,Bob,1,3600,0
            ,^,,
            5,Carol,_,7200
            ~
            """;

        var (_, blocks) = AxonSerializer.DeserializeRaw(manual, strict: true);
        blocks.Should().HaveCount(1);
        var b = blocks[0];
        b.Count.Should().Be(4);
        b.Schema.Version.Should().Be(2);

        b.Rows[0][0].Should().Be(10L);
        b.Rows[0][1].Should().Be("Alice");
        b.Rows[0][2].Should().Be("Eng");
        b.Rows[0][3].Should().Be(new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        b.Rows[0][4].Should().Be(true);

        b.Rows[1][0].Should().Be(11L);
        b.Rows[1][1].Should().Be("Bob");
        b.Rows[1][2].Should().Be("Sales");
        b.Rows[1][3].Should().Be(new DateTime(2025, 1, 1, 1, 0, 0, DateTimeKind.Utc));
        b.Rows[1][4].Should().Be(false);

        b.Rows[2][0].Should().Be(12L);
        b.Rows[2][1].Should().Be("Bob");
        b.Rows[2][2].Should().Be("Eng");
        b.Rows[2][3].Should().Be(new DateTime(2025, 1, 1, 2, 0, 0, DateTimeKind.Utc));
        b.Rows[2][4].Should().Be(true);

        b.Rows[3][0].Should().Be(17L);
        b.Rows[3][1].Should().Be("Carol");
        b.Rows[3][2].Should().BeNull();
        b.Rows[3][3].Should().Be(new DateTime(2025, 1, 1, 4, 0, 0, DateTimeKind.Utc));
        b.Rows[3][4].Should().Be(true);
    }

    [Fact]
    public void V2_StrictMode_RejectsInvalidSyntax()
    {
        // Repeat marker on row 0
        var badRepeat = "`T[1,v2](a,b)\n^,x\n~";
        Action actRepeat = () => AxonSerializer.DeserializeRaw(badRepeat, strict: true);
        actRepeat.Should().Throw<AxonParseException>();

        // Invalid dictionary index
        var badDict = "`T[1,v2](a[x,y])\n5\n~";
        Action actDict = () => AxonSerializer.DeserializeRaw(badDict, strict: true);
        actDict.Should().Throw<AxonParseException>();

        // Integer delta overflow
        var badOverflow = "`T[2,v2](id:I+)\n9223372036854775807\n1\n~";
        Action actOverflow = () => AxonSerializer.DeserializeRaw(badOverflow, strict: true);
        actOverflow.Should().Throw<AxonParseException>();

        // Missing required trailing non-default field
        var badMissing = "`T[1,v2](a:I,b:I)\n1\n~";
        Action actMissing = () => AxonSerializer.DeserializeRaw(badMissing, strict: true);
        actMissing.Should().Throw<AxonParseException>();

        // Empty T+ on row 0 without anchor/delta
        var badTsDelta = "`T[1,v2@250101](a:I,t:T+)\n1,\n~";
        Action actTs = () => AxonSerializer.DeserializeRaw(badTsDelta, strict: true);
        actTs.Should().Throw<AxonParseException>();
    }

    [Fact]
    public void V1_Compatibility_UnchangedWithDefaultOptions()
    {
        var items = new List<SgEmployee>
        {
            new() { Id = 1, Name = "Alice", Department = "Eng", Salary = 100m, Active = true, HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            new() { Id = 2, Name = "Bob", Department = "Eng", Salary = 200m, Active = true, HireDate = new DateTime(2025, 1, 2, 0, 0, 0, DateTimeKind.Utc) },
        };

        var v1 = AxonSerializer.Serialize(items, SgEmployee.AxonTypeInfo);
        v1.Should().NotContain(",v2");
        var (schemas, _) = AxonSerializer.DeserializeRaw(v1, strict: true);
        schemas[0].Version.Should().Be(1);
    }

    private static string ResolveDept(int index)
    {
        if (index < 25)
        {
            return "Engineering";
        }

        return index % 2 == 0 ? "Sales" : "Legal";
    }

    public sealed class V2EdgeRecord
    {
        public int Id { get; set; }

        public string Tag { get; set; } = string.Empty;

        public string Note { get; set; } = string.Empty;

        public string? Optional { get; set; }

        public double Score { get; set; }
    }

    public sealed class V2DictRecord
    {
        public int Id { get; set; }

        public string Category { get; set; } = string.Empty;

        public bool Flag { get; set; }
    }

    public sealed class V2DeltaRecord
    {
        public int Seq { get; set; }

        public int Offset { get; set; }

        public DateTime When { get; set; }

        public DateTime Updated { get; set; }
    }
}
