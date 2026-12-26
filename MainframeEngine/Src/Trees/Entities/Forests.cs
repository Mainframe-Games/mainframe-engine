using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>The <see cref="Forest"/>s of a world, each a <see cref="TreeStand"/>: an attached entity for every batch of it, and one for the trunks of every chunk.</summary>
internal sealed class Forests
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;

    public Forests(World world)
    {
        _world = world;
        _query = world.Query<Forest, LocalTransform>();
        _release = Drop;
    }

    /// <summary>The trees of one, and the entities that show its batches and trunks, for tests.</summary>
    public (TreeStand Stand, Entity[] Batches, Entity[] Trunks) Of(Entity entity)
    {
        var it = _slots[_world.Read<Forest>(entity).Slot];
        return (it.Stand, it.Batches, it.Trunks);
    }

    /// <summary>Builds the forests of the scene of <paramref name="prefab"/>, on the thread that loads it.</summary>
    internal static void Prepare(Prefab prefab, CancellationToken token)
    {
        foreach (var part in prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<Forest>.Id) is not (>= 0 and var column))
                continue;
            foreach (ref readonly var row in MemoryMarshal.Cast<byte, Forest>(part.Columns[column]))
            {
                token.ThrowIfCancellationRequested();
                if (row.Trees.Value is not { Prepared: null } trees)
                    continue;
                var stand = new TreeStand();
                stand.Build(trees.Species, trees.Data, row.Settings, _ => token.ThrowIfCancellationRequested());
                trees.Prepared = stand;
            }
        }
    }

    /// <inheritdoc cref="Rivers.Sync"/>
    public bool Sync()
    {
        if (_slots.InUse == 0 && _query.IsEmpty)
            return false;
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<Forest>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, static () => new Shown());
                    chunk.Column<Forest>()[i].Slot = slot;
                }

                var it = _slots[slot];
                (it.Owner, it.Given) = (entity, rows[i]);
            }
        }

        _slots.TakeBack(_release);
        var spawned = false;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is { } it)
                spawned |= Apply(it);
        }

        return spawned;
    }

    public void Clear() => _slots.Clear(_release);

    /// <summary>Tells the renderer where the forests with cubes are, once the frame's transforms are done.</summary>
    public void Gather(World3D shown)
    {
        shown.VoxelForests.Clear();
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is { Visible: true, Stand.Voxels.Count: > 0 } it && EntityPlace.TryModel(_world, it.Owner, shown.OriginCell, out var model))
                shown.VoxelForests.Add(new VoxelForest(it.Stand, model));
        }
    }

    // Whether it has spawned something.
    private bool Apply(Shown it)
    {
        ref readonly var given = ref it.Given;
        var trees = given.Trees.Value;
        var settings = given.Settings;
        var grown = (trees, trees?.Version ?? 0, given.CollisionLayer, given.CollisionMask);
        if (grown == it.Grown && (trees is null || settings == it.Stand.Settings || it.Stand.Apply(settings)))
        {
            if (settings != it.Settings || given.Visible != it.Visible)
                Dress(it);
            for (; it.Taken < (trees?.TakenOut.Count ?? 0); it.Taken++)
                Take(it, trees!.TakenOut[it.Taken]);
            return false;
        }

        Drop(it);
        it.Grown = grown;
        it.Taken = trees?.TakenOut.Count ?? 0;
        if (trees is null)
            return false;
        if (trees.Prepared is { } prepared && prepared.Settings == settings)
            it.Stand = prepared;
        else
            it.Stand.Build(trees.Species, trees.Data, settings);
        trees.Prepared = null;
        it.Grown = grown with { Item2 = trees.Version }; // which loading a preset has changed

        var stand = it.Stand;
        it.Batches = new Entity[stand.Batches.Count];
        for (var i = 0; i < it.Batches.Length; i++)
        {
            var batch = stand.Batches[i];
            var look = new MultiMeshInstance(ResourceHandle.Of(batch.Trees), ResourceHandle.Of<Material>(new SurfaceMaterials(batch.Bark, batch.Leaves)));
            it.Batches[i] = Generated.Spawn(_world, it.Owner, LocalTransform.Identity, look);
        }

        Dress(it);
        it.Trunks = new Entity[stand.Trunks.Count];
        for (var i = 0; i < it.Trunks.Length; i++)
        {
            var trunks = new CompoundShape3D(stand.Trunks[i].Shapes, stand.Trunks[i].Places);
            it.Trunks[i] = Generated.Spawn(_world, it.Owner, LocalTransform.Identity, new Body3D(BodyMode.Static) { Layer = given.CollisionLayer, Mask = given.CollisionMask });
            _world.Add(it.Trunks[i], new Collider3D(trunks));
        }

        return true;
    }

    private void Take(Shown it, in TreePlacement tree)
    {
        if (it.Stand.Take(tree) is not (>= 0 and var trunk))
            return;
        var trunks = it.Stand.Trunks[trunk];
        ref var collider = ref _world.Get<Collider3D>(it.Trunks[trunk]);
        if (collider.Shape.Value is { } old)
            ResourceHandle.Release(old);
        collider.Shape = ResourceHandle.Of<Shape3D>(new CompoundShape3D(trunks.Shapes, trunks.Places));
    }

    private void Dress(Shown it)
    {
        (it.Settings, it.Visible) = (it.Given.Settings, it.Given.Visible);
        for (var i = 0; i < it.Batches.Length; i++)
        {
            var batch = it.Stand.Batches[i];
            ref var look = ref _world.Get<MultiMeshInstance>(it.Batches[i]);
            (look.CastsShadows, look.ShadowCasterLod, look.Visible) = (batch.CastsShadows, batch.CasterLod, it.Visible);
        }
    }

    private void Drop(Shown it)
    {
        for (var i = 0; i < it.Batches.Length; i++)
        {
            if (_world.TryGet<MultiMeshInstance>(it.Batches[i], out var look) && look.Material.Value is { } material)
                ResourceHandle.Release(material);
            ResourceHandle.Release(it.Stand.Batches[i].Trees);
            Generated.Despawn(_world, ref it.Batches[i]);
        }

        for (var i = 0; i < it.Trunks.Length; i++)
        {
            if (_world.TryGet<Collider3D>(it.Trunks[i], out var collider) && collider.Shape.Value is { } shape)
                ResourceHandle.Release(shape);
            Generated.Despawn(_world, ref it.Trunks[i]);
        }

        it.Stand.Release();
        (it.Batches, it.Trunks) = ([], []);
        (it.Stand, it.Grown) = (new TreeStand(), default);
    }

    private sealed class Shown
    {
        public Entity Owner;
        public Forest Given;
        public TreeStand Stand = new();
        public Entity[] Batches = [];
        public Entity[] Trunks = [];
        public (TreePlacements?, int, uint, uint) Grown;
        public int Taken; // of the trees that were taken out, how many it knows of
        public TreeStandSettings Settings;
        public bool Visible;
    }
}
