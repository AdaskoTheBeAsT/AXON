using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;

namespace Axon;

/// <summary>
/// Represents compile-time or runtime-compiled AXON serialization metadata and zero-boxing codecs for <typeparamref name="T"/>.
/// </summary>
/// <typeparam name="T">The target CLR type.</typeparam>
public abstract class AxonTypeInfo<T>
{
    /// <summary>
    /// Gets the default AXON schema/block name for <typeparamref name="T"/>.
    /// </summary>
    public abstract string DefaultName { get; }

    /// <summary>
    /// Gets the number of serialized columns for <typeparamref name="T"/>.
    /// </summary>
    public abstract int FieldCount { get; }

    /// <summary>
    /// Gets a value indicating whether <typeparamref name="T"/> declares nested complex object or child collection properties.
    /// </summary>
    public virtual bool HasNestedProperties => false;

    /// <summary>
    /// Gets a value indicating whether <typeparamref name="T"/> has a timestamp column usable for time-series encoding.
    /// </summary>
    public virtual bool HasTimestampField => false;

    /// <summary>
    /// Gets a value indicating whether this codec implements native zero-transcode UTF-8 read and write paths.
    /// </summary>
    public virtual bool SupportsNativeUtf8 => false;

    /// <summary>
    /// Gets a value indicating whether <typeparamref name="T"/> exposes <see cref="Utf8String"/> properties
    /// that benefit from zero-copy <see cref="ReadOnlyMemory{T}"/> slicing.
    /// </summary>
    public virtual bool HasUtf8StringProperties => false;

    /// <summary>
    /// Gets the compile-time 64-bit nullable field mask matching the canonical default schema column order.
    /// </summary>
    public virtual ulong DefaultNullableMask => 0UL;

    /// <summary>
    /// Gets a value indicating whether this codec implements native zero-reflection AXON Binary v3 columnar
    /// encoding and decoding.
    /// </summary>
    public virtual bool SupportsBinaryV3Columnar => false;

    /// <summary>
    /// Gets the pre-formatted <c>(field:T,...)\n</c> header suffix for the requested naming policy.
    /// </summary>
    /// <param name="namingPolicy">The naming policy.</param>
    /// <returns>The header suffix string ending with <c>\n</c>.</returns>
    public abstract string GetFieldsHeaderSuffix(AxonNamingPolicy namingPolicy);

    /// <summary>
    /// Gets the pre-encoded UTF-8 <c>(field:T,...)\n</c> header suffix for the requested naming policy.
    /// </summary>
    /// <param name="namingPolicy">The naming policy.</param>
    /// <returns>The UTF-8 header suffix bytes ending with <c>\n</c>.</returns>
    public virtual ReadOnlySpan<byte> GetFieldsHeaderSuffixUtf8(AxonNamingPolicy namingPolicy) =>
        Encoding.UTF8.GetBytes(GetFieldsHeaderSuffix(namingPolicy));

    /// <summary>
    /// Writes a single serialized data row (without trailing newline) into <paramref name="buffer"/>.
    /// </summary>
    /// <param name="buffer">The destination character buffer.</param>
    /// <param name="value">The item to serialize.</param>
    /// <param name="delimiter">The active field delimiter.</param>
    public abstract void WriteRow(AxonCharBuffer buffer, T value, char delimiter);

    /// <summary>
    /// Writes a span of data rows (each terminated with <c>\n</c>) into <paramref name="buffer"/>.
    /// Source-generated codecs override this to eliminate per-row virtual dispatch.
    /// </summary>
    /// <param name="buffer">The destination character buffer.</param>
    /// <param name="items">The span of items to serialize.</param>
    /// <param name="delimiter">The active field delimiter.</param>
    public virtual void WriteRows(AxonCharBuffer buffer, ReadOnlySpan<T> items, char delimiter)
    {
        for (var i = 0; i < items.Length; i++)
        {
            WriteRow(buffer, items[i], delimiter);
            buffer.WriteChar('\n');
        }
    }

    /// <summary>
    /// Writes a single serialized data row (without trailing newline) directly into a native UTF-8 buffer.
    /// </summary>
    /// <param name="buffer">The destination UTF-8 buffer.</param>
    /// <param name="value">The item to serialize.</param>
    /// <param name="delimiter">The active ASCII field delimiter byte.</param>
    public virtual void WriteRowUtf8(AxonUtf8Buffer buffer, T value, byte delimiter) =>
        throw new NotSupportedException($"Native UTF-8 writing is not supported by {GetType().Name}.");

    /// <summary>
    /// Writes a span of data rows (each terminated with <c>\n</c>) directly into a native UTF-8 buffer.
    /// </summary>
    /// <param name="buffer">The destination UTF-8 buffer.</param>
    /// <param name="items">The span of items to serialize.</param>
    /// <param name="delimiter">The active ASCII field delimiter byte.</param>
    public virtual void WriteRowsUtf8(AxonUtf8Buffer buffer, ReadOnlySpan<T> items, byte delimiter)
    {
        for (var i = 0; i < items.Length; i++)
        {
            WriteRowUtf8(buffer, items[i], delimiter);
            buffer.WriteByte((byte)'\n');
        }
    }

    /// <summary>
    /// Writes a single time-series data row (without trailing newline) into <paramref name="buffer"/>.
    /// </summary>
    /// <param name="buffer">The destination character buffer.</param>
    /// <param name="value">The item to serialize.</param>
    /// <param name="delimiter">The active field delimiter.</param>
    /// <param name="baseDate">The midnight base date declared in the block header.</param>
    public virtual void WriteTimeSeriesRow(AxonCharBuffer buffer, T value, char delimiter, DateTime baseDate) =>
        WriteRow(buffer, value, delimiter);

    /// <summary>
    /// Extracts the primary timestamp value from <paramref name="item"/> when <see cref="HasTimestampField"/> is <c>true</c>.
    /// </summary>
    /// <param name="item">The item to inspect.</param>
    /// <returns>The extracted timestamp, or <c>null</c> if unavailable.</returns>
    public virtual DateTime? ExtractTimestamp(T item) => null;

    /// <summary>
    /// Computes a column-index map from <paramref name="schema"/> columns to property ordinals.
    /// Returns <c>null</c> when <paramref name="schema"/> matches the exact default column order for the fast path.
    /// </summary>
    /// <param name="schema">The parsed AXON schema.</param>
    /// <returns><c>null</c> for exact default order, or an array of property ordinals (-1 for unmapped columns).</returns>
    public abstract int[]? CreateColumnMap(Schema schema);

    /// <summary>
    /// Determines whether the canonical schema can be read from resolved CompactLlm UTF-8 fields.
    /// </summary>
    /// <param name="schema">The parsed CompactLlm schema.</param>
    /// <returns>Whether the codec can read the resolved fields.</returns>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public virtual bool SupportsCompactUtf8(Schema schema) => false;

    /// <summary>
    /// Reads a single row from <paramref name="reader"/> and materializes an instance of <typeparamref name="T"/>.
    /// </summary>
    /// <param name="reader">The single-pass row reader positioned at the start of the row.</param>
    /// <param name="columnMap">The map returned by <see cref="CreateColumnMap"/>, or <c>null</c> for exact default order.</param>
    /// <param name="schema">The parsed schema for the current block.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The deserialized instance of <typeparamref name="T"/>.</returns>
    public abstract T ReadRow(ref AxonRowReader reader, int[]? columnMap, Schema schema, bool strict);

    /// <summary>
    /// Reads a single native UTF-8 row from <paramref name="reader"/> and materializes an instance of <typeparamref name="T"/>.
    /// </summary>
    /// <param name="reader">The single-pass UTF-8 row reader positioned at the start of the row.</param>
    /// <param name="columnMap">The map returned by <see cref="CreateColumnMap"/>, or <c>null</c> for exact default order.</param>
    /// <param name="schema">The parsed schema for the current block.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The deserialized instance of <typeparamref name="T"/>.</returns>
    public virtual T ReadRowUtf8(ref AxonUtf8RowReader reader, int[]? columnMap, Schema schema, bool strict) =>
        throw new NotSupportedException($"Native UTF-8 reading is not supported by {GetType().Name}.");

    /// <summary>
    /// Reads all rows of a matched AXON block into <paramref name="result"/>.
    /// Source-generated codecs override this to eliminate per-row virtual dispatch and hoist schema checks.
    /// </summary>
    /// <param name="input">The full AXON input character span.</param>
    /// <param name="pos">The current read position in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="schema">The parsed schema for the current block.</param>
    /// <param name="isLegacy"><c>true</c> for legacy <c>@data</c>/<c>@end</c> blocks; <c>false</c> for compact <c>~</c> blocks.</param>
    /// <param name="columnMap">The map returned by <see cref="CreateColumnMap"/>, or <c>null</c> for exact default order.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="firstOnly"><c>true</c> to stop after reading the first row.</param>
    /// <param name="result">The destination list to populate.</param>
    /// <param name="scratch">Optional reusable unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows read from the block.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SuppressMessage("Design", "MA0016:Prefer using collection abstraction instead of implementation", Justification = "Concrete List<T> enables CollectionsMarshal.SetCount and AsSpan fast-path population in source-generated ReadRows.")]
#pragma warning disable S107 // Public source-generator virtual contract passes ref spans without allocation.
    public virtual int ReadRows(
        ReadOnlySpan<char> input,
        ref int pos,
        Schema schema,
        bool isLegacy,
        int[]? columnMap,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref char[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        var delimiter = schema.Delimiter;
        var blockRows = 0;

        while (AxonParser.TryReadNextBlockRow(input, ref pos, isLegacy, out var rawLine))
        {
            var reader = new AxonRowReader(rawLine, delimiter, scratch, stringCache);
            var item = ReadRow(ref reader, columnMap, schema, strict);
            scratch = reader.ScratchBuffer;
            result.Add(item);
            blockRows++;

            if (firstOnly)
            {
                break;
            }
        }

        return blockRows;
    }

    /// <summary>
    /// Reads all rows of a matched native UTF-8 AXON block into <paramref name="result"/>.
    /// </summary>
    /// <param name="input">The full UTF-8 AXON byte span.</param>
    /// <param name="pos">The current byte offset in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="schema">The parsed schema for the current block.</param>
    /// <param name="isLegacy"><c>true</c> for legacy <c>@data</c>/<c>@end</c> blocks; <c>false</c> for compact <c>~</c> blocks.</param>
    /// <param name="columnMap">The map returned by <see cref="CreateColumnMap"/>, or <c>null</c> for exact default order.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="firstOnly"><c>true</c> to stop after reading the first row.</param>
    /// <param name="result">The destination list to populate.</param>
    /// <param name="scratch">Optional reusable UTF-8 unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows read from the block.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SuppressMessage("Design", "MA0016:Prefer using collection abstraction instead of implementation", Justification = "Concrete List<T> enables CollectionsMarshal.SetCount and AsSpan fast-path population in source-generated ReadRowsUtf8.")]
#pragma warning disable S107 // Public source-generator virtual contract passes ref spans without allocation.
    public virtual int ReadRowsUtf8(
        ReadOnlySpan<byte> input,
        ref int pos,
        Schema schema,
        bool isLegacy,
        int[]? columnMap,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        var delimiter = (byte)schema.Delimiter;
        var blockRows = 0;

        while (AxonSimdRowScanner.TryReadNextUtf8BlockRow(input, ref pos, isLegacy, out var rawLine))
        {
            var reader = new AxonUtf8RowReader(rawLine, delimiter, scratch, stringCache);
            var item = ReadRowUtf8(ref reader, columnMap, schema, strict);
            scratch = reader.ScratchBuffer;
            result.Add(item);
            blockRows++;

            if (firstOnly)
            {
                break;
            }
        }

        return blockRows;
    }

    /// <summary>
    /// Reads all rows of a matched native UTF-8 AXON block from caller-owned <see cref="ReadOnlyMemory{T}"/>
    /// into <paramref name="result"/>, enabling zero-copy <see cref="Utf8String"/> slicing directly into <paramref name="input"/>.
    /// </summary>
    /// <param name="input">The full caller-owned UTF-8 AXON memory.</param>
    /// <param name="pos">The current byte offset in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="schema">The parsed schema for the current block.</param>
    /// <param name="isLegacy"><c>true</c> for legacy <c>@data</c>/<c>@end</c> blocks; <c>false</c> for compact <c>~</c> blocks.</param>
    /// <param name="columnMap">The map returned by <see cref="CreateColumnMap"/>, or <c>null</c> for exact default order.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="firstOnly"><c>true</c> to stop after reading the first row.</param>
    /// <param name="result">The destination list to populate.</param>
    /// <param name="scratch">Optional reusable UTF-8 unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows read from the block.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SuppressMessage("Design", "MA0016:Prefer using collection abstraction instead of implementation", Justification = "Concrete List<T> enables CollectionsMarshal.SetCount and AsSpan fast-path population in source-generated ReadRowsUtf8.")]
#pragma warning disable S107 // Public source-generator virtual contract passes ref cursors without allocation.
    public virtual int ReadRowsUtf8(
        ReadOnlyMemory<byte> input,
        ref int pos,
        Schema schema,
        bool isLegacy,
        int[]? columnMap,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        var span = input.Span;
        var delimiter = (byte)schema.Delimiter;
        var blockRows = 0;

        while (AxonSimdRowScanner.TryReadNextUtf8BlockRowRange(span, ref pos, isLegacy, out var lineStart, out var lineLength))
        {
            var reader = new AxonUtf8RowReader(input, lineStart, lineLength, delimiter, scratch, stringCache);
            var item = ReadRowUtf8(ref reader, columnMap, schema, strict);
            scratch = reader.ScratchBuffer;
            result.Add(item);
            blockRows++;

            if (firstOnly)
            {
                break;
            }
        }

        return blockRows;
    }

    /// <summary>
    /// Fast-path native UTF-8 block reader invoked when the compact header matched the canonical schema byte-for-byte,
    /// avoiding <see cref="Schema"/> allocation and enabling single-pass SIMD offset-tape deserialization.
    /// Returns <c>-1</c> if this codec does not override the fast path.
    /// </summary>
    /// <param name="input">The full UTF-8 AXON byte span.</param>
    /// <param name="pos">Current byte offset in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="delimiter">Active ASCII delimiter byte.</param>
    /// <param name="expectedRowCount">Declared row count from the block header, or <c>-1</c>.</param>
    /// <param name="nullableMask">64-bit column nullability mask.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="firstOnly"><c>true</c> to stop after reading the first row.</param>
    /// <param name="result">Destination list to populate.</param>
    /// <param name="scratch">Optional reusable UTF-8 unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows read, or <c>-1</c> when unsupported.</returns>
    [SuppressMessage("Design", "MA0016:Prefer using collection abstraction instead of implementation", Justification = "Concrete List<T> enables CollectionsMarshal.SetCount and AsSpan fast-path population.")]
#pragma warning disable S107 // Public source-generator virtual fast-path contract passes ref spans directly.
    public virtual int ReadRowsUtf8Fast(
        ReadOnlySpan<byte> input,
        ref int pos,
        byte delimiter,
        int expectedRowCount,
        ulong nullableMask,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache) => -1;
#pragma warning restore S107

    /// <summary>
    /// Fast-path native UTF-8 block reader from caller-owned <see cref="ReadOnlyMemory{T}"/>
    /// invoked when the compact header matched the canonical schema byte-for-byte.
    /// Returns <c>-1</c> if this codec does not override the fast path.
    /// </summary>
    /// <param name="input">The full caller-owned UTF-8 AXON memory.</param>
    /// <param name="pos">Current byte offset in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="delimiter">Active ASCII delimiter byte.</param>
    /// <param name="expectedRowCount">Declared row count from the block header, or <c>-1</c>.</param>
    /// <param name="nullableMask">64-bit column nullability mask.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="firstOnly"><c>true</c> to stop after reading the first row.</param>
    /// <param name="result">Destination list to populate.</param>
    /// <param name="scratch">Optional reusable UTF-8 unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows read, or <c>-1</c> when unsupported.</returns>
    [SuppressMessage("Design", "MA0016:Prefer using collection abstraction instead of implementation", Justification = "Concrete List<T> enables CollectionsMarshal.SetCount and AsSpan fast-path population.")]
#pragma warning disable S107 // Public source-generator virtual fast-path contract passes memory directly.
    public virtual int ReadRowsUtf8Fast(
        ReadOnlyMemory<byte> input,
        ref int pos,
        byte delimiter,
        int expectedRowCount,
        ulong nullableMask,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref byte[]? scratch,
        AxonStringCache? stringCache) => -1;
#pragma warning restore S107

    /// <summary>
    /// Zero-GC native UTF-8 block reader writing directly into a caller-owned <see cref="Span{T}"/>
    /// from <see cref="ReadOnlyMemory{T}"/> when the header matches canonical column order.
    /// Returns <c>-1</c> if this codec does not override the direct span fast path.
    /// </summary>
    /// <param name="input">The full caller-owned UTF-8 AXON memory.</param>
    /// <param name="pos">Current byte offset in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="delimiter">Active ASCII delimiter byte.</param>
    /// <param name="nullableMask">64-bit column nullability mask.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="destination">Destination span receiving deserialized values.</param>
    /// <param name="scratch">Optional reusable UTF-8 unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows written into <paramref name="destination"/>, or <c>-1</c> when unsupported.</returns>
#pragma warning disable S107 // Public source-generator virtual zero-GC span contract passes parameters directly.
    public virtual int ReadRowsUtf8ToSpan(
        ReadOnlyMemory<byte> input,
        ref int pos,
        byte delimiter,
        ulong nullableMask,
        bool strict,
        Span<T> destination,
        ref byte[]? scratch,
        AxonStringCache? stringCache) => -1;
#pragma warning restore S107

    /// <summary>
    /// Zero-GC native UTF-8 block reader writing directly into a caller-owned <see cref="Span{T}"/>
    /// from <see cref="ReadOnlySpan{T}"/> when the header matches canonical column order.
    /// Returns <c>-1</c> if this codec does not override the direct span fast path.
    /// </summary>
    /// <param name="input">The full UTF-8 AXON byte span.</param>
    /// <param name="pos">Current byte offset in <paramref name="input"/>; advanced past the block terminator.</param>
    /// <param name="delimiter">Active ASCII delimiter byte.</param>
    /// <param name="nullableMask">64-bit column nullability mask.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <param name="destination">Destination span receiving deserialized values.</param>
    /// <param name="scratch">Optional reusable UTF-8 unescape scratch buffer.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    /// <returns>The number of rows written into <paramref name="destination"/>, or <c>-1</c> when unsupported.</returns>
#pragma warning disable S107 // Public source-generator virtual zero-GC span contract passes parameters directly.
    public virtual int ReadRowsUtf8ToSpan(
        ReadOnlySpan<byte> input,
        ref int pos,
        byte delimiter,
        ulong nullableMask,
        bool strict,
        Span<T> destination,
        ref byte[]? scratch,
        AxonStringCache? stringCache) => -1;
#pragma warning restore S107

    /// <summary>
    /// Writes an AXON Binary v3 columnar body for <paramref name="items"/> directly into <paramref name="buffer"/>
    /// without reflection or dynamic delegates.
    /// </summary>
    /// <param name="buffer">Destination byte buffer positioned immediately after the 2-byte v3 frame header.</param>
    /// <param name="items">Contiguous span of items to encode.</param>
    /// <returns><c>true</c> if any row in <paramref name="items"/> was <c>null</c> (and a row validity bitmap was written); otherwise <c>false</c>.</returns>
    public virtual bool WriteBinaryV3Columnar(AxonUtf8Buffer buffer, ReadOnlySpan<T> items) =>
        throw new NotSupportedException($"Native Binary v3 columnar writing is not supported by {GetType().Name}.");

    /// <summary>
    /// Attempts to decode an AXON Binary v3 columnar body directly into a <see cref="List{T}"/> without reflection.
    /// Returns <c>false</c> if the payload requires runtime cross-type coercion (e.g., schema evolution widening).
    /// </summary>
    /// <param name="bodyMemory">Caller-owned body memory for zero-copy <see cref="Utf8String"/> slicing, or empty when decoding from a span.</param>
    /// <param name="bodySpan">The uncompressed Binary v3 body bytes.</param>
    /// <param name="hasRowNulls">Whether a row-null bitmap precedes column payloads.</param>
    /// <param name="result">The decoded list when this method returns <c>true</c>.</param>
    /// <returns><c>true</c> if decoded successfully; otherwise <c>false</c>.</returns>
    [SuppressMessage("Design", "MA0016:Prefer using collection abstraction instead of implementation", Justification = "Concrete List<T> enables CollectionsMarshal.SetCount and AsSpan fast-path population.")]
    public virtual bool TryReadBinaryV3Columnar(
        ReadOnlyMemory<byte> bodyMemory,
        ReadOnlySpan<byte> bodySpan,
        bool hasRowNulls,
        [NotNullWhen(true)] out List<T>? result)
    {
        result = null;
        return false;
    }

    /// <summary>
    /// Attempts to decode an AXON Binary v3 columnar body directly into a caller-owned <see cref="Span{T}"/>
    /// with zero managed heap allocations when targeting structs.
    /// Returns the number of rows written, or <c>-1</c> if unsupported, destination is smaller than row count,
    /// or cross-type coercion is required.
    /// </summary>
    /// <param name="bodyMemory">Caller-owned body memory for zero-copy <see cref="Utf8String"/> slicing, or empty when decoding from a span.</param>
    /// <param name="bodySpan">The uncompressed Binary v3 body bytes.</param>
    /// <param name="hasRowNulls">Whether a row-null bitmap precedes column payloads.</param>
    /// <param name="destination">Pre-allocated destination span.</param>
    /// <returns>The number of rows written, or <c>-1</c> when fallback is required.</returns>
    public virtual int TryReadBinaryV3ColumnarToSpan(
        ReadOnlyMemory<byte> bodyMemory,
        ReadOnlySpan<byte> bodySpan,
        bool hasRowNulls,
        Span<T> destination) => -1;

    /// <summary>
    /// Computes a 64-bit bitmask indicating which schema columns (indices 0..63) allow <c>null</c> values.
    /// </summary>
    /// <param name="schema">The parsed AXON schema.</param>
    /// <returns>A bitmask where bit <c>i</c> is set if <c>schema.Fields[i].IsNullable</c> is <c>true</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static ulong ComputeNullableMask(Schema schema)
    {
        var fields = schema.Fields;
        var limit = Math.Min(fields.Length, 64);
        ulong mask = 0;
        for (var i = 0; i < limit; i++)
        {
            if (fields[i].IsNullable)
            {
                mask |= 1UL << i;
            }
        }

        return mask;
    }

    /// <summary>
    /// Helper used by source-generated and runtime codecs to compute column maps against known CLR and custom field names.
    /// </summary>
    /// <param name="schema">The parsed schema.</param>
    /// <param name="canonicalNames">The ordered canonical field names (honoring <see cref="AxonPropertyNameAttribute"/>).</param>
    /// <param name="clrNames">The ordered CLR property names.</param>
    /// <returns><c>null</c> when the schema matches exact canonical order; otherwise the column map.</returns>
    protected static int[]? ComputeColumnMap(Schema schema, string[] canonicalNames, string[] clrNames)
    {
        var fields = schema.Fields;
        var count = fields.Length;
        var exact = count == canonicalNames.Length;

        if (exact)
        {
            for (var i = 0; i < count; i++)
            {
                if (!string.Equals(fields[i].Name, canonicalNames[i], StringComparison.Ordinal))
                {
                    exact = false;
                    break;
                }
            }

            if (exact)
            {
                return null;
            }
        }

        var map = new int[count];
        for (var i = 0; i < count; i++)
        {
            map[i] = FindFieldOrdinal(fields[i].Name, canonicalNames, clrNames);
        }

        return map;
    }

    private static int FindFieldOrdinal(string incomingName, string[] canonicalNames, string[] clrNames)
    {
        for (var j = 0; j < canonicalNames.Length; j++)
        {
            if (string.Equals(incomingName, canonicalNames[j], StringComparison.Ordinal))
            {
                return j;
            }
        }

        for (var j = 0; j < canonicalNames.Length; j++)
        {
            if (string.Equals(incomingName, canonicalNames[j], StringComparison.OrdinalIgnoreCase)
                || string.Equals(incomingName, clrNames[j], StringComparison.OrdinalIgnoreCase)
                || string.Equals(incomingName, AxonNamingHelper.ConvertName(clrNames[j], AxonNamingPolicy.SnakeCase), StringComparison.OrdinalIgnoreCase))
            {
                return j;
            }
        }

        return -1;
    }
}
