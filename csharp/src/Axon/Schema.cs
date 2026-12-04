using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Axon;

/// <summary>
/// Represents an AXON schema definition with fast field lookup and block metadata.
/// </summary>
public sealed class Schema
{
    private const int LinearScanThreshold = 16;

    private FrozenDictionary<string, int>? _fieldIndex;

    /// <summary>
    /// Initializes a new instance of the <see cref="Schema"/> class.
    /// </summary>
    /// <param name="name">The schema name.</param>
    /// <param name="fields">The ordered field definitions.</param>
    public Schema(string name, IReadOnlyList<FieldDefinition> fields)
        : this(name, fields, -1, '|', null, 1)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Schema"/> class with full block metadata.
    /// </summary>
    /// <param name="name">The schema name.</param>
    /// <param name="fields">The ordered field definitions.</param>
    /// <param name="expectedRowCount">The declared row count hint, or -1 if unspecified.</param>
    /// <param name="delimiter">The row field delimiter character.</param>
    /// <param name="baseDate">Optional base date for time-series relative timestamps.</param>
    public Schema(
        string name,
        IReadOnlyList<FieldDefinition> fields,
        int expectedRowCount,
        char delimiter,
        DateTime? baseDate)
        : this(name, fields, expectedRowCount, delimiter, baseDate, 1)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="Schema"/> class with full block metadata and format version.
    /// </summary>
    /// <param name="name">The schema name.</param>
    /// <param name="fields">The ordered field definitions.</param>
    /// <param name="expectedRowCount">The declared row count hint, or -1 if unspecified.</param>
    /// <param name="delimiter">The row field delimiter character.</param>
    /// <param name="baseDate">Optional base date for time-series relative timestamps.</param>
    /// <param name="version">The AXON wire format version (<c>1</c> for v1.0/legacy, <c>2</c> for v2.0).</param>
    public Schema(
        string name,
        IReadOnlyList<FieldDefinition> fields,
        int expectedRowCount,
        char delimiter,
        DateTime? baseDate,
        int version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(fields);

        Name = name;
        Fields = [.. fields];
        ExpectedRowCount = expectedRowCount;
        Delimiter = delimiter;
        BaseDate = baseDate;
        Version = version;

        var hasV2 = version >= 2;
        if (!hasV2)
        {
            for (var i = 0; i < Fields.Length; i++)
            {
                var f = Fields[i];
                if (f.HasDefault || f.DictionaryValues is not null || f.IsDeltaEncoded)
                {
                    hasV2 = true;
                    break;
                }
            }
        }

        HasV2Features = hasV2;
    }

    /// <summary>
    /// Gets the schema name.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the ordered field definitions.
    /// </summary>
    public FieldDefinition[] Fields { get; }

    /// <summary>
    /// Gets the declared row count hint from the block header, or -1 if unspecified.
    /// </summary>
    public int ExpectedRowCount { get; }

    /// <summary>
    /// Gets the field delimiter character for rows belonging to this schema.
    /// </summary>
    public char Delimiter { get; }

    /// <summary>
    /// Gets the optional base date for time-series blocks (<c>@yyMMdd</c>).
    /// </summary>
    public DateTime? BaseDate { get; }

    /// <summary>
    /// Gets the AXON wire format version (<c>1</c> for v1.0, <c>2</c> for v2.0).
    /// </summary>
    public int Version { get; }

    /// <summary>
    /// Gets a value indicating whether this schema uses AXON v2.0 row decoding semantics.
    /// </summary>
    internal bool HasV2Features { get; }

    /// <summary>
    /// Gets the 0-based index of a field by exact name, or -1 if not found.
    /// </summary>
    /// <param name="name">The field name to look up.</param>
    /// <returns>The field index, or -1 when not present.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int GetFieldIndex(string name)
    {
        var fields = Fields;
        if (fields.Length <= LinearScanThreshold)
        {
            for (var i = 0; i < fields.Length; i++)
            {
                if (string.Equals(fields[i].Name, name, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        var lookup = _fieldIndex ?? BuildLookup();
        return lookup.TryGetValue(name, out var idx) ? idx : -1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private FrozenDictionary<string, int> BuildLookup()
    {
        var dict = new Dictionary<string, int>(Fields.Length, StringComparer.Ordinal);
        for (var i = 0; i < Fields.Length; i++)
        {
            dict[Fields[i].Name] = i;
        }

        var frozen = dict.ToFrozenDictionary(StringComparer.Ordinal);
        return Interlocked.CompareExchange(ref _fieldIndex, frozen, null) ?? frozen;
    }
}
