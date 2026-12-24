using System.Globalization;

namespace MainframeEngine;

/// <summary>The rules for the names of what is under each other, in models and in 1.x scenes: unique under the same parent, and fit for a <see cref="NodePath"/>.</summary>
internal static class NodeNames
{
    /// <summary><paramref name="name"/> with <c>_</c> for each character that means something in a path.</summary>
    public static string Sanitize(string name) => name is "." or ".."
        ? "_"
        : string.Create(name.Length, name, static (span, source) =>
        {
            for (var i = 0; i < source.Length; i++)
                span[i] = source[i] is '/' or ':' or '@' or '%' or '"' ? '_' : source[i];
        });

    /// <summary><paramref name="name"/>, counted up if one of <paramref name="others"/> has it: "Box" to "Box2", "Box2" to "Box3".</summary>
    /// <param name="name">The name.</param>
    /// <param name="fallback">What an empty one is called.</param>
    /// <param name="others">The names next to it; null for what is under nothing, which can have any.</param>
    public static string Unique(string name, string fallback, IEnumerable<string>? others)
    {
        if (others is null)
            return name;
        if (name.Length == 0)
            name = fallback;
        var taken = others.ToHashSet(StringComparer.Ordinal);
        if (!taken.Contains(name))
            return name;
        var stem = name.AsSpan().TrimEnd("0123456789").ToString();
        var next = stem.Length < name.Length && int.TryParse(name.AsSpan(stem.Length), out var number) && number < int.MaxValue ? number + 1 : 2;
        while (taken.Contains(stem + next.ToString(CultureInfo.InvariantCulture)))
            next++;
        return stem + next.ToString(CultureInfo.InvariantCulture);
    }
}
