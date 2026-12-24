using System.Text.Json;

namespace MainframeEngine.Upgrade;

/// <summary>
/// A node of a 1.x scene: its type, its name, what is under it, and its exported properties with the defaults that they had. It does nothing.
/// The types that derive from this are named as in the engine they come from, and their properties as in its scene files.
/// </summary>
public partial class Node
{
    private readonly List<Node> _children = [];
    private readonly List<string> _groups = [];
    private string _name = "";

    /// <summary>Its name, unique among those next to it. Characters that mean something in a <see cref="NodePath"/> become <c>_</c>.</summary>
    public string Name
    {
        get => _name;
        set => _name = NodeNames.Unique(NodeNames.Sanitize(value ?? ""), GetType().Name, Parent?._children.Where(other => other != this).Select(static other => other._name));
    }

    /// <summary>The node it is under.</summary>
    public Node? Parent { get; private set; }

    /// <summary>The nodes under it.</summary>
    public IReadOnlyList<Node> Children => _children;

    /// <summary>The scene or model that this is an instance of; null for a node that the scene itself has.</summary>
    public string? SceneFilePath { get; internal set; }

    /// <summary>The groups that the scene puts it in.</summary>
    public IReadOnlyList<string> Groups => _groups;

    /// <summary>The signals of it that the scene connects, and the methods they call.</summary>
    internal List<(string Signal, string Method)> Connections { get; } = [];

    /// <summary>The class of the game that it is of; null for one of the engine's.</summary>
    internal GameNodeType? GameType { get; set; }

    /// <summary>What the scene gives the properties that the game's classes declare.</summary>
    internal Dictionary<string, GameValue> GameValues { get; } = new(StringComparer.Ordinal);

    /// <summary>Puts <paramref name="child"/> under this.</summary>
    public void AddChild(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child.Parent is not null)
            throw new InvalidOperationException($"'{child.Name}' is under '{child.Parent.Name}' already.");
        child.Parent = this;
        _children.Add(child);
        child.Name = child._name;
    }

    /// <summary>Takes <paramref name="child"/> out.</summary>
    public void RemoveChild(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (_children.Remove(child))
            child.Parent = null;
    }

    /// <summary>Puts it in a group.</summary>
    public void AddToGroup(string group) => _groups.Add(group);

    /// <summary>The node at <paramref name="path"/>, from here; null without. <c>%Name</c> is the one with that name in the scene that has <see cref="UniqueNameInOwner"/>.</summary>
    public Node? GetNodeOrNull(NodePath path)
    {
        if (path.IsEmpty || path.IsAbsolute)
            return null;
        var at = this;
        foreach (var name in path.GetNames())
        {
            at = name switch
            {
                "." => at,
                ".." => at.Parent,
                ['%', .. var unique] => at.Top.Below().FirstOrDefault(node => node.UniqueNameInOwner && node._name == unique),
                _ => at._children.Find(child => child._name == name),
            };
            if (at is null)
                return null;
        }

        return at;
    }

    /// <summary><see cref="GetNodeOrNull(NodePath)"/> for a type.</summary>
    public T? GetNodeOrNull<T>(NodePath path)
        where T : Node => GetNodeOrNull(path) as T;

    /// <summary>The path from here to <paramref name="node"/>, which is in the same scene.</summary>
    public NodePath GetPathTo(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (node == this)
            return ".";
        var above = new List<Node>();
        for (var at = this; at is not null; at = at.Parent)
            above.Add(at);
        var names = new List<string>();
        for (var at = node; at is not null; at = at.Parent)
        {
            if (above.IndexOf(at) is >= 0 and var up)
                return string.Join('/', Enumerable.Repeat("..", up).Concat(names));
            names.Insert(0, at._name);
        }

        throw new InvalidOperationException($"'{Name}' and '{node.Name}' are not in the same scene.");
    }

    private Node Top => Parent?.Top ?? this;

    private IEnumerable<Node> Below() => _children.SelectMany(static child => child.Below().Prepend(child));
}

/// <summary>A node whose type is not known: one of the game's.</summary>
public sealed partial class MissingNode
{
    /// <summary>The type that the scene names.</summary>
    public string OriginalType { get; init; } = "";

    /// <summary>Its properties as they are in the file.</summary>
    public JsonElement RawProperties { get; init; }
}
