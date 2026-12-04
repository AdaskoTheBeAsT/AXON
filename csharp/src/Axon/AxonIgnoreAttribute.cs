namespace Axon;

/// <summary>
/// Prevents a property from being serialized or deserialized by AXON.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class AxonIgnoreAttribute : Attribute
{
}
