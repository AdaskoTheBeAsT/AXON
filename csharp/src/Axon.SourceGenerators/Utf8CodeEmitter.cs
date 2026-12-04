using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Axon.SourceGenerators;

internal static class Utf8CodeEmitter
{
    public static void EmitUtf8Members(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        EmitUtf8Metadata(sb, model, i2);
        EmitUtf8WriteMethods(sb, model, i2, i3);
        EmitUtf8ReadMethods(sb, model, i2, i3);
    }

    private static void EmitUtf8Metadata(StringBuilder sb, TypeGenModel model, string i2)
    {
        sb.Append(i2).AppendLine("public override bool SupportsNativeUtf8 => true;");
        sb.AppendLine();
        sb.Append(i2).AppendLine("public override global::System.ReadOnlySpan<byte> GetFieldsHeaderSuffixUtf8(global::Axon.AxonNamingPolicy namingPolicy) => namingPolicy switch");
        sb.Append(i2).AppendLine("{");
        sb.Append(i2).Append("    global::Axon.AxonNamingPolicy.CamelCase => ").Append(CodeEmitter.QuoteUtf8(CodeEmitter.BuildHeaderSuffix(model, 1))).AppendLine(",");
        sb.Append(i2).Append("    global::Axon.AxonNamingPolicy.SnakeCase => ").Append(CodeEmitter.QuoteUtf8(CodeEmitter.BuildHeaderSuffix(model, 2))).AppendLine(",");
        sb.Append(i2).Append("    _ => ").Append(CodeEmitter.QuoteUtf8(CodeEmitter.BuildHeaderSuffix(model, 0))).AppendLine(",");
        sb.Append(i2).AppendLine("};");
        sb.AppendLine();
    }

    private static void EmitUtf8WriteMethods(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining | global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("public override void WriteRowUtf8(global::Axon.AxonUtf8Buffer buffer, ")
            .Append(model.Fqn).AppendLine(" value, byte delimiter)");
        sb.Append(i2).AppendLine("{");
        EmitUtf8RowWriteBody(sb, model, "value", i3, appendNewline: false);
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();

        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("public override void WriteRowsUtf8(global::Axon.AxonUtf8Buffer buffer, global::System.ReadOnlySpan<")
            .Append(model.Fqn).AppendLine("> items, byte delimiter)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("for (var i = 0; i < items.Length; i++)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var item = items[i];");
        EmitUtf8RowWriteBody(sb, model, "item", i3 + "    ", appendNewline: true);
        sb.Append(i3).AppendLine("}");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitUtf8RowWriteBody(StringBuilder sb, TypeGenModel model, string varName, string indent, bool appendNewline)
    {
        var count = model.Properties.Length;
        var isOnlyField = count == 1;
        var ops = new List<(string Unchecked, string Checked, int MaxBytes)>((count * 2) + 1);

        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                ops.Add(("buffer.WriteByteUnchecked(delimiter);", "buffer.WriteByte(delimiter);", 1));
            }

            var prop = model.Properties[i];
            ops.Add(BuildUtf8WriteOp(prop, $"{varName}.{prop.ClrName}", i == 0, isOnlyField));
        }

        if (appendNewline)
        {
            ops.Add(("buffer.WriteByteUnchecked((byte)'\\n');", "buffer.WriteByte((byte)'\\n');", 1));
        }

        var idx = 0;
        while (idx < ops.Count)
        {
            if (ops[idx].MaxBytes <= 0)
            {
                sb.Append(indent).AppendLine(ops[idx].Checked);
                idx++;
                continue;
            }

            var runStart = idx;
            var totalBytes = 0;
            while (idx < ops.Count && ops[idx].MaxBytes > 0)
            {
                totalBytes += ops[idx].MaxBytes;
                idx++;
            }

            if (idx - runStart == 1)
            {
                sb.Append(indent).AppendLine(ops[runStart].Checked);
            }
            else
            {
                sb.Append(indent).Append("buffer.EnsureCapacity(")
                    .Append(totalBytes.ToString(CultureInfo.InvariantCulture)).AppendLine(");");
                for (var j = runStart; j < idx; j++)
                {
                    sb.Append(indent).AppendLine(ops[j].Unchecked);
                }
            }
        }
    }

    private static (string Unchecked, string Checked, int MaxBytes) BuildUtf8WriteOp(PropertyGenModel prop, string expr, bool isFirst, bool isOnly)
    {
        var firstLit = isFirst ? "true" : "false";
        var onlyLit = isOnly ? "true" : "false";
        return prop.Kind switch
        {
            ScalarKind.Bool => ($"buffer.WriteBoolUnchecked({expr});", $"buffer.WriteBool({expr});", 1),
            ScalarKind.NullableBool => ($"buffer.WriteNullableBoolUnchecked({expr});", $"buffer.WriteNullableBool({expr});", 1),
            ScalarKind.Byte => ($"buffer.WriteUInt32Unchecked({expr});", $"buffer.WriteByteValue({expr});", 3),
            ScalarKind.SByte => ($"buffer.WriteInt32Unchecked({expr});", $"buffer.WriteSByte({expr});", 4),
            ScalarKind.UInt16 => ($"buffer.WriteUInt32Unchecked({expr});", $"buffer.WriteUInt16({expr});", 5),
            ScalarKind.Int16 => ($"buffer.WriteInt32Unchecked({expr});", $"buffer.WriteInt16({expr});", 6),
            ScalarKind.UInt32 => ($"buffer.WriteUInt32Unchecked({expr});", $"buffer.WriteUInt32({expr});", 10),
            ScalarKind.Int32 => ($"buffer.WriteInt32Unchecked({expr});", $"buffer.WriteInt32({expr});", 11),
            ScalarKind.NullableInt32 => ($"buffer.WriteNullableInt32Unchecked({expr});", $"buffer.WriteNullableInt32({expr});", 11),
            ScalarKind.Int64 => ($"buffer.WriteInt64Unchecked({expr});", $"buffer.WriteInt64({expr});", 20),
            ScalarKind.NullableInt64 => ($"buffer.WriteNullableInt64Unchecked({expr});", $"buffer.WriteNullableInt64({expr});", 20),
            ScalarKind.UInt64 => ($"buffer.WriteUInt64Unchecked({expr});", $"buffer.WriteUInt64({expr});", 20),
            ScalarKind.DateTime => ($"buffer.WriteDateTimeUnchecked({expr});", $"buffer.WriteDateTime({expr});", 32),
            ScalarKind.NullableDateTime => ($"buffer.WriteNullableDateTimeUnchecked({expr});", $"buffer.WriteNullableDateTime({expr});", 32),
            ScalarKind.NullableByte => (string.Empty, $"buffer.WriteNullableByteValue({expr});", 0),
            _ => (string.Empty, CodeEmitter.GetStandardWriteExpression(prop, expr, firstLit, onlyLit) + ";", 0),
        };
    }

    private static void EmitUtf8ReadMethods(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        var needsBaseDate = CodeEmitter.NeedsBaseDate(model);
        var needsFieldsInFast = model.Properties.Length > 64;
        var fastExtraArgs = (needsFieldsInFast ? ", fields" : string.Empty) + (needsBaseDate ? ", baseDate" : string.Empty);

        EmitReadRowUtf8Override(sb, model, i2, i3, needsBaseDate, fastExtraArgs);
        EmitReadRowsUtf8Override(sb, model, i2, i3, needsBaseDate, fastExtraArgs);
        EmitReadRowUtf8Helpers(sb, model, i2, i3, needsFieldsInFast, needsBaseDate);
    }

    private static void EmitReadRowUtf8Override(StringBuilder sb, TypeGenModel model, string i2, string i3, bool needsBaseDate, string fastExtraArgs)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("public override ").Append(model.Fqn)
            .AppendLine(" ReadRowUtf8(ref global::Axon.AxonUtf8RowReader reader, int[]? columnMap, global::Axon.Schema schema, bool strict)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("var fields = schema.Fields;");
        if (needsBaseDate)
        {
            sb.Append(i3).AppendLine("var baseDate = schema.BaseDate;");
        }

        sb.Append(i3).AppendLine("if (columnMap is null)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).Append("    return ReadRowFastUtf8(ref reader, ComputeNullableMask(schema)").Append(fastExtraArgs).AppendLine(", strict);");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).Append("return ReadRowMappedUtf8(ref reader, columnMap, fields")
            .Append(needsBaseDate ? ", baseDate" : string.Empty).AppendLine(", strict);");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitReadRowsUtf8Override(StringBuilder sb, TypeGenModel model, string i2, string i3, bool needsBaseDate, string fastExtraArgs)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).AppendLine("public override int ReadRowsUtf8(");
        sb.Append(i3).AppendLine("global::System.ReadOnlySpan<byte> input,");
        sb.Append(i3).AppendLine("ref int pos,");
        sb.Append(i3).AppendLine("global::Axon.Schema schema,");
        sb.Append(i3).AppendLine("bool isLegacy,");
        sb.Append(i3).AppendLine("int[]? columnMap,");
        sb.Append(i3).AppendLine("bool strict,");
        sb.Append(i3).AppendLine("bool firstOnly,");
        sb.Append(i3).Append("global::System.Collections.Generic.List<").Append(model.Fqn).AppendLine("> result,");
        sb.Append(i3).AppendLine("ref byte[]? scratch,");
        sb.Append(i3).AppendLine("global::Axon.AxonStringCache? stringCache)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("var delimiter = (byte)schema.Delimiter;");
        sb.Append(i3).AppendLine("var fields = schema.Fields;");
        if (needsBaseDate)
        {
            sb.Append(i3).AppendLine("var baseDate = schema.BaseDate;");
        }

        sb.Append(i3).AppendLine("var blockRows = 0;");
        sb.Append(i3).AppendLine("if (columnMap is null)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var nullableMask = ComputeNullableMask(schema);");
        EmitBulkUtf8FastLoop(sb, i3 + "    ", fastExtraArgs);
        EmitSimpleUtf8FastLoop(sb, i3 + "    ", fastExtraArgs);
        sb.Append(i3).AppendLine("}");
        EmitSimpleUtf8MappedLoop(sb, i3, needsBaseDate);
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitBulkUtf8FastLoop(StringBuilder sb, string indent, string fastExtraArgs)
    {
        sb.Append(indent).AppendLine("if (!firstOnly && schema.ExpectedRowCount is > 0 and <= 1_000_000)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var startCount = result.Count;");
        sb.Append(indent).AppendLine("    var expected = schema.ExpectedRowCount;");
        sb.Append(indent).AppendLine("    global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, startCount + expected);");
        sb.Append(indent).AppendLine("    var dstSpan = global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result).Slice(startCount, expected);");
        sb.Append(indent).AppendLine("    try");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        while (global::Axon.AxonSimdRowScanner.TryReadNextUtf8BlockRow(input, ref pos, isLegacy, out var rawLine))");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).AppendLine("            var reader = new global::Axon.AxonUtf8RowReader(rawLine, delimiter, scratch, stringCache);");
        sb.Append(indent).Append("            var item = ReadRowFastUtf8(ref reader, nullableMask").Append(fastExtraArgs).AppendLine(", strict);");
        sb.Append(indent).AppendLine("            scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("            if ((uint)blockRows < (uint)expected) dstSpan[blockRows] = item; else result.Add(item);");
        sb.Append(indent).AppendLine("            blockRows++;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("    finally");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (blockRows < expected) global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, startCount + blockRows);");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("    return blockRows;");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitSimpleUtf8FastLoop(StringBuilder sb, string indent, string fastExtraArgs)
    {
        sb.Append(indent).AppendLine("while (global::Axon.AxonSimdRowScanner.TryReadNextUtf8BlockRow(input, ref pos, isLegacy, out var rawLine))");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var reader = new global::Axon.AxonUtf8RowReader(rawLine, delimiter, scratch, stringCache);");
        sb.Append(indent).Append("    var item = ReadRowFastUtf8(ref reader, nullableMask").Append(fastExtraArgs).AppendLine(", strict);");
        sb.Append(indent).AppendLine("    scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("    result.Add(item);");
        sb.Append(indent).AppendLine("    blockRows++;");
        sb.Append(indent).AppendLine("    if (firstOnly) break;");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("return blockRows;");
    }

    private static void EmitSimpleUtf8MappedLoop(StringBuilder sb, string indent, bool needsBaseDate)
    {
        sb.Append(indent).AppendLine("while (global::Axon.AxonSimdRowScanner.TryReadNextUtf8BlockRow(input, ref pos, isLegacy, out var rawLine))");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var reader = new global::Axon.AxonUtf8RowReader(rawLine, delimiter, scratch, stringCache);");
        sb.Append(indent).Append("    var item = ReadRowMappedUtf8(ref reader, columnMap, fields")
            .Append(needsBaseDate ? ", baseDate" : string.Empty).AppendLine(", strict);");
        sb.Append(indent).AppendLine("    scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("    result.Add(item);");
        sb.Append(indent).AppendLine("    blockRows++;");
        sb.Append(indent).AppendLine("    if (firstOnly) break;");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("return blockRows;");
    }

    private static void EmitReadRowUtf8Helpers(StringBuilder sb, TypeGenModel model, string i2, string i3, bool needsFieldsInFast, bool needsBaseDate)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining | global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("private static ").Append(model.Fqn)
            .Append(" ReadRowFastUtf8(ref global::Axon.AxonUtf8RowReader reader, ulong nullableMask");
        if (needsFieldsInFast)
        {
            sb.Append(", global::Axon.FieldDefinition[] fields");
        }

        if (needsBaseDate)
        {
            sb.Append(", global::System.DateTime? baseDate");
        }

        sb.AppendLine(", bool strict)");
        sb.Append(i2).AppendLine("{");
        CodeEmitter.EmitFastReadPath(sb, model, i3);
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();

        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("private static ").Append(model.Fqn)
            .Append(" ReadRowMappedUtf8(ref global::Axon.AxonUtf8RowReader reader, int[] columnMap, global::Axon.FieldDefinition[] fields");
        if (needsBaseDate)
        {
            sb.Append(", global::System.DateTime? baseDate");
        }

        sb.AppendLine(", bool strict)");
        sb.Append(i2).AppendLine("{");
        CodeEmitter.EmitMappedReadPath(sb, model, i3);
        sb.Append(i2).AppendLine("}");
    }
}
