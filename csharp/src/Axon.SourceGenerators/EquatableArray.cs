using System;
using System.Collections.Generic;

namespace Axon.SourceGenerators;

internal readonly struct EquatableArray<T> : IEquatable<EquatableArray<T>>
    where T : IEquatable<T>
{
    private readonly T[]? _array;

    public EquatableArray(T[] array)
    {
        _array = array;
    }

    public int Length => _array?.Length ?? 0;

    public T this[int index] => _array![index];

    public bool Equals(EquatableArray<T> other)
    {
        var a = _array;
        var b = other._array;
        if (ReferenceEquals(a, b))
        {
            return true;
        }

        if (a is null || b is null || a.Length != b.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Length; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);

    public override int GetHashCode()
    {
        var a = _array;
        if (a is null)
        {
            return 0;
        }

        unchecked
        {
            var hash = 17;
            for (var i = 0; i < a.Length; i++)
            {
                hash = (hash * 31) + (a[i]?.GetHashCode() ?? 0);
            }

            return hash;
        }
    }
}
