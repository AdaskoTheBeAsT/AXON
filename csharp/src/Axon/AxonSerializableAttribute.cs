namespace Axon;

/// <summary>
/// Marks a partial class, struct, or record for compile-time AXON source generation.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
public sealed class AxonSerializableAttribute : Attribute
{
}
