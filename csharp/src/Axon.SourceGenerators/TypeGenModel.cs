using System;

namespace Axon.SourceGenerators;

internal sealed class TypeGenModel : IEquatable<TypeGenModel>
{
#pragma warning disable S107 // Immutable incremental source-generator model carries all extracted type metadata.
    public TypeGenModel(
        string simpleName,
        string fqn,
        string ns,
        string hintName,
        string typeInfoClassName,
        string accessibility,
        string typeKeyword,
        bool isValueType,
        bool canEmitPartialProperty,
        bool hasParameterlessCtor,
        bool needsObjectInitializer,
        bool hasNestedProperties,
        int timestampPropertyIndex,
        EquatableArray<ContainingTypeGenModel> containingTypes,
        EquatableArray<PropertyGenModel> properties,
        EquatableArray<CtorParamGenModel> ctorParams)
#pragma warning restore S107
    {
        SimpleName = simpleName;
        Fqn = fqn;
        Namespace = ns;
        HintName = hintName;
        TypeInfoClassName = typeInfoClassName;
        Accessibility = accessibility;
        TypeKeyword = typeKeyword;
        IsValueType = isValueType;
        CanEmitPartialProperty = canEmitPartialProperty;
        HasParameterlessCtor = hasParameterlessCtor;
        NeedsObjectInitializer = needsObjectInitializer;
        HasNestedProperties = hasNestedProperties;
        TimestampPropertyIndex = timestampPropertyIndex;
        ContainingTypes = containingTypes;
        Properties = properties;
        CtorParams = ctorParams;
    }

    public string SimpleName { get; }

    public string Fqn { get; }

    public string Namespace { get; }

    public string HintName { get; }

    public string TypeInfoClassName { get; }

    public string Accessibility { get; }

    public string TypeKeyword { get; }

    public bool IsValueType { get; }

    public bool CanEmitPartialProperty { get; }

    public bool HasParameterlessCtor { get; }

    public bool NeedsObjectInitializer { get; }

    public bool HasNestedProperties { get; }

    public int TimestampPropertyIndex { get; }

    public EquatableArray<ContainingTypeGenModel> ContainingTypes { get; }

    public EquatableArray<PropertyGenModel> Properties { get; }

    public EquatableArray<CtorParamGenModel> CtorParams { get; }

    public string TypeInfoFqn =>
        string.IsNullOrEmpty(Namespace)
            ? $"global::{TypeInfoClassName}"
            : $"global::{Namespace}.{TypeInfoClassName}";

    public bool Equals(TypeGenModel? other)
    {
        if (other is null)
        {
            return false;
        }

        return string.Equals(Fqn, other.Fqn, StringComparison.Ordinal)
            && string.Equals(Namespace, other.Namespace, StringComparison.Ordinal)
            && string.Equals(TypeInfoClassName, other.TypeInfoClassName, StringComparison.Ordinal)
            && string.Equals(Accessibility, other.Accessibility, StringComparison.Ordinal)
            && string.Equals(TypeKeyword, other.TypeKeyword, StringComparison.Ordinal)
            && IsValueType == other.IsValueType
            && CanEmitPartialProperty == other.CanEmitPartialProperty
            && HasParameterlessCtor == other.HasParameterlessCtor
            && NeedsObjectInitializer == other.NeedsObjectInitializer
            && HasNestedProperties == other.HasNestedProperties
            && TimestampPropertyIndex == other.TimestampPropertyIndex
            && ContainingTypes.Equals(other.ContainingTypes)
            && Properties.Equals(other.Properties)
            && CtorParams.Equals(other.CtorParams);
    }

    public override bool Equals(object? obj) => obj is TypeGenModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(Fqn);
            hash = (hash * 31) + Properties.GetHashCode();
            hash = (hash * 31) + CtorParams.GetHashCode();
            return hash;
        }
    }
}
