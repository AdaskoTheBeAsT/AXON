using System.Text.Json.Serialization;
using Cysharp.AI;
using ToonNet.Core.Serialization.Attributes;

namespace Axon.Performance;

[AxonSerializable]
[ToonSerializable]
[GenerateToonTabularArrayConverter]
public sealed partial class EmployeeSg
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Department { get; set; } = string.Empty;

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

// Note: Cysharp ToonEncoder 2.0.0 source generator fails (CS0453) on nullable DateTime? properties.
[AxonSerializable]
[ToonSerializable]
public sealed partial class OrderSg
{
    public int OrderId { get; set; }

    public string CustomerId { get; set; } = string.Empty;

    public string CustomerName { get; set; } = string.Empty;

    public string CustomerEmail { get; set; } = string.Empty;

    public string ShippingAddress { get; set; } = string.Empty;

    public string ShippingCity { get; set; } = string.Empty;

    public string ShippingCountry { get; set; } = string.Empty;

    public string ShippingZip { get; set; } = string.Empty;

    public decimal Subtotal { get; set; }

    public decimal Tax { get; set; }

    public decimal Total { get; set; }

    public int ItemCount { get; set; }

    public DateTime OrderDate { get; set; }

    public DateTime? ShippedDate { get; set; }

    public string Status { get; set; } = string.Empty;

    public string PaymentMethod { get; set; } = string.Empty;
}

[AxonSerializable]
[ToonSerializable]
[GenerateToonTabularArrayConverter]
public sealed partial class GitHubRepoSg
{
    public long Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string FullName { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Url { get; set; } = string.Empty;

    public string HtmlUrl { get; set; } = string.Empty;

    public string CloneUrl { get; set; } = string.Empty;

    public string Language { get; set; } = string.Empty;

    public string DefaultBranch { get; set; } = string.Empty;

    public string License { get; set; } = string.Empty;

    public int Stars { get; set; }

    public int Forks { get; set; }

    public int Watchers { get; set; }

    public int OpenIssues { get; set; }

    public long Size { get; set; }

    public bool Private { get; set; }

    public bool Fork { get; set; }

    public bool Archived { get; set; }

    public bool Disabled { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime PushedAt { get; set; }
}

[AxonSerializable]
[ToonSerializable]
[GenerateToonTabularArrayConverter]
public sealed partial class MetricRecordSg
{
    public DateTime Timestamp { get; set; }

    public int Views { get; set; }

    public int Clicks { get; set; }

    public int Conversions { get; set; }

    public double Revenue { get; set; }

    public double BounceRate { get; set; }
}

public sealed class NestedOrderItem
{
    public string Sku { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public decimal UnitPrice { get; set; }
}

public sealed class NestedOrder
{
    public int OrderId { get; set; }

    public decimal Total { get; set; }

    public string Status { get; set; } = string.Empty;

    public DateTime OrderDate { get; set; }

    public List<NestedOrderItem> Items { get; set; } = [];
}

public sealed class NestedUser
{
    public int UserId { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Country { get; set; } = string.Empty;

    public List<NestedOrder> Orders { get; set; } = [];
}

[AxonSerializable]
public sealed partial class EmployeeUtf8Sg
{
    public int Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String Email { get; set; }

    public Utf8String Department { get; set; }

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

[AxonSerializable]
public partial struct EmployeeUtf8StructSg
{
    public int Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String Email { get; set; }

    public Utf8String Department { get; set; }

    public decimal Salary { get; set; }

    public int YearsExperience { get; set; }

    public bool Active { get; set; }
}

[AxonSerializable]
public sealed partial class GitHubRepoUtf8Sg
{
    public long Id { get; set; }

    public Utf8String Name { get; set; }

    public Utf8String FullName { get; set; }

    public Utf8String Description { get; set; }

    public Utf8String Url { get; set; }

    public Utf8String HtmlUrl { get; set; }

    public Utf8String CloneUrl { get; set; }

    public Utf8String Language { get; set; }

    public Utf8String DefaultBranch { get; set; }

    public Utf8String License { get; set; }

    public int Stars { get; set; }

    public int Forks { get; set; }

    public int Watchers { get; set; }

    public int OpenIssues { get; set; }

    public long Size { get; set; }

    public bool Private { get; set; }

    public bool Fork { get; set; }

    public bool Archived { get; set; }

    public bool Disabled { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime PushedAt { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<EmployeeSg>))]
[JsonSerializable(typeof(List<EmployeeUtf8Sg>))]
[JsonSerializable(typeof(List<OrderSg>))]
[JsonSerializable(typeof(List<GitHubRepoSg>))]
[JsonSerializable(typeof(List<GitHubRepoUtf8Sg>))]
[JsonSerializable(typeof(List<MetricRecordSg>))]
[JsonSerializable(typeof(List<NestedUser>))]
public sealed partial class PerfJsonContext : JsonSerializerContext
{
}
