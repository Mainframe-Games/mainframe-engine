using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// A <c>.mfscene</c> file of entities (format 3, docs/assets/entity-scenes.md): a level, or one thing to spawn many of. Load it with
/// <c>ResourceLoader.Load&lt;EntityScene&gt;(path)</c>, then <see cref="Spawn"/> it once, or its <see cref="Prefab"/> any number of times.
/// Code that builds a level saves it with <see cref="FromWorld"/> and <see cref="Save"/>.
/// </summary>
public sealed class EntityScene : Resource
{
    /// <summary>The number of the file format. Lower ones hold nodes: <see cref="PackedScene"/>.</summary>
    public const int Format = 3;

    private Prefab? _prefab;

    /// <summary>Its entities.</summary>
    public Prefab Prefab => _prefab ?? throw new InvalidOperationException("The EntityScene is empty: load one, or make it with FromWorld.");

    /// <summary>How the world looks with it (sky, light, fog); null for a scene that leaves that alone.</summary>
    public SceneEnvironment? Environment { get; private set; }

    /// <summary>The names of its entities, and their numbers in the prefab. Those of a scene in it are called <c>lamp/bulb</c>.</summary>
    internal Dictionary<string, int> Ids { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>The numbers of the entities in the order of the file.</summary>
    internal int[] Order { get; private set; } = [];

    /// <summary>The scenes and models in it, which its file refers to.</summary>
    internal List<SceneInstance> Instances { get; private set; } = [];

    /// <summary>The model that this is the entities of, for one that was not read from a <c>.mfscene</c>.</summary>
    internal PackedScene? Model { get; set; }

    /// <summary>
    /// Creates its entities in <paramref name="world"/>, which also gets the <see cref="Environment"/>, if it has one, as its <see cref="SceneEnvironment"/>
    /// resource.
    /// </summary>
    /// <returns>The entities.</returns>
    public SceneEntities Spawn(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var entities = new Entity[Prefab.Count];
        world.Spawn(Prefab, entities);
        if (Environment is { } environment)
            world.SetResource(environment);
        return new SceneEntities(entities, Order, Ids);
    }

    /// <summary>A scene with everything that is in <paramref name="world"/>.</summary>
    /// <param name="world">The world. Components of types without <see cref="ComponentAttribute"/> can be spawned again but not saved.</param>
    /// <param name="ids">Names for some of the entities: for <see cref="SceneEntities.Find"/>, and to read the file by.</param>
    /// <param name="environment">The environment.</param>
    public static EntityScene FromWorld(World world, IReadOnlyDictionary<string, Entity>? ids = null, SceneEnvironment? environment = null) =>
        FromWorld(world, ids, environment, [], out _);

    internal static EntityScene FromWorld(
        World world, IReadOnlyDictionary<string, Entity>? ids, SceneEnvironment? environment, List<(EntityScene Scene, string? Id, Entity[] Entities)> instances, out Dictionary<Entity, int> numbers)
    {
        ArgumentNullException.ThrowIfNull(world);
        var scene = new EntityScene { Environment = environment };
        scene._prefab = Prefab.Capture(world, out numbers);
        scene.AddInstances(instances, numbers);
        scene.Order = [.. numbers.OrderBy(static pair => pair.Key.Index).Select(static pair => pair.Value)];
        foreach (var (id, entity) in ids ?? new Dictionary<string, Entity>())
            scene.Ids.Add(id, numbers.TryGetValue(entity, out var number) ? number : throw new ArgumentException($"'{id}' is not alive in the world.", nameof(ids)));
        return scene;
    }

    /// <summary>The scene as a file.</summary>
    /// <param name="uid">Its UID; null leaves it out.</param>
    public byte[] ToJson(string? uid = null) => new SceneWriter().WriteEntities(this, uid);

    /// <summary>Writes the scene to a <c>.mfscene</c> file. One that is there keeps its UID.</summary>
    /// <param name="path">A path in the project (<c>Assets/...</c>), or an absolute one.</param>
    /// <returns>Its UID.</returns>
    public string Save(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (Model is not null)
            throw new InvalidOperationException($"'{ResourcePath}' is a model. Spawn it, and save the world it is in with FromWorld.");
        if (!FileExtensions.Matches(path, SceneFormat.SceneExtension))
            throw new ArgumentException($"Scenes are saved as {SceneFormat.SceneExtension}, not '{path}'.", nameof(path));
        var assets = AssetDatabase.Current;
        var full = assets.ToAbsolutePath(path);
        var projectPath = assets.ToProjectPath(full);
        var uid = Uid ?? ResourceSaver.ExistingUid(full, projectPath) ?? AssetUid.Generate(AssetUid.ScenePrefix);
        ResourceSaver.WriteAtomically(full, ToJson(uid));
        assets.Register(uid, projectPath);
        Uid = uid;
        ResourcePath = projectPath;
        ResourceLoader.Register(this);
        return uid;
    }

    /// <summary>Reads a scene from the JSON of a file.</summary>
    /// <param name="json">The JSON.</param>
    /// <param name="source">What messages call it.</param>
    public static EntityScene Parse(ReadOnlyMemory<byte> json, string source = "scene")
    {
        var scene = new EntityScene();
        scene.SetContent(json, source);
        return scene;
    }

    /// <summary>Whether a <c>.mfscene</c> file holds entities, and not nodes.</summary>
    internal static bool IsEntityScene(ReadOnlySpan<byte> json)
    {
        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isFormat = reader.ValueTextEquals("format"u8);
                reader.Read();
                if (isFormat)
                    return reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var format) && format >= Format;
                reader.Skip();
            }
        }
        catch (JsonException)
        {
            // Whoever reads the file says what is wrong with it.
        }

        return false;
    }

    internal void SetContent(ReadOnlyMemory<byte> json, string source)
    {
        JsonElement root;
        using (var document = JsonDocument.Parse(json, SceneFormat.ReadOptions))
            root = document.RootElement.Clone();
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format) || !format.TryGetInt32(out var number))
            throw new InvalidDataException($"'{source}' is not a scene file (expected an object with a \"format\").");
        if (number != Format)
            throw new InvalidDataException($"'{source}' has format {number}; scenes of entities have format {Format}.{(number > Format ? " Update the engine." : "")}");

        using var world = new World();
        var reader = new EntitySceneReader(world, root, source);
        Dependencies = reader.Resources;
        reader.Read();
        Uid = root.TryGetProperty("uid", out var uid) ? uid.GetString() : null;
        Environment = reader.Environment;
        _prefab = Prefab.Capture(world, out var numbers);
        Order = [.. reader.Entities.Select(entity => numbers[entity])];
        Ids = reader.Ids.ToDictionary(static pair => pair.Key, pair => numbers[pair.Value], StringComparer.Ordinal);
        Instances = [];
        AddInstances(reader.Instances, numbers);
    }

    private void AddInstances(List<(EntityScene Scene, string? Id, Entity[] Entities)> instances, Dictionary<Entity, int> numbers)
    {
        foreach (var (scene, id, entities) in instances)
            Instances.Add(new SceneInstance(scene, id, Array.ConvertAll(entities, entity => numbers[entity])));
    }
}

/// <summary>A scene or model within a scene.</summary>
/// <param name="Scene">What stands there.</param>
/// <param name="Id">What the file calls it.</param>
/// <param name="Numbers">The numbers of its entities in the outer prefab, by those in its own.</param>
internal sealed record SceneInstance(EntityScene Scene, string? Id, int[] Numbers);

/// <summary>The entities that <see cref="EntityScene.Spawn"/> made.</summary>
public sealed class SceneEntities
{
    private readonly Entity[] _entities; // in the order of the file
    private readonly Entity[] _numbered; // by number in the prefab, as the names have them
    private readonly Dictionary<string, int> _ids;

    internal SceneEntities(Entity[] numbered, int[] order, Dictionary<string, int> ids)
    {
        _numbered = numbered;
        _entities = Array.ConvertAll(order, number => numbered[number]);
        _ids = ids;
    }

    /// <summary>Those of no scene: what the world resource is while no scene of entities is current.</summary>
    internal static SceneEntities None { get; } = new([], [], []);

    /// <summary>All of them, in the order of the file. Some may have been despawned since.</summary>
    public ReadOnlySpan<Entity> All => _entities;

    /// <summary>The entity that the file calls <paramref name="id"/>; one in a scene within the scene is <c>lamp/bulb</c>.</summary>
    /// <exception cref="KeyNotFoundException">There is none.</exception>
    public Entity this[string id] => Find(id) is { IsNull: false } entity
        ? entity
        : throw new KeyNotFoundException($"The scene has no entity '{id}'. It has: {string.Join(", ", _ids.Keys)}.");

    /// <summary>The entity that the file calls <paramref name="id"/>, or <see cref="Entity.Null"/>.</summary>
    public Entity Find(string id) => _ids.TryGetValue(id, out var number) ? _numbered[number] : default;

    /// <summary>Despawns what is left of them, with everything attached.</summary>
    public void Despawn(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        world.Hierarchy.Despawn(_entities);
    }
}
