using System.Buffers;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Axon;

/// <summary>
/// Columnar v3 binary encoding/decoding helpers (bit-packed booleans, validity bitmaps,
/// ZigZag+VarInt deltas for integers and timestamps, and zero-boxing typed column codecs).
/// </summary>
internal static class AxonBinaryColumnar
{
    public const byte ColFlagHasNulls = 1 << 0;
    public const byte ColFlagDeltaEncoded = 1 << 1;
    public const byte ColFlagUniformDateTimeKind = 1 << 2;
    public const byte ColFlagWholeSecondTicks = 1 << 5;
    public const int DateTimeKindShift = 3;

    public delegate void TypedSetter<T, in TVal>(ref T instance, TVal value);

    public delegate void BoxedSetter<T>(ref T instance, object? value);

    public enum BinaryTypeKind : byte
    {
        String = 1,
        Int32 = 2,
        Int64 = 3,
        Double = 4,
        Float = 5,
        Boolean = 6,
        DateTime = 7,
        Decimal = 8,
        Int16 = 9,
        Byte = 10,
        SByte = 11,
        UInt32 = 12,
        UInt64 = 13,
        UInt16 = 14,
        Char = 15,
        Guid = 16,
        DateTimeOffset = 17,
        DateOnly = 18,
        TimeOnly = 19,
        TimeSpan = 20,
        Half = 21,
    }

    public interface IColumnCodec<T>
    {
        string Name { get; }

        BinaryTypeKind Kind { get; }

        byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls);

        void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags);

        void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags);

        void SetBoxed(ref T instance, object? value);
    }

    public static BinaryTypeKind ClassifyKind(Type type)
    {
        var u = Nullable.GetUnderlyingType(type) ?? type;
        return TryClassifyCore(u) ?? TryClassifyExtended(u) ?? BinaryTypeKind.String;
    }

    public static object? ConvertForProperty(object? value, Type propType)
    {
        if (value is null)
        {
            return null;
        }

        var u = Nullable.GetUnderlyingType(propType) ?? propType;
        if (value.GetType() == u)
        {
            return value;
        }

        if (u == typeof(Utf8String))
        {
            return value is Utf8String u8 ? u8 : Utf8String.FromString(value.ToString());
        }

        if (u == typeof(Uri))
        {
            return new Uri(value.ToString()!, UriKind.RelativeOrAbsolute);
        }

        if (u.IsEnum)
        {
            return Enum.Parse(u, value.ToString()!, ignoreCase: true);
        }

        return Convert.ChangeType(value, u, CultureInfo.InvariantCulture);
    }

    public static void SkipColumn(
        ref AxonBinaryCodec.BinarySpanReader reader,
        BinaryTypeKind kind,
        int liveCount,
        byte colFlags)
    {
        var presentCount = liveCount;
        if ((colFlags & ColFlagHasNulls) != 0)
        {
            var mask = reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
            presentCount = CountPresent(mask, liveCount);
        }

        SkipColumnPayload(ref reader, kind, presentCount, colFlags);
    }

#pragma warning disable S3776, S107 // Hot-path columnar fallback decoder handles all binary wire types inline.
    public static void ReadColumnIntoBoxed<T>(
        ref AxonBinaryCodec.BinarySpanReader reader,
        Span<T> items,
        ReadOnlySpan<byte> rowNullMask,
        bool hasRowNulls,
        int liveCount,
        BinaryTypeKind kind,
        byte colFlags,
        IColumnCodec<T> target)
#pragma warning restore S3776, S107
    {
        var hasNulls = (colFlags & ColFlagHasNulls) != 0;
        var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
        var presentCount = hasNulls ? CountPresent(nullMask, liveCount) : liveCount;

        if (kind == BinaryTypeKind.Boolean)
        {
            var bits = reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(presentCount));
            var liveIdx = 0;
            var pIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                target.SetBoxed(ref items[r], isNull ? null : AxonBinaryCodec.GetBit(bits, pIdx++));
            }

            return;
        }

        var prevDelta = 0L;
        var liveIndex = 0;
        for (var r = 0; r < items.Length; r++)
        {
            if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
            {
                continue;
            }

            var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIndex);
            liveIndex++;
            if (isNull)
            {
                target.SetBoxed(ref items[r], null);
                continue;
            }

            var value = ReadScalarValue(ref reader, kind, colFlags, ref prevDelta);
            target.SetBoxed(ref items[r], value);
        }
    }

    public static IColumnCodec<T> CreateCodec<T>(PropertyInfo prop, string fieldName)
    {
        var kind = ClassifyKind(prop.PropertyType);
        var specialized = TryCreateSpecializedCodec<T>(prop, fieldName, kind);
        return specialized ?? new BoxedColumnCodec<T>(prop, fieldName, kind);
    }

    public static int CountPresent(ReadOnlySpan<byte> nullMask, int liveCount) =>
        AxonBinaryV3Fast.CountPresent(nullMask, liveCount);

    public static void WriteScalarValue(AxonBinaryCodec.PooledByteWriter writer, object value, BinaryTypeKind kind)
    {
        if (TryWriteCoreScalar(writer, value, kind))
        {
            return;
        }

        WriteExtendedScalar(writer, value, kind);
    }

    public static object ReadScalarValue(
        ref AxonBinaryCodec.BinarySpanReader reader,
        BinaryTypeKind kind,
        byte colFlags,
        ref long prevDelta)
    {
        if (TryReadCoreScalar(ref reader, kind, colFlags, ref prevDelta, out var coreVal))
        {
            return coreVal;
        }

        return ReadExtendedScalar(ref reader, kind);
    }

    private static IColumnCodec<T>? TryCreateSpecializedCodec<T>(PropertyInfo prop, string fieldName, BinaryTypeKind kind)
    {
        var pt = prop.PropertyType;
        if (pt == typeof(string))
        {
            return new StringColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(Utf8String))
        {
            return new Utf8StringColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(Utf8String?))
        {
            return new NullableUtf8StringColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(int))
        {
            return new Int32ColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(int?))
        {
            return new NullableInt32ColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(long))
        {
            return new Int64ColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(long?))
        {
            return new NullableInt64ColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(bool))
        {
            return new BoolColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(bool?))
        {
            return new NullableBoolColumnCodec<T>(prop, fieldName);
        }

        return TryCreateSpecializedNumericOrDateCodec<T>(prop, fieldName, kind);
    }

    private static IColumnCodec<T>? TryCreateSpecializedNumericOrDateCodec<T>(PropertyInfo prop, string fieldName, BinaryTypeKind kind)
    {
        var pt = prop.PropertyType;
        if (pt == typeof(double))
        {
            return new DoubleColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(double?))
        {
            return new NullableDoubleColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(float))
        {
            return new FloatColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(decimal))
        {
            return new DecimalColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(decimal?))
        {
            return new NullableDecimalColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(DateTime))
        {
            return new DateTimeColumnCodec<T>(prop, fieldName);
        }

        if (pt == typeof(DateTime?))
        {
            return new NullableDateTimeColumnCodec<T>(prop, fieldName);
        }

        _ = kind;
        return null;
    }

    private static void SkipColumnPayload(
        ref AxonBinaryCodec.BinarySpanReader reader,
        BinaryTypeKind kind,
        int presentCount,
        byte colFlags)
    {
        if (kind == BinaryTypeKind.Boolean)
        {
            reader.SkipBytes(AxonBinaryCodec.GetBitMaskByteLength(presentCount));
            return;
        }

        if (kind == BinaryTypeKind.String)
        {
            for (var i = 0; i < presentCount; i++)
            {
                reader.SkipBytes(checked((int)reader.ReadVarUInt32()));
            }

            return;
        }

        if ((colFlags & ColFlagDeltaEncoded) != 0 && kind is BinaryTypeKind.Int32 or BinaryTypeKind.Int64 or BinaryTypeKind.DateTime)
        {
            for (var i = 0; i < presentCount; i++)
            {
                _ = reader.ReadVarUInt64();
            }

            return;
        }

        var fixedWidth = GetFixedWidth(kind);
        reader.SkipBytes(checked(presentCount * fixedWidth));
    }

    private static int GetFixedWidth(BinaryTypeKind kind) => kind switch
    {
        BinaryTypeKind.Byte or BinaryTypeKind.SByte or BinaryTypeKind.Boolean => 1,
        BinaryTypeKind.Int16 or BinaryTypeKind.UInt16 or BinaryTypeKind.Char or BinaryTypeKind.Half => 2,
        BinaryTypeKind.Int32 or BinaryTypeKind.UInt32 or BinaryTypeKind.Float or BinaryTypeKind.DateOnly => 4,
        BinaryTypeKind.Int64 or BinaryTypeKind.UInt64 or BinaryTypeKind.Double or BinaryTypeKind.DateTime or BinaryTypeKind.TimeOnly or BinaryTypeKind.TimeSpan => 8,
        BinaryTypeKind.Decimal or BinaryTypeKind.Guid or BinaryTypeKind.DateTimeOffset => 16,
        _ => 1,
    };

    private static bool TryWriteCoreScalar(AxonBinaryCodec.PooledByteWriter writer, object value, BinaryTypeKind kind)
    {
        switch (kind)
        {
            case BinaryTypeKind.String:
                if (value is Utf8String u8)
                {
                    writer.WriteUtf8Bytes(u8.Span);
                }
                else
                {
                    writer.WriteUtf8String(value is Uri uri ? uri.OriginalString : value.ToString() ?? string.Empty);
                }

                return true;
            case BinaryTypeKind.Int32:
                writer.WriteInt32((int)value);
                return true;
            case BinaryTypeKind.Int64:
                writer.WriteInt64((long)value);
                return true;
            case BinaryTypeKind.Double:
                writer.WriteDouble((double)value);
                return true;
            case BinaryTypeKind.Float:
                writer.WriteSingle((float)value);
                return true;
            case BinaryTypeKind.Boolean:
                writer.WriteByte((bool)value ? (byte)1 : (byte)0);
                return true;
            case BinaryTypeKind.DateTime:
                writer.WriteInt64(((DateTime)value).ToBinary());
                return true;
            case BinaryTypeKind.Decimal:
                writer.WriteDecimal((decimal)value);
                return true;
            default:
                return false;
        }
    }

    private static void WriteExtendedScalar(AxonBinaryCodec.PooledByteWriter writer, object value, BinaryTypeKind kind)
    {
        switch (kind)
        {
            case BinaryTypeKind.Int16:
                writer.WriteInt16((short)value);
                break;
            case BinaryTypeKind.Byte:
                writer.WriteByte((byte)value);
                break;
            case BinaryTypeKind.SByte:
                writer.WriteSByte((sbyte)value);
                break;
            case BinaryTypeKind.UInt32:
                writer.WriteUInt32((uint)value);
                break;
            case BinaryTypeKind.UInt64:
                writer.WriteUInt64((ulong)value);
                break;
            case BinaryTypeKind.UInt16:
                writer.WriteUInt16((ushort)value);
                break;
            case BinaryTypeKind.Char:
                writer.WriteUInt16((char)value);
                break;
            case BinaryTypeKind.Guid:
                writer.WriteGuid((Guid)value);
                break;
            case BinaryTypeKind.DateTimeOffset:
                var dto = (DateTimeOffset)value;
                writer.WriteInt64(dto.Ticks);
                writer.WriteInt64(dto.Offset.Ticks);
                break;
            case BinaryTypeKind.DateOnly:
                writer.WriteInt32(((DateOnly)value).DayNumber);
                break;
            case BinaryTypeKind.TimeOnly:
                writer.WriteInt64(((TimeOnly)value).Ticks);
                break;
            case BinaryTypeKind.TimeSpan:
                writer.WriteInt64(((TimeSpan)value).Ticks);
                break;
            case BinaryTypeKind.Half:
                writer.WriteHalf((Half)value);
                break;
            default:
                writer.WriteUtf8String(value.ToString() ?? string.Empty);
                break;
        }
    }

    private static bool TryReadCoreScalar(
        ref AxonBinaryCodec.BinarySpanReader reader,
        BinaryTypeKind kind,
        byte colFlags,
        ref long prevDelta,
        out object result)
    {
        var isDelta = (colFlags & ColFlagDeltaEncoded) != 0;
        switch (kind)
        {
            case BinaryTypeKind.String:
                result = reader.ReadUtf8String();
                return true;
            case BinaryTypeKind.Int32:
                if (isDelta)
                {
                    prevDelta = unchecked(prevDelta + reader.ReadZigZagInt64());
                    result = unchecked((int)prevDelta);
                }
                else
                {
                    result = reader.ReadInt32();
                }

                return true;
            case BinaryTypeKind.Int64:
                if (isDelta)
                {
                    prevDelta = unchecked(prevDelta + reader.ReadZigZagInt64());
                    result = prevDelta;
                }
                else
                {
                    result = reader.ReadInt64();
                }

                return true;
            case BinaryTypeKind.Double:
                result = reader.ReadDouble();
                return true;
            case BinaryTypeKind.Float:
                result = reader.ReadSingle();
                return true;
            case BinaryTypeKind.Boolean:
                result = reader.ReadByte() != 0;
                return true;
            case BinaryTypeKind.DateTime:
                result = ReadDateTimeScalar(ref reader, colFlags, ref prevDelta);
                return true;
            case BinaryTypeKind.Decimal:
                result = reader.ReadDecimal();
                return true;
            default:
                result = string.Empty;
                return false;
        }
    }

    private static DateTime ReadDateTimeScalar(ref AxonBinaryCodec.BinarySpanReader reader, byte colFlags, ref long prevDelta)
    {
        if ((colFlags & ColFlagDeltaEncoded) == 0)
        {
            return DateTime.FromBinary(reader.ReadInt64());
        }

        prevDelta = unchecked(prevDelta + reader.ReadZigZagInt64());
        if ((colFlags & ColFlagUniformDateTimeKind) != 0)
        {
            var kind = (DateTimeKind)((colFlags >> DateTimeKindShift) & 0x03);
            var ticks = (colFlags & ColFlagWholeSecondTicks) != 0
                ? prevDelta * TimeSpan.TicksPerSecond
                : prevDelta;
            return new DateTime(ticks, kind);
        }

        return DateTime.FromBinary(prevDelta);
    }

    private static object ReadExtendedScalar(ref AxonBinaryCodec.BinarySpanReader reader, BinaryTypeKind kind) => kind switch
    {
        BinaryTypeKind.Int16 => reader.ReadInt16(),
        BinaryTypeKind.Byte => reader.ReadByte(),
        BinaryTypeKind.SByte => reader.ReadSByte(),
        BinaryTypeKind.UInt32 => reader.ReadUInt32(),
        BinaryTypeKind.UInt64 => reader.ReadUInt64(),
        BinaryTypeKind.UInt16 => reader.ReadUInt16(),
        BinaryTypeKind.Char => (char)reader.ReadUInt16(),
        BinaryTypeKind.Guid => reader.ReadGuid(),
        BinaryTypeKind.DateTimeOffset => new DateTimeOffset(reader.ReadInt64(), TimeSpan.FromTicks(reader.ReadInt64())),
        BinaryTypeKind.DateOnly => DateOnly.FromDayNumber(reader.ReadInt32()),
        BinaryTypeKind.TimeOnly => new TimeOnly(reader.ReadInt64()),
        BinaryTypeKind.TimeSpan => TimeSpan.FromTicks(reader.ReadInt64()),
        BinaryTypeKind.Half => reader.ReadHalf(),
        _ => reader.ReadUtf8String(),
    };

    private static BinaryTypeKind? TryClassifyCore(Type u)
    {
        if (u == typeof(string) || u == typeof(Utf8String))
        {
            return BinaryTypeKind.String;
        }

        if (u == typeof(int))
        {
            return BinaryTypeKind.Int32;
        }

        if (u == typeof(long))
        {
            return BinaryTypeKind.Int64;
        }

        if (u == typeof(double))
        {
            return BinaryTypeKind.Double;
        }

        if (u == typeof(float))
        {
            return BinaryTypeKind.Float;
        }

        if (u == typeof(bool))
        {
            return BinaryTypeKind.Boolean;
        }

        if (u == typeof(DateTime))
        {
            return BinaryTypeKind.DateTime;
        }

        if (u == typeof(decimal))
        {
            return BinaryTypeKind.Decimal;
        }

        return null;
    }

    private static BinaryTypeKind? TryClassifyExtended(Type u)
    {
        if (u == typeof(short))
        {
            return BinaryTypeKind.Int16;
        }

        if (u == typeof(byte))
        {
            return BinaryTypeKind.Byte;
        }

        if (u == typeof(sbyte))
        {
            return BinaryTypeKind.SByte;
        }

        if (u == typeof(uint))
        {
            return BinaryTypeKind.UInt32;
        }

        if (u == typeof(ulong))
        {
            return BinaryTypeKind.UInt64;
        }

        if (u == typeof(ushort))
        {
            return BinaryTypeKind.UInt16;
        }

        if (u == typeof(char))
        {
            return BinaryTypeKind.Char;
        }

        if (u == typeof(Guid))
        {
            return BinaryTypeKind.Guid;
        }

        return TryClassifyTemporal(u);
    }

    private static BinaryTypeKind? TryClassifyTemporal(Type u)
    {
        if (u == typeof(DateTimeOffset))
        {
            return BinaryTypeKind.DateTimeOffset;
        }

        if (u == typeof(DateOnly))
        {
            return BinaryTypeKind.DateOnly;
        }

        if (u == typeof(TimeOnly))
        {
            return BinaryTypeKind.TimeOnly;
        }

        if (u == typeof(TimeSpan))
        {
            return BinaryTypeKind.TimeSpan;
        }

        if (u == typeof(Half))
        {
            return BinaryTypeKind.Half;
        }

        return null;
    }

    private static Func<T, TVal> CompileTypedGetter<T, TVal>(PropertyInfo prop)
    {
        var param = Expression.Parameter(typeof(T), "item");
        var access = Expression.Property(param, prop);
        return Expression.Lambda<Func<T, TVal>>(access, param).Compile();
    }

    private static TypedSetter<T, TVal>? CompileTypedSetter<T, TVal>(PropertyInfo prop)
    {
        var setMethod = prop.GetSetMethod(nonPublic: false);
        if (setMethod is null)
        {
            return null;
        }

        var instParam = Expression.Parameter(typeof(T).MakeByRefType(), "instance");
        var valParam = Expression.Parameter(typeof(TVal), "value");
        var target = typeof(T) == setMethod.DeclaringType ? (Expression)instParam : Expression.Convert(instParam, setMethod.DeclaringType!);
        var call = Expression.Call(target, setMethod, valParam);
        return Expression.Lambda<TypedSetter<T, TVal>>(call, instParam, valParam).Compile();
    }

    private static Func<T, object?> CompileBoxedGetter<T>(PropertyInfo prop)
    {
        var param = Expression.Parameter(typeof(T), "item");
        var access = Expression.Property(param, prop);
        return Expression.Lambda<Func<T, object?>>(Expression.Convert(access, typeof(object)), param).Compile();
    }

    private static BoxedSetter<T>? CompileBoxedSetter<T>(PropertyInfo prop)
    {
        var setMethod = prop.GetSetMethod(nonPublic: false);
        if (setMethod is null)
        {
            return null;
        }

        var instParam = Expression.Parameter(typeof(T).MakeByRefType(), "instance");
        var valParam = Expression.Parameter(typeof(object), "value");
        var convertCall = Expression.Call(
            ((Func<object?, Type, object?>)ConvertForProperty).Method,
            valParam,
            Expression.Constant(prop.PropertyType));
        var target = typeof(T) == setMethod.DeclaringType ? (Expression)instParam : Expression.Convert(instParam, setMethod.DeclaringType!);
        var call = Expression.Call(target, setMethod, Expression.Convert(convertCall, prop.PropertyType));
        return Expression.Lambda<BoxedSetter<T>>(call, instParam, valParam).Compile();
    }

    private static byte InspectDateTimeFlags(bool hasAny, bool uniformKind, DateTimeKind firstKind, bool wholeSeconds, bool hasNulls)
    {
        byte flags = ColFlagDeltaEncoded;
        if (hasNulls)
        {
            flags |= ColFlagHasNulls;
        }

        if (hasAny && uniformKind)
        {
            flags |= ColFlagUniformDateTimeKind;
            flags |= (byte)(((int)firstKind & 0x03) << DateTimeKindShift);
            if (wholeSeconds)
            {
                flags |= ColFlagWholeSecondTicks;
            }
        }

        return flags;
    }

    private static void WriteDateTimeDeltaValue(AxonBinaryCodec.PooledByteWriter writer, DateTime dt, byte colFlags, ref long prev)
    {
        long current;
        if ((colFlags & ColFlagUniformDateTimeKind) != 0)
        {
            current = (colFlags & ColFlagWholeSecondTicks) != 0
                ? dt.Ticks / TimeSpan.TicksPerSecond
                : dt.Ticks;
        }
        else
        {
            current = dt.ToBinary();
        }

        writer.WriteZigZagInt64(unchecked(current - prev));
        prev = current;
    }

    private sealed class StringColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, string?> _get;
        private readonly TypedSetter<T, string?>? _set;

        public StringColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, string?>(prop);
            _set = CompileTypedSetter<T, string?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.String;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && _get(items[r]) is null)
                {
                    return ColFlagHasNulls;
                }
            }

            return 0;
        }

#pragma warning disable S3776 // Hot-path columnar string writer keeps nullable and row-null loops inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (_get(items[r]) is null)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var val = _get(items[r]);
                if (val is not null)
                {
                    writer.WriteUtf8String(val);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                var val = isNull ? null : reader.ReadUtf8String();
                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value?.ToString());
    }

    private sealed class Utf8StringColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, Utf8String> _get;
        private readonly TypedSetter<T, Utf8String>? _set;

        public Utf8StringColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, Utf8String>(prop);
            _set = CompileTypedSetter<T, Utf8String>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.String;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => 0;

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            if (!hasRowNulls)
            {
                for (var r = 0; r < items.Length; r++)
                {
                    writer.WriteUtf8Bytes(_get(items[r]).Span);
                }

                return;
            }

            for (var r = 0; r < items.Length; r++)
            {
                if (!AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    writer.WriteUtf8Bytes(_get(items[r]).Span);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (!hasNulls && !hasRowNulls)
            {
                for (var r = 0; r < items.Length; r++)
                {
                    var val = reader.ReadUtf8StringValue();
                    _set?.Invoke(ref items[r], val);
                }

                return;
            }

            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                var val = isNull ? Utf8String.Empty : reader.ReadUtf8StringValue();
                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is Utf8String u8 ? u8 : Utf8String.FromString(value?.ToString()));
    }

    private sealed class NullableUtf8StringColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, Utf8String?> _get;
        private readonly TypedSetter<T, Utf8String?>? _set;

        public NullableUtf8StringColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, Utf8String?>(prop);
            _set = CompileTypedSetter<T, Utf8String?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.String;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && !_get(items[r]).HasValue)
                {
                    return ColFlagHasNulls;
                }
            }

            return 0;
        }

#pragma warning disable S3776 // Hot-path columnar nullable UTF-8 string writer keeps nullable loops inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (!_get(items[r]).HasValue)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var val = _get(items[r]);
                if (val.HasValue)
                {
                    writer.WriteUtf8Bytes(val.Value.Span);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                Utf8String? val = isNull ? null : reader.ReadUtf8StringValue();
                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (_set is null)
            {
                return;
            }

            Utf8String? converted = value switch
            {
                null => null,
                Utf8String u8 => u8,
                _ => Utf8String.FromString(value.ToString()),
            };
            _set(ref instance, converted);
        }
    }

    private sealed class Int32ColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, int> _get;
        private readonly TypedSetter<T, int>? _set;

        public Int32ColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, int>(prop);
            _set = CompileTypedSetter<T, int>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Int32;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => ColFlagDeltaEncoded;

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var prev = 0L;
            if (!hasRowNulls && items.Length >= 16)
            {
                Span<int> chunk = stackalloc int[257];
                var r = 0;
                while (r < items.Length)
                {
                    var n = Math.Min(257, items.Length - r);
                    for (var k = 0; k < n; k++)
                    {
                        chunk[k] = _get(items[r + k]);
                    }

                    writer.WriteDeltaInt32Chunk(chunk[..n], ref prev);
                    r += n;
                }

                return;
            }

            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var curr = (long)_get(items[r]);
                writer.WriteZigZagInt64(curr - prev);
                prev = curr;
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var isDelta = (colFlags & ColFlagDeltaEncoded) != 0;
            if (!hasNulls && !hasRowNulls && isDelta && items.Length >= 16)
            {
                ReadDeltaSimd(ref reader, items);
                return;
            }

            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var prev = 0L;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (isNull)
                {
                    continue;
                }

                int val;
                if (isDelta)
                {
                    prev = unchecked(prev + reader.ReadZigZagInt64());
                    val = unchecked((int)prev);
                }
                else
                {
                    val = reader.ReadInt32();
                }

                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is not null)
            {
                _set?.Invoke(ref instance, Convert.ToInt32(value, CultureInfo.InvariantCulture));
            }
        }

        private void ReadDeltaSimd(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items)
        {
            var prev = 0L;
            Span<int> chunk = stackalloc int[256];
            var r = 0;
            while (r < items.Length)
            {
                var n = Math.Min(256, items.Length - r);
                reader.DecodeDeltaInt32Chunk(chunk[..n], ref prev);
                if (_set is not null)
                {
                    for (var k = 0; k < n; k++)
                    {
                        _set(ref items[r + k], chunk[k]);
                    }
                }

                r += n;
            }
        }
    }

    private sealed class NullableInt32ColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, int?> _get;
        private readonly TypedSetter<T, int?>? _set;

        public NullableInt32ColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, int?>(prop);
            _set = CompileTypedSetter<T, int?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Int32;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && !_get(items[r]).HasValue)
                {
                    return ColFlagDeltaEncoded | ColFlagHasNulls;
                }
            }

            return ColFlagDeltaEncoded;
        }

#pragma warning disable S3776 // Hot-path columnar nullable Int32 delta writer keeps loops inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (!_get(items[r]).HasValue)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            var prev = 0L;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                if (_get(items[r]) is { } v)
                {
                    writer.WriteZigZagInt64(v - prev);
                    prev = v;
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var isDelta = (colFlags & ColFlagDeltaEncoded) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var prev = 0L;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (isNull)
                {
                    _set?.Invoke(ref items[r], null);
                    continue;
                }

                int val;
                if (isDelta)
                {
                    prev = unchecked(prev + reader.ReadZigZagInt64());
                    val = unchecked((int)prev);
                }
                else
                {
                    val = reader.ReadInt32();
                }

                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is null ? null : Convert.ToInt32(value, CultureInfo.InvariantCulture));
    }

    private sealed class Int64ColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, long> _get;
        private readonly TypedSetter<T, long>? _set;

        public Int64ColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, long>(prop);
            _set = CompileTypedSetter<T, long>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Int64;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => ColFlagDeltaEncoded;

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var prev = 0L;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var curr = _get(items[r]);
                writer.WriteZigZagInt64(unchecked(curr - prev));
                prev = curr;
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var isDelta = (colFlags & ColFlagDeltaEncoded) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var prev = 0L;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (isNull)
                {
                    continue;
                }

                long val;
                if (isDelta)
                {
                    prev = unchecked(prev + reader.ReadZigZagInt64());
                    val = prev;
                }
                else
                {
                    val = reader.ReadInt64();
                }

                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is not null)
            {
                _set?.Invoke(ref instance, Convert.ToInt64(value, CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed class NullableInt64ColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, long?> _get;
        private readonly TypedSetter<T, long?>? _set;

        public NullableInt64ColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, long?>(prop);
            _set = CompileTypedSetter<T, long?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Int64;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && !_get(items[r]).HasValue)
                {
                    return ColFlagDeltaEncoded | ColFlagHasNulls;
                }
            }

            return ColFlagDeltaEncoded;
        }

#pragma warning disable S3776 // Hot-path columnar nullable Int64 delta writer keeps loops inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (!_get(items[r]).HasValue)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            var prev = 0L;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                if (_get(items[r]) is { } v)
                {
                    writer.WriteZigZagInt64(unchecked(v - prev));
                    prev = v;
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var isDelta = (colFlags & ColFlagDeltaEncoded) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var prev = 0L;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (isNull)
                {
                    _set?.Invoke(ref items[r], null);
                    continue;
                }

                long val;
                if (isDelta)
                {
                    prev = unchecked(prev + reader.ReadZigZagInt64());
                    val = prev;
                }
                else
                {
                    val = reader.ReadInt64();
                }

                _set?.Invoke(ref items[r], val);
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is null ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture));
    }

    private sealed class BoolColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, bool> _get;
        private readonly TypedSetter<T, bool>? _set;

        public BoolColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, bool>(prop);
            _set = CompileTypedSetter<T, bool>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Boolean;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => 0;

#pragma warning disable S3776 // Hot-path SIMD bit-packed boolean writer keeps chunked fast path inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            if (!hasRowNulls && liveCount >= 16)
            {
                var dst = writer.ReserveUninitialized(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                Span<byte> chunk = stackalloc byte[256];
                var r = 0;
                var dstOff = 0;
                while (r < items.Length)
                {
                    var n = Math.Min(256, items.Length - r);
                    for (var k = 0; k < n; k++)
                    {
                        chunk[k] = _get(items[r + k]) ? (byte)1 : (byte)0;
                    }

                    dstOff += AxonSimdKernels.PackBooleans(chunk[..n], dst[dstOff..]);
                    r += n;
                }

                return;
            }

            var bits = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                if (_get(items[r]))
                {
                    AxonBinaryCodec.SetBit(bits, liveIdx);
                }

                liveIdx++;
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (!hasNulls && !hasRowNulls && liveCount >= 16)
            {
                ReadBoolsSimd(ref reader, items);
                return;
            }

            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var presentCount = hasNulls ? CountPresent(nullMask, liveCount) : liveCount;
            var bits = reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(presentCount));
            var liveIdx = 0;
            var pIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (!isNull)
                {
                    _set?.Invoke(ref items[r], AxonBinaryCodec.GetBit(bits, pIdx++));
                }
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is not null)
            {
                _set?.Invoke(ref instance, Convert.ToBoolean(value, CultureInfo.InvariantCulture));
            }
        }

        private void ReadBoolsSimd(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items)
        {
            var bits = reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(items.Length));
            Span<byte> chunk = stackalloc byte[256];
            var r = 0;
            var srcOff = 0;
            while (r < items.Length)
            {
                var n = Math.Min(256, items.Length - r);
                var pBytes = (n + 7) >> 3;
                _ = AxonSimdKernels.UnpackBooleans(bits.Slice(srcOff, pBytes), chunk[..n]);
                srcOff += pBytes;
                if (_set is not null)
                {
                    for (var k = 0; k < n; k++)
                    {
                        _set(ref items[r + k], chunk[k] != 0);
                    }
                }

                r += n;
            }
        }
    }

    private sealed class NullableBoolColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, bool?> _get;
        private readonly TypedSetter<T, bool?>? _set;

        public NullableBoolColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, bool?>(prop);
            _set = CompileTypedSetter<T, bool?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Boolean;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && !_get(items[r]).HasValue)
                {
                    return ColFlagHasNulls;
                }
            }

            return 0;
        }

#pragma warning disable S3776 // Hot-path columnar nullable boolean bit-packer keeps loops inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var presentCount = liveCount;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                presentCount = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (_get(items[r]).HasValue)
                    {
                        presentCount++;
                    }
                    else
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            var bits = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(presentCount));
            var pIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                if (_get(items[r]) is { } b)
                {
                    if (b)
                    {
                        AxonBinaryCodec.SetBit(bits, pIdx);
                    }

                    pIdx++;
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var presentCount = hasNulls ? CountPresent(nullMask, liveCount) : liveCount;
            var bits = reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(presentCount));
            var liveIdx = 0;
            var pIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                _set?.Invoke(ref items[r], isNull ? null : AxonBinaryCodec.GetBit(bits, pIdx++));
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is null ? null : Convert.ToBoolean(value, CultureInfo.InvariantCulture));
    }

    private sealed class DoubleColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, double> _get;
        private readonly TypedSetter<T, double>? _set;

        public DoubleColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, double>(prop);
            _set = CompileTypedSetter<T, double>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Double;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => 0;

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            writer.EnsureCapacity(liveCount * 8);
            for (var r = 0; r < items.Length; r++)
            {
                if (!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    writer.WriteDouble(_get(items[r]));
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (!isNull)
                {
                    _set?.Invoke(ref items[r], reader.ReadDouble());
                }
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is not null)
            {
                _set?.Invoke(ref instance, Convert.ToDouble(value, CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed class NullableDoubleColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, double?> _get;
        private readonly TypedSetter<T, double?>? _set;

        public NullableDoubleColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, double?>(prop);
            _set = CompileTypedSetter<T, double?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Double;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && !_get(items[r]).HasValue)
                {
                    return ColFlagHasNulls;
                }
            }

            return 0;
        }

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (!_get(items[r]).HasValue)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && _get(items[r]) is { } v)
                {
                    writer.WriteDouble(v);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                _set?.Invoke(ref items[r], isNull ? null : reader.ReadDouble());
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is null ? null : Convert.ToDouble(value, CultureInfo.InvariantCulture));
    }

    private sealed class FloatColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, float> _get;
        private readonly TypedSetter<T, float>? _set;

        public FloatColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, float>(prop);
            _set = CompileTypedSetter<T, float>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Float;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => 0;

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            writer.EnsureCapacity(liveCount * 4);
            for (var r = 0; r < items.Length; r++)
            {
                if (!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    writer.WriteSingle(_get(items[r]));
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (!isNull)
                {
                    _set?.Invoke(ref items[r], reader.ReadSingle());
                }
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is not null)
            {
                _set?.Invoke(ref instance, Convert.ToSingle(value, CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed class DecimalColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, decimal> _get;
        private readonly TypedSetter<T, decimal>? _set;

        public DecimalColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, decimal>(prop);
            _set = CompileTypedSetter<T, decimal>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Decimal;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls) => 0;

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            writer.EnsureCapacity(liveCount * 16);
            for (var r = 0; r < items.Length; r++)
            {
                if (!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    writer.WriteDecimal(_get(items[r]));
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (!isNull)
                {
                    _set?.Invoke(ref items[r], reader.ReadDecimal());
                }
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is not null)
            {
                _set?.Invoke(ref instance, Convert.ToDecimal(value, CultureInfo.InvariantCulture));
            }
        }
    }

    private sealed class NullableDecimalColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, decimal?> _get;
        private readonly TypedSetter<T, decimal?>? _set;

        public NullableDecimalColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, decimal?>(prop);
            _set = CompileTypedSetter<T, decimal?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.Decimal;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && !_get(items[r]).HasValue)
                {
                    return ColFlagHasNulls;
                }
            }

            return 0;
        }

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (!_get(items[r]).HasValue)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && _get(items[r]) is { } v)
                {
                    writer.WriteDecimal(v);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                _set?.Invoke(ref items[r], isNull ? null : reader.ReadDecimal());
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is null ? null : Convert.ToDecimal(value, CultureInfo.InvariantCulture));
    }

    private sealed class DateTimeColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, DateTime> _get;
        private readonly TypedSetter<T, DateTime>? _set;

        public DateTimeColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, DateTime>(prop);
            _set = CompileTypedSetter<T, DateTime>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.DateTime;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            var hasAny = false;
            var uniformKind = true;
            var wholeSeconds = true;
            var firstKind = DateTimeKind.Unspecified;

            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var dt = _get(items[r]);
                if (!hasAny)
                {
                    firstKind = dt.Kind;
                    hasAny = true;
                }
                else if (dt.Kind != firstKind)
                {
                    uniformKind = false;
                }

                if ((dt.Ticks % TimeSpan.TicksPerSecond) != 0)
                {
                    wholeSeconds = false;
                }
            }

            return InspectDateTimeFlags(hasAny, uniformKind, firstKind, wholeSeconds, hasNulls: false);
        }

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var prev = 0L;
            for (var r = 0; r < items.Length; r++)
            {
                if (!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    WriteDateTimeDeltaValue(writer, _get(items[r]), colFlags, ref prev);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var prev = 0L;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                if (!isNull)
                {
                    _set?.Invoke(ref items[r], ReadDateTimeScalar(ref reader, colFlags, ref prev));
                }
            }
        }

        public void SetBoxed(ref T instance, object? value)
        {
            if (value is DateTime dt)
            {
                _set?.Invoke(ref instance, dt);
            }
        }
    }

    private sealed class NullableDateTimeColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, DateTime?> _get;
        private readonly TypedSetter<T, DateTime?>? _set;

        public NullableDateTimeColumnCodec(PropertyInfo prop, string name)
        {
            Name = name;
            _get = CompileTypedGetter<T, DateTime?>(prop);
            _set = CompileTypedSetter<T, DateTime?>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind => BinaryTypeKind.DateTime;

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            var hasAny = false;
            var hasNulls = false;
            var uniformKind = true;
            var wholeSeconds = true;
            var firstKind = DateTimeKind.Unspecified;

            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                if (_get(items[r]) is not { } dt)
                {
                    hasNulls = true;
                    continue;
                }

                if (!hasAny)
                {
                    firstKind = dt.Kind;
                    hasAny = true;
                }
                else if (dt.Kind != firstKind)
                {
                    uniformKind = false;
                }

                if ((dt.Ticks % TimeSpan.TicksPerSecond) != 0)
                {
                    wholeSeconds = false;
                }
            }

            return InspectDateTimeFlags(hasAny, uniformKind, firstKind, wholeSeconds, hasNulls);
        }

        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (!_get(items[r]).HasValue)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            var prev = 0L;
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && _get(items[r]) is { } dt)
                {
                    WriteDateTimeDeltaValue(writer, dt, colFlags, ref prev);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            var nullMask = hasNulls ? reader.ReadSlice(AxonBinaryCodec.GetBitMaskByteLength(liveCount)) : ReadOnlySpan<byte>.Empty;
            var prev = 0L;
            var liveIdx = 0;
            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var isNull = hasNulls && AxonBinaryCodec.GetBit(nullMask, liveIdx);
                liveIdx++;
                _set?.Invoke(ref items[r], isNull ? null : ReadDateTimeScalar(ref reader, colFlags, ref prev));
            }
        }

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value is null ? null : (DateTime)value);
    }

    private sealed class BoxedColumnCodec<T> : IColumnCodec<T>
    {
        private readonly Func<T, object?> _get;
        private readonly BoxedSetter<T>? _set;

        public BoxedColumnCodec(PropertyInfo prop, string name, BinaryTypeKind kind)
        {
            Name = name;
            Kind = kind;
            _get = CompileBoxedGetter<T>(prop);
            _set = CompileBoxedSetter<T>(prop);
        }

        public string Name { get; }

        public BinaryTypeKind Kind { get; }

        public byte InspectFlags(ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls)
        {
            for (var r = 0; r < items.Length; r++)
            {
                if ((!hasRowNulls || !AxonBinaryCodec.GetBit(rowNullMask, r)) && _get(items[r]) is null)
                {
                    return ColFlagHasNulls;
                }
            }

            return 0;
        }

#pragma warning disable S3776 // Hot-path boxed fallback column writer keeps nullable and row-null loops inline.
        public void WriteColumn(AxonBinaryCodec.PooledByteWriter writer, ReadOnlySpan<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags)
#pragma warning restore S3776
        {
            var hasNulls = (colFlags & ColFlagHasNulls) != 0;
            if (hasNulls)
            {
                var mask = writer.ReserveZeroed(AxonBinaryCodec.GetBitMaskByteLength(liveCount));
                var liveIdx = 0;
                for (var r = 0; r < items.Length; r++)
                {
                    if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                    {
                        continue;
                    }

                    if (_get(items[r]) is null)
                    {
                        AxonBinaryCodec.SetBit(mask, liveIdx);
                    }

                    liveIdx++;
                }
            }

            for (var r = 0; r < items.Length; r++)
            {
                if (hasRowNulls && AxonBinaryCodec.GetBit(rowNullMask, r))
                {
                    continue;
                }

                var val = _get(items[r]);
                if (val is not null)
                {
                    WriteScalarValue(writer, val, Kind);
                }
            }
        }

        public void ReadColumn(ref AxonBinaryCodec.BinarySpanReader reader, Span<T> items, ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, byte colFlags) =>
            ReadColumnIntoBoxed(ref reader, items, rowNullMask, hasRowNulls, liveCount, Kind, colFlags, this);

        public void SetBoxed(ref T instance, object? value) =>
            _set?.Invoke(ref instance, value);
    }
}
