namespace Axon;

/// <summary>
/// Specifies the serialization column order for a property.
/// </summary>
/// <param name="order">The relative sort order (lower values appear earlier).</param>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AxonPropertyOrderAttribute(int order) : Attribute
{
    /// <summary>
    /// Gets the relative column order.
    /// </summary>
    public int Order { get; } = order;
}
