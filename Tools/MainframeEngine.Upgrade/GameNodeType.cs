using System.Text;
using System.Text.Json;

namespace MainframeEngine.Upgrade;

/// <summary>What an exported property of a game's node becomes in its component.</summary>
public enum GameExportKind
{
    /// <summary>A field with the value that the scene has.</summary>
    Value,

    /// <summary>A path to a node, now the entity of that node.</summary>
    Entity,

    /// <summary>What a component cannot hold, such as a list. It is said, and left out.</summary>
    Unsupported,
}

/// <summary>An exported property that a game's node type declares.</summary>
/// <param name="Name">Its name, which the field has too.</param>
/// <param name="Kind">What becomes of it.</param>
public sealed record GameExport(string Name, GameExportKind Kind);

/// <summary>
/// A node type of a game, as its 1.x source declares it (<c>mfe upgrade --to 2.0</c>, docs/upgrade/2.0/converting.md). A scene node of this type is read as the engine's node that it derives
/// from, and its entity gets the component as well, one for each class of the game on the way up.
/// </summary>
public sealed class GameNodeType
{
    /// <summary>What scenes call it.</summary>
    public required string Name { get; init; }

    /// <summary>What the scene file calls its component; for one that <see cref="Draws"/>, its drawing.</summary>
    public required string Component { get; init; }

    /// <summary>The class of the game that it derives from; null when that is one of the engine's.</summary>
    public GameNodeType? Base { get; init; }

    /// <summary>The engine's class that it derives from, by its name.</summary>
    public required string EngineType { get; init; }

    /// <summary>The exported properties that it adds.</summary>
    public IReadOnlyList<GameExport> Exports { get; init; } = [];

    /// <summary>What its constructor sets, as a scene would say it. Scenes do not repeat it.</summary>
    public IReadOnlyDictionary<string, JsonElement> Defaults { get; init; } = new Dictionary<string, JsonElement>();

    /// <summary>It only draws: it becomes a <see cref="CanvasDrawing"/> that a <see cref="Ecs.Drawing"/> shows, and no component.</summary>
    public bool Draws { get; init; }

    /// <summary>The version that its scene entries have when nothing about them is old.</summary>
    public int Version { get; init; } = 1;

    /// <summary>This and the game's classes that it derives from, the base first.</summary>
    internal IEnumerable<GameNodeType> Line => Base is null ? [this] : Base.Line.Append(this);

    internal GameExport? Find(string property) => Line.SelectMany(static type => type.Exports).FirstOrDefault(export => export.Name == property);
}

/// <summary>A value that a scene gives an exported property of the game, with the resources of the file it is from.</summary>
internal readonly record struct GameValue(JsonElement Json, Dictionary<string, JsonElement> Resources);

/// <summary>The game whose scenes are read on this thread. Without one, its node types are not known.</summary>
internal sealed class GameTypes : IDisposable
{
    [ThreadStatic]
    private static GameTypes? s_current;

    private readonly Dictionary<string, GameNodeType> _types;
    private readonly GameTypes? _outer = s_current;

    public GameTypes(IEnumerable<GameNodeType> types)
    {
        _types = types.ToDictionary(static type => type.Name, StringComparer.Ordinal);
        s_current = this;
    }

    /// <summary>What <see cref="NodeScene"/> had to leave out.</summary>
    public SortedSet<string> Notes { get; } = new(StringComparer.Ordinal);

    public static GameTypes? Current => s_current;

    public GameNodeType? Find(string name) => _types.GetValueOrDefault(name);

    public void Dispose() => s_current = _outer;

    /// <summary>Splits what a scene says of a node into what the game's classes declare, which the node keeps, and the rest.</summary>
    public static JsonElement Take(Node node, JsonElement props, Dictionary<string, JsonElement> resources)
    {
        if (node.GameType is not { } type || props.ValueKind != JsonValueKind.Object)
            return props;
        using var rest = new MemoryStream();
        using (var json = new Utf8JsonWriter(rest))
        {
            json.WriteStartObject();
            foreach (var property in props.EnumerateObject())
            {
                if (type.Find(property.Name) is not null)
                    node.GameValues[property.Name] = new GameValue(property.Value, resources);
                else
                    property.WriteTo(json);
            }

            json.WriteEndObject();
        }

        using var document = JsonDocument.Parse(Encoding.UTF8.GetString(rest.ToArray()));
        return document.RootElement.Clone();
    }
}
