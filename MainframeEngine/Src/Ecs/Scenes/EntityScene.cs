using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>
/// A <c>.mfscene</c> file of entities (format 3, docs/assets/entity-scenes.md): a level, or one thing to spawn many of. Load it with
/// <c>ResourceLoader.Load&lt;EntityScene&gt;(path)</c>, then <see cref="Spawn"/> it once, or its <see cref="Prefab"/> any number of times.
/// Code that builds a level saves it with <see cref="FromWorld"/> and <see cref="Save"/>. A model (glTF, FBX, ...) loads as one too.
/// </summary>
public sealed class EntityScene : Resource
{
    /// <summary>The number of the file format. Files with a lower one hold the nodes of 1.x: <c>mfe scene upgrade</c> converts them.</summary>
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

    /// <summary>What a model was read as; null for a scene.</summary>
    internal ModelPart? Model { get; private set; }

    /// <summary>The parts of a <see cref="Model"/> by the numbers that their entities have in the prefab.</summary>
    internal IReadOnlyDictionary<ModelPart, int> ModelNumbers { get; private set; } = new Dictionary<ModelPart, int>();

    /// <summary>A model as entities.</summary>
    internal static EntityScene FromModel(ModelPart model)
    {
        var scene = model.ToEntities(out var numbers);
        (scene.Model, scene.ModelNumbers) = (model, numbers);
        return scene;
    }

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
        var spawned = new SceneEntities(this, entities, Order, Ids);
        Spawned?.Invoke(world, spawned);
        return spawned;
    }

    /// <summary>Raised by <see cref="Spawn"/>: hot reload (MainframeEngine.DevTools) follows what stands in the world.</summary>
    internal static event Action<World, SceneEntities>? Spawned;

    /// <summary>The scene as it is now, for when this one is given the content of a changed file (<see cref="Become"/>).</summary>
    internal EntityScene Before() => new()
    {
        ResourcePath = ResourcePath,
        _prefab = _prefab,
        Environment = Environment,
        Ids = Ids,
        Order = Order,
        Instances = Instances,
        Model = Model,
        ModelNumbers = ModelNumbers,
    };

    /// <summary>
    /// Takes the content of <paramref name="scene"/>, its file read again: whoever has this one spawns the new version from now on. The environment stays the object it is, since the
    /// world may show it; the caller changes it.
    /// </summary>
    internal void Become(EntityScene scene)
    {
        (_prefab, Ids, Order, Instances) = (scene._prefab, scene.Ids, scene.Order, scene.Instances);
        (Model, ModelNumbers) = (scene.Model, scene.ModelNumbers);
        if (Environment is null || scene.Environment is null)
            Environment = scene.Environment;
        var before = Dependencies;
        Dependencies = scene.Dependencies;
        before?.ReleaseExternal();
    }

    /// <summary>A scene with everything that is in <paramref name="world"/>.</summary>
    /// <param name="world">The world. Components of types without <see cref="ComponentAttribute"/> can be spawned again but not saved.</param>
    /// <param name="ids">Names for some of the entities: for <see cref="SceneEntities.Find"/>, and to read the file by.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="scenes">
    /// What <see cref="Spawn"/> gave for the scenes and models that stand in <paramref name="world"/>. The file refers to them, and says only what is different here. Without
    /// this, their entities are saved like all others.
    /// </param>
    /// <exception cref="ArgumentException">A name is not of a living entity, or a scene in <paramref name="scenes"/> has more than one entity without a parent.</exception>
    public static EntityScene FromWorld(
        World world, IReadOnlyDictionary<string, Entity>? ids = null, SceneEnvironment? environment = null, IEnumerable<SceneEntities>? scenes = null)
    {
        if (scenes is null)
            return FromWorld(world, ids, environment, [], out _);
        var names = new Dictionary<string, Entity>(ids ?? new Dictionary<string, Entity>(), StringComparer.Ordinal);
        var instances = new List<(EntityScene Scene, string? Id, Entity[] Entities)>();
        foreach (var it in scenes)
        {
            if (it.Scene is not { Prefab.HasRoot: true } scene)
                throw new ArgumentException($"'{it.Scene?.ResourcePath}' has more than one entity without a parent, so it cannot be part of another scene.", nameof(scenes));
            var root = it.Numbered[scene.Prefab.Root];
            var id = ids?.FirstOrDefault(pair => pair.Value == root).Key;
            if (id is not null)
            {
                foreach (var (name, number) in scene.Ids)
                    names.TryAdd($"{id}/{name}", it.Numbered[number]);
            }

            instances.Add((scene, id, it.Numbered));
        }

        return FromWorld(world, names, environment, instances, out _);
    }

    internal static EntityScene FromWorld(
        World world, IReadOnlyDictionary<string, Entity>? ids, SceneEnvironment? environment, List<(EntityScene Scene, string? Id, Entity[] Entities)> instances, out Dictionary<Entity, int> numbers)
    {
        ArgumentNullException.ThrowIfNull(world);
        var scene = new EntityScene { Environment = environment };
        scene._prefab = Prefab.Capture(world, out numbers);
        scene.MarkNetworked(0);
        scene.AddInstances(instances, numbers);
        scene.Order = [.. numbers.OrderBy(static pair => pair.Key.Index).Select(static pair => pair.Value)];
        foreach (var (id, entity) in ids ?? new Dictionary<string, Entity>())
            scene.Ids.Add(id, numbers.TryGetValue(entity, out var number) ? number : throw new ArgumentException($"'{id}' is not alive in the world.", nameof(ids)));
        return scene;
    }

    /// <summary>A scene of some entities of a world, without names.</summary>
    internal static EntityScene FromEntities(World world, List<Entity> entities)
    {
        var scene = new EntityScene { _prefab = Prefab.Capture(world, entities) };
        scene.MarkNetworked(0);
        scene.Order = [.. Enumerable.Range(0, entities.Count)];
        return scene;
    }

    /// <summary>Tells its networked entities that they are of the scene that peers know by <paramref name="hash"/>, and which of its they are.</summary>
    /// <param name="hash">0 for none: a level's are found by their number in it.</param>
    /// <returns>Their numbers in the prefab, the root's first.</returns>
    /// <exception cref="ArgumentException">There is a hash, and the root is not networked.</exception>
    internal int[] MarkNetworked(uint hash)
    {
        var numbers = new List<int>();
        foreach (var part in Prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<Networked>.Id) >= 0)
                numbers.AddRange(Enumerable.Range(part.First, part.Count));
        }

        if (hash != 0)
        {
            if (!numbers.Remove(Prefab.Root))
                throw new ArgumentException($"The root of '{ResourcePath}' has no Networked component, so the scene cannot be spawned on other peers.");
            numbers.Sort();
            numbers.Insert(0, Prefab.Root);
        }

        foreach (var part in Prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<Networked>.Id) is not (>= 0 and var column))
                continue;
            var rows = MemoryMarshal.Cast<byte, Networked>(part.Columns[column]);
            for (var row = 0; row < rows.Length; row++)
                (rows[row].Slot, rows[row].Id, rows[row].Scene, rows[row].Part) = (0, 0, hash, hash == 0 ? 0 : numbers.IndexOf(part.First + row));
        }

        return [.. numbers];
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
        Terrains.Save(Prefab, projectPath);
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
        if (number < Format)
            throw new InvalidDataException($"'{source}' is a scene of nodes (format {number}). Convert it with: mfe scene upgrade {source}");
        if (number > Format)
            throw new InvalidDataException($"'{source}' has format {number}; this engine reads {Format}. Update the engine.");

        using var world = new World();
        var reader = new EntitySceneReader(world, root, source);
        Dependencies = reader.Resources;
        reader.Read();
        Uid = root.TryGetProperty("uid", out var uid) ? uid.GetString() : null;
        Environment = reader.Environment;
        _prefab = Prefab.Capture(world, out var numbers);
        MarkNetworked(0); // those of a scene in it are of this one now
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
    private Entity[] _entities; // in the order of the file
    private Entity[] _numbered; // by number in the prefab, as the names have them
    private Dictionary<string, int> _ids;
    private Dictionary<Entity, string>? _names; // once somebody asks

    internal SceneEntities(EntityScene? scene, Entity[] numbered, int[] order, Dictionary<string, int> ids)
    {
        Scene = scene;
        _numbered = numbered;
        _entities = Array.ConvertAll(order, number => numbered[number]);
        _ids = ids;
    }

    /// <summary>Those of no scene: what the world resource is while no scene of entities is current.</summary>
    internal static SceneEntities None { get; } = new(null, [], [], []);

    /// <summary>What they were made from.</summary>
    internal EntityScene? Scene { get; }

    /// <summary>
    /// The file they are from (<c>Assets/Scenes/town.mfscene</c>): in the world's resource, what tells a system which scene is current. Null for a scene that was built in code, and while there
    /// is none.
    /// </summary>
    public string? Path => Scene?.ResourcePath;

    internal Entity[] Numbered => _numbered;

    /// <summary>The scene has other content now (<see cref="EntityScene.Become"/>), and these are its entities.</summary>
    internal void Update(Entity[] numbered)
    {
        _numbered = numbered;
        _entities = Array.ConvertAll(Scene!.Order, number => numbered[number]);
        _ids = Scene.Ids;
        _names = null;
    }

    /// <summary>All of them, in the order of the file. Some may have been despawned since.</summary>
    public ReadOnlySpan<Entity> All => _entities;

    /// <summary>The entity that the file calls <paramref name="id"/>; one in a scene within the scene is <c>lamp/bulb</c>.</summary>
    /// <exception cref="KeyNotFoundException">There is none.</exception>
    public Entity this[string id] => Find(id) is { IsNull: false } entity
        ? entity
        : throw new KeyNotFoundException($"The scene has no entity '{id}'. It has: {string.Join(", ", _ids.Keys)}.");

    /// <summary>The entity that the file calls <paramref name="id"/>, or <see cref="Entity.Null"/>.</summary>
    public Entity Find(string id) => _ids.TryGetValue(id, out var number) ? _numbered[number] : default;

    /// <summary>What the file calls <paramref name="entity"/>; empty for one that is not of this scene.</summary>
    public string NameOf(Entity entity)
    {
        if (_names is null)
        {
            _names = [];
            foreach (var (id, number) in _ids)
                _names[_numbered[number]] = id;
        }

        return _names.GetValueOrDefault(entity, "");
    }

    /// <summary>Despawns what is left of them, with everything attached.</summary>
    public void Despawn(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        world.Hierarchy.Despawn(_entities);
    }
}
