namespace Axon;

/// <summary>
/// Represents a field definition within an AXON schema.
/// </summary>
/// <remarks>
/// Readonly struct for zero-copy, stack allocation, and no defensive copies.
/// Supports AXON v2.0 optional column metadata (default value, dictionary lookup table, and delta encoding).
/// </remarks>
public readonly record struct FieldDefinition
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FieldDefinition"/> struct.
    /// </summary>
    /// <param name="name">The column name.</param>
    /// <param name="type">The column logical AXON type.</param>
    /// <param name="isNullable">Whether the column allows null (<c>_</c>) values.</param>
    public FieldDefinition(string name, AxonType type, bool isNullable = false)
        : this(name, type, isNullable, hasDefault: false, defaultRawValue: null, dictionaryValues: null, isDeltaEncoded: false)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FieldDefinition"/> struct with full AXON v2.0 metadata.
    /// </summary>
    /// <param name="name">The column name.</param>
    /// <param name="type">The column logical AXON type.</param>
    /// <param name="isNullable">Whether the column allows null (<c>_</c>) values.</param>
    /// <param name="hasDefault">Whether the column declares an implicit default value for empty/omitted cells.</param>
    /// <param name="defaultRawValue">The decoded default literal value, or <c>null</c> when the default itself is null (<c>=_</c>).</param>
    /// <param name="dictionaryValues">Optional header string dictionary table (<c>col[v0,v1,...]</c>).</param>
    /// <param name="isDeltaEncoded">Whether the column uses delta encoding (<c>I+</c> or <c>T+</c>).</param>
    public FieldDefinition(
        string name,
        AxonType type,
        bool isNullable,
        bool hasDefault,
        string? defaultRawValue,
        string[]? dictionaryValues,
        bool isDeltaEncoded)
    {
        Name = name;
        Type = type;
        IsNullable = isNullable;
        HasDefault = hasDefault;
        DefaultRawValue = defaultRawValue;
        DictionaryValues = dictionaryValues;
        IsDeltaEncoded = isDeltaEncoded;
    }

    /// <summary>
    /// Gets the column name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the logical AXON type.
    /// </summary>
    public AxonType Type { get; }

    /// <summary>
    /// Gets a value indicating whether the column permits null values.
    /// </summary>
    public bool IsNullable { get; }

    /// <summary>
    /// Gets a value indicating whether this column declares an AXON v2.0 default value.
    /// </summary>
    public bool HasDefault { get; }

    /// <summary>
    /// Gets the decoded AXON v2.0 default value, or <c>null</c> if there is no default or the default is null (<c>=_</c>).
    /// </summary>
    public string? DefaultRawValue { get; }

    /// <summary>
    /// Gets the optional AXON v2.0 header string dictionary table for this column.
    /// </summary>
    public string[]? DictionaryValues { get; }

    /// <summary>
    /// Gets a value indicating whether this column uses AXON v2.0 delta encoding (<c>I+</c> or <c>T+</c>).
    /// </summary>
    public bool IsDeltaEncoded { get; }

    /// <summary>
    /// Deconstructs the core field metadata.
    /// </summary>
    /// <param name="name">The column name.</param>
    /// <param name="type">The column type.</param>
    /// <param name="isNullable">Whether the column is nullable.</param>
    public void Deconstruct(out string name, out AxonType type, out bool isNullable)
    {
        name = Name;
        type = Type;
        isNullable = IsNullable;
    }
}
