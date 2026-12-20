using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Axon;

/// <summary>
/// Single-pass, zero-copy-on-fast-path SIMD row field reader for AXON rows.
/// </summary>
public ref struct AxonRowReader
{
#if NET11_0_OR_GREATER
    private const NumberStyles PartialFloatStyles = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;
#endif

    private const string IntegerTypeName = "Integer";

    private static readonly SearchValues<char> PipeDelims = SearchValues.Create("|\"\\");
    private static readonly SearchValues<char> CommaDelims = SearchValues.Create(",\"\\");
    private static readonly SearchValues<char> TabDelims = SearchValues.Create("\t\"\\");

    private readonly ReadOnlySpan<char> _line;
    private readonly char _delimiter;
    private readonly SearchValues<char> _delims;
    private readonly AxonStringCache? _stringCache;
    private int _pos;
    private bool _finished;
    private uint _delimBits;
    private int _chunkStart;
    private char[]? _scratch;

    /// <summary>
    /// Initializes a new instance of the <see cref="AxonRowReader"/> struct.
    /// </summary>
    /// <param name="line">The raw row line span (without line breaks).</param>
    /// <param name="delimiter">The field delimiter character.</param>
    /// <param name="scratch">Optional reusable scratch buffer for escaped/quoted fields.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AxonRowReader(ReadOnlySpan<char> line, char delimiter = '|', char[]? scratch = null)
        : this(line, delimiter, scratch, stringCache: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="AxonRowReader"/> struct with optional string deduplication.
    /// </summary>
    /// <param name="line">The raw row line span (without line breaks).</param>
    /// <param name="delimiter">The field delimiter character.</param>
    /// <param name="scratch">Optional reusable scratch buffer for escaped/quoted fields.</param>
    /// <param name="stringCache">Optional per-block string deduplication cache.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public AxonRowReader(ReadOnlySpan<char> line, char delimiter, char[]? scratch, AxonStringCache? stringCache)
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
    public readonly char[]? ScratchBuffer => _scratch;

    /// <summary>
    /// Gets a value indicating whether all fields in the row have been consumed.
    /// </summary>
    public readonly bool IsAtEnd => _finished;

    /// <summary>
    /// Reads the next field from the row in a single linear pass.
    /// </summary>
    /// <param name="value">The decoded field character span.</param>
    /// <param name="wasQuotedOrEscaped"><c>true</c> if the field contained quotes or escape sequences.</param>
    /// <param name="strict">Whether strict syntax validation is enforced.</param>
    /// <returns><c>true</c> if a field was read; <c>false</c> at end of row.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization)]
    public bool TryReadNext(out ReadOnlySpan<char> value, out bool wasQuotedOrEscaped, bool strict = false)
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
    /// Reads a string field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether <c>_</c> null values are permitted in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed string or <c>null</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string? ReadString(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<string?>(fieldName, strict, null);
        }

        if (!quoted && span.Length == 1 && span[0] == '_')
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

        return _stringCache is not null ? _stringCache.GetOrAdd(span) : span.ToString();
    }

    /// <summary>
    /// Reads a <see cref="Utf8String"/> field from a UTF-16 row by encoding to UTF-8.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="Utf8String"/> value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String ReadUtf8String(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField(fieldName, strict, Utf8String.Empty);
        }

        if (!quoted && span.Length == 1 && span[0] == '_')
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return Utf8String.Empty;
        }

        if (span.IsEmpty)
        {
            return Utf8String.Empty;
        }

        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(span)];
        _ = System.Text.Encoding.UTF8.GetBytes(span, bytes);
        return new Utf8String(bytes);
    }

    /// <summary>
    /// Reads a nullable <see cref="Utf8String"/> field from a UTF-16 row by encoding to UTF-8.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether <c>_</c> null values are permitted in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable <see cref="Utf8String"/> or <c>null</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Utf8String? ReadNullableUtf8String(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<Utf8String?>(fieldName, strict, null);
        }

        if (!quoted && span.Length == 1 && span[0] == '_')
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (span.IsEmpty)
        {
            return Utf8String.Empty;
        }

        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(span)];
        _ = System.Text.Encoding.UTF8.GetBytes(span, bytes);
        return new Utf8String(bytes);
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

        if (AxonFastParsing.TryParseInt32(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, IntegerTypeName, span);
        }

        return AxonFastParsing.TryParseInt64(span, out var longVal) ? unchecked((int)longVal) : 0;
    }

    /// <summary>
    /// Reads a nullable 32-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseInt32(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, IntegerTypeName, span);
        }

        return AxonFastParsing.TryParseInt64(span, out var longVal) ? unchecked((int)longVal) : null;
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

        if (AxonFastParsing.TryParseInt64(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, IntegerTypeName, span);
        }

        return 0L;
    }

    /// <summary>
    /// Reads a nullable 64-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseInt64(span, out var value))
        {
            return value;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, IntegerTypeName, span);
        }

        return null;
    }

    /// <summary>
    /// Reads a 16-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed short value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short ReadInt16(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<short>(fieldName, strict, 0);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0;
        }

        if (AxonFastParsing.TryParseInt32(span, out var v) && v is >= short.MinValue and <= short.MaxValue)
        {
            return (short)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Int16", span);
        }

        return AxonFastParsing.TryParseInt64(span, out var lv) ? unchecked((short)lv) : (short)0;
    }

    /// <summary>
    /// Reads a nullable 16-bit signed integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable short value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public short? ReadNullableInt16(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<short?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsing.TryParseInt32(span, out var v) && v is >= short.MinValue and <= short.MaxValue)
        {
            return (short)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Int16", span);
        }

        return AxonFastParsing.TryParseInt64(span, out var lv) ? unchecked((short)lv) : null;
    }

    /// <summary>
    /// Reads a signed byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed sbyte value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte ReadSByte(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<sbyte>(fieldName, strict, 0);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0;
        }

        if (AxonFastParsing.TryParseInt32(span, out var v) && v is >= sbyte.MinValue and <= sbyte.MaxValue)
        {
            return (sbyte)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "SByte", span);
        }

        return AxonFastParsing.TryParseInt64(span, out var lv) ? unchecked((sbyte)lv) : (sbyte)0;
    }

    /// <summary>
    /// Reads a nullable signed byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable sbyte value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public sbyte? ReadNullableSByte(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<sbyte?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsing.TryParseInt32(span, out var v) && v is >= sbyte.MinValue and <= sbyte.MaxValue)
        {
            return (sbyte)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "SByte", span);
        }

        return AxonFastParsing.TryParseInt64(span, out var lv) ? unchecked((sbyte)lv) : null;
    }

    /// <summary>
    /// Reads an unsigned 32-bit integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed uint value.</returns>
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

        if (AxonFastParsing.TryParseUInt32(span, out var value))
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
    /// Reads a nullable unsigned 32-bit integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable uint value.</returns>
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

        if (AxonFastParsing.TryParseUInt32(span, out var value))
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
    /// Reads an unsigned 64-bit integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed ulong value.</returns>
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

        if (AxonFastParsing.TryParseUInt64(span, out var value))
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
    /// Reads a nullable unsigned 64-bit integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable ulong value.</returns>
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

        if (AxonFastParsing.TryParseUInt64(span, out var value))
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
    /// Reads an unsigned 16-bit integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed ushort value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort ReadUInt16(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<ushort>(fieldName, strict, 0);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0;
        }

        if (AxonFastParsing.TryParseUInt32(span, out var v) && v <= ushort.MaxValue)
        {
            return (ushort)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "UInt16", span);
        }

        return 0;
    }

    /// <summary>
    /// Reads a nullable unsigned 16-bit integer field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable ushort value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ushort? ReadNullableUInt16(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<ushort?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsing.TryParseUInt32(span, out var v) && v <= ushort.MaxValue)
        {
            return (ushort)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "UInt16", span);
        }

        return null;
    }

    /// <summary>
    /// Reads an unsigned byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed byte value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte ReadByte(string fieldName, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<byte>(fieldName, strict, 0);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return 0;
        }

        if (AxonFastParsing.TryParseUInt32(span, out var v) && v <= byte.MaxValue)
        {
            return (byte)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Byte", span);
        }

        return AxonFastParsing.TryParseInt64(span, out var lv) ? unchecked((byte)lv) : (byte)0;
    }

    /// <summary>
    /// Reads a nullable unsigned byte field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable byte value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte? ReadNullableByte(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<byte?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (AxonFastParsing.TryParseUInt32(span, out var v) && v <= byte.MaxValue)
        {
            return (byte)v;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Byte", span);
        }

        return AxonFastParsing.TryParseInt64(span, out var lv) ? unchecked((byte)lv) : null;
    }

    /// <summary>
    /// Reads a decimal field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed decimal value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal ReadDecimal(string fieldName, bool strict)
    {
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

        if (AxonFastParsing.TryParseDecimal(span, out var value))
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
    /// Reads a nullable decimal field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable decimal value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public decimal? ReadNullableDecimal(string fieldName, bool schemaNullable, bool strict)
    {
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

        if (AxonFastParsing.TryParseDecimal(span, out var value))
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
    /// Reads a double-precision floating-point field.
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

        if (AxonFastParsing.TryParseDouble(span, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable double value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public double? ReadNullableDouble(string fieldName, bool schemaNullable, bool strict)
    {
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

        if (AxonFastParsing.TryParseDouble(span, out var value))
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

        if (AxonFastParsing.TryParseFloat(span, out var value))
        {
            if (strict && float.IsInfinity(value) && !span.Equals("Infinity", StringComparison.OrdinalIgnoreCase) && !span.Equals("-Infinity", StringComparison.OrdinalIgnoreCase))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseFloat(span, out var value))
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

        if (AxonFastParsing.TryParseHalf(span, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseHalf(span, out var value))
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

        if (AxonFastParsing.TryParseBoolean(span, strict, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseBoolean(span, strict, out var value))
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

        if (AxonFastParsing.TryParseTimestamp(span, baseDate, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseTimestamp(span, baseDate, out var value))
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

        if (AxonFastParsing.TryParseDateTimeOffset(span, baseDate, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (AxonFastParsing.TryParseDateTimeOffset(span, baseDate, out var value))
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

        if (DateOnly.TryParse(span, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (AxonFastParsing.TryParseTimestamp(span, baseDate, out var dt))
        {
            return DateOnly.FromDateTime(dt);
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (DateOnly.TryParse(span, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (AxonFastParsing.TryParseTimestamp(span, baseDate, out var dt))
        {
            return DateOnly.FromDateTime(dt);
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

        if (TimeOnly.TryParse(span, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (AxonFastParsing.TryParseIso8601Fast(span, out var dt))
        {
            return TimeOnly.FromDateTime(dt);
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (TimeOnly.TryParse(span, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            return value;
        }

        if (AxonFastParsing.TryParseIso8601Fast(span, out var dt))
        {
            return TimeOnly.FromDateTime(dt);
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

        if (TimeSpan.TryParse(span, CultureInfo.InvariantCulture, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (TimeSpan.TryParse(span, CultureInfo.InvariantCulture, out var value))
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

        if (Guid.TryParse(span, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (Guid.TryParse(span, out var value))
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

        if (!quoted && span.Length == 1 && span[0] == '_')
        {
            if (strict)
            {
                ThrowNonNullable(fieldName);
            }

            return '\0';
        }

        if (span.Length == 1)
        {
            return span[0];
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Char", span);
        }

        return span.Length > 0 ? span[0] : '\0';
    }

    /// <summary>
    /// Reads a nullable <see cref="char"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed nullable char value.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public char? ReadNullableChar(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<char?>(fieldName, strict, null);
        }

        if (!quoted && span.Length == 1 && span[0] == '_')
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (span.Length == 1)
        {
            return span[0];
        }

        if (span.IsEmpty)
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Char", span);
        }

        return span[0];
    }

    /// <summary>
    /// Reads a <see cref="Uri"/> field.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The parsed <see cref="Uri"/> or <c>null</c>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Uri? ReadUri(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<Uri?>(fieldName, strict, null);
        }

        if (IsNullOrEmpty(span, quoted))
        {
            if (strict && !schemaNullable)
            {
                ThrowNonNullable(fieldName);
            }

            return null;
        }

        if (Uri.TryCreate(span.ToString(), UriKind.RelativeOrAbsolute, out var uri))
        {
            return uri;
        }

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Uri", span);
        }

        return null;
    }

    /// <summary>
    /// Reads a Base64-encoded binary field into a <see cref="byte"/> array.
    /// Uses zero-allocation <c>Base64.DecodeFromChars</c> on .NET 11 and later.
    /// </summary>
    /// <param name="fieldName">The field name for error reporting.</param>
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    /// <returns>The decoded byte array, or <c>null</c>.</returns>
    public byte[]? ReadBytes(string fieldName, bool schemaNullable, bool strict)
    {
        if (!TryReadNext(out var span, out var quoted, strict))
        {
            return HandleMissingField<byte[]?>(fieldName, strict, null);
        }

        if (!quoted && span.Length == 1 && span[0] == '_')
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

#if NET11_0_OR_GREATER
        var maxLen = System.Buffers.Text.Base64.GetMaxDecodedLength(span.Length);
        var rented = ArrayPool<byte>.Shared.Rent(maxLen);
        try
        {
            var status = System.Buffers.Text.Base64.DecodeFromChars(span, rented, out _, out var bytesWritten, isFinalBlock: true);
            if (status == OperationStatus.Done)
            {
                return rented.AsSpan(0, bytesWritten).ToArray();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
#else
        var maxLen = ((span.Length + 3) / 4) * 3;
        var rented = ArrayPool<byte>.Shared.Rent(maxLen);
        try
        {
            if (Convert.TryFromBase64Chars(span, rented, out var bytesWritten))
            {
                return rented.AsSpan(0, bytesWritten).ToArray();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
#endif

        if (strict)
        {
            ThrowInvalidValue(fieldName, "Bytes", span);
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

        if (Enum.TryParse<TEnum>(span, ignoreCase: true, out var value))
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
    /// <param name="schemaNullable">Whether null values are allowed by the schema in strict mode.</param>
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

        if (Enum.TryParse<TEnum>(span, ignoreCase: true, out var value))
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
    /// Ensures no unexpected extra fields remain when strict mode is active.
    /// </summary>
    /// <param name="expectedCount">Expected field count for error messaging.</param>
    /// <param name="strict">Whether strict validation is enforced.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly void EnsureEndOfRow(int expectedCount, bool strict)
    {
        if (strict && !_finished)
        {
            ThrowTooManyFields(expectedCount, _line);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SearchValues<char> GetDelims(char delimiter) => delimiter switch
    {
        ',' => CommaDelims,
        '\t' => TabDelims,
        _ => PipeDelims,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsNullOrEmpty(ReadOnlySpan<char> span, bool quoted) =>
        (!quoted && span.Length == 1 && span[0] == '_') || span.IsEmpty;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T HandleMissingField<T>(string fieldName, bool strict, T fallback)
    {
        if (strict)
        {
            throw new AxonParseException($"Row is missing required field '{fieldName}'.");
        }

        return fallback;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowNonNullable(string fieldName) =>
        throw new AxonParseException($"Field '{fieldName}' is not nullable.");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidValue(string fieldName, string typeName, ReadOnlySpan<char> span) =>
        throw new AxonParseException($"Invalid value '{span.ToString()}' for field '{fieldName}' ({typeName}).");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowInvalidSyntax(ReadOnlySpan<char> line) =>
        throw new AxonParseException($"Invalid row syntax: {line.ToString()}");

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowTooManyFields(int expected, ReadOnlySpan<char> line) =>
        throw new AxonParseException($"Row has too many fields (expected {expected}): {line.ToString()}");

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static char UnescapeChar(char c) => c switch
    {
        'n' => '\n',
        't' => '\t',
        'r' => '\r',
        _ => c,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private char[] EnsureScratchCapacity(int needed)
    {
        if (_scratch is null || _scratch.Length < needed)
        {
            if (_scratch is not null)
            {
                ArrayPool<char>.Shared.Return(_scratch);
            }

            _scratch = ArrayPool<char>.Shared.Rent(Math.Max(256, needed));
        }

        return _scratch;
    }

#if NET11_0_OR_GREATER
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
#pragma warning disable S3776 // Hot-path .NET 11 partial-parse double fast path keeps delimiter checks inline.
    private bool TryReadDoublePartial(out double value)
#pragma warning restore S3776
    {
        if (_delimBits != 0 || _finished || _pos >= _line.Length)
        {
            value = 0;
            return false;
        }

        var c = _line[_pos];
        if ((uint)(c - '0') > 9u && c is not '-' and not '.' and not '+')
        {
            value = 0;
            return false;
        }

        var rem = _line[_pos..];
        var hexOffset = (rem.Length > 0 && rem[0] is '-' or '+') ? 1 : 0;
        if (rem.Length - hexOffset >= 3 && rem[hexOffset] == '0' && rem[hexOffset + 1] is 'x' or 'X')
        {
            value = 0;
            return false;
        }

        if (double.TryParsePartial(rem, PartialFloatStyles, CultureInfo.InvariantCulture, out value, out var consumed)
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
#pragma warning disable S3776 // SIMD UTF-16 field scanner keeps Vector256/Vector128/scalar loops inline.
    private bool RefillAndReadNext(out ReadOnlySpan<char> value, out bool wasQuotedOrEscaped, bool strict)
#pragma warning restore S3776
    {
        var lineLen = _line.Length;
        var scan = _pos;
        ref var src = ref MemoryMarshal.GetReference(_line);

        if (Vector256.IsHardwareAccelerated && lineLen - scan >= Vector256<ushort>.Count)
        {
            var vDelim = Vector256.Create((ushort)_delimiter);
            var vQuote = Vector256.Create((ushort)'"');
            var vSlash = Vector256.Create((ushort)'\\');

            while (scan + Vector256<ushort>.Count <= lineLen)
            {
                var v = Vector256.LoadUnsafe(ref Unsafe.As<char, ushort>(ref Unsafe.Add(ref src, scan)));
                var specialMask = (Vector256.Equals(v, vQuote) | Vector256.Equals(v, vSlash)).ExtractMostSignificantBits();
                var delimMask = Vector256.Equals(v, vDelim).ExtractMostSignificantBits();

                if (specialMask == 0)
                {
                    if (delimMask != 0)
                    {
                        return ConsumeMaskHit(delimMask, scan, out value, out wasQuotedOrEscaped);
                    }

                    scan += Vector256<ushort>.Count;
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
    private bool ConsumeMaskHit(uint mask, int chunkStart, out ReadOnlySpan<char> value, out bool wasQuotedOrEscaped)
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
    private bool ReadSlowPath(out ReadOnlySpan<char> value, out bool wasQuotedOrEscaped, bool strict)
    {
        _delimBits = 0;
        var lineLen = _line.Length;
        var scratch = EnsureScratchCapacity(lineLen - _pos);
        ref var lineRef = ref MemoryMarshal.GetReference(_line);
        ref var bufRef = ref MemoryMarshal.GetArrayDataReference(scratch);
        var bp = 0;
        var inStr = false;
        var esc = false;
        var i = _pos;
        var hitDelim = false;

        while (i < lineLen)
        {
            var c = Unsafe.Add(ref lineRef, i++);
            if (esc)
            {
                Unsafe.Add(ref bufRef, bp++) = UnescapeChar(c);
                esc = false;
                continue;
            }

            if (c == '\\')
            {
                esc = true;
                continue;
            }

            if (c == '"')
            {
                inStr = !inStr;
                continue;
            }

            if (c == _delimiter && !inStr)
            {
                hitDelim = true;
                break;
            }

            Unsafe.Add(ref bufRef, bp++) = c;
        }

        if (strict && (esc || inStr))
        {
            ThrowInvalidSyntax(_line);
        }

        _pos = i;
        _finished = !hitDelim;
        value = scratch.AsSpan(0, bp);
        wasQuotedOrEscaped = true;
        return true;
    }
}
