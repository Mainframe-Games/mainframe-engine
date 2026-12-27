using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The ground of a world's <see cref="Terrain"/>s (docs/worlds/terrain.md#terrains-of-entities). A system takes it as <c>Res&lt;Terrains&gt;</c> to ask how high the ground is,
/// and as <c>ResMut&lt;Terrains&gt;</c> when it edits the data of one; it is in every world of a scene tree. A terrain is there from the start of the frame after it was spawned,
/// and one spawned by a system in <see cref="Schedule.Update"/> from the end of it. Terrains of one size that stand edge to edge join without a seam.
/// </summary>
public sealed class Terrains
{
    private static readonly ProfilerMarker s_marker = new("Terrains");

    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;
    private readonly List<Shown> _present = [];
    private World3D? _world3D;
    private bool _spawned; // entities whose place is not worked out yet
    private bool _rearranged;

    internal Terrains(World world)
    {
        _world = world;
        _query = world.Query<Terrain, LocalTransform>();
        _release = Drop;
    }

    /// <summary>The terrains that are there.</summary>
    public int Count
    {
        get
        {
            var count = 0;
            foreach (var it in _present)
                count += it.Ground is null ? 0 : 1;
            return count;
        }
    }

    /// <summary>The ground of a terrain: every question about it, and its data for edits.</summary>
    /// <param name="entity">The entity with the <see cref="Terrain"/>.</param>
    /// <returns>Null when it has none, its data could not be loaded, or it is not there yet.</returns>
    public TerrainGround? Of(Entity entity) =>
        _world.TryGet<Terrain>(entity, out var terrain) && _slots.IsOf(terrain.Slot, entity) ? _slots[terrain.Slot].Ground : null;

    /// <summary>The ground whose map is over a place, in the coordinates of physics queries; null without one.</summary>
    /// <param name="x">Across.</param>
    /// <param name="z">Along.</param>
    public TerrainGround? At(float x, float z)
    {
        foreach (var it in _present)
        {
            if (it.Ground is { } ground && ground.Contains(x, z))
                return ground;
        }

        return null;
    }

    /// <summary>The kinds of plants that may grow on the terrains that are there, near a camera or not. Another array when they change.</summary>
    internal FoliageType[] Plants { get; private set; } = [];

    /// <summary>True while no ground is there.</summary>
    internal bool IsEmpty => _slots.InUse == 0;

    /// <summary>How high the ground is at a place; false where there is none.</summary>
    /// <param name="x">Across.</param>
    /// <param name="z">Along.</param>
    /// <param name="height">Its Y.</param>
    public bool TryGetHeight(float x, float z, out float height)
    {
        var ground = At(x, z);
        height = ground?.HeightAt(x, z) ?? 0f;
        return ground is not null;
    }

    /// <summary>Whether the ground at a place has a hole (<see cref="TerrainHole"/>). <see cref="TryGetHeight"/> gives its height all the same.</summary>
    /// <param name="x">Across.</param>
    /// <param name="z">Along.</param>
    public bool IsHole(float x, float z) => At(x, z)?.IsHole(x, z) ?? false;

    /// <summary>The entity that draws level <paramref name="lod"/> of a chunk, for tests.</summary>
    internal Entity ChunkOf(Entity terrain, int cx, int cz, int lod)
    {
        var it = _slots[_world.Get<Terrain>(terrain).Slot];
        return it.Chunks[((cz * it.Ground!.ChunksPerSide) + cx) * it.Ground.LodLevels + lod];
    }

    /// <summary>The entity that draws the water of a chunk, for tests.</summary>
    internal Entity WaterOf(Entity terrain, int cx, int cz)
    {
        var it = _slots[_world.Get<Terrain>(terrain).Slot];
        return it.Water[(cz * it.Ground!.ChunksPerSide) + cx];
    }

    /// <summary>The entity of a scattered object: the one with the <see cref="ScatteredObject"/>. <see cref="Entity.Null"/> for an object that is not there.</summary>
    /// <param name="terrain">The entity of the terrain.</param>
    /// <param name="id">The object's id.</param>
    public Entity ObjectOf(Entity terrain, int id) =>
        _world.TryGet<Terrain>(terrain, out var row) && _slots.IsOf(row.Slot, terrain) && _slots[row.Slot].Objects.TryGetValue(id, out var it) ? it.Root : Entity.Null;

    /// <summary>Builds what the scene of <paramref name="prefab"/> has of ground, on the thread that loads it, so that entering it costs little.</summary>
    internal static void Prepare(Prefab prefab, CancellationToken token)
    {
        foreach (var part in prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<Terrain>.Id) is not (>= 0 and var column))
                continue;
            foreach (ref readonly var row in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Terrain>(part.Columns[column]))
            {
                token.ThrowIfCancellationRequested();
                if (row.Data.Value is { Prepared: null } data)
                    Prepare(data, row, token);
            }
        }
    }

    /// <summary>Builds the ground of <paramref name="data"/> as <paramref name="like"/> shows its own, on a worker, so that giving it to a <see cref="Terrain"/> costs little.</summary>
    internal static void Prepare(TerrainData data, in Terrain like, CancellationToken token)
    {
        var ground = new TerrainGround(data);
        Describe(ground, like);
        ground.Build();
        ground.Foliage.Sync();
        ground.BuildColliders(token);
        if (data.Profile == TerrainProfile.Realistic && like.Material.Value is TerrainSplatMaterial3D)
            data.GetSplatArray(); // a copy of all weight maps
        data.Prepared = ground;
    }

    /// <summary>Writes the data of the terrains in <paramref name="prefab"/> beside the scene that refers to it.</summary>
    internal static void Save(Prefab prefab, string scenePath)
    {
        foreach (var part in prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<Terrain>.Id) is not (>= 0 and var column))
                continue;
            foreach (ref readonly var row in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Terrain>(part.Columns[column]))
                row.Data.Value?.SaveBeside(scenePath);
        }
    }

    private static void Describe(TerrainGround ground, in Terrain given)
    {
        ground.Material = given.Material.Value;
        ground.WaterMaterial = given.WaterMaterial.Value;
        ground.LodBias = given.LodBias;
        ground.FoliageDensityScale = given.FoliageDensity;
        ground.FoliageDistanceScale = given.FoliageDistance;
        ground.MacroTextureResolution = given.MacroTextureResolution;
        ground.MacroTextureEnabled = given.MacroTexture;
        ground.Shown = given.Visible;
    }

    /// <summary>Takes up what was spawned, changed, edited and despawned since the last call. Not while a query is gone through.</summary>
    internal void Sync(World3D world3D)
    {
        if (_slots.InUse == 0 && _query.IsEmpty)
            return;
        using var scope = s_marker.Auto();
        if (!ReferenceEquals(_world3D, world3D))
        {
            Clear();
            _world3D = world3D;
        }

        _present.Clear();
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<Terrain>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, () => new Shown(this));
                    chunk.Column<Terrain>()[i].Slot = slot;
                }

                var it = _slots[slot];
                (it.Owner, it.Given) = (entity, rows[i]);
                it.Cell = chunk.Has<WorldCell>() ? chunk.ReadColumn<WorldCell>()[i] : null;
                var position = EntityPlace.In3D(chunk, i, world3D.OriginCell);
                it.Moved = position != it.Position;
                it.Position = position;
                _present.Add(it);
            }
        }

        _slots.TakeBack(_release);
        foreach (var it in _present)
            Apply(it);
        if (_rearranged)
        {
            Join();
            ListPlants();
        }

        FinishSpawns();
    }

    /// <summary>Levels of detail and plants for a camera, and what takes a while. Once a frame, when transforms are final.</summary>
    internal void Show(Vector3? camera, float delta)
    {
        foreach (var it in _present)
        {
            if (it.Ground is not { } ground || !_world.IsAlive(it.Owner))
                continue;
            ground.Process(delta);
            ground.Foliage.Sync();
            if (camera is { } near)
                ground.Foliage.Grow(near - ground.Position, _world.Streaming.LoadsHere);
            it.TakeUp();
            if (camera is not { } eye)
                continue;
            if (ground.LodLevels > 1)
                ground.UpdateLods(eye - ground.Position);
            ground.Foliage.UpdateDistances(eye - ground.Position);
        }

        FinishSpawns();
    }

    internal void Clear()
    {
        _slots.Clear(_release);
        _present.Clear();
        _world3D = null;
        Plants = [];
    }

    private void Apply(Shown it)
    {
        ref readonly var given = ref it.Given;
        var data = given.Data.Value;
        if (!ReferenceEquals(it.Data, data))
        {
            Drop(it);
            it.Data = data;
            if (data is not null)
                Make(it, data);
        }

        if (it.Ground is not { } ground)
            return;
        if (it.Moved)
        {
            ground.Position = it.Position;
            it.PlaceObjects(null);
            _rearranged = true;
        }

        Describe(ground, given);
        it.Dress();
        it.TakeUp();
    }

    private void Make(Shown it, TerrainData data)
    {
        TerrainGround ground;
        try
        {
            ground = data.TakePrepared() ?? new TerrainGround(data);
            Describe(ground, it.Given);
            ground.Build();
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Log.Error($"[Terrain] '{data.ResourcePath}' cannot be shown: {e.Message}");
            return;
        }

        ground.Position = it.Position;
        it.Show(ground);
        _world3D!.AddGround(ground);
        _world3D.Water.Register(ground);
        _rearranged = true;
    }

    private void Drop(Shown it)
    {
        it.Data = null;
        if (it.Ground is not { } ground)
            return;
        _world3D?.RemoveGround(ground);
        _world3D?.Water.Unregister(ground);
        it.Hide();
        _rearranged = true;
    }

    // Each terrain's neighbours are those that stand edge to edge with it.
    private void Join()
    {
        _rearranged = false;
        foreach (var it in _present)
        {
            if (it.Ground is not { } ground)
                continue;
            float size = ground.Data.SizeMeters;
            for (var edge = 0; edge < 4; edge++)
            {
                var place = ground.Position + edge switch { 0 => new Vector3(0f, 0f, -size), 1 => new Vector3(0f, 0f, size), 2 => new Vector3(-size, 0f, 0f), _ => new Vector3(size, 0f, 0f) };
                TerrainGround? next = null;
                foreach (var other in _present)
                {
                    if (other.Ground is { } there && there != ground && there.Data.SizeMeters == ground.Data.SizeMeters && Vector3.DistanceSquared(there.Position, place) < 1e-4f)
                        next = there;
                }

                ground.SetNeighbor(edge, next);
            }
        }
    }

    private void ListPlants()
    {
        var plants = new HashSet<FoliageType>(ReferenceEqualityComparer.Instance);
        FoliageType[]? last = null; // the tiles of a land share one
        foreach (var it in _present)
        {
            if (it.Ground is not { } ground || ReferenceEquals(ground.Data.FoliageTypes, last))
                continue;
            last = ground.Data.FoliageTypes;
            foreach (var type in last)
            {
                if (type is not null)
                    plants.Add(type);
            }
        }

        if (plants.Count != Plants.Length || !plants.SetEquals(Plants))
            Plants = [.. plants];
    }

    private void FinishSpawns()
    {
        if (!_spawned)
            return;
        _spawned = false;
        _world.PropagateTransforms();
    }

    /// <summary>One terrain and the entities that show it: they are attached to it, and are not part of a saved scene.</summary>
    /// <remarks>An edit may come from a system, while no entity can be spawned: it only leaves a note here, which <see cref="TakeUp"/> follows.</remarks>
    private sealed class Shown(Terrains terrains) : ITerrainHost, IFoliageHost
    {
        private readonly World _world = terrains._world;
        private readonly HashSet<int> _wet = [];
        private readonly HashSet<int> _solid = [];
        private readonly List<TerrainFoliage.Tile> _tiles = [];
        private readonly List<TerrainObjectChange> _changes = [];
        private Action<TerrainObjectChange>? _onObjects;
        private Rect2I? _ground;
        private ResourceHandle<Material> _material;
        private ResourceHandle<Material> _water;
        private bool _visible;
        private int _objectsVersion;
        private int _objectTypes;

        public Entity Owner;
        public Terrain Given;
        public WorldCell? Cell;
        public Vector3 Position;
        public bool Moved;
        public TerrainData? Data;
        public TerrainGround? Ground;
        public Entity[] Chunks = []; // chunk · levels + level
        public Entity[] Water = [];
        private ArrayMesh?[] _waterMeshes = []; // kept here: the entity may be gone with its owner before they are let go
        public readonly Dictionary<int, (Entity Root, Entity[] All)> Objects = [];

        public void Show(TerrainGround ground)
        {
            Ground = ground;
            var data = ground.Data;
            var levels = ground.LodLevels;
            _material = ResourceHandle.Of(ground.RenderMaterial);
            _water = ResourceHandle.Of(ground.WaterMaterial ?? TerrainGround.DefaultWaterMaterial);
            _visible = ground.Shown;
            Chunks = new Entity[ground.ChunkCount * levels];
            Water = new Entity[ground.ChunkCount];
            _waterMeshes = new ArrayMesh?[ground.ChunkCount];
            for (var c = 0; c < ground.ChunkCount; c++)
            {
                for (var level = 0; level < levels; level++)
                {
                    var look = new MeshInstance(ResourceHandle.Of<Mesh>(ground.MeshOf(c, level)), _material)
                    {
                        CastsShadows = data.CastShadows,
                        Visible = _visible && level == ground.LevelOf(c),
                    };
                    Chunks[c * levels + level] = Spawn(ground.ChunkOrigin(c), look);
                }

                if (ground.ShapeOf(c) is { } shape) // the chunk's finest level is its body
                {
                    _world.Add(Chunks[c * levels], new Body3D(BodyMode.Static) { Layer = data.CollisionLayer, Mask = data.CollisionMask });
                    _world.Add(Chunks[c * levels], new Collider3D(shape));
                }

                _wet.Add(c);
            }

            ground.Attach(this);
            ground.Foliage.ShowIn(this);
            data.ObjectsChanged += _onObjects ??= _changes.Add;
            SpawnObjects();
        }

        public void Hide()
        {
            var ground = Ground!;
            ground.Data.ObjectsChanged -= _onObjects;
            ground.Foliage.Clear();
            TakeUpTiles();
            ground.Release();
            for (var i = 0; i < Chunks.Length; i++)
            {
                Despawn(Chunks[i]);
                ResourceHandle.Release<Mesh>(ground.MeshOf(i / ground.LodLevels, i % ground.LodLevels));
            }

            for (var c = 0; c < Water.Length; c++)
            {
                DropWater(c);
                if (ground.ShapeOf(c) is { } shape)
                    ResourceHandle.Release<Shape3D>(shape);
            }

            DespawnObjects();
            if (ground.Material is null && _material.Value is TerrainMaterial3D own) // made for this ground
                ResourceHandle.Release<Material>(own);
            Ground = null;
            (Chunks, Water, _waterMeshes, _ground) = ([], [], [], null);
            _wet.Clear();
            _solid.Clear();
            _changes.Clear();
        }

        /// <summary>The materials and visibility of the component.</summary>
        public void Dress()
        {
            var ground = Ground!;
            var material = ResourceHandle.Of(ground.RenderMaterial);
            var water = ResourceHandle.Of(ground.WaterMaterial ?? TerrainGround.DefaultWaterMaterial);
            if (material == _material && water == _water && ground.Shown == _visible)
                return;
            (_material, _water, _visible) = (material, water, ground.Shown);
            for (var i = 0; i < Chunks.Length; i++)
            {
                ref var look = ref _world.Get<MeshInstance>(Chunks[i]);
                look.Material = material;
                look.Visible = _visible && i % ground.LodLevels == ground.LevelOf(i / ground.LodLevels);
            }

            foreach (var entity in Water)
            {
                if (entity.IsNull)
                    continue;
                ref var look = ref _world.Get<MeshInstance>(entity);
                (look.Material, look.Visible) = (water, _visible);
            }
        }

        /// <summary>Follows the notes that edits have left.</summary>
        public void TakeUp()
        {
            foreach (var c in _wet)
                ShowWater(c);
            _wet.Clear();
            foreach (var c in _solid)
                _world.Get<Collider3D>(Chunks[c * Ground!.LodLevels]).Offset = Vector3.Zero; // written: the body asks for its shape again
            _solid.Clear();
            TakeUpTiles();
            TakeUpObjects();
        }

        void ITerrainHost.OnLevel(int chunk, int from, int to)
        {
            if (!_visible)
                return;
            _world.Get<MeshInstance>(Chunks[chunk * Ground!.LodLevels + from]).Visible = false;
            _world.Get<MeshInstance>(Chunks[chunk * Ground.LodLevels + to]).Visible = true;
        }

        void ITerrainHost.OnWater(int chunk) => _wet.Add(chunk);

        void ITerrainHost.OnCollision(int chunk) => _solid.Add(chunk);

        void ITerrainHost.OnGroundMoved(Rect2I vertices)
        {
            if (_ground is { } before)
            {
                var (x, y) = (Math.Min(before.Position.X, vertices.Position.X), Math.Min(before.Position.Y, vertices.Position.Y));
                vertices = new Rect2I(x, y, Math.Max(before.End.X, vertices.End.X) - x, Math.Max(before.End.Y, vertices.End.Y) - y);
            }

            _ground = vertices;
        }

        void IFoliageHost.OnTile(FoliageType type, TerrainFoliage.Tile tile)
        {
            tile.Type = type;
            _tiles.Add(tile);
        }

        void IFoliageHost.OnShown(TerrainFoliage.Tile tile, float cull)
        {
            var visible = _visible && tile.Drawn > 0;
            if (_world.Read<MultiMeshInstance>(tile.Entity).Visible != visible)
                _world.Get<MultiMeshInstance>(tile.Entity).Visible = visible;
            if (_world.Read<VisibilityRange>(tile.Entity).End != cull)
                _world.Get<VisibilityRange>(tile.Entity).End = cull;
        }

        private Entity Spawn<T>(Vector3 place, T look)
            where T : unmanaged
        {
            terrains._spawned = true;
            return Generated.Spawn(_world, Owner, new LocalTransform(place), look);
        }

        private void Despawn(Entity entity)
        {
            if (_world.IsAlive(entity))
                _world.Despawn(entity);
        }

        private void ShowWater(int chunk)
        {
            DropWater(chunk);
            if ((_waterMeshes[chunk] = Ground!.WaterMesh(chunk)) is { } mesh)
                Water[chunk] = Spawn(Ground.ChunkOrigin(chunk), new MeshInstance(ResourceHandle.Of<Mesh>(mesh), _water) { CastsShadows = false, Visible = _visible });
        }

        private void DropWater(int chunk)
        {
            if (Water[chunk].IsNull)
                return;
            if (_waterMeshes[chunk] is { } mesh)
                ResourceHandle.Release<Mesh>(mesh);
            Despawn(Water[chunk]);
            Water[chunk] = default;
        }

        private void TakeUpTiles()
        {
            foreach (var tile in _tiles)
            {
                if (tile.Multimesh is not { } plants)
                {
                    if (tile.Entity.IsNull)
                        continue;
                    if (_world.TryGet<MultiMeshInstance>(tile.Entity, out var gone) && gone.Instances.Value is { } old)
                        ResourceHandle.Release(old);
                    Despawn(tile.Entity);
                    tile.Entity = default;
                    continue;
                }

                var type = tile.Type!;
                var look = new MultiMeshInstance(ResourceHandle.Of(plants), type.Material is { } material ? ResourceHandle.Of(material) : default)
                {
                    CastsShadows = type.CastShadows,
                    Visible = _visible,
                };
                if (tile.Entity.IsNull)
                {
                    tile.Entity = Spawn(tile.Origin, look);
                    _world.Add(tile.Entity, new VisibilityRange(0f, type.CullDistance));
                }
                else
                {
                    ref var shown = ref _world.Get<MultiMeshInstance>(tile.Entity);
                    (shown.Material, shown.CastsShadows, shown.Visible) = (look.Material, look.CastsShadows, look.Visible);
                }
            }

            _tiles.Clear();
        }

        // ── Objects: not attached, so that what physics moves is free ──────────

        private void TakeUpObjects()
        {
            var ground = Ground!;
            foreach (var change in _changes)
            {
                if (change.Added)
                    SpawnObject(change.Instance);
                else if (Objects.Remove(change.Instance.Id, out var it))
                    Despawn(it.All);
                _objectsVersion = ground.Data.ObjectsVersion;
            }

            _changes.Clear();
            if (_objectsVersion != ground.Data.ObjectsVersion || _objectTypes != ground.ObjectTypesStamp())
            {
                DespawnObjects();
                SpawnObjects();
            }

            if (_ground is { } rect)
                PlaceObjects(rect);
            _ground = null;
        }

        /// <summary>Puts the objects on the ground, or those on the triangles around some vertices.</summary>
        public void PlaceObjects(Rect2I? vertices)
        {
            if (Objects.Count == 0)
                return;
            foreach (var o in Ground!.Data.Objects)
            {
                if ((vertices is not { } rect || Ground.StandsOn(o, rect)) && Objects.TryGetValue(o.Id, out var it) && _world.IsAlive(it.Root) && Ground.TypeOf(o) is { } type)
                    Place(it.Root, type, o);
            }
        }

        private void SpawnObjects()
        {
            foreach (var o in Ground!.Data.Objects)
                SpawnObject(o);
            _changes.Clear();
            _objectsVersion = Ground.Data.ObjectsVersion;
            _objectTypes = Ground.ObjectTypesStamp();
        }

        private void SpawnObject(in TerrainObject o)
        {
            if (Ground!.TypeOf(o) is not { } type || VariantOf(type, o.Id) is not { } prefab || Objects.ContainsKey(o.Id))
                return;
            if (!prefab.HasRoot)
            {
                Log.Error($"[Terrain] Object type '{type.Name}' has a prefab with more than one entity without a parent.");
                return;
            }

            var all = new Entity[prefab.Count];
            _world.Spawn(prefab, all);
            foreach (var entity in all)
                _world.Add<Generated>(entity);
            var root = all[prefab.Root];
            _world.Add(root, new ScatteredObject(o.Id, Owner));
            if (!_world.Has<LocalTransform>(root))
                _world.Add(root, LocalTransform.Identity);
            if (Cell is { } cell && !_world.Has<WorldCell>(root))
                _world.Add(root, cell);
            Place(root, type, o);
            Objects.Add(o.Id, (root, all));
            terrains._spawned = true;
        }

        private static Prefab? VariantOf(ScatterObjectType type, int id) =>
            type.Scenes is { Length: > 0 } scenes ? scenes[(int)(TerrainGround.VariantHash(id) % (uint)scenes.Length)]?.Prefab : null;

        private void Place(Entity root, ScatterObjectType type, in TerrainObject o)
        {
            var place = Ground!.PlaceOf(type, o);
            place.Translation += _world.TryGet<LocalTransform>(Owner, out var corner) ? corner.Translation : Vector3.Zero;
            if (Cell is { } cell)
                _world.Set(root, cell);
            _world.Get<LocalTransform>(root) = place;
        }

        private void DespawnObjects()
        {
            foreach (var it in Objects.Values)
                Despawn(it.All);
            Objects.Clear();
        }

        private void Despawn(Entity[] entities)
        {
            foreach (var entity in entities)
                Despawn(entity);
        }
    }
}
