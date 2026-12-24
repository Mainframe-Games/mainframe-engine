using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>The <see cref="TreeInstance"/>s of a world, each drawn as an attached entity for every level of detail; the finest has the trunk's body.</summary>
internal sealed class TreeInstances
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;

    public TreeInstances(World world)
    {
        _world = world;
        _query = world.Query<TreeInstance, LocalTransform>();
        _release = Drop;
    }

    /// <summary>The entities that draw the levels of one, for tests.</summary>
    public Entity[] Of(Entity entity) => _slots[_world.Read<TreeInstance>(entity).Slot].Levels;

    /// <summary>Generates what the scene of <paramref name="prefab"/> has of trees, on the thread that loads it.</summary>
    internal static void Prepare(Prefab prefab, CancellationToken token)
    {
        foreach (var part in prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<TreeInstance>.Id) is not (>= 0 and var column))
                continue;
            foreach (ref readonly var row in MemoryMarshal.Cast<byte, TreeInstance>(part.Columns[column]))
            {
                token.ThrowIfCancellationRequested();
                if (row.Species.Value is not { } species || species.GetVariant(VariantOf(row, species)) is not { } mesh)
                    continue;
                mesh.UniteBounds();
                for (var lod = 0; lod < mesh.Lods.Length; lod++)
                    species.LookOf(mesh, lod); // paints what its materials need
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
            var rows = chunk.ReadColumn<TreeInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, static () => new Shown());
                    chunk.Column<TreeInstance>()[i].Slot = slot;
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

    internal static int VariantOf(in TreeInstance tree, TreeSpecies species) => (int)((uint)tree.Variant % (uint)species.VariantCount);

    // Whether it has spawned something.
    private bool Apply(Shown it)
    {
        ref readonly var given = ref it.Given;
        var species = given.Species.Value;
        var grown = (species, species?.Version ?? 0, given.Variant, given.Collision, given.CollisionLayer, given.CollisionMask);
        var drawn = (given.Lod1Distance, given.Lod2Distance, given.MaxDistance, given.CastsShadows, given.Visible);
        if (grown == it.Grown)
        {
            if (drawn == it.Drawn)
                return false;
            it.Drawn = drawn;
            for (var lod = 0; lod < it.Levels.Length; lod++)
            {
                ref var look = ref _world.Get<MeshInstance>(it.Levels[lod]);
                (look.CastsShadows, look.Visible) = (given.CastsShadows, given.Visible);
                _world.Get<VisibilityRange>(it.Levels[lod]) = RangeOf(given, lod, it.Levels.Length);
            }

            return false;
        }

        Drop(it);
        var mesh = species?.GetVariant(VariantOf(given, species));
        (it.Grown, it.Drawn) = (grown with { Item2 = species?.Version ?? 0 }, drawn); // which loading a preset has changed
        if (mesh is null)
            return false;
        mesh.UniteBounds();
        it.Levels = new Entity[mesh.Lods.Length];
        for (var lod = 0; lod < it.Levels.Length; lod++)
        {
            var look = new MeshInstance(ResourceHandle.Of<Mesh>(mesh.Lods[lod]), ResourceHandle.Of<Material>(species!.LookOf(mesh, lod)))
            {
                CastsShadows = given.CastsShadows,
                Visible = given.Visible,
            };
            it.Levels[lod] = Generated.Spawn(_world, it.Owner, LocalTransform.Identity, look);
            _world.Add(it.Levels[lod], RangeOf(given, lod, it.Levels.Length));
        }

        if (given.Collision && mesh.TrunkShape is { } trunk && it.Levels.Length > 0)
        {
            _world.Add(it.Levels[0], new Body3D(BodyMode.Static) { Layer = given.CollisionLayer, Mask = given.CollisionMask });
            _world.Add(it.Levels[0], new Collider3D(trunk, new Vector3(0f, trunk.Height * 0.5f, 0f)));
        }

        return true;
    }

    private static VisibilityRange RangeOf(in TreeInstance tree, int lod, int count)
    {
        var (begin, end) = TreeMesh.LodRange(lod, count, tree.Lod1Distance, tree.Lod2Distance, tree.MaxDistance);
        return new VisibilityRange(begin, end);
    }

    // The meshes and materials are the species', and stay with it.
    private void Drop(Shown it)
    {
        for (var lod = 0; lod < it.Levels.Length; lod++)
            Generated.Despawn(_world, ref it.Levels[lod]);
        it.Levels = [];
        it.Grown = default;
    }

    private sealed class Shown
    {
        public Entity Owner;
        public TreeInstance Given;
        public Entity[] Levels = [];
        public (TreeSpecies?, int, int, bool, uint, uint) Grown;
        public (float, float, float, bool, bool) Drawn;
    }
}
