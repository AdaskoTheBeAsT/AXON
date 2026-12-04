namespace Axon.Tests;

[AxonSerializable]
public partial class SgEmployee
{
    public int Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string? Department { get; set; }

    public decimal Salary { get; set; }

    public bool Active { get; set; }

    public DateTime HireDate { get; set; }

    public int? ManagerId { get; set; }
}
