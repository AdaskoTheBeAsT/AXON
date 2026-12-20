using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Axon.SourceGenerators;

#pragma warning disable S1192 // Code-generation templates intentionally repeat C# syntax fragments.
internal static class BinaryV3CodeEmitter
{
    public static void EmitBinaryV3Members(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        if (!CanEmitBinaryV3(model))
        {
            return;
        }

        sb.AppendLine();
        sb.Append(i2).AppendLine("public override bool SupportsBinaryV3Columnar => true;");
        sb.AppendLine();

        EmitBinaryV3StaticBlobs(sb, model, i2);
        EmitWriteBinaryV3Columnar(sb, model, i2, i3);
        if (!model.IsValueType)
        {
            EmitWriteBinaryV3WithRowNulls(sb, model, i2, i3);
        }

        EmitTryReadBinaryV3Columnar(sb, model, i2, i3);
        EmitTryReadBinaryV3ColumnarToSpan(sb, model, i2, i3);
        if (!HasAnyDateTime(model))
        {
            EmitReadBinaryV3CanonicalNoNulls(sb, model, i2, i3);
        }

        EmitReadBinaryV3General(sb, model, i2, i3);
        EmitColumnMatcherHelpers(sb, model, i2, i3);
    }

    internal static bool CanEmitBinaryV3(TypeGenModel model)
    {
        if (!model.HasParameterlessCtor || model.NeedsObjectInitializer || model.HasNestedProperties || model.Properties.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < model.Properties.Length; i++)
        {
            var kind = model.Properties[i].Kind;
            if (kind is ScalarKind.Bytes or ScalarKind.Unsupported)
            {
                return false;
            }
        }

        return true;
    }

    private static void EmitBinaryV3StaticBlobs(StringBuilder sb, TypeGenModel model, string i2)
    {
        var hasDateTime = HasAnyDateTime(model);
        if (!hasDateTime)
        {
            var canonicalBytes = BuildCanonicalBodyHeaderBytes(model);
            sb.Append(i2).Append("private static global::System.ReadOnlySpan<byte> BinaryV3CanonicalBodyHeader => new byte[] { ");
            AppendByteList(sb, canonicalBytes);
            sb.AppendLine(" };");

            var columnsBytes = BuildCanonicalColumnsHeaderBytes(model);
            sb.Append(i2).Append("private static global::System.ReadOnlySpan<byte> BinaryV3CanonicalColumnsHeader => new byte[] { ");
            AppendByteList(sb, columnsBytes);
            sb.AppendLine(" };");
        }

        var typeCountBytes = BuildTypeAndCountPrefixBytes(model);
        sb.Append(i2).Append("private static global::System.ReadOnlySpan<byte> BinaryV3TypeAndCountPrefix => new byte[] { ");
        AppendByteList(sb, typeCountBytes);
        sb.AppendLine(" };");

        for (var i = 0; i < model.Properties.Length; i++)
        {
            var colPrefix = BuildColumnPrefixBytes(model.Properties[i]);
            sb.Append(i2).Append("private static global::System.ReadOnlySpan<byte> BinaryV3ColPrefix_")
                .Append(i.ToString(CultureInfo.InvariantCulture))
                .Append(" => new byte[] { ");
            AppendByteList(sb, colPrefix);
            sb.AppendLine(" };");
        }

        sb.AppendLine();
    }

    private static void EmitWriteBinaryV3Columnar(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("public override bool WriteBinaryV3Columnar(global::Axon.AxonUtf8Buffer buffer, global::System.ReadOnlySpan<")
            .Append(model.Fqn).AppendLine("> items)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("var itemCount = items.Length;");
        sb.Append(i3).AppendLine("ref var itemsRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(items);");

        if (!model.IsValueType)
        {
            sb.Append(i3).AppendLine("for (var r = 0; r < itemCount; r++)");
            sb.Append(i3).AppendLine("{");
            sb.Append(i3).AppendLine("    if (global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r) is null)");
            sb.Append(i3).AppendLine("    {");
            sb.Append(i3).AppendLine("        WriteBinaryV3WithRowNulls(buffer, items);");
            sb.Append(i3).AppendLine("        return true;");
            sb.Append(i3).AppendLine("    }");
            sb.Append(i3).AppendLine("}");
        }

        EmitDynamicFlagInspection(sb, model, i3, withRowNulls: false);
        sb.Append(i3).AppendLine("ref var buf = ref buffer.GetBufferReference(out var pos, out var cap);");
        EmitWriteHeaderNoRowNulls(sb, model, i3);
        sb.Append(i3).AppendLine("buf = ref global::Axon.AxonBinaryV3Fast.WriteVarUInt32(buffer, ref buf, ref pos, ref cap, (uint)itemCount);");

        for (var i = 0; i < model.Properties.Length; i++)
        {
            EmitWriteColumnNoRowNulls(sb, model.Properties[i], i, i3);
        }

        sb.Append(i3).AppendLine("buffer.SetPosition(pos);");
        sb.Append(i3).AppendLine("return false;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitWriteBinaryV3WithRowNulls(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        var i4 = i3 + "    ";
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]");
        sb.Append(i2).Append("private static void WriteBinaryV3WithRowNulls(global::Axon.AxonUtf8Buffer buffer, global::System.ReadOnlySpan<")
            .Append(model.Fqn).AppendLine("> items)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("var rowMaskLen = global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(items.Length);");
        sb.Append(i3).AppendLine("byte[]? rentedMask = rowMaskLen > 512 ? global::System.Buffers.ArrayPool<byte>.Shared.Rent(rowMaskLen) : null;");
        sb.Append(i3).AppendLine("global::System.Span<byte> rowMask = rentedMask is not null ? rentedMask.AsSpan(0, rowMaskLen) : stackalloc byte[rowMaskLen];");
        sb.Append(i3).AppendLine("try");
        sb.Append(i3).AppendLine("{");
        sb.Append(i4).AppendLine("rowMask.Clear();");
        sb.Append(i4).AppendLine("var liveCount = 0;");
        sb.Append(i4).AppendLine("for (var r = 0; r < items.Length; r++)");
        sb.Append(i4).AppendLine("{");
        sb.Append(i4).AppendLine("    if (items[r] is null) global::Axon.AxonBinaryV3Fast.SetBit(rowMask, r); else liveCount++;");
        sb.Append(i4).AppendLine("}");

        EmitDynamicFlagInspection(sb, model, i4, withRowNulls: true);
        sb.Append(i4).AppendLine("ref var buf = ref buffer.GetBufferReference(out var pos, out var cap);");
        EmitWriteDynamicHeader(sb, model, i4);
        sb.Append(i4).AppendLine("buf = ref global::Axon.AxonBinaryV3Fast.WriteVarUInt32(buffer, ref buf, ref pos, ref cap, (uint)items.Length);");
        sb.Append(i4).AppendLine("buf = ref global::Axon.AxonBinaryV3Fast.WriteRawBytes(buffer, ref buf, ref pos, ref cap, rowMask);");

        for (var i = 0; i < model.Properties.Length; i++)
        {
            EmitWriteColumnWithRowNulls(sb, model.Properties[i], i, i4);
        }

        sb.Append(i4).AppendLine("buffer.SetPosition(pos);");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).AppendLine("finally");
        sb.Append(i3).AppendLine("{");
        sb.Append(i4).AppendLine("if (rentedMask is not null) global::System.Buffers.ArrayPool<byte>.Shared.Return(rentedMask);");
        sb.Append(i3).AppendLine("}");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitDynamicFlagInspection(StringBuilder sb, TypeGenModel model, string indent, bool withRowNulls)
    {
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var prop = model.Properties[i];
            if (!NeedsDynamicFlags(prop.Kind))
            {
                continue;
            }

            var idx = i.ToString(CultureInfo.InvariantCulture);
            if (prop.Kind is ScalarKind.DateTime or ScalarKind.NullableDateTime)
            {
                EmitDateTimeFlagInspection(sb, prop, idx, indent, withRowNulls);
                continue;
            }

            var baseFlag = IsDeltaIntKind(prop.Kind) ? "global::Axon.AxonBinaryV3Fast.ColFlagDeltaEncoded" : "(byte)0";
            var nullCheck = prop.Kind is ScalarKind.String or ScalarKind.Uri
                ? $"items[r].{prop.ClrName} is null"
                : $"!items[r].{prop.ClrName}.HasValue";
            sb.Append(indent).Append("byte cf").Append(idx).Append(" = ").Append(baseFlag).AppendLine(";");
            sb.Append(indent).AppendLine("for (var r = 0; r < items.Length; r++)");
            sb.Append(indent).AppendLine("{");
            if (withRowNulls)
            {
                sb.Append(indent).AppendLine("    if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
            }

            sb.Append(indent).Append("    if (").Append(nullCheck).Append(") { cf").Append(idx)
                .AppendLine(" |= global::Axon.AxonBinaryV3Fast.ColFlagHasNulls; break; }");
            sb.Append(indent).AppendLine("}");
        }
    }

    private static void EmitDateTimeFlagInspection(StringBuilder sb, PropertyGenModel prop, string idx, string indent, bool withRowNulls)
    {
        var isNullable = prop.Kind == ScalarKind.NullableDateTime;
        sb.Append(indent).Append("byte cf").Append(idx).AppendLine(";");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var hasAny = false;");
        if (isNullable)
        {
            sb.Append(indent).AppendLine("    var hasNulls = false;");
        }

        sb.Append(indent).AppendLine("    var uniformKind = true;");
        sb.Append(indent).AppendLine("    var wholeSeconds = true;");
        sb.Append(indent).AppendLine("    var firstKind = global::System.DateTimeKind.Unspecified;");
        sb.Append(indent).AppendLine("    for (var r = 0; r < items.Length; r++)");
        sb.Append(indent).AppendLine("    {");
        if (withRowNulls)
        {
            sb.Append(indent).AppendLine("        if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
        }

        if (isNullable)
        {
            sb.Append(indent).Append("        if (items[r].").Append(prop.ClrName).AppendLine(" is not { } dt) { hasNulls = true; continue; }");
        }
        else
        {
            sb.Append(indent).Append("        var dt = items[r].").Append(prop.ClrName).AppendLine(";");
        }

        sb.Append(indent).AppendLine("        if (!hasAny) { firstKind = dt.Kind; hasAny = true; }");
        sb.Append(indent).AppendLine("        else if (dt.Kind != firstKind) uniformKind = false;");
        sb.Append(indent).AppendLine("        if ((dt.Ticks % global::System.TimeSpan.TicksPerSecond) != 0) wholeSeconds = false;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).Append("    cf").Append(idx).Append(" = global::Axon.AxonBinaryV3Fast.InspectDateTimeFlags(hasAny, uniformKind, firstKind, wholeSeconds, ")
            .Append(isNullable ? "hasNulls" : "false").AppendLine(");");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteHeaderNoRowNulls(StringBuilder sb, TypeGenModel model, string indent)
    {
        if (HasAnyDateTime(model))
        {
            EmitWriteDynamicHeader(sb, model, indent);
            return;
        }

        var dynamicNullable = new List<int>();
        for (var i = 0; i < model.Properties.Length; i++)
        {
            if (NeedsDynamicFlags(model.Properties[i].Kind))
            {
                dynamicNullable.Add(i);
            }
        }

        if (dynamicNullable.Count == 0)
        {
            sb.Append(indent).AppendLine("buf = ref global::Axon.AxonBinaryV3Fast.WriteRawBytes(buffer, ref buf, ref pos, ref cap, BinaryV3CanonicalBodyHeader);");
            return;
        }

        sb.Append(indent).Append("if ((");
        for (var j = 0; j < dynamicNullable.Count; j++)
        {
            if (j > 0)
            {
                sb.Append(" | ");
            }

            var idx = dynamicNullable[j].ToString(CultureInfo.InvariantCulture);
            sb.Append("(cf").Append(idx).Append(" & global::Axon.AxonBinaryV3Fast.ColFlagHasNulls)");
        }

        sb.AppendLine(") == 0)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    buf = ref global::Axon.AxonBinaryV3Fast.WriteRawBytes(buffer, ref buf, ref pos, ref cap, BinaryV3CanonicalBodyHeader);");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("else");
        sb.Append(indent).AppendLine("{");
        EmitWriteDynamicHeader(sb, model, indent + "    ");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteDynamicHeader(StringBuilder sb, TypeGenModel model, string indent)
    {
        sb.Append(indent).AppendLine("buf = ref global::Axon.AxonBinaryV3Fast.WriteRawBytes(buffer, ref buf, ref pos, ref cap, BinaryV3TypeAndCountPrefix);");
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            var prop = model.Properties[i];
            sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteRawBytes(buffer, ref buf, ref pos, ref cap, BinaryV3ColPrefix_")
                .Append(idx).AppendLine(");");
            var flagExpr = NeedsDynamicFlags(prop.Kind)
                ? $"cf{idx}"
                : $"0x{GetCanonicalNoNullFlags(prop.Kind).ToString("X2", CultureInfo.InvariantCulture)}";
            sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteByte(buffer, ref buf, ref pos, ref cap, ").Append(flagExpr).AppendLine(");");
        }
    }

    private static void EmitWriteColumnNoRowNulls(StringBuilder sb, PropertyGenModel prop, int index, string indent)
    {
        var idx = index.ToString(CultureInfo.InvariantCulture);
        switch (prop.Kind)
        {
            case ScalarKind.Int32:
                EmitWriteInt32DeltaFast(sb, prop.ClrName, indent);
                return;
            case ScalarKind.Bool:
                EmitWriteBoolSimdFast(sb, prop.ClrName, indent);
                return;
            case ScalarKind.Utf8String:
                sb.Append(indent).AppendLine("for (var r = 0; r < itemCount; r++)");
                sb.Append(indent).Append("    buf = ref global::Axon.AxonBinaryV3Fast.WriteUtf8Bytes(buffer, ref buf, ref pos, ref cap, global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r).")
                    .Append(prop.ClrName).AppendLine(".Span);");
                return;
            case ScalarKind.Int64:
                EmitWriteInt64DeltaFast(sb, prop.ClrName, indent);
                return;
            case ScalarKind.DateTime:
                EmitWriteDateTimeDeltaFast(sb, prop.ClrName, idx, indent);
                return;
            case ScalarKind.Enum:
                sb.Append(indent).AppendLine("for (var r = 0; r < itemCount; r++)");
                sb.Append(indent).Append("    buf = ref global::Axon.AxonBinaryV3Fast.WriteUtf8String(buffer, ref buf, ref pos, ref cap, global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r).")
                    .Append(prop.ClrName).AppendLine(".ToString());");
                return;
            default:
                break;
        }

        if (TryEmitWriteFixedNonNullColumn(sb, prop, indent))
        {
            return;
        }

        EmitWriteNullableColumnNoRowNulls(sb, prop, idx, indent);
    }

    private static void EmitWriteInt64DeltaFast(StringBuilder sb, string clrName, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    for (var r = 0; r < itemCount; r++)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).Append("        var cur = global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r).").Append(clrName).AppendLine(";");
        sb.Append(indent).AppendLine("        buf = ref global::Axon.AxonBinaryV3Fast.WriteZigZagInt64(buffer, ref buf, ref pos, ref cap, unchecked(cur - prev));");
        sb.Append(indent).AppendLine("        prev = cur;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteDateTimeDeltaFast(StringBuilder sb, string clrName, string idx, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    for (var r = 0; r < itemCount; r++)");
        sb.Append(indent).Append("        buf = ref global::Axon.AxonBinaryV3Fast.WriteDateTimeDelta(buffer, ref buf, ref pos, ref cap, global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r).")
            .Append(clrName).Append(", cf").Append(idx).AppendLine(", ref prev);");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteInt32DeltaFast(StringBuilder sb, string clrName, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    global::System.Span<int> chunk = stackalloc int[257];");
        sb.Append(indent).AppendLine("    ref var chunkRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(chunk);");
        sb.Append(indent).AppendLine("    var r = 0;");
        sb.Append(indent).AppendLine("    while (r < itemCount)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        var n = global::System.Math.Min(257, itemCount - r);");
        sb.Append(indent).AppendLine("        for (var k = 0; k < n; k++) global::System.Runtime.CompilerServices.Unsafe.Add(ref chunkRef, k) = global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r + k)." + clrName + ";");
        sb.Append(indent).AppendLine("        buf = ref global::Axon.AxonBinaryV3Fast.WriteDeltaInt32Chunk(buffer, ref buf, ref pos, ref cap, chunk.Slice(0, n), ref prev);");
        sb.Append(indent).AppendLine("        r += n;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteBoolSimdFast(StringBuilder sb, string clrName, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var packedLen = global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(itemCount);");
        sb.Append(indent).AppendLine("    buf = ref global::Axon.AxonBinaryV3Fast.EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, packedLen);");
        sb.Append(indent).AppendLine("    global::System.Span<byte> bChunk = stackalloc byte[256];");
        sb.Append(indent).AppendLine("    ref var bChunkRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(bChunk);");
        sb.Append(indent).AppendLine("    var r = 0;");
        sb.Append(indent).AppendLine("    while (r < itemCount)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        var n = global::System.Math.Min(256, itemCount - r);");
        sb.Append(indent).AppendLine("        for (var k = 0; k < n; k++) global::System.Runtime.CompilerServices.Unsafe.Add(ref bChunkRef, k) = global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r + k)." + clrName + " ? (byte)1 : (byte)0;");
        sb.Append(indent).AppendLine("        pos += global::Axon.AxonSimdKernels.PackBooleans(bChunk.Slice(0, n), global::System.Runtime.InteropServices.MemoryMarshal.CreateSpan(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, pos), (n + 7) >> 3));");
        sb.Append(indent).AppendLine("        r += n;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static bool TryEmitWriteFixedNonNullColumn(StringBuilder sb, PropertyGenModel prop, string indent)
    {
        var width = GetFixedWidthForScalar(prop.Kind);
        if (width <= 0)
        {
            return false;
        }

        var writeStmt = GetFixedWriteUncheckedStmt(prop.Kind, "global::System.Runtime.CompilerServices.Unsafe.Add(ref itemsRef, r)." + prop.ClrName);
        sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, checked(itemCount * ")
            .Append(width.ToString(CultureInfo.InvariantCulture)).AppendLine("));");
        sb.Append(indent).AppendLine("for (var r = 0; r < itemCount; r++)");
        sb.Append(indent).Append("    ").AppendLine(writeStmt);
        return true;
    }

    private static void EmitWriteNullableColumnNoRowNulls(StringBuilder sb, PropertyGenModel prop, string idx, string indent)
    {
        var isRef = prop.Kind is ScalarKind.String or ScalarKind.Uri;
        var nullCheck = isRef ? $"items[r].{prop.ClrName} is null" : $"!items[r].{prop.ClrName}.HasValue";

        sb.Append(indent).AppendLine("{");
        sb.Append(indent).Append("    var hasNulls = (cf").Append(idx).AppendLine(" & global::Axon.AxonBinaryV3Fast.ColFlagHasNulls) != 0;");
        sb.Append(indent).AppendLine("    var presentCount = items.Length;");
        sb.Append(indent).AppendLine("    if (hasNulls)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        buf = ref global::Axon.AxonBinaryV3Fast.ReserveZeroed(buffer, ref buf, ref pos, ref cap, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(items.Length), out var maskStart);");
        sb.Append(indent).AppendLine("        presentCount = 0;");
        sb.Append(indent).AppendLine("        for (var r = 0; r < items.Length; r++)");
        sb.Append(indent).AppendLine("        {");
        sb.Append(indent).Append("            if (").Append(nullCheck).AppendLine(") global::Axon.AxonBinaryV3Fast.SetBitAt(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, maskStart), r); else presentCount++;");
        sb.Append(indent).AppendLine("        }");
        sb.Append(indent).AppendLine("    }");

        if (prop.Kind == ScalarKind.NullableBool)
        {
            sb.Append(indent).AppendLine("    buf = ref global::Axon.AxonBinaryV3Fast.ReserveZeroed(buffer, ref buf, ref pos, ref cap, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(presentCount), out var bitsStart);");
            sb.Append(indent).AppendLine("    var pIdx = 0;");
            sb.Append(indent).AppendLine("    for (var r = 0; r < items.Length; r++)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).Append("        if (items[r].").Append(prop.ClrName).AppendLine(" is { } bv)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (bv) global::Axon.AxonBinaryV3Fast.SetBitAt(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, bitsStart), pIdx);");
            sb.Append(indent).AppendLine("            pIdx++;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("    }");
        }
        else
        {
            EmitWriteNullableValuesLoop(sb, prop, idx, indent + "    ", withRowNulls: false);
        }

        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteColumnWithRowNulls(StringBuilder sb, PropertyGenModel prop, int index, string indent)
    {
        var idx = index.ToString(CultureInfo.InvariantCulture);
        sb.Append(indent).AppendLine("{");
        if (IsNullableColumn(prop.Kind))
        {
            var isRef = prop.Kind is ScalarKind.String or ScalarKind.Uri;
            var nullCheck = isRef ? $"items[r].{prop.ClrName} is null" : $"!items[r].{prop.ClrName}.HasValue";
            sb.Append(indent).Append("    var hasNulls = (cf").Append(idx).AppendLine(" & global::Axon.AxonBinaryV3Fast.ColFlagHasNulls) != 0;");
            sb.Append(indent).AppendLine("    var presentCount = liveCount;");
            sb.Append(indent).AppendLine("    if (hasNulls)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        buf = ref global::Axon.AxonBinaryV3Fast.ReserveZeroed(buffer, ref buf, ref pos, ref cap, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(liveCount), out var maskStart);");
            sb.Append(indent).AppendLine("        presentCount = 0;");
            sb.Append(indent).AppendLine("        var liveIdx = 0;");
            sb.Append(indent).AppendLine("        for (var r = 0; r < items.Length; r++)");
            sb.Append(indent).AppendLine("        {");
            sb.Append(indent).AppendLine("            if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
            sb.Append(indent).Append("            if (").Append(nullCheck).AppendLine(") global::Axon.AxonBinaryV3Fast.SetBitAt(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, maskStart), liveIdx); else presentCount++;");
            sb.Append(indent).AppendLine("            liveIdx++;");
            sb.Append(indent).AppendLine("        }");
            sb.Append(indent).AppendLine("    }");
        }

        if (prop.Kind == ScalarKind.Bool)
        {
            sb.Append(indent).AppendLine("    buf = ref global::Axon.AxonBinaryV3Fast.ReserveZeroed(buffer, ref buf, ref pos, ref cap, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(liveCount), out var bitsStart);");
            sb.Append(indent).AppendLine("    var liveIdx = 0;");
            sb.Append(indent).AppendLine("    for (var r = 0; r < items.Length; r++)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
            sb.Append(indent).Append("        if (items[r].").Append(prop.ClrName).AppendLine(") global::Axon.AxonBinaryV3Fast.SetBitAt(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, bitsStart), liveIdx);");
            sb.Append(indent).AppendLine("        liveIdx++;");
            sb.Append(indent).AppendLine("    }");
        }
        else if (prop.Kind == ScalarKind.NullableBool)
        {
            sb.Append(indent).AppendLine("    buf = ref global::Axon.AxonBinaryV3Fast.ReserveZeroed(buffer, ref buf, ref pos, ref cap, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(presentCount), out var bitsStart);");
            sb.Append(indent).AppendLine("    var pIdx = 0;");
            sb.Append(indent).AppendLine("    for (var r = 0; r < items.Length; r++)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
            sb.Append(indent).Append("        if (items[r].").Append(prop.ClrName).AppendLine(" is { } bv) { if (bv) global::Axon.AxonBinaryV3Fast.SetBitAt(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, bitsStart), pIdx); pIdx++; }");
            sb.Append(indent).AppendLine("    }");
        }
        else if (IsNullableColumn(prop.Kind))
        {
            EmitWriteNullableValuesLoop(sb, prop, idx, indent + "    ", withRowNulls: true);
        }
        else
        {
            EmitWriteNonNullValuesWithRowNullsLoop(sb, prop, idx, indent + "    ");
        }

        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteNullableValuesLoop(StringBuilder sb, PropertyGenModel prop, string idx, string indent, bool withRowNulls)
    {
        var needsPrev = prop.Kind is ScalarKind.NullableInt32 or ScalarKind.NullableInt64 or ScalarKind.NullableDateTime;
        if (needsPrev)
        {
            sb.Append(indent).AppendLine("long prev = 0;");
        }

        sb.Append(indent).AppendLine("for (var r = 0; r < items.Length; r++)");
        sb.Append(indent).AppendLine("{");
        if (withRowNulls)
        {
            sb.Append(indent).AppendLine("    if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
        }

        sb.Append(indent).Append("    if (items[r].").Append(prop.ClrName).AppendLine(" is { } v)");
        sb.Append(indent).AppendLine("    {");
        EmitWriteSingleValueChecked(sb, prop.Kind, "v", idx, indent + "        ");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteNonNullValuesWithRowNullsLoop(StringBuilder sb, PropertyGenModel prop, string idx, string indent)
    {
        var needsPrev = prop.Kind is ScalarKind.Int32 or ScalarKind.Int64 or ScalarKind.DateTime;
        if (needsPrev)
        {
            sb.Append(indent).AppendLine("long prev = 0;");
        }

        sb.Append(indent).AppendLine("for (var r = 0; r < items.Length; r++)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    if (global::Axon.AxonBinaryV3Fast.GetBit(rowMask, r)) continue;");
        sb.Append(indent).Append("    var v = items[r].").Append(prop.ClrName).AppendLine(";");
        EmitWriteSingleValueChecked(sb, prop.Kind, "v", idx, indent + "    ");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitWriteSingleValueChecked(StringBuilder sb, ScalarKind kind, string valExpr, string idx, string indent)
    {
        switch (kind)
        {
            case ScalarKind.String:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteUtf8String(buffer, ref buf, ref pos, ref cap, ").Append(valExpr).AppendLine(");");
                return;
            case ScalarKind.Utf8String:
            case ScalarKind.NullableUtf8String:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteUtf8Bytes(buffer, ref buf, ref pos, ref cap, ").Append(valExpr).AppendLine(".Span);");
                return;
            case ScalarKind.Uri:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteUtf8String(buffer, ref buf, ref pos, ref cap, ").Append(valExpr).AppendLine(".OriginalString);");
                return;
            case ScalarKind.Enum:
            case ScalarKind.NullableEnum:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteUtf8String(buffer, ref buf, ref pos, ref cap, ").Append(valExpr).AppendLine(".ToString());");
                return;
            case ScalarKind.Int32:
            case ScalarKind.NullableInt32:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteZigZagInt64(buffer, ref buf, ref pos, ref cap, (long)").Append(valExpr).AppendLine(" - prev);");
                sb.Append(indent).Append("prev = ").Append(valExpr).AppendLine(";");
                return;
            case ScalarKind.Int64:
            case ScalarKind.NullableInt64:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteZigZagInt64(buffer, ref buf, ref pos, ref cap, unchecked(").Append(valExpr).AppendLine(" - prev));");
                sb.Append(indent).Append("prev = ").Append(valExpr).AppendLine(";");
                return;
            case ScalarKind.DateTime:
            case ScalarKind.NullableDateTime:
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.WriteDateTimeDelta(buffer, ref buf, ref pos, ref cap, ").Append(valExpr).Append(", cf").Append(idx).AppendLine(", ref prev);");
                return;
            default:
                var baseKind = StripNullable(kind);
                var width = GetFixedWidthForScalar(baseKind);
                sb.Append(indent).Append("buf = ref global::Axon.AxonBinaryV3Fast.EnsureWriteCapacity(buffer, ref buf, ref pos, ref cap, ")
                    .Append(width.ToString(CultureInfo.InvariantCulture)).AppendLine(");");
                sb.Append(indent).AppendLine(GetFixedWriteUncheckedStmt(baseKind, valExpr));
                return;
        }
    }

    private static void EmitTryReadBinaryV3Columnar(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("public override bool TryReadBinaryV3Columnar(global::System.ReadOnlyMemory<byte> bodyMemory, global::System.ReadOnlySpan<byte> bodySpan, bool hasRowNulls, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out global::System.Collections.Generic.List<")
            .Append(model.Fqn).AppendLine(">? result)");
        sb.Append(i2).AppendLine("{");

        if (!HasAnyDateTime(model))
        {
            sb.Append(i3).AppendLine("if (!hasRowNulls)");
            sb.Append(i3).AppendLine("{");
            sb.Append(i3).AppendLine("    ref var src = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(bodySpan);");
            sb.Append(i3).AppendLine("    var srcLen = bodySpan.Length;");
            sb.Append(i3).AppendLine("    var pos = 0;");
            sb.Append(i3).AppendLine("    if (bodySpan.StartsWith(BinaryV3CanonicalBodyHeader)) pos = BinaryV3CanonicalBodyHeader.Length;");
            sb.Append(i3).AppendLine("    else");
            sb.Append(i3).AppendLine("    {");
            sb.Append(i3).AppendLine("        global::Axon.AxonBinaryV3Fast.SkipUtf8String(ref src, srcLen, ref pos);");
            sb.Append(i3).AppendLine("        if (!bodySpan.Slice(pos).StartsWith(BinaryV3CanonicalColumnsHeader)) return TryReadBinaryV3GeneralList(bodyMemory, bodySpan, hasRowNulls, out result);");
            sb.Append(i3).AppendLine("        pos += BinaryV3CanonicalColumnsHeader.Length;");
            sb.Append(i3).AppendLine("    }");
            sb.Append(i3).AppendLine("    var rowCount = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32(ref src, srcLen, ref pos));");
            sb.Append(i3).Append("    result = new global::System.Collections.Generic.List<").Append(model.Fqn).AppendLine(">(rowCount);");
            sb.Append(i3).AppendLine("    global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, rowCount);");
            sb.Append(i3).AppendLine("    var dst = global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result);");
            if (HasAnyPublicUtf8String(model))
            {
                sb.Append(i3).AppendLine("    var memOwner = global::Axon.Utf8String.ResolveMemorySource(bodyMemory, out var memBaseStart);");
                sb.Append(i3).AppendLine("    ReadBinaryV3CanonicalNoNulls(memOwner, memBaseStart, bodySpan, ref src, srcLen, pos, dst);");
            }
            else
            {
                sb.Append(i3).AppendLine("    ReadBinaryV3CanonicalNoNulls(bodySpan, ref src, srcLen, pos, dst);");
            }

            sb.Append(i3).AppendLine("    return true;");
            sb.Append(i3).AppendLine("}");
        }

        sb.Append(i3).AppendLine("return TryReadBinaryV3GeneralList(bodyMemory, bodySpan, hasRowNulls, out result);");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitTryReadBinaryV3ColumnarToSpan(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("public override int TryReadBinaryV3ColumnarToSpan(global::System.ReadOnlyMemory<byte> bodyMemory, global::System.ReadOnlySpan<byte> bodySpan, bool hasRowNulls, global::System.Span<")
            .Append(model.Fqn).AppendLine("> destination)");
        sb.Append(i2).AppendLine("{");

        if (!HasAnyDateTime(model))
        {
            sb.Append(i3).AppendLine("if (!hasRowNulls)");
            sb.Append(i3).AppendLine("{");
            sb.Append(i3).AppendLine("    ref var src = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(bodySpan);");
            sb.Append(i3).AppendLine("    var srcLen = bodySpan.Length;");
            sb.Append(i3).AppendLine("    var pos = 0;");
            sb.Append(i3).AppendLine("    if (bodySpan.StartsWith(BinaryV3CanonicalBodyHeader)) pos = BinaryV3CanonicalBodyHeader.Length;");
            sb.Append(i3).AppendLine("    else");
            sb.Append(i3).AppendLine("    {");
            sb.Append(i3).AppendLine("        global::Axon.AxonBinaryV3Fast.SkipUtf8String(ref src, srcLen, ref pos);");
            sb.Append(i3).AppendLine("        if (!bodySpan.Slice(pos).StartsWith(BinaryV3CanonicalColumnsHeader)) return TryReadBinaryV3GeneralSpan(bodyMemory, bodySpan, hasRowNulls, destination);");
            sb.Append(i3).AppendLine("        pos += BinaryV3CanonicalColumnsHeader.Length;");
            sb.Append(i3).AppendLine("    }");
            sb.Append(i3).AppendLine("    var rowCount = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32(ref src, srcLen, ref pos));");
            sb.Append(i3).AppendLine("    if (rowCount > destination.Length) return -1;");
            if (HasAnyPublicUtf8String(model))
            {
                sb.Append(i3).AppendLine("    var memOwner = global::Axon.Utf8String.ResolveMemorySource(bodyMemory, out var memBaseStart);");
                sb.Append(i3).AppendLine("    ReadBinaryV3CanonicalNoNulls(memOwner, memBaseStart, bodySpan, ref src, srcLen, pos, destination.Slice(0, rowCount));");
            }
            else
            {
                sb.Append(i3).AppendLine("    ReadBinaryV3CanonicalNoNulls(bodySpan, ref src, srcLen, pos, destination.Slice(0, rowCount));");
            }

            sb.Append(i3).AppendLine("    return rowCount;");
            sb.Append(i3).AppendLine("}");
        }

        sb.Append(i3).AppendLine("return TryReadBinaryV3GeneralSpan(bodyMemory, bodySpan, hasRowNulls, destination);");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static bool HasAnyPublicUtf8String(TypeGenModel model)
    {
        for (var i = 0; i < model.Properties.Length; i++)
        {
            if (model.Properties[i].CanSetPublic && StripNullable(model.Properties[i].Kind) == ScalarKind.Utf8String)
            {
                return true;
            }
        }

        return false;
    }

    private static void EmitReadBinaryV3CanonicalNoNulls(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        var hasUtf8 = HasAnyPublicUtf8String(model);
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("private static void ReadBinaryV3CanonicalNoNulls(");
        if (hasUtf8)
        {
            sb.Append("object? memOwner, int memBaseStart, ");
        }

        sb.Append("global::System.ReadOnlySpan<byte> bodySpan, ref byte src, int srcLen, int pos, global::System.Span<")
            .Append(model.Fqn).AppendLine("> dst)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("var rowCount = dst.Length;");
        sb.Append(i3).AppendLine("if (rowCount == 0) return;");
        sb.Append(i3).AppendLine("ref var dstRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(dst);");

        var fuseCol0 = !model.IsValueType && model.Properties[0].CanSetPublic;
        if (!model.IsValueType && !fuseCol0)
        {
            sb.Append(i3).Append("for (var r = 0; r < rowCount; r++) global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r) = new ").Append(model.Fqn).AppendLine("();");
        }

        for (var i = 0; i < model.Properties.Length; i++)
        {
            EmitReadCanonicalNoNullColumn(sb, model, model.Properties[i], i, fuseAlloc: i == 0 && fuseCol0, i3);
        }

        sb.Append(i2).AppendLine("}");
        sb.AppendLine();

        for (var i = 0; i < model.Properties.Length; i++)
        {
            var prop = model.Properties[i];
            if (prop.CanSetPublic && StripNullable(prop.Kind) == ScalarKind.Utf8String)
            {
                EmitReadCanonicalUtf8StringHelper(sb, model, prop, i, fuseAlloc: i == 0 && fuseCol0, i2, i3);
            }
        }
    }

    private static void EmitReadCanonicalNoNullColumn(StringBuilder sb, TypeGenModel model, PropertyGenModel prop, int colIndex, bool fuseAlloc, string indent)
    {
        var baseKind = StripNullable(prop.Kind);
        var assignTarget = fuseAlloc
            ? $"global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r) = new {model.Fqn} {{ {prop.ClrName} = "
            : $"global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r).{prop.ClrName} = ";
        var assignEnd = fuseAlloc ? " };" : ";";

        switch (baseKind)
        {
            case ScalarKind.Int32:
                EmitReadCanonicalInt32(sb, model, prop, fuseAlloc, indent);
                return;
            case ScalarKind.Bool:
                EmitReadCanonicalBool(sb, model, prop, fuseAlloc, indent);
                return;
            case ScalarKind.Utf8String:
                EmitReadCanonicalUtf8String(sb, prop, colIndex, indent);
                return;
            case ScalarKind.Int64:
                EmitReadCanonicalInt64(sb, prop, assignTarget, assignEnd, indent);
                return;
            default:
                break;
        }

        if (TryEmitReadCanonicalFixed(sb, baseKind, prop, assignTarget, assignEnd, indent))
        {
            return;
        }

        if (!prop.CanSetPublic)
        {
            sb.Append(indent).AppendLine("for (var r = 0; r < rowCount; r++) global::Axon.AxonBinaryV3Fast.SkipUtf8String(ref src, srcLen, ref pos);");
            return;
        }

        var strExpr = baseKind switch
        {
            ScalarKind.String => "global::Axon.AxonBinaryV3Fast.ReadUtf8String(ref src, srcLen, ref pos)",
            ScalarKind.Uri => "new global::System.Uri(global::Axon.AxonBinaryV3Fast.ReadUtf8String(ref src, srcLen, ref pos), global::System.UriKind.RelativeOrAbsolute)",
            ScalarKind.Enum => $"global::System.Enum.Parse<{prop.EnumUnderlyingFqn}>(global::Axon.AxonBinaryV3Fast.ReadUtf8String(ref src, srcLen, ref pos), true)",
            _ => "default!",
        };
        sb.Append(indent).Append("for (var r = 0; r < rowCount; r++) ").Append(assignTarget).Append(strExpr).AppendLine(assignEnd);
    }

    private static void EmitReadCanonicalInt32(StringBuilder sb, TypeGenModel model, PropertyGenModel prop, bool fuseAlloc, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    global::System.Span<int> chunk = stackalloc int[256];");
        sb.Append(indent).AppendLine("    ref var chunkRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(chunk);");
        sb.Append(indent).AppendLine("    var r = 0;");
        sb.Append(indent).AppendLine("    while (r < rowCount)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        var n = global::System.Math.Min(256, rowCount - r);");
        sb.Append(indent).AppendLine("        pos += global::Axon.AxonSimdKernels.DecodeDeltaVarInt32(bodySpan.Slice(pos), chunk.Slice(0, n), ref prev);");
        if (prop.CanSetPublic)
        {
            if (fuseAlloc)
            {
                sb.Append(indent).Append("        for (var k = 0; k < n; k++) global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r + k) = new ")
                    .Append(model.Fqn).Append(" { ").Append(prop.ClrName).AppendLine(" = global::System.Runtime.CompilerServices.Unsafe.Add(ref chunkRef, k) };");
            }
            else
            {
                sb.Append(indent).Append("        for (var k = 0; k < n; k++) global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r + k).")
                    .Append(prop.ClrName).AppendLine(" = global::System.Runtime.CompilerServices.Unsafe.Add(ref chunkRef, k);");
            }
        }

        sb.Append(indent).AppendLine("        r += n;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitReadCanonicalBool(StringBuilder sb, TypeGenModel model, PropertyGenModel prop, bool fuseAlloc, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var packedLen = global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(rowCount);");
        sb.Append(indent).AppendLine("    global::Axon.AxonBinaryV3Fast.EnsureAvailable(pos, packedLen, srcLen);");
        if (prop.CanSetPublic)
        {
            sb.Append(indent).AppendLine("    global::System.Span<byte> bChunk = stackalloc byte[256];");
            sb.Append(indent).AppendLine("    ref var bChunkRef = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(bChunk);");
            sb.Append(indent).AppendLine("    var r = 0;");
            sb.Append(indent).AppendLine("    while (r < rowCount)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        var n = global::System.Math.Min(256, rowCount - r);");
            sb.Append(indent).AppendLine("        var pBytes = (n + 7) >> 3;");
            sb.Append(indent).AppendLine("        _ = global::Axon.AxonSimdKernels.UnpackBooleans(bodySpan.Slice(pos, pBytes), bChunk.Slice(0, n));");
            sb.Append(indent).AppendLine("        pos += pBytes;");
            if (fuseAlloc)
            {
                sb.Append(indent).Append("        for (var k = 0; k < n; k++) global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r + k) = new ")
                    .Append(model.Fqn).Append(" { ").Append(prop.ClrName).AppendLine(" = global::System.Runtime.CompilerServices.Unsafe.Add(ref bChunkRef, k) != 0 };");
            }
            else
            {
                sb.Append(indent).Append("        for (var k = 0; k < n; k++) global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r + k).")
                    .Append(prop.ClrName).AppendLine(" = global::System.Runtime.CompilerServices.Unsafe.Add(ref bChunkRef, k) != 0;");
            }

            sb.Append(indent).AppendLine("        r += n;");
            sb.Append(indent).AppendLine("    }");
        }
        else
        {
            sb.Append(indent).AppendLine("    pos += packedLen;");
        }

        sb.Append(indent).AppendLine("}");
    }

    private static void EmitReadCanonicalUtf8String(StringBuilder sb, PropertyGenModel prop, int colIndex, string indent)
    {
        if (!prop.CanSetPublic)
        {
            sb.Append(indent).AppendLine("for (var r = 0; r < rowCount; r++) global::Axon.AxonBinaryV3Fast.SkipUtf8String(ref src, srcLen, ref pos);");
            return;
        }

        sb.Append(indent).Append("pos = ReadBinaryV3CanonicalUtf8Col").Append(colIndex.ToString(CultureInfo.InvariantCulture))
            .AppendLine("(memOwner, memBaseStart, ref src, srcLen, pos, ref dstRef, rowCount);");
    }

    private static void EmitReadCanonicalUtf8StringHelper(StringBuilder sb, TypeGenModel model, PropertyGenModel prop, int colIndex, bool fuseAlloc, string i2, string i3)
    {
        var curAssign = fuseAlloc
            ? $"cur = new {model.Fqn} {{ {prop.ClrName} = "
            : $"cur.{prop.ClrName} = ";
        var curAssignEnd = fuseAlloc ? " };" : ";";
        var noMemAssign = fuseAlloc
            ? $"global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r) = new {model.Fqn} {{ {prop.ClrName} = "
            : $"global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, r).{prop.ClrName} = ";

        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.NoInlining | global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]")
            .Append(i2).Append("private static int ReadBinaryV3CanonicalUtf8Col").Append(colIndex.ToString(CultureInfo.InvariantCulture))
            .Append("(object? memOwner, int memBaseStart, ref byte src, int srcLen, int pos, ref ")
            .Append(model.Fqn).AppendLine(" dstRef, int rowCount)")
            .Append(i2).AppendLine("{")
            .Append(i3).AppendLine("if (memOwner is not null)")
            .Append(i3).AppendLine("{")
            .Append(i3).AppendLine("    ref var cur = ref dstRef;")
            .Append(i3).AppendLine("    ref var end = ref global::System.Runtime.CompilerServices.Unsafe.Add(ref dstRef, rowCount);")
            .Append(i3).AppendLine("    while (global::System.Runtime.CompilerServices.Unsafe.IsAddressLessThan(ref cur, ref end))")
            .Append(i3).AppendLine("    {")
            .Append(i3).AppendLine("        if ((uint)pos >= (uint)srcLen) global::Axon.AxonBinaryV3Fast.ThrowUnexpectedEnd();")
            .Append(i3).AppendLine("        uint b = global::System.Runtime.CompilerServices.Unsafe.Add(ref src, pos++);")
            .Append(i3).AppendLine("        int byteLen;")
            .Append(i3).AppendLine("        if (b < 0x80u) { byteLen = (int)b; }")
            .Append(i3).AppendLine("        else { var slowPos = pos; byteLen = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32Slow(b, ref src, srcLen, ref slowPos)); pos = slowPos; }")
            .Append(i3).AppendLine("        var next = pos + byteLen;")
            .Append(i3).AppendLine("        if ((uint)next > (uint)srcLen || next < pos) global::Axon.AxonBinaryV3Fast.ThrowUnexpectedEnd();")
            .Append(i3).Append("        if (byteLen != 0) { ").Append(curAssign)
            .Append("global::Axon.Utf8String.CreateFromResolvedSourceUnchecked(memOwner, unchecked(memBaseStart + pos), byteLen)").Append(curAssignEnd).AppendLine(" pos += byteLen; }")
            .Append(i3).Append("        else { ").Append(curAssign).Append("global::Axon.Utf8String.Empty").Append(curAssignEnd).AppendLine(" }")
            .Append(i3).AppendLine("        cur = ref global::System.Runtime.CompilerServices.Unsafe.Add(ref cur, 1);")
            .Append(i3).AppendLine("    }")
            .Append(i3).AppendLine("    return pos;")
            .Append(i3).AppendLine("}")
            .Append(i3).AppendLine("var noMemPos = pos;")
            .Append(i3).Append("for (var r = 0; r < rowCount; r++) ").Append(noMemAssign)
            .Append("global::Axon.AxonBinaryV3Fast.ReadUtf8StringValueNoMem(ref src, srcLen, ref noMemPos)").AppendLine(curAssignEnd)
            .Append(i3).AppendLine("return noMemPos;")
            .Append(i2).AppendLine("}")
            .AppendLine();
    }

    private static void EmitReadCanonicalInt64(StringBuilder sb, PropertyGenModel prop, string assignTarget, string assignEnd, string indent)
    {
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    for (var r = 0; r < rowCount; r++)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        prev = unchecked(prev + global::Axon.AxonBinaryV3Fast.ReadZigZagInt64(ref src, srcLen, ref pos));");
        if (prop.CanSetPublic)
        {
            sb.Append(indent).Append("        ").Append(assignTarget).Append("prev").AppendLine(assignEnd);
        }

        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static bool TryEmitReadCanonicalFixed(StringBuilder sb, ScalarKind baseKind, PropertyGenModel prop, string assignTarget, string assignEnd, string indent)
    {
        var fixedWidth = GetFixedWidthForScalar(baseKind);
        if (fixedWidth <= 0)
        {
            return false;
        }

        sb.Append(indent).Append("global::Axon.AxonBinaryV3Fast.EnsureAvailable(pos, checked(rowCount * ")
            .Append(fixedWidth.ToString(CultureInfo.InvariantCulture)).AppendLine("), srcLen);");
        if (!prop.CanSetPublic)
        {
            sb.Append(indent).Append("pos += checked(rowCount * ").Append(fixedWidth.ToString(CultureInfo.InvariantCulture)).AppendLine(");");
            return true;
        }

        if (baseKind == ScalarKind.Decimal)
        {
            sb.Append(indent).AppendLine("for (var r = 0; r < rowCount; r++)");
            sb.Append(indent).AppendLine("{");
            sb.Append(indent).Append("    ").Append(assignTarget)
                .Append("global::Axon.AxonBinaryV3Fast.ReadDecimalUnchecked(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref src, pos))")
                .AppendLine(assignEnd);
            sb.Append(indent).AppendLine("    pos += 16;");
            sb.Append(indent).AppendLine("}");
            return true;
        }

        var readExpr = GetFixedReadUncheckedExpr(baseKind);
        sb.Append(indent).Append("for (var r = 0; r < rowCount; r++) ").Append(assignTarget).Append(readExpr).AppendLine(assignEnd);
        return true;
    }

    private static void EmitReadBinaryV3General(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        EmitReadBinaryV3GeneralList(sb, model, i2, i3);
        EmitReadBinaryV3GeneralSpan(sb, model, i2, i3);
        EmitReadBinaryV3GeneralColumns(sb, model, i2, i3);
    }

    private static void EmitReadBinaryV3GeneralList(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("private static bool TryReadBinaryV3GeneralList(global::System.ReadOnlyMemory<byte> bodyMemory, global::System.ReadOnlySpan<byte> bodySpan, bool hasRowNulls, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out global::System.Collections.Generic.List<")
            .Append(model.Fqn).AppendLine(">? result)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("ref var src = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(bodySpan);");
        sb.Append(i3).AppendLine("var srcLen = bodySpan.Length;");
        sb.Append(i3).AppendLine("var pos = 0;");
        sb.Append(i3).AppendLine("global::Axon.AxonBinaryV3Fast.SkipUtf8String(ref src, srcLen, ref pos);");
        sb.Append(i3).AppendLine("var fieldCount = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32(ref src, srcLen, ref pos));");
        sb.Append(i3).AppendLine("global::System.Span<int> ordinals = fieldCount <= 64 ? stackalloc int[fieldCount] : new int[fieldCount];");
        sb.Append(i3).AppendLine("global::System.Span<byte> kinds = fieldCount <= 64 ? stackalloc byte[fieldCount] : new byte[fieldCount];");
        sb.Append(i3).AppendLine("global::System.Span<byte> flags = fieldCount <= 64 ? stackalloc byte[fieldCount] : new byte[fieldCount];");
        sb.Append(i3).AppendLine("if (!TryReadBinaryV3ColumnHeaders(ref src, srcLen, ref pos, fieldCount, ordinals, kinds, flags)) { result = null; return false; }");
        sb.Append(i3).AppendLine("var rowCount = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32(ref src, srcLen, ref pos));");
        sb.Append(i3).AppendLine("var rowNullMask = hasRowNulls ? global::Axon.AxonBinaryV3Fast.ReadBytesSlice(ref src, srcLen, ref pos, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(rowCount)) : global::System.ReadOnlySpan<byte>.Empty;");
        sb.Append(i3).Append("result = new global::System.Collections.Generic.List<").Append(model.Fqn).AppendLine(">(rowCount);");
        sb.Append(i3).AppendLine("global::System.Runtime.InteropServices.CollectionsMarshal.SetCount(result, rowCount);");
        sb.Append(i3).AppendLine("var dst = global::System.Runtime.InteropServices.CollectionsMarshal.AsSpan(result);");
        sb.Append(i3).AppendLine("var liveCount = InitializeGeneralRows(dst, rowNullMask, hasRowNulls, clearStructs: false);");
        sb.Append(i3).AppendLine("ReadBinaryV3GeneralColumns(bodyMemory, bodySpan, ref src, srcLen, ref pos, dst, rowNullMask, hasRowNulls, liveCount, ordinals, kinds, flags);");
        sb.Append(i3).AppendLine("return true;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitReadBinaryV3GeneralSpan(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("private static int TryReadBinaryV3GeneralSpan(global::System.ReadOnlyMemory<byte> bodyMemory, global::System.ReadOnlySpan<byte> bodySpan, bool hasRowNulls, global::System.Span<")
            .Append(model.Fqn).AppendLine("> destination)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("ref var src = ref global::System.Runtime.InteropServices.MemoryMarshal.GetReference(bodySpan);");
        sb.Append(i3).AppendLine("var srcLen = bodySpan.Length;");
        sb.Append(i3).AppendLine("var pos = 0;");
        sb.Append(i3).AppendLine("global::Axon.AxonBinaryV3Fast.SkipUtf8String(ref src, srcLen, ref pos);");
        sb.Append(i3).AppendLine("var fieldCount = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32(ref src, srcLen, ref pos));");
        sb.Append(i3).AppendLine("global::System.Span<int> ordinals = fieldCount <= 64 ? stackalloc int[fieldCount] : new int[fieldCount];");
        sb.Append(i3).AppendLine("global::System.Span<byte> kinds = fieldCount <= 64 ? stackalloc byte[fieldCount] : new byte[fieldCount];");
        sb.Append(i3).AppendLine("global::System.Span<byte> flags = fieldCount <= 64 ? stackalloc byte[fieldCount] : new byte[fieldCount];");
        sb.Append(i3).AppendLine("if (!TryReadBinaryV3ColumnHeaders(ref src, srcLen, ref pos, fieldCount, ordinals, kinds, flags)) return -1;");
        sb.Append(i3).AppendLine("var rowCount = checked((int)global::Axon.AxonBinaryV3Fast.ReadVarUInt32(ref src, srcLen, ref pos));");
        sb.Append(i3).AppendLine("if (rowCount > destination.Length) return -1;");
        sb.Append(i3).AppendLine("var rowNullMask = hasRowNulls ? global::Axon.AxonBinaryV3Fast.ReadBytesSlice(ref src, srcLen, ref pos, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(rowCount)) : global::System.ReadOnlySpan<byte>.Empty;");
        sb.Append(i3).AppendLine("var dst = destination.Slice(0, rowCount);");
        sb.Append(i3).AppendLine("var liveCount = InitializeGeneralRows(dst, rowNullMask, hasRowNulls, clearStructs: true);");
        sb.Append(i3).AppendLine("ReadBinaryV3GeneralColumns(bodyMemory, bodySpan, ref src, srcLen, ref pos, dst, rowNullMask, hasRowNulls, liveCount, ordinals, kinds, flags);");
        sb.Append(i3).AppendLine("return rowCount;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitReadBinaryV3GeneralColumns(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("[global::System.Runtime.CompilerServices.MethodImpl(global::System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]");
        sb.Append(i2).Append("private static void ReadBinaryV3GeneralColumns(global::System.ReadOnlyMemory<byte> bodyMemory, global::System.ReadOnlySpan<byte> bodySpan, ref byte src, int srcLen, ref int pos, global::System.Span<")
            .Append(model.Fqn).AppendLine("> dst, global::System.ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, int liveCount, global::System.ReadOnlySpan<int> ordinals, global::System.ReadOnlySpan<byte> kinds, global::System.ReadOnlySpan<byte> flags)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("for (var c = 0; c < ordinals.Length; c++)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var cf = flags[c];");
        sb.Append(i3).AppendLine("    switch (ordinals[c])");
        sb.Append(i3).AppendLine("    {");

        for (var i = 0; i < model.Properties.Length; i++)
        {
            var prop = model.Properties[i];
            sb.Append(i3).Append("        case ").Append(i.ToString(CultureInfo.InvariantCulture)).AppendLine(":");
            if (!prop.CanSetPublic)
            {
                sb.Append(i3).AppendLine("            global::Axon.AxonBinaryV3Fast.SkipColumn(ref src, srcLen, ref pos, kinds[c], liveCount, cf);");
                sb.Append(i3).AppendLine("            break;");
                continue;
            }

            EmitReadGeneralColumnCase(sb, prop, i3 + "            ");
            sb.Append(i3).AppendLine("            break;");
        }

        sb.Append(i3).AppendLine("        default:");
        sb.Append(i3).AppendLine("            global::Axon.AxonBinaryV3Fast.SkipColumn(ref src, srcLen, ref pos, kinds[c], liveCount, cf);");
        sb.Append(i3).AppendLine("            break;");
        sb.Append(i3).AppendLine("    }");
        sb.Append(i3).AppendLine("}");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitReadGeneralColumnCase(StringBuilder sb, PropertyGenModel prop, string indent)
    {
        var baseKind = StripNullable(prop.Kind);
        var isNullable = IsNullableColumn(prop.Kind);
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var hasNulls = (cf & global::Axon.AxonBinaryV3Fast.ColFlagHasNulls) != 0;");

        if (baseKind == ScalarKind.Int32)
        {
            EmitReadGeneralInt32Case(sb, prop.ClrName, isNullable, indent + "    ");
            sb.Append(indent).AppendLine("}");
            return;
        }

        if (baseKind == ScalarKind.Bool)
        {
            EmitReadGeneralBoolCase(sb, prop.ClrName, isNullable, indent + "    ");
            sb.Append(indent).AppendLine("}");
            return;
        }

        if (baseKind == ScalarKind.Decimal)
        {
            sb.Append(indent).AppendLine("    if (!hasNulls && !hasRowNulls)");
            sb.Append(indent).AppendLine("    {");
            sb.Append(indent).AppendLine("        global::Axon.AxonBinaryV3Fast.EnsureAvailable(pos, checked(dst.Length * 16), srcLen);");
            sb.Append(indent).AppendLine("        for (var r = 0; r < dst.Length; r++) { dst[r]." + prop.ClrName + " = global::Axon.AxonBinaryV3Fast.ReadDecimalUnchecked(ref global::System.Runtime.CompilerServices.Unsafe.Add(ref src, pos)); pos += 16; }");
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("    else");
            sb.Append(indent).AppendLine("    {");
            EmitReadGeneralScalarLoop(sb, prop, indent + "        ");
            sb.Append(indent).AppendLine("    }");
            sb.Append(indent).AppendLine("}");
            return;
        }

        EmitReadGeneralScalarLoop(sb, prop, indent + "    ");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitReadGeneralInt32Case(StringBuilder sb, string clrName, bool isNullable, string indent)
    {
        sb.Append(indent).AppendLine("var isDelta = (cf & global::Axon.AxonBinaryV3Fast.ColFlagDeltaEncoded) != 0;");
        sb.Append(indent).AppendLine("if (!hasNulls && !hasRowNulls && isDelta)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    global::System.Span<int> chunk = stackalloc int[256];");
        sb.Append(indent).AppendLine("    var r = 0;");
        sb.Append(indent).AppendLine("    while (r < dst.Length)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        var n = global::System.Math.Min(256, dst.Length - r);");
        sb.Append(indent).AppendLine("        pos += global::Axon.AxonSimdKernels.DecodeDeltaVarInt32(bodySpan.Slice(pos), chunk.Slice(0, n), ref prev);");
        sb.Append(indent).Append("        for (var k = 0; k < n; k++) dst[r + k].").Append(clrName).AppendLine(" = chunk[k];");
        sb.Append(indent).AppendLine("        r += n;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("else");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var nullMask = hasNulls ? global::Axon.AxonBinaryV3Fast.ReadBytesSlice(ref src, srcLen, ref pos, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(liveCount)) : global::System.ReadOnlySpan<byte>.Empty;");
        sb.Append(indent).AppendLine("    long prev = 0;");
        sb.Append(indent).AppendLine("    var liveIdx = 0;");
        sb.Append(indent).AppendLine("    for (var r = 0; r < dst.Length; r++)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (hasRowNulls && global::Axon.AxonBinaryV3Fast.GetBit(rowNullMask, r)) continue;");
        sb.Append(indent).AppendLine("        var isNull = hasNulls && global::Axon.AxonBinaryV3Fast.GetBit(nullMask, liveIdx);");
        sb.Append(indent).AppendLine("        liveIdx++;");
        if (isNullable)
        {
            sb.Append(indent).Append("        if (isNull) { dst[r].").Append(clrName).AppendLine(" = null; continue; }");
        }
        else
        {
            sb.Append(indent).AppendLine("        if (isNull) continue;");
        }

        sb.Append(indent).AppendLine("        int val;");
        sb.Append(indent).AppendLine("        if (isDelta) { prev = unchecked(prev + global::Axon.AxonBinaryV3Fast.ReadZigZagInt64(ref src, srcLen, ref pos)); val = unchecked((int)prev); }");
        sb.Append(indent).AppendLine("        else { val = global::Axon.AxonBinaryV3Fast.ReadInt32(ref src, srcLen, ref pos); }");
        sb.Append(indent).Append("        dst[r].").Append(clrName).AppendLine(" = val;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitReadGeneralBoolCase(StringBuilder sb, string clrName, bool isNullable, string indent)
    {
        sb.Append(indent).AppendLine("if (!hasNulls && !hasRowNulls)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var packedLen = global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(dst.Length);");
        sb.Append(indent).AppendLine("    global::Axon.AxonBinaryV3Fast.EnsureAvailable(pos, packedLen, srcLen);");
        sb.Append(indent).AppendLine("    global::System.Span<byte> bChunk = stackalloc byte[256];");
        sb.Append(indent).AppendLine("    var r = 0;");
        sb.Append(indent).AppendLine("    while (r < dst.Length)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        var n = global::System.Math.Min(256, dst.Length - r);");
        sb.Append(indent).AppendLine("        var pBytes = (n + 7) >> 3;");
        sb.Append(indent).AppendLine("        _ = global::Axon.AxonSimdKernels.UnpackBooleans(bodySpan.Slice(pos, pBytes), bChunk.Slice(0, n));");
        sb.Append(indent).AppendLine("        pos += pBytes;");
        sb.Append(indent).Append("        for (var k = 0; k < n; k++) dst[r + k].").Append(clrName).AppendLine(" = bChunk[k] != 0;");
        sb.Append(indent).AppendLine("        r += n;");
        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
        sb.Append(indent).AppendLine("else");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    var nullMask = hasNulls ? global::Axon.AxonBinaryV3Fast.ReadBytesSlice(ref src, srcLen, ref pos, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(liveCount)) : global::System.ReadOnlySpan<byte>.Empty;");
        sb.Append(indent).AppendLine("    var presentCount = hasNulls ? global::Axon.AxonBinaryV3Fast.CountPresent(nullMask, liveCount) : liveCount;");
        sb.Append(indent).AppendLine("    var bits = global::Axon.AxonBinaryV3Fast.ReadBytesSlice(ref src, srcLen, ref pos, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(presentCount));");
        sb.Append(indent).AppendLine("    var liveIdx = 0;");
        sb.Append(indent).AppendLine("    var pIdx = 0;");
        sb.Append(indent).AppendLine("    for (var r = 0; r < dst.Length; r++)");
        sb.Append(indent).AppendLine("    {");
        sb.Append(indent).AppendLine("        if (hasRowNulls && global::Axon.AxonBinaryV3Fast.GetBit(rowNullMask, r)) continue;");
        sb.Append(indent).AppendLine("        var isNull = hasNulls && global::Axon.AxonBinaryV3Fast.GetBit(nullMask, liveIdx);");
        sb.Append(indent).AppendLine("        liveIdx++;");
        if (isNullable)
        {
            sb.Append(indent).Append("        dst[r].").Append(clrName).AppendLine(" = isNull ? (bool?)null : global::Axon.AxonBinaryV3Fast.GetBit(bits, pIdx++);");
        }
        else
        {
            sb.Append(indent).Append("        if (!isNull) dst[r].").Append(clrName).AppendLine(" = global::Axon.AxonBinaryV3Fast.GetBit(bits, pIdx++);");
        }

        sb.Append(indent).AppendLine("    }");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitReadGeneralScalarLoop(StringBuilder sb, PropertyGenModel prop, string indent)
    {
        var baseKind = StripNullable(prop.Kind);
        var isNullable = IsNullableColumn(prop.Kind);
        sb.Append(indent).AppendLine("var nullMask = hasNulls ? global::Axon.AxonBinaryV3Fast.ReadBytesSlice(ref src, srcLen, ref pos, global::Axon.AxonBinaryV3Fast.GetBitMaskByteLength(liveCount)) : global::System.ReadOnlySpan<byte>.Empty;");
        if (baseKind is ScalarKind.Int64 or ScalarKind.DateTime)
        {
            sb.Append(indent).AppendLine("long prev = 0;");
        }

        if (baseKind == ScalarKind.Int64)
        {
            sb.Append(indent).AppendLine("var isDelta = (cf & global::Axon.AxonBinaryV3Fast.ColFlagDeltaEncoded) != 0;");
        }

        sb.Append(indent).AppendLine("var liveIdx = 0;");
        sb.Append(indent).AppendLine("for (var r = 0; r < dst.Length; r++)");
        sb.Append(indent).AppendLine("{");
        sb.Append(indent).AppendLine("    if (hasRowNulls && global::Axon.AxonBinaryV3Fast.GetBit(rowNullMask, r)) continue;");
        sb.Append(indent).AppendLine("    var isNull = hasNulls && global::Axon.AxonBinaryV3Fast.GetBit(nullMask, liveIdx);");
        sb.Append(indent).AppendLine("    liveIdx++;");
        if (isNullable)
        {
            sb.Append(indent).Append("    if (isNull) { dst[r].").Append(prop.ClrName).AppendLine(" = null!; continue; }");
        }
        else if (prop.Kind == ScalarKind.Utf8String)
        {
            sb.Append(indent).Append("    if (isNull) { dst[r].").Append(prop.ClrName).AppendLine(" = global::Axon.Utf8String.Empty; continue; }");
        }
        else
        {
            sb.Append(indent).AppendLine("    if (isNull) continue;");
        }

        var readExpr = GetCheckedReadExpr(prop, baseKind);
        sb.Append(indent).Append("    dst[r].").Append(prop.ClrName).Append(" = ").Append(readExpr).AppendLine(";");
        sb.Append(indent).AppendLine("}");
    }

    private static void EmitColumnMatcherHelpers(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        EmitInitializeGeneralRowsHelper(sb, model, i2, i3);
        EmitTryReadColumnHeadersHelper(sb, i2, i3);
        EmitMatchColumnHelper(sb, model, i2, i3);
    }

    private static void EmitInitializeGeneralRowsHelper(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).Append("private static int InitializeGeneralRows(global::System.Span<").Append(model.Fqn)
            .AppendLine("> rows, global::System.ReadOnlySpan<byte> rowNullMask, bool hasRowNulls, bool clearStructs)");
        sb.Append(i2).AppendLine("{");
        if (model.IsValueType)
        {
            sb.Append(i3).AppendLine("if (clearStructs) rows.Clear();");
            sb.Append(i3).AppendLine("if (!hasRowNulls) return rows.Length;");
            sb.Append(i3).AppendLine("var liveCount = 0;");
            sb.Append(i3).AppendLine("for (var r = 0; r < rows.Length; r++) if (!global::Axon.AxonBinaryV3Fast.GetBit(rowNullMask, r)) liveCount++;");
            sb.Append(i3).AppendLine("return liveCount;");
        }
        else
        {
            sb.Append(i3).AppendLine("if (!hasRowNulls)");
            sb.Append(i3).AppendLine("{");
            sb.Append(i3).Append("    for (var r = 0; r < rows.Length; r++) rows[r] = new ").Append(model.Fqn).AppendLine("();");
            sb.Append(i3).AppendLine("    return rows.Length;");
            sb.Append(i3).AppendLine("}");
            sb.Append(i3).AppendLine("var liveCount = 0;");
            sb.Append(i3).AppendLine("for (var r = 0; r < rows.Length; r++)");
            sb.Append(i3).AppendLine("{");
            sb.Append(i3).AppendLine("    if (global::Axon.AxonBinaryV3Fast.GetBit(rowNullMask, r)) rows[r] = default!;");
            sb.Append(i3).Append("    else { rows[r] = new ").Append(model.Fqn).AppendLine("(); liveCount++; }");
            sb.Append(i3).AppendLine("}");
            sb.Append(i3).AppendLine("return liveCount;");
        }

        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitTryReadColumnHeadersHelper(StringBuilder sb, string i2, string i3)
    {
        sb.Append(i2).AppendLine("private static bool TryReadBinaryV3ColumnHeaders(ref byte src, int srcLen, ref int pos, int fieldCount, global::System.Span<int> ordinals, global::System.Span<byte> kinds, global::System.Span<byte> flags)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("for (var i = 0; i < fieldCount; i++)");
        sb.Append(i3).AppendLine("{");
        sb.Append(i3).AppendLine("    var nameSpan = global::Axon.AxonBinaryV3Fast.ReadUtf8StringSpan(ref src, srcLen, ref pos);");
        sb.Append(i3).AppendLine("    var kind = global::Axon.AxonBinaryV3Fast.ReadByte(ref src, srcLen, ref pos);");
        sb.Append(i3).AppendLine("    var cf = global::Axon.AxonBinaryV3Fast.ReadByte(ref src, srcLen, ref pos);");
        sb.Append(i3).AppendLine("    var ord = MatchBinaryV3Column(nameSpan, i);");
        sb.Append(i3).AppendLine("    if (ord >= 0 && kind != GetExpectedBinaryV3Kind(ord)) return false;");
        sb.Append(i3).AppendLine("    ordinals[i] = ord;");
        sb.Append(i3).AppendLine("    kinds[i] = kind;");
        sb.Append(i3).AppendLine("    flags[i] = cf;");
        sb.Append(i3).AppendLine("}");
        sb.Append(i3).AppendLine("return true;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();
    }

    private static void EmitMatchColumnHelper(StringBuilder sb, TypeGenModel model, string i2, string i3)
    {
        sb.Append(i2).AppendLine("private static int MatchBinaryV3Column(global::System.ReadOnlySpan<byte> nameSpan, int hintIndex)");
        sb.Append(i2).AppendLine("{");
        sb.Append(i3).AppendLine("switch (hintIndex)");
        sb.Append(i3).AppendLine("{");
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            sb.Append(i3).Append("    case ").Append(idx).Append(": if (nameSpan.SequenceEqual(")
                .Append(CodeEmitter.QuoteUtf8(model.Properties[i].CanonicalName)).Append(")) return ").Append(idx).AppendLine("; break;");
        }

        sb.Append(i3).AppendLine("}");
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var idx = i.ToString(CultureInfo.InvariantCulture);
            var p = model.Properties[i];
            sb.Append(i3).Append("if (global::Axon.AxonBinaryV3Fast.EqualsAsciiIgnoreCase(nameSpan, ")
                .Append(CodeEmitter.QuoteUtf8(p.CanonicalName)).Append(')');
            if (!string.Equals(p.CanonicalName, p.ClrName, StringComparison.OrdinalIgnoreCase))
            {
                sb.Append(" || global::Axon.AxonBinaryV3Fast.EqualsAsciiIgnoreCase(nameSpan, ")
                    .Append(CodeEmitter.QuoteUtf8(p.ClrName)).Append(')');
            }

            sb.Append(") return ").Append(idx).AppendLine(";");
        }

        sb.Append(i3).AppendLine("return -1;");
        sb.Append(i2).AppendLine("}");
        sb.AppendLine();

        sb.Append(i2).AppendLine("private static byte GetExpectedBinaryV3Kind(int ordinal) => ordinal switch");
        sb.Append(i2).AppendLine("{");
        for (var i = 0; i < model.Properties.Length; i++)
        {
            sb.Append(i2).Append("    ").Append(i.ToString(CultureInfo.InvariantCulture)).Append(" => ")
                .Append(GetBinaryTypeKindByte(model.Properties[i].Kind).ToString(CultureInfo.InvariantCulture)).AppendLine(",");
        }

        sb.Append(i2).AppendLine("    _ => 0,");
        sb.Append(i2).AppendLine("};");
    }

    private static string GetFixedWriteUncheckedStmt(ScalarKind kind, string valExpr) => kind switch
    {
        ScalarKind.Decimal => $"global::Axon.AxonBinaryV3Fast.WriteDecimalAt(ref buf, ref pos, {valExpr});",
        ScalarKind.Double => $"global::Axon.AxonBinaryV3Fast.WriteDoubleAt(ref buf, ref pos, {valExpr});",
        ScalarKind.Float => $"global::Axon.AxonBinaryV3Fast.WriteSingleAt(ref buf, ref pos, {valExpr});",
        ScalarKind.Half => $"global::Axon.AxonBinaryV3Fast.WriteHalfAt(ref buf, ref pos, {valExpr});",
        ScalarKind.Int16 => $"global::Axon.AxonBinaryV3Fast.WriteInt16At(ref buf, ref pos, {valExpr});",
        ScalarKind.UInt16 => $"global::Axon.AxonBinaryV3Fast.WriteUInt16At(ref buf, ref pos, {valExpr});",
        ScalarKind.Byte => $"global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, pos++) = {valExpr};",
        ScalarKind.SByte => $"global::System.Runtime.CompilerServices.Unsafe.Add(ref buf, pos++) = unchecked((byte){valExpr});",
        ScalarKind.UInt32 => $"global::Axon.AxonBinaryV3Fast.WriteUInt32At(ref buf, ref pos, {valExpr});",
        ScalarKind.UInt64 => $"global::Axon.AxonBinaryV3Fast.WriteUInt64At(ref buf, ref pos, {valExpr});",
        ScalarKind.Char => $"global::Axon.AxonBinaryV3Fast.WriteUInt16At(ref buf, ref pos, {valExpr});",
        ScalarKind.Guid => $"global::Axon.AxonBinaryV3Fast.WriteGuidAt(ref buf, ref pos, {valExpr});",
        ScalarKind.DateTimeOffset => $"global::Axon.AxonBinaryV3Fast.WriteDateTimeOffsetAt(ref buf, ref pos, {valExpr});",
        ScalarKind.DateOnly => $"global::Axon.AxonBinaryV3Fast.WriteInt32At(ref buf, ref pos, {valExpr}.DayNumber);",
        ScalarKind.TimeOnly => $"global::Axon.AxonBinaryV3Fast.WriteInt64At(ref buf, ref pos, {valExpr}.Ticks);",
        ScalarKind.TimeSpan => $"global::Axon.AxonBinaryV3Fast.WriteInt64At(ref buf, ref pos, {valExpr}.Ticks);",
        _ => string.Empty,
    };

    private static string GetFixedReadUncheckedExpr(ScalarKind kind) => kind switch
    {
        ScalarKind.Double => "global::Axon.AxonBinaryV3Fast.ReadDoubleUnchecked(ref src, ref pos)",
        ScalarKind.Float => "global::Axon.AxonBinaryV3Fast.ReadSingleUnchecked(ref src, ref pos)",
        ScalarKind.Half => "global::Axon.AxonBinaryV3Fast.ReadHalfUnchecked(ref src, ref pos)",
        ScalarKind.Int16 => "global::Axon.AxonBinaryV3Fast.ReadInt16Unchecked(ref src, ref pos)",
        ScalarKind.UInt16 => "global::Axon.AxonBinaryV3Fast.ReadUInt16Unchecked(ref src, ref pos)",
        ScalarKind.Byte => "global::System.Runtime.CompilerServices.Unsafe.Add(ref src, pos++)",
        ScalarKind.SByte => "unchecked((sbyte)global::System.Runtime.CompilerServices.Unsafe.Add(ref src, pos++))",
        ScalarKind.UInt32 => "global::Axon.AxonBinaryV3Fast.ReadUInt32Unchecked(ref src, ref pos)",
        ScalarKind.UInt64 => "global::Axon.AxonBinaryV3Fast.ReadUInt64Unchecked(ref src, ref pos)",
        ScalarKind.Char => "(char)global::Axon.AxonBinaryV3Fast.ReadUInt16Unchecked(ref src, ref pos)",
        ScalarKind.Guid => "global::Axon.AxonBinaryV3Fast.ReadGuidUnchecked(ref src, ref pos)",
        ScalarKind.DateTimeOffset => "global::Axon.AxonBinaryV3Fast.ReadDateTimeOffsetUnchecked(ref src, ref pos)",
        ScalarKind.DateOnly => "global::System.DateOnly.FromDayNumber(global::Axon.AxonBinaryV3Fast.ReadInt32Unchecked(ref src, ref pos))",
        ScalarKind.TimeOnly => "new global::System.TimeOnly(global::Axon.AxonBinaryV3Fast.ReadInt64Unchecked(ref src, ref pos))",
        ScalarKind.TimeSpan => "global::System.TimeSpan.FromTicks(global::Axon.AxonBinaryV3Fast.ReadInt64Unchecked(ref src, ref pos))",
        _ => "default!",
    };

    private static string GetCheckedReadExpr(PropertyGenModel prop, ScalarKind baseKind) => baseKind switch
    {
        ScalarKind.String => "global::Axon.AxonBinaryV3Fast.ReadUtf8String(ref src, srcLen, ref pos)",
        ScalarKind.Utf8String => "global::Axon.AxonBinaryV3Fast.ReadUtf8StringValue(bodyMemory, ref src, srcLen, ref pos)",
        ScalarKind.Uri => "new global::System.Uri(global::Axon.AxonBinaryV3Fast.ReadUtf8String(ref src, srcLen, ref pos), global::System.UriKind.RelativeOrAbsolute)",
        ScalarKind.Enum => $"global::System.Enum.Parse<{prop.EnumUnderlyingFqn}>(global::Axon.AxonBinaryV3Fast.ReadUtf8String(ref src, srcLen, ref pos), true)",
        ScalarKind.Int64 => "isDelta ? (prev = unchecked(prev + global::Axon.AxonBinaryV3Fast.ReadZigZagInt64(ref src, srcLen, ref pos))) : global::Axon.AxonBinaryV3Fast.ReadInt64(ref src, srcLen, ref pos)",
        ScalarKind.DateTime => "global::Axon.AxonBinaryV3Fast.ReadDateTime(ref src, srcLen, ref pos, cf, ref prev)",
        ScalarKind.Decimal => "global::Axon.AxonBinaryV3Fast.ReadDecimal(ref src, srcLen, ref pos)",
        ScalarKind.Double => "global::Axon.AxonBinaryV3Fast.ReadDouble(ref src, srcLen, ref pos)",
        ScalarKind.Float => "global::Axon.AxonBinaryV3Fast.ReadSingle(ref src, srcLen, ref pos)",
        ScalarKind.Half => "global::Axon.AxonBinaryV3Fast.ReadHalf(ref src, srcLen, ref pos)",
        ScalarKind.Int16 => "global::Axon.AxonBinaryV3Fast.ReadInt16(ref src, srcLen, ref pos)",
        ScalarKind.UInt16 => "global::Axon.AxonBinaryV3Fast.ReadUInt16(ref src, srcLen, ref pos)",
        ScalarKind.Byte => "global::Axon.AxonBinaryV3Fast.ReadByte(ref src, srcLen, ref pos)",
        ScalarKind.SByte => "unchecked((sbyte)global::Axon.AxonBinaryV3Fast.ReadByte(ref src, srcLen, ref pos))",
        ScalarKind.UInt32 => "global::Axon.AxonBinaryV3Fast.ReadUInt32(ref src, srcLen, ref pos)",
        ScalarKind.UInt64 => "global::Axon.AxonBinaryV3Fast.ReadUInt64(ref src, srcLen, ref pos)",
        ScalarKind.Char => "(char)global::Axon.AxonBinaryV3Fast.ReadUInt16(ref src, srcLen, ref pos)",
        ScalarKind.Guid => "global::Axon.AxonBinaryV3Fast.ReadGuid(ref src, srcLen, ref pos)",
        ScalarKind.DateTimeOffset => "global::Axon.AxonBinaryV3Fast.ReadDateTimeOffset(ref src, srcLen, ref pos)",
        ScalarKind.DateOnly => "global::System.DateOnly.FromDayNumber(global::Axon.AxonBinaryV3Fast.ReadInt32(ref src, srcLen, ref pos))",
        ScalarKind.TimeOnly => "new global::System.TimeOnly(global::Axon.AxonBinaryV3Fast.ReadInt64(ref src, srcLen, ref pos))",
        ScalarKind.TimeSpan => "global::System.TimeSpan.FromTicks(global::Axon.AxonBinaryV3Fast.ReadInt64(ref src, srcLen, ref pos))",
        _ => "default!",
    };

    private static bool HasAnyDateTime(TypeGenModel model)
    {
        for (var i = 0; i < model.Properties.Length; i++)
        {
            if (model.Properties[i].Kind is ScalarKind.DateTime or ScalarKind.NullableDateTime)
            {
                return true;
            }
        }

        return false;
    }

    private static bool NeedsDynamicFlags(ScalarKind kind) =>
        IsNullableColumn(kind) || kind == ScalarKind.DateTime;

    private static bool IsDeltaIntKind(ScalarKind kind) =>
        kind is ScalarKind.Int32 or ScalarKind.NullableInt32 or ScalarKind.Int64 or ScalarKind.NullableInt64;

    private static bool IsNullableColumn(ScalarKind kind) => kind switch
    {
        ScalarKind.String or ScalarKind.Uri
            or ScalarKind.NullableUtf8String
            or ScalarKind.NullableInt32 or ScalarKind.NullableInt64 or ScalarKind.NullableInt16
            or ScalarKind.NullableByte or ScalarKind.NullableSByte
            or ScalarKind.NullableUInt32 or ScalarKind.NullableUInt64 or ScalarKind.NullableUInt16
            or ScalarKind.NullableDecimal or ScalarKind.NullableDouble or ScalarKind.NullableFloat
            or ScalarKind.NullableHalf or ScalarKind.NullableBool
            or ScalarKind.NullableDateTime or ScalarKind.NullableDateTimeOffset
            or ScalarKind.NullableDateOnly or ScalarKind.NullableTimeOnly or ScalarKind.NullableTimeSpan
            or ScalarKind.NullableGuid or ScalarKind.NullableChar or ScalarKind.NullableEnum => true,
        _ => false,
    };

    private static ScalarKind StripNullable(ScalarKind kind) => kind switch
    {
        ScalarKind.NullableUtf8String => ScalarKind.Utf8String,
        ScalarKind.NullableInt32 => ScalarKind.Int32,
        ScalarKind.NullableInt64 => ScalarKind.Int64,
        ScalarKind.NullableInt16 => ScalarKind.Int16,
        ScalarKind.NullableByte => ScalarKind.Byte,
        ScalarKind.NullableSByte => ScalarKind.SByte,
        ScalarKind.NullableUInt32 => ScalarKind.UInt32,
        ScalarKind.NullableUInt64 => ScalarKind.UInt64,
        ScalarKind.NullableUInt16 => ScalarKind.UInt16,
        ScalarKind.NullableDecimal => ScalarKind.Decimal,
        ScalarKind.NullableDouble => ScalarKind.Double,
        ScalarKind.NullableFloat => ScalarKind.Float,
        ScalarKind.NullableHalf => ScalarKind.Half,
        ScalarKind.NullableBool => ScalarKind.Bool,
        ScalarKind.NullableDateTime => ScalarKind.DateTime,
        ScalarKind.NullableDateTimeOffset => ScalarKind.DateTimeOffset,
        ScalarKind.NullableDateOnly => ScalarKind.DateOnly,
        ScalarKind.NullableTimeOnly => ScalarKind.TimeOnly,
        ScalarKind.NullableTimeSpan => ScalarKind.TimeSpan,
        ScalarKind.NullableGuid => ScalarKind.Guid,
        ScalarKind.NullableChar => ScalarKind.Char,
        ScalarKind.NullableEnum => ScalarKind.Enum,
        _ => kind,
    };

    private static int GetFixedWidthForScalar(ScalarKind kind) => kind switch
    {
        ScalarKind.Byte or ScalarKind.SByte => 1,
        ScalarKind.Int16 or ScalarKind.UInt16 or ScalarKind.Char or ScalarKind.Half => 2,
        ScalarKind.UInt32 or ScalarKind.Float or ScalarKind.DateOnly => 4,
        ScalarKind.UInt64 or ScalarKind.Double or ScalarKind.TimeOnly or ScalarKind.TimeSpan => 8,
        ScalarKind.Decimal or ScalarKind.Guid or ScalarKind.DateTimeOffset => 16,
        _ => 0,
    };

    private static byte GetBinaryTypeKindByte(ScalarKind kind) => StripNullable(kind) switch
    {
        ScalarKind.String or ScalarKind.Utf8String or ScalarKind.Uri or ScalarKind.Enum => 1,
        ScalarKind.Int32 => 2,
        ScalarKind.Int64 => 3,
        ScalarKind.Double => 4,
        ScalarKind.Float => 5,
        ScalarKind.Bool => 6,
        ScalarKind.DateTime => 7,
        ScalarKind.Decimal => 8,
        ScalarKind.Int16 => 9,
        ScalarKind.Byte => 10,
        ScalarKind.SByte => 11,
        ScalarKind.UInt32 => 12,
        ScalarKind.UInt64 => 13,
        ScalarKind.UInt16 => 14,
        ScalarKind.Char => 15,
        ScalarKind.Guid => 16,
        ScalarKind.DateTimeOffset => 17,
        ScalarKind.DateOnly => 18,
        ScalarKind.TimeOnly => 19,
        ScalarKind.TimeSpan => 20,
        ScalarKind.Half => 21,
        _ => 1,
    };

    private static byte GetCanonicalNoNullFlags(ScalarKind kind) =>
        IsDeltaIntKind(kind) ? (byte)0x02 : (byte)0x00;

    private static List<byte> BuildCanonicalBodyHeaderBytes(TypeGenModel model)
    {
        var bytes = BuildTypeAndCountPrefixBytes(model);
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var prop = model.Properties[i];
            AppendUtf8LengthPrefixed(bytes, prop.CanonicalName);
            bytes.Add(GetBinaryTypeKindByte(prop.Kind));
            bytes.Add(GetCanonicalNoNullFlags(prop.Kind));
        }

        return bytes;
    }

    private static List<byte> BuildCanonicalColumnsHeaderBytes(TypeGenModel model)
    {
        var bytes = new List<byte>(64);
        AppendVarUInt32(bytes, (uint)model.Properties.Length);
        for (var i = 0; i < model.Properties.Length; i++)
        {
            var prop = model.Properties[i];
            AppendUtf8LengthPrefixed(bytes, prop.CanonicalName);
            bytes.Add(GetBinaryTypeKindByte(prop.Kind));
            bytes.Add(GetCanonicalNoNullFlags(prop.Kind));
        }

        return bytes;
    }

    private static List<byte> BuildTypeAndCountPrefixBytes(TypeGenModel model)
    {
        var bytes = new List<byte>(64);
        AppendUtf8LengthPrefixed(bytes, model.SimpleName);
        AppendVarUInt32(bytes, (uint)model.Properties.Length);
        return bytes;
    }

    private static List<byte> BuildColumnPrefixBytes(PropertyGenModel prop)
    {
        var bytes = new List<byte>(24);
        AppendUtf8LengthPrefixed(bytes, prop.CanonicalName);
        bytes.Add(GetBinaryTypeKindByte(prop.Kind));
        return bytes;
    }

    private static void AppendUtf8LengthPrefixed(List<byte> bytes, string value)
    {
        var utf8 = Encoding.UTF8.GetBytes(value);
        AppendVarUInt32(bytes, (uint)utf8.Length);
        bytes.AddRange(utf8);
    }

    private static void AppendVarUInt32(List<byte> bytes, uint value)
    {
        while (value >= 0x80u)
        {
            bytes.Add((byte)((value & 0x7Fu) | 0x80u));
            value >>= 7;
        }

        bytes.Add((byte)value);
    }

    private static void AppendByteList(StringBuilder sb, List<byte> bytes)
    {
        for (var i = 0; i < bytes.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(bytes[i].ToString(CultureInfo.InvariantCulture));
        }
    }
}
