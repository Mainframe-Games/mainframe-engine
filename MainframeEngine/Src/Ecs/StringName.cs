namespace MainframeEngine.Ecs;

/// <summary>
/// A name in a component, which cannot hold a string: of a bone, a clip, an event. A string converts to one, and two are compared as fast as numbers.
/// <c>default</c> is the empty name. It is the same in every world, but not from one run to the next.
/// </summary>
/// <remarks>Names stay in memory: it is for those a game knows, not for text it makes up as it runs.</remarks>
public readonly struct StringName : IEquatable<StringName>
{
    private static readonly Lock s_lock = new();
    private static readonly Dictionary<string, int> s_indices = new(StringComparer.Ordinal) { [""] = 0 };
    private static string[] s_names = [.. Enumerable.Repeat("", 64)]; // replaced when it grows
    private static int s_count = 1;

    private readonly int _index;

    private StringName(int index) => _index = index;

    /// <summary>The name.</summary>
    public string Value => Volatile.Read(ref s_names)[_index];

    /// <summary>Whether it is <c>default</c>.</summary>
    public bool IsEmpty => _index == 0;

    /// <summary>The name <paramref name="name"/>.</summary>
    /// <param name="name">Its text.</param>
    public static StringName Of(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        lock (s_lock)
        {
            if (s_indices.TryGetValue(name, out var known))
                return new StringName(known);
            var index = s_count++;
            if (index == s_names.Length)
            {
                var grown = new string[index * 2];
                Array.Fill(grown, "");
                s_names.CopyTo(grown, 0);
                Volatile.Write(ref s_names, grown);
            }

            s_names[index] = name;
            s_indices.Add(name, index);
            return new StringName(index);
        }
    }

    /// <inheritdoc cref="Of"/>
    public static implicit operator StringName(string name) => Of(name);

    /// <inheritdoc/>
    public bool Equals(StringName other) => _index == other._index;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is StringName other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => _index;

    /// <inheritdoc/>
    public override string ToString() => Value;

    /// <summary>The same name.</summary>
    public static bool operator ==(StringName left, StringName right) => left.Equals(right);

    /// <summary>Another name.</summary>
    public static bool operator !=(StringName left, StringName right) => !left.Equals(right);
}
