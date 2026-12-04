namespace Axon;

/// <summary>
/// Lock-free static generic registry for source-generated or custom <see cref="AxonTypeInfo{T}"/> instances.
/// </summary>
/// <typeparam name="T">The registered CLR type.</typeparam>
public static class AxonTypeInfoRegistry<T>
{
    /// <summary>
    /// Gets or sets the default <see cref="AxonTypeInfo{T}"/> used automatically by <see cref="AxonSerializer"/>.
    /// </summary>
    public static AxonTypeInfo<T>? Default { get; set; }
}
