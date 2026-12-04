using System.Text;

namespace Axon;

/// <summary>
/// Converts CLR property names according to an <see cref="AxonNamingPolicy"/>.
/// </summary>
public static class AxonNamingHelper
{
    /// <summary>
    /// Converts a property name using the specified naming policy.
    /// </summary>
    /// <param name="name">The CLR property name.</param>
    /// <param name="policy">The naming policy to apply.</param>
    /// <returns>The transformed field name.</returns>
    public static string ConvertName(string name, AxonNamingPolicy policy)
    {
        if (string.IsNullOrEmpty(name) || policy == AxonNamingPolicy.None)
        {
            return name;
        }

        return policy switch
        {
            AxonNamingPolicy.CamelCase => ToCamelCase(name),
            AxonNamingPolicy.SnakeCase => ToSnakeCase(name),
            _ => name,
        };
    }

    private static string ToCamelCase(string name)
    {
        if (!char.IsUpper(name[0]))
        {
            return name;
        }

        return string.Create(name.Length, name, static (chars, src) =>
        {
            src.AsSpan().CopyTo(chars);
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
        });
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
