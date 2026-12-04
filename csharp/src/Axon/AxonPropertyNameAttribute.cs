namespace Axon;

/// <summary>
/// Specifies the AXON schema field name for a property.
/// </summary>
/// <param name="name">The custom field name to use in AXON output and parsing.</param>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AxonPropertyNameAttribute(string name) : Attribute
{
    /// <summary>
    /// Gets the custom AXON field name.
    /// </summary>
    public string Name { get; } = name;
}
