using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Axon;

/// <summary>
/// Compresses AXON blocks into AXON v2.0 wire format (explicit <c>v2</c> header marker, auto-inferred
/// column defaults, <c>^</c> repeat-previous-row markers, <c>I+</c>/<c>T+</c> delta encoding,
/// multi-column <c>@base</c> timestamps, omitted <c>:S</c>, trailing default omission, and
/// low-cardinality header string dictionaries).
/// </summary>
internal static class AxonV2Encoder
{
    private const int MinRowsForDefaults = 3;
    private const int MinRowsForDelta = 3;
    private const int MinRowsForDictionary = 20;
    private const int MaxDictionaryEntries = 16;
    private const long MaxTimestampDeltaSeconds = 10_000_000L;

    public static void WriteCompactSpan<T>(
        AxonCharBuffer output,
        ReadOnlySpan<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName)
    {
        var headerSuffix = typeInfo.GetFieldsHeaderSuffix(options.PropertyNamingPolicy);
        var delim = (char)options.Delimiter;
        if (items.IsEmpty)
        {
            CompressRawBlock(output, blockName, headerSuffix.AsSpan(), [], 0, options);
            return;
        }

        using var rawRows = new AxonCharBuffer(Math.Max(256, items.Length * typeInfo.FieldCount * 12))
        {
            UseHexFloat = options.UseHexFloat,
        };
        typeInfo.WriteRows(rawRows, items, delim);
        CompressRawBlock(output, blockName, headerSuffix.AsSpan(), rawRows.WrittenSpan, items.Length, options);
    }

    public static void WriteCompactList<T>(
        AxonCharBuffer output,
        IReadOnlyList<T> items,
        AxonTypeInfo<T> typeInfo,
        AxonSerializerOptions options,
        string blockName)
    {
        var headerSuffix = typeInfo.GetFieldsHeaderSuffix(options.PropertyNamingPolicy);
        var delim = (char)options.Delimiter;
        var count = items.Count;
        if (count == 0)
        {
            CompressRawBlock(output, blockName, headerSuffix.AsSpan(), [], 0, options);
            return;
        }

        using var rawRows = new AxonCharBuffer(Math.Max(256, count * typeInfo.FieldCount * 12))
        {
            UseHexFloat = options.UseHexFloat,
        };
        for (var i = 0; i < count; i++)
        {
            typeInfo.WriteRow(rawRows, items[i], delim);
            rawRows.WriteChar('\n');
        }

        CompressRawBlock(output, blockName, headerSuffix.AsSpan(), rawRows.WrittenSpan, count, options);
    }

    public static void CompressRawBlock(
        AxonCharBuffer output,
        string blockName,
        ReadOnlySpan<char> headerSuffix,
        ReadOnlySpan<char> rawRowsBody,
        int rowCount,
        AxonSerializerOptions options)
    {
        var baseFields = ParseSuffixFields(headerSuffix);
        var colCount = baseFields.Length;
        var delim = (char)options.Delimiter;

        if (rowCount == 0 || colCount == 0)
        {
            var emptyPlans = CreateEmptyPlans(baseFields);
            WriteV2Header(output, blockName, rowCount, delim, baseDate: null, emptyPlans, options);
            output.WriteChar('~');
            return;
        }

        var totalCells = rowCount * colCount;
        var cellOffsets = ArrayPool<int>.Shared.Rent(totalCells);
        var cellLens = ArrayPool<int>.Shared.Rent(totalCells);
        using var arena = new AxonCharBuffer(Math.Max(256, rawRowsBody.Length));

        try
        {
            var actualRows = ExtractCellMatrix(rawRowsBody, delim, rowCount, colCount, arena, cellOffsets, cellLens);
            var arenaSpan = arena.WrittenSpan;
            var baseDate = options.EnableMultiColumnTimestamps
                ? FindMultiColumnBaseDate(baseFields, arenaSpan, cellOffsets, cellLens, actualRows)
                : null;

            var plans = AnalyzeColumns(baseFields, arenaSpan, cellOffsets, cellLens, actualRows, baseDate, options);
            WriteV2Header(output, blockName, actualRows, delim, baseDate, plans, options);
            WriteV2Rows(output, arenaSpan, cellOffsets, cellLens, actualRows, plans, baseDate, delim, options);
            output.WriteChar('~');
        }
        finally
        {
            ArrayPool<int>.Shared.Return(cellOffsets);
            ArrayPool<int>.Shared.Return(cellLens);
        }
    }

    private static FieldDefinition[] ParseSuffixFields(ReadOnlySpan<char> headerSuffix)
    {
        var pStart = headerSuffix.IndexOf('(');
        var pEnd = headerSuffix.LastIndexOf(')');
        if (pStart < 0 || pEnd <= pStart)
        {
            return [];
        }

        var synthetic = string.Concat("`X[0]", headerSuffix[pStart..(pEnd + 1)]);
        return AxonParser.ParseCompactHeader(synthetic.AsSpan(), strict: false).Fields;
    }

    private static ColumnPlan[] CreateEmptyPlans(FieldDefinition[] fields)
    {
        var plans = new ColumnPlan[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            plans[i] = new ColumnPlan(fields[i]);
        }

        return plans;
    }

    private static int ExtractCellMatrix(
        ReadOnlySpan<char> rawRowsBody,
        char delimiter,
        int expectedRows,
        int colCount,
        AxonCharBuffer arena,
        int[] cellOffsets,
        int[] cellLens)
    {
        char[]? scratch = null;
        var pos = 0;
        var row = 0;

        try
        {
            while (row < expectedRows && AxonParser.TryReadNextBlockRow(rawRowsBody, ref pos, isLegacy: false, out var line))
            {
                var reader = new AxonRowReader(line, delimiter, scratch);
                var rowBase = row * colCount;
                for (var c = 0; c < colCount; c++)
                {
                    var hasVal = reader.TryReadNext(out var span, out var quoted, strict: false);
                    if (!hasVal || (!quoted && span.Length == 1 && span[0] == '_'))
                    {
                        cellOffsets[rowBase + c] = 0;
                        cellLens[rowBase + c] = -1;
                    }
                    else
                    {
                        cellOffsets[rowBase + c] = arena.Length;
                        cellLens[rowBase + c] = span.Length;
                        arena.WriteRaw(span);
                    }
                }

                scratch = reader.ScratchBuffer;
                row++;
            }
        }
        finally
        {
            if (scratch is not null)
            {
                ArrayPool<char>.Shared.Return(scratch);
            }
        }

        return row;
    }

#pragma warning disable S3776 // V2 encoder base-date selector scans timestamp columns in a single pass.
    private static DateTime? FindMultiColumnBaseDate(
        FieldDefinition[] fields,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        int rowCount)
#pragma warning restore S3776
    {
        var colCount = fields.Length;
        var minDate = DateTime.MaxValue;
        var eligibleCount = 0;

        for (var c = 0; c < colCount; c++)
        {
            if (fields[c].Type != AxonType.Timestamp)
            {
                continue;
            }

            for (var r = 0; r < rowCount; r++)
            {
                var idx = (r * colCount) + c;
                var len = cellLens[idx];
                if (len < 19)
                {
                    continue;
                }

                var span = arena.Slice(cellOffsets[idx], len);
                if (TryParseExactUtcWholeSecond(span, out var dt) && dt.Year is >= 2000 and <= 2099)
                {
                    var day = dt.Date;
                    if (day < minDate)
                    {
                        minDate = day;
                    }

                    eligibleCount++;
                }
            }
        }

        return eligibleCount > 0 ? DateTime.SpecifyKind(minDate, DateTimeKind.Utc) : null;
    }

    private static ColumnPlan[] AnalyzeColumns(
        FieldDefinition[] fields,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        int rowCount,
        DateTime? baseDate,
        AxonSerializerOptions options)
    {
        var colCount = fields.Length;
        var plans = new ColumnPlan[colCount];

        for (var c = 0; c < colCount; c++)
        {
            var plan = new ColumnPlan(fields[c]);
            plans[c] = plan;

            if (fields[c].Type == AxonType.Timestamp && options.EnableMultiColumnTimestamps && baseDate.HasValue && rowCount >= MinRowsForDelta)
            {
                EvaluateTimestampDelta(plan, c, colCount, rowCount, arena, cellOffsets, cellLens, baseDate.Value);
            }

            if (fields[c].Type == AxonType.Integer && options.EnableDeltaIntegers && rowCount >= MinRowsForDelta)
            {
                EvaluateIntegerDelta(plan, c, colCount, rowCount, arena, cellOffsets, cellLens);
            }

            if (fields[c].Type == AxonType.String && options.EnableColumnDictionaries && rowCount >= MinRowsForDictionary)
            {
                EvaluateStringDictionary(plan, c, colCount, rowCount, arena, cellOffsets, cellLens, options.AutoColumnDefaults);
            }

            if (options.AutoColumnDefaults && !plan.IsDeltaEncoded && plan.DictionaryValues is null && rowCount >= MinRowsForDefaults)
            {
                EvaluateColumnDefault(plan, c, colCount, rowCount, arena, cellOffsets, cellLens, baseDate);
            }
        }

        return plans;
    }

    private static void EvaluateIntegerDelta(
        ColumnPlan plan,
        int col,
        int colCount,
        int rowCount,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens)
    {
        var rawChars = 0L;
        var deltaChars = 0L;
        var hasPrev = false;
        var prev = 0L;
        var nonNullCount = 0;

        for (var r = 0; r < rowCount; r++)
        {
            var idx = (r * colCount) + col;
            var len = cellLens[idx];
            if (len < 0)
            {
                rawChars += 1;
                deltaChars += 1;
                continue;
            }

            var span = arena.Slice(cellOffsets[idx], len);
            if (!AxonFastParsing.TryParseInt64(span, out var current))
            {
                return;
            }

            rawChars += len;
            nonNullCount++;
            if (!hasPrev)
            {
                deltaChars += len;
                prev = current;
                hasPrev = true;
                continue;
            }

            if (!TryCheckedSubtract(current, prev, out var delta))
            {
                return;
            }

            prev = current;
            deltaChars += delta == 1 ? 0 : CountInt64Digits(delta);
        }

        // Only enable I+ if it saves more than the "+1" header byte and has >= 2 deltas
        if (nonNullCount >= MinRowsForDelta && deltaChars + 2 < rawChars)
        {
            plan.IsDeltaEncoded = true;
        }
    }

#pragma warning disable S107 // V2 column planner passes arena span and cell arrays without allocation.
    private static void EvaluateTimestampDelta(
        ColumnPlan plan,
        int col,
        int colCount,
        int rowCount,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        DateTime baseDate)
#pragma warning restore S107
    {
        var baseChars = 0L;
        var deltaChars = 0L;
        var hasPrev = false;
        var hasPrevDelta = false;
        var prevDeltaSec = 0L;
        var prev = default(DateTime);
        var deltaHits = 0;

        for (var r = 0; r < rowCount; r++)
        {
            var idx = (r * colCount) + col;
            var len = cellLens[idx];
            if (len < 0)
            {
                baseChars += 1;
                deltaChars += 1;
                continue;
            }

            var span = arena.Slice(cellOffsets[idx], len);
            if (!TryParseExactUtcWholeSecond(span, out var dt))
            {
                baseChars += len;
                deltaChars += len;
                continue;
            }

            var baseEncodedLen = MeasureRelativeDateLen(dt, baseDate);
            baseChars += baseEncodedLen;

            if (!hasPrev)
            {
                deltaChars += baseEncodedLen;
                prev = dt;
                hasPrev = true;
                continue;
            }

            deltaChars += MeasureTimestampDeltaStep(dt, prev, baseEncodedLen, colCount > 1, ref prevDeltaSec, ref hasPrevDelta, ref deltaHits);
            prev = dt;
        }

        if (deltaHits >= MinRowsForDelta - 1 && deltaChars + 3 < baseChars)
        {
            plan.IsDeltaEncoded = true;
        }
    }

    private static long MeasureTimestampDeltaStep(
        DateTime dt,
        DateTime prev,
        int baseEncodedLen,
        bool canOmitRepeated,
        ref long prevDeltaSec,
        ref bool hasPrevDelta,
        ref int deltaHits)
    {
        var deltaTicks = dt.Ticks - prev.Ticks;
        var deltaSec = deltaTicks / TimeSpan.TicksPerSecond;
        if (deltaTicks % TimeSpan.TicksPerSecond == 0 && Math.Abs(deltaSec) < MaxTimestampDeltaSeconds)
        {
            var repeated = hasPrevDelta && deltaSec == prevDeltaSec && canOmitRepeated;
            prevDeltaSec = deltaSec;
            hasPrevDelta = true;
            deltaHits++;
            return repeated ? 0 : CountInt64Digits(deltaSec);
        }

        hasPrevDelta = false;
        return baseEncodedLen + 2;
    }

#pragma warning disable S107 // V2 column planner passes arena span and cell arrays without allocation.
    private static void EvaluateStringDictionary(
        ColumnPlan plan,
        int col,
        int colCount,
        int rowCount,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        bool allowDefault)
#pragma warning restore S107
    {
        var counts = new Dictionary<string, int>(MaxDictionaryEntries + 1, StringComparer.Ordinal);
        var nullCount = 0;
        var rawNonNullChars = 0L;

        for (var r = 0; r < rowCount; r++)
        {
            var idx = (r * colCount) + col;
            var len = cellLens[idx];
            if (len < 0)
            {
                nullCount++;
                continue;
            }

            var value = arena.Slice(cellOffsets[idx], len).ToString();
            rawNonNullChars += len;
            if (counts.TryGetValue(value, out var existing))
            {
                counts[value] = existing + 1;
            }
            else
            {
                if (counts.Count >= MaxDictionaryEntries)
                {
                    return;
                }

                counts[value] = 1;
            }
        }

        if (counts.Count < 2)
        {
            return;
        }

        var ordered = new List<KeyValuePair<string, int>>(counts);
        ordered.Sort((a, b) => b.Value.CompareTo(a.Value));
        ComputeDictionaryEconomics(plan, ordered, nullCount, rowCount, rawNonNullChars, allowDefault);
    }

#pragma warning disable S3776 // V2 dictionary cost model evaluates header overhead vs. token savings inline.
    private static void ComputeDictionaryEconomics(
        ColumnPlan plan,
        List<KeyValuePair<string, int>> ordered,
        int nullCount,
        int rowCount,
        long rawNonNullChars,
        bool allowDefault)
#pragma warning restore S3776
    {
        var headerCost = 2; // '[' and ']'
        var dictCellCost = 0L;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (i > 0)
            {
                headerCost++;
            }

            headerCost += MeasureHeaderValueLength(ordered[i].Key.AsSpan());
            dictCellCost += (long)ordered[i].Value * (i < 10 ? 1 : 2);
        }

        var defaultNull = allowDefault && nullCount >= MinRowsForDefaults && nullCount * 2 >= rowCount;
        var defaultZero = allowDefault && !defaultNull && ordered[0].Value >= MinRowsForDefaults && ordered[0].Value * 2 >= rowCount;
        if (defaultZero)
        {
            dictCellCost -= ordered[0].Value;
            headerCost += 2; // "=0"
        }
        else if (defaultNull)
        {
            headerCost += 2; // "=_"
        }

        // Compare against plain auto-default (saving top value occurrences)
        var bestPlainSaved = allowDefault && ordered[0].Value * 2 >= rowCount
            ? (long)ordered[0].Value * ordered[0].Key.Length - MeasureHeaderValueLength(ordered[0].Key.AsSpan()) - 1
            : 0L;
        var plainNetCost = rawNonNullChars - Math.Max(0L, bestPlainSaved);
        var dictNetCost = headerCost + dictCellCost - (defaultNull ? nullCount : 0);

        if (dictNetCost + 16 < plainNetCost)
        {
            var dict = new string[ordered.Count];
            var lookup = new Dictionary<string, int>(ordered.Count, StringComparer.Ordinal);
            for (var i = 0; i < ordered.Count; i++)
            {
                dict[i] = ordered[i].Key;
                lookup[ordered[i].Key] = i;
            }

            plan.DictionaryValues = dict;
            plan.DictionaryLookup = lookup;
            if (defaultNull)
            {
                plan.HasDefault = true;
                plan.DefaultRawValue = null;
            }
            else if (defaultZero)
            {
                plan.HasDefault = true;
                plan.DefaultRawValue = "0";
                plan.DefaultDictIndex = 0;
            }
        }
    }

#pragma warning disable S3776, S107 // V2 default-value planner scans arena cells in a single pass.
    private static void EvaluateColumnDefault(
        ColumnPlan plan,
        int col,
        int colCount,
        int rowCount,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        DateTime? baseDate)
#pragma warning restore S3776, S107
    {
        var counts = new Dictionary<string, int>(16, StringComparer.Ordinal);
        var nullCount = 0;
        var isTsWithBase = plan.Field.Type == AxonType.Timestamp && baseDate.HasValue;

        for (var r = 0; r < rowCount; r++)
        {
            var idx = (r * colCount) + col;
            var len = cellLens[idx];
            if (len < 0)
            {
                nullCount++;
                continue;
            }

            var span = arena.Slice(cellOffsets[idx], len);
            var key = isTsWithBase && TryParseExactUtcWholeSecond(span, out var dt)
                ? FormatRelativeDate(dt, baseDate!.Value)
                : NormalizeCompactNumericKey(plan.Field.Type, span);
            counts.TryGetValue(key, out var existing);
            counts[key] = existing + 1;
        }

        var bestIsNull = nullCount > 0;
        var bestCount = nullCount;
        string? bestVal = null;
        foreach (var kvp in counts)
        {
            if (kvp.Value > bestCount)
            {
                bestCount = kvp.Value;
                bestVal = kvp.Key;
                bestIsNull = false;
            }
        }

        if (bestCount * 2 < rowCount || bestCount < MinRowsForDefaults || (!bestIsNull && bestVal!.Length == 0))
        {
            return;
        }

        var cellLen = bestIsNull ? 1 : bestVal!.Length;
        var headerLen = 1 + (bestIsNull ? 1 : MeasureHeaderValueLength(bestVal.AsSpan()));
        if ((long)bestCount * cellLen > headerLen)
        {
            plan.HasDefault = true;
            plan.DefaultRawValue = bestIsNull ? null : bestVal;
        }
    }

    private static void WriteV2Header(
        AxonCharBuffer output,
        string blockName,
        int rowCount,
        char delim,
        DateTime? baseDate,
        ColumnPlan[] plans,
        AxonSerializerOptions options)
    {
        output.WriteChar('`');
        output.WriteRaw(blockName.AsSpan());
        output.WriteChar('[');
        output.WriteInt32(rowCount);
        output.WriteChar(delim);
        output.WriteRaw("v2".AsSpan());
        if (baseDate.HasValue)
        {
            output.WriteChar('@');
            WriteBaseDate6(output, baseDate.Value);
        }

        output.WriteRaw("](".AsSpan());
        for (var c = 0; c < plans.Length; c++)
        {
            if (c > 0)
            {
                output.WriteChar(',');
            }

            WriteColumnHeaderDef(output, plans[c], options.OmitDefaultStringType);
        }

        output.WriteRaw(")\n".AsSpan());
    }

    private static void WriteColumnHeaderDef(AxonCharBuffer output, ColumnPlan plan, bool omitDefaultStringType)
    {
        var f = plan.Field;
        output.WriteRaw(f.Name.AsSpan());

        if (!(f.Type == AxonType.String && omitDefaultStringType))
        {
            output.WriteChar(':');
            output.WriteChar(GetTypeCode(f.Type));
            if (plan.IsDeltaEncoded)
            {
                output.WriteChar('+');
            }
        }

        if (f.IsNullable)
        {
            output.WriteChar('?');
        }

        if (plan.DictionaryValues is { } dict)
        {
            output.WriteChar('[');
            for (var i = 0; i < dict.Length; i++)
            {
                if (i > 0)
                {
                    output.WriteChar(',');
                }

                WriteHeaderEscapedValue(output, dict[i].AsSpan());
            }

            output.WriteChar(']');
        }

        if (plan.HasDefault)
        {
            output.WriteChar('=');
            if (plan.DefaultRawValue is null)
            {
                output.WriteChar('_');
            }
            else
            {
                WriteHeaderEscapedValue(output, plan.DefaultRawValue.AsSpan());
            }
        }
    }

#pragma warning disable S107 // V2 row writer passes arena span and column plans directly.
    private static void WriteV2Rows(
        AxonCharBuffer output,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        int rowCount,
        ColumnPlan[] plans,
        DateTime? baseDate,
        char delim,
        AxonSerializerOptions options)
#pragma warning restore S107
    {
        var colCount = plans.Length;
        var state = new EncodeRowState(colCount);
        var cellBufStarts = ArrayPool<int>.Shared.Rent(colCount);
        var cellBufLens = ArrayPool<int>.Shared.Rent(colCount);
        using var rowScratch = new AxonCharBuffer(256);

        try
        {
            for (var r = 0; r < rowCount; r++)
            {
                rowScratch.Clear();
                var lastNonEmpty = -1;

                for (var c = 0; c < colCount; c++)
                {
                    cellBufStarts[c] = rowScratch.Length;
                    EncodeCell(
                        rowScratch,
                        r,
                        c,
                        colCount,
                        arena,
                        cellOffsets,
                        cellLens,
                        plans[c],
                        baseDate,
                        delim,
                        options.EnableRepeatMarker,
                        state);
                    cellBufLens[c] = rowScratch.Length - cellBufStarts[c];
                    if (cellBufLens[c] > 0)
                    {
                        lastNonEmpty = c;
                    }
                }

                FlushEncodedRow(output, rowScratch.WrittenSpan, cellBufStarts, cellBufLens, colCount, lastNonEmpty, delim, options.OmitTrailingDefaults, plans);
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(cellBufStarts);
            ArrayPool<int>.Shared.Return(cellBufLens);
        }
    }

#pragma warning disable S107 // V2 row flusher passes pooled scratch slices without allocation.
    private static void FlushEncodedRow(
        AxonCharBuffer output,
        ReadOnlySpan<char> rowScratch,
        int[] cellStarts,
        int[] cellLens,
        int colCount,
        int lastNonEmpty,
        char delim,
        bool omitTrailingDefaults,
        ColumnPlan[] plans)
#pragma warning restore S107
    {
        var emitCount = omitTrailingDefaults ? lastNonEmpty + 1 : colCount;
        if (emitCount == 0)
        {
            if (colCount >= 2)
            {
                // Single delimiter represents two empty cells; remaining columns are omitted defaults.
                output.WriteChar(delim);
            }
            else if (plans[0].HasDefault)
            {
                // Single-column row cannot be blank (blank lines are skipped): emit explicit value.
                if (plans[0].DefaultRawValue is null)
                {
                    output.WriteChar('_');
                }
                else
                {
                    WriteV2StringCell(output, plans[0].DefaultRawValue.AsSpan(), delim, isFirstField: true, isOnlyField: true, hasDefault: true);
                }
            }
            else
            {
                output.WriteRaw("\"\"".AsSpan());
            }

            output.WriteChar('\n');
            return;
        }

        for (var c = 0; c < emitCount; c++)
        {
            if (c > 0)
            {
                output.WriteChar(delim);
            }

            var len = cellLens[c];
            if (len > 0)
            {
                output.WriteRaw(rowScratch.Slice(cellStarts[c], len));
            }
        }

        output.WriteChar('\n');
    }

#pragma warning disable S107 // V2 cell encoder passes arena span and column state directly.
    private static void EncodeCell(
        AxonCharBuffer dst,
        int r,
        int c,
        int colCount,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        ColumnPlan plan,
        DateTime? baseDate,
        char delim,
        bool enableRepeat,
        EncodeRowState state)
#pragma warning restore S107
    {
        var idx = (r * colCount) + c;
        var len = cellLens[idx];
        var isNull = len < 0;
        var span = isNull ? ReadOnlySpan<char>.Empty : arena.Slice(cellOffsets[idx], len);

        if (plan.IsDeltaEncoded && plan.Field.Type == AxonType.Integer)
        {
            EncodeDeltaIntCell(dst, isNull, span, c, colCount == 1, state);
            return;
        }

        if (plan.IsDeltaEncoded && plan.Field.Type == AxonType.Timestamp)
        {
            EncodeDeltaTimestampCell(dst, isNull, span, c, colCount == 1, baseDate, state);
            return;
        }

        if (plan.DictionaryLookup is not null)
        {
            EncodeDictionaryCell(dst, r, c, colCount, isNull, span, arena, cellOffsets, cellLens, plan, enableRepeat);
            return;
        }

        EncodeGeneralCell(dst, r, c, colCount, isNull, span, arena, cellOffsets, cellLens, plan, baseDate, delim, enableRepeat);
    }

    private static void EncodeDeltaIntCell(
        AxonCharBuffer dst,
        bool isNull,
        ReadOnlySpan<char> span,
        int c,
        bool isOnlyCol,
        EncodeRowState state)
    {
        if (isNull)
        {
            dst.WriteChar('_');
            return;
        }

        _ = AxonFastParsing.TryParseInt64(span, out var current);
        if (!state.HasPrevInt[c])
        {
            dst.WriteInt64(current);
            state.PrevInts[c] = current;
            state.HasPrevInt[c] = true;
            return;
        }

        var delta = current - state.PrevInts[c];
        state.PrevInts[c] = current;
        if (delta != 1 || isOnlyCol)
        {
            dst.WriteInt64(delta);
        }
    }

    private static void EncodeDeltaTimestampCell(
        AxonCharBuffer dst,
        bool isNull,
        ReadOnlySpan<char> span,
        int c,
        bool isOnlyCol,
        DateTime? baseDate,
        EncodeRowState state)
    {
        if (isNull)
        {
            dst.WriteChar('_');
            return;
        }

        if (!TryParseExactUtcWholeSecond(span, out var dt))
        {
            dst.WriteRaw(span);
            state.HasPrevTsDelta[c] = false;
            return;
        }

        if (!state.HasPrevTs[c])
        {
            WriteRelativeDate(dst, dt, baseDate!.Value, forcePlus: false);
            state.PrevTs[c] = dt;
            state.HasPrevTs[c] = true;
            state.HasPrevTsDelta[c] = false;
            return;
        }

        var deltaTicks = dt.Ticks - state.PrevTs[c].Ticks;
        var deltaSec = deltaTicks / TimeSpan.TicksPerSecond;
        state.PrevTs[c] = dt;
        if (deltaTicks % TimeSpan.TicksPerSecond == 0 && Math.Abs(deltaSec) < MaxTimestampDeltaSeconds)
        {
            if (state.HasPrevTsDelta[c] && deltaSec == state.PrevTsDeltas[c] && !isOnlyCol)
            {
                return;
            }

            dst.WriteInt64(deltaSec);
            state.PrevTsDeltas[c] = deltaSec;
            state.HasPrevTsDelta[c] = true;
            return;
        }

        // Force "days+sec" (e.g. "12+0") so it never collides with delta-second integers
        state.HasPrevTsDelta[c] = false;
        WriteRelativeDate(dst, dt, baseDate!.Value, forcePlus: true);
    }

#pragma warning disable S107 // V2 dictionary cell encoder passes arena span directly.
    private static void EncodeDictionaryCell(
        AxonCharBuffer dst,
        int r,
        int c,
        int colCount,
        bool isNull,
        ReadOnlySpan<char> span,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        ColumnPlan plan,
        bool enableRepeat)
#pragma warning restore S107
    {
        if (isNull)
        {
            if (!(plan.HasDefault && plan.DefaultRawValue is null))
            {
                dst.WriteChar('_');
            }

            return;
        }

        var dictIdx = plan.DictionaryLookup![span.ToString()];
        if (plan.HasDefault && plan.DefaultDictIndex == dictIdx)
        {
            return;
        }

        if (enableRepeat && r > 0 && dictIdx >= 10 && SameAsPreviousCell(r, c, colCount, isNull, span, arena, cellOffsets, cellLens))
        {
            dst.WriteChar('^');
            return;
        }

        dst.WriteInt32(dictIdx);
    }

#pragma warning disable S3776, S107 // V2 general cell encoder handles null, default, repeat, and escaping inline.
    private static void EncodeGeneralCell(
        AxonCharBuffer dst,
        int r,
        int c,
        int colCount,
        bool isNull,
        ReadOnlySpan<char> span,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens,
        ColumnPlan plan,
        DateTime? baseDate,
        char delim,
        bool enableRepeat)
#pragma warning restore S3776, S107
    {
        if (isNull)
        {
            if (!(plan.HasDefault && plan.DefaultRawValue is null))
            {
                dst.WriteChar('_');
            }

            return;
        }

        string? formattedTs = plan.Field.Type == AxonType.Timestamp && baseDate.HasValue && TryParseExactUtcWholeSecond(span, out var dt)
            ? FormatRelativeDate(dt, baseDate.Value)
            : null;
        var logical = formattedTs is not null ? formattedTs.AsSpan() : span;
        var isCompactNumeric = formattedTs is null && plan.Field.Type is AxonType.Float or AxonType.Decimal;

        if (plan.HasDefault && plan.DefaultRawValue is not null && MatchesDefaultNumericAware(logical, plan.DefaultRawValue.AsSpan(), isCompactNumeric))
        {
            return;
        }

        var wireStart = dst.Length;
        if (plan.Field.Type == AxonType.String)
        {
            WriteV2StringCell(dst, logical, delim, isFirstField: c == 0, isOnlyField: colCount == 1, hasDefault: plan.HasDefault);
        }
        else if (isCompactNumeric)
        {
            WriteTrimmedLeadingZero(dst, logical);
        }
        else
        {
            dst.WriteRaw(logical);
        }

        var wireLen = dst.Length - wireStart;
        if (enableRepeat && r > 0 && wireLen > 1 && SameAsPreviousCell(r, c, colCount, isNull: false, span, arena, cellOffsets, cellLens))
        {
            dst.Truncate(wireStart);
            dst.WriteChar('^');
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
#pragma warning disable S107 // Hot-path repeat-marker comparator passes arena span directly.
    private static bool SameAsPreviousCell(
        int r,
        int c,
        int colCount,
        bool isNull,
        ReadOnlySpan<char> currentSpan,
        ReadOnlySpan<char> arena,
        int[] cellOffsets,
        int[] cellLens)
#pragma warning restore S107
    {
        var prevIdx = ((r - 1) * colCount) + c;
        var prevLen = cellLens[prevIdx];
        if (isNull)
        {
            return prevLen < 0;
        }

        return prevLen == currentSpan.Length && arena.Slice(cellOffsets[prevIdx], prevLen).SequenceEqual(currentSpan);
    }

    private static void WriteV2StringCell(
        AxonCharBuffer dst,
        ReadOnlySpan<char> span,
        char delim,
        bool isFirstField,
        bool isOnlyField,
        bool hasDefault)
    {
        if (span.IsEmpty)
        {
            if (hasDefault || isOnlyField)
            {
                dst.WriteRaw("\"\"".AsSpan());
            }

            return;
        }

        if (span.Length == 1 && span[0] == '^')
        {
            dst.WriteRaw("\"^\"".AsSpan());
            return;
        }

        dst.WriteString(span.ToString(), delim, isFirstField, isOnlyField);
    }

    private static void WriteHeaderEscapedValue(AxonCharBuffer dst, ReadOnlySpan<char> span)
    {
        if (!NeedsHeaderQuoting(span))
        {
            dst.WriteRaw(span);
            return;
        }

        dst.WriteChar('"');
        for (var i = 0; i < span.Length; i++)
        {
            var ch = span[i];
            switch (ch)
            {
                case '\\':
                    dst.WriteRaw("\\\\".AsSpan());
                    break;
                case '"':
                    dst.WriteRaw("\\\"".AsSpan());
                    break;
                case '\n':
                    dst.WriteRaw("\\n".AsSpan());
                    break;
                case '\r':
                    dst.WriteRaw("\\r".AsSpan());
                    break;
                case '\t':
                    dst.WriteRaw("\\t".AsSpan());
                    break;
                default:
                    dst.WriteChar(ch);
                    break;
            }
        }

        dst.WriteChar('"');
    }

    private static bool NeedsHeaderQuoting(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
        {
            return true;
        }

        if (span.Length == 1 && span[0] is '_' or '^')
        {
            return true;
        }

        if (char.IsWhiteSpace(span[0]) || char.IsWhiteSpace(span[^1]))
        {
            return true;
        }

        foreach (var ch in span)
        {
            if (ch is ',' or ']' or ')' or '}' or '[' or '(' or '=' or '"' or '\\' or '\n' or '\r' or '\t')
            {
                return true;
            }
        }

        return false;
    }

    private static int MeasureHeaderValueLength(ReadOnlySpan<char> span)
    {
        if (!NeedsHeaderQuoting(span))
        {
            return span.Length;
        }

        var len = 2;
        foreach (var ch in span)
        {
            len += ch is '\\' or '"' or '\n' or '\r' or '\t' ? 2 : 1;
        }

        return len;
    }

    private static bool TryParseExactUtcWholeSecond(ReadOnlySpan<char> span, out DateTime dt)
    {
        if (span.Length == 20 && span[19] == 'Z' && AxonFastParsing.TryParseIso8601Fast(span, out dt) && dt.Kind == DateTimeKind.Utc)
        {
            return dt.Ticks % TimeSpan.TicksPerSecond == 0;
        }

        dt = default;
        return false;
    }

    private static int MeasureRelativeDateLen(DateTime dt, DateTime baseDate)
    {
        var days = (int)(dt.Date - baseDate.Date).TotalDays;
        var dayLen = CountInt64Digits(days);
        var secs = (long)dt.TimeOfDay.TotalSeconds;
        return secs == 0 ? dayLen : dayLen + 1 + CountInt64Digits(secs);
    }

    private static string FormatRelativeDate(DateTime dt, DateTime baseDate)
    {
        var days = (int)(dt.Date - baseDate.Date).TotalDays;
        var secs = (long)dt.TimeOfDay.TotalSeconds;
        return secs == 0
            ? days.ToString(CultureInfo.InvariantCulture)
            : string.Create(CultureInfo.InvariantCulture, $"{days}+{secs}");
    }

    private static void WriteRelativeDate(AxonCharBuffer dst, DateTime dt, DateTime baseDate, bool forcePlus)
    {
        var days = (int)(dt.Date - baseDate.Date).TotalDays;
        var secs = (long)dt.TimeOfDay.TotalSeconds;
        dst.WriteInt32(days);
        if (secs != 0 || forcePlus)
        {
            dst.WriteChar('+');
            dst.WriteInt64(secs);
        }
    }

    private static void WriteBaseDate6(AxonCharBuffer dst, DateTime baseDate)
    {
        Span<char> tmp = stackalloc char[6];
        var yy = baseDate.Year % 100;
        tmp[0] = (char)('0' + (yy / 10));
        tmp[1] = (char)('0' + (yy % 10));
        tmp[2] = (char)('0' + (baseDate.Month / 10));
        tmp[3] = (char)('0' + (baseDate.Month % 10));
        tmp[4] = (char)('0' + (baseDate.Day / 10));
        tmp[5] = (char)('0' + (baseDate.Day % 10));
        dst.WriteRaw(tmp);
    }

    private static char GetTypeCode(AxonType type) => type switch
    {
        AxonType.String => 'S',
        AxonType.Integer => 'I',
        AxonType.Float => 'F',
        AxonType.Decimal => 'D',
        AxonType.Boolean => 'B',
        AxonType.Timestamp => 'T',
        _ => 'S',
    };

    private static bool TryCheckedSubtract(long a, long b, out long result)
    {
        try
        {
            result = checked(a - b);
            return true;
        }
        catch (OverflowException)
        {
            result = 0;
            return false;
        }
    }

    private static int CountInt64Digits(long value)
    {
        if (value == 0)
        {
            return 1;
        }

        var count = value < 0 ? 1 : 0;
        var u = value < 0 ? (ulong)(-(value + 1)) + 1UL : (ulong)value;
        while (u > 0)
        {
            u /= 10;
            count++;
        }

        return count;
    }

    private static string NormalizeCompactNumericKey(AxonType type, ReadOnlySpan<char> span)
    {
        if (type is AxonType.Float or AxonType.Decimal)
        {
            if (span.Length > 2 && span[0] == '0' && span[1] == '.')
            {
                return span[1..].ToString();
            }

            if (span.Length > 3 && span[0] == '-' && span[1] == '0' && span[2] == '.')
            {
                return string.Concat("-", span[2..]);
            }
        }

        return span.ToString();
    }

    private static bool MatchesDefaultNumericAware(ReadOnlySpan<char> logical, ReadOnlySpan<char> defaultVal, bool isCompactNumeric)
    {
        if (!isCompactNumeric)
        {
            return logical.SequenceEqual(defaultVal);
        }

        if (logical.Length > 2 && logical[0] == '0' && logical[1] == '.')
        {
            return logical[1..].SequenceEqual(defaultVal);
        }

        if (logical.Length > 3 && logical[0] == '-' && logical[1] == '0' && logical[2] == '.')
        {
            return defaultVal.Length == logical.Length - 1
                && defaultVal[0] == '-'
                && logical[2..].SequenceEqual(defaultVal[1..]);
        }

        return logical.SequenceEqual(defaultVal);
    }

    private static void WriteTrimmedLeadingZero(AxonCharBuffer dst, ReadOnlySpan<char> span)
    {
        if (span.Length > 2 && span[0] == '0' && span[1] == '.')
        {
            dst.WriteRaw(span[1..]);
            return;
        }

        if (span.Length > 3 && span[0] == '-' && span[1] == '0' && span[2] == '.')
        {
            dst.WriteChar('-');
            dst.WriteRaw(span[2..]);
            return;
        }

        dst.WriteRaw(span);
    }

    private sealed class EncodeRowState
    {
        public EncodeRowState(int colCount)
        {
            PrevInts = new long[colCount];
            HasPrevInt = new bool[colCount];
            PrevTs = new DateTime[colCount];
            HasPrevTs = new bool[colCount];
            PrevTsDeltas = new long[colCount];
            HasPrevTsDelta = new bool[colCount];
        }

        public long[] PrevInts { get; }

        public bool[] HasPrevInt { get; }

        public DateTime[] PrevTs { get; }

        public bool[] HasPrevTs { get; }

        public long[] PrevTsDeltas { get; }

        public bool[] HasPrevTsDelta { get; }
    }

    private sealed class ColumnPlan
    {
        public ColumnPlan(FieldDefinition field)
        {
            Field = field;
            DefaultDictIndex = -1;
        }

        public FieldDefinition Field { get; }

        public bool IsDeltaEncoded { get; set; }

        public bool HasDefault { get; set; }

        public string? DefaultRawValue { get; set; }

        public int DefaultDictIndex { get; set; }

        public string[]? DictionaryValues { get; set; }

        public Dictionary<string, int>? DictionaryLookup { get; set; }
    }
}
