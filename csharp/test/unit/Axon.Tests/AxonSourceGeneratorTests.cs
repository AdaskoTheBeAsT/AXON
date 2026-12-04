using System.Buffers;
using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public partial class AxonSourceGeneratorTests
{
    [Fact]
    public void ModuleInitializer_AutoRegistersGeneratedTypeInfo()
    {
        AxonTypeInfoRegistry<SgEmployee>.Default.Should().NotBeNull();
        AxonTypeInfoRegistry<SgEmployee>.Default.Should().BeSameAs(SgEmployee.AxonTypeInfo);
        AxonTypeInfoRegistry<SgEmployee>.Default.Should().BeOfType<SgEmployeeAxonTypeInfo>();

        AxonTypeInfoRegistry<SgProduct>.Default.Should().BeSameAs(SgProduct.AxonTypeInfo);
        AxonTypeInfoRegistry<SgAttributedItem>.Default.Should().BeSameAs(SgAttributedItem.AxonTypeInfo);
    }

    [Fact]
    public void SourceGeneratedClass_AotOverloadsAndRoundTrip_WorkLosslessly()
    {
        var employees = new List<SgEmployee>
        {
            new()
            {
                Id = 1,
                Name = "Alice O'Connor",
                Department = "Engineering",
                Salary = 145000.50m,
                Active = true,
                HireDate = new DateTime(2022, 5, 1, 9, 30, 0, DateTimeKind.Utc),
                ManagerId = null,
            },
            new()
            {
                Id = 2,
                Name = "~Bob|Jr",
                Department = "_",
                Salary = 98500.00m,
                Active = false,
                HireDate = new DateTime(2024, 1, 15, 0, 0, 0, DateTimeKind.Unspecified),
                ManagerId = 1,
            },
        };

        var axon = AxonSerializer.Serialize(employees, SgEmployee.AxonTypeInfo);
        var fromAot = AxonSerializer.Deserialize(axon, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        var fromFastAot = AxonSerializer.DeserializeFast(axon, SgEmployee.AxonTypeInfo, strict: true);
        var fromUtf8 = AxonSerializer.Deserialize(
            AxonSerializer.SerializeToUtf8Bytes(employees, SgEmployee.AxonTypeInfo),
            SgEmployee.AxonTypeInfo,
            new AxonSerializerOptions { Strict = true });

        foreach (var restored in new[] { fromAot, fromFastAot, fromUtf8 })
        {
            restored.Should().BeEquivalentTo(employees);
        }

        var writer = new ArrayBufferWriter<byte>();
        AxonSerializer.SerializeTo(employees, writer, SgEmployee.AxonTypeInfo);
        Encoding.UTF8.GetString(writer.WrittenSpan).Should().Be(axon);

        var tsAxon = AxonSerializer.SerializeTimeSeries(employees, SgEmployee.AxonTypeInfo, name: "EmpTs");
        var tsRestored = AxonSerializer.Deserialize(tsAxon, SgEmployee.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        tsRestored[0].HireDate.Should().Be(employees[0].HireDate);
        tsRestored[1].HireDate.Should().Be(employees[1].HireDate);
    }

    [Fact]
    public void SourceGeneratedPositionalRecord_AndReorderedColumns_WorkCorrectly()
    {
        var products = new List<SgProduct>
        {
            new(10, "SKU-A", 19.99m, true, null),
            new(20, "SKU-B", 49.50m, false, new DateTime(2025, 12, 31, 23, 59, 59, DateTimeKind.Utc)),
        };

        var axon = AxonSerializer.Serialize(products, SgProduct.AxonTypeInfo);
        var restored = AxonSerializer.Deserialize(axon, SgProduct.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restored.Should().BeEquivalentTo(products);

        var reordered = """
            `SgProduct[1](price:D,sku:S,in_stock:B,id:I,extra_ignored:S,discontinued_at:T?)
            77.25|SKU-C|1|30|skip-me|_
            ~
            """;
        var fromMapped = AxonSerializer.Deserialize(reordered, SgProduct.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        fromMapped.Should().ContainSingle();
        fromMapped[0].Should().Be(new SgProduct(30, "SKU-C", 77.25m, true, null));
    }

    [Fact]
    public void SourceGeneratedRequiredInitAndAttributes_WorkCorrectly()
    {
        var g = Guid.Parse("fedcba98-7654-3210-fedc-ba9876543210");
        var items = new List<SgAttributedItem>
        {
            new() { Code = 1, Title = "First", InternalNotes = "secret", ExternalId = g },
            new() { Code = 2, Title = "Second", InternalNotes = "secret2", ExternalId = null },
        };

        var axon = AxonSerializer.Serialize(items, SgAttributedItem.AxonTypeInfo);
        axon.Should().StartWith("`SgAttributedItem[2](Code:I,item_title:S?,ExternalId:S?)");
        axon.Should().NotContain("secret");

        var restored = AxonSerializer.Deserialize(axon, SgAttributedItem.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        restored.Should().HaveCount(2);
        restored[0].Code.Should().Be(1);
        restored[0].Title.Should().Be("First");
        restored[0].ExternalId.Should().Be(g);
        restored[0].InternalNotes.Should().Be("keep");
        restored[1].Code.Should().Be(2);
        restored[1].ExternalId.Should().BeNull();

        var reordered = """
            `SgAttributedItem[1](item_title:S,Code:I)
            Mapped|99
            ~
            """;
        var mapped = AxonSerializer.Deserialize(reordered, SgAttributedItem.AxonTypeInfo, new AxonSerializerOptions { Strict = true });
        mapped.Should().ContainSingle();
        mapped[0].Code.Should().Be(99);
        mapped[0].Title.Should().Be("Mapped");
        mapped[0].ExternalId.Should().BeNull();
    }

    [AxonSerializable]
    public partial class SgAttributedItem
    {
        [AxonPropertyOrder(2)]
        [AxonPropertyName("item_title")]
        public string Title { get; set; } = string.Empty;

        [AxonIgnore]
        public string InternalNotes { get; set; } = "keep";

        [AxonPropertyOrder(1)]
        public required int Code { get; init; }

        [AxonPropertyOrder(3)]
        public Guid? ExternalId { get; init; }
    }
}
