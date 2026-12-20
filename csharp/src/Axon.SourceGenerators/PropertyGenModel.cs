using System;

namespace Axon.SourceGenerators;

internal sealed class PropertyGenModel : IEquatable<PropertyGenModel>
{
#pragma warning disable S107 // Immutable incremental source-generator model carries all extracted property metadata.
    public PropertyGenModel(
        string clrName,
        string canonicalName,
        string camelName,
        string snakeName,
        ScalarKind kind,
        char typeCode,
        bool schemaNullable,
        string typeFqn,
        string enumUnderlyingFqn,
        bool canSetPublic,
        bool isInitOnly,
        bool isRequired)
#pragma warning restore S107
    {
        ClrName = clrName;
        CanonicalName = canonicalName;
        CamelName = camelName;
        SnakeName = snakeName;
        Kind = kind;
        TypeCode = typeCode;
        SchemaNullable = schemaNullable;
        TypeFqn = typeFqn;
        EnumUnderlyingFqn = enumUnderlyingFqn;
        CanSetPublic = canSetPublic;
        IsInitOnly = isInitOnly;
        IsRequired = isRequired;
    }

    public string ClrName { get; }

    public string CanonicalName { get; }

    public string CamelName { get; }

    public string SnakeName { get; }

    public ScalarKind Kind { get; }

    public char TypeCode { get; }

    public bool SchemaNullable { get; }

    public string TypeFqn { get; }

    public string EnumUnderlyingFqn { get; }

    public bool CanSetPublic { get; }

    public bool IsInitOnly { get; }

    public bool IsRequired { get; }

    public bool Equals(PropertyGenModel? other)
    {
        if (other is null)
        {
            return false;
        }

        return string.Equals(ClrName, other.ClrName, StringComparison.Ordinal)
            && string.Equals(CanonicalName, other.CanonicalName, StringComparison.Ordinal)
            && string.Equals(CamelName, other.CamelName, StringComparison.Ordinal)
            && string.Equals(SnakeName, other.SnakeName, StringComparison.Ordinal)
            && Kind == other.Kind
            && TypeCode == other.TypeCode
            && SchemaNullable == other.SchemaNullable
            && string.Equals(TypeFqn, other.TypeFqn, StringComparison.Ordinal)
            && string.Equals(EnumUnderlyingFqn, other.EnumUnderlyingFqn, StringComparison.Ordinal)
            && CanSetPublic == other.CanSetPublic
            && IsInitOnly == other.IsInitOnly
            && IsRequired == other.IsRequired;
    }

    public override bool Equals(object? obj) => obj is PropertyGenModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(ClrName);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(CanonicalName);
            hash = (hash * 31) + (int)Kind;
            hash = (hash * 31) + TypeCode;
            hash = (hash * 31) + (SchemaNullable ? 1 : 0);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(TypeFqn);
            return hash;
        }
    }
}
