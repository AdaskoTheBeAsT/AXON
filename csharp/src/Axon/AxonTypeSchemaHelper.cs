using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Axon;

/// <summary>
/// Classifies CLR types and discovers ordered AXON-serializable properties.
/// </summary>
internal static class AxonTypeSchemaHelper
{
    public static bool IsScalarType(Type type)
    {
        var u = Nullable.GetUnderlyingType(type) ?? type;
        return u == typeof(string)
            || u == typeof(Utf8String)
            || u == typeof(int)
            || u == typeof(long)
            || u == typeof(short)
            || u == typeof(byte)
            || u == typeof(sbyte)
            || u == typeof(uint)
            || u == typeof(ulong)
            || u == typeof(ushort)
            || u == typeof(decimal)
            || u == typeof(double)
            || u == typeof(float)
            || u == typeof(Half)
            || u == typeof(bool)
            || u == typeof(DateTime)
            || u == typeof(DateTimeOffset)
            || u == typeof(DateOnly)
            || u == typeof(TimeOnly)
            || u == typeof(TimeSpan)
            || u == typeof(Guid)
            || u == typeof(char)
            || u == typeof(Uri)
            || u == typeof(byte[])
            || u.IsEnum;
    }

#pragma warning disable S3776 // Reflection collection classifier checks array, generic interfaces, and non-generic IEnumerable.
    public static bool IsCollectionType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.Interfaces)] Type type,
        out Type? elementType)
#pragma warning restore S3776
    {
        if (type == typeof(string) || type == typeof(byte[]))
        {
            elementType = null;
            return false;
        }

        if (type.IsArray)
        {
            elementType = type.GetElementType();
            return elementType is not null;
        }

        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            if (type.IsGenericType)
            {
                var def = type.GetGenericTypeDefinition();
                if (def == typeof(IEnumerable<>)
                    || def == typeof(IList<>)
                    || def == typeof(IReadOnlyList<>)
                    || def == typeof(ICollection<>)
                    || def == typeof(IReadOnlyCollection<>)
                    || def == typeof(List<>)
                    || def == typeof(HashSet<>)
                    || def == typeof(ISet<>))
                {
                    elementType = type.GetGenericArguments()[0];
                    return true;
                }
            }

            foreach (var iface in type.GetInterfaces())
            {
                if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    var elem = iface.GetGenericArguments()[0];
                    if (elem.IsGenericType && elem.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
                    {
                        continue;
                    }

                    elementType = elem;
                    return true;
                }
            }
        }

        elementType = null;
        return false;
    }

    [RequiresUnreferencedCode("Inspecting nested object types requires reflection over public properties.")]
    public static bool IsNestedComplexType(Type type)
    {
        var u = Nullable.GetUnderlyingType(type) ?? type;
        if (IsScalarType(u) || u == typeof(object) || u == typeof(Type) || typeof(Delegate).IsAssignableFrom(u))
        {
            return false;
        }

        if (IsCollectionType(u, out _))
        {
            return false;
        }

        return u.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Any(p => p.CanRead && p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<AxonIgnoreAttribute>() is null);
    }

    public static char GetTypeCode(Type propertyType)
    {
        var u = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        if (u == typeof(string) || u == typeof(Utf8String))
        {
            return 'S';
        }

        if (u == typeof(int)
            || u == typeof(long)
            || u == typeof(short)
            || u == typeof(byte)
            || u == typeof(sbyte)
            || u == typeof(uint)
            || u == typeof(ulong)
            || u == typeof(ushort))
        {
            return 'I';
        }

        if (u == typeof(decimal))
        {
            return 'D';
        }

        if (u == typeof(double) || u == typeof(float) || u == typeof(Half))
        {
            return 'F';
        }

        if (u == typeof(bool))
        {
            return 'B';
        }

        if (u == typeof(DateTime) || u == typeof(DateTimeOffset) || u == typeof(DateOnly))
        {
            return 'T';
        }

        return 'S';
    }

    public static bool IsNullablePropertyType(Type propertyType) =>
        !propertyType.IsValueType || Nullable.GetUnderlyingType(propertyType) is not null;

    [RequiresUnreferencedCode("Discovering AXON properties uses reflection.")]
    public static PropertyInfo[] GetOrderedProperties(Type type)
    {
        var raw = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead
                && p.GetIndexParameters().Length == 0
                && p.GetCustomAttribute<AxonIgnoreAttribute>() is null)
            .ToArray();

        return raw
            .Select((p, idx) => (Prop: p, Order: p.GetCustomAttribute<AxonPropertyOrderAttribute>()?.Order ?? 0, Index: idx))
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Index)
            .Select(x => x.Prop)
            .ToArray();
    }

    public static string GetFieldName(PropertyInfo prop, AxonNamingPolicy policy)
    {
        var attr = prop.GetCustomAttribute<AxonPropertyNameAttribute>();
        if (attr is not null && !string.IsNullOrEmpty(attr.Name))
        {
            return attr.Name;
        }

        return AxonNamingHelper.ConvertName(prop.Name, policy);
    }
}
