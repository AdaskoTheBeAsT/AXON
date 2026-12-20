using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Axon;

/// <summary>
/// Decodes AXON v2.0 blocks (column defaults, <c>^</c> repeat markers, <c>I+</c>/<c>T+</c> deltas,
/// header string dictionaries, omitted <c>:S</c>, and trailing default omission) into either
/// dynamic <see cref="DataBlock"/> rows or canonical v1 lines for AOT/source-generated codecs.
/// </summary>
internal static class AxonV2Decoder
{
    public static void ParseV2BlockRows(
        ReadOnlySpan<char> input,
        ref int pos,
        Schema schema,
        DataBlock dataBlock,
        bool isLegacy,
        bool strict,
        ref char[]? scratch)
    {
        var state = new AxonV2RowState(schema);
        var rowCount = 0;

        while (AxonParser.TryReadNextBlockRow(input, ref pos, isLegacy, out var rawLine))
        {
            dataBlock.AddRow(state.ParseRowBoxed(rawLine, strict, ref scratch));
            rowCount++;
        }

        if (strict && schema.ExpectedRowCount >= 0 && rowCount != schema.ExpectedRowCount)
        {
            throw new AxonParseException(
                $"Row count mismatch for '{schema.Name}': declared {schema.ExpectedRowCount}, actual {rowCount}.");
        }
    }

#pragma warning disable S107 // Internal v2 row decoder passes ref spans and scratch without allocation.
    public static int ReadV2Rows<T>(
        ReadOnlySpan<char> input,
        ref int pos,
        Schema schema,
        bool isLegacy,
        AxonTypeInfo<T> typeInfo,
        int[]? columnMap,
        bool strict,
        bool firstOnly,
        List<T> result,
        ref char[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        var state = new AxonV2RowState(schema);
        var canonicalSchema = CreateCanonicalSchema(schema);
        using var canonicalLine = new AxonCharBuffer(256);
        char[]? readScratch = null;
        var blockRows = 0;

        try
        {
            while (AxonParser.TryReadNextBlockRow(input, ref pos, isLegacy, out var rawLine))
            {
                state.ExpandRowToCanonicalLine(rawLine, strict, ref scratch, canonicalLine);
                var reader = new AxonRowReader(canonicalLine.WrittenSpan, schema.Delimiter, readScratch, stringCache);
                result.Add(typeInfo.ReadRow(ref reader, columnMap, canonicalSchema, strict));
                readScratch = reader.ScratchBuffer;
                blockRows++;
                if (firstOnly)
                {
                    break;
                }
            }
        }
        finally
        {
            if (readScratch is not null)
            {
                ArrayPool<char>.Shared.Return(readScratch);
            }
        }

        return blockRows;
    }

#pragma warning disable S107 // Internal v2 streamed row decoder passes ref spans and scratch without allocation.
    public static T ReadSingleStreamedRow<T>(
        ReadOnlySpan<char> rawLine,
        AxonV2RowState state,
        Schema canonicalSchema,
        AxonTypeInfo<T> typeInfo,
        int[]? columnMap,
        bool strict,
        ref char[]? scratch,
        AxonStringCache? stringCache)
#pragma warning restore S107
    {
        using var canonicalLine = new AxonCharBuffer(Math.Max(128, rawLine.Length * 2));
        state.ExpandRowToCanonicalLine(rawLine, strict, ref scratch, canonicalLine);
        var reader = new AxonRowReader(canonicalLine.WrittenSpan, canonicalSchema.Delimiter, scratch, stringCache);
        var item = typeInfo.ReadRow(ref reader, columnMap, canonicalSchema, strict);
        scratch = reader.ScratchBuffer;
        return item;
    }

    public static Schema CreateCanonicalSchema(Schema v2Schema)
    {
        var src = v2Schema.Fields;
        var canonicalFields = new FieldDefinition[src.Length];
        for (var i = 0; i < src.Length; i++)
        {
            canonicalFields[i] = new FieldDefinition(src[i].Name, src[i].Type, src[i].IsNullable);
        }

        return new Schema(v2Schema.Name, canonicalFields, v2Schema.ExpectedRowCount, v2Schema.Delimiter, v2Schema.BaseDate, version: 1);
    }

    internal static bool TryParseSignedInt64(ReadOnlySpan<char> span, out long value)
    {
        if (!span.IsEmpty && span[0] == '+')
        {
            return AxonFastParsing.TryParseInt64(span[1..], out value);
        }

        return AxonFastParsing.TryParseInt64(span, out value);
    }

    internal static string FormatUtcIso8601(DateTime dt)
    {
        using var buf = new AxonCharBuffer(32);
        buf.WriteDateTime(dt);
        return buf.WrittenSpan.ToString();
    }

    /// <summary>
    /// Stateful per-block AXON v2.0 row decoder maintaining previous-row values and delta accumulators.
    /// </summary>
    internal sealed class AxonV2RowState
    {
        private readonly Schema _schema;
        private readonly FieldDefinition[] _fields;
        private readonly string?[] _prevValues;
        private readonly long[] _prevInts;
        private readonly bool[] _hasPrevInt;
        private readonly DateTime[] _prevTimestamps;
        private readonly bool[] _hasPrevTs;
        private readonly long[] _prevTsDeltas;
        private readonly bool[] _hasPrevTsDelta;
        private int _rowIndex;

        public AxonV2RowState(Schema schema)
        {
            _schema = schema;
            _fields = schema.Fields;
            var count = _fields.Length;
            _prevValues = new string?[count];
            _prevInts = new long[count];
            _hasPrevInt = new bool[count];
            _prevTimestamps = new DateTime[count];
            _hasPrevTs = new bool[count];
            _prevTsDeltas = new long[count];
            _hasPrevTsDelta = new bool[count];
        }

        internal AxonV2RowState(Schema schema, ReadOnlySpan<AxonV2Utf8Decoder.ColumnState> columns, int rowCount)
            : this(schema)
        {
            _rowIndex = rowCount;
            for (var i = 0; i < columns.Length; i++)
            {
                ref readonly var column = ref columns[i];
                _prevValues[i] = column.Value.GetLegacyText();
                _hasPrevInt[i] = column.Integer.HasValue;
                _prevInts[i] = column.Integer.GetValueOrDefault();
                _hasPrevTs[i] = column.Timestamp.HasValue;
                _prevTimestamps[i] = column.Timestamp.GetValueOrDefault();
                _hasPrevTsDelta[i] = column.TimestampDelta.HasValue;
                _prevTsDeltas[i] = column.TimestampDelta.GetValueOrDefault();
            }
        }

        public object?[] ParseRowBoxed(ReadOnlySpan<char> rawLine, bool strict, ref char[]? scratch)
        {
            var fields = _fields;
            var fieldCount = fields.Length;
            var row = new object?[fieldCount];
            var reader = new AxonRowReader(rawLine, _schema.Delimiter, scratch);

            for (var fi = 0; fi < fieldCount; fi++)
            {
                var hasToken = reader.TryReadNext(out var span, out var quoted, strict);
                ResolveCell(fi, hasToken, span, quoted, strict, out var isNull, out var resolvedValue);
                row[fi] = isNull
                    ? null
                    : AxonParser.ParseValueFromResolved(resolvedValue.AsSpan(), fields[fi], _schema.BaseDate, strict);
            }

            scratch = reader.ScratchBuffer;
            reader.EnsureEndOfRow(fieldCount, strict);
            _rowIndex++;
            return row;
        }

        public void ExpandRowToCanonicalLine(
            ReadOnlySpan<char> rawLine,
            bool strict,
            ref char[]? scratch,
            AxonCharBuffer canonicalLine)
        {
            canonicalLine.Clear();
            var fields = _fields;
            var fieldCount = fields.Length;
            var delimiter = _schema.Delimiter;
            var reader = new AxonRowReader(rawLine, delimiter, scratch);

            for (var fi = 0; fi < fieldCount; fi++)
            {
                if (fi > 0)
                {
                    canonicalLine.WriteChar(delimiter);
                }

                var hasToken = reader.TryReadNext(out var span, out var quoted, strict);
                ResolveCell(fi, hasToken, span, quoted, strict, out var isNull, out var resolvedValue);
                WriteCanonicalCell(canonicalLine, fields[fi], isNull, resolvedValue, delimiter, fi == 0, fieldCount == 1);
            }

            scratch = reader.ScratchBuffer;
            reader.EnsureEndOfRow(fieldCount, strict);
            _rowIndex++;
        }

        private static void WriteCanonicalCell(
            AxonCharBuffer canonicalLine,
            FieldDefinition field,
            bool isNull,
            string resolvedValue,
            char delimiter,
            bool isFirstField,
            bool isOnlyField)
        {
            if (isNull)
            {
                canonicalLine.WriteChar('_');
                return;
            }

            if (field.Type == AxonType.String)
            {
                canonicalLine.WriteString(resolvedValue, delimiter, isFirstField, isOnlyField);
                return;
            }

            canonicalLine.WriteRaw(resolvedValue.AsSpan());
        }

        private static string ResolveDictionaryToken(ReadOnlySpan<char> token, FieldDefinition field, bool strict)
        {
            var dict = field.DictionaryValues!;
            if (AxonFastParsing.TryParseInt32(token, out var idx) && (uint)idx < (uint)dict.Length)
            {
                return dict[idx];
            }

            if (strict)
            {
                throw new AxonParseException(
                    $"Invalid dictionary index '{token.ToString()}' for field '{field.Name}' (dictionary size {dict.Length}).");
            }

            return token.ToString();
        }

        private static long CheckedAddDelta(long previous, long delta, string fieldName, bool strict)
        {
            if (!strict)
            {
                return unchecked(previous + delta);
            }

            try
            {
                return checked(previous + delta);
            }
            catch (OverflowException ex)
            {
                throw new AxonParseException($"Integer delta overflow in field '{fieldName}'.", ex);
            }
        }

        private void ResolveCell(
            int fi,
            bool hasToken,
            ReadOnlySpan<char> span,
            bool quoted,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            var field = _fields[fi];
            if (!hasToken)
            {
                ResolveMissingTrailingCell(fi, field, strict, out isNull, out resolvedValue);
                return;
            }

            if (!quoted && span.Length == 1 && span[0] == '^')
            {
                ResolveRepeatMarker(fi, field, strict, out isNull, out resolvedValue);
                return;
            }

            if (!quoted && span.Length == 1 && span[0] == '_')
            {
                if (strict && !field.IsNullable)
                {
                    throw new AxonParseException($"Field '{field.Name}' is not nullable.");
                }

                isNull = true;
                resolvedValue = string.Empty;
                _prevValues[fi] = null;
                return;
            }

            if (!quoted && span.IsEmpty)
            {
                ResolveEmptyCell(fi, field, strict, out isNull, out resolvedValue);
                return;
            }

            ResolveExplicitCell(fi, field, span, strict, out isNull, out resolvedValue);
        }

        private void ResolveMissingTrailingCell(
            int fi,
            FieldDefinition field,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            var canOmit = field.HasDefault
                || (field.IsDeltaEncoded && field.Type == AxonType.Integer && _hasPrevInt[fi])
                || (field.IsDeltaEncoded && field.Type == AxonType.Timestamp && _hasPrevTs[fi] && _hasPrevTsDelta[fi])
                || field.Type == AxonType.String
                || field.IsNullable;

            if (!canOmit && strict)
            {
                throw new AxonParseException($"Row has too few fields (missing required field '{field.Name}').");
            }

            ResolveEmptyCell(fi, field, strict, out isNull, out resolvedValue);
        }

        private void ResolveRepeatMarker(
            int fi,
            FieldDefinition field,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            if (_rowIndex == 0)
            {
                if (strict)
                {
                    throw new AxonParseException($"Repeat marker '^' cannot appear on the first row (field '{field.Name}').");
                }

                isNull = true;
                resolvedValue = string.Empty;
                return;
            }

            var prev = _prevValues[fi];
            if (prev is null)
            {
                isNull = true;
                resolvedValue = string.Empty;
                return;
            }

            isNull = false;
            resolvedValue = prev;
        }

        private void ResolveEmptyCell(
            int fi,
            FieldDefinition field,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            if (field.IsDeltaEncoded && field.Type == AxonType.Integer)
            {
                ResolveEmptyDeltaInt(fi, field, strict, out isNull, out resolvedValue);
                return;
            }

            if (field.IsDeltaEncoded && field.Type == AxonType.Timestamp)
            {
                ResolveEmptyDeltaTimestamp(fi, field, strict, out isNull, out resolvedValue);
                return;
            }

            if (field.HasDefault)
            {
                ResolveDefaultCell(fi, field, strict, out isNull, out resolvedValue);
                return;
            }

            if (field.Type == AxonType.String)
            {
                isNull = false;
                resolvedValue = string.Empty;
                _prevValues[fi] = resolvedValue;
                return;
            }

            if (field.IsNullable)
            {
                isNull = true;
                resolvedValue = string.Empty;
                _prevValues[fi] = null;
                return;
            }

            if (strict)
            {
                throw new AxonParseException($"Field '{field.Name}' is not nullable.");
            }

            isNull = true;
            resolvedValue = string.Empty;
            _prevValues[fi] = null;
        }

        private void ResolveEmptyDeltaInt(
            int fi,
            FieldDefinition field,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            if (!_hasPrevInt[fi])
            {
                if (strict)
                {
                    throw new AxonParseException($"Delta integer field '{field.Name}' requires an initial anchor value.");
                }

                _prevInts[fi] = 0;
                _hasPrevInt[fi] = true;
                isNull = false;
                resolvedValue = "0";
                _prevValues[fi] = resolvedValue;
                return;
            }

            var next = CheckedAddDelta(_prevInts[fi], 1, field.Name, strict);
            _prevInts[fi] = next;
            isNull = false;
            resolvedValue = next.ToString(CultureInfo.InvariantCulture);
            _prevValues[fi] = resolvedValue;
        }

        private void ResolveEmptyDeltaTimestamp(
            int fi,
            FieldDefinition field,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            if (!_hasPrevTs[fi] || !_hasPrevTsDelta[fi])
            {
                if (strict)
                {
                    throw new AxonParseException($"Delta timestamp field '{field.Name}' requires an anchor and initial delta before repeating.");
                }

                isNull = true;
                resolvedValue = string.Empty;
                _prevValues[fi] = null;
                return;
            }

            var next = _prevTimestamps[fi].AddSeconds(_prevTsDeltas[fi]);
            _prevTimestamps[fi] = next;
            isNull = false;
            resolvedValue = FormatUtcIso8601(next);
            _prevValues[fi] = resolvedValue;
        }

        private void ResolveDefaultCell(
            int fi,
            FieldDefinition field,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            if (field.DefaultRawValue is null)
            {
                if (strict && !field.IsNullable)
                {
                    throw new AxonParseException($"Field '{field.Name}' is not nullable.");
                }

                isNull = true;
                resolvedValue = string.Empty;
                _prevValues[fi] = null;
                return;
            }

            isNull = false;
            resolvedValue = field.DictionaryValues is not null
                ? ResolveDictionaryToken(field.DefaultRawValue.AsSpan(), field, strict)
                : field.DefaultRawValue;
            _prevValues[fi] = resolvedValue;
        }

        private void ResolveExplicitCell(
            int fi,
            FieldDefinition field,
            ReadOnlySpan<char> span,
            bool strict,
            out bool isNull,
            out string resolvedValue)
        {
            isNull = false;
            if (field.DictionaryValues is not null)
            {
                resolvedValue = ResolveDictionaryToken(span, field, strict);
                _prevValues[fi] = resolvedValue;
                return;
            }

            if (field.IsDeltaEncoded && field.Type == AxonType.Integer)
            {
                resolvedValue = ResolveExplicitDeltaInt(fi, field, span, strict);
                _prevValues[fi] = resolvedValue;
                return;
            }

            if (field.IsDeltaEncoded && field.Type == AxonType.Timestamp)
            {
                resolvedValue = ResolveExplicitDeltaTimestamp(fi, field, span, strict);
                _prevValues[fi] = resolvedValue;
                return;
            }

            resolvedValue = span.ToString();
            _prevValues[fi] = resolvedValue;
        }

        private string ResolveExplicitDeltaInt(int fi, FieldDefinition field, ReadOnlySpan<char> span, bool strict)
        {
            if (!TryParseSignedInt64(span, out var parsed))
            {
                if (strict)
                {
                    throw new AxonParseException($"Invalid integer delta '{span.ToString()}' for field '{field.Name}'.");
                }

                return "0";
            }

            var actual = _hasPrevInt[fi]
                ? CheckedAddDelta(_prevInts[fi], parsed, field.Name, strict)
                : parsed;
            _prevInts[fi] = actual;
            _hasPrevInt[fi] = true;
            return actual.ToString(CultureInfo.InvariantCulture);
        }

        private string ResolveExplicitDeltaTimestamp(int fi, FieldDefinition field, ReadOnlySpan<char> span, bool strict)
        {
            if (!_hasPrevTs[fi] || span.Contains('T') || span.IndexOf('+') > 0)
            {
                if (AxonFastParsing.TryParseTimestamp(span, _schema.BaseDate, out var absolute))
                {
                    if (absolute.Kind == DateTimeKind.Utc)
                    {
                        _prevTimestamps[fi] = absolute;
                        _hasPrevTs[fi] = true;
                        _hasPrevTsDelta[fi] = false;
                    }

                    return FormatUtcIso8601(absolute);
                }

                if (strict)
                {
                    throw new AxonParseException($"Invalid timestamp '{span.ToString()}' for field '{field.Name}'.");
                }

                return span.ToString();
            }

            if (TryParseSignedInt64(span, out var deltaSec))
            {
                var next = _prevTimestamps[fi].AddSeconds(deltaSec);
                _prevTimestamps[fi] = next;
                _prevTsDeltas[fi] = deltaSec;
                _hasPrevTsDelta[fi] = true;
                return FormatUtcIso8601(next);
            }

            if (strict)
            {
                throw new AxonParseException($"Invalid timestamp delta '{span.ToString()}' for field '{field.Name}'.");
            }

            return span.ToString();
        }
    }
}
