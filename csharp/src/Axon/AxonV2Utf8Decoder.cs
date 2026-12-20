using System.Globalization;
using System.Text;
using System.Text.Unicode;

namespace Axon;

internal sealed class AxonV2Utf8Decoder(Schema schema)
{
    private readonly FieldDefinition[] _fields = schema.Fields;
    private readonly byte _delimiter = (byte)schema.Delimiter;
    private readonly DateTime? _baseDate = schema.BaseDate;
    private readonly byte[]?[] _defaults = EncodeDefaults(schema.Fields);
    private readonly byte[][]?[] _dictionaries = EncodeDictionaries(schema.Fields);
    private ColumnState[] _previous = new ColumnState[schema.Fields.Length];
    private ColumnState[] _current = new ColumnState[schema.Fields.Length];
    private int _rowCount;

    internal enum ValueKind : byte
    {
        Null,
        Text,
        Integer,
        Timestamp,
    }

    public Span<ColumnState> Columns => _previous;

    public AxonV2Decoder.AxonV2RowState CreateLegacyState() => new(schema, _previous, _rowCount);

    public bool TryReadRow(ReadOnlySpan<byte> line, ReadOnlyMemory<byte> memory, bool strict, ref byte[]? scratch)
    {
        if (!Utf8.IsValid(line))
        {
            return false;
        }

        var reader = new AxonUtf8RowReader(line, _delimiter, scratch);
        try
        {
            for (var i = 0; i < _fields.Length; i++)
            {
                var start = reader.Position;
                _ = reader.TryReadNext(out var token, out var quoted, strict);
                if (!TryResolve(i, token, memory, start, quoted, strict))
                {
                    return false;
                }
            }

            if (strict && !reader.IsAtEnd)
            {
                return false;
            }
        }
        finally
        {
            scratch = reader.ScratchBuffer;
        }

        // Keep the previous row intact until every field in the current row is resolved.
        (_previous, _current) = (_current, _previous);
        _rowCount++;
        return true;
    }

    private static bool TryAdvanceInteger(ref ColumnState state, long delta, bool strict)
    {
        var previous = state.Integer.GetValueOrDefault();
        var next = unchecked(previous + delta);
        if (strict && ((previous ^ next) & (delta ^ next)) < 0)
        {
            return false;
        }

        state.Integer = next;
        state.Value = new(default, next, ValueKind.Integer);
        return true;
    }

    private static bool TryAdvanceTimestamp(ref ColumnState state, long delta)
    {
        var previous = state.Timestamp.GetValueOrDefault();
        var ticks = previous.Ticks;
        if (delta < -(ticks / TimeSpan.TicksPerSecond) || delta > (DateTime.MaxValue.Ticks - ticks) / TimeSpan.TicksPerSecond)
        {
            return false;
        }

        var next = previous.AddSeconds(delta);
        state.Timestamp = next;
        state.TimestampDelta = delta;
        state.Value = new(default, next.Ticks, ValueKind.Timestamp);
        return true;
    }

    private static bool IsDecimal(ReadOnlySpan<byte> token)
    {
        var start = !token.IsEmpty && token[0] is (byte)'-' or (byte)'+' ? 1 : 0;
        var digits = token[start..];
        var point = digits.IndexOfAnyExceptInRange((byte)'0', (byte)'9');
        return point < 0
            ? !digits.IsEmpty
            : digits.Length > 1 && digits[point] == (byte)'.' && digits[(point + 1)..].IndexOfAnyExceptInRange((byte)'0', (byte)'9') < 0;
    }

    private static byte[]?[] EncodeDefaults(FieldDefinition[] fields)
    {
        var defaults = new byte[]?[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].DefaultRawValue is { } value)
            {
                defaults[i] = Encoding.UTF8.GetBytes(value);
            }
        }

        return defaults;
    }

    private static byte[][]?[] EncodeDictionaries(FieldDefinition[] fields)
    {
        var dictionaries = new byte[][]?[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].DictionaryValues is { } values)
            {
                dictionaries[i] = Array.ConvertAll(values, Encoding.UTF8.GetBytes);
            }
        }

        return dictionaries;
    }

#pragma warning disable S3776 // Hot-path v2 UTF-8 cell resolver handles repeat, default, null, and delta inline.
    private bool TryResolve(int index, ReadOnlySpan<byte> token, ReadOnlyMemory<byte> memory, int start, bool quoted, bool strict)
#pragma warning restore S3776
    {
        var field = _fields[index];
        ref var state = ref _current[index];
        ref readonly var previous = ref _previous[index];
        if (!quoted && token.Length == 1 && token[0] == (byte)'^')
        {
            state = previous;
            return !strict || _rowCount != 0;
        }

        if (field.IsDeltaEncoded)
        {
            state.Integer = previous.Integer;
            state.Timestamp = previous.Timestamp;
            state.TimestampDelta = previous.TimestampDelta;
        }

        state.DecodedText = null;
        if (!quoted && token.Length == 1 && token[0] == (byte)'_')
        {
            state.Value = default;
            return !strict || field.IsNullable;
        }

        if (!quoted && token.IsEmpty)
        {
            if (field.IsDeltaEncoded && field.Type == AxonType.Integer)
            {
                if (strict && !state.Integer.HasValue)
                {
                    return false;
                }

                return TryAdvanceInteger(ref state, state.Integer.HasValue ? 1 : 0, strict);
            }

            if (field.IsDeltaEncoded && field.Type == AxonType.Timestamp)
            {
                if (state.Timestamp.HasValue && state.TimestampDelta is { } delta)
                {
                    return TryAdvanceTimestamp(ref state, delta);
                }

                state.Value = default;
                return !strict;
            }

            if (!field.HasDefault || _defaults[index] is not { } defaultValue)
            {
                state.Value = !field.HasDefault && field.Type == AxonType.String
                    ? new(default, 0, ValueKind.Text)
                    : default;
                return state.Value.Kind != ValueKind.Null || !strict || field.IsNullable;
            }

            state.DecodedText = field.Type == AxonType.String ? field.DefaultRawValue : null;
            return TryResolveValue(index, defaultValue, defaultValue, 0, strict, ref state);
        }

        return TryResolveValue(index, token, quoted ? default : memory, start, strict, ref state);
    }

#pragma warning disable S3776 // Hot-path v2 UTF-8 scalar decoder dispatches dictionary and typed values inline.
    private bool TryResolveValue(int index, ReadOnlySpan<byte> token, ReadOnlyMemory<byte> memory, int start, bool strict, ref ColumnState state)
#pragma warning restore S3776
    {
        var field = _fields[index];
        if (_dictionaries[index] is { } dictionary)
        {
            if (!AxonFastParsingUtf8.TryParseInt32(token, out var entry) || (uint)entry >= (uint)dictionary.Length)
            {
                return false;
            }

            state.Value = new(dictionary[entry], 0, ValueKind.Text);
            state.DecodedText = field.DictionaryValues![entry];
            return true;
        }

        switch (field.Type)
        {
            case AxonType.Integer:
                if (!AxonFastParsingUtf8.TryParseInt64(token, out var integer))
                {
                    return false;
                }

                if (field.IsDeltaEncoded)
                {
                    return TryAdvanceInteger(ref state, integer, strict);
                }

                state.Value = new(default, integer, ValueKind.Integer);
                return true;
            case AxonType.Timestamp:
                return TryResolveTimestamp(token, field.IsDeltaEncoded, ref state);
            case AxonType.Decimal:
                if (!IsDecimal(token))
                {
                    return false;
                }

                break;
            case AxonType.Boolean:
                if (token.Length != 1 || token[0] is not ((byte)'0' or (byte)'1'))
                {
                    return false;
                }

                break;
        }

        ReadOnlyMemory<byte> text = default;
        if (!token.IsEmpty)
        {
            text = memory.IsEmpty ? token.ToArray() : memory.Slice(start, token.Length);
        }

        state.Value = new(text, 0, ValueKind.Text);
        return true;
    }

    private bool TryResolveTimestamp(ReadOnlySpan<byte> token, bool isDelta, ref ColumnState state)
    {
        if (isDelta && state.Timestamp.HasValue && !token.Contains((byte)'T') && token.IndexOf((byte)'+') <= 0)
        {
            return AxonFastParsingUtf8.TryParseInt64(token, out var delta) && TryAdvanceTimestamp(ref state, delta);
        }

        // Timestamp anchors use the same grammar as the UTF-16 CompactLlm decoder.
        if (token.Length > 64)
        {
            return false;
        }

        Span<char> chars = stackalloc char[64];
        var length = Encoding.UTF8.GetChars(token, chars);
        if (!AxonFastParsing.TryParseTimestamp(chars[..length], _baseDate, out var timestamp) || timestamp.Kind != DateTimeKind.Utc)
        {
            return false;
        }

        if (isDelta)
        {
            state.Timestamp = timestamp;
            state.TimestampDelta = null;
        }

        state.Value = new(default, timestamp.Ticks, ValueKind.Timestamp);
        return true;
    }

    internal readonly record struct CellValue(ReadOnlyMemory<byte> Text, long Number, ValueKind Kind)
    {
        public DateTime Timestamp => new(Number, DateTimeKind.Utc);

        public string? GetLegacyText() => Kind switch
        {
            ValueKind.Text => Encoding.UTF8.GetString(Text.Span),
            ValueKind.Integer => Number.ToString(CultureInfo.InvariantCulture),
            ValueKind.Timestamp => AxonV2Decoder.FormatUtcIso8601(Timestamp),
            _ => null,
        };
    }

    internal struct ColumnState
    {
        public CellValue Value;
        public string? DecodedText;
        public long? Integer;
        public DateTime? Timestamp;
        public long? TimestampDelta;
    }
}
