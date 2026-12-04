namespace Axon;

/// <summary>
/// Configuration options for AXON serialization and deserialization.
/// </summary>
public sealed class AxonSerializerOptions
{
    /// <summary>
    /// Gets the default shared <see cref="AxonSerializerOptions"/> instance (emits standard AXON v1.0).
    /// </summary>
    public static AxonSerializerOptions Default { get; } = new();

    /// <summary>
    /// Gets a shared AXON v2.0 preset tuned for minimum LLM BPE token count
    /// (comma delimiter, auto-inferred column defaults, repeat-previous-row marker,
    /// monotonic integer deltas, multi-column relative timestamps, omitted <c>:S</c>,
    /// trailing default omission, and low-cardinality header string dictionaries).
    /// </summary>
    public static AxonSerializerOptions CompactLlm { get; } = new()
    {
        Delimiter = AxonDelimiter.Comma,
        AutoColumnDefaults = true,
        EnableRepeatMarker = true,
        EnableDeltaIntegers = true,
        EnableMultiColumnTimestamps = true,
        OmitDefaultStringType = true,
        OmitTrailingDefaults = true,
        EnableColumnDictionaries = true,
    };

    /// <summary>
    /// Gets a value indicating whether strict validation is enforced during parsing and deserialization.
    /// </summary>
    public bool Strict { get; init; }

    /// <summary>
    /// Gets the field delimiter character used when serializing rows.
    /// </summary>
    public AxonDelimiter Delimiter { get; init; } = AxonDelimiter.Pipe;

    /// <summary>
    /// Gets the property naming policy used when serializing schemas.
    /// </summary>
    public AxonNamingPolicy PropertyNamingPolicy { get; init; } = AxonNamingPolicy.None;

    /// <summary>
    /// Gets a value indicating whether nested objects and child collections are automatically
    /// decomposed into linked relational AXON blocks during serialization.
    /// </summary>
    public bool DecomposeNested { get; init; } = true;

    /// <summary>
    /// Gets the maximum recursion depth allowed during relational decomposition.
    /// </summary>
    public int MaxDepth { get; init; } = 32;

    /// <summary>
    /// Gets a value indicating whether repeated short strings within a block are deduplicated
    /// during deserialization using a pooled per-block cache.
    /// Best for payloads with low-cardinality categorical columns (departments, statuses, languages).
    /// </summary>
    public bool DeduplicateStrings { get; init; }

    /// <summary>
    /// Gets a value indicating whether IEEE-754 floating-point values (<see cref="double"/>, <see cref="float"/>, <see cref="Half"/>)
    /// are formatted as lossless hexadecimal floats (e.g., <c>0x1.8p+0</c>) on .NET 11 and later.
    /// Falls back to standard round-trip decimal formatting on .NET 10.
    /// </summary>
    public bool UseHexFloat { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 automatically infers and declares per-column default values
    /// (<c>col:T=val</c>) when a single value occurs in at least 50% of rows.
    /// </summary>
    public bool AutoColumnDefaults { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 emits the <c>^</c> repeat-previous-row marker
    /// when a cell equals the previous row's value and is shorter than emitting the literal value.
    /// </summary>
    public bool EnableRepeatMarker { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 encodes monotonic or clustered integer columns
    /// using delta encoding (<c>col:I+</c>, where empty cell = <c>prev + 1</c>).
    /// </summary>
    public bool EnableDeltaIntegers { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 emits a shared <c>@yyMMdd</c> base date
    /// (and optional <c>T+</c> delta-second encoding) across all UTC timestamp columns in the block.
    /// </summary>
    public bool EnableMultiColumnTimestamps { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 omits the redundant <c>:S</c> type specifier
    /// on string columns in block headers.
    /// </summary>
    public bool OmitDefaultStringType { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 omits trailing empty/default cells (and their delimiters)
    /// from the end of each row.
    /// </summary>
    public bool OmitTrailingDefaults { get; init; }

    /// <summary>
    /// Gets a value indicating whether AXON v2.0 builds inline header string dictionaries
    /// (<c>col[v0,v1,...]</c>) for low-cardinality string columns (2-16 distinct values, &gt;= 20 rows).
    /// </summary>
    public bool EnableColumnDictionaries { get; init; }

    /// <summary>
    /// Gets a value indicating whether any AXON v2.0 format compactness extension is enabled.
    /// </summary>
    internal bool HasV2CompactFeatures =>
        AutoColumnDefaults
        || EnableRepeatMarker
        || EnableDeltaIntegers
        || EnableMultiColumnTimestamps
        || OmitDefaultStringType
        || OmitTrailingDefaults
        || EnableColumnDictionaries;
}
