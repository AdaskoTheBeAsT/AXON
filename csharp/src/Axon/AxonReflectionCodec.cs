using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;

namespace Axon;

/// <summary>
/// Runtime-compiled, zero-boxing <see cref="AxonTypeInfo{T}"/> implementation for types without compile-time source generation.
/// </summary>
/// <typeparam name="T">The target CLR type.</typeparam>
[RequiresUnreferencedCode("Reflection-based AXON serialization requires unreferenced code. Use [AxonSerializable] for AOT/trimming compatibility.")]
[RequiresDynamicCode("Reflection-based AXON serialization compiles expression trees. Use [AxonSerializable] for AOT compatibility.")]
internal sealed class AxonReflectionCodec<T> : AxonTypeInfo<T>
{
    private const BindingFlags PublicDeclaredInstance = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly string _defaultName;
    private readonly string _headerNone;
    private readonly string _headerCamel;
    private readonly string _headerSnake;
    private readonly string[] _canonicalNames;
    private readonly string[] _clrNames;
    private readonly bool _hasNestedProperties;
    private readonly bool _hasTimestampField;
    private readonly Action<AxonCharBuffer, T, char> _writeRow;
    private readonly Action<AxonCharBuffer, T, char, DateTime> _writeTimeSeriesRow;
    private readonly Func<T, DateTime?>? _extractTimestamp;
    private readonly Func<T>? _defaultFactory;
    private readonly IAxonColumnReader<T>[]? _readers;
    private readonly ConstructorPlan? _ctorPlan;

    private AxonReflectionCodec()
    {
        var type = typeof(T);
        _defaultName = type.Name;

        var props = AxonTypeSchemaHelper.GetOrderedProperties(type);
        var count = props.Length;
        _canonicalNames = new string[count];
        _clrNames = new string[count];

        var hasNested = false;
        var tsIndex = -1;

        for (var i = 0; i < count; i++)
        {
            var p = props[i];
            _clrNames[i] = p.Name;
            _canonicalNames[i] = AxonTypeSchemaHelper.GetFieldName(p, AxonNamingPolicy.None);

            if (AxonTypeSchemaHelper.IsCollectionType(p.PropertyType, out _)
                || AxonTypeSchemaHelper.IsNestedComplexType(p.PropertyType))
            {
                hasNested = true;
            }

            if (tsIndex < 0)
            {
                var u = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                if (u == typeof(DateTime) || u == typeof(DateTimeOffset))
                {
                    tsIndex = i;
                }
            }
        }

        _hasNestedProperties = hasNested;
        _hasTimestampField = tsIndex >= 0;

        _headerNone = BuildHeaderSuffix(props, AxonNamingPolicy.None);
        _headerCamel = BuildHeaderSuffix(props, AxonNamingPolicy.CamelCase);
        _headerSnake = BuildHeaderSuffix(props, AxonNamingPolicy.SnakeCase);

        _writeRow = CompileRowWriter(props, isTimeSeries: false, tsIndex: -1);
        _writeTimeSeriesRow = CompileTimeSeriesRowWriter(props, tsIndex);
        _extractTimestamp = tsIndex >= 0 ? CompileTimestampExtractor(props[tsIndex]) : null;

        if (TryCompileDefaultFactory(type, out var factory))
        {
            _defaultFactory = factory;
            _readers = new IAxonColumnReader<T>[count];
            for (var i = 0; i < count; i++)
            {
                _readers[i] = AxonColumnReaders.Create<T>(props[i]);
            }
        }
        else
        {
            _ctorPlan = BuildConstructorPlan(type, props);
        }
    }

    public static AxonReflectionCodec<T> Instance { get; } = new();

    public override string DefaultName => _defaultName;

    public override int FieldCount => _canonicalNames.Length;

    public override bool HasNestedProperties => _hasNestedProperties;

    public override bool HasTimestampField => _hasTimestampField;

    public override string GetFieldsHeaderSuffix(AxonNamingPolicy namingPolicy) => namingPolicy switch
    {
        AxonNamingPolicy.CamelCase => _headerCamel,
        AxonNamingPolicy.SnakeCase => _headerSnake,
        _ => _headerNone,
    };

    public override void WriteRow(AxonCharBuffer buffer, T value, char delimiter) =>
        _writeRow(buffer, value, delimiter);

    public override void WriteTimeSeriesRow(AxonCharBuffer buffer, T value, char delimiter, DateTime baseDate) =>
        _writeTimeSeriesRow(buffer, value, delimiter, baseDate);

    public override DateTime? ExtractTimestamp(T item) =>
        _extractTimestamp is not null ? _extractTimestamp(item) : null;

    public override int[]? CreateColumnMap(Schema schema) =>
        ComputeColumnMap(schema, _canonicalNames, _clrNames);

    public override T ReadRow(ref AxonRowReader reader, int[]? columnMap, Schema schema, bool strict)
    {
        if (_defaultFactory is not null && _readers is not null)
        {
            return ReadRowDefaultCtor(ref reader, columnMap, schema, strict);
        }

        if (_ctorPlan is not null)
        {
            return ReadRowParameterizedCtor(ref reader, columnMap, schema, strict);
        }

        throw new AxonParseException($"Type '{typeof(T).Name}' does not have an accessible parameterless or matching parameterized constructor.");
    }

    private static string BuildHeaderSuffix(PropertyInfo[] props, AxonNamingPolicy policy)
    {
        var sb = new StringBuilder(props.Length * 16);
        sb.Append('(');
        for (var i = 0; i < props.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            var p = props[i];
            sb.Append(AxonTypeSchemaHelper.GetFieldName(p, policy));
            sb.Append(':');
            sb.Append(AxonTypeSchemaHelper.GetTypeCode(p.PropertyType));
            if (AxonTypeSchemaHelper.IsNullablePropertyType(p.PropertyType))
            {
                sb.Append('?');
            }
        }

        sb.Append(")\n");
        return sb.ToString();
    }

    private static bool TryCompileDefaultFactory(Type type, [NotNullWhen(true)] out Func<T>? factory)
    {
        if (type.IsValueType)
        {
            factory = static () => default!;
            return true;
        }

        var ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.Instance, binder: null, Type.EmptyTypes, modifiers: null);
        if (ctor is null)
        {
            factory = null;
            return false;
        }

        factory = Expression.Lambda<Func<T>>(Expression.New(ctor)).Compile();
        return true;
    }

    private static ConstructorPlan? BuildConstructorPlan(Type type, PropertyInfo[] props)
    {
        var (bestCtor, bestPropToParam) = FindBestConstructor(type, props);
        if (bestCtor is null || bestPropToParam is null)
        {
            return null;
        }

        var bestParams = bestCtor.GetParameters();
        var paramTypes = new Type[bestParams.Length];
        var defaults = new object?[bestParams.Length];
        var argsParam = Expression.Parameter(typeof(object?[]), "args");
        var ctorArgs = new Expression[bestParams.Length];

        for (var i = 0; i < bestParams.Length; i++)
        {
            var p = bestParams[i];
            paramTypes[i] = p.ParameterType;
            defaults[i] = GetParameterDefaultValue(p);
            ctorArgs[i] = Expression.Convert(Expression.ArrayIndex(argsParam, Expression.Constant(i)), p.ParameterType);
        }

        var invoker = Expression.Lambda<Func<object?[], T>>(Expression.New(bestCtor, ctorArgs), argsParam).Compile();
        var (propTypes, extraSetters) = BuildExtraPropertySetters(props, bestPropToParam);
        return new ConstructorPlan(invoker, paramTypes, defaults, bestPropToParam, propTypes, extraSetters);
    }

    private static (ConstructorInfo? Ctor, int[]? PropToParam) FindBestConstructor(Type type, PropertyInfo[] props)
    {
        var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        ConstructorInfo? bestCtor = null;
        int[]? bestMap = null;
        var bestMatches = -1;

        foreach (var ctor in ctors)
        {
            var parameters = ctor.GetParameters();
            var map = new int[props.Length];
            Array.Fill(map, -1);
            var matched = 0;

            for (var pIdx = 0; pIdx < parameters.Length; pIdx++)
            {
                var pName = parameters[pIdx].Name;
                if (pName is null)
                {
                    continue;
                }

                for (var i = 0; i < props.Length; i++)
                {
                    if (string.Equals(props[i].Name, pName, StringComparison.OrdinalIgnoreCase))
                    {
                        map[i] = pIdx;
                        matched++;
                        break;
                    }
                }
            }

            if (matched > bestMatches)
            {
                bestMatches = matched;
                bestCtor = ctor;
                bestMap = map;
            }
        }

        return (bestCtor, bestMap);
    }

    private static object? GetParameterDefaultValue(ParameterInfo p)
    {
        if (p.HasDefaultValue)
        {
            return p.DefaultValue;
        }

        return p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null;
    }

    private static (Type[] PropTypes, Action<object, object?>?[] ExtraSetters) BuildExtraPropertySetters(
        PropertyInfo[] props,
        int[] propToParam)
    {
        var propTypes = new Type[props.Length];
        var extraSetters = new Action<object, object?>?[props.Length];
        for (var i = 0; i < props.Length; i++)
        {
            propTypes[i] = props[i].PropertyType;
            if (propToParam[i] >= 0)
            {
                continue;
            }

            var setMethod = props[i].GetSetMethod(nonPublic: false);
            if (setMethod is not null)
            {
                var instParam = Expression.Parameter(typeof(object), "inst");
                var valParam = Expression.Parameter(typeof(object), "val");
                var call = Expression.Call(
                    Expression.Convert(instParam, setMethod.DeclaringType!),
                    setMethod,
                    Expression.Convert(valParam, props[i].PropertyType));
                extraSetters[i] = Expression.Lambda<Action<object, object?>>(call, instParam, valParam).Compile();
            }
        }

        return (propTypes, extraSetters);
    }

    private static Action<AxonCharBuffer, T, char> CompileRowWriter(PropertyInfo[] props, bool isTimeSeries, int tsIndex)
    {
        var bufParam = Expression.Parameter(typeof(AxonCharBuffer), "buf");
        var itemParam = Expression.Parameter(typeof(T), "item");
        var delimParam = Expression.Parameter(typeof(char), "delim");
        var body = BuildWriteStatements(bufParam, itemParam, delimParam, baseDateParam: null, props, isTimeSeries, tsIndex);
        return Expression.Lambda<Action<AxonCharBuffer, T, char>>(body, bufParam, itemParam, delimParam).Compile();
    }

    private static Action<AxonCharBuffer, T, char, DateTime> CompileTimeSeriesRowWriter(PropertyInfo[] props, int tsIndex)
    {
        var bufParam = Expression.Parameter(typeof(AxonCharBuffer), "buf");
        var itemParam = Expression.Parameter(typeof(T), "item");
        var delimParam = Expression.Parameter(typeof(char), "delim");
        var baseDateParam = Expression.Parameter(typeof(DateTime), "baseDate");
        var body = BuildWriteStatements(bufParam, itemParam, delimParam, baseDateParam, props, isTimeSeries: true, tsIndex);
        return Expression.Lambda<Action<AxonCharBuffer, T, char, DateTime>>(body, bufParam, itemParam, delimParam, baseDateParam).Compile();
    }

    private static Expression BuildWriteStatements(
        ParameterExpression bufParam,
        ParameterExpression itemParam,
        ParameterExpression delimParam,
        ParameterExpression? baseDateParam,
        PropertyInfo[] props,
        bool isTimeSeries,
        int tsIndex)
    {
        var writeCharMethod = GetBufMethod(nameof(AxonCharBuffer.WriteChar), typeof(char));
        var writeNullMethod = GetBufMethod(nameof(AxonCharBuffer.WriteNull));
        var rowExprs = new List<Expression>((props.Length * 2) + 1);
        var isOnlyField = props.Length == 1;

        for (var i = 0; i < props.Length; i++)
        {
            if (i > 0)
            {
                rowExprs.Add(Expression.Call(bufParam, writeCharMethod, delimParam));
            }

            var propAccess = Expression.Property(itemParam, props[i]);
            rowExprs.Add(BuildWritePropertyExpression(
                bufParam,
                propAccess,
                props[i].PropertyType,
                delimParam,
                baseDateParam,
                isFirstField: i == 0,
                isOnlyField: isOnlyField,
                isTimeSeries: isTimeSeries,
                isTsField: isTimeSeries && i == tsIndex));
        }

        var rowBlock = rowExprs.Count == 0 ? (Expression)Expression.Empty() : Expression.Block(rowExprs);
        if (typeof(T).IsValueType)
        {
            return rowBlock;
        }

        var nullRowExprs = new List<Expression>(props.Length * 2);
        for (var i = 0; i < props.Length; i++)
        {
            if (i > 0)
            {
                nullRowExprs.Add(Expression.Call(bufParam, writeCharMethod, delimParam));
            }

            nullRowExprs.Add(Expression.Call(bufParam, writeNullMethod));
        }

        var nullBlock = nullRowExprs.Count == 0 ? (Expression)Expression.Empty() : Expression.Block(nullRowExprs);
        return Expression.IfThenElse(
            Expression.ReferenceEqual(itemParam, Expression.Constant(null, typeof(T))),
            nullBlock,
            rowBlock);
    }

#pragma warning disable S107 // Expression-tree compiler builder passes explicit codegen parameters.
    private static Expression BuildWritePropertyExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression delimParam,
        ParameterExpression? baseDateParam,
        bool isFirstField,
        bool isOnlyField,
        bool isTimeSeries,
        bool isTsField)
#pragma warning restore S107
    {
        if (isTsField && baseDateParam is not null)
        {
            var tsExpr = TryBuildTimeSeriesTimestampExpression(bufParam, propExpr, pt, baseDateParam);
            if (tsExpr is not null)
            {
                return tsExpr;
            }
        }

        return TryBuildCoreWriteExpression(bufParam, propExpr, pt, delimParam, isFirstField, isOnlyField, isTimeSeries)
            ?? TryBuildExtendedIntWriteExpression(bufParam, propExpr, pt)
            ?? TryBuildTemporalAndSpecialWriteExpression(bufParam, propExpr, pt, delimParam, isFirstField)
            ?? Expression.Call(
                ((Action<AxonCharBuffer, object?, char, bool, bool>)WriteObjectFallback).Method,
                bufParam,
                Expression.Convert(propExpr, typeof(object)),
                delimParam,
                Expression.Constant(isFirstField),
                Expression.Constant(isOnlyField));
    }

    private static Expression? TryBuildTimeSeriesTimestampExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression baseDateParam)
    {
        var writeTsDt = GetBufMethod(nameof(AxonCharBuffer.WriteTimeSeriesDateTime), typeof(DateTime), typeof(DateTime));
        var writeNull = GetBufMethod(nameof(AxonCharBuffer.WriteNull));

        if (pt == typeof(DateTime))
        {
            return Expression.Call(bufParam, writeTsDt, propExpr, baseDateParam);
        }

        if (pt == typeof(DateTime?))
        {
            var local = Expression.Variable(typeof(DateTime?), "dtOpt");
            return Expression.Block(
                [local],
                Expression.Assign(local, propExpr),
                Expression.IfThenElse(
                    Expression.Property(local, nameof(Nullable<DateTime>.HasValue)),
                    Expression.Call(bufParam, writeTsDt, Expression.Property(local, nameof(Nullable<DateTime>.Value)), baseDateParam),
                    Expression.Call(bufParam, writeNull)));
        }

        if (pt == typeof(DateTimeOffset))
        {
            return Expression.Call(bufParam, writeTsDt, Expression.Property(propExpr, nameof(DateTimeOffset.UtcDateTime)), baseDateParam);
        }

        if (pt == typeof(DateTimeOffset?))
        {
            var local = Expression.Variable(typeof(DateTimeOffset?), "dtoOpt");
            return Expression.Block(
                [local],
                Expression.Assign(local, propExpr),
                Expression.IfThenElse(
                    Expression.Property(local, nameof(Nullable<DateTimeOffset>.HasValue)),
                    Expression.Call(
                        bufParam,
                        writeTsDt,
                        Expression.Property(Expression.Property(local, nameof(Nullable<DateTimeOffset>.Value)), nameof(DateTimeOffset.UtcDateTime)),
                        baseDateParam),
                    Expression.Call(bufParam, writeNull)));
        }

        return null;
    }

    private static Expression? TryBuildCoreWriteExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression delimParam,
        bool isFirstField,
        bool isOnlyField,
        bool isTimeSeries)
    {
        if (pt == typeof(string) || pt == typeof(Utf8String) || pt == typeof(Utf8String?))
        {
            return BuildStringWriteExpression(bufParam, propExpr, pt, delimParam, isFirstField, isOnlyField);
        }

        if (pt == typeof(int))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteInt32), typeof(int)), propExpr);
        }

        if (pt == typeof(int?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableInt32), typeof(int?)), propExpr);
        }

        if (pt == typeof(long))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteInt64), typeof(long)), propExpr);
        }

        if (pt == typeof(long?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableInt64), typeof(long?)), propExpr);
        }

        if (pt == typeof(bool))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteBool), typeof(bool)), propExpr);
        }

        if (pt == typeof(bool?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableBool), typeof(bool?)), propExpr);
        }

        return TryBuildNumericWriteExpression(bufParam, propExpr, pt, isTimeSeries);
    }

    private static Expression BuildStringWriteExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression delimParam,
        bool isFirstField,
        bool isOnlyField)
    {
        string methodName;
        if (pt == typeof(string))
        {
            methodName = nameof(AxonCharBuffer.WriteString);
        }
        else if (pt == typeof(Utf8String))
        {
            methodName = nameof(AxonCharBuffer.WriteUtf8String);
        }
        else
        {
            methodName = nameof(AxonCharBuffer.WriteNullableUtf8String);
        }

        return Expression.Call(
            bufParam,
            GetBufMethod(methodName, pt, typeof(char), typeof(bool), typeof(bool)),
            propExpr,
            delimParam,
            Expression.Constant(isFirstField),
            Expression.Constant(isOnlyField));
    }

    private static Expression? TryBuildNumericWriteExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        bool isTimeSeries)
    {
        if (pt == typeof(decimal))
        {
            var m = isTimeSeries ? nameof(AxonCharBuffer.WriteCompactDecimal) : nameof(AxonCharBuffer.WriteDecimal);
            return Expression.Call(bufParam, GetBufMethod(m, typeof(decimal)), propExpr);
        }

        if (pt == typeof(decimal?))
        {
            if (isTimeSeries)
            {
                var local = Expression.Variable(typeof(decimal?), "decOpt");
                return Expression.Block(
                    [local],
                    Expression.Assign(local, propExpr),
                    Expression.IfThenElse(
                        Expression.Property(local, nameof(Nullable<decimal>.HasValue)),
                        Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteCompactDecimal), typeof(decimal)), Expression.Property(local, nameof(Nullable<decimal>.Value))),
                        Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNull)))));
            }

            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableDecimal), typeof(decimal?)), propExpr);
        }

        if (pt == typeof(double))
        {
            var m = isTimeSeries ? nameof(AxonCharBuffer.WriteCompactDouble) : nameof(AxonCharBuffer.WriteDouble);
            return Expression.Call(bufParam, GetBufMethod(m, typeof(double)), propExpr);
        }

        if (pt == typeof(double?))
        {
            if (isTimeSeries)
            {
                var local = Expression.Variable(typeof(double?), "dblOpt");
                return Expression.Block(
                    [local],
                    Expression.Assign(local, propExpr),
                    Expression.IfThenElse(
                        Expression.Property(local, nameof(Nullable<double>.HasValue)),
                        Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteCompactDouble), typeof(double)), Expression.Property(local, nameof(Nullable<double>.Value))),
                        Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNull)))));
            }

            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableDouble), typeof(double?)), propExpr);
        }

        if (pt == typeof(float))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteFloat), typeof(float)), propExpr);
        }

        if (pt == typeof(float?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableFloat), typeof(float?)), propExpr);
        }

        return null;
    }

    private static Expression? TryBuildExtendedIntWriteExpression(ParameterExpression bufParam, Expression propExpr, Type pt) =>
        TryBuildSmallIntWriteExpression(bufParam, propExpr, pt)
        ?? TryBuildUnsignedIntWriteExpression(bufParam, propExpr, pt);

    private static Expression? TryBuildSmallIntWriteExpression(ParameterExpression bufParam, Expression propExpr, Type pt)
    {
        if (pt == typeof(short))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteInt16), typeof(short)), propExpr);
        }

        if (pt == typeof(short?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableInt16), typeof(short?)), propExpr);
        }

        if (pt == typeof(byte))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteByte), typeof(byte)), propExpr);
        }

        if (pt == typeof(byte?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableByte), typeof(byte?)), propExpr);
        }

        if (pt == typeof(sbyte))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteSByte), typeof(sbyte)), propExpr);
        }

        if (pt == typeof(sbyte?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableSByte), typeof(sbyte?)), propExpr);
        }

        return null;
    }

    private static Expression? TryBuildUnsignedIntWriteExpression(ParameterExpression bufParam, Expression propExpr, Type pt)
    {
        if (pt == typeof(uint))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteUInt32), typeof(uint)), propExpr);
        }

        if (pt == typeof(uint?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableUInt32), typeof(uint?)), propExpr);
        }

        if (pt == typeof(ulong))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteUInt64), typeof(ulong)), propExpr);
        }

        if (pt == typeof(ulong?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableUInt64), typeof(ulong?)), propExpr);
        }

        if (pt == typeof(ushort))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteUInt16), typeof(ushort)), propExpr);
        }

        if (pt == typeof(ushort?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableUInt16), typeof(ushort?)), propExpr);
        }

        return null;
    }

    private static Expression? TryBuildTemporalAndSpecialWriteExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression delimParam,
        bool isFirstField)
    {
        if (pt == typeof(DateTime))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteDateTime), typeof(DateTime)), propExpr);
        }

        if (pt == typeof(DateTime?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableDateTime), typeof(DateTime?)), propExpr);
        }

        if (pt == typeof(DateTimeOffset))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteDateTimeOffset), typeof(DateTimeOffset)), propExpr);
        }

        if (pt == typeof(DateTimeOffset?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableDateTimeOffset), typeof(DateTimeOffset?)), propExpr);
        }

        if (pt == typeof(DateOnly))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteDateOnly), typeof(DateOnly)), propExpr);
        }

        if (pt == typeof(DateOnly?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableDateOnly), typeof(DateOnly?)), propExpr);
        }

        if (pt == typeof(TimeOnly))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteTimeOnly), typeof(TimeOnly)), propExpr);
        }

        if (pt == typeof(TimeOnly?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableTimeOnly), typeof(TimeOnly?)), propExpr);
        }

        if (pt == typeof(TimeSpan))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteTimeSpan), typeof(TimeSpan)), propExpr);
        }

        if (pt == typeof(TimeSpan?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableTimeSpan), typeof(TimeSpan?)), propExpr);
        }

        return TryBuildMiscWriteExpression(bufParam, propExpr, pt, delimParam, isFirstField);
    }

    private static Expression? TryBuildMiscWriteExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression delimParam,
        bool isFirstField)
    {
        var firstConst = Expression.Constant(isFirstField);

        if (pt == typeof(Guid))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteGuid), typeof(Guid)), propExpr);
        }

        if (pt == typeof(Guid?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableGuid), typeof(Guid?)), propExpr);
        }

        if (pt == typeof(char))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteCharValue), typeof(char), typeof(char), typeof(bool)), propExpr, delimParam, firstConst);
        }

        if (pt == typeof(char?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableCharValue), typeof(char?), typeof(char), typeof(bool)), propExpr, delimParam, firstConst);
        }

        if (pt == typeof(Half))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteHalf), typeof(Half)), propExpr);
        }

        if (pt == typeof(Half?))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteNullableHalf), typeof(Half?)), propExpr);
        }

        if (pt == typeof(Uri))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteUri), typeof(Uri), typeof(char), typeof(bool)), propExpr, delimParam, firstConst);
        }

        if (pt == typeof(byte[]))
        {
            return Expression.Call(bufParam, GetBufMethod(nameof(AxonCharBuffer.WriteBytes), typeof(byte[])), propExpr);
        }

        return TryBuildEnumWriteExpression(bufParam, propExpr, pt, delimParam, firstConst);
    }

    private static Expression? TryBuildEnumWriteExpression(
        ParameterExpression bufParam,
        Expression propExpr,
        Type pt,
        ParameterExpression delimParam,
        ConstantExpression firstConst)
    {
        if (pt.IsEnum)
        {
            var writeEnum = typeof(AxonCharBuffer).GetMethod(nameof(AxonCharBuffer.WriteEnum), PublicDeclaredInstance)!.MakeGenericMethod(pt);
            return Expression.Call(bufParam, writeEnum, propExpr, delimParam, firstConst);
        }

        var underlying = Nullable.GetUnderlyingType(pt);
        if (underlying is not null && underlying.IsEnum)
        {
            var writeNullableEnum = typeof(AxonCharBuffer).GetMethod(nameof(AxonCharBuffer.WriteNullableEnum), PublicDeclaredInstance)!.MakeGenericMethod(underlying);
            return Expression.Call(bufParam, writeNullableEnum, propExpr, delimParam, firstConst);
        }

        return null;
    }

    private static MethodInfo GetBufMethod(string name, params Type[] types) =>
        typeof(AxonCharBuffer).GetMethod(name, PublicDeclaredInstance, binder: null, types, modifiers: null)!;

    private static void WriteObjectFallback(AxonCharBuffer buf, object? value, char delimiter, bool isFirstField, bool isOnlyField)
    {
        if (value is null)
        {
            buf.WriteNull();
            return;
        }

        buf.WriteString(value.ToString(), delimiter, isFirstField, isOnlyField);
    }

    private static Func<T, DateTime?> CompileTimestampExtractor(PropertyInfo prop)
    {
        var itemParam = Expression.Parameter(typeof(T), "item");
        var propAccess = Expression.Property(itemParam, prop);
        var pt = prop.PropertyType;
        Expression body;

        if (pt == typeof(DateTime))
        {
            body = Expression.Convert(propAccess, typeof(DateTime?));
        }
        else if (pt == typeof(DateTime?))
        {
            body = propAccess;
        }
        else if (pt == typeof(DateTimeOffset))
        {
            body = Expression.Convert(Expression.Property(propAccess, nameof(DateTimeOffset.UtcDateTime)), typeof(DateTime?));
        }
        else
        {
            var local = Expression.Variable(typeof(DateTimeOffset?), "dto");
            body = Expression.Block(
                [local],
                Expression.Assign(local, propAccess),
                Expression.Condition(
                    Expression.Property(local, nameof(Nullable<DateTimeOffset>.HasValue)),
                    Expression.Convert(
                        Expression.Property(Expression.Property(local, nameof(Nullable<DateTimeOffset>.Value)), nameof(DateTimeOffset.UtcDateTime)),
                        typeof(DateTime?)),
                    Expression.Constant(null, typeof(DateTime?))));
        }

        if (!typeof(T).IsValueType)
        {
            body = Expression.Condition(
                Expression.ReferenceEqual(itemParam, Expression.Constant(null, typeof(T))),
                Expression.Constant(null, typeof(DateTime?)),
                body);
        }

        return Expression.Lambda<Func<T, DateTime?>>(body, itemParam).Compile();
    }

    private T ReadRowDefaultCtor(ref AxonRowReader reader, int[]? columnMap, Schema schema, bool strict)
    {
        var obj = _defaultFactory!();
        var readers = _readers!;
        var fields = schema.Fields;
        var baseDate = schema.BaseDate;

        if (columnMap is null)
        {
            for (var i = 0; i < readers.Length; i++)
            {
                readers[i].ReadAndSet(ref obj, ref reader, fields[i].Name, fields[i].IsNullable, baseDate, strict);
            }
        }
        else
        {
            for (var i = 0; i < columnMap.Length; i++)
            {
                var ordinal = columnMap[i];
                if ((uint)ordinal < (uint)readers.Length)
                {
                    readers[ordinal].ReadAndSet(ref obj, ref reader, fields[i].Name, fields[i].IsNullable, baseDate, strict);
                }
                else
                {
                    reader.SkipNext(strict);
                }
            }
        }

        reader.EnsureEndOfRow(fields.Length, strict);
        return obj;
    }

    private T ReadRowParameterizedCtor(ref AxonRowReader reader, int[]? columnMap, Schema schema, bool strict)
    {
        var plan = _ctorPlan!;
        var args = new object?[plan.ParamTypes.Length];
        Array.Copy(plan.DefaultValues, args, plan.DefaultValues.Length);

        var extraProps = ReadCtorColumns(ref reader, columnMap, schema, strict, plan, args);
        reader.EnsureEndOfRow(schema.Fields.Length, strict);

        var instance = plan.Invoker(args);
        if (extraProps is not null)
        {
            foreach (var (ordinal, val) in extraProps)
            {
                plan.ExtraSetters[ordinal]?.Invoke(instance!, val);
            }
        }

        return instance;
    }

    private List<(int Ordinal, object? Value)>? ReadCtorColumns(
        ref AxonRowReader reader,
        int[]? columnMap,
        Schema schema,
        bool strict,
        ConstructorPlan plan,
        object?[] args)
    {
        var fields = schema.Fields;
        var baseDate = schema.BaseDate;
        var propCount = _canonicalNames.Length;
        var colCount = columnMap is null ? propCount : columnMap.Length;
        List<(int Ordinal, object? Value)>? extraProps = null;

        for (var i = 0; i < colCount; i++)
        {
            var ordinal = columnMap is null ? i : columnMap[i];
            if ((uint)ordinal >= (uint)propCount)
            {
                reader.SkipNext(strict);
                continue;
            }

            var paramIdx = plan.PropertyToParamIndex[ordinal];
            if (paramIdx >= 0)
            {
                args[paramIdx] = AxonColumnReaders.ReadBoxedValue(
                    ref reader,
                    plan.ParamTypes[paramIdx],
                    fields[i].Name,
                    fields[i].IsNullable,
                    baseDate,
                    strict);
            }
            else if (plan.ExtraSetters[ordinal] is not null)
            {
                var val = AxonColumnReaders.ReadBoxedValue(
                    ref reader,
                    plan.PropertyTypes[ordinal],
                    fields[i].Name,
                    fields[i].IsNullable,
                    baseDate,
                    strict);
                extraProps ??= [];
                extraProps.Add((ordinal, val));
            }
            else
            {
                reader.SkipNext(strict);
            }
        }

        return extraProps;
    }

    private sealed record ConstructorPlan(
        Func<object?[], T> Invoker,
        Type[] ParamTypes,
        object?[] DefaultValues,
        int[] PropertyToParamIndex,
        Type[] PropertyTypes,
        Action<object, object?>?[] ExtraSetters);
}
