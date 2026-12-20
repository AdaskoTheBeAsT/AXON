using System.Buffers;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonUtf8AndSimdTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(31)]
    [InlineData(32)]
    [InlineData(33)]
    [InlineData(63)]
    [InlineData(64)]
    [InlineData(65)]
    public void SimdBoundaryLengths_Utf16AndUtf8_RoundTripExact(int length)
    {
        var clean = new string('a', length);
        var withDelim = length == 0 ? "|" : new string('b', length - 1) + "|";
        var withQuote = length == 0 ? "\"" : new string('c', length - 1) + "\"";
        var withNewline = length == 0 ? "\n" : new string('d', length - 1) + "\n";

        var items = new List<SgEmployee>
        {
            new() { Id = length, Name = clean, Department = withDelim, Salary = 123.45m, Active = true, HireDate = new DateTime(2025, 5, 1, 8, 0, 0, DateTimeKind.Utc), ManagerId = length },
            new() { Id = length + 1, Name = withQuote, Department = withNewline, Salary = -0.01m, Active = false, HireDate = new DateTime(2025, 5, 2, 16, 45, 59, DateTimeKind.Utc), ManagerId = null },
        };

        var text = AxonSerializer.Serialize(items, SgEmployee.AxonTypeInfo);
        var fromText = AxonSerializer.Deserialize(text, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        fromText.Should().BeEquivalentTo(items);

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items, SgEmployee.AxonTypeInfo);
        var fromUtf8 = AxonSerializer.Deserialize(utf8, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        fromUtf8.Should().BeEquivalentTo(items);
    }

    [Fact]
    public void MultibyteUtf8_PolishCjkEmoji_RoundTripsAcrossUtf16AndUtf8()
    {
        var items = new List<SgEmployee>
        {
            new()
            {
                Id = 1,
                Name = "Zażółć gęślą jaźń",
                Department = "日本語テスト部門",
                Salary = 99999.99m,
                Active = true,
                HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                ManagerId = 42,
            },
            new()
            {
                Id = 2,
                Name = "Rocket 🚀🔥👨\u200D👩\u200D👧\u200D👦 | \"quoted\" \\ slash",
                Department = "Łódź\tWrocław\nKraków",
                Salary = 12345.67m,
                Active = false,
                HireDate = new DateTime(2025, 12, 31, 23, 59, 59, DateTimeKind.Utc),
                ManagerId = null,
            },
        };

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items, SgEmployee.AxonTypeInfo);
        var restoredUtf8 = AxonSerializer.Deserialize(utf8, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restoredUtf8.Should().BeEquivalentTo(items);

        var text = AxonSerializer.Serialize(items, SgEmployee.AxonTypeInfo);
        var restoredText = AxonSerializer.Deserialize(text, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restoredText.Should().BeEquivalentTo(items);
    }

    [Fact]
    public void InvalidUtf8_RejectedInStrictMode()
    {
        var valid = AxonSerializer.SerializeToUtf8Bytes(
            new[]
            {
                new SgEmployee { Id = 1, Name = "Alice", Department = "Eng", Salary = 100m, Active = true, HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc) },
            },
            SgEmployee.AxonTypeInfo);

        var corrupted = (byte[])valid.Clone();
        var aliceIdx = corrupted.AsSpan().IndexOf("Alice"u8);
        aliceIdx.Should().BeGreaterThan(0);
        corrupted[aliceIdx] = 0xFF;
        corrupted[aliceIdx + 1] = 0xFE;

        Action act = () => AxonSerializer.Deserialize(corrupted.AsSpan(), SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        act.Should().Throw<AxonParseException>();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(19)]
    public void ReadOnlySequence_MultiSegmentSplits_RoundTripsLosslessly(int segmentSize)
    {
        var items = new List<SgEmployee>
        {
            new() { Id = 1, Name = "Zażółć \"quoted\" | pipe", Department = "🚀Team", Salary = 50000.25m, Active = true, HireDate = new DateTime(2025, 2, 10, 10, 20, 30, DateTimeKind.Utc), ManagerId = null },
            new() { Id = 2, Name = "Bob\nMultiline", Department = "日本語", Salary = 75000.00m, Active = false, HireDate = new DateTime(2025, 3, 15, 0, 0, 0, DateTimeKind.Utc), ManagerId = 1 },
            new() { Id = 3, Name = "Carol", Department = "Ops", Salary = 90000.99m, Active = true, HireDate = new DateTime(2025, 4, 20, 23, 59, 59, DateTimeKind.Utc), ManagerId = 1 },
        };

        var utf8 = AxonSerializer.SerializeToUtf8Bytes(items, SgEmployee.AxonTypeInfo);

        // Also test CRLF line endings split across segments
        var withCrLf = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(utf8).Replace("\n", "\r\n", StringComparison.Ordinal));
        var sequence = CreateFragmentedSequence(withCrLf, segmentSize);

        var restored = AxonSerializer.Deserialize(sequence, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(items);
    }

    [Fact]
    public void DeduplicateStrings_ReusesStringInstancesForLowCardinalityColumns()
    {
        var items = Enumerable.Range(1, 50).Select(i => new SgEmployee
        {
            Id = i,
            Name = $"Person {i}",
            Department = i % 2 == 0 ? "Engineering" : "Operations",
            Salary = 100000m,
            Active = true,
            HireDate = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ManagerId = 1,
        }).ToList();

        var text = AxonSerializer.Serialize(items, SgEmployee.AxonTypeInfo);
        var restored = AxonSerializer.Deserialize(
            text,
            SgEmployee.AxonTypeInfo,
            new AxonSerializerOptions { Strict = true, DeduplicateStrings = true });

        restored.Should().HaveCount(50);
        ReferenceEquals(restored[1].Department, restored[3].Department).Should().BeTrue();
        ReferenceEquals(restored[0].Department, restored[2].Department).Should().BeTrue();
    }

    private static ReadOnlySequence<byte> CreateFragmentedSequence(byte[] data, int chunkSize)
    {
        ByteSegment? first = null;
        ByteSegment? current = null;

        for (var offset = 0; offset < data.Length; offset += chunkSize)
        {
            var len = Math.Min(chunkSize, data.Length - offset);
            var slice = data.AsMemory(offset, len);
            if (first is null)
            {
                first = new ByteSegment(slice);
                current = first;
            }
            else
            {
                current = current!.Append(slice);
            }
        }

        return first is null ? ReadOnlySequence<byte>.Empty : new ReadOnlySequence<byte>(first, 0, current!, current!.Memory.Length);
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory)
        {
            Memory = memory;
        }

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory)
            {
                RunningIndex = RunningIndex + Memory.Length,
            };
            Next = next;
            return next;
        }
    }
}
