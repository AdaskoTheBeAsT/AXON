using AwesomeAssertions;
using Xunit;

namespace Axon.Tests;

public class AxonRelationalTests
{
    [Fact]
    public void NestedObjectsAndChildCollections_DecomposeAndRehydrateLosslessly()
    {
        var orders = new List<RelOrder>
        {
            new()
            {
                OrderId = 1001,
                Total = 249.98m,
                Customer = new RelCustomer
                {
                    Name = "Alice",
                    Address = new RelAddress { City = "Seattle", Zip = "98101" },
                },
                Lines =
                [
                    new() { Sku = "WIDGET-1", Qty = 2, UnitPrice = 99.99m },
                    new() { Sku = "CABLE-2", Qty = 1, UnitPrice = 50.00m },
                ],
                Tags = ["priority", "gift"],
            },
            new()
            {
                OrderId = 1002,
                Total = 0m,
                Customer = null,
                Lines = [],
                Tags = [],
            },
        };

        var axon = AxonSerializer.Serialize(orders, "Orders");

        axon.Should().Contain("`Orders[2](");
        axon.Should().Contain("`Orders_Customer[");
        axon.Should().Contain("`Orders_Lines[2](");
        axon.Should().Contain("`Orders_Tags[2](");

        var restored = AxonSerializer.Deserialize<RelOrder>(axon, strict: true);
        restored.Should().HaveCount(2);

        restored[0].OrderId.Should().Be(1001);
        restored[0].Total.Should().Be(249.98m);
        var customer = restored[0].Customer;
        customer.Should().NotBeNull();
        customer.Name.Should().Be("Alice");
        var address = customer.Address;
        address.Should().NotBeNull();
        address.City.Should().Be("Seattle");
        address.Zip.Should().Be("98101");
        restored[0].Lines.Should().HaveCount(2);
        restored[0].Lines[0].Sku.Should().Be("WIDGET-1");
        restored[0].Lines[1].UnitPrice.Should().Be(50.00m);
        restored[0].Tags.Should().Equal("priority", "gift");

        restored[1].OrderId.Should().Be(1002);
        restored[1].Customer.Should().BeNull();
        restored[1].Lines.Should().BeEmpty();
        restored[1].Tags.Should().BeEmpty();
    }

    [Fact]
    public void CircularReference_ThrowsInvalidOperationException()
    {
        var a = new CycleNode { Name = "A" };
        var b = new CycleNode { Name = "B", Next = a };
        a.Next = b;

        var act = () => AxonSerializer.Serialize(a);
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void MaxDepthExceeded_ThrowsInvalidOperationException()
    {
        var deep = new CycleNode
        {
            Name = "L0",
            Next = new CycleNode
            {
                Name = "L1",
                Next = new CycleNode { Name = "L2" },
            },
        };

        var opts = new AxonSerializerOptions { MaxDepth = 1 };
        var act = () => AxonSerializer.Serialize(deep, opts);
        act.Should().Throw<InvalidOperationException>();
    }

    public sealed class RelAddress
    {
        public string City { get; set; } = string.Empty;

        public string Zip { get; set; } = string.Empty;
    }

    public sealed class RelCustomer
    {
        public string Name { get; set; } = string.Empty;

        public RelAddress? Address { get; set; }
    }

    public sealed class RelOrderLine
    {
        public string Sku { get; set; } = string.Empty;

        public int Qty { get; set; }

        public decimal UnitPrice { get; set; }
    }

    public sealed class RelOrder
    {
        public int OrderId { get; set; }

        public decimal Total { get; set; }

        public RelCustomer? Customer { get; set; }

        public IList<RelOrderLine> Lines { get; set; } = [];

        public IList<string> Tags { get; set; } = [];
    }

    public sealed class CycleNode
    {
        public string Name { get; set; } = string.Empty;

        public CycleNode? Next { get; set; }
    }
}
