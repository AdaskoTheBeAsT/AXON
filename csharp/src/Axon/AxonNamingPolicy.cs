namespace Axon;

/// <summary>
/// Naming policy applied to serialized AXON schema field names.
/// </summary>
public enum AxonNamingPolicy
{
    /// <summary>
    /// Preserve exact CLR property names.
    /// </summary>
    None = 0,

    /// <summary>
    /// Convert property names to camelCase.
    /// </summary>
    CamelCase = 1,

    /// <summary>
    /// Convert property names to snake_case.
    /// </summary>
    SnakeCase = 2,
}
