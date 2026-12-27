using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The rivers of a world (docs/worlds/water.md#water-of-entities), as <c>Res&lt;Rivers&gt;</c>. A river is there from the start of the frame after it was spawned, and one spawned by a
/// system in <see cref="Schedule.Update"/> from the end of it. How deep the water is anywhere, whatever it belongs to, says <see cref="WaterQueries"/>.
/// </summary>
public sealed class Rivers
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;
    private World3D? _world3D;

    internal Rivers(World world)
    {
        _world = world;
        _query = world.Query<River, LocalTransform>();
        _release = Drop;
    }

    /// <summary>Builds the water of the scene of <paramref name="prefab"/>, on the thread that loads it.</summary>
    internal static void Prepare(Prefab prefab, CancellationToken token)
    {
        foreach (var part in prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<River>.Id) is not (>= 0 and var column))
                continue;
            foreach (ref readonly var row in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, River>(part.Columns[column]))
            {
                token.ThrowIfCancellationRequested();
                if (row.Curve.Value is not { Water: null } curve)
                    continue;
                var water = new RiverWater { Curve = curve, Settings = row.Settings };
                water.EnsureBuilt();
                curve.Water = water;
            }
        }
    }

    /// <summary>The tree whose world it is.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The water of a river: its length, falls, speed and height along it.</summary>
    /// <param name="entity">The entity with the <see cref="River"/>.</param>
    /// <returns>Null when it has none, or it is not there yet.</returns>
    public RiverWater? Of(Entity entity) => ShownOf(entity)?.Water;

    /// <summary>
    /// Carves the channel of a river into the terrain under it (docs/worlds/water.md#carving), after it has given back the ground of an earlier carve. Its
    /// <see cref="River.CarveId"/> says that it is carved, and is saved with the scene. For the setup of a game, or a system that takes the <see cref="World"/>.
    /// </summary>
    /// <param name="river">The river. It may have been spawned just now.</param>
    /// <param name="terrain">The entity with the <see cref="Terrain"/>; <c>default</c> for the one under the river's start.</param>
    /// <returns>False when the river is not over a terrain.</returns>
    public bool Carve(Entity river, Entity terrain = default)
    {
        if (Find(river, terrain) is not var (it, ground))
            return false;
        var given = _world.Read<River>(river);
        if (!RiverChannel.Carve(it.Water, ground, given.CarveId.ToString(), given.BankWidth, given.ShoreLift, out var done))
            return false;
        LastCarve = new RiverCarve(_world, river, ground.Data, done, given.CarveId, StringName.Of(done.Id));
        _world.Get<River>(river).CarveId = StringName.Of(done.Id);
        return true;
    }

    /// <summary>Gives back the ground that <see cref="Carve"/> has changed. False when there was no carve.</summary>
    /// <param name="river">The river.</param>
    /// <param name="terrain">The entity with the <see cref="Terrain"/>; <c>default</c> for the one under the river's start.</param>
    public bool Uncarve(Entity river, Entity terrain = default)
    {
        if (Find(river, terrain) is not var (_, ground))
            return false;
        var id = _world.Read<River>(river).CarveId;
        if (!RiverChannel.Uncarve(ground, id.ToString(), out var done))
            return false;
        LastCarve = new RiverCarve(_world, river, ground.Data, done, id, default);
        _world.Get<River>(river).CarveId = default;
        return true;
    }

    /// <summary>Puts every point of a river's curve on the ground, <paramref name="depthBelow"/> metres under it, so that a carve makes a channel. False when it is not over a terrain.</summary>
    /// <param name="river">The river.</param>
    /// <param name="depthBelow">How far under the ground the surface of the water is.</param>
    /// <param name="terrain">The entity with the <see cref="Terrain"/>; <c>default</c> for the one under the river's start.</param>
    public bool FitToTerrain(Entity river, float depthBelow = 0.3f, Entity terrain = default) =>
        Find(river, terrain) is var (it, ground) && it.Water.Curve is { PointCount: > 0 } curve && CurveTerrainFit.Fit(curve, it.Water.Place, ground, -depthBelow);

    /// <summary>What the last <see cref="Carve"/> or <see cref="Uncarve"/> changed, for the undo history of an editor. Null before the first.</summary>
    public RiverCarve? LastCarve { get; private set; }

    /// <summary>What a river is drawn with, for tests.</summary>
    internal (Entity Ribbon, Entity Falls, IReadOnlyList<Entity> Sprays) PartsOf(Entity entity)
    {
        var it = ShownOf(entity)!;
        return (it.Ribbon, it.FallSheet, it.Sprays);
    }

    private Shown? ShownOf(Entity entity) => _world.TryGet<River>(entity, out var river) && _slots.IsOf(river.Slot, entity) ? _slots[river.Slot] : null;

    private (Shown River, TerrainGround Ground)? Find(Entity river, Entity terrain)
    {
        if (!_world.Has<River>(river))
            throw new ArgumentException($"{river} has no {nameof(River)}.", nameof(river));
        if (Tree is { } tree && (ShownOf(river) is null || (!terrain.IsNull && _world.Terrains.Of(terrain) is null) || _world.Terrains.Count == 0))
        {
            _world.PropagateTransforms();
            _world.Terrains.Sync(tree.Root.World3D);
            Sync(tree.Root.World3D);
        }

        if (ShownOf(river) is not { } it)
            return null;
        it.Water.EnsureBuilt();
        var start = it.Water.Place.TransformPoint(it.Water.Curve is { PointCount: > 0 } curve ? curve.GetPointPosition(0) : Vector3.Zero);
        return (terrain.IsNull ? _world.Terrains.At(start.X, start.Z) : _world.Terrains.Of(terrain)) is { } ground ? (it, ground) : null;
    }

    /// <summary>Takes up what was spawned, changed and despawned since the last call; whether transforms have to be propagated. Not while a query is gone through.</summary>
    internal bool Sync(World3D world3D)
    {
        if (_slots.InUse == 0 && _query.IsEmpty)
            return false;
        if (!ReferenceEquals(_world3D, world3D))
        {
            Clear();
            _world3D = world3D;
        }

        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<River>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, () => new Shown(_world));
                    chunk.Column<River>()[i].Slot = slot;
                    if (rows[i].Curve.Value is { Water: { } water } curve)
                        (_slots[slot].Water, curve.Water) = (water, null);
                    world3D.Water.Register(_slots[slot].Water);
                }

                var it = _slots[slot];
                (it.Owner, it.Given) = (entity, rows[i]);
                it.Water.Place = EntityPlace.Transform3D(chunk, i, world3D.OriginCell);
            }
        }

        _slots.TakeBack(_release);
        var spawned = false;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is { } it)
                spawned |= it.Apply();
        }

        return spawned;
    }

    internal void Clear()
    {
        _slots.Clear(_release);
        _world3D = null;
    }

    private void Drop(Shown it)
    {
        _world3D?.Water.Unregister(it.Water);
        it.Hide();
    }

    private sealed class Shown(World world)
    {
        private readonly List<Entity> _sprays = [];
        private int _version;
        private readonly Dictionary<Entity, Mesh> _meshes = [];
        private (ResourceHandle<Material>, ResourceHandle<Material>, ResourceHandle<SprayMaterial3D>, bool, bool) _look;

        public Entity Owner;
        public River Given;
        public Entity Ribbon;
        public Entity FallSheet;

        public RiverWater Water = new();

        public IReadOnlyList<Entity> Sprays => _sprays;

        public bool Apply()
        {
            Water.Curve = Given.Curve.Value;
            Water.Settings = Given.Settings;
            Water.EnsureBuilt();
            var look = (Given.Material, Given.FallMaterial, Given.SprayMaterial, Given.Spray, Given.Visible);
            if (_version == Water.Version && look == _look)
                return false;
            (_version, _look) = (Water.Version, look);
            Show(ref Ribbon, Water.Ribbon, Given.Material == default ? ResourceHandle.Of<Material>(RiverWater.DefaultMaterial) : Given.Material);
            Show(ref FallSheet, Water.FallSheet, Given.FallMaterial == default ? ResourceHandle.Of<Material>(RiverWater.DefaultFallMaterial) : Given.FallMaterial);
            HideSprays();
            if (!Given.Spray)
                return true;
            var material = Given.SprayMaterial.Value ?? SprayMesh.DefaultMaterial;
            foreach (var fall in Water.Falls)
            {
                var shape = RiverWater.SprayAt(fall, out var position, out var rotation);
                var cards = new SprayMesh();
                cards.Build(shape, material);
                var drawn = new MeshInstance(ResourceHandle.Of<Mesh>(cards.Mesh), ResourceHandle.Of<Material>(material)) { Visible = Given.Visible };
                var spray = Generated.Spawn(world, Owner, new LocalTransform(position, rotation), drawn);
                _meshes.Add(spray, cards.Mesh);
                _sprays.Add(spray);
            }

            return true;
        }

        public void Hide()
        {
            Water.Curve = null; // which would call it
            foreach (var part in (ReadOnlySpan<Entity>)[Ribbon, FallSheet])
                Release(part);
            Generated.Despawn(world, ref Ribbon);
            Generated.Despawn(world, ref FallSheet);
            HideSprays();
            (_version, _look) = (0, default);
        }

        private void HideSprays()
        {
            foreach (var spray in _sprays)
            {
                Release(spray);
                var it = spray;
                Generated.Despawn(world, ref it);
            }

            _sprays.Clear();
        }

        // Known here: with a cell that is streamed out, the part may be gone before the river is.
        private void Release(Entity part)
        {
            if (_meshes.Remove(part, out var mesh))
                ResourceHandle.Release(mesh);
        }

        private void Show(ref Entity part, ArrayMesh? mesh, ResourceHandle<Material> material)
        {
            if (mesh is null)
            {
                Release(part);
                Generated.Despawn(world, ref part);
                return;
            }

            var look = new MeshInstance(ResourceHandle.Of<Mesh>(mesh), material) { Visible = Given.Visible };
            if (part.IsNull)
                part = Generated.Spawn(world, Owner, LocalTransform.Identity, look);
            else
                world.Get<MeshInstance>(part) = look;
            if (_meshes.TryGetValue(part, out var old) && old != mesh)
                ResourceHandle.Release(old);
            _meshes[part] = mesh;
        }
    }
}

/// <summary>One <see cref="Rivers.Carve"/> or <see cref="Rivers.Uncarve"/> that can be undone: the heights, what the terrain keeps of the ground as it was, and the <see cref="River.CarveId"/>.</summary>
public sealed class RiverCarve
{
    private readonly World _world;
    private readonly Entity _river;
    private readonly TerrainData _data;
    private readonly CarveResult _done;
    private readonly StringName _before;
    private readonly StringName _after;

    internal RiverCarve(World world, Entity river, TerrainData data, in CarveResult done, StringName before, StringName after)
    {
        (_world, _river, _data) = (world, river, data);
        (_done, _before, _after) = (done, before, after);
    }

    /// <summary>The heights it wrote; null when it was part of an edit that was already open.</summary>
    public TerrainEditRecord? Edit => _done.Edit;

    /// <summary>Puts everything back as it was. The river may be gone by then.</summary>
    public void Undo()
    {
        Edit?.Undo();
        Apply(_done.Before, _before);
    }

    /// <summary>Does it again.</summary>
    public void Redo()
    {
        Edit?.Redo();
        Apply(_done.After, _after);
    }

    private void Apply(TerrainCarveRecord? record, StringName id)
    {
        _data.SetCarveRecord(_done.Id, record);
        if (_world.IsAlive(_river) && _world.Has<River>(_river))
            _world.Get<River>(_river).CarveId = id;
    }
}
