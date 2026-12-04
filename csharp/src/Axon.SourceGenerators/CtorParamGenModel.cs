using System;

namespace Axon.SourceGenerators;

internal sealed class CtorParamGenModel : IEquatable<CtorParamGenModel>
{
    public CtorParamGenModel(int propertyOrdinal, string typeFqn, bool hasExplicitDefault, string defaultLiteral)
    {
        PropertyOrdinal = propertyOrdinal;
        TypeFqn = typeFqn;
        HasExplicitDefault = hasExplicitDefault;
        DefaultLiteral = defaultLiteral;
    }

    public int PropertyOrdinal { get; }

    public string TypeFqn { get; }

    public bool HasExplicitDefault { get; }

    public string DefaultLiteral { get; }

    public bool Equals(CtorParamGenModel? other) =>
        other is not null
        && PropertyOrdinal == other.PropertyOrdinal
        && string.Equals(TypeFqn, other.TypeFqn, StringComparison.Ordinal)
        && HasExplicitDefault == other.HasExplicitDefault
        && string.Equals(DefaultLiteral, other.DefaultLiteral, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is CtorParamGenModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = 17;
            hash = (hash * 31) + PropertyOrdinal;
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(TypeFqn);
            hash = (hash * 31) + (HasExplicitDefault ? 1 : 0);
            return hash;
        }
    }
}
