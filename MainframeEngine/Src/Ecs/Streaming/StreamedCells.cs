using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// A world in square cells, each a scene file of its own that is in memory only while a <see cref="StreamingSource"/> is near (docs/engine/world-streaming.md). The
/// cell files are in a folder beside the <c>.mfres</c> of this: <c>city.mfres</c> has <c>city.cells/3_-2.mfscene</c>. <see cref="Split(World, string, float, Func{World, Entity, bool}?, float)"/>
/// makes both from a level.
/// </summary>
public sealed class StreamedCells : Resource
{
    private float _cellSize = 128f;
    private Vector2I[] _cells = [];
    private HashSet<Vector2I>? _present;
    private Vector2I[] _farCells = [];
    private HashSet<Vector2I>? _presentFar;

    /// <summary>The edge of a cell in metres. Cell (0, 0) is around the origin of the world.</summary>
    [Export]
    public float CellSize
    {
        get => Land?.TileMeters ?? _cellSize;
        set
        {
            if (!(value >= 1f) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "A cell is at least a metre wide.");
            _cellSize = value;
        }
    }

    /// <summary>The cells that have a file, by where they are along X and Z.</summary>
    [Export]
    public Vector2I[] Cells
    {
        get => _cells;
        set => (_cells, _present) = (value ?? [], null);
    }

    /// <summary>The cells that have a stand-in, which is drawn while the cell itself is not loaded (docs/engine/world-streaming.md#far-cells).</summary>
    [Export]
    public Vector2I[] FarCells
    {
        get => _farCells;
        set => (_farCells, _presentFar) = (value ?? [], null);
    }

    /// <summary>
    /// A generated land whose tiles are the ground of the cells (docs/worlds/terrain-worlds.md): they are made when the cells load. The cells are then as large as its tiles, and
    /// <see cref="Cells"/> has only those with something of their own in a file.
    /// </summary>
    [Export]
    public TerrainWorld? Land { get; set; }

    internal bool HasFar(Vector2I cell) => Land?.Has(cell) == true || HasFarFile(cell);

    internal bool HasFarFile(Vector2I cell) => (_presentFar ??= [.. _farCells]).Contains(cell);

    /// <summary>Whether there is anything in a cell.</summary>
    public bool Has(Vector2I cell) => Land?.Has(cell) == true || HasFile(cell);

    internal bool HasFile(Vector2I cell) => (_present ??= [.. _cells]).Contains(cell);

    /// <summary>The cell a position is in.</summary>
    public Vector2I CellAt(WorldPosition position)
    {
        var (x, z) = Metres(position);
        return CellAt(x, z);
    }

    internal Vector2I CellAt(double x, double z) => new((int)Math.Floor((x / CellSize) + 0.5), (int)Math.Floor((z / CellSize) + 0.5));

    /// <summary>The file of a cell, whether there is one or not.</summary>
    public string PathOf(Vector2I cell) => $"{FolderOf(ResourcePath ?? throw new InvalidOperationException("Cells that are not from a file have none."))}/{cell.X}_{cell.Y}{FileExtensions.Scene}";

    /// <summary>The file of a cell's stand-in, whether there is one or not.</summary>
    public string FarPathOf(Vector2I cell) => $"{FolderOf(ResourcePath ?? throw new InvalidOperationException("Cells that are not from a file have none."))}/far/{cell.X}_{cell.Y}{FileExtensions.Scene}";

    /// <summary>Metres between a position and the nearest point of a cell; 0 inside it. Height does not count.</summary>
    internal double Distance(Vector2I cell, (double X, double Z) position)
    {
        var size = CellSize;
        var x = Math.Max(0.0, Math.Abs(position.X - (cell.X * (double)size)) - (size / 2.0));
        var z = Math.Max(0.0, Math.Abs(position.Z - (cell.Y * (double)size)) - (size / 2.0));
        return Math.Sqrt((x * x) + (z * z));
    }

    internal static (double X, double Z) Metres(WorldPosition position) =>
        ((position.Cell.X * (double)WorldCell.Size) + position.Offset.X, (position.Cell.Z * (double)WorldCell.Size) + position.Offset.Z);

    private static string FolderOf(string path) => path[..^FileExtensions.Resource.Length] + ".cells";

    /// <summary>
    /// Takes the entities with a place out of a world, writes them to a file for each cell they are in, and leaves one entity with a <see cref="StreamedWorld"/> that brings them
    /// back. An entity goes where the one without a parent that it hangs from is, and with those that refer to it. A mesh or material that several cells use gets a file of its own, so that they share it.
    /// What stays: cameras, suns, <see cref="StreamingSource"/>s, and what <paramref name="stays"/> says, with everything attached to them. Save the world afterwards, with
    /// <see cref="EntityScene.FromWorld(World, IReadOnlyDictionary{string, Entity}?, SceneEnvironment?, IEnumerable{SceneEntities}?)"/>.
    /// </summary>
    /// <param name="world">The world of the level.</param>
    /// <param name="path">The <c>.mfres</c> file to write (<c>Assets/Worlds/city.mfres</c>). The folder of its cells is written anew.</param>
    /// <param name="cellSize">The edge of a cell in metres.</param>
    /// <param name="stays">Says of an entity without a parent whether it stays in the level: for what is larger than a cell, or always needed.</param>
    /// <param name="farDetail">
    /// What is smaller than this many metres is lost in the stand-in that is drawn for a cell that is not loaded (docs/engine/world-streaming.md#far-cells). 0 makes no stand-ins.
    /// </param>
    /// <returns>The cells.</returns>
    public static StreamedCells Split(World world, string path, float cellSize = 128f, Func<World, Entity, bool>? stays = null, float farDetail = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (!FileExtensions.Matches(path, FileExtensions.Resource))
            throw new ArgumentException($"The cells are saved as {FileExtensions.Resource}, not '{path}'.", nameof(path));
        if (!(farDetail >= 0f) || !float.IsFinite(farDetail))
            throw new ArgumentOutOfRangeException(nameof(farDetail), farDetail, "The detail is in metres, or 0 for no stand-ins.");
        var result = new StreamedCells { CellSize = cellSize };

        var groups = EntityGroups.Of(world);
        var byCell = new SortedDictionary<(int X, int Z), List<Entity>>();
        foreach (var group in groups)
        {
            var leader = group.Find(entity => world.Has<LocalTransform>(entity) && !world.Has<Parent>(entity));
            if (leader.IsNull || group.Exists(Stays))
                continue;
            var place = world.Read<LocalTransform>(leader).Translation;
            if (world.TryGet<Terrain>(leader, out var terrain) && terrain.Data.Value is { } ground) // it stands at its corner
                place += new Vector3(ground.SizeMeters / 2f, 0f, ground.SizeMeters / 2f);
            var cell = result.CellAt(new WorldPosition(world.TryGet<WorldCell>(leader, out var at) ? at : default, place));
            if (!byCell.TryGetValue((cell.X, cell.Y), out var entities))
                byCell.Add((cell.X, cell.Y), entities = []);
            entities.AddRange(group);
        }

        var assets = AssetDatabase.Current;
        var projectPath = assets.ToProjectPath(assets.ToAbsolutePath(path));
        var folder = FolderOf(projectPath);
        DeleteOld(assets.ToAbsolutePath(folder), "*" + FileExtensions.Scene);
        if (Directory.Exists(assets.ToAbsolutePath(folder))) // disk-io: the files about to be written anew
        {
            foreach (var terrain in Directory.GetDirectories(assets.ToAbsolutePath(folder), "*_terrain")) // disk-io: as above
                DeleteUnlessUsed(world, assets, terrain);
        }

        DeleteOld(assets.ToAbsolutePath(folder + "/far"), "*" + FileExtensions.Scene);
        DeleteOld(assets.ToAbsolutePath(folder + "/shared"), "*" + FileExtensions.Resource);

        var scenes = new List<(Vector2I Cell, EntityScene Scene)>(byCell.Count);
        foreach (var ((x, z), entities) in byCell)
            scenes.Add((new Vector2I(x, z), EntityScene.FromEntities(world, entities)));
        var far = farDetail > 0f ? MakeFar(world, byCell, cellSize, farDetail) : [];
        ShareResources([.. scenes, .. far], folder);
        foreach (var (cell, scene) in scenes)
            scene.Save($"{folder}/{cell.X}_{cell.Y}{FileExtensions.Scene}");
        foreach (var (cell, scene) in far)
            scene.Save($"{folder}/far/{cell.X}_{cell.Y}{FileExtensions.Scene}");
        result.Cells = [.. scenes.Select(static it => it.Cell)];
        result.FarCells = [.. far.Select(static it => it.Cell)];
        ResourceSaver.Save(result, projectPath);

        foreach (var entities in byCell.Values)
            world.Hierarchy.Despawn(CollectionsMarshal.AsSpan(entities));
        world.Spawn(new StreamedWorld(ResourceHandle.Of(result)));
        return result;

        bool Stays(Entity entity) =>
            world.Has<CameraView>(entity) || world.Has<DirectionalLightSource>(entity) || world.Has<StreamingSource>(entity) || world.Has<StreamedWorld>(entity)
            || (!world.Has<Parent>(entity) && stays?.Invoke(world, entity) == true);
    }

    // A scene of one entity for each cell that has something to see from far away, in the middle of the cell.
    private static List<(Vector2I Cell, EntityScene Scene)> MakeFar(World world, SortedDictionary<(int X, int Z), List<Entity>> byCell, float cellSize, float detail)
    {
        var baker = new FarCellBaker(detail);
        var far = new List<(Vector2I, EntityScene)>();
        foreach (var ((x, z), entities) in byCell)
        {
            var center = CenterOf(x * (double)cellSize, z * (double)cellSize);
            if (baker.Bake(world, entities, center) is not { } mesh)
                continue;
            using var scene = new World();
            var entity = scene.Spawn(new LocalTransform(center.Offset),
                new MeshInstance(ResourceHandle.Of<Mesh>(mesh)) { ShadowCasterLod = ShadowCasterLod.Coarse, GIMode = GIMode.Disabled });
            if (center.Cell != default)
                scene.Add(entity, center.Cell);
            far.Add((new Vector2I(x, z), EntityScene.FromWorld(scene)));
        }

        return far;
    }

    // The layers of terrains that had no file of their own the last time. A level that was split before may be split again, with its terrains still in there.
    private static void DeleteUnlessUsed(World world, AssetDatabase assets, string folder)
    {
        foreach (var chunk in world.Query<Terrain>())
        {
            foreach (ref readonly var it in chunk.ReadColumn<Terrain>())
            {
                if (it.Data.Value?.ResourcePath is { } path && Path.GetFullPath(assets.ToAbsolutePath(path)).StartsWith(Path.GetFullPath(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    return;
            }
        }

        Directory.Delete(folder, recursive: true);
    }

    private static WorldPosition CenterOf(double x, double z)
    {
        var cell = new WorldCell((int)Math.Round(x / WorldCell.Size), 0, (int)Math.Round(z / WorldCell.Size));
        return new WorldPosition(cell, new Vector3((float)(x - (cell.X * (double)WorldCell.Size)), 0f, (float)(z - (cell.Z * (double)WorldCell.Size))));
    }

    private static void DeleteOld(string folder, string pattern)
    {
        if (!Directory.Exists(folder)) // disk-io: the files about to be written anew
            return;
        foreach (var file in Directory.GetFiles(folder, pattern)) // disk-io: as above
            File.Delete(file);
    }

    // What more than one cell has goes to a file, or each would have a copy: more memory, and one draw for each cell instead of one for all.
    private static void ShareResources(List<(Vector2I Cell, EntityScene Scene)> scenes, string folder)
    {
        var users = new Dictionary<Resource, int>(ReferenceEqualityComparer.Instance);
        var order = new List<Resource>();
        foreach (var (_, scene) in scenes)
        {
            var writer = new Serialization.SceneWriter();
            writer.WriteEntities(scene, uid: null);
            foreach (var resource in writer.Resources)
            {
                if (resource.IsExternal)
                    continue;
                if (users.TryAdd(resource, 0))
                    order.Add(resource);
                users[resource]++;
            }
        }

        // Twice: they use each other, and refer to a file only once it is there.
        order.RemoveAll(resource => users[resource] < 2);
        for (var i = 0; i < order.Count * 2; i++)
        {
            var number = i % order.Count;
            ResourceSaver.Save(order[number], $"{folder}/shared/{order[number].GetType().Name.ToLowerInvariant()}_{number}{FileExtensions.Resource}");
        }
    }
}
