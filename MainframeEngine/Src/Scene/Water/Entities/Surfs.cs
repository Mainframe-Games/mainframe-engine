using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The simulated water of a world's <see cref="Surf"/>s (docs/worlds/surf.md). A system takes it as <c>Res&lt;Surfs&gt;</c>. The water of an entity is there once the ground under it is,
/// from the start of the frame after both were spawned; without a GPU it never is.
/// </summary>
public sealed class Surfs
{
    private const int MostQuads = 256;

    // Metres at the sides over which the ocean's waves turn into the simulated ones. Less than the band that is steered to them.
    private const float Blend = 6f;

    // Metres below the still sea where there is no terrain.
    private const float NoGround = -10f;

    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Shown> _slots = new();
    private readonly Action<Shown> _release;
    private World3D? _world3D;

    internal Surfs(World world)
    {
        _world = world;
        _query = world.Query<Surf, LocalTransform>();
        _release = Drop;
    }

    /// <summary>The tree whose world it is, for the renderer.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>The water of an entity.</summary>
    /// <param name="entity">The entity with the <see cref="Surf"/>.</param>
    /// <returns>Null when it has none or it is not there yet.</returns>
    public SurfWater? Of(Entity entity) =>
        _world.TryGet<Surf>(entity, out var surf) && _slots.IsOf(surf.Slot, entity) ? _slots[surf.Slot].Water : null;

    /// <inheritdoc cref="Rivers.Sync"/>
    internal bool Sync(World3D world3D)
    {
        if ((_slots.InUse == 0 && _query.IsEmpty) || Tree?.Servers.Render is not { Vulkan: not null } render)
            return false;
        _world3D = world3D;
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<Surf>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                {
                    slot = _slots.Give(entity, static () => new Shown());
                    chunk.Column<Surf>()[i].Slot = slot;
                }

                var it = _slots[slot];
                (it.Owner, it.Given, it.Place) = (entity, rows[i], EntityPlace.Transform3D(chunk, i, world3D.OriginCell));
            }
        }

        _slots.TakeBack(_release);
        var spawned = false;
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { } it)
                continue;
            var settings = it.Given.Settings;
            var ocean = _world.Oceans.Around(it.Place.Origin);
            if (it.Water is { } old && (old.Settings != settings || ocean is null != it.Ocean is null))
                Drop(it);
            it.Ocean = ocean;
            if (it.Water is null && GroundUnder(it.Place, settings) is { } ground)
            {
                it.Water = new SurfWater(render, settings, ground, default, inOcean: ocean is not null);
                if (ocean is not null)
                    continue;
                var quads = Math.Min(settings.Cells, MostQuads);
                var sheet = new PlaneMesh { Size = new Vector2(settings.Size), SubdivideWidth = quads - 1, SubdivideDepth = quads - 1 };
                it.Sheet = Generated.Spawn(_world, it.Owner, LocalTransform.Identity,
                    new MeshInstance(ResourceHandle.Of<Mesh>(sheet), ResourceHandle.Of<Material>(it.Water.Material)) { CastsShadows = false, Visible = it.Given.Visible });
                spawned = true;
            }

            if (!it.Sheet.IsNull && _world.Read<MeshInstance>(it.Sheet).Visible != it.Given.Visible)
                _world.Get<MeshInstance>(it.Sheet).Visible = it.Given.Visible;
        }

        return spawned;
    }

    /// <summary>Lets the water run and gives it to the ocean to draw. Once a frame, when transforms are final.</summary>
    /// <param name="delta">Seconds; 0 while the game is paused.</param>
    internal void Advance(float delta)
    {
        if (_world3D is not { } world3D)
            return;
        var shown = default(SurfPatch);
        for (var i = 1; i <= _slots.Last; i++)
        {
            if (_slots.Find(i) is not { Water: { } water } it)
                continue;
            if (it.Ocean is { } ocean)
            {
                var across = Vector3.TransformNormal(Vector3.UnitX, it.Place.ToMatrix4x4());
                var (middle, axis) = (new Vector2(it.Place.Origin.X, it.Place.Origin.Z), Vector2.Normalize(new Vector2(across.X, across.Z)));
                water.FollowOcean(new OceanFrame(OceanWaves.Under(ocean.Material, world3D.ActiveEnvironment), middle, axis, Tree!.ShaderTime));
                if (it.Given.Visible && shown.Cells is null)
                {
                    var from = middle - new Vector2(world3D.RenderOrigin.X, world3D.RenderOrigin.Z);
                    shown = new SurfPatch(water.Shared, new Vector4(from, axis.X, axis.Y), new Vector4(water.Settings.Size, water.Settings.Cells, Blend, 0f));
                }
            }

            water.Advance(delta); // in a pause too: it has to be told that no step is due
        }

        world3D.Surf = shown;
    }

    internal void Clear()
    {
        _slots.Clear(_release);
        if (_world3D is { } world3D)
            world3D.Surf = default;
        _world3D = null;
    }

    // Above the still sea, by cell; null while there is no terrain under the middle.
    private float[]? GroundUnder(in Transform3D place, in SurfSettings settings)
    {
        var terrains = _world.Terrains;
        if (!terrains.TryGetHeight(place.Origin.X, place.Origin.Z, out _))
            return null;
        var cells = settings.Cells;
        var ground = new float[cells * cells];
        var model = place.ToMatrix4x4();
        for (var z = 0; z < cells; z++)
            for (var x = 0; x < cells; x++)
            {
                var at = Vector3.Transform(new Vector3(x + 0.5f, 0f, z + 0.5f) * (settings.Size / cells) - new Vector3(settings.Size / 2f, 0f, settings.Size / 2f), model);
                ground[z * cells + x] = terrains.TryGetHeight(at.X, at.Z, out var height) ? height - place.Origin.Y : NoGround;
            }

        return ground;
    }

    private void Drop(Shown it)
    {
        Generated.Despawn(_world, ref it.Sheet);
        if (it.Water is { } water)
        {
            ResourceHandle.Release(water.Material);
            water.Dispose();
        }

        it.Water = null;
    }

    private sealed class Shown
    {
        public Entity Owner;
        public Surf Given;
        public Transform3D Place;
        public SurfWater? Water;
        public Entity Sheet; // without an ocean
        public OceanSurface? Ocean;
    }
}
