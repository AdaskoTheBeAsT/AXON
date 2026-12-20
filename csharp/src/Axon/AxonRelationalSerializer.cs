using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Axon;

/// <summary>
/// Serializes and rehydrates nested object graphs as normalized multi-table relational AXON blocks.
/// </summary>
[RequiresUnreferencedCode("Relational AXON decomposition inspects nested types via reflection.")]
[RequiresDynamicCode("Relational AXON decomposition instantiates generic collections and types at runtime.")]
internal static class AxonRelationalSerializer
{
    private enum PropKind
    {
        Scalar,
        NestedObject,
        Collection,
    }

    public static void Serialize(
        Type itemType,
        IList items,
        string blockName,
        AxonSerializerOptions options,
        AxonCharBuffer buffer)
    {
        var entries = new List<RowEntry>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var ancestor = item is not null && !itemType.IsValueType ? new AncestorNode(item, null) : null;
            entries.Add(new RowEntry(LinkId: 0, Value: item, Ancestors: ancestor));
        }

        WriteTable(itemType, entries, blockName, idColumnName: null, options, buffer, depth: 0);
    }

    public static List<T> Deserialize<T>(
        ReadOnlySpan<char> axon,
        string? blockName,
        AxonSerializerOptions options)
    {
        var (_, blocks) = AxonParser.Parse(axon, options.Strict);
        if (blocks.Count == 0)
        {
            return [];
        }

        var rootBlock = blockName is not null
            ? blocks.FirstOrDefault(b => b.SchemaName.Equals(blockName, StringComparison.OrdinalIgnoreCase))
            : blocks[0];

        if (rootBlock is null)
        {
            return [];
        }

        var blockMap = new Dictionary<string, DataBlock>(blocks.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var b in blocks)
        {
            blockMap.TryAdd(b.SchemaName, b);
        }

        var childLookupCache = new Dictionary<string, Dictionary<long, List<(int RowNumber, DataBlock.Row Row)>>>(StringComparer.OrdinalIgnoreCase);
        var result = new List<T>(rootBlock.Count);
        for (var i = 0; i < rootBlock.Count; i++)
        {
            var instance = HydrateObject(
                typeof(T),
                rootBlock.Rows[i],
                rootBlock.SchemaName,
                parentRowNumber1Based: i + 1,
                blockMap,
                childLookupCache,
                options,
                depth: 0);
            result.Add((T)instance!);
        }

        return result;
    }

    private static void WriteTable(
        Type itemType,
        List<RowEntry> entries,
        string blockName,
        string? idColumnName,
        AxonSerializerOptions options,
        AxonCharBuffer buffer,
        int depth)
    {
        if (depth > options.MaxDepth)
        {
            throw new InvalidOperationException($"Maximum AXON relational decomposition depth of {options.MaxDepth} exceeded.");
        }

        var propInfos = DescribeProperties(itemType, options.PropertyNamingPolicy);
        var delim = (char)options.Delimiter;
        var headerSuffix = BuildRelationalHeaderSuffix(idColumnName, propInfos);
        var childTables = new List<ChildTable>();
        var childTableByProp = new Dictionary<int, ChildTable>();
        var colOffset = idColumnName is not null ? 1 : 0;
        var isOnlyCol = propInfos.Length + colOffset == 1;

        if (options.HasV2CompactFeatures)
        {
            using var rawRows = new AxonCharBuffer(Math.Max(256, entries.Count * (propInfos.Length + colOffset) * 12))
            {
                UseHexFloat = options.UseHexFloat,
            };
            for (var rowIdx = 0; rowIdx < entries.Count; rowIdx++)
            {
                WriteTableRow(
                    entries[rowIdx],
                    rowIdx + 1,
                    blockName,
                    idColumnName is not null,
                    propInfos,
                    delim,
                    isOnlyCol,
                    childTables,
                    childTableByProp,
                    rawRows);
            }

            AxonV2Encoder.CompressRawBlock(buffer, blockName, headerSuffix.AsSpan(), rawRows.WrittenSpan, entries.Count, options);
        }
        else
        {
            buffer.WriteHeader(blockName, entries.Count, delim, baseDate: null, headerSuffix);
            for (var rowIdx = 0; rowIdx < entries.Count; rowIdx++)
            {
                WriteTableRow(
                    entries[rowIdx],
                    rowIdx + 1,
                    blockName,
                    idColumnName is not null,
                    propInfos,
                    delim,
                    isOnlyCol,
                    childTables,
                    childTableByProp,
                    buffer);
            }

            buffer.WriteChar('~');
        }

        WriteChildTables(childTables, delim, options, buffer, depth);
    }

    private static PropDescriptor[] DescribeProperties(Type itemType, AxonNamingPolicy policy)
    {
        var props = AxonTypeSchemaHelper.GetOrderedProperties(itemType);
        var propInfos = new PropDescriptor[props.Length];
        for (var i = 0; i < props.Length; i++)
        {
            var p = props[i];
            var fieldName = AxonTypeSchemaHelper.GetFieldName(p, policy);
            if (AxonTypeSchemaHelper.IsCollectionType(p.PropertyType, out var elemType) && elemType is not null)
            {
                propInfos[i] = new PropDescriptor(p, fieldName, PropKind.Collection, elemType);
            }
            else if (AxonTypeSchemaHelper.IsNestedComplexType(p.PropertyType))
            {
                var nestedType = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                propInfos[i] = new PropDescriptor(p, fieldName, PropKind.NestedObject, nestedType);
            }
            else
            {
                propInfos[i] = new PropDescriptor(p, fieldName, PropKind.Scalar, p.PropertyType);
            }
        }

        return propInfos;
    }

#pragma warning disable S107 // Internal relational table writer avoids allocating a context object per row.
    private static void WriteTableRow(
        RowEntry entry,
        int currentRowId,
        string blockName,
        bool hasIdColumn,
        PropDescriptor[] propInfos,
        char delim,
        bool isOnlyCol,
        List<ChildTable> childTables,
        Dictionary<int, ChildTable> childTableByProp,
        AxonCharBuffer buffer)
#pragma warning restore S107
    {
        var colOffset = 0;
        if (hasIdColumn)
        {
            buffer.WriteInt32(entry.LinkId);
            colOffset = 1;
        }

        if (entry.Value is null)
        {
            WriteNullColumns(buffer, propInfos.Length, colOffset, delim);
            return;
        }

        for (var i = 0; i < propInfos.Length; i++)
        {
            if (i + colOffset > 0)
            {
                buffer.WriteChar(delim);
            }

            var desc = propInfos[i];
            var val = desc.Property.GetValue(entry.Value);
            WritePropertyCell(desc, i, val, entry, currentRowId, blockName, delim, i + colOffset == 0, isOnlyCol, childTables, childTableByProp, buffer);
        }

        buffer.WriteChar('\n');
    }

    private static void WriteNullColumns(AxonCharBuffer buffer, int count, int colOffset, char delim)
    {
        for (var i = 0; i < count; i++)
        {
            if (i + colOffset > 0)
            {
                buffer.WriteChar(delim);
            }

            buffer.WriteNull();
        }

        buffer.WriteChar('\n');
    }

#pragma warning disable S107 // Internal relational cell writer avoids allocating a context object per cell.
    private static void WritePropertyCell(
        PropDescriptor desc,
        int propIdx,
        object? val,
        RowEntry entry,
        int currentRowId,
        string blockName,
        char delim,
        bool isFirstField,
        bool isOnlyField,
        List<ChildTable> childTables,
        Dictionary<int, ChildTable> childTableByProp,
        AxonCharBuffer buffer)
#pragma warning restore S107
    {
        if (desc.Kind == PropKind.Scalar)
        {
            WriteScalarValue(buffer, val, delim, isFirstField, isOnlyField);
            return;
        }

        if (val is null)
        {
            buffer.WriteNull();
            return;
        }

        if (desc.Kind == PropKind.NestedObject)
        {
            CheckCycle(entry.Ancestors, val);
            var table = GetOrCreateChildTable(childTables, childTableByProp, propIdx, $"{blockName}_{desc.FieldName}", desc.TargetType, isCollection: false);
            var childId = table.Entries.Count + 1;
            var nextAncestors = !desc.TargetType.IsValueType ? new AncestorNode(val, entry.Ancestors) : entry.Ancestors;
            table.Entries.Add(new RowEntry(childId, val, nextAncestors));
            buffer.WriteInt32(childId);
            return;
        }

        WriteCollectionCell(desc, propIdx, (IEnumerable)val, entry, currentRowId, blockName, childTables, childTableByProp, buffer);
    }

#pragma warning disable S107 // Internal relational collection writer passes explicit parent and child table state.
    private static void WriteCollectionCell(
        PropDescriptor desc,
        int propIdx,
        IEnumerable items,
        RowEntry entry,
        int currentRowId,
        string blockName,
        List<ChildTable> childTables,
        Dictionary<int, ChildTable> childTableByProp,
        AxonCharBuffer buffer)
#pragma warning restore S107
    {
        var count = 0;
        ChildTable? table = null;
        var trackRef = !desc.TargetType.IsValueType && !AxonTypeSchemaHelper.IsScalarType(desc.TargetType);

        foreach (var elem in items)
        {
            count++;
            table ??= GetOrCreateChildTable(childTables, childTableByProp, propIdx, $"{blockName}_{desc.FieldName}", desc.TargetType, isCollection: true);
            if (elem is not null && trackRef)
            {
                CheckCycle(entry.Ancestors, elem);
            }

            var nextAncestors = elem is not null && trackRef ? new AncestorNode(elem, entry.Ancestors) : entry.Ancestors;
            table.Entries.Add(new RowEntry(currentRowId, elem, nextAncestors));
        }

        buffer.WriteInt32(count);
    }

    private static void WriteChildTables(
        List<ChildTable> childTables,
        char delim,
        AxonSerializerOptions options,
        AxonCharBuffer buffer,
        int depth)
    {
        foreach (var child in childTables)
        {
            if (child.Entries.Count == 0)
            {
                continue;
            }

            buffer.WriteChar('\n');

            if (child.IsCollection && AxonTypeSchemaHelper.IsScalarType(child.ElementType))
            {
                WriteScalarCollectionTable(child, delim, options, buffer);
            }
            else
            {
                var childIdCol = child.IsCollection ? "_parentId" : "_id";
                WriteTable(child.ElementType, child.Entries, child.BlockName, childIdCol, options, buffer, depth + 1);
            }
        }
    }

    private static void WriteScalarCollectionTable(ChildTable child, char delim, AxonSerializerOptions options, AxonCharBuffer buffer)
    {
        var code = AxonTypeSchemaHelper.GetTypeCode(child.ElementType);
        var nullable = AxonTypeSchemaHelper.IsNullablePropertyType(child.ElementType) ? "?" : string.Empty;
        var suffix = $"(_parentId:I,Value:{code}{nullable})\n";

        if (options.HasV2CompactFeatures)
        {
            using var rawRows = new AxonCharBuffer(Math.Max(128, child.Entries.Count * 16));
            foreach (var entry in child.Entries)
            {
                rawRows.WriteInt32(entry.LinkId);
                rawRows.WriteChar(delim);
                WriteScalarValue(rawRows, entry.Value, delim, isFirstField: false, isOnlyField: false);
                rawRows.WriteChar('\n');
            }

            AxonV2Encoder.CompressRawBlock(buffer, child.BlockName, suffix.AsSpan(), rawRows.WrittenSpan, child.Entries.Count, options);
            return;
        }

        buffer.WriteHeader(child.BlockName, child.Entries.Count, delim, baseDate: null, suffix);

        foreach (var entry in child.Entries)
        {
            buffer.WriteInt32(entry.LinkId);
            buffer.WriteChar(delim);
            WriteScalarValue(buffer, entry.Value, delim, isFirstField: false, isOnlyField: false);
            buffer.WriteChar('\n');
        }

        buffer.WriteChar('~');
    }

    private static string BuildRelationalHeaderSuffix(string? idColumnName, PropDescriptor[] propInfos)
    {
        var sb = new StringBuilder((propInfos.Length + 1) * 16);
        sb.Append('(');
        var first = true;

        if (idColumnName is not null)
        {
            sb.Append(idColumnName);
            sb.Append(":I");
            first = false;
        }

        foreach (var desc in propInfos)
        {
            if (!first)
            {
                sb.Append(',');
            }

            first = false;
            sb.Append(desc.FieldName);
            sb.Append(':');

            if (desc.Kind is PropKind.NestedObject or PropKind.Collection)
            {
                sb.Append("I?");
            }
            else
            {
                sb.Append(AxonTypeSchemaHelper.GetTypeCode(desc.TargetType));
                if (AxonTypeSchemaHelper.IsNullablePropertyType(desc.TargetType))
                {
                    sb.Append('?');
                }
            }
        }

        sb.Append(")\n");
        return sb.ToString();
    }

    private static ChildTable GetOrCreateChildTable(
        List<ChildTable> tables,
        Dictionary<int, ChildTable> byProp,
        int propIndex,
        string blockName,
        Type elementType,
        bool isCollection)
    {
        if (!byProp.TryGetValue(propIndex, out var table))
        {
            table = new ChildTable(blockName, elementType, isCollection, []);
            byProp[propIndex] = table;
            tables.Add(table);
        }

        return table;
    }

    private static void CheckCycle(AncestorNode? node, object candidate)
    {
        while (node is not null)
        {
            if (ReferenceEquals(node.Instance, candidate))
            {
                throw new InvalidOperationException($"Circular reference detected while serializing type '{candidate.GetType().Name}'.");
            }

            node = node.Parent;
        }
    }

    private static void WriteScalarValue(AxonCharBuffer buffer, object? value, char delimiter, bool isFirstField, bool isOnlyField)
    {
        if (value is null)
        {
            buffer.WriteNull();
            return;
        }

        if (TryWriteCoreScalar(buffer, value, delimiter, isFirstField, isOnlyField))
        {
            return;
        }

        WriteExtendedScalar(buffer, value, delimiter, isFirstField, isOnlyField);
    }

    private static bool TryWriteCoreScalar(AxonCharBuffer buffer, object value, char delimiter, bool isFirstField, bool isOnlyField)
    {
        switch (value)
        {
            case string s:
                buffer.WriteString(s, delimiter, isFirstField, isOnlyField);
                return true;
            case int i:
                buffer.WriteInt32(i);
                return true;
            case long l:
                buffer.WriteInt64(l);
                return true;
            case decimal dec:
                buffer.WriteDecimal(dec);
                return true;
            case double d:
                buffer.WriteDouble(d);
                return true;
            case float f:
                buffer.WriteFloat(f);
                return true;
            case bool b:
                buffer.WriteBool(b);
                return true;
            case DateTime dt:
                buffer.WriteDateTime(dt);
                return true;
            case DateTimeOffset dto:
                buffer.WriteDateTimeOffset(dto);
                return true;
            case DateOnly dateOnly:
                buffer.WriteDateOnly(dateOnly);
                return true;
            default:
                return false;
        }
    }

    private static void WriteExtendedScalar(AxonCharBuffer buffer, object value, char delimiter, bool isFirstField, bool isOnlyField)
    {
        switch (value)
        {
            case TimeOnly timeOnly:
                buffer.WriteTimeOnly(timeOnly);
                break;
            case TimeSpan ts:
                buffer.WriteTimeSpan(ts);
                break;
            case Guid g:
                buffer.WriteGuid(g);
                break;
            case short sh:
                buffer.WriteInt16(sh);
                break;
            case byte bt:
                buffer.WriteByte(bt);
                break;
            case sbyte sb:
                buffer.WriteSByte(sb);
                break;
            case uint ui:
                buffer.WriteUInt32(ui);
                break;
            case ulong ul:
                buffer.WriteUInt64(ul);
                break;
            case ushort us:
                buffer.WriteUInt16(us);
                break;
            case char c:
                buffer.WriteCharValue(c, delimiter, isFirstField);
                break;
            case Half h:
                buffer.WriteHalf(h);
                break;
            case Uri uri:
                buffer.WriteUri(uri, delimiter, isFirstField);
                break;
            default:
                buffer.WriteString(value.ToString(), delimiter, isFirstField, isOnlyField);
                break;
        }
    }

#pragma warning disable S107 // Internal relational hydration passes block map and cache explicitly.
    private static object? HydrateObject(
        Type targetType,
        DataBlock.Row row,
        string currentBlockName,
        int parentRowNumber1Based,
        Dictionary<string, DataBlock> blockMap,
        Dictionary<string, Dictionary<long, List<(int RowNumber, DataBlock.Row Row)>>> childLookupCache,
        AxonSerializerOptions options,
        int depth)
#pragma warning restore S107
    {
        if (depth > options.MaxDepth)
        {
            throw new AxonParseException($"Maximum AXON deserialization depth of {options.MaxDepth} exceeded.");
        }

        var props = AxonTypeSchemaHelper.GetOrderedProperties(targetType);
        var instance = Activator.CreateInstance(targetType)
            ?? throw new AxonParseException($"Could not instantiate type '{targetType.Name}'.");

        foreach (var prop in props)
        {
            if (prop.GetSetMethod(nonPublic: false) is null)
            {
                continue;
            }

            var matchedFieldName = FindRowFieldName(row, prop);
            if (AxonTypeSchemaHelper.IsCollectionType(prop.PropertyType, out var elemType) && elemType is not null)
            {
                HydrateCollectionProperty(instance, prop, elemType, row, matchedFieldName, currentBlockName, parentRowNumber1Based, blockMap, childLookupCache, options, depth);
            }
            else if (AxonTypeSchemaHelper.IsNestedComplexType(prop.PropertyType))
            {
                HydrateNestedObjectProperty(instance, prop, row, matchedFieldName, currentBlockName, blockMap, childLookupCache, options, depth);
            }
            else
            {
                HydrateScalarProperty(instance, prop, row, matchedFieldName, options.Strict);
            }
        }

        return instance;
    }

#pragma warning disable S107 // Internal relational hydration passes block map and cache explicitly.
    private static void HydrateCollectionProperty(
        object instance,
        PropertyInfo prop,
        Type elemType,
        DataBlock.Row row,
        string? matchedFieldName,
        string currentBlockName,
        int parentRowNumber1Based,
        Dictionary<string, DataBlock> blockMap,
        Dictionary<string, Dictionary<long, List<(int RowNumber, DataBlock.Row Row)>>> childLookupCache,
        AxonSerializerOptions options,
        int depth)
#pragma warning restore S107
    {
        if (matchedFieldName is not null && row.TryGetValue(matchedFieldName, out var countVal) && countVal is null)
        {
            prop.SetValue(instance, null);
            return;
        }

        var childBlock = FindChildBlock(blockMap, currentBlockName, prop, matchedFieldName);
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(elemType))!;
        if (childBlock is not null
            && GetGroupedChildRows(childBlock, "_parentId", parentRowNumber1Based, childLookupCache) is { } childRows)
        {
            var isScalarElem = AxonTypeSchemaHelper.IsScalarType(elemType);
            for (var idx = 0; idx < childRows.Count; idx++)
            {
                var (childRowNumber, childRow) = childRows[idx];
                if (isScalarElem)
                {
                    var rawVal = ExtractScalarCollectionValue(childRow);
                    list.Add(ConvertRowValue(rawVal, elemType, options.Strict));
                }
                else
                {
                    var hydrated = HydrateObject(elemType, childRow, childBlock.SchemaName, childRowNumber, blockMap, childLookupCache, options, depth + 1);
                    list.Add(hydrated);
                }
            }
        }

        prop.SetValue(instance, MaterializeCollection(list, prop.PropertyType, elemType));
    }

    private static object? ExtractScalarCollectionValue(DataBlock.Row childRow)
    {
        if (childRow.TryGetValue("Value", out var v))
        {
            return v;
        }

        return childRow.Count > 1 ? childRow[1] : null;
    }

#pragma warning disable S107 // Internal relational hydration passes block map and cache explicitly.
    private static void HydrateNestedObjectProperty(
        object instance,
        PropertyInfo prop,
        DataBlock.Row row,
        string? matchedFieldName,
        string currentBlockName,
        Dictionary<string, DataBlock> blockMap,
        Dictionary<string, Dictionary<long, List<(int RowNumber, DataBlock.Row Row)>>> childLookupCache,
        AxonSerializerOptions options,
        int depth)
#pragma warning restore S107
    {
        if (matchedFieldName is null || !row.TryGetValue(matchedFieldName, out var fkVal) || fkVal is null)
        {
            prop.SetValue(instance, null);
            return;
        }

        var fkId = Convert.ToInt64(fkVal, CultureInfo.InvariantCulture);
        var childBlock = FindChildBlock(blockMap, currentBlockName, prop, matchedFieldName);
        if (childBlock is null)
        {
            return;
        }

        var matched = GetGroupedChildRows(childBlock, "_id", fkId, childLookupCache);
        if (matched is { Count: > 0 })
        {
            var nestedType = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
            var (childRowNumber, childRow) = matched[0];
            var childObj = HydrateObject(nestedType, childRow, childBlock.SchemaName, childRowNumber, blockMap, childLookupCache, options, depth + 1);
            prop.SetValue(instance, childObj);
        }
    }

    private static void HydrateScalarProperty(object instance, PropertyInfo prop, DataBlock.Row row, string? matchedFieldName, bool strict)
    {
        if (matchedFieldName is null || !row.TryGetValue(matchedFieldName, out var rawScalar))
        {
            return;
        }

        if (rawScalar is null)
        {
            if (strict && prop.PropertyType.IsValueType && Nullable.GetUnderlyingType(prop.PropertyType) is null)
            {
                throw new AxonParseException($"Null value cannot be assigned to non-nullable property '{prop.Name}'.");
            }

            prop.SetValue(instance, null);
            return;
        }

        prop.SetValue(instance, ConvertRowValue(rawScalar, prop.PropertyType, strict));
    }

    private static string? FindRowFieldName(DataBlock.Row row, PropertyInfo prop)
    {
        var customName = AxonTypeSchemaHelper.GetFieldName(prop, AxonNamingPolicy.None);
        if (row.ContainsKey(customName))
        {
            return customName;
        }

        if (row.ContainsKey(prop.Name))
        {
            return prop.Name;
        }

        var camel = AxonNamingHelper.ConvertName(prop.Name, AxonNamingPolicy.CamelCase);
        if (row.ContainsKey(camel))
        {
            return camel;
        }

        var snake = AxonNamingHelper.ConvertName(prop.Name, AxonNamingPolicy.SnakeCase);
        if (row.ContainsKey(snake))
        {
            return snake;
        }

        return row.Keys.FirstOrDefault(key =>
            key.Equals(customName, StringComparison.OrdinalIgnoreCase)
            || key.Equals(prop.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static DataBlock? FindChildBlock(
        Dictionary<string, DataBlock> blockMap,
        string parentBlockName,
        PropertyInfo prop,
        string? matchedFieldName)
    {
        if (matchedFieldName is not null && blockMap.TryGetValue($"{parentBlockName}_{matchedFieldName}", out var block))
        {
            return block;
        }

        var custom = AxonTypeSchemaHelper.GetFieldName(prop, AxonNamingPolicy.None);
        if (blockMap.TryGetValue($"{parentBlockName}_{custom}", out block))
        {
            return block;
        }

        if (blockMap.TryGetValue($"{parentBlockName}_{prop.Name}", out block))
        {
            return block;
        }

        var snake = AxonNamingHelper.ConvertName(prop.Name, AxonNamingPolicy.SnakeCase);
        return blockMap.TryGetValue($"{parentBlockName}_{snake}", out block) ? block : null;
    }

    private static List<(int RowNumber, DataBlock.Row Row)>? GetGroupedChildRows(
        DataBlock childBlock,
        string keyColumn,
        long keyValue,
        Dictionary<string, Dictionary<long, List<(int RowNumber, DataBlock.Row Row)>>> cache)
    {
        var cacheKey = $"{childBlock.SchemaName}|{keyColumn}";
        if (!cache.TryGetValue(cacheKey, out var groups))
        {
            groups = new Dictionary<long, List<(int RowNumber, DataBlock.Row Row)>>();
            for (var i = 0; i < childBlock.Count; i++)
            {
                var r = childBlock.Rows[i];
                if (!r.TryGetValue(keyColumn, out var rawKey) || rawKey is null)
                {
                    continue;
                }

                var id = Convert.ToInt64(rawKey, CultureInfo.InvariantCulture);
                if (!groups.TryGetValue(id, out var bucket))
                {
                    bucket = [];
                    groups[id] = bucket;
                }

                bucket.Add((i + 1, r));
            }

            cache[cacheKey] = groups;
        }

        return groups.TryGetValue(keyValue, out var rows) ? rows : null;
    }

    private static object MaterializeCollection(IList list, Type propertyType, Type elemType)
    {
        if (propertyType.IsArray)
        {
            var arr = Array.CreateInstance(elemType, list.Count);
            list.CopyTo(arr, 0);
            return arr;
        }

        if (propertyType.IsInstanceOfType(list))
        {
            return list;
        }

        if (propertyType.IsGenericType
            && (propertyType.GetGenericTypeDefinition() == typeof(HashSet<>) || propertyType.GetGenericTypeDefinition() == typeof(ISet<>)))
        {
            var setType = typeof(HashSet<>).MakeGenericType(elemType);
            return Activator.CreateInstance(setType, list)!;
        }

        return list;
    }

    private static object? ConvertRowValue(object? value, Type targetType, bool strict)
    {
        if (value is null)
        {
            if (strict && targetType.IsValueType && Nullable.GetUnderlyingType(targetType) is null)
            {
                throw new AxonParseException($"Null value cannot be assigned to non-nullable type '{targetType.Name}'.");
            }

            return null;
        }

        var u = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (value.GetType() == u)
        {
            return value;
        }

        if (value is long l && TryConvertLong(l, u, strict, out var convertedInt))
        {
            return convertedInt;
        }

        return ConvertSpecialOrChangeType(value, u);
    }

#pragma warning disable S3776 // Linear numeric conversion dispatch table across integer target types.
    private static bool TryConvertLong(long l, Type u, bool strict, out object result)
#pragma warning restore S3776
    {
        if (u == typeof(int))
        {
            result = strict ? ConvertChecked(() => checked((int)l)) : unchecked((int)l);
            return true;
        }

        if (u == typeof(short))
        {
            result = strict ? ConvertChecked(() => checked((short)l)) : unchecked((short)l);
            return true;
        }

        if (u == typeof(byte))
        {
            result = strict ? ConvertChecked(() => checked((byte)l)) : unchecked((byte)l);
            return true;
        }

        if (u == typeof(sbyte))
        {
            result = strict ? ConvertChecked(() => checked((sbyte)l)) : unchecked((sbyte)l);
            return true;
        }

        if (u == typeof(uint))
        {
            result = strict ? ConvertChecked(() => checked((uint)l)) : unchecked((uint)l);
            return true;
        }

        if (u == typeof(ulong))
        {
            result = strict ? ConvertChecked(() => checked((ulong)l)) : unchecked((ulong)l);
            return true;
        }

        if (u == typeof(ushort))
        {
            result = strict ? ConvertChecked(() => checked((ushort)l)) : unchecked((ushort)l);
            return true;
        }

        result = 0;
        return false;
    }

    private static T ConvertChecked<T>(Func<T> convert)
    {
        if (convert is null)
        {
            throw new ArgumentNullException(nameof(convert));
        }

        try
        {
            return convert.Invoke();
        }
        catch (OverflowException ex)
        {
            throw new AxonParseException($"Value is out of range for '{typeof(T).Name}'.", ex);
        }
    }

    private static object? ConvertSpecialOrChangeType(object value, Type u)
    {
        if (u == typeof(string))
        {
            return value.ToString();
        }

        if (u == typeof(Guid))
        {
            return Guid.Parse(value.ToString()!);
        }

        if (u == typeof(DateOnly))
        {
            return value is DateTime dt ? DateOnly.FromDateTime(dt) : DateOnly.Parse(value.ToString()!, CultureInfo.InvariantCulture);
        }

        if (u == typeof(TimeOnly))
        {
            return value is DateTime dt ? TimeOnly.FromDateTime(dt) : TimeOnly.Parse(value.ToString()!, CultureInfo.InvariantCulture);
        }

        if (u == typeof(TimeSpan))
        {
            return TimeSpan.Parse(value.ToString()!, CultureInfo.InvariantCulture);
        }

        if (u == typeof(DateTimeOffset))
        {
            return value is DateTime dt ? new DateTimeOffset(dt) : DateTimeOffset.Parse(value.ToString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }

        if (u == typeof(Uri))
        {
            return new Uri(value.ToString()!, UriKind.RelativeOrAbsolute);
        }

        if (u == typeof(Half))
        {
            return (Half)Convert.ToSingle(value, CultureInfo.InvariantCulture);
        }

        if (u.IsEnum)
        {
            return Enum.Parse(u, value.ToString()!, ignoreCase: true);
        }

        return Convert.ChangeType(value, u, CultureInfo.InvariantCulture);
    }

    private sealed record PropDescriptor(PropertyInfo Property, string FieldName, PropKind Kind, Type TargetType);

    private sealed record RowEntry(int LinkId, object? Value, AncestorNode? Ancestors);

    private sealed record AncestorNode(object Instance, AncestorNode? Parent);

    private sealed record ChildTable(string BlockName, Type ElementType, bool IsCollection, List<RowEntry> Entries);
}
