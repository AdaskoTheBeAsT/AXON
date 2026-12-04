namespace Axon.Tests;

[AxonSerializable]
public partial record SgProduct(int Id, string Sku, decimal Price, bool InStock, DateTime? DiscontinuedAt);
