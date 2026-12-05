namespace Axon.Tests;

[AxonSerializable]
public partial class FastDecimalRow
{
    public int Id { get; set; }

    public decimal Amount { get; set; }

    public decimal? OptionalAmount { get; set; }

    public string Label { get; set; } = string.Empty;
}
