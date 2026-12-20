using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Axon.SourceGenerators;

#pragma warning disable S1192 // Code-generation templates intentionally repeat C# syntax fragments.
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
        EmitCompactUtf8Support(sb, model, i2);
        if (HasUtf8StringProperty(model))
        {
            sb.AppendLine();
            sb.Append(i2).AppendLine("public override bool HasUtf8StringProperties => true;");
        }

        var defaultNullableMask = ComputeDefaultNullableMask(model);
        if (defaultNullableMask != 0UL)
        {
            sb.AppendLine();
            sb.Append(i2).Append("public override ulong DefaultNullableMask => 0x")
                .Append(defaultNullableMask.ToString("X", CultureInfo.InvariantCulture))
                .AppendLine("UL;");
        }

        sb.AppendLine();
        sb.Append(i2).AppendLine("public override global::System.ReadOnlySpan<byte> GetFieldsHeaderSuffixUtf8(global::Axon.AxonNamingPolicy namingPolicy) => namingPolicy switch");
        sb.Append(i2).AppendLine("{");
        sb.Append(i2).Append("    global::Axon.AxonNamingPolicy.CamelCase => ").Append(CodeEmitter.QuoteUtf8(CodeEmitter.BuildHeaderSuffix(model, 1))).AppendLine(",");
        sb.Append(i2).Append("    global::Axon.AxonNamingPolicy.SnakeCase => ").Append(CodeEmitter.QuoteUtf8(CodeEmitter.BuildHeaderSuffix(model, 2))).AppendLine(",");
        sb.Append(i2).Append("    _ => ").Append(CodeEmitter.QuoteUtf8(CodeEmitter.BuildHeaderSuffix(model, 0))).AppendLine(",");
        sb.Append(i2).AppendLine("};");
        sb.AppendLine();
    }

    private static void EmitCompactUtf8Support(StringBuilder sb, TypeGenModel model, string indent)
    {
        var types = new List<string>(model.Properties.Length);
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var type = model.Properties[i].Kind switch
            {
                ScalarKind.String or ScalarKind.Utf8String or ScalarKind.NullableUtf8String => "String",
                ScalarKind.Int32 or ScalarKind.NullableInt32 or ScalarKind.Int64 or ScalarKind.NullableInt64 => "Integer",
                ScalarKind.Decimal or ScalarKind.NullableDecimal => "Decimal",
                ScalarKind.Bool or ScalarKind.NullableBool => "Boolean",
                ScalarKind.DateTime or ScalarKind.NullableDateTime => "Timestamp",
                _ => null,
            };
            if (type is null)
            {
                return;
            }

            types.Add("{ Type: global::Axon.AxonType." + type + " }");
        }

        sb.Append(indent).AppendLine("public override bool SupportsCompactUtf8(global::Axon.Schema schema) =>")
            .Append(indent).Append("    schema.Fields is [").Append(string.Join(", ", types)).AppendLine("];");
    }

    private static ulong ComputeDefaultNullableMask(TypeGenModel model)
    {
        var limit = model.Properties.Length < 64 ? model.Properties.Length : 64;
        var mask = 0UL;
        for (var i = 0; i < limit; i++)
        {
            if (model.Properties[i].SchemaNullable)
            {
                mask |= 1UL << i;
            }
        }

        return mask;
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
        if (CanUseRegisterCursorWrite(model))
        {
            EmitRegisterCursorWriteRowsUtf8Body(sb, model, i3);
        }
        else
        {
            sb.Append(i3).AppendLine("for (var i = 0; i < items.Length; i++)");
            sb.Append(i3).AppendLine("{");
            sb.Append(i3).AppendLine("    ref readonly var item = ref items[i];");
            EmitUtf8RowWriteBody(sb, model, "item", i3 + "    ", appendNewline: true);
            sb.Append(i3).AppendLine("}");
        }

        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static bool CanUseRegisterCursorWrite(TypeGenModel model)
    {
        if (model.Properties.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < model.Properties.Length; i++)
        {
            if (!IsRegisterCursorKind(model.Properties[i].Kind))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsRegisterCursorKind(ScalarKind kind) => kind is
        ScalarKind.Bool or ScalarKind.NullableBool or
        ScalarKind.Byte or ScalarKind.SByte or ScalarKind.UInt16 or ScalarKind.Int16 or
        ScalarKind.UInt32 or ScalarKind.Int32 or ScalarKind.NullableInt32 or
        ScalarKind.Int64 or ScalarKind.NullableInt64 or ScalarKind.UInt64 or
        ScalarKind.Decimal or ScalarKind.NullableDecimal or
        ScalarKind.DateTime or ScalarKind.NullableDateTime or
        ScalarKind.Utf8String or ScalarKind.NullableUtf8String;

    private static void EmitRegisterCursorWriteRowsUtf8Body(StringBuilder sb, TypeGenModel model, string i3)
    {
        var count = model.Properties.Length;
        var isOnly = count == 1;
        var totalFixed = count; // (count - 1) delimiters + 1 newline
        var dynExprs = new List<string>();
        var ops = new List<string>(count);

        for (var i = 0; i < count; i++)
        {
            var prop = model.Properties[i];
            var (stmt, fixedBytes, dynExpr) = BuildCursorWriteOp(prop, $"item.{prop.ClrName}", i == 0, isOnly);
            totalFixed += fixedBytes;
            if (dynExpr is not null)
            {
                dynExprs.Add(dynExpr);
            }

            ops.Add(stmt);
        }

        sb.Append(i3).AppendLine("if (items.IsEmpty) return;");
        sb.Append(i3).AppendLine("ref var buf = ref buffer.GetBufferReference(out var pos, out var cap);");
        sb.Append(i3).AppendLine("for (var i = 0; i < items.Length; i++)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    ref readonly var item = ref items[i];");
        sb.Append(i3).Append("    var needed = ").Append(totalFixed.ToString(CultureInfo.InvariantCulture));
        for (var d = 0; d < dynExprs.Count; d++)
        {
            sb.Append(" + ").Append(dynExprs[d]);
        }

        sb.AppendLine(";");
        sb.Append(i3).AppendLine("    if (pos + needed > cap) buf = ref buffer.GrowAndGetReference(pos, needed, out cap);");
        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                sb.Append(i3).AppendLine("    global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, pos++) = delimiter;");
            }

            sb.Append(i3).Append("    ").AppendLine(ops[i]);
        }

        sb.Append(i3).AppendLine("    global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, pos++) = (byte)'\\n';");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).AppendLine("buffer.SetPosition(pos);");
    }

    private static (string Statement, int FixedBytes, string? DynExpr) BuildCursorWriteOp(PropertyGenModel prop, string expr, bool isFirst, bool isOnly)
    {
        var firstLit = isFirst ? "true" : "false";
        var onlyLit = isOnly ? "true" : "false";
        return prop.Kind switch
        {
            ScalarKind.Bool => ($"global::Axon.AxonUtf8Buffer.WriteBoolAt(ref buf, ref pos, {expr});", 1, null),
            ScalarKind.NullableBool => ($"global::Axon.AxonUtf8Buffer.WriteNullableBoolAt(ref buf, ref pos, {expr});", 1, null),
            ScalarKind.Byte => ($"global::Axon.AxonUtf8Buffer.WriteUInt32At(ref buf, ref pos, {expr});", 3, null),
            ScalarKind.SByte => ($"global::Axon.AxonUtf8Buffer.WriteInt32At(ref buf, ref pos, {expr});", 4, null),
            ScalarKind.UInt16 => ($"global::Axon.AxonUtf8Buffer.WriteUInt32At(ref buf, ref pos, {expr});", 5, null),
            ScalarKind.Int16 => ($"global::Axon.AxonUtf8Buffer.WriteInt32At(ref buf, ref pos, {expr});", 6, null),
            ScalarKind.UInt32 => ($"global::Axon.AxonUtf8Buffer.WriteUInt32At(ref buf, ref pos, {expr});", 10, null),
            ScalarKind.Int32 => ($"global::Axon.AxonUtf8Buffer.WriteInt32At(ref buf, ref pos, {expr});", 11, null),
            ScalarKind.NullableInt32 => ($"global::Axon.AxonUtf8Buffer.WriteNullableInt32At(ref buf, ref pos, {expr});", 11, null),
            ScalarKind.Int64 => ($"global::Axon.AxonUtf8Buffer.WriteInt64At(ref buf, ref pos, {expr});", 20, null),
            ScalarKind.NullableInt64 => ($"global::Axon.AxonUtf8Buffer.WriteNullableInt64At(ref buf, ref pos, {expr});", 20, null),
            ScalarKind.UInt64 => ($"global::Axon.AxonUtf8Buffer.WriteUInt64At(ref buf, ref pos, {expr});", 20, null),
            ScalarKind.Decimal => ($"buf = ref global::Axon.AxonUtf8Buffer.WriteDecimalAt(buffer, ref buf, ref pos, ref cap, {expr});", 32, null),
            ScalarKind.NullableDecimal => ($"buf = ref global::Axon.AxonUtf8Buffer.WriteNullableDecimalAt(buffer, ref buf, ref pos, ref cap, {expr});", 32, null),
            ScalarKind.DateTime => ($"global::Axon.AxonUtf8Buffer.WriteDateTimeAt(ref buf, ref pos, {expr});", 32, null),
            ScalarKind.NullableDateTime => ($"global::Axon.AxonUtf8Buffer.WriteNullableDateTimeAt(ref buf, ref pos, {expr});", 32, null),
            ScalarKind.Utf8String => (
                $"buf = ref global::Axon.AxonUtf8Buffer.WriteUtf8StringAt(buffer, ref buf, ref pos, ref cap, {expr}, delimiter, {firstLit}, {onlyLit});",
                2,
                $"({expr}.ByteLength << 1)"),
            ScalarKind.NullableUtf8String => (
                $"buf = ref global::Axon.AxonUtf8Buffer.WriteNullableUtf8StringAt(buffer, ref buf, ref pos, ref cap, {expr}, delimiter, {firstLit}, {onlyLit});",
                2,
                $"({expr}.GetValueOrDefault().ByteLength << 1)"),
            _ => (string.Empty, 0, null),
        };
    }

    private static void EmitUtf8RowWriteBody(StringBuilder sb, TypeGenModel model, string varName, string indent, bool appendNewline)
    {
        var count = model.Properties.Length;
        var isOnlyField = count == 1;
        var ops = new List<(string Unchecked, string Checked, int FixedBytes, string? DynBytes)>((count * 2) + 1);

        for (var i = 0; i < count; i++)
        {
            if (i > 0)
            {
                ops.Add(("buffer.WriteByteUnchecked(delimiter);", "buffer.WriteByte(delimiter);", 1, null));
            }

            var prop = model.Properties[i];
            ops.Add(BuildUtf8WriteOp(prop, $"{varName}.{prop.ClrName}", i == 0, isOnlyField));
        }

        if (appendNewline)
        {
            ops.Add(("buffer.WriteByteUnchecked((byte)'\\n');", "buffer.WriteByte((byte)'\\n');", 1, null));
        }

        EmitBatchedUtf8Ops(sb, ops, indent);
    }

#pragma warning disable S3776 // Source generator batches adjacent fixed-size UTF-8 reserve operations.
    private static void EmitBatchedUtf8Ops(
        StringBuilder sb,
        List<(string Unchecked, string Checked, int FixedBytes, string? DynBytes)> ops,
        string indent)
#pragma warning restore S3776
    {
        var idx = 0;
        while (idx < ops.Count)
        {
            if (ops[idx].FixedBytes < 0)
            {
                sb.Append(indent).AppendLine(ops[idx].Checked);
                idx++;
                continue;
            }

            var runStart = idx;
            var totalFixed = 0;
            List<string>? dynExprs = null;
            while (idx < ops.Count && ops[idx].FixedBytes >= 0)
            {
                totalFixed += ops[idx].FixedBytes;
                if (ops[idx].DynBytes is { } dyn)
                {
                    dynExprs ??= new List<string>();
                    dynExprs.Add(dyn);
                }

                idx++;
            }

            if (idx - runStart == 1)
            {
                sb.Append(indent).AppendLine(ops[runStart].Checked);
                continue;
            }

            sb.Append(indent).Append("buffer.EnsureCapacity(")
                .Append(totalFixed.ToString(CultureInfo.InvariantCulture));
            if (dynExprs is not null)
            {
                for (var d = 0; d < dynExprs.Count; d++)
                {
                    sb.Append(" + ").Append(dynExprs[d]);
                }
            }

            sb.AppendLine(");");
            for (var j = runStart; j < idx; j++)
            {
                sb.Append(indent).AppendLine(ops[j].Unchecked);
            }
        }
    }

    private static (string Unchecked, string Checked, int FixedBytes, string? DynBytes) BuildUtf8WriteOp(PropertyGenModel prop, string expr, bool isFirst, bool isOnly)
    {
        var firstLit = isFirst ? "true" : "false";
        var onlyLit = isOnly ? "true" : "false";
        return prop.Kind switch
        {
            ScalarKind.Bool => ($"buffer.WriteBoolUnchecked({expr});", $"buffer.WriteBool({expr});", 1, null),
            ScalarKind.NullableBool => ($"buffer.WriteNullableBoolUnchecked({expr});", $"buffer.WriteNullableBool({expr});", 1, null),
            ScalarKind.Byte => ($"buffer.WriteUInt32Unchecked({expr});", $"buffer.WriteByteValue({expr});", 3, null),
            ScalarKind.SByte => ($"buffer.WriteInt32Unchecked({expr});", $"buffer.WriteSByte({expr});", 4, null),
            ScalarKind.UInt16 => ($"buffer.WriteUInt32Unchecked({expr});", $"buffer.WriteUInt16({expr});", 5, null),
            ScalarKind.Int16 => ($"buffer.WriteInt32Unchecked({expr});", $"buffer.WriteInt16({expr});", 6, null),
            ScalarKind.UInt32 => ($"buffer.WriteUInt32Unchecked({expr});", $"buffer.WriteUInt32({expr});", 10, null),
            ScalarKind.Int32 => ($"buffer.WriteInt32Unchecked({expr});", $"buffer.WriteInt32({expr});", 11, null),
            ScalarKind.NullableInt32 => ($"buffer.WriteNullableInt32Unchecked({expr});", $"buffer.WriteNullableInt32({expr});", 11, null),
            ScalarKind.Int64 => ($"buffer.WriteInt64Unchecked({expr});", $"buffer.WriteInt64({expr});", 20, null),
            ScalarKind.NullableInt64 => ($"buffer.WriteNullableInt64Unchecked({expr});", $"buffer.WriteNullableInt64({expr});", 20, null),
            ScalarKind.UInt64 => ($"buffer.WriteUInt64Unchecked({expr});", $"buffer.WriteUInt64({expr});", 20, null),
            ScalarKind.Decimal => ($"buffer.WriteDecimalUnchecked({expr});", $"buffer.WriteDecimal({expr});", 32, null),
            ScalarKind.NullableDecimal => ($"buffer.WriteNullableDecimalUnchecked({expr});", $"buffer.WriteNullableDecimal({expr});", 32, null),
            ScalarKind.DateTime => ($"buffer.WriteDateTimeUnchecked({expr});", $"buffer.WriteDateTime({expr});", 32, null),
            ScalarKind.NullableDateTime => ($"buffer.WriteNullableDateTimeUnchecked({expr});", $"buffer.WriteNullableDateTime({expr});", 32, null),
            ScalarKind.Utf8String => (
                $"buffer.WriteUtf8StringUnchecked({expr}, delimiter, {firstLit}, {onlyLit});",
                $"buffer.WriteUtf8String({expr}, delimiter, {firstLit}, {onlyLit});",
                2,
                $"({expr}.ByteLength << 1)"),
            ScalarKind.NullableUtf8String => (
                $"buffer.WriteNullableUtf8StringUnchecked({expr}, delimiter, {firstLit}, {onlyLit});",
                $"buffer.WriteNullableUtf8String({expr}, delimiter, {firstLit}, {onlyLit});",
                2,
                $"({expr}.GetValueOrDefault().ByteLength << 1)"),
            ScalarKind.NullableByte => (string.Empty, $"buffer.WriteNullableByteValue({expr});", -1, null),
            _ => (string.Empty, CodeEmitter.GetStandardWriteExpression(prop, expr, firstLit, onlyLit) + ";", -1, null),
        };
    }

    private static void EmitUtf8ReadMethods(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        var needsBaseDate = CodeEmitter.NeedsBaseDate(model);
        var needsFieldsInFast = model.Properties.Length > 64;
        var fastExtraArgs = (needsFieldsInFast ? ", fields" : string.Empty) + (needsBaseDate ? ", baseDate" : string.Empty);

        EmitReadRowUtf8Override(sb, model, i2, i3, needsBaseDate, fastExtraArgs);
        EmitReadRowsUtf8Override(sb, model, i2, i3, needsBaseDate, fastExtraArgs);
        EmitReadRowsUtf8MemoryOverride(sb, model, i2, i3, needsBaseDate, fastExtraArgs);
        if (model.Properties.Length is > 0 and <= 64)
        {
            var useTape = CanUseTapeFastPath(model);
            var nullBaseArg = needsBaseDate ? ", null" : string.Empty;
            EmitReadRowsUtf8FastOverride(sb, model, i2, i3, isMemory: false, useTape, nullBaseArg);
            EmitReadRowsUtf8FastOverride(sb, model, i2, i3, isMemory: true, useTape, nullBaseArg);
            EmitReadRowsUtf8ToSpanOverride(sb, model, i2, i3, isMemory: false, useTape, nullBaseArg);
            EmitReadRowsUtf8ToSpanOverride(sb, model, i2, i3, isMemory: true, useTape, nullBaseArg);
            if (useTape)
            {
                EmitReadRowsUtf8TapeHelper(sb, model, i2, i3);
            }
        }

        EmitReadRowUtf8Helpers(sb, model, i2, i3, needsFieldsInFast, needsBaseDate);
    }

    private static bool CanUseTapeFastPath(TypeGenModel model)
    {
        if (model.Properties.Length is <= 0 or > 64)
        {
            return false;
        }

        for (var i = 0; i < model.Properties.Length; i++)
        {
            var prop = model.Properties[i];
            if (!prop.CanSetPublic && model.HasParameterlessCtor && !model.NeedsObjectInitializer)
            {
                continue;
            }

            if (!IsTapeSupportedKind(prop.Kind))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsTapeSupportedKind(ScalarKind kind) => kind is
        ScalarKind.String or ScalarKind.Utf8String or ScalarKind.NullableUtf8String or
        ScalarKind.Int32 or ScalarKind.NullableInt32 or
        ScalarKind.Int64 or ScalarKind.NullableInt64 or
        ScalarKind.Int16 or ScalarKind.Byte or ScalarKind.SByte or ScalarKind.UInt16 or
        ScalarKind.UInt32 or ScalarKind.UInt64 or
        ScalarKind.Decimal or ScalarKind.NullableDecimal or
        ScalarKind.Double or ScalarKind.NullableDouble or
        ScalarKind.Float or ScalarKind.NullableFloat or
        ScalarKind.Bool or ScalarKind.NullableBool or
        ScalarKind.DateTime or ScalarKind.NullableDateTime or
        ScalarKind.Guid or ScalarKind.NullableGuid;

    private static bool HasUtf8StringProperty(TypeGenModel model)
    {
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var kind = model.Properties[i].Kind;
            if (kind is ScalarKind.Utf8String or ScalarKind.NullableUtf8String)
            {
                return true;
            }
        }

        return false;
    }

    private static void EmitReadRowsUtf8FastOverride(
        StringBuilder sb,
        TypeGenModel model,
        string i2,
        string i3,
        bool isMemory,
        bool useTape,
        string nullBaseArg)
    {
        var inputType = isMemory ? "global::System.ReadOnlyMemory<byte>" : "global::System.ReadOnlySpan<byte>";
        var memArg = isMemory ? "input" : "default";
        var spanArg = isMemory ? "input.Span" : "input";

        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]")
            .Append(i2).AppendLine("public override int ReadRowsUtf8Fast(")
            .Append(i3).Append(inputType).AppendLine(" input,")
            .Append(i3).AppendLine("ref int pos,")
            .Append(i3).AppendLine("byte delimiter,")
            .Append(i3).AppendLine("int expectedRowCount,")
            .Append(i3).AppendLine("ulong nullableMask,")
            .Append(i3).AppendLine("bool strict,")
            .Append(i3).AppendLine("bool firstOnly,")
            .Append(i3).Append("global::System.Collections.Generic.List<").Append(model.Fqn).AppendLine("> result,")
            .Append(i3).AppendLine("ref byte[]? scratch,")
            .Append(i3).AppendLine("global::Axon.AxonStringCache? stringCache)")
            .Append(i2).AppendLine("{");
        if (isMemory)
        {
            sb.Append(i3).AppendLine("var span = input.Span;");
            spanArg = "span";
        }

        sb.Append(i3).AppendLine("var blockRows = 0;");
        sb.Append(i3).AppendLine("if (!firstOnly && expectedRowCount is > 0 and <= 1_000_000)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var startCount = result.Count;");
        sb.Append(i3).AppendLine("    global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, startCount + expectedRowCount);");
        sb.Append(i3).AppendLine("    var dstSpan = global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result).Slice(startCount, expectedRowCount);");
        sb.Append(i3).AppendLine("    try");
        sb.Append(i3).AppendLine("    {");
        if (useTape)
        {
            sb.Append(i3).Append("        blockRows = ReadRowsUtf8Tape(").Append(memArg).Append(", ").Append(spanArg)
                .AppendLine(", ref pos, delimiter, nullableMask, strict, dstSpan, stringCache, out var blockEnded);");
            sb.Append(i3).AppendLine("        if (blockEnded) return blockRows;");
        }

        EmitFastFallbackBulkLoop(sb, i3 + "        ", memArg, spanArg, nullBaseArg);
        sb.Append(i3).AppendLine("    }");
        sb.Append(i3).AppendLine("    finally");
        sb.Append(i3).AppendLine("    {");
        sb.Append(i3).AppendLine("        if (blockRows < expectedRowCount) global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, startCount + blockRows);");
        sb.Append(i3).AppendLine("    }");
        sb.Append(i3).AppendLine("    return blockRows;");
        sb.Append(i3).AppendLine("}");
        EmitFastFallbackSimpleLoop(sb, i3, memArg, spanArg, nullBaseArg);
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitFastFallbackBulkLoop(StringBuilder sb, string indent, string memArg, string spanArg, string nullBaseArg)
    {
        sb.Append(indent).Append("var bulkReader = global::Axon.AxonUtf8RowReader.CreateBlockReader(")
            .Append(memArg).Append(", ").Append(spanArg).AppendLine(", pos, delimiter, scratch, stringCache);");
        sb.Append(indent).AppendLine("try");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    while (bulkReader.TryStartNextBlockRow(isLegacy: false))");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        var item = ReadRowFastUtf8(ref bulkReader, nullableMask").Append(nullBaseArg).AppendLine(", strict);");
        sb.Append(indent).AppendLine("        if ((uint)blockRows < (uint)expectedRowCount) dstSpan[blockRows] = item; else result.Add(item);");
        sb.Append(indent).AppendLine("        blockRows++;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("finally");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    scratch = bulkReader.ScratchBuffer;");
        sb.Append(indent).AppendLine("    pos = bulkReader.Position;");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitFastFallbackSimpleLoop(StringBuilder sb, string indent, string memArg, string spanArg, string nullBaseArg)
    {
        sb.Append(indent).Append("var reader = global::Axon.AxonUtf8RowReader.CreateBlockReader(")
            .Append(memArg).Append(", ").Append(spanArg).AppendLine(", pos, delimiter, scratch, stringCache);");
        sb.Append(indent).AppendLine("try");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    while (reader.TryStartNextBlockRow(isLegacy: false))");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        result.Add(ReadRowFastUtf8(ref reader, nullableMask").Append(nullBaseArg).AppendLine(", strict));");
        sb.Append(indent).AppendLine("        blockRows++;");
        sb.Append(indent).AppendLine("        if (firstOnly) { reader.SkipToEndOfRow(); break; }");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("finally");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("    pos = reader.Position;");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("return blockRows;");
    }

    private static void EmitReadRowsUtf8ToSpanOverride(
        StringBuilder sb,
        TypeGenModel model,
        string i2,
        string i3,
        bool isMemory,
        bool useTape,
        string nullBaseArg)
    {
        var inputType = isMemory ? "global::System.ReadOnlyMemory<byte>" : "global::System.ReadOnlySpan<byte>";
        var memArg = isMemory ? "input" : "default";
        var spanArg = isMemory ? "span" : "input";

        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).AppendLine("public override int ReadRowsUtf8ToSpan(");
        sb.Append(i3).Append(inputType).AppendLine(" input,");
        sb.Append(i3).AppendLine("ref int pos,");
        sb.Append(i3).AppendLine("byte delimiter,");
        sb.Append(i3).AppendLine("ulong nullableMask,");
        sb.Append(i3).AppendLine("bool strict,");
        sb.Append(i3).Append("global::System.Span<").Append(model.Fqn).AppendLine("> destination,");
        sb.Append(i3).AppendLine("ref byte[]? scratch,");
        sb.Append(i3).AppendLine("global::Axon.AxonStringCache? stringCache)");
        sb.Append(i2).AppendLine("{");
        if (isMemory)
        {
            sb.Append(i3).AppendLine("var span = input.Span;");
        }

        sb.Append(i3).AppendLine("var written = 0;");
        if (useTape)
        {
            sb.Append(i3).Append("written = ReadRowsUtf8Tape(").Append(memArg).Append(", ").Append(spanArg)
                .AppendLine(", ref pos, delimiter, nullableMask, strict, destination, stringCache, out var blockEnded);");
            sb.Append(i3).AppendLine("if (blockEnded || written >= destination.Length) return written;");
        }

        sb.Append(i3).Append("var reader = global::Axon.AxonUtf8RowReader.CreateBlockReader(")
            .Append(memArg).Append(", ").Append(spanArg).AppendLine(", pos, delimiter, scratch, stringCache);");
        sb.Append(i3).AppendLine("try");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    while (written < destination.Length && reader.TryStartNextBlockRow(isLegacy: false))");
        sb.Append(i3).AppendLine("    {");
        sb.Append(i3).Append("        destination[written++] = ReadRowFastUtf8(ref reader, nullableMask").Append(nullBaseArg).AppendLine(", strict);");
        sb.Append(i3).AppendLine("    }");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).AppendLine("finally");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    scratch = reader.ScratchBuffer;");
        sb.Append(i3).AppendLine("    pos = reader.Position;");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).AppendLine("return written;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitReadRowsUtf8TapeHelper(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        var cols = model.Properties.Length;
        var hasUtf8 = HasUtf8StringProperty(model);
        var colsStr = cols.ToString(CultureInfo.InvariantCulture);

        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]")
            .Append(i2).AppendLine("private static int ReadRowsUtf8Tape(")
            .Append(i3).AppendLine("global::System.ReadOnlyMemory<byte> memory,")
            .Append(i3).AppendLine("global::System.ReadOnlySpan<byte> input,")
            .Append(i3).AppendLine("ref int pos,")
            .Append(i3).AppendLine("byte delimiter,")
            .Append(i3).AppendLine("ulong nullableMask,")
            .Append(i3).AppendLine("bool strict,")
            .Append(i3).Append("global::System.Span<").Append(model.Fqn).AppendLine("> dst,")
            .Append(i3).AppendLine("global::Axon.AxonStringCache? stringCache,")
            .Append(i3).AppendLine("out bool blockEnded)")
            .Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("blockEnded = false;");
        sb.Append(i3).AppendLine("var dstLen = dst.Length;");
        sb.Append(i3).AppendLine("var inputLen = input.Length;");
        sb.Append(i3).AppendLine("var p = pos;");
        sb.Append(i3).AppendLine("if (p >= inputLen) { blockEnded = true; return 0; }");
        sb.Append(i3).AppendLine("if (dstLen == 0) return 0;");
        sb.Append(i3).Append("const int cols = ").Append(colsStr).AppendLine(";");
        sb.Append(i3).AppendLine("var tapeSize = global::System.Math.Min(global::System.Math.Max((dstLen * cols) + 64, 2048), 32768);");
        sb.Append(i3).AppendLine("var tape = global::System.Buffers.ArrayPool<uint>.Shared.Rent(tapeSize);");
        sb.Append(i3).AppendLine("try");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    return ReadRowsUtf8TapeCore(memory, input, ref p, delimiter, nullableMask, strict, dst, tape, stringCache, out blockEnded);");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).AppendLine("finally");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    pos = p;");
        sb.Append(i3).AppendLine("    global::System.Buffers.ArrayPool<uint>.Shared.Return(tape);");
        sb.Append(i3).AppendLine("}");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();

        EmitReadRowsUtf8TapeCore(sb, model, i2, i3, cols, hasUtf8);
    }

    private static void EmitReadRowsUtf8TapeCore(StringBuilder sb, TypeGenModel model, string i2, string i3, int cols, bool hasUtf8)
    {
        var colsStr = cols.ToString(CultureInfo.InvariantCulture);
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]")
            .Append(i2).AppendLine("private static int ReadRowsUtf8TapeCore(")
            .Append(i3).AppendLine("global::System.ReadOnlyMemory<byte> memory,")
            .Append(i3).AppendLine("global::System.ReadOnlySpan<byte> input,")
            .Append(i3).AppendLine("ref int p,")
            .Append(i3).AppendLine("byte delimiter,")
            .Append(i3).AppendLine("ulong nullableMask,")
            .Append(i3).AppendLine("bool strict,")
            .Append(i3).Append("global::System.Span<").Append(model.Fqn).AppendLine("> dst,")
            .Append(i3).AppendLine("uint[] tape,")
            .Append(i3).AppendLine("global::Axon.AxonStringCache? stringCache,")
            .Append(i3).AppendLine("out bool blockEnded)")
            .Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("blockEnded = false;");
        sb.Append(i3).AppendLine("var dstLen = dst.Length;");
        sb.Append(i3).AppendLine("var inputLen = input.Length;");
        sb.Append(i3).Append("const int cols = ").Append(colsStr).AppendLine(";");
        sb.Append(i3).AppendLine("var written = 0;");
        if (hasUtf8)
        {
            sb.Append(i3).AppendLine("var memOwner = global::Axon.Utf8String.ResolveMemorySource(memory, out var resolvedMemBase);");
            sb.Append(i3).AppendLine("var memBaseStart = resolvedMemBase;");
        }

        sb.Append(i3).AppendLine("ref var inputRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(input);");
        sb.Append(i3).AppendLine("ref var dstRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(dst);");
        sb.Append(i3).AppendLine("ref var tapeRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(tape);");
        EmitTapeBatchLoop(sb, model, i3, cols, hasUtf8);
        sb.Append(i3).AppendLine("return written;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitTapeBatchLoop(StringBuilder sb, TypeGenModel model, string indent, int cols, bool hasUtf8)
    {
        sb.Append(indent).AppendLine("while (written < dstLen)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    if (p >= inputLen || global::Axon.AxonUtf8TapeParser.TryConsumeCompactBlockEnd(ref inputRef, inputLen, ref p)) { blockEnded = true; break; }");
        sb.Append(indent).AppendLine("    var batchBase = p;");
        sb.Append(indent).AppendLine("    var batchSpan = input.Slice(batchBase);");
        sb.Append(indent).AppendLine("    var indexedEnd = global::Axon.AxonSimdKernels.IndexFieldsUtf8Prefix(batchSpan, delimiter, tape, out var markerCount);");
        sb.Append(indent).AppendLine("    if (markerCount < cols) break;");
        sb.Append(indent).AppendLine("    ref var src = ref global::System.Runtime.CompilerServices.Unsafe.Add(ref inputRef, batchBase);");
        sb.Append(indent).AppendLine("    var batchLen = inputLen - batchBase;");
        sb.Append(indent).AppendLine("    var rowStart = 0;");
        sb.Append(indent).AppendLine("    var tIdx = 0;");
        sb.Append(indent).AppendLine("    var fellBack = false;");
        if (hasUtf8)
        {
            sb.Append(indent).AppendLine("    if (memOwner is not null)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        var batchMem = memory.Slice(batchBase);");
            sb.Append(indent).AppendLine("        var batchOwnerBase = unchecked(memBaseStart + batchBase);");
            EmitTapeRowLoop(sb, model, indent + "        ", cols, inlineMemUtf8: true);
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("    else");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        global::System.ReadOnlyMemory<byte> batchMem = default;");
            EmitTapeRowLoop(sb, model, indent + "        ", cols, inlineMemUtf8: false);
            sb.Append(indent).AppendLine("    }");
        }
        else
        {
            EmitTapeRowLoop(sb, model, indent + "    ", cols, inlineMemUtf8: false);
        }

        sb.Append(indent).AppendLine("    p = batchBase + rowStart;");
        sb.Append(indent).AppendLine("    if (fellBack) break;");
        sb.Append(indent).AppendLine("    if (p >= inputLen || global::Axon.AxonUtf8TapeParser.TryConsumeCompactBlockEnd(ref inputRef, inputLen, ref p)) { blockEnded = true; break; }");
        sb.Append(indent).AppendLine("    if (written >= dstLen || rowStart == 0 || indexedEnd >= batchLen || markerCount < tape.Length) break;");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitTapeRowLoop(StringBuilder sb, TypeGenModel model, string indent, int cols, bool inlineMemUtf8)
    {
        var iRow = indent + "    ";
        var directStruct = model.IsValueType && model.HasParameterlessCtor && !model.NeedsObjectInitializer;
        sb.Append(indent).AppendLine("while (written < dstLen && tIdx + cols <= markerCount)");
        sb.Append(indent).AppendLine("{");
        sb.Append(iRow).AppendLine("var firstByte = global::System.Runtime.CompilerServices.Unsafe.Add(ref src, rowStart);");
        sb.Append(iRow).AppendLine("if (firstByte == (byte)'~')");
        sb.Append(iRow).AppendLine("{");
        sb.Append(iRow).AppendLine("    if (global::Axon.AxonUtf8TapeParser.TryConsumeCompactBlockEnd(ref src, batchLen, ref rowStart)) { p = batchBase + rowStart; blockEnded = true; return written; }");
        sb.Append(iRow).AppendLine("    fellBack = true; break;");
        sb.Append(iRow).AppendLine("}");
        sb.Append(iRow).AppendLine("if (firstByte <= (byte)' ') { fellBack = true; break; }");

        EmitTapeMarkerCheck(sb, iRow, cols);
        if (directStruct)
        {
            EmitTapeDirectStructReads(sb, model, iRow, cols, inlineMemUtf8);
        }
        else
        {
            EmitTapeFieldReads(sb, model, iRow, cols, inlineMemUtf8);
            EmitTapeStoreInstance(sb, model, iRow);
        }

        sb.Append(iRow).AppendLine("rowStart = nlOff + 1;");
        sb.Append(iRow).AppendLine("tIdx += cols;");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitTapeMarkerCheck(StringBuilder sb, string iRow, int cols)
    {
        for (var c = 0; c < cols - 1; c++)
        {
            var cStr = c.ToString(CultureInfo.InvariantCulture);
            sb.Append(iRow).Append("var d").Append(cStr)
                .Append(" = global::System.Runtime.CompilerServices.Unsafe.Add(ref tapeRef, tIdx");
            if (c > 0)
            {
                sb.Append(" + ").Append(cStr);
            }

            sb.AppendLine(");");
        }

        sb.Append(iRow).Append("var nl = global::System.Runtime.CompilerServices.Unsafe.Add(ref tapeRef, tIdx");
        if (cols > 1)
        {
            sb.Append(" + ").Append((cols - 1).ToString(CultureInfo.InvariantCulture));
        }

        sb.AppendLine(");");
        if (cols == 1)
        {
            sb.Append(iRow).AppendLine("if ((nl & global::Axon.AxonSimdKernels.LineFeedTag) == 0u) { fellBack = true; break; }");
        }
        else
        {
            sb.Append(iRow).Append("if ((((");
            for (var c = 0; c < cols - 1; c++)
            {
                if (c > 0)
                {
                    sb.Append(" | ");
                }

                sb.Append('d').Append(c.ToString(CultureInfo.InvariantCulture));
            }

            sb.AppendLine(") | ~nl) & global::Axon.AxonSimdKernels.LineFeedTag) != 0u) { fellBack = true; break; }");
        }

        sb.Append(iRow).AppendLine("var nlOff = (int)(nl & global::Axon.AxonSimdKernels.OffsetMask);");
    }

#pragma warning disable S3776 // Source generator emits direct SIMD tape-to-struct assignments.
    private static void EmitTapeDirectStructReads(StringBuilder sb, TypeGenModel model, string iRow, int cols, bool inlineMemUtf8)
#pragma warning restore S3776
    {
        sb.Append(iRow).AppendLine("ref var slot = ref global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, written);");
        var allSettable = true;
        for (var c = 0; c < cols; c++)
        {
            if (!model.Properties[c].CanSetPublic)
            {
                allSettable = false;
                break;
            }
        }

        if (!allSettable)
        {
            sb.Append(iRow).AppendLine("slot = default;");
        }

        for (var c = 0; c < cols; c++)
        {
            var prop = model.Properties[c];
            if (!prop.CanSetPublic)
            {
                continue;
            }

            var startExpr = c == 0 ? "rowStart" : $"(int)d{(c - 1).ToString(CultureInfo.InvariantCulture)} + 1";
            var endExpr = c == cols - 1 ? "nlOff" : $"(int)d{c.ToString(CultureInfo.InvariantCulture)}";
            var lenExpr = c == 0 ? $"{endExpr} - rowStart" : $"{endExpr} - (int)d{(c - 1).ToString(CultureInfo.InvariantCulture)} - 1";
            if (inlineMemUtf8 && prop.Kind == ScalarKind.Utf8String)
            {
                var lVar = $"l{c.ToString(CultureInfo.InvariantCulture)}";
                var sVar = $"s{c.ToString(CultureInfo.InvariantCulture)}";
                sb.Append(iRow).Append("var ").Append(sVar).Append(" = ").Append(startExpr)
                    .Append("; var ").Append(lVar).Append(" = ").Append(lenExpr).AppendLine(";");
                sb.Append(iRow).Append("if (").Append(lVar).Append(" == 1 && global::System.Runtime.CompilerServices.Unsafe.Add(ref src, ")
                    .Append(sVar).AppendLine(") == (byte)'_') { fellBack = true; break; }");
                sb.Append(iRow).Append("slot.").Append(prop.ClrName)
                    .Append(" = global::Axon.Utf8String.CreateFromResolvedSourceUnchecked(memOwner, unchecked(batchOwnerBase + ").Append(sVar).Append("), ").Append(lVar).AppendLine(");");
                continue;
            }

            var nullableExpr = $"((nullableMask & (1UL << {c.ToString(CultureInfo.InvariantCulture)})) != 0)";
            var vName = $"p{c.ToString(CultureInfo.InvariantCulture)}";
            var callExpr = BuildTapeReadCall(prop.Kind, startExpr, lenExpr, nullableExpr, vName);
            sb.Append(iRow).Append("if (!").Append(callExpr).AppendLine(") { fellBack = true; break; }");
            var bang = prop.Kind == ScalarKind.String ? "!" : string.Empty;
            sb.Append(iRow).Append("slot.").Append(prop.ClrName).Append(" = ").Append(vName).Append(bang).AppendLine(";");
        }

        sb.Append(iRow).AppendLine("written++;");
    }

    private static void EmitTapeFieldReads(StringBuilder sb, TypeGenModel model, string iRow, int cols, bool inlineMemUtf8)
    {
        var skipReadOnly = model.HasParameterlessCtor && !model.NeedsObjectInitializer;
        for (var c = 0; c < cols; c++)
        {
            var prop = model.Properties[c];
            if (skipReadOnly && !prop.CanSetPublic)
            {
                continue;
            }

            var startExpr = c == 0 ? "rowStart" : $"(int)d{(c - 1).ToString(CultureInfo.InvariantCulture)} + 1";
            var endExpr = c == cols - 1 ? "nlOff" : $"(int)d{c.ToString(CultureInfo.InvariantCulture)}";
            var lenExpr = c == 0 ? $"{endExpr} - rowStart" : $"{endExpr} - (int)d{(c - 1).ToString(CultureInfo.InvariantCulture)} - 1";
            var vName = $"p{c.ToString(CultureInfo.InvariantCulture)}";
            if (inlineMemUtf8 && prop.Kind == ScalarKind.Utf8String)
            {
                var lVar = $"l{c.ToString(CultureInfo.InvariantCulture)}";
                var sVar = $"s{c.ToString(CultureInfo.InvariantCulture)}";
                sb.Append(iRow).Append("var ").Append(sVar).Append(" = ").Append(startExpr)
                    .Append("; var ").Append(lVar).Append(" = ").Append(lenExpr).AppendLine(";");
                sb.Append(iRow).Append("if (").Append(lVar).Append(" == 1 && global::System.Runtime.CompilerServices.Unsafe.Add(ref src, ")
                    .Append(sVar).AppendLine(") == (byte)'_') { fellBack = true; break; }");
                sb.Append(iRow).Append("var ").Append(vName)
                    .Append(" = global::Axon.Utf8String.CreateFromResolvedSourceUnchecked(memOwner, unchecked(batchOwnerBase + ").Append(sVar).Append("), ").Append(lVar).AppendLine(");");
                continue;
            }

            var nullableExpr = $"((nullableMask & (1UL << {c.ToString(CultureInfo.InvariantCulture)})) != 0)";
            var callExpr = BuildTapeReadCall(prop.Kind, startExpr, lenExpr, nullableExpr, vName);
            sb.Append(iRow).Append("if (!").Append(callExpr).AppendLine(") { fellBack = true; break; }");
        }
    }

    private static string BuildTapeReadCall(ScalarKind kind, string start, string len, string nullableExpr, string outVar) => kind switch
    {
        ScalarKind.String => $"global::Axon.AxonUtf8TapeParser.TryReadString(ref src, {start}, {len}, {nullableExpr}, strict, stringCache, out var {outVar})",
        ScalarKind.Utf8String => $"global::Axon.AxonUtf8TapeParser.TryReadUtf8String(batchMem, ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableUtf8String => $"global::Axon.AxonUtf8TapeParser.TryReadNullableUtf8String(batchMem, ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Int32 => $"global::Axon.AxonUtf8TapeParser.TryReadInt32(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableInt32 => $"global::Axon.AxonUtf8TapeParser.TryReadNullableInt32(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Int64 => $"global::Axon.AxonUtf8TapeParser.TryReadInt64(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableInt64 => $"global::Axon.AxonUtf8TapeParser.TryReadNullableInt64(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Int16 => $"global::Axon.AxonUtf8TapeParser.TryReadInt16(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.Byte => $"global::Axon.AxonUtf8TapeParser.TryReadByte(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.SByte => $"global::Axon.AxonUtf8TapeParser.TryReadSByte(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.UInt16 => $"global::Axon.AxonUtf8TapeParser.TryReadUInt16(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.UInt32 => $"global::Axon.AxonUtf8TapeParser.TryReadUInt32(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.UInt64 => $"global::Axon.AxonUtf8TapeParser.TryReadUInt64(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.Decimal => $"global::Axon.AxonUtf8TapeParser.TryReadDecimal(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableDecimal => $"global::Axon.AxonUtf8TapeParser.TryReadNullableDecimal(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Double => $"global::Axon.AxonUtf8TapeParser.TryReadDouble(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableDouble => $"global::Axon.AxonUtf8TapeParser.TryReadNullableDouble(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Float => $"global::Axon.AxonUtf8TapeParser.TryReadFloat(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableFloat => $"global::Axon.AxonUtf8TapeParser.TryReadNullableFloat(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Bool => $"global::Axon.AxonUtf8TapeParser.TryReadBool(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableBool => $"global::Axon.AxonUtf8TapeParser.TryReadNullableBool(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.DateTime => $"global::Axon.AxonUtf8TapeParser.TryReadDateTime(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableDateTime => $"global::Axon.AxonUtf8TapeParser.TryReadNullableDateTime(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        ScalarKind.Guid => $"global::Axon.AxonUtf8TapeParser.TryReadGuid(ref src, {start}, {len}, out var {outVar})",
        ScalarKind.NullableGuid => $"global::Axon.AxonUtf8TapeParser.TryReadNullableGuid(ref src, {start}, {len}, {nullableExpr}, strict, out var {outVar})",
        _ => "false",
    };

    private static void EmitTapeStoreInstance(StringBuilder sb, TypeGenModel model, string iRow)
    {
        if (model.IsValueType && model.HasParameterlessCtor && !model.NeedsObjectInitializer)
        {
            sb.Append(iRow).AppendLine("ref var slot = ref global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, written);");
            sb.Append(iRow).AppendLine("slot = default;");
            for (var c = 0; c < model.Properties.Length; c++)
            {
                var prop = model.Properties[c];
                if (!prop.CanSetPublic)
                {
                    continue;
                }

                var bang = prop.Kind == ScalarKind.String ? "!" : string.Empty;
                sb.Append(iRow).Append("slot.").Append(prop.ClrName).Append(" = p")
                    .Append(c.ToString(CultureInfo.InvariantCulture)).Append(bang).AppendLine(";");
            }

            sb.Append(iRow).AppendLine("written++;");
            return;
        }

        CodeEmitter.EmitInstanceConstruction(
            sb,
            model,
            iRow,
            usePresenceFlags: false,
            prefix: "global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, written++) = ");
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
        sb.Append(i3).AppendLine("var reader = global::Axon.AxonUtf8RowReader.CreateBlockReader(default, input, pos, delimiter, scratch, stringCache);");
        sb.Append(i3).AppendLine("if (columnMap is null)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var nullableMask = ComputeNullableMask(schema);");
        EmitBulkBlockFastLoop(sb, i3 + "    ", fastExtraArgs);
        EmitSimpleBlockFastLoop(sb, i3 + "    ", fastExtraArgs);
        sb.Append(i3).AppendLine("}");
        EmitSimpleBlockMappedLoop(sb, i3, needsBaseDate);
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitReadRowsUtf8MemoryOverride(StringBuilder sb, TypeGenModel model, string i2, string i3, bool needsBaseDate, string fastExtraArgs)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).AppendLine("public override int ReadRowsUtf8(");
        sb.Append(i3).AppendLine("global::System.ReadOnlyMemory<byte> input,");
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
        sb.Append(i3).AppendLine("var span = input.Span;");
        sb.Append(i3).AppendLine("var delimiter = (byte)schema.Delimiter;");
        sb.Append(i3).AppendLine("var fields = schema.Fields;");
        if (needsBaseDate)
        {
            sb.Append(i3).AppendLine("var baseDate = schema.BaseDate;");
        }

        sb.Append(i3).AppendLine("var blockRows = 0;");
        sb.Append(i3).AppendLine("var reader = global::Axon.AxonUtf8RowReader.CreateBlockReader(input, span, pos, delimiter, scratch, stringCache);");
        sb.Append(i3).AppendLine("if (columnMap is null)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var nullableMask = ComputeNullableMask(schema);");
        EmitBulkBlockFastLoop(sb, i3 + "    ", fastExtraArgs);
        EmitSimpleBlockFastLoop(sb, i3 + "    ", fastExtraArgs);
        sb.Append(i3).AppendLine("}");
        EmitSimpleBlockMappedLoop(sb, i3, needsBaseDate);
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitBulkBlockFastLoop(StringBuilder sb, string indent, string fastExtraArgs)
    {
        sb.Append(indent).AppendLine("if (!firstOnly && schema.ExpectedRowCount is > 0 and <= 1_000_000)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var startCount = result.Count;");
        sb.Append(indent).AppendLine("    var expected = schema.ExpectedRowCount;");
        sb.Append(indent).AppendLine("    global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, startCount + expected);");
        sb.Append(indent).AppendLine("    var dstSpan = global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result).Slice(startCount, expected);");
        sb.Append(indent).AppendLine("    try");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        while (reader.TryStartNextBlockRow(isLegacy))");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).Append("            var item = ReadRowFastUtf8(ref reader, nullableMask").Append(fastExtraArgs).AppendLine(", strict);");
        sb.Append(indent).AppendLine("            if ((uint)blockRows < (uint)expected) dstSpan[blockRows] = item; else result.Add(item);");
        sb.Append(indent).AppendLine("            blockRows++;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("    finally");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("        pos = reader.Position;");
        sb.Append(indent).AppendLine("        if (blockRows < expected) global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, startCount + blockRows);");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("    return blockRows;");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitSimpleBlockFastLoop(StringBuilder sb, string indent, string fastExtraArgs)
    {
        sb.Append(indent).AppendLine("try");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    while (reader.TryStartNextBlockRow(isLegacy))");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        var item = ReadRowFastUtf8(ref reader, nullableMask").Append(fastExtraArgs).AppendLine(", strict);");
        sb.Append(indent).AppendLine("        result.Add(item);");
        sb.Append(indent).AppendLine("        blockRows++;");
        sb.Append(indent).AppendLine("        if (firstOnly) { reader.SkipToEndOfRow(); break; }");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("finally");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("    pos = reader.Position;");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("return blockRows;");
    }

    private static void EmitSimpleBlockMappedLoop(StringBuilder sb, string indent, bool needsBaseDate)
    {
        sb.Append(indent).AppendLine("try");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    while (reader.TryStartNextBlockRow(isLegacy))");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        var item = ReadRowMappedUtf8(ref reader, columnMap, fields")
            .Append(needsBaseDate ? ", baseDate" : string.Empty).AppendLine(", strict);");
        sb.Append(indent).AppendLine("        result.Add(item);");
        sb.Append(indent).AppendLine("        blockRows++;");
        sb.Append(indent).AppendLine("        if (firstOnly) { reader.SkipToEndOfRow(); break; }");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("finally");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    scratch = reader.ScratchBuffer;");
        sb.Append(indent).AppendLine("    pos = reader.Position;");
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
