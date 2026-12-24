namespace MainframeEngine;

/// <summary>
/// A path to something by the names on the way to it, as in Godot: what a track of an <see cref="Animation"/> animates
/// (<c>"Door/Hinge:rotation"</c>, <c>"%Skeleton:Hips"</c>). A clip that plays on an entity finds the entity with it.
/// </summary>
public readonly struct NodePath : IEquatable<NodePath>
{
    private readonly string? _path;

    public NodePath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        _path = path;
    }

    public static NodePath Empty => default;

    public string Path => _path ?? string.Empty;

    public bool IsEmpty => string.IsNullOrEmpty(_path);

    public bool IsAbsolute => _path is { Length: > 0 } p && p[0] == '/';

    /// <summary>The names in it (allocates; for tooling, not per-frame lookups).</summary>
    public string[] GetNames() => Path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    public static implicit operator NodePath(string path) => new(path);

    public static NodePath FromString(string path) => new(path);

    public override string ToString() => Path;

    public bool Equals(NodePath other) => string.Equals(Path, other.Path, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is NodePath other && Equals(other);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Path);

    public static bool operator ==(NodePath left, NodePath right) => left.Equals(right);

    public static bool operator !=(NodePath left, NodePath right) => !left.Equals(right);
}
