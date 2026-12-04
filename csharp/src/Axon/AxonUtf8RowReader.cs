using System.Buffers;
using System.Buffers.Text;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace Axon;

/// <summary>
/// Single-pass, zero-copy-on-fast-path native UTF-8 SIMD bitmask row field reader for AXON rows.
/// </summary>
public ref struct AxonUtf8RowReader
{
#if NET11_0_OR_GREATER
    private const NumberStyles FloatStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
#endif

    private static readonly SearchValues<byte> PipeDelims = SearchValues.Create("|\"\\"u8);
    private static readonly SearchValues<byte> CommaDelims = SearchValues.Create(",\"\\"u8);
    private static readonly SearchValues<byte> TabDelims = SearchValues.Create("\t\"\\"u8);

    private readonly ReadOnlySpan<byte> _line;
    private readonly byte _delimiter;
    private readonly SearchValues<byte> _delims;
    private readonly AxonStringCache? _stringCache;
    private int _pos;
    private bool _finished;
    private ulong _delimBits;
    private int _chunkStart;
    private byte[]? _scratch;

    /// <summary>
    /// Initializes a new instance of the <see cref="AxonUtf8RowReader"/> struct.
    /// </summary>
    /// <param name="line">The raw UTF-8 row line span (without line breaks).</param>
    /// <param name="delimiter">The ASCII field delimiter byte.</param>
    /// <param name="scratch">Optional reusable scratch buffer for escaped/quoted fields.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AxonUtf8RowReader(ReadOnlySpan<byte> line, byte delimiter = (byte)'|', byte[]? scratch = null, AxonStringCache? stringCache = null)
    {
        _line = line;
        _delimiter = delimiter;
        _delims = GetDelims(delimiter);
        _stringCache = stringCache;
        _pos = 0;
        _finished = line.IsEmpty;
        _delimBits = 0;
        _chunkStart = 0;
        _scratch = scratch;
    }

    /// <summary>
    /// Gets the reusable scratch buffer (which may have been rented lazily during reading).
    /// </summary>
    public readonly byte[]? ScratchBuffer => _scratch;

    /// <summary>
    /// Gets a value indicating whether all fields in the row have been consumed.
    /// </summary>
    public readonly bool IsAtEnd => _finished;

    /// <summary>
    /// Reads the next UTF-8 field from the row using a register-resident SIMD bitmask cursor.
    /// </summary>
    /// <param name="value">The decoded UTF-8 byte span.</param>
    /// <param name="wasQuotedOrEscaped"><c>true</c> if the field contained quotes or escape sequences.</param>
    /// <param name="strict">Whether strict syntax validation is enforced.</param>
    /// <returns><c>true</c> if a field was read; <c>false</c> at end of row.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public bool TryReadNext(out ReadOnlySpan<byte> value, out bool wasQuotedOrEscaped, bool strict = false)
    {
        if (_delimBits != 0)
        {
            var bit = BitOperations.TrailingZeroCount(_delimBits);
            _delimBits &= _delimBits - 1;
            var delimIdx = _chunkStart + bit;
            value = _line[_pos..delimIdx];
            wasQuotedOrEscaped = false;
            _pos = delimIdx + 1;
            return true;
        }

        if (_finished)
        {
            value = default;
            wasQuotedOrEscaped = false;
            return false;
        }

        if (_pos >= _line.Length)
        {
            _finished = true;
            value = [];
            wasQuotedOrEscaped = false;
            return true;
        }

        return RefillAndReadNext(out value, out wasQuotedOrEscaped, strict);
    }

    /// <summary>
    /// Reads and discards the next field.
    /// </summary>
    /// <param name="strict">Whether strict syntax validation is enforced.</param>
    /// <returns><c>true</c> if a field was skipped; otherwise <c>false</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool SkipNext(bool strict = false) => TryReadNext(out _, out _, strict);

    /// <summary>
    /// Verifies in strict mode that no unexpected extra fields remain on the current row.
    /// </summary>
    /// <param name="expectedColumnCount">The expected schema column count.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EnsureEndOfRow(int expectedColumnCount, bool strict)
    {
        if (!strict || _finished)
        {
            return;
        }

        var extra = 0;
        while (TryReadNext(out _, out _, strict: true))
        {
            extra++;
        }

        if (extra > 0)
        {
            throw new AxonParseException(
                $"Row has {expectedColumnCount + extra} fields, expected {expectedColumnCount}.");
        }
    }

    /// <summary>
    /// Reads a UTF-8 string field into a CLR <see cref="string"/>.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether <c>_</c> null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The decoded string or <c>null</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string? ReadString(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<string?>(fieldName, strict, null);
        }

        if (!quoted && span.Length == 1 && span[0] == (byte)'_')
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (span.IsEmpty)
        {
            return string.Empty;
        }

        return _stringCache is not null ? _stringCache.GetOrAddUtf8(span) : Encoding.UTF8.GetString(span);
    }

    /// <summary>
    /// Reads a 32-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed integer value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int ReadInt32(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0;
        }

        if (AxonFastParsingUtf8.TryParseInt32(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Integer", span);
        }

        return AxonFastParsingUtf8.TryParseInt64(span, out var lv) ? unchecked((int)lv) : 0;
    }

    /// <summary>
    /// Reads a nullable 32-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable integer value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int? ReadNullableInt32(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<int?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseInt32(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Integer", span);
        }

        return AxonFastParsingUtf8.TryParseInt64(span, out var lv) ? unchecked((int)lv) : null;
    }

    /// <summary>
    /// Reads a 64-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed 64-bit integer value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long ReadInt64(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0L);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0L;
        }

        if (AxonFastParsingUtf8.TryParseInt64(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Int64", span);
        }

        return 0L;
    }

    /// <summary>
    /// Reads a nullable 64-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable 64-bit integer value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public long? ReadNullableInt64(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<long?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseInt64(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Int64", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a 16-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed 16-bit integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short ReadInt16(string fieldName, bool strict)
    {
        var v = ReadInt32(fieldName, strict);
        if (strict && (v < short.MinValue || v > short.MaxValue))
        {
            throw new AxonParseException($"Value {v} out of range for Int16 field '{fieldName}'.");
        }

        return unchecked((short)v);
    }

    /// <summary>
    /// Reads a nullable 16-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable 16-bit integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short? ReadNullableInt16(string fieldName, bool schemaNullable, bool strict)
    {
        var v = ReadNullableInt32(fieldName, schemaNullable, strict);
        if (!v.HasValue)
        {
            return null;
        }

        if (strict && (v.Value < short.MinValue || v.Value > short.MaxValue))
        {
            throw new AxonParseException($"Value {v.Value} out of range for Int16 field '{fieldName}'.");
        }

        return unchecked((short)v.Value);
    }

    /// <summary>
    /// Reads a byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed byte value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ReadByte(string fieldName, bool strict)
    {
        var v = ReadInt32(fieldName, strict);
        if (strict && (uint)v > byte.MaxValue)
        {
            throw new AxonParseException($"Value {v} out of range for Byte field '{fieldName}'.");
        }

        return unchecked((byte)v);
    }

    /// <summary>
    /// Reads a nullable byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable byte value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte? ReadNullableByte(string fieldName, bool schemaNullable, bool strict)
    {
        var v = ReadNullableInt32(fieldName, schemaNullable, strict);
        if (!v.HasValue)
        {
            return null;
        }

        if (strict && (uint)v.Value > byte.MaxValue)
        {
            throw new AxonParseException($"Value {v.Value} out of range for Byte field '{fieldName}'.");
        }

        return unchecked((byte)v.Value);
    }

    /// <summary>
    /// Reads a signed byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed signed byte.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte ReadSByte(string fieldName, bool strict)
    {
        var v = ReadInt32(fieldName, strict);
        if (strict && (v < sbyte.MinValue || v > sbyte.MaxValue))
        {
            throw new AxonParseException($"Value {v} out of range for SByte field '{fieldName}'.");
        }

        return unchecked((sbyte)v);
    }

    /// <summary>
    /// Reads a nullable signed byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable signed byte.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte? ReadNullableSByte(string fieldName, bool schemaNullable, bool strict)
    {
        var v = ReadNullableInt32(fieldName, schemaNullable, strict);
        if (!v.HasValue)
        {
            return null;
        }

        if (strict && (v.Value < sbyte.MinValue || v.Value > sbyte.MaxValue))
        {
            throw new AxonParseException($"Value {v.Value} out of range for SByte field '{fieldName}'.");
        }

        return unchecked((sbyte)v.Value);
    }

    /// <summary>
    /// Reads a 16-bit unsigned integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed 16-bit unsigned integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadUInt16(string fieldName, bool strict)
    {
        var v = ReadUInt32(fieldName, strict);
        if (strict && v > ushort.MaxValue)
        {
            throw new AxonParseException($"Value {v} out of range for UInt16 field '{fieldName}'.");
        }

        return unchecked((ushort)v);
    }

    /// <summary>
    /// Reads a nullable 16-bit unsigned integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable 16-bit unsigned integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort? ReadNullableUInt16(string fieldName, bool schemaNullable, bool strict)
    {
        var v = ReadNullableUInt32(fieldName, schemaNullable, strict);
        if (!v.HasValue)
        {
            return null;
        }

        if (strict && v.Value > ushort.MaxValue)
        {
            throw new AxonParseException($"Value {v.Value} out of range for UInt16 field '{fieldName}'.");
        }

        return unchecked((ushort)v.Value);
    }

    /// <summary>
    /// Reads a 32-bit unsigned integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed unsigned integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint ReadUInt32(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0u);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0u;
        }

        if (AxonFastParsingUtf8.TryParseUInt32(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "UInt32", span);
        }

        return 0u;
    }

    /// <summary>
    /// Reads a nullable 32-bit unsigned integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable unsigned integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public uint? ReadNullableUInt32(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<uint?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseUInt32(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "UInt32", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a 64-bit unsigned integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed 64-bit unsigned integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong ReadUInt64(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0ul);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0ul;
        }

        if (AxonFastParsingUtf8.TryParseUInt64(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "UInt64", span);
        }

        return 0ul;
    }

    /// <summary>
    /// Reads a nullable 64-bit unsigned integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable 64-bit unsigned integer.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ulong? ReadNullableUInt64(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<ulong?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseUInt64(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "UInt64", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="decimal"/> field, using .NET 11 single-pass <c>TryParsePartial</c> when available.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed decimal value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal ReadDecimal(string fieldName, bool strict)
    {
#if NET11_0_OR_GREATER
        if (TryReadDecimalPartial(out var fast))
        {
            return fast;
        }
#endif
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0m);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0m;
        }

        if (AxonFastParsingUtf8.TryParseDecimal(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Decimal", span);
        }

        return 0m;
    }

    /// <summary>
    /// Reads a nullable <see cref="decimal"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable decimal value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal? ReadNullableDecimal(string fieldName, bool schemaNullable, bool strict)
    {
#if NET11_0_OR_GREATER
        if (TryReadDecimalPartial(out var fast))
        {
            return fast;
        }
#endif
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<decimal?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseDecimal(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Decimal", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a double-precision floating-point field, using .NET 11 single-pass <c>TryParsePartial</c> when available.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed double value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double ReadDouble(string fieldName, bool strict)
    {
#if NET11_0_OR_GREATER
        if (TryReadDoublePartial(out var fast))
        {
            return fast;
        }
#endif
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0.0);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0.0;
        }

        if (AxonFastParsingUtf8.TryParseDouble(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Float", span);
        }

        return 0.0;
    }

    /// <summary>
    /// Reads a nullable double-precision floating-point field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable double value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double? ReadNullableDouble(string fieldName, bool schemaNullable, bool strict)
    {
#if NET11_0_OR_GREATER
        if (TryReadDoublePartial(out var fast))
        {
            return fast;
        }
#endif
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<double?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseDouble(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Float", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a single-precision floating-point field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed float value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float ReadFloat(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, 0.0f);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0.0f;
        }

        if (AxonFastParsingUtf8.TryParseFloat(span, out var value))
        {
            if (strict && float.IsInfinity(value) && !span.SequenceEqual("Infinity"u8) && !span.SequenceEqual("-Infinity"u8))
            {
                ThrowInvalidValue(fieldName, "Single", span);
            }

            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Single", span);
        }

        return 0.0f;
    }

    /// <summary>
    /// Reads a nullable single-precision floating-point field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable float value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float? ReadNullableFloat(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<float?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseFloat(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Single", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="Half"/> floating-point field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed half value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Half ReadHalf(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(Half));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        if (AxonFastParsingUtf8.TryParseHalf(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Half", span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable <see cref="Half"/> floating-point field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable half value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Half? ReadNullableHalf(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<Half?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseHalf(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Half", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a boolean field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed boolean value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool ReadBool(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, false);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return false;
        }

        if (AxonFastParsingUtf8.TryParseBoolean(span, strict, out var value))
        {
            return value;
        }

        ThrowInvalidValue(fieldName, "Boolean", span);
        return false;
    }

    /// <summary>
    /// Reads a nullable boolean field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable boolean value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool? ReadNullableBool(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<bool?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseBoolean(span, strict, out var value))
        {
            return value;
        }

        ThrowInvalidValue(fieldName, "Boolean", span);
        return null;
    }

    /// <summary>
    /// Reads a <see cref="DateTime"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="DateTime"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateTime ReadDateTime(string fieldName, DateTime? baseDate, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(DateTime));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        if (AxonFastParsingUtf8.TryParseTimestamp(span, baseDate, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Timestamp", span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable <see cref="DateTime"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="DateTime"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateTime? ReadNullableDateTime(string fieldName, bool schemaNullable, DateTime? baseDate, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<DateTime?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseTimestamp(span, baseDate, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Timestamp", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="DateTimeOffset"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="DateTimeOffset"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateTimeOffset ReadDateTimeOffset(string fieldName, DateTime? baseDate, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(DateTimeOffset));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        if (AxonFastParsingUtf8.TryParseDateTimeOffset(span, baseDate, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "DateTimeOffset", span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable <see cref="DateTimeOffset"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="DateTimeOffset"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateTimeOffset? ReadNullableDateTimeOffset(string fieldName, bool schemaNullable, DateTime? baseDate, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<DateTimeOffset?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseDateTimeOffset(span, baseDate, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "DateTimeOffset", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="DateOnly"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="DateOnly"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateOnly ReadDateOnly(string fieldName, DateTime? baseDate, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(DateOnly));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        if (AxonFastParsingUtf8.TryParseTimestamp(span, baseDate, out var dt))
        {
            return DateOnly.FromDateTime(dt);
        }

        if (DateOnly.TryParse(Encoding.UTF8.GetString(span), CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "DateOnly", span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable <see cref="DateOnly"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="baseDate">Optional time-series base date.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="DateOnly"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DateOnly? ReadNullableDateOnly(string fieldName, bool schemaNullable, DateTime? baseDate, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<DateOnly?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsingUtf8.TryParseTimestamp(span, baseDate, out var dt))
        {
            return DateOnly.FromDateTime(dt);
        }

        if (DateOnly.TryParse(Encoding.UTF8.GetString(span), CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "DateOnly", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="TimeOnly"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="TimeOnly"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeOnly ReadTimeOnly(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(TimeOnly));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        if (TimeOnly.TryParse(Encoding.UTF8.GetString(span), CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "TimeOnly", span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable <see cref="TimeOnly"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="TimeOnly"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeOnly? ReadNullableTimeOnly(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<TimeOnly?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (TimeOnly.TryParse(Encoding.UTF8.GetString(span), CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "TimeOnly", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="TimeSpan"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="TimeSpan"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan ReadTimeSpan(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(TimeSpan));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        if (Utf8Parser.TryParse(span, out TimeSpan value, out var consumed) && consumed == span.Length)
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "TimeSpan", span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable <see cref="TimeSpan"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="TimeSpan"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TimeSpan? ReadNullableTimeSpan(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<TimeSpan?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (Utf8Parser.TryParse(span, out TimeSpan value, out var consumed) && consumed == span.Length)
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "TimeSpan", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="Guid"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="Guid"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Guid ReadGuid(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, Guid.Empty);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return Guid.Empty;
        }

        if (Utf8Parser.TryParse(span, out Guid value, out var consumed) && consumed == span.Length)
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Guid", span);
        }

        return Guid.Empty;
    }

    /// <summary>
    /// Reads a nullable <see cref="Guid"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="Guid"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Guid? ReadNullableGuid(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<Guid?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (Utf8Parser.TryParse(span, out Guid value, out var consumed) && consumed == span.Length)
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Guid", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="char"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed char value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public char ReadChar(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, '\0');
        }

        if (!quoted && span.Length == 1 && span[0] == (byte)'_')
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return '\0';
        }

        if (span.Length == 1 && span[0] < 0x80)
        {
            return (char)span[0];
        }

        var str = Encoding.UTF8.GetString(span);
        if (str.Length == 1)
        {
            return str[0];
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Char", span);
        }

        return str.Length > 0 ? str[0] : '\0';
    }

    /// <summary>
    /// Reads a nullable <see cref="char"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable char value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public char? ReadNullableChar(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<char?>(fieldName, strict, null);
        }

        if ((!quoted && span.Length == 1 && span[0] == (byte)'_') || span.IsEmpty)
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (span.Length == 1 && span[0] < 0x80)
        {
            return (char)span[0];
        }

        var str = Encoding.UTF8.GetString(span);
        if (str.Length == 1)
        {
            return str[0];
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Char", span);
        }

        return str[0];
    }

    /// <summary>
    /// Reads a <see cref="Uri"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="Uri"/> or <c>null</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Uri? ReadUri(string fieldName, bool schemaNullable, bool strict)
    {
        var str = ReadString(fieldName, schemaNullable, strict);
        if (string.IsNullOrEmpty(str))
        {
            return null;
        }

        if (Uri.TryCreate(str, UriKind.RelativeOrAbsolute, out var uri))
        {
            return uri;
        }

        if (strict)
        {
            throw new AxonParseException($"Invalid Uri value '{str}' for field '{fieldName}'.");
        }

        return null;
    }

    /// <summary>
    /// Reads an enum field.
    /// </summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed enum value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TEnum ReadEnum<TEnum>(string fieldName, bool strict)
        where TEnum : struct, Enum
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, default(TEnum));
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return default;
        }

        var str = Encoding.UTF8.GetString(span);
        if (Enum.TryParse<TEnum>(str, ignoreCase: true, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, typeof(TEnum).Name, span);
        }

        return default;
    }

    /// <summary>
    /// Reads a nullable enum field.
    /// </summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable enum value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TEnum? ReadNullableEnum<TEnum>(string fieldName, bool schemaNullable, bool strict)
        where TEnum : struct, Enum
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<TEnum?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        var str = Encoding.UTF8.GetString(span);
        if (Enum.TryParse<TEnum>(str, ignoreCase: true, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, typeof(TEnum).Name, span);
        }

        return null;
    }

    /// <summary>
    /// Reads a Base64-encoded binary field directly from UTF-8 bytes with zero string allocation.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The decoded byte array or <c>null</c>.</returns>
    public byte[]? ReadBytes(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<byte[]?>(fieldName, strict, null);
        }

        if (!quoted && span.Length == 1 && span[0] == (byte)'_')
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (span.IsEmpty)
        {
            return [];
        }

        var maxLen = Base64.GetMaxDecodedFromUtf8Length(span.Length);
        var rented = ArrayPool<byte>.Shared.Rent(maxLen);
        try
        {
            var status = Base64.DecodeFromUtf8(span, rented, out _, out var written, isFinalBlock: true);
            if (status == OperationStatus.Done)
            {
                return rented.AsSpan(0, written).ToArray();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Bytes", span);
        }

        return null;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static SearchValues<byte> GetDelims(byte delimiter) => delimiter switch
    {
        (byte)'|' => PipeDelims,
        (byte)',' => CommaDelims,
        (byte)'\t' => TabDelims,
        _ => SearchValues.Create((ReadOnlySpan<byte>)[delimiter, (byte)'"', (byte)'\\']),
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNullOrEmpty(ReadOnlySpan<byte> span, bool quoted) =>
        span.IsEmpty || (!quoted && span.Length == 1 && span[0] == (byte)'_');

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T HandleMissingField<T>(string fieldName, bool strict, T fallback)
    {
        if (strict)
        {
            throw new AxonParseException($"Missing value for field '{fieldName}'.");
        }

        return fallback;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNonNullable(string fieldName) =>
        throw new AxonParseException($"Null value not allowed for non-nullable field '{fieldName}'.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidValue(string fieldName, string expectedType, ReadOnlySpan<byte> raw) =>
        throw new AxonParseException($"Invalid {expectedType} value '{Encoding.UTF8.GetString(raw)}' for field '{fieldName}'.");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte DecodeEscapeByte(byte esc) => esc switch
    {
        (byte)'n' => (byte)'\n',
        (byte)'r' => (byte)'\r',
        (byte)'t' => (byte)'\t',
        _ => esc,
    };

#if NET11_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryReadDoublePartial(out double value)
    {
        if (_delimBits != 0 || _finished || _pos >= _line.Length)
        {
            value = 0;
            return false;
        }

        var b = _line[_pos];
        if ((uint)(b - (byte)'0') > 9u && b is not (byte)'-' and not (byte)'.' and not (byte)'+')
        {
            value = 0;
            return false;
        }

        var rem = _line[_pos..];
        if (AxonFastParsingUtf8.IsHexFloatLiteral(rem))
        {
            value = 0;
            return false;
        }

        if (double.TryParsePartial(rem, FloatStyles, CultureInfo.InvariantCulture, out value, out var consumed)
            && consumed > 0)
        {
            var nextPos = _pos + consumed;
            if (nextPos == _line.Length)
            {
                _pos = _line.Length;
                _finished = true;
                return true;
            }

            if (_line[nextPos] == _delimiter)
            {
                _pos = nextPos + 1;
                return true;
            }
        }

        value = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryReadDecimalPartial(out decimal value)
    {
        if (_delimBits != 0 || _finished || _pos >= _line.Length)
        {
            value = 0;
            return false;
        }

        var b = _line[_pos];
        if ((uint)(b - (byte)'0') > 9u && b is not (byte)'-' and not (byte)'.' and not (byte)'+')
        {
            value = 0;
            return false;
        }

        var rem = _line[_pos..];
        if (decimal.TryParsePartial(rem, FloatStyles, CultureInfo.InvariantCulture, out value, out var consumed)
            && consumed > 0)
        {
            var nextPos = _pos + consumed;
            if (nextPos == _line.Length)
            {
                _pos = _line.Length;
                _finished = true;
                return true;
            }

            if (_line[nextPos] == _delimiter)
            {
                _pos = nextPos + 1;
                return true;
            }
        }

        value = 0;
        return false;
    }
#endif

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private bool RefillAndReadNext(out ReadOnlySpan<byte> value, out bool wasQuotedOrEscaped, bool strict)
    {
        var lineLen = _line.Length;
        var scan = _pos;
        ref var src = ref MemoryMarshal.GetReference(_line);

        if (Vector256.IsHardwareAccelerated && lineLen - scan >= 32)
        {
            var vDelim = Vector256.Create(_delimiter);
            var vQuote = Vector256.Create((byte)'"');
            var vSlash = Vector256.Create((byte)'\\');

            while (scan + 32 <= lineLen)
            {
                var v = Vector256.LoadUnsafe(ref Unsafe.Add(ref src, scan));
                var specialMask = (Vector256.Equals(v, vQuote) | Vector256.Equals(v, vSlash)).ExtractMostSignificantBits();
                var delimMask = Vector256.Equals(v, vDelim).ExtractMostSignificantBits();

                if (specialMask == 0)
                {
                    if (delimMask != 0)
                    {
                        return ConsumeMaskHit(delimMask, scan, out value, out wasQuotedOrEscaped);
                    }

                    scan += 32;
                    continue;
                }

                var firstSpecial = BitOperations.TrailingZeroCount(specialMask);
                var cleanMask = firstSpecial == 0 ? 0u : delimMask & ((1u << firstSpecial) - 1u);
                if (cleanMask != 0)
                {
                    return ConsumeMaskHit(cleanMask, scan, out value, out wasQuotedOrEscaped);
                }

                return ReadSlowPath(out value, out wasQuotedOrEscaped, strict);
            }
        }

        var tail = _line[scan..];
        var idx = tail.IndexOfAny(_delims);
        if (idx < 0)
        {
            value = _line[_pos..];
            wasQuotedOrEscaped = false;
            _pos = lineLen;
            _finished = true;
            return true;
        }

        if (tail[idx] == _delimiter)
        {
            var delimIdx = scan + idx;
            value = _line[_pos..delimIdx];
            wasQuotedOrEscaped = false;
            _pos = delimIdx + 1;
            return true;
        }

        return ReadSlowPath(out value, out wasQuotedOrEscaped, strict);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool ConsumeMaskHit(ulong mask, int chunkStart, out ReadOnlySpan<byte> value, out bool wasQuotedOrEscaped)
    {
        var bit = BitOperations.TrailingZeroCount(mask);
        _delimBits = mask & (mask - 1);
        _chunkStart = chunkStart;
        var delimIdx = chunkStart + bit;
        value = _line[_pos..delimIdx];
        wasQuotedOrEscaped = false;
        _pos = delimIdx + 1;
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool ReadSlowPath(out ReadOnlySpan<byte> value, out bool wasQuotedOrEscaped, bool strict)
    {
        _delimBits = 0;
        var lineLen = _line.Length;
        var i = _pos;
        var outBuf = EnsureScratchCapacity(Math.Max(64, lineLen - i));
        var outLen = 0;
        var inQuotes = false;
        var hadQuotesOrEscapes = false;

        if (i < lineLen && _line[i] == (byte)'"')
        {
            inQuotes = true;
            hadQuotesOrEscapes = true;
            i++;
        }

        while (i < lineLen)
        {
            var b = _line[i];
            if (b == (byte)'\\')
            {
                hadQuotesOrEscapes = true;
                if (!TryReadEscapeByte(ref i, lineLen, strict, outBuf, ref outLen))
                {
                    break;
                }

                continue;
            }

            if (b == (byte)'"')
            {
                hadQuotesOrEscapes = true;
                HandleQuoteByte(ref i, lineLen, ref inQuotes, outBuf, ref outLen);
                continue;
            }

            if (b == _delimiter && !inQuotes)
            {
                _pos = i + 1;
                value = outBuf.AsSpan(0, outLen);
                wasQuotedOrEscaped = hadQuotesOrEscapes;
                return true;
            }

            outBuf[outLen++] = b;
            i++;
        }

        if (inQuotes && strict)
        {
            throw new AxonParseException("Unterminated quoted string in row.");
        }

        _pos = lineLen;
        _finished = true;
        value = outBuf.AsSpan(0, outLen);
        wasQuotedOrEscaped = hadQuotesOrEscapes;
        return true;
    }

    private byte[] EnsureScratchCapacity(int capacity)
    {
        if (_scratch is null || _scratch.Length < capacity)
        {
            if (_scratch is not null)
            {
                ArrayPool<byte>.Shared.Return(_scratch);
            }

            _scratch = ArrayPool<byte>.Shared.Rent(capacity);
        }

        return _scratch;
    }

    private bool TryReadEscapeByte(ref int i, int lineLen, bool strict, byte[] outBuf, ref int outLen)
    {
        i++;
        if (i >= lineLen)
        {
            if (strict)
            {
                throw new AxonParseException("Trailing backslash escape at end of row.");
            }

            outBuf[outLen++] = (byte)'\\';
            return false;
        }

        outBuf[outLen++] = DecodeEscapeByte(_line[i++]);
        return true;
    }

    private void HandleQuoteByte(ref int i, int lineLen, ref bool inQuotes, byte[] outBuf, ref int outLen)
    {
        if (inQuotes)
        {
            if (i + 1 < lineLen && _line[i + 1] == (byte)'"')
            {
                outBuf[outLen++] = (byte)'"';
                i += 2;
                return;
            }

            inQuotes = false;
            i++;
            return;
        }

        inQuotes = true;
        i++;
    }
}
