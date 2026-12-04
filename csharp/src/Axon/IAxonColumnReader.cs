namespace Axon;

/// <summary>
/// Reads a single column from <see cref="AxonRowReader"/> and assigns it directly to a target instance without boxing.
/// </summary>
/// <typeparam name="T">The target CLR type.</typeparam>
internal interface IAxonColumnReader<T>
{
    /// <summary>
    /// Reads the next column value and assigns it to <paramref name="instance"/>.
    /// </summary>
    /// <param name="instance">The target instance (passed by ref to support value types without boxing).</param>
    /// <param name="reader">The active row reader.</param>
    /// <param name="fieldName">The schema field name.</param>
    /// <param name="schemaNullable">Whether the schema declared the field nullable.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict);
}
