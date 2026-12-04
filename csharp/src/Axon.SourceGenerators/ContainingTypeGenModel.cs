using System;

namespace Axon.SourceGenerators;

internal sealed class ContainingTypeGenModel : IEquatable<ContainingTypeGenModel>
{
    public ContainingTypeGenModel(string keyword, string name)
    {
        Keyword = keyword;
        Name = name;
    }

    public string Keyword { get; }

    public string Name { get; }

    public bool Equals(ContainingTypeGenModel? other) =>
        other is not null
        && string.Equals(Keyword, other.Keyword, StringComparison.Ordinal)
        && string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is ContainingTypeGenModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StringComparer.Ordinal.GetHashCode(Keyword) * 31) + StringComparer.Ordinal.GetHashCode(Name);
        }
    }
}
