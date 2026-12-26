using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>The <see cref="Ocean"/>s of a world: each has a grid that follows the camera, drawn as five attached entities, and answers in <see cref="WaterQueries"/>.</summary>
internal sealed class Oceans
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;
    private World3D? _world3D;

    public Oceans(World world)
    {
        _world = world;
        _query = world.Query<Ocean, LocalTransform>();
        _release = Drop;
    }

    /// <summary>The tree whose world it is, for the time of the waves.</summary>
    public SceneTree? Tree { get; set; }

    /// <summary>The grid of one, for tests.</summary>
    public (OceanSurface Surface, Entity[] Parts) Of(Entity entity)
    {
        var it = _slots[_world.Read<Ocean>(entity).Slot];
        return (it.Surface, it.Parts);
    }

    /// <summary>The sea around a place that can draw simulated water: one with waves and a view of the scene behind it, at the same level.</summary>
    public OceanSurface? Around(Vector3 place)
    {
        const float SameLevel = 0.5f;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is { Visible: true, Surface: var surface } && MathF.Abs(surface.Place.Origin.Y - place.Y) < SameLevel && surface.Material.RefractionEnabled && surface.Material.WaveHeight > 0f)
                return surface;
        }

        return null;
    }

    /// <inheritdoc cref="Rivers.Sync"/>
    public bool Sync(World3D world3D)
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
            var rows = chunk.ReadColumn<Ocean>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, static () => new Shown());
                    chunk.Column<Ocean>()[i].Slot = slot;
                    (_slots[slot].Surface.Tree, _slots[slot].Surface.World) = (Tree, world3D);
                    world3D.Water.Register(_slots[slot].Surface);
                }

                ref readonly var given = ref rows[i];
                var it = _slots[slot];
                it.Owner = entity;
                it.Visible = given.Visible;
                it.Surface.Material = given.Material.Value ?? OceanSurface.DefaultMaterial;
                it.Surface.Settings = new OceanSettings(given.BaseSpacing, given.PatchQuads, given.Extent, given.FallbackDepth, given.LodBias);
                it.Surface.Place = EntityPlace.Transform3D(chunk, i, world3D.OriginCell);
            }
        }

        _slots.TakeBack(_release);
        var spawned = false;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { } it || !it.Parts[0].IsNull)
                continue;
            for (var v = 0; v < it.Parts.Length; v++)
                it.Parts[v] = Generated.Spawn(_world, it.Owner, LocalTransform.Identity, new MultiMeshInstance(ResourceHandle.Of(it.Surface.Part(v))) { Visible = false });
            spawned = true;
        }

        return spawned;
    }

    /// <summary>Moves the grids under the camera. Once a frame, when transforms are final.</summary>
    public void Show(Vector3? camera, float fov, float viewHeight)
    {
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { } it || !_world.IsAlive(it.Owner))
                continue;
            it.Surface.Update(camera, fov, viewHeight);
            var material = ResourceHandle.Of<Material>(it.Surface.Material);
            for (var v = 0; v < it.Parts.Length; v++)
            {
                var visible = it.Visible && it.Surface.IsUsed(v);
                ref readonly var shown = ref _world.Read<MultiMeshInstance>(it.Parts[v]);
                if (shown.Visible == visible && shown.Material == material)
                    continue;
                ref var look = ref _world.Get<MultiMeshInstance>(it.Parts[v]);
                (look.Visible, look.Material) = (visible, material);
            }
        }
    }

    public void Clear()
    {
        _slots.Clear(_release);
        _world3D = null;
    }

    private void Drop(Shown it)
    {
        _world3D?.Water.Unregister(it.Surface);
        for (var v = 0; v < it.Parts.Length; v++)
        {
            Generated.Despawn(_world, ref it.Parts[v]);
            ResourceHandle.Release(it.Surface.Part(v));
        }
    }

    private sealed class Shown
    {
        public readonly OceanSurface Surface = new();
        public readonly Entity[] Parts = new Entity[OceanSurface.Variants];
        public Entity Owner;
        public bool Visible;
    }
}
