using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Axon.SourceGenerators;

internal static class ModelExtractor
{
    private const string AxonIgnoreAttr = "Axon.AxonIgnoreAttribute";
    private const string AxonPropertyNameAttr = "Axon.AxonPropertyNameAttribute";
    private const string AxonPropertyOrderAttr = "Axon.AxonPropertyOrderAttribute";

    public static TypeGenModel? Extract(GeneratorAttributeSyntaxContext ctx, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (ctx.TargetSymbol is not INamedTypeSymbol symbol)
        {
            return null;
        }

        if (symbol.IsAbstract || symbol.IsGenericType || symbol.IsUnboundGenericType || symbol.TypeKind == TypeKind.Interface)
        {
            return null;
        }

        if (HasPrivateOrProtectedAccessibility(symbol))
        {
            return null;
        }

        var properties = CollectProperties(symbol, out var hasNested, out var tsIndex);
        if (properties.Length == 0 || hasNested)
        {
            return null;
        }

        if (!TryBuildConstructionPlan(symbol, properties, out var hasDefaultCtor, out var needsInitializer, out var ctorParams))
        {
            return null;
        }

        var ns = symbol.ContainingNamespace is { IsGlobalNamespace: false }
            ? symbol.ContainingNamespace.ToDisplayString()
            : string.Empty;

        var fqn = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var safePrefix = BuildNestedTypePrefix(symbol);
        var typeInfoClassName = $"{safePrefix}AxonTypeInfo";
        var hintName = string.IsNullOrEmpty(ns) ? typeInfoClassName : $"{ns}.{typeInfoClassName}";
        var accessibility = IsEffectivelyPublic(symbol) ? "public" : "internal";
        var containingTypes = CollectContainingTypes(symbol, out var canEmitPartial);
        var isTargetPartial = IsDeclaredPartial(symbol);

        return new TypeGenModel(
            symbol.Name,
            fqn,
            ns,
            SanitizeHintName(hintName),
            typeInfoClassName,
            accessibility,
            GetTypeKeyword(symbol),
            symbol.IsValueType,
            canEmitPartial && isTargetPartial,
            hasDefaultCtor,
            needsInitializer,
            hasNested,
            tsIndex,
            new EquatableArray<ContainingTypeGenModel>(containingTypes),
            new EquatableArray<PropertyGenModel>(properties),
            new EquatableArray<CtorParamGenModel>(ctorParams));
    }

#pragma warning disable S3776 // Roslyn symbol traversal walks base types and filters serializable properties in one pass.
    private static PropertyGenModel[] CollectProperties(INamedTypeSymbol symbol, out bool hasNested, out int tsIndex)
#pragma warning restore S3776
    {
        hasNested = false;
        tsIndex = -1;

        var discovered = new List<(IPropertySymbol Prop, int Order, int Index)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var idx = 0;

        for (var current = symbol; current is not null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (member is not IPropertySymbol prop
                    || prop.IsStatic
                    || prop.IsIndexer
                    || prop.DeclaredAccessibility != Accessibility.Public
                    || prop.GetMethod is null
                    || prop.GetMethod.DeclaredAccessibility != Accessibility.Public
                    || !seen.Add(prop.Name)
                    || HasAttribute(prop, AxonIgnoreAttr))
                {
                    continue;
                }

                discovered.Add((prop, GetPropertyOrder(prop), idx++));
            }
        }

        var ordered = discovered.OrderBy(x => x.Order).ThenBy(x => x.Index).ToArray();
        var list = new List<PropertyGenModel>(ordered.Length);

        for (var i = 0; i < ordered.Length; i++)
        {
            var prop = ordered[i].Prop;
            var model = BuildPropertyModel(prop, out var isNestedProp);
            if (isNestedProp)
            {
                hasNested = true;
                return [];
            }

            if (model is null)
            {
                continue;
            }

            if (tsIndex < 0
                && (model.Kind == ScalarKind.DateTime
                    || model.Kind == ScalarKind.NullableDateTime
                    || model.Kind == ScalarKind.DateTimeOffset
                    || model.Kind == ScalarKind.NullableDateTimeOffset))
            {
                tsIndex = list.Count;
            }

            list.Add(model);
        }

        return list.ToArray();
    }

    private static PropertyGenModel? BuildPropertyModel(IPropertySymbol prop, out bool isNested)
    {
        isNested = false;
        var kind = ClassifyType(prop.Type, out var typeCode, out var schemaNullable, out var enumUnderlyingFqn);
        if (kind == ScalarKind.Unsupported)
        {
            isNested = IsNestedOrCollection(prop.Type);
            return null;
        }

        var customName = GetCustomPropertyName(prop);
        var canonical = customName is { Length: > 0 } ? customName : prop.Name;
        var camel = customName is { Length: > 0 } ? customName : ToCamelCase(prop.Name);
        var snake = customName is { Length: > 0 } ? customName : ToSnakeCase(prop.Name);

        var setMethod = prop.SetMethod;
        var canSetPublic = setMethod is not null && setMethod.DeclaredAccessibility == Accessibility.Public;
        var isInitOnly = canSetPublic && setMethod!.IsInitOnly;

        return new PropertyGenModel(
            prop.Name,
            canonical,
            camel,
            snake,
            kind,
            typeCode,
            schemaNullable,
            prop.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            enumUnderlyingFqn,
            canSetPublic,
            isInitOnly,
            prop.IsRequired);
    }

    private static bool TryBuildConstructionPlan(
        INamedTypeSymbol symbol,
        PropertyGenModel[] props,
        out bool hasDefaultCtor,
        out bool needsInitializer,
        out CtorParamGenModel[] ctorParams)
    {
        ctorParams = [];
        hasDefaultCtor = symbol.IsValueType
            || symbol.InstanceConstructors.Any(c =>
                c.DeclaredAccessibility == Accessibility.Public
                && c.Parameters.Length == 0
                && !c.IsImplicitlyDeclared)
            || symbol.InstanceConstructors.Any(c =>
                c.DeclaredAccessibility == Accessibility.Public
                && c.Parameters.Length == 0);

        var anyInitOrRequired = props.Any(p => p.IsInitOnly || p.IsRequired);
        var allSettable = props.All(p => p.CanSetPublic);

        if (hasDefaultCtor && allSettable)
        {
            needsInitializer = anyInitOrRequired;
            return true;
        }

        var bestCtor = symbol.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length > 0)
            .OrderByDescending(c => c.Parameters.Length)
            .FirstOrDefault(c => CanBindConstructor(c, props));

        if (bestCtor is not null)
        {
            hasDefaultCtor = false;
            needsInitializer = anyInitOrRequired;
            ctorParams = BindConstructorParams(bestCtor, props);
            return true;
        }

        if (hasDefaultCtor)
        {
            needsInitializer = anyInitOrRequired;
            return true;
        }

        needsInitializer = false;
        return false;
    }

    private static bool CanBindConstructor(IMethodSymbol ctor, PropertyGenModel[] props)
    {
        foreach (var param in ctor.Parameters)
        {
            var matched = FindMatchingProperty(param.Name, props) >= 0;
            if (!matched && !param.HasExplicitDefaultValue)
            {
                return false;
            }
        }

        return true;
    }

    private static CtorParamGenModel[] BindConstructorParams(IMethodSymbol ctor, PropertyGenModel[] props)
    {
        var result = new CtorParamGenModel[ctor.Parameters.Length];
        for (var i = 0; i < ctor.Parameters.Length; i++)
        {
            var param = ctor.Parameters[i];
            var ord = FindMatchingProperty(param.Name, props);
            var typeFqn = param.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var defaultLiteral = param.HasExplicitDefaultValue
                ? FormatDefaultLiteral(param.ExplicitDefaultValue, typeFqn)
                : $"default({typeFqn})";
            result[i] = new CtorParamGenModel(ord, typeFqn, param.HasExplicitDefaultValue, defaultLiteral);
        }

        return result;
    }

    private static int FindMatchingProperty(string paramName, PropertyGenModel[] props)
    {
        for (var i = 0; i < props.Length; i++)
        {
            if (string.Equals(props[i].ClrName, paramName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(props[i].CanonicalName, paramName, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static ScalarKind ClassifyType(
        ITypeSymbol type,
        out char typeCode,
        out bool schemaNullable,
        out string enumUnderlyingFqn)
    {
        enumUnderlyingFqn = string.Empty;
        var isNullableValueType = false;
        var underlying = type;

        if (type is INamedTypeSymbol named
            && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && named.TypeArguments.Length == 1)
        {
            isNullableValueType = true;
            underlying = named.TypeArguments[0];
        }

        schemaNullable = isNullableValueType || !type.IsValueType;

        if (underlying is IArrayTypeSymbol arr && arr.ElementType.SpecialType == SpecialType.System_Byte)
        {
            typeCode = 'S';
            return ScalarKind.Bytes;
        }

        if (underlying.TypeKind == TypeKind.Enum)
        {
            typeCode = 'S';
            enumUnderlyingFqn = underlying.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return isNullableValueType ? ScalarKind.NullableEnum : ScalarKind.Enum;
        }

        if (TryClassifySpecialType(underlying.SpecialType, isNullableValueType, out var specialKind, out typeCode))
        {
            return specialKind;
        }

        return ClassifyKnownNamedType(underlying, isNullableValueType, out typeCode);
    }

    private static bool TryClassifySpecialType(
        SpecialType special,
        bool nullable,
        out ScalarKind kind,
        out char typeCode) =>
        TryClassifyIntegerSpecialType(special, nullable, out kind, out typeCode)
        || TryClassifyOtherSpecialType(special, nullable, out kind, out typeCode);

#pragma warning disable S3776 // Exhaustive integer SpecialType dispatch table.
    private static bool TryClassifyIntegerSpecialType(
        SpecialType special,
        bool nullable,
        out ScalarKind kind,
        out char typeCode)
#pragma warning restore S3776
    {
        typeCode = 'I';
        switch (special)
        {
            case SpecialType.System_Int32:
                kind = nullable ? ScalarKind.NullableInt32 : ScalarKind.Int32;
                return true;
            case SpecialType.System_Int64:
                kind = nullable ? ScalarKind.NullableInt64 : ScalarKind.Int64;
                return true;
            case SpecialType.System_Int16:
                kind = nullable ? ScalarKind.NullableInt16 : ScalarKind.Int16;
                return true;
            case SpecialType.System_Byte:
                kind = nullable ? ScalarKind.NullableByte : ScalarKind.Byte;
                return true;
            case SpecialType.System_SByte:
                kind = nullable ? ScalarKind.NullableSByte : ScalarKind.SByte;
                return true;
            case SpecialType.System_UInt32:
                kind = nullable ? ScalarKind.NullableUInt32 : ScalarKind.UInt32;
                return true;
            case SpecialType.System_UInt64:
                kind = nullable ? ScalarKind.NullableUInt64 : ScalarKind.UInt64;
                return true;
            case SpecialType.System_UInt16:
                kind = nullable ? ScalarKind.NullableUInt16 : ScalarKind.UInt16;
                return true;
            default:
                kind = ScalarKind.Unsupported;
                typeCode = 'S';
                return false;
        }
    }

    private static bool TryClassifyOtherSpecialType(
        SpecialType special,
        bool nullable,
        out ScalarKind kind,
        out char typeCode)
    {
        switch (special)
        {
            case SpecialType.System_String:
                kind = ScalarKind.String;
                typeCode = 'S';
                return true;
            case SpecialType.System_Decimal:
                kind = nullable ? ScalarKind.NullableDecimal : ScalarKind.Decimal;
                typeCode = 'D';
                return true;
            case SpecialType.System_Double:
                kind = nullable ? ScalarKind.NullableDouble : ScalarKind.Double;
                typeCode = 'F';
                return true;
            case SpecialType.System_Single:
                kind = nullable ? ScalarKind.NullableFloat : ScalarKind.Float;
                typeCode = 'F';
                return true;
            case SpecialType.System_Boolean:
                kind = nullable ? ScalarKind.NullableBool : ScalarKind.Bool;
                typeCode = 'B';
                return true;
            case SpecialType.System_DateTime:
                kind = nullable ? ScalarKind.NullableDateTime : ScalarKind.DateTime;
                typeCode = 'T';
                return true;
            case SpecialType.System_Char:
                kind = nullable ? ScalarKind.NullableChar : ScalarKind.Char;
                typeCode = 'S';
                return true;
            default:
                kind = ScalarKind.Unsupported;
                typeCode = 'S';
                return false;
        }
    }

    private static ScalarKind ClassifyKnownNamedType(ITypeSymbol type, bool nullable, out char typeCode)
    {
        var fullName = type.ToDisplayString();
        switch (fullName)
        {
            case "System.DateTimeOffset":
                typeCode = 'T';
                return nullable ? ScalarKind.NullableDateTimeOffset : ScalarKind.DateTimeOffset;
            case "System.DateOnly":
                typeCode = 'T';
                return nullable ? ScalarKind.NullableDateOnly : ScalarKind.DateOnly;
            case "System.TimeOnly":
                typeCode = 'S';
                return nullable ? ScalarKind.NullableTimeOnly : ScalarKind.TimeOnly;
            case "System.TimeSpan":
                typeCode = 'S';
                return nullable ? ScalarKind.NullableTimeSpan : ScalarKind.TimeSpan;
            case "System.Guid":
                typeCode = 'S';
                return nullable ? ScalarKind.NullableGuid : ScalarKind.Guid;
            case "System.Half":
                typeCode = 'F';
                return nullable ? ScalarKind.NullableHalf : ScalarKind.Half;
            case "Axon.Utf8String":
                typeCode = 'S';
                return nullable ? ScalarKind.NullableUtf8String : ScalarKind.Utf8String;
            case "System.Uri":
                typeCode = 'S';
                return ScalarKind.Uri;
            default:
                typeCode = 'S';
                return ScalarKind.Unsupported;
        }
    }

    private static bool IsNestedOrCollection(ITypeSymbol type)
    {
        if (type.SpecialType == SpecialType.System_Object)
        {
            return false;
        }

        if (type is IArrayTypeSymbol arr)
        {
            return arr.ElementType.SpecialType != SpecialType.System_Byte;
        }

        if (type is INamedTypeSymbol named)
        {
            if (named.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable))
            {
                return true;
            }

            return named.GetMembers()
                .OfType<IPropertySymbol>()
                .Any(p => !p.IsStatic && !p.IsIndexer && p.DeclaredAccessibility == Accessibility.Public && p.GetMethod is not null);
        }

        return false;
    }

    private static bool HasAttribute(ISymbol symbol, string metadataName) =>
        symbol.GetAttributes().Any(attr =>
            string.Equals(attr.AttributeClass?.ToDisplayString(), metadataName, StringComparison.Ordinal));

    private static string? GetCustomPropertyName(IPropertySymbol prop)
    {
        foreach (var attr in prop.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), AxonPropertyNameAttr, StringComparison.Ordinal)
                && attr.ConstructorArguments.Length == 1
                && attr.ConstructorArguments[0].Value is string name)
            {
                return name;
            }
        }

        return null;
    }

    private static int GetPropertyOrder(IPropertySymbol prop)
    {
        foreach (var attr in prop.GetAttributes())
        {
            if (string.Equals(attr.AttributeClass?.ToDisplayString(), AxonPropertyOrderAttr, StringComparison.Ordinal)
                && attr.ConstructorArguments.Length == 1
                && attr.ConstructorArguments[0].Value is int order)
            {
                return order;
            }
        }

        return 0;
    }

    private static bool HasPrivateOrProtectedAccessibility(INamedTypeSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility is not Accessibility.Public and not Accessibility.Internal)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsEffectivelyPublic(INamedTypeSymbol symbol)
    {
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            if (current.DeclaredAccessibility != Accessibility.Public)
            {
                return false;
            }
        }

        return true;
    }

    private static ContainingTypeGenModel[] CollectContainingTypes(INamedTypeSymbol symbol, out bool allPartial)
    {
        allPartial = true;
        var list = new List<ContainingTypeGenModel>();
        for (var current = symbol.ContainingType; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType || !IsDeclaredPartial(current))
            {
                allPartial = false;
            }

            list.Add(new ContainingTypeGenModel(GetTypeKeyword(current), current.Name));
        }

        list.Reverse();
        return list.ToArray();
    }

    private static bool IsDeclaredPartial(INamedTypeSymbol symbol)
    {
        foreach (var syntaxRef in symbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is TypeDeclarationSyntax decl
                && decl.Modifiers.Any(m => m.IsKind(SyntaxKind.PartialKeyword)))
            {
                return true;
            }
        }

        return false;
    }

    private static string GetTypeKeyword(INamedTypeSymbol symbol)
    {
        if (symbol.IsRecord)
        {
            return symbol.IsValueType ? "record struct" : "record";
        }

        return symbol.IsValueType ? "struct" : "class";
    }

    private static string BuildNestedTypePrefix(INamedTypeSymbol symbol)
    {
        var names = new List<string>();
        for (var current = symbol; current is not null; current = current.ContainingType)
        {
            names.Add(current.Name);
        }

        names.Reverse();
        return string.Join("_", names);
    }

    private static string SanitizeHintName(string name)
    {
        var sb = new StringBuilder(name.Length);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '_' ? c : '_');
        }

        return sb.ToString();
    }

    private static string FormatDefaultLiteral(object? value, string typeFqn)
    {
        if (value is null)
        {
            return $"default({typeFqn})";
        }

        return value switch
        {
            string s => SymbolDisplay.FormatLiteral(s, quote: true),
            char c => SymbolDisplay.FormatLiteral(c, quote: true),
            bool b => b ? "true" : "false",
            float flt => flt.ToString("R", CultureInfo.InvariantCulture) + "f",
            double dbl => dbl.ToString("R", CultureInfo.InvariantCulture) + "d",
            decimal dec => dec.ToString(CultureInfo.InvariantCulture) + "m",
            long l => l.ToString(CultureInfo.InvariantCulture) + "L",
            ulong ul => ul.ToString(CultureInfo.InvariantCulture) + "UL",
            uint ui => ui.ToString(CultureInfo.InvariantCulture) + "U",
            IFormattable fmt => $"({typeFqn}){fmt.ToString(null, CultureInfo.InvariantCulture)}",
            _ => $"default({typeFqn})",
        };
    }

    private static string ToCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name) || !char.IsUpper(name[0]))
        {
            return name;
        }

        var chars = name.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (i == 1 && !char.IsUpper(chars[i]))
            {
                break;
            }

            var hasNext = i + 1 < chars.Length;
            if (i > 0 && hasNext && !char.IsUpper(chars[i + 1]))
            {
                if (chars[i + 1] == '_')
                {
                    chars[i] = char.ToLowerInvariant(chars[i]);
                }

                break;
            }

            chars[i] = char.ToLowerInvariant(chars[i]);
        }

        return new string(chars);
    }

    private static string ToSnakeCase(string name)
    {
        var sb = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                var prevIsLowerOrDigit = i > 0 && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]));
                var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                if (i > 0 && (prevIsLowerOrDigit || (nextIsLower && name[i - 1] != '_')))
                {
                    sb.Append('_');
                }

                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}
