#pragma warning disable CC0001
#pragma warning disable CC0105
#pragma warning disable CC0120

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Axon;

/// <summary>
/// Ultra-fast AXON parser supporting compact, ultra-compact, time-series, and legacy <c>@schema/@data</c> formats.
/// </summary>
public static class AxonParser
{
    private static readonly SearchValues<char> LineBreak = SearchValues.Create("\r\n");

    /// <summary>
    /// Parses an AXON string into schemas and data blocks.
    /// </summary>
    /// <param name="input">The AXON input string.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed schemas and data blocks.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static (List<Schema> Schemas, List<DataBlock> DataBlocks) Parse(string input, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        return Parse(input.AsSpan(), strict);
    }

    /// <summary>
    /// Parses an AXON character span into schemas and data blocks.
    /// </summary>
    /// <param name="input">The AXON input span.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed schemas and data blocks.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SkipLocalsInit]
    public static (List<Schema> Schemas, List<DataBlock> DataBlocks) Parse(ReadOnlySpan<char> input, bool strict = false)
    {
        var schemas = new List<Schema>(4);
        var dataBlocks = new List<DataBlock>(4);
        Dictionary<string, Schema>? legacySchemas = null;
        char[]? scratch = null;

        try
        {
            var pos = 0;
            var len = input.Length;

            while (pos < len)
            {
                var line = ReadNextRawLine(input, ref pos);
                var trimmed = line.Trim();
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                var first = trimmed[0];
                if (first == '`')
                {
                    ParseCompactBlock(input, ref pos, trimmed, strict, ref scratch, out var schema, out var dataBlock);
                    schemas.Add(schema);
                    dataBlocks.Add(dataBlock);
                }
                else if (first == '@')
                {
                    ParseLegacyDirective(input, ref pos, trimmed, strict, ref scratch, schemas, dataBlocks, ref legacySchemas);
                }
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<char>.Shared.Return(scratch);
            }
        }

        return (schemas, dataBlocks);
    }

    /// <summary>
    /// Parses UTF-8 encoded AXON bytes into schemas and data blocks.
    /// </summary>
    /// <param name="utf8Input">The UTF-8 encoded AXON payload.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed schemas and data blocks.</returns>
    public static (List<Schema> Schemas, List<DataBlock> DataBlocks) Parse(ReadOnlySpan<byte> utf8Input, bool strict = false)
    {
        if (utf8Input.IsEmpty)
        {
            return ([], []);
        }

        var charCount = Encoding.UTF8.GetCharCount(utf8Input);
        var rented = ArrayPool<char>.Shared.Rent(charCount);
        try
        {
            var written = Encoding.UTF8.GetChars(utf8Input, rented);
            return Parse(rented.AsSpan(0, written), strict);
        }
        finally
        {
            ArrayPool<char>.Shared.Return(rented);
        }
    }

    /// <summary>
    /// Streams parsed rows to a callback without allocating intermediate <see cref="DataBlock"/> rows.
    /// </summary>
    /// <param name="input">The AXON input string.</param>
    /// <param name="callback">The callback invoked for each parsed row.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void ParseWithCallback(string input, RowCallback callback, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(callback);
        ParseWithCallback(input.AsSpan(), callback, strict);
    }

    /// <summary>
    /// Streams parsed rows from a character span to a callback without allocating intermediate <see cref="DataBlock"/> rows.
    /// </summary>
    /// <param name="input">The AXON input span.</param>
    /// <param name="callback">The callback invoked for each parsed row.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    [SkipLocalsInit]
    public static void ParseWithCallback(ReadOnlySpan<char> input, RowCallback callback, bool strict = false)
    {
        ArgumentNullException.ThrowIfNull(callback);

        Dictionary<string, Schema>? legacySchemas = null;
        char[]? scratch = null;
        var pos = 0;
        var len = input.Length;

        try
        {
            while (pos < len)
            {
                var line = ReadNextRawLine(input, ref pos);
                var trimmed = line.Trim();
                if (trimmed.IsEmpty)
                {
                    continue;
                }

                if (trimmed[0] == '`')
                {
                    var schema = ParseCompactHeader(trimmed, strict);
                    StreamBlockRows(input, ref pos, schema, isLegacy: false, callback, strict, ref scratch);
                }
                else if (trimmed[0] == '@')
                {
                    StreamLegacyDirective(input, ref pos, trimmed, callback, strict, ref scratch, ref legacySchemas);
                }
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<char>.Shared.Return(scratch);
            }
        }
    }

    /// <summary>
    /// Counts the number of delimiter-separated fields in a raw row span.
    /// </summary>
    /// <param name="row">The raw row span.</param>
    /// <param name="delimiter">The field delimiter character (defaults to <c>|</c>).</param>
    /// <returns>The number of fields in the row.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static int CountFields(ReadOnlySpan<char> row, char delimiter = '|')
    {
        if (row.IsEmpty)
        {
            return 0;
        }

        var delims = AxonRowReader.GetDelims(delimiter);
        var count = 1;
        var inStr = false;
        var i = 0;
        var len = row.Length;

        while (i < len)
        {
            if (!inStr)
            {
                var next = row[i..].IndexOfAny(delims);
                if (next < 0)
                {
                    break;
                }

                i += next;
            }

            var c = row[i++];
            if (c == '\\')
            {
                if (i < len)
                {
                    i++;
                }
            }
            else if (c == '"')
            {
                inStr = !inStr;
            }
            else if (c == delimiter && !inStr)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// Extracts the raw slice for the field at <paramref name="fieldIndex"/>.
    /// </summary>
    /// <param name="row">The raw row span.</param>
    /// <param name="fieldIndex">The 0-based field index.</param>
    /// <param name="delimiter">The field delimiter character (defaults to <c>|</c>).</param>
    /// <returns>The raw field span, or an empty span if out of range.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
#pragma warning disable S3776 // Hot-path zero-allocation field scanner keeps state machine inline.
    public static ReadOnlySpan<char> GetFieldAt(ReadOnlySpan<char> row, int fieldIndex, char delimiter = '|')
#pragma warning restore S3776
    {
        if (fieldIndex < 0 || row.IsEmpty)
        {
            return [];
        }

        var delims = AxonRowReader.GetDelims(delimiter);
        var cur = 0;
        var start = 0;
        var inStr = false;
        var i = 0;
        var len = row.Length;

        while (i < len)
        {
            if (!inStr)
            {
                var next = row[i..].IndexOfAny(delims);
                if (next < 0)
                {
                    break;
                }

                i += next;
            }

            var c = row[i];
            if (c == '\\')
            {
                i += 2;
                continue;
            }

            if (c == '"')
            {
                inStr = !inStr;
                i++;
                continue;
            }

            if (c == delimiter && !inStr)
            {
                if (cur == fieldIndex)
                {
                    return row[start..i];
                }

                cur++;
                start = i + 1;
            }

            i++;
        }

        return cur == fieldIndex ? row[start..] : [];
    }

    /// <summary>
    /// Advances <paramref name="pos"/> to the next non-empty data row in the current AXON block.
    /// Returns <c>false</c> when the block terminator (<c>~</c> or <c>@end</c>) or end of input is reached.
    /// </summary>
    /// <param name="input">The full AXON character span.</param>
    /// <param name="pos">The current read position, updated past the returned line or terminator.</param>
    /// <param name="isLegacy"><c>true</c> for legacy <c>@data</c>/<c>@end</c> blocks; <c>false</c> for compact <c>~</c> blocks.</param>
    /// <param name="rawLine">The raw row line span without line terminators.</param>
    /// <returns><c>true</c> if a data row was read; <c>false</c> at end of block or end of input.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public static bool TryReadNextBlockRow(ReadOnlySpan<char> input, ref int pos, bool isLegacy, out ReadOnlySpan<char> rawLine)
    {
        var len = input.Length;
        while (pos < len)
        {
            var line = ReadNextRawLine(input, ref pos);
            if (line.IsEmpty)
            {
                continue;
            }

            if (IsBlockEnd(line, isLegacy))
            {
                rawLine = default;
                return false;
            }

            if (char.IsWhiteSpace(line[0]) && line.Trim().IsEmpty)
            {
                continue;
            }

            rawLine = line;
            return true;
        }

        rawLine = default;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ReadOnlySpan<char> ReadNextRawLine(ReadOnlySpan<char> input, ref int pos)
    {
        var remaining = input[pos..];
        var lineEnd = remaining.IndexOfAny(LineBreak);
        if (lineEnd < 0)
        {
            pos = input.Length;
            return remaining;
        }

        var line = remaining[..lineEnd];
        pos += lineEnd + 1;
        if (pos < input.Length && remaining[lineEnd] == '\r' && input[pos] == '\n')
        {
            pos++;
        }

        return line;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsBlockEnd(ReadOnlySpan<char> rawLine, bool isLegacy)
    {
        if (isLegacy)
        {
            var trimmed = rawLine.Trim();
            return trimmed.Equals("@end", StringComparison.Ordinal);
        }

        return rawLine.Length >= 1 && rawLine[0] == '~' && rawLine.Trim().Length == 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static Schema ParseCompactHeader(ReadOnlySpan<char> header, bool strict)
    {
        if (header.Length < 4 || header[0] != '`')
        {
            ThrowBadHeader(header);
        }

        var h = header[1..];
        var bStart = h.IndexOf('[');
        if (bStart <= 0)
        {
            ThrowBadHeader(header);
        }

        var name = h[..bStart].Trim().ToString();
        if (string.IsNullOrWhiteSpace(name))
        {
            ThrowBadHeader(header);
        }

        var bEnd = h[(bStart + 1)..].IndexOf(']');
        if (bEnd < 0)
        {
            ThrowBadHeader(header);
        }

        var bracketSpan = h.Slice(bStart + 1, bEnd);
        ParseBracketMetadata(bracketSpan, header, strict, out var expectedCount, out var delimiter, out var baseDate, out var version);

        var afterBracket = h[(bStart + bEnd + 2)..];
        var pStart = afterBracket.IndexOf('(');
        var cStart = afterBracket.IndexOf('{');
        var ultra = cStart >= 0 && (pStart < 0 || cStart < pStart);
        var fStart = ultra ? cStart : pStart;
        var closeChar = ultra ? '}' : ')';
        var fEnd = fStart >= 0 ? FindMatchingHeaderClose(afterBracket, fStart, closeChar) : -1;

        if (fStart < 0 || fEnd < 0 || fEnd <= fStart)
        {
            ThrowBadHeader(header);
        }

        var fields = ParseHeaderFields(afterBracket[(fStart + 1)..fEnd], header, ultra, version, strict);
        return new Schema(name, fields, expectedCount, delimiter, baseDate, version);
    }

    internal static Schema ParseLegacySchema(ReadOnlySpan<char> input, ref int pos, ReadOnlySpan<char> directiveLine, bool strict)
    {
        var name = directiveLine["@schema".Length..].Trim().ToString();
        if (string.IsNullOrWhiteSpace(name))
        {
            ThrowBadHeader(directiveLine);
        }

        var fields = new List<FieldDefinition>(8);
        var fieldNames = new HashSet<string>(StringComparer.Ordinal);

        while (pos < input.Length)
        {
            var raw = ReadNextRawLine(input, ref pos);
            var trimmed = raw.Trim();
            if (trimmed.IsEmpty)
            {
                continue;
            }

            if (trimmed.Equals("@end", StringComparison.Ordinal))
            {
                break;
            }

            ParseFieldDef(trimmed, ultra: false, version: 1, fields, fieldNames, strict);
        }

        return new Schema(name, fields);
    }

    internal static Schema ResolveLegacyDataHeader(
        ReadOnlySpan<char> directiveLine,
        Dictionary<string, Schema>? legacySchemas,
        bool strict)
    {
        var rest = directiveLine["@data".Length..].Trim();
        var bStart = rest.IndexOf('[');
        string name;
        var expectedCount = -1;
        var delimiter = '|';
        DateTime? baseDate = null;
        var version = 1;

        if (bStart >= 0)
        {
            name = rest[..bStart].Trim().ToString();
            var bEnd = rest[(bStart + 1)..].IndexOf(']');
            if (bEnd < 0)
            {
                ThrowBadHeader(directiveLine);
            }

            var bracketSpan = rest.Slice(bStart + 1, bEnd);
            ParseBracketMetadata(bracketSpan, directiveLine, strict, out expectedCount, out delimiter, out baseDate, out version);
        }
        else
        {
            name = rest.ToString();
        }

        if (legacySchemas is null || !legacySchemas.TryGetValue(name, out var baseSchema))
        {
            throw new AxonParseException($"Unknown schema '{name}' referenced by @data block.");
        }

        return new Schema(baseSchema.Name, baseSchema.Fields, expectedCount, delimiter, baseDate, version);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static object? ParseValueFromResolved(ReadOnlySpan<char> v, FieldDefinition f, DateTime? baseDate, bool strict)
    {
        if (v.IsEmpty)
        {
            return f.Type == AxonType.String ? string.Empty : null;
        }

        return f.Type switch
        {
            AxonType.String => v.ToString(),
            AxonType.Integer => ParseIntegerBoxed(v, f.Name, strict),
            AxonType.Float => ParseFloatBoxed(v, f.Name, strict),
            AxonType.Decimal => ParseDecimalBoxed(v, f.Name, strict),
            AxonType.Boolean => ParseBoolBoxed(v, f.Name, strict),
            AxonType.Timestamp => ParseTimestampBoxed(v, f.Name, baseDate, strict),
            _ => v.ToString(),
        };
    }

#pragma warning disable S3776 // Header bracket/quote scanner keeps escape tracking inline.
    private static int FindMatchingHeaderClose(ReadOnlySpan<char> span, int openIdx, char closeChar)
#pragma warning restore S3776
    {
        var inQuotes = false;
        var bracketDepth = 0;
        var i = openIdx + 1;
        while (i < span.Length)
        {
            var c = span[i];
            if (inQuotes)
            {
                if (c == '\\')
                {
                    i += 2;
                    continue;
                }

                if (c == '"')
                {
                    inQuotes = false;
                }

                i++;
                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == '[')
            {
                bracketDepth++;
            }
            else if (c == ']' && bracketDepth > 0)
            {
                bracketDepth--;
            }
            else if (c == closeChar && bracketDepth == 0)
            {
                return i;
            }

            i++;
        }

        return -1;
    }

    private static List<FieldDefinition> ParseHeaderFields(
        ReadOnlySpan<char> fieldsSpan,
        ReadOnlySpan<char> header,
        bool ultra,
        int version,
        bool strict)
    {
        var fields = new List<FieldDefinition>(8);
        var fieldNames = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        var fLen = fieldsSpan.Length;
        var inQuotes = false;
        var bracketDepth = 0;
        var i = 0;

        while (i <= fLen)
        {
            if (i < fLen && AdvanceHeaderScan(fieldsSpan, ref i, ref inQuotes, ref bracketDepth))
            {
                continue;
            }

            var fd = fieldsSpan[start..i].Trim();
            if (!fd.IsEmpty)
            {
                ParseFieldDef(fd, ultra, version, fields, fieldNames, strict);
            }

            start = i + 1;
            i++;
        }

        if (strict && (fields.Count == 0 || inQuotes || bracketDepth != 0))
        {
            ThrowBadHeader(header);
        }

        return fields;
    }

    private static bool AdvanceHeaderScan(ReadOnlySpan<char> span, ref int i, ref bool inQuotes, ref int bracketDepth)
    {
        var c = span[i];
        if (inQuotes)
        {
            if (c == '\\')
            {
                i += 2;
                return true;
            }

            if (c == '"')
            {
                inQuotes = false;
            }

            i++;
            return true;
        }

        if (c == '"')
        {
            inQuotes = true;
            i++;
            return true;
        }

        if (c == '[')
        {
            bracketDepth++;
            i++;
            return true;
        }

        if (c == ']' && bracketDepth > 0)
        {
            bracketDepth--;
            i++;
            return true;
        }

        if (c == ',' && bracketDepth == 0)
        {
            return false;
        }

        i++;
        return true;
    }

    private static void ParseBracketMetadata(
        ReadOnlySpan<char> bracketSpan,
        ReadOnlySpan<char> fullHeader,
        bool strict,
        out int expectedCount,
        out char delimiter,
        out DateTime? baseDate,
        out int version)
    {
        expectedCount = -1;
        delimiter = '|';
        baseDate = null;
        version = 1;

        if (bracketSpan.IsEmpty)
        {
            return;
        }

        var countSpan = ExtractBaseDate(bracketSpan, fullHeader, strict, out baseDate);
        countSpan = ExtractVersionTag(countSpan, ref delimiter, out version);

        if (!countSpan.IsEmpty)
        {
            var last = countSpan[^1];
            if (last is ',' or '\t' or '|')
            {
                delimiter = last;
                countSpan = countSpan[..^1];
            }
        }

        if (!countSpan.IsEmpty)
        {
            if (AxonFastParsing.TryParseInt32(countSpan, out var count) && count >= 0)
            {
                expectedCount = count;
            }
            else if (strict)
            {
                ThrowBadHeader(fullHeader);
            }
        }
    }

    private static ReadOnlySpan<char> ExtractBaseDate(
        ReadOnlySpan<char> bracketSpan,
        ReadOnlySpan<char> fullHeader,
        bool strict,
        out DateTime? baseDate)
    {
        baseDate = null;
        var atIdx = bracketSpan.IndexOf('@');
        if (atIdx < 0)
        {
            return bracketSpan;
        }

        var dateSpan = bracketSpan[(atIdx + 1)..];
        if (!AxonFastParsing.TryParseBaseDate(dateSpan, out var parsedDate))
        {
            if (strict)
            {
                ThrowBadHeader(fullHeader);
            }
        }
        else
        {
            baseDate = parsedDate;
        }

        return bracketSpan[..atIdx];
    }

    private static ReadOnlySpan<char> ExtractVersionTag(ReadOnlySpan<char> span, scoped ref char delimiter, out int version)
    {
        version = 1;
        if (span.Length < 2)
        {
            return span;
        }

        var work = span;
        var trailingDelim = '\0';
        if (work.Length >= 3 && work[^1] is ',' or '|' or '\t')
        {
            var beforeDelim = work[..^1];
            if (EndsWithV2Token(beforeDelim))
            {
                trailingDelim = work[^1];
                work = beforeDelim;
            }
        }

        if (!EndsWithV2Token(work))
        {
            return span;
        }

        version = 2;
        if (trailingDelim != '\0')
        {
            delimiter = trailingDelim;
        }

        work = work[..^2];
        if (!work.IsEmpty && work[^1] == ';')
        {
            work = work[..^1];
        }

        return work;
    }

    private static bool EndsWithV2Token(ReadOnlySpan<char> span)
    {
        if (span.Length < 2 || (span[^2] != 'v' && span[^2] != 'V') || span[^1] != '2')
        {
            return false;
        }

        return span.Length == 2 || span[^3] is ',' or '|' or '\t' or ';';
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ParseCompactBlock(
        ReadOnlySpan<char> input,
        ref int pos,
        ReadOnlySpan<char> header,
        bool strict,
        ref char[]? scratch,
        out Schema schema,
        out DataBlock dataBlock)
    {
        schema = ParseCompactHeader(header, strict);
        dataBlock = new DataBlock(schema);
        ParseBlockRows(input, ref pos, schema, dataBlock, isLegacy: false, strict, ref scratch);
    }

#pragma warning disable S107 // Internal parser state helper passes ref cursors without heap allocation.
    private static void ParseLegacyDirective(
        ReadOnlySpan<char> input,
        ref int pos,
        ReadOnlySpan<char> trimmed,
        bool strict,
        ref char[]? scratch,
        List<Schema> schemas,
        List<DataBlock> dataBlocks,
        ref Dictionary<string, Schema>? legacySchemas)
#pragma warning restore S107
    {
        if (trimmed.StartsWith("@schema", StringComparison.Ordinal) && (trimmed.Length == 7 || char.IsWhiteSpace(trimmed[7])))
        {
            var schema = ParseLegacySchema(input, ref pos, trimmed, strict);
            schemas.Add(schema);
            legacySchemas ??= new Dictionary<string, Schema>(StringComparer.Ordinal);
            legacySchemas[schema.Name] = schema;
        }
        else if (trimmed.StartsWith("@data", StringComparison.Ordinal) && (trimmed.Length == 5 || char.IsWhiteSpace(trimmed[5])))
        {
            var schema = ResolveLegacyDataHeader(trimmed, legacySchemas, strict);
            var block = new DataBlock(schema);
            ParseBlockRows(input, ref pos, schema, block, isLegacy: true, strict, ref scratch);
            dataBlocks.Add(block);
        }
    }

    private static void StreamLegacyDirective(
        ReadOnlySpan<char> input,
        ref int pos,
        ReadOnlySpan<char> trimmed,
        RowCallback callback,
        bool strict,
        ref char[]? scratch,
        ref Dictionary<string, Schema>? legacySchemas)
    {
        if (trimmed.StartsWith("@schema", StringComparison.Ordinal) && (trimmed.Length == 7 || char.IsWhiteSpace(trimmed[7])))
        {
            var schema = ParseLegacySchema(input, ref pos, trimmed, strict);
            legacySchemas ??= new Dictionary<string, Schema>(StringComparer.Ordinal);
            legacySchemas[schema.Name] = schema;
        }
        else if (trimmed.StartsWith("@data", StringComparison.Ordinal) && (trimmed.Length == 5 || char.IsWhiteSpace(trimmed[5])))
        {
            var schema = ResolveLegacyDataHeader(trimmed, legacySchemas, strict);
            StreamBlockRows(input, ref pos, schema, isLegacy: true, callback, strict, ref scratch);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void ParseBlockRows(
        ReadOnlySpan<char> input,
        ref int pos,
        Schema schema,
        DataBlock dataBlock,
        bool isLegacy,
        bool strict,
        ref char[]? scratch)
    {
        if (schema.HasV2Features)
        {
            AxonV2Decoder.ParseV2BlockRows(input, ref pos, schema, dataBlock, isLegacy, strict, ref scratch);
            return;
        }

        var fields = schema.Fields;
        var delimiter = schema.Delimiter;
        var baseDate = schema.BaseDate;
        var rowCount = 0;

        while (pos < input.Length)
        {
            var rawLine = ReadNextRawLine(input, ref pos);
            if (rawLine.IsEmpty)
            {
                continue;
            }

            if (IsBlockEnd(rawLine, isLegacy))
            {
                break;
            }

            // Skip pure-whitespace separator lines only if not a single-string-column block where quotes aren't used
            if (rawLine.Trim().IsEmpty)
            {
                continue;
            }

            dataBlock.AddRow(ParseRow(rawLine, fields, delimiter, baseDate, strict, ref scratch));
            rowCount++;
        }

        if (strict && schema.ExpectedRowCount >= 0 && rowCount != schema.ExpectedRowCount)
        {
            throw new AxonParseException(
                $"Row count mismatch for '{schema.Name}': declared {schema.ExpectedRowCount}, actual {rowCount}.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void StreamBlockRows(
        ReadOnlySpan<char> input,
        ref int pos,
        Schema schema,
        bool isLegacy,
        RowCallback callback,
        bool strict,
        ref char[]? scratch)
    {
        var fields = schema.Fields;
        var delimiter = schema.Delimiter;
        var baseDate = schema.BaseDate;
        var rowIdx = 0;

        while (pos < input.Length)
        {
            var rawLine = ReadNextRawLine(input, ref pos);
            if (rawLine.IsEmpty)
            {
                continue;
            }

            if (IsBlockEnd(rawLine, isLegacy))
            {
                break;
            }

            if (rawLine.Trim().IsEmpty)
            {
                continue;
            }

            if (strict)
            {
                ValidateRowStrict(rawLine, fields, delimiter, baseDate, ref scratch);
            }

            callback?.Invoke(schema, rowIdx++, rawLine);
        }

        if (strict && schema.ExpectedRowCount >= 0 && rowIdx != schema.ExpectedRowCount)
        {
            throw new AxonParseException(
                $"Row count mismatch for '{schema.Name}': declared {schema.ExpectedRowCount}, actual {rowIdx}.");
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static object?[] ParseRow(
        ReadOnlySpan<char> line,
        FieldDefinition[] fields,
        char delimiter,
        DateTime? baseDate,
        bool strict,
        ref char[]? scratch)
    {
        var fieldCount = fields.Length;
        var row = new object?[fieldCount];
        var reader = new AxonRowReader(line, delimiter, scratch);
        var fi = 0;

        while (fi < fieldCount && reader.TryReadNext(out var span, out var quoted, strict))
        {
            row[fi] = ParseValue(span, quoted, fields[fi], baseDate, strict);
            fi++;
        }

        scratch = reader.ScratchBuffer;

        if (strict)
        {
            if (fi < fieldCount)
            {
                throw new AxonParseException($"Row has too few fields (expected {fieldCount}, got {fi}): {line.ToString()}");
            }

            reader.EnsureEndOfRow(fieldCount, strict: true);
        }

        return row;
    }

    private static void ValidateRowStrict(
        ReadOnlySpan<char> line,
        FieldDefinition[] fields,
        char delimiter,
        DateTime? baseDate,
        ref char[]? scratch)
    {
        var fieldCount = fields.Length;
        var reader = new AxonRowReader(line, delimiter, scratch);
        var fi = 0;

        while (fi < fieldCount && reader.TryReadNext(out var span, out var quoted, strict: true))
        {
            _ = ParseValue(span, quoted, fields[fi], baseDate, strict: true);
            fi++;
        }

        scratch = reader.ScratchBuffer;

        if (fi < fieldCount)
        {
            throw new AxonParseException($"Row has too few fields (expected {fieldCount}, got {fi}): {line.ToString()}");
        }

        reader.EnsureEndOfRow(fieldCount, strict: true);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object? ParseValue(ReadOnlySpan<char> v, bool quoted, FieldDefinition f, DateTime? baseDate, bool strict)
    {
        if (!quoted && v.Length == 1 && v[0] == '_')
        {
            if (strict && !f.IsNullable)
            {
                ThrowNonNullable(f.Name);
            }

            return null;
        }

        if (v.IsEmpty)
        {
            if (strict && f.Type != AxonType.String && !f.IsNullable)
            {
                ThrowNonNullable(f.Name);
            }

            return f.Type == AxonType.String ? string.Empty : null;
        }

        return f.Type switch
        {
            AxonType.String => v.ToString(),
            AxonType.Integer => ParseIntegerBoxed(v, f.Name, strict),
            AxonType.Float => ParseFloatBoxed(v, f.Name, strict),
            AxonType.Decimal => ParseDecimalBoxed(v, f.Name, strict),
            AxonType.Boolean => ParseBoolBoxed(v, f.Name, strict),
            AxonType.Timestamp => ParseTimestampBoxed(v, f.Name, baseDate, strict),
            _ => v.ToString(),
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ParseIntegerBoxed(ReadOnlySpan<char> v, string fieldName, bool strict)
    {
        if (AxonFastParsing.TryParseInt64(v, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidField(v, fieldName, AxonType.Integer);
        }

        return 0L;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ParseFloatBoxed(ReadOnlySpan<char> v, string fieldName, bool strict)
    {
        if (AxonFastParsing.TryParseDouble(v, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidField(v, fieldName, AxonType.Float);
        }

        return 0.0;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ParseDecimalBoxed(ReadOnlySpan<char> v, string fieldName, bool strict)
    {
        if (AxonFastParsing.TryParseDecimal(v, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidField(v, fieldName, AxonType.Decimal);
        }

        return 0m;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ParseBoolBoxed(ReadOnlySpan<char> v, string fieldName, bool strict)
    {
        if (AxonFastParsing.TryParseBoolean(v, strict, out var value))
        {
            return value;
        }

        ThrowInvalidField(v, fieldName, AxonType.Boolean);
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static object ParseTimestampBoxed(ReadOnlySpan<char> v, string fieldName, DateTime? baseDate, bool strict)
    {
        if (AxonFastParsing.TryParseTimestamp(v, baseDate, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidField(v, fieldName, AxonType.Timestamp);
        }

        return default(DateTime);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ParseFieldDef(
        ReadOnlySpan<char> fd,
        bool ultra,
        int version,
        List<FieldDefinition> fields,
        HashSet<string> fieldNames,
        bool strict)
    {
        if (version < 2 && fd.IndexOfAny("=[") < 0 && fd.IndexOf('+') < 0)
        {
            ParseV1FieldDef(fd, ultra, fields, fieldNames, strict);
            return;
        }

        ParseV2FieldDef(fd, ultra, fields, fieldNames, strict);
    }

    private static void ParseV1FieldDef(
        ReadOnlySpan<char> fd,
        bool ultra,
        List<FieldDefinition> fields,
        HashSet<string> fieldNames,
        bool strict)
    {
        var colon = fd.IndexOf(':');
        if (colon > 0)
        {
            var fn = fd[..colon].Trim().ToString();
            if (!fieldNames.Add(fn))
            {
                throw new AxonParseException($"Duplicate field name: {fn}");
            }

            var ts = fd[(colon + 1)..].Trim();
            if (ts.IsEmpty)
            {
                ThrowBadFieldDefinition(fd);
            }

            var nullable = ts[^1] == '?';
            if (nullable)
            {
                ts = ts[..^1];
            }

            fields.Add(new FieldDefinition(fn, ParseType(ts), nullable));
        }
        else if (ultra)
        {
            var fieldName = fd.ToString();
            if (!fieldNames.Add(fieldName))
            {
                throw new AxonParseException($"Duplicate field name: {fieldName}");
            }

            fields.Add(new FieldDefinition(fieldName, AxonType.String, true));
        }
        else if (strict)
        {
            ThrowBadFieldDefinition(fd);
        }
    }

    private static void ParseV2FieldDef(
        ReadOnlySpan<char> fd,
        bool ultra,
        List<FieldDefinition> fields,
        HashSet<string> fieldNames,
        bool strict)
    {
        var idx = 0;
        var len = fd.Length;
        while (idx < len && fd[idx] is not (':' or '?' or '[' or '='))
        {
            idx++;
        }

        var fieldName = fd[..idx].Trim().ToString();
        if (string.IsNullOrWhiteSpace(fieldName))
        {
            ThrowBadFieldDefinition(fd);
        }

        if (!fieldNames.Add(fieldName))
        {
            throw new AxonParseException($"Duplicate field name: {fieldName}");
        }

        var type = AxonType.String;
        var isNullable = ultra;
        var isDelta = false;
        ParseV2TypeModifiers(fd, ref idx, ref type, ref isNullable, ref isDelta, strict);

        string[]? dict = null;
        if (idx < len && fd[idx] == '[')
        {
            dict = ParseHeaderDictionary(fd, ref idx, type, strict);
            if (idx < len && fd[idx] == '?')
            {
                isNullable = true;
                idx++;
            }
        }

        var hasDefault = false;
        string? defaultRaw = null;
        if (idx < len && fd[idx] == '=')
        {
            hasDefault = true;
            defaultRaw = ParseHeaderDefaultToken(fd[(idx + 1)..].Trim(), strict);
            idx = len;
        }

        if (idx < len && !fd[idx..].Trim().IsEmpty && strict)
        {
            ThrowBadFieldDefinition(fd);
        }

        fields.Add(new FieldDefinition(fieldName, type, isNullable, hasDefault, defaultRaw, dict, isDelta));
    }

#pragma warning disable S3776 // Compact v2 header modifier parser handles all type/nullable/delta tokens inline.
    private static void ParseV2TypeModifiers(
        ReadOnlySpan<char> fd,
        ref int idx,
        ref AxonType type,
        ref bool isNullable,
        ref bool isDelta,
        bool strict)
#pragma warning restore S3776
    {
        var len = fd.Length;
        if (idx < len && fd[idx] == ':')
        {
            idx++;
            if (idx >= len)
            {
                ThrowBadFieldDefinition(fd);
            }

            type = ParseType(fd.Slice(idx, 1));
            idx++;
            if (idx < len && fd[idx] == '+')
            {
                isDelta = true;
                idx++;
            }

            if (idx < len && fd[idx] == '?')
            {
                isNullable = true;
                idx++;
            }

            if (idx < len && fd[idx] == '+')
            {
                isDelta = true;
                idx++;
            }

            if (isDelta && strict && type is not (AxonType.Integer or AxonType.Timestamp))
            {
                ThrowBadFieldDefinition(fd);
            }

            return;
        }

        if (idx < len && fd[idx] == '?')
        {
            isNullable = true;
            idx++;
        }
    }

    private static string[] ParseHeaderDictionary(ReadOnlySpan<char> fd, ref int idx, AxonType type, bool strict)
    {
        if (strict && type != AxonType.String)
        {
            ThrowBadFieldDefinition(fd);
        }

        var closeIdx = FindMatchingHeaderClose(fd, idx, ']');
        if (closeIdx < 0)
        {
            ThrowBadFieldDefinition(fd);
        }

        var inner = fd[(idx + 1)..closeIdx];
        idx = closeIdx + 1;
        var entries = new List<string>(8);
        var start = 0;
        var inQuotes = false;
        var bracketDepth = 0;
        var i = 0;

        while (i <= inner.Length)
        {
            if (i < inner.Length && AdvanceHeaderScan(inner, ref i, ref inQuotes, ref bracketDepth))
            {
                continue;
            }

            var item = inner[start..i].Trim();
            entries.Add(ParseHeaderLiteralString(item, strict));
            start = i + 1;
            i++;
        }

        if (strict && (entries.Count == 0 || inQuotes))
        {
            ThrowBadFieldDefinition(fd);
        }

        return [.. entries];
    }

    private static string? ParseHeaderDefaultToken(ReadOnlySpan<char> token, bool strict)
    {
        if (token.Length == 1 && token[0] == '_')
        {
            return null;
        }

        return ParseHeaderLiteralString(token, strict);
    }

#pragma warning disable S3776 // Header literal unescaping handles quoted escape sequences inline.
    private static string ParseHeaderLiteralString(ReadOnlySpan<char> token, bool strict)
#pragma warning restore S3776
    {
        if (token.IsEmpty || token[0] != '"')
        {
            return token.ToString();
        }

        if (token.Length < 2 || token[^1] != '"')
        {
            if (strict)
            {
                ThrowBadFieldDefinition(token);
            }

            return token[1..].ToString();
        }

        var inner = token[1..^1];
        if (inner.IndexOfAny("\\\"") < 0)
        {
            return inner.ToString();
        }

        var sb = new StringBuilder(inner.Length);
        var i = 0;
        while (i < inner.Length)
        {
            var c = inner[i];
            if (c == '\\' && i + 1 < inner.Length)
            {
                sb.Append(inner[i + 1] switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '\\' => '\\',
                    '"' => '"',
                    var other => other,
                });
                i += 2;
            }
            else if (c == '"' && i + 1 < inner.Length && inner[i + 1] == '"')
            {
                sb.Append('"');
                i += 2;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }

        return sb.ToString();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static AxonType ParseType(ReadOnlySpan<char> t) => t.Length == 1
        ? t[0] switch
        {
            'S' or 's' => AxonType.String,
            'I' or 'i' => AxonType.Integer,
            'F' or 'f' => AxonType.Float,
            'D' or 'd' => AxonType.Decimal,
            'B' or 'b' => AxonType.Boolean,
            'T' or 't' => AxonType.Timestamp,
            _ => ThrowUnknownType(t),
        }
        : ThrowUnknownType(t);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBadHeader(ReadOnlySpan<char> header) =>
        throw new AxonParseException($"Bad header: {header.ToString()}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowBadFieldDefinition(ReadOnlySpan<char> fd) =>
        throw new AxonParseException($"Bad field definition: {fd.ToString()}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static AxonType ThrowUnknownType(ReadOnlySpan<char> t) =>
        throw new AxonParseException($"Unknown type: {t.ToString()}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNonNullable(string fieldName) =>
        throw new AxonParseException($"Field '{fieldName}' is not nullable.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidField(ReadOnlySpan<char> v, string fieldName, AxonType type) =>
        throw new AxonParseException($"Invalid value '{v.ToString()}' for field '{fieldName}' ({type}).");
}
