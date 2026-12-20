using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Axon;

/// <summary>
/// Factory for compiled, zero-boxing column readers for reflection-based AXON deserialization.
/// </summary>
internal static class AxonColumnReaders
{
    private delegate void RefSetter<T, in TValue>(ref T instance, TValue value);

    [RequiresUnreferencedCode("Creating column readers uses reflection and generic type instantiation.")]
    [RequiresDynamicCode("Creating column readers compiles expression trees and constructs generic types.")]
    public static IAxonColumnReader<T> Create<T>(PropertyInfo prop)
    {
        var setMethod = prop.GetSetMethod(nonPublic: false);
        if (setMethod is null)
        {
            return new ReadOnlyColumnReader<T>(prop.Name);
        }

        var pt = prop.PropertyType;
        return CreateCoreReader<T>(prop, setMethod, pt)
            ?? CreateExtendedIntReader<T>(prop, setMethod, pt)
            ?? CreateTemporalAndSpecialReader<T>(prop, setMethod, pt)
            ?? new FallbackSkipReader<T>();
    }

    public static object? ReadBoxedValue(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        DateTime? baseDate,
        bool strict)
    {
        if (targetType == typeof(Utf8String))
        {
            return reader.ReadUtf8String(fieldName, strict);
        }

        if (targetType == typeof(Utf8String?))
        {
            return reader.ReadNullableUtf8String(fieldName, schemaNullable, strict);
        }

        if (TryReadBoxedCore(ref reader, targetType, fieldName, schemaNullable, baseDate, strict, out var val)
            || TryReadBoxedExtendedInt(ref reader, targetType, fieldName, schemaNullable, strict, out val)
            || TryReadBoxedTemporalAndSpecial(ref reader, targetType, fieldName, schemaNullable, baseDate, strict, out val))
        {
            return val;
        }

        return reader.ReadString(fieldName, schemaNullable, strict);
    }

    private static IAxonColumnReader<T>? CreateCoreReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt) =>
        CreateCoreStringAndIntReader<T>(prop, setMethod, pt)
        ?? CreateCoreFloatAndBoolReader<T>(prop, setMethod, pt);

    private static IAxonColumnReader<T>? CreateCoreStringAndIntReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt)
    {
        if (pt == typeof(string))
        {
            return new StringReader<T>(CompileSetter<T, string?>(prop, setMethod));
        }

        if (pt == typeof(Utf8String))
        {
            return new Utf8StringReader<T>(CompileSetter<T, Utf8String>(prop, setMethod));
        }

        if (pt == typeof(Utf8String?))
        {
            return new NullableUtf8StringReader<T>(CompileSetter<T, Utf8String?>(prop, setMethod));
        }

        if (pt == typeof(int))
        {
            return new Int32Reader<T>(CompileSetter<T, int>(prop, setMethod));
        }

        if (pt == typeof(int?))
        {
            return new NullableInt32Reader<T>(CompileSetter<T, int?>(prop, setMethod));
        }

        if (pt == typeof(long))
        {
            return new Int64Reader<T>(CompileSetter<T, long>(prop, setMethod));
        }

        if (pt == typeof(long?))
        {
            return new NullableInt64Reader<T>(CompileSetter<T, long?>(prop, setMethod));
        }

        return null;
    }

    private static IAxonColumnReader<T>? CreateCoreFloatAndBoolReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt)
    {
        if (pt == typeof(decimal))
        {
            return new DecimalReader<T>(CompileSetter<T, decimal>(prop, setMethod));
        }

        if (pt == typeof(decimal?))
        {
            return new NullableDecimalReader<T>(CompileSetter<T, decimal?>(prop, setMethod));
        }

        if (pt == typeof(double))
        {
            return new DoubleReader<T>(CompileSetter<T, double>(prop, setMethod));
        }

        if (pt == typeof(double?))
        {
            return new NullableDoubleReader<T>(CompileSetter<T, double?>(prop, setMethod));
        }

        if (pt == typeof(bool))
        {
            return new BoolReader<T>(CompileSetter<T, bool>(prop, setMethod));
        }

        if (pt == typeof(bool?))
        {
            return new NullableBoolReader<T>(CompileSetter<T, bool?>(prop, setMethod));
        }

        if (pt == typeof(float))
        {
            return new FloatReader<T>(CompileSetter<T, float>(prop, setMethod));
        }

        if (pt == typeof(float?))
        {
            return new NullableFloatReader<T>(CompileSetter<T, float?>(prop, setMethod));
        }

        return null;
    }

    private static IAxonColumnReader<T>? CreateExtendedIntReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt) =>
        CreateSmallIntReader<T>(prop, setMethod, pt)
        ?? CreateUnsignedIntReader<T>(prop, setMethod, pt);

    private static IAxonColumnReader<T>? CreateSmallIntReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt)
    {
        if (pt == typeof(short))
        {
            return new Int16Reader<T>(CompileSetter<T, short>(prop, setMethod));
        }

        if (pt == typeof(short?))
        {
            return new NullableInt16Reader<T>(CompileSetter<T, short?>(prop, setMethod));
        }

        if (pt == typeof(byte))
        {
            return new ByteReader<T>(CompileSetter<T, byte>(prop, setMethod));
        }

        if (pt == typeof(byte?))
        {
            return new NullableByteReader<T>(CompileSetter<T, byte?>(prop, setMethod));
        }

        if (pt == typeof(sbyte))
        {
            return new SByteReader<T>(CompileSetter<T, sbyte>(prop, setMethod));
        }

        if (pt == typeof(sbyte?))
        {
            return new NullableSByteReader<T>(CompileSetter<T, sbyte?>(prop, setMethod));
        }

        return null;
    }

    private static IAxonColumnReader<T>? CreateUnsignedIntReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt)
    {
        if (pt == typeof(uint))
        {
            return new UInt32Reader<T>(CompileSetter<T, uint>(prop, setMethod));
        }

        if (pt == typeof(uint?))
        {
            return new NullableUInt32Reader<T>(CompileSetter<T, uint?>(prop, setMethod));
        }

        if (pt == typeof(ulong))
        {
            return new UInt64Reader<T>(CompileSetter<T, ulong>(prop, setMethod));
        }

        if (pt == typeof(ulong?))
        {
            return new NullableUInt64Reader<T>(CompileSetter<T, ulong?>(prop, setMethod));
        }

        if (pt == typeof(ushort))
        {
            return new UInt16Reader<T>(CompileSetter<T, ushort>(prop, setMethod));
        }

        if (pt == typeof(ushort?))
        {
            return new NullableUInt16Reader<T>(CompileSetter<T, ushort?>(prop, setMethod));
        }

        return null;
    }

    [RequiresUnreferencedCode("Creating enum column readers uses generic type instantiation.")]
    [RequiresDynamicCode("Creating enum column readers constructs generic types.")]
    private static IAxonColumnReader<T>? CreateTemporalAndSpecialReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt)
    {
        if (pt == typeof(DateTime))
        {
            return new DateTimeReader<T>(CompileSetter<T, DateTime>(prop, setMethod));
        }

        if (pt == typeof(DateTime?))
        {
            return new NullableDateTimeReader<T>(CompileSetter<T, DateTime?>(prop, setMethod));
        }

        if (pt == typeof(DateTimeOffset))
        {
            return new DateTimeOffsetReader<T>(CompileSetter<T, DateTimeOffset>(prop, setMethod));
        }

        if (pt == typeof(DateTimeOffset?))
        {
            return new NullableDateTimeOffsetReader<T>(CompileSetter<T, DateTimeOffset?>(prop, setMethod));
        }

        if (pt == typeof(DateOnly))
        {
            return new DateOnlyReader<T>(CompileSetter<T, DateOnly>(prop, setMethod));
        }

        if (pt == typeof(DateOnly?))
        {
            return new NullableDateOnlyReader<T>(CompileSetter<T, DateOnly?>(prop, setMethod));
        }

        if (pt == typeof(TimeOnly))
        {
            return new TimeOnlyReader<T>(CompileSetter<T, TimeOnly>(prop, setMethod));
        }

        if (pt == typeof(TimeOnly?))
        {
            return new NullableTimeOnlyReader<T>(CompileSetter<T, TimeOnly?>(prop, setMethod));
        }

        if (pt == typeof(TimeSpan))
        {
            return new TimeSpanReader<T>(CompileSetter<T, TimeSpan>(prop, setMethod));
        }

        if (pt == typeof(TimeSpan?))
        {
            return new NullableTimeSpanReader<T>(CompileSetter<T, TimeSpan?>(prop, setMethod));
        }

        return CreateMiscSpecialReader<T>(prop, setMethod, pt);
    }

    [RequiresUnreferencedCode("Creating enum column readers uses generic type instantiation.")]
    [RequiresDynamicCode("Creating enum column readers constructs generic types.")]
    private static IAxonColumnReader<T>? CreateMiscSpecialReader<T>(PropertyInfo prop, MethodInfo setMethod, Type pt)
    {
        if (pt == typeof(Guid))
        {
            return new GuidReader<T>(CompileSetter<T, Guid>(prop, setMethod));
        }

        if (pt == typeof(Guid?))
        {
            return new NullableGuidReader<T>(CompileSetter<T, Guid?>(prop, setMethod));
        }

        if (pt == typeof(char))
        {
            return new CharReader<T>(CompileSetter<T, char>(prop, setMethod));
        }

        if (pt == typeof(char?))
        {
            return new NullableCharReader<T>(CompileSetter<T, char?>(prop, setMethod));
        }

        if (pt == typeof(Half))
        {
            return new HalfReader<T>(CompileSetter<T, Half>(prop, setMethod));
        }

        if (pt == typeof(Half?))
        {
            return new NullableHalfReader<T>(CompileSetter<T, Half?>(prop, setMethod));
        }

        if (pt == typeof(Uri))
        {
            return new UriReader<T>(CompileSetter<T, Uri?>(prop, setMethod));
        }

        if (pt == typeof(byte[]))
        {
            return new BytesReader<T>(CompileSetter<T, byte[]?>(prop, setMethod));
        }

        if (pt.IsEnum)
        {
            var readerType = typeof(EnumReader<,>).MakeGenericType(typeof(T), pt);
            return (IAxonColumnReader<T>)Activator.CreateInstance(readerType, prop, setMethod)!;
        }

        var underlying = Nullable.GetUnderlyingType(pt);
        if (underlying is not null && underlying.IsEnum)
        {
            var readerType = typeof(NullableEnumReader<,>).MakeGenericType(typeof(T), underlying);
            return (IAxonColumnReader<T>)Activator.CreateInstance(readerType, prop, setMethod)!;
        }

        return null;
    }

    private static bool TryReadBoxedCore(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        DateTime? baseDate,
        bool strict,
        out object? result)
    {
        if (targetType == typeof(string))
        {
            result = reader.ReadString(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(int))
        {
            result = reader.ReadInt32(fieldName, strict);
            return true;
        }

        if (targetType == typeof(int?))
        {
            result = reader.ReadNullableInt32(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(long))
        {
            result = reader.ReadInt64(fieldName, strict);
            return true;
        }

        if (targetType == typeof(long?))
        {
            result = reader.ReadNullableInt64(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(decimal))
        {
            result = reader.ReadDecimal(fieldName, strict);
            return true;
        }

        if (targetType == typeof(decimal?))
        {
            result = reader.ReadNullableDecimal(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(double))
        {
            result = reader.ReadDouble(fieldName, strict);
            return true;
        }

        if (targetType == typeof(double?))
        {
            result = reader.ReadNullableDouble(fieldName, schemaNullable, strict);
            return true;
        }

        return TryReadBoxedBoolFloatDate(ref reader, targetType, fieldName, schemaNullable, baseDate, strict, out result);
    }

    private static bool TryReadBoxedBoolFloatDate(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        DateTime? baseDate,
        bool strict,
        out object? result)
    {
        if (targetType == typeof(bool))
        {
            result = reader.ReadBool(fieldName, strict);
            return true;
        }

        if (targetType == typeof(bool?))
        {
            result = reader.ReadNullableBool(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(float))
        {
            result = reader.ReadFloat(fieldName, strict);
            return true;
        }

        if (targetType == typeof(float?))
        {
            result = reader.ReadNullableFloat(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(DateTime))
        {
            result = reader.ReadDateTime(fieldName, baseDate, strict);
            return true;
        }

        if (targetType == typeof(DateTime?))
        {
            result = reader.ReadNullableDateTime(fieldName, schemaNullable, baseDate, strict);
            return true;
        }

        result = null;
        return false;
    }

    private static bool TryReadBoxedExtendedInt(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        bool strict,
        out object? result)
    {
        if (targetType == typeof(short))
        {
            result = reader.ReadInt16(fieldName, strict);
            return true;
        }

        if (targetType == typeof(short?))
        {
            result = reader.ReadNullableInt16(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(byte))
        {
            result = reader.ReadByte(fieldName, strict);
            return true;
        }

        if (targetType == typeof(byte?))
        {
            result = reader.ReadNullableByte(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(sbyte))
        {
            result = reader.ReadSByte(fieldName, strict);
            return true;
        }

        if (targetType == typeof(sbyte?))
        {
            result = reader.ReadNullableSByte(fieldName, schemaNullable, strict);
            return true;
        }

        return TryReadBoxedUnsignedInt(ref reader, targetType, fieldName, schemaNullable, strict, out result);
    }

    private static bool TryReadBoxedUnsignedInt(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        bool strict,
        out object? result)
    {
        if (targetType == typeof(uint))
        {
            result = reader.ReadUInt32(fieldName, strict);
            return true;
        }

        if (targetType == typeof(uint?))
        {
            result = reader.ReadNullableUInt32(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(ulong))
        {
            result = reader.ReadUInt64(fieldName, strict);
            return true;
        }

        if (targetType == typeof(ulong?))
        {
            result = reader.ReadNullableUInt64(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(ushort))
        {
            result = reader.ReadUInt16(fieldName, strict);
            return true;
        }

        if (targetType == typeof(ushort?))
        {
            result = reader.ReadNullableUInt16(fieldName, schemaNullable, strict);
            return true;
        }

        result = null;
        return false;
    }

    private static bool TryReadBoxedTemporalAndSpecial(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        DateTime? baseDate,
        bool strict,
        out object? result)
    {
        if (targetType == typeof(DateTimeOffset))
        {
            result = reader.ReadDateTimeOffset(fieldName, baseDate, strict);
            return true;
        }

        if (targetType == typeof(DateTimeOffset?))
        {
            result = reader.ReadNullableDateTimeOffset(fieldName, schemaNullable, baseDate, strict);
            return true;
        }

        if (targetType == typeof(DateOnly))
        {
            result = reader.ReadDateOnly(fieldName, baseDate, strict);
            return true;
        }

        if (targetType == typeof(DateOnly?))
        {
            result = reader.ReadNullableDateOnly(fieldName, schemaNullable, baseDate, strict);
            return true;
        }

        if (targetType == typeof(TimeOnly))
        {
            result = reader.ReadTimeOnly(fieldName, strict);
            return true;
        }

        if (targetType == typeof(TimeOnly?))
        {
            result = reader.ReadNullableTimeOnly(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(TimeSpan))
        {
            result = reader.ReadTimeSpan(fieldName, strict);
            return true;
        }

        if (targetType == typeof(TimeSpan?))
        {
            result = reader.ReadNullableTimeSpan(fieldName, schemaNullable, strict);
            return true;
        }

        return TryReadBoxedMiscAndEnum(ref reader, targetType, fieldName, schemaNullable, strict, out result);
    }

    private static bool TryReadBoxedMiscAndEnum(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        bool strict,
        out object? result)
    {
        if (targetType == typeof(Guid))
        {
            result = reader.ReadGuid(fieldName, strict);
            return true;
        }

        if (targetType == typeof(Guid?))
        {
            result = reader.ReadNullableGuid(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(char))
        {
            result = reader.ReadChar(fieldName, strict);
            return true;
        }

        if (targetType == typeof(char?))
        {
            result = reader.ReadNullableChar(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(Half))
        {
            result = reader.ReadHalf(fieldName, strict);
            return true;
        }

        if (targetType == typeof(Half?))
        {
            result = reader.ReadNullableHalf(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(Uri))
        {
            result = reader.ReadUri(fieldName, schemaNullable, strict);
            return true;
        }

        if (targetType == typeof(byte[]))
        {
            result = reader.ReadBytes(fieldName, schemaNullable, strict);
            return true;
        }

        return TryReadBoxedEnum(ref reader, targetType, fieldName, schemaNullable, strict, out result);
    }

#pragma warning disable S3776 // Hot-path reflection enum reader handles numeric and named formats inline.
    private static bool TryReadBoxedEnum(
        ref AxonRowReader reader,
        Type targetType,
        string fieldName,
        bool schemaNullable,
        bool strict,
        out object? result)
#pragma warning restore S3776
    {
        if (targetType.IsEnum)
        {
            var str = reader.ReadString(fieldName, schemaNullable: false, strict);
            if (string.IsNullOrEmpty(str))
            {
                if (strict)
                {
                    throw new AxonParseException($"Field '{fieldName}' is not nullable.");
                }

                result = Enum.ToObject(targetType, 0);
                return true;
            }

            if (Enum.TryParse(targetType, str, ignoreCase: true, out var enumVal))
            {
                result = enumVal;
                return true;
            }

            if (strict)
            {
                throw new AxonParseException($"Invalid value '{str}' for field '{fieldName}' ({targetType.Name}).");
            }

            result = Enum.ToObject(targetType, 0);
            return true;
        }

        var underlying = Nullable.GetUnderlyingType(targetType);
        if (underlying is not null && underlying.IsEnum)
        {
            var str = reader.ReadString(fieldName, schemaNullable, strict);
            if (string.IsNullOrEmpty(str))
            {
                result = null;
                return true;
            }

            if (Enum.TryParse(underlying, str, ignoreCase: true, out var enumVal))
            {
                result = enumVal;
                return true;
            }

            if (strict)
            {
                throw new AxonParseException($"Invalid value '{str}' for field '{fieldName}' ({underlying.Name}).");
            }

            result = null;
            return true;
        }

        result = null;
        return false;
    }

    private static RefSetter<T, TValue> CompileSetter<T, TValue>(PropertyInfo prop, MethodInfo setMethod)
    {
        var instanceParam = Expression.Parameter(typeof(T).MakeByRefType(), "instance");
        var valueParam = Expression.Parameter(typeof(TValue), "value");
        Expression target = typeof(T) == setMethod.DeclaringType
            ? instanceParam
            : Expression.Convert(instanceParam, setMethod.DeclaringType!);
        Expression arg = typeof(TValue) == prop.PropertyType
            ? valueParam
            : Expression.Convert(valueParam, prop.PropertyType);
        var call = Expression.Call(target, setMethod, arg);
        return Expression.Lambda<RefSetter<T, TValue>>(call, instanceParam, valueParam).Compile();
    }

    private sealed class ReadOnlyColumnReader<T>(string propName) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict)
        {
            if (strict)
            {
                throw new AxonParseException($"Property '{propName}' on type '{typeof(T).Name}' is not writable.");
            }

            reader.SkipNext(strict: false);
        }
    }

    private sealed class FallbackSkipReader<T> : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            reader.SkipNext(strict);
    }

    private sealed class StringReader<T>(RefSetter<T, string?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadString(fieldName, schemaNullable, strict));
    }

    private sealed class Utf8StringReader<T>(RefSetter<T, Utf8String> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadUtf8String(fieldName, strict));
    }

    private sealed class NullableUtf8StringReader<T>(RefSetter<T, Utf8String?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableUtf8String(fieldName, schemaNullable, strict));
    }

    private sealed class Int32Reader<T>(RefSetter<T, int> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadInt32(fieldName, strict));
    }

    private sealed class NullableInt32Reader<T>(RefSetter<T, int?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableInt32(fieldName, schemaNullable, strict));
    }

    private sealed class Int64Reader<T>(RefSetter<T, long> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadInt64(fieldName, strict));
    }

    private sealed class NullableInt64Reader<T>(RefSetter<T, long?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableInt64(fieldName, schemaNullable, strict));
    }

    private sealed class DecimalReader<T>(RefSetter<T, decimal> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadDecimal(fieldName, strict));
    }

    private sealed class NullableDecimalReader<T>(RefSetter<T, decimal?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableDecimal(fieldName, schemaNullable, strict));
    }

    private sealed class DoubleReader<T>(RefSetter<T, double> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadDouble(fieldName, strict));
    }

    private sealed class NullableDoubleReader<T>(RefSetter<T, double?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableDouble(fieldName, schemaNullable, strict));
    }

    private sealed class BoolReader<T>(RefSetter<T, bool> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadBool(fieldName, strict));
    }

    private sealed class NullableBoolReader<T>(RefSetter<T, bool?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableBool(fieldName, schemaNullable, strict));
    }

    private sealed class DateTimeReader<T>(RefSetter<T, DateTime> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadDateTime(fieldName, baseDate, strict));
    }

    private sealed class NullableDateTimeReader<T>(RefSetter<T, DateTime?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableDateTime(fieldName, schemaNullable, baseDate, strict));
    }

    private sealed class FloatReader<T>(RefSetter<T, float> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadFloat(fieldName, strict));
    }

    private sealed class NullableFloatReader<T>(RefSetter<T, float?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableFloat(fieldName, schemaNullable, strict));
    }

    private sealed class DateTimeOffsetReader<T>(RefSetter<T, DateTimeOffset> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadDateTimeOffset(fieldName, baseDate, strict));
    }

    private sealed class NullableDateTimeOffsetReader<T>(RefSetter<T, DateTimeOffset?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableDateTimeOffset(fieldName, schemaNullable, baseDate, strict));
    }

    private sealed class DateOnlyReader<T>(RefSetter<T, DateOnly> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadDateOnly(fieldName, baseDate, strict));
    }

    private sealed class NullableDateOnlyReader<T>(RefSetter<T, DateOnly?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableDateOnly(fieldName, schemaNullable, baseDate, strict));
    }

    private sealed class TimeOnlyReader<T>(RefSetter<T, TimeOnly> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadTimeOnly(fieldName, strict));
    }

    private sealed class NullableTimeOnlyReader<T>(RefSetter<T, TimeOnly?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableTimeOnly(fieldName, schemaNullable, strict));
    }

    private sealed class TimeSpanReader<T>(RefSetter<T, TimeSpan> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadTimeSpan(fieldName, strict));
    }

    private sealed class NullableTimeSpanReader<T>(RefSetter<T, TimeSpan?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableTimeSpan(fieldName, schemaNullable, strict));
    }

    private sealed class GuidReader<T>(RefSetter<T, Guid> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadGuid(fieldName, strict));
    }

    private sealed class NullableGuidReader<T>(RefSetter<T, Guid?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableGuid(fieldName, schemaNullable, strict));
    }

    private sealed class Int16Reader<T>(RefSetter<T, short> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadInt16(fieldName, strict));
    }

    private sealed class NullableInt16Reader<T>(RefSetter<T, short?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableInt16(fieldName, schemaNullable, strict));
    }

    private sealed class ByteReader<T>(RefSetter<T, byte> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadByte(fieldName, strict));
    }

    private sealed class NullableByteReader<T>(RefSetter<T, byte?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableByte(fieldName, schemaNullable, strict));
    }

    private sealed class SByteReader<T>(RefSetter<T, sbyte> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadSByte(fieldName, strict));
    }

    private sealed class NullableSByteReader<T>(RefSetter<T, sbyte?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableSByte(fieldName, schemaNullable, strict));
    }

    private sealed class UInt32Reader<T>(RefSetter<T, uint> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadUInt32(fieldName, strict));
    }

    private sealed class NullableUInt32Reader<T>(RefSetter<T, uint?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableUInt32(fieldName, schemaNullable, strict));
    }

    private sealed class UInt64Reader<T>(RefSetter<T, ulong> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadUInt64(fieldName, strict));
    }

    private sealed class NullableUInt64Reader<T>(RefSetter<T, ulong?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableUInt64(fieldName, schemaNullable, strict));
    }

    private sealed class UInt16Reader<T>(RefSetter<T, ushort> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadUInt16(fieldName, strict));
    }

    private sealed class NullableUInt16Reader<T>(RefSetter<T, ushort?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableUInt16(fieldName, schemaNullable, strict));
    }

    private sealed class CharReader<T>(RefSetter<T, char> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadChar(fieldName, strict));
    }

    private sealed class NullableCharReader<T>(RefSetter<T, char?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableChar(fieldName, schemaNullable, strict));
    }

    private sealed class HalfReader<T>(RefSetter<T, Half> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadHalf(fieldName, strict));
    }

    private sealed class NullableHalfReader<T>(RefSetter<T, Half?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadNullableHalf(fieldName, schemaNullable, strict));
    }

    private sealed class UriReader<T>(RefSetter<T, Uri?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadUri(fieldName, schemaNullable, strict));
    }

    private sealed class BytesReader<T>(RefSetter<T, byte[]?> setter) : IAxonColumnReader<T>
    {
        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            setter?.Invoke(ref instance, reader.ReadBytes(fieldName, schemaNullable, strict));
    }

    private sealed class EnumReader<T, TEnum>(PropertyInfo prop, MethodInfo setMethod) : IAxonColumnReader<T>
        where TEnum : struct, Enum
    {
        private readonly RefSetter<T, TEnum> _setter = CompileSetter<T, TEnum>(prop, setMethod);

        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            _setter?.Invoke(ref instance, reader.ReadEnum<TEnum>(fieldName, strict));
    }

    private sealed class NullableEnumReader<T, TEnum>(PropertyInfo prop, MethodInfo setMethod) : IAxonColumnReader<T>
        where TEnum : struct, Enum
    {
        private readonly RefSetter<T, TEnum?> _setter = CompileSetter<T, TEnum?>(prop, setMethod);

        public void ReadAndSet(ref T instance, ref AxonRowReader reader, string fieldName, bool schemaNullable, DateTime? baseDate, bool strict) =>
            _setter?.Invoke(ref instance, reader.ReadNullableEnum<TEnum>(fieldName, schemaNullable, strict));
    }
}
