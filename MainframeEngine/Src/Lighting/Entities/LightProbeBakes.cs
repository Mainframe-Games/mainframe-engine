using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The bakes of a world's <see cref="LightProbeBake"/>s (docs/rendering/lights-of-entities.md#baking-probes). A system takes it as <c>ResMut&lt;LightProbeBakes&gt;</c> to
/// start one, or to tell it that something was built or torn down; it is in every world of a scene tree. A bake sees the entities where they were at the end of the last
/// frame, and the nodes beside them. A system that calls <see cref="Bake"/> or <see cref="BakeInBackground"/> should take the <see cref="World"/>, so that it runs alone.
/// </summary>
public sealed class LightProbeBakes
{
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Volume> _slots = new();

    internal LightProbeBakes(World world)
    {
        _world = world;
        _query = world.Query<LightProbeBake, LocalTransform>();
    }

    /// <summary>The tree whose nodes are baked too; null without one.</summary>
    internal SceneTree? Tree { get; set; }

    /// <summary>Bakes the probes of an entity now, on every core, and waits for it. They are in memory: save them with <see cref="LightProbeData.Save"/>.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    /// <param name="progress">Is told how far it is, from 0 to 1, from other threads.</param>
    /// <param name="cancellation">Ends it.</param>
    public ProbeBakeResult Bake(Entity volume, IProgress<float>? progress = null, CancellationToken cancellation = default) => Of(volume).Baking.Bake(progress, cancellation);

    /// <summary>
    /// Bakes the probes of an entity while the game goes on. The scene is read now; <see cref="LightProbesBaked"/> tells when the probes are there. The old ones are drawn
    /// until then. A bake that is running is given up.
    /// </summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public void BakeInBackground(Entity volume) => Of(volume).Baking.BakeInBackground();

    /// <summary>Gives up the bake that is running in the background.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public void Cancel(Entity volume) => Of(volume).Baking.CancelBake();

    /// <summary>
    /// Something changed inside <paramref name="region"/>, such as a building that was placed or removed: the probes near it are baked again in the next frames, in the
    /// background (ADR 0310). For something that moved, call it for both places. <see cref="LightProbesRebaked"/> tells when all is done.
    /// </summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    /// <param name="region">The bounds of what changed.</param>
    public void Invalidate(Entity volume, Aabb region) => Of(volume).Baking.Invalidate(region);

    /// <summary>As <see cref="Invalidate(Entity, Aabb)"/>, for every volume of the world.</summary>
    /// <param name="region">The bounds of what changed.</param>
    public void Invalidate(Aabb region)
    {
        for (var i = 1; i <= _slots.Last; i++)
            _slots.Find(i)?.Baking.Invalidate(region);
    }

    /// <summary>Whether a bake is running in the background.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public bool IsBaking(Entity volume) => Find(volume) is { Baking.IsBaking: true };

    /// <summary>Whether some of what was invalidated has yet to be baked again.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public bool IsRebaking(Entity volume) => Find(volume) is { Baking.IsRebaking: true };

    /// <summary>How far the bake in the background is, from 0 to 1.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public float ProgressOf(Entity volume) => Find(volume)?.Baking.Progress ?? 0f;

    /// <summary>Why the last bake in the background failed; null when it did not.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public string? ErrorOf(Entity volume) => Find(volume)?.Baking.LastError;

    /// <summary>Whether the probes of an entity were baked from the scene as it is now. It reads the whole scene.</summary>
    /// <param name="volume">The entity with the <see cref="LightProbeBake"/>.</param>
    public bool IsCurrent(Entity volume) => Of(volume).Baking.IsBakeCurrent();

    /// <summary>What bakes for an entity, for tests.</summary>
    internal ProbeBaking BakingOf(Entity volume) => Of(volume).Baking;

    /// <summary>The entities that bake, by where they were spawned.</summary>
    internal List<Entity> Volumes()
    {
        var volumes = new List<Entity>();
        foreach (var chunk in _query)
            volumes.AddRange(chunk.Entities);
        volumes.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        return volumes;
    }

    /// <summary>What of an entity's probes changed since they were last uploaded.</summary>
    internal bool TakeDirtySlices(Entity volume, out int z0, out int z1, out bool visibility)
    {
        if (Find(volume) is { } it)
            return it.Baking.TakeDirtySlices(out z0, out z1, out visibility);
        (z0, z1, visibility) = (0, 0, false);
        return false;
    }

    /// <summary>Once a frame, when transforms and lights are final.</summary>
    internal void Update()
    {
        if (_slots.InUse == 0 && _query.IsEmpty)
            return;
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<LightProbeBake>();
            for (var i = 0; i < rows.Length; i++)
            {
                var entity = chunk.Entities[i];
                var slot = rows[i].Slot;
                if (!_slots.Meet(slot, entity))
                    chunk.Column<LightProbeBake>()[i].Slot = slot = Give(entity);
                _slots[slot].Take(rows[i], EntityPlace.In3D(chunk, i, Origin));
            }
        }

        _slots.TakeBack(static it => it.Baking.Stop());
        for (var i = 1; i <= _slots.Last; i++)
            _slots.Find(i)?.Update(); // which can give the entity a component
    }

    internal void Clear() => _slots.Clear(static it => it.Baking.Stop());

    private WorldCell Origin => Tree?.Root.World3D.OriginCell ?? default;

    private int Give(Entity entity)
    {
        var slot = _slots.Give(entity, () => new Volume(this));
        _slots[slot].Start(entity);
        return slot;
    }

    private Volume? Find(Entity entity) =>
        _world.TryGet<LightProbeBake>(entity, out var row) && _slots.IsOf(row.Slot, entity) ? _slots[row.Slot] : null;

    // As it is now, also before the first frame of the entity.
    private Volume Of(Entity entity)
    {
        if (_world.TryGet<LightProbeBake>(entity, out var row) && !_slots.IsOf(row.Slot, entity))
            _world.PropagateTransforms(); // what was spawned with it has no place yet either
        if (!_world.TryGet(entity, out row) || !EntityPlace.TryPlace(_world, entity, Origin, out var place))
            throw new ArgumentException("The entity has no LightProbeBake, or no LocalTransform.", nameof(entity));
        if (!_slots.IsOf(row.Slot, entity))
            _world.Get<LightProbeBake>(entity).Slot = row.Slot = Give(entity);
        var it = _slots[row.Slot];
        it.Take(row, place.Origin);
        return it;
    }

    private sealed class Volume(LightProbeBakes bakes) : IProbeBakeOwner
    {
        private static readonly LightProbeBakeSettings s_default = new();

        private Entity _entity;
        private LightProbeBake _given;
        private LightProbeData? _known; // the last that the entity had
        private LightProbeData? _made;

        public ProbeBaking Baking { get; private set; } = null!;

        public string Name => $"entity {_entity}";

        public Vector3 Centre { get; private set; }

        public Vector3 Size => _given.Size;

        public LightProbeBakeSettings Settings => _given.Settings.Value ?? s_default;

        public bool BakeWhenStale => _given.WhenStale;

        public SceneEnvironment? Environment =>
            bakes.Tree?.Root.World3D.ActiveEnvironment ?? (bakes._world.HasResource<SceneEnvironment>() ? bakes._world.Resource<SceneEnvironment>() : null);

        public LightProbeData? Data
        {
            get => bakes._world.TryGet<LightProbes>(_entity, out var probes) ? probes.Data.Value : null;
            set
            {
                var handle = value is null ? default : ResourceHandle.Of(value);
                if (bakes._world.Has<LightProbes>(_entity))
                    bakes._world.Get<LightProbes>(_entity).Data = handle;
                else
                    bakes._world.Add(_entity, new LightProbes(handle));
                if (_made is { } old && !ReferenceEquals(old, value))
                    ResourceHandle.Release(old); // nobody else was given it
                (_known, _made) = (value, value);
            }
        }

        public void Start(Entity entity)
        {
            (_entity, _known, _made) = (entity, null, null);
            Baking = new ProbeBaking(this);
        }

        public void Take(in LightProbeBake given, Vector3 centre) => (_given, Centre) = (given, centre);

        public void Update()
        {
            var data = Data;
            if (!ReferenceEquals(data, _known))
            {
                _known = data;
                Baking.DataChanged();
            }

            Baking.Update();
        }

        public void Read(ProbeBakeSceneBuilder scene)
        {
            var world = bakes._world;
            if (Settings.Layout == ProbeLayout.TerrainFollowing && world.TryGet<Terrain>(_given.Terrain, out var terrain) && terrain.Data.Value is { } ground
                && EntityPlace.TryPlace(world, _given.Terrain, bakes.Origin, out var place))
                scene.AddTerrain(ground, place.Origin, terrain.Material.Value); // before any other
            if (bakes.Tree is { } tree)
            {
                foreach (var child in tree.Root.Children)
                    scene.AddTree(child);
            }

            scene.AddWorld(world, bakes.Origin);
        }

        public bool TryGetSun(out ProbeSun sun)
        {
            var world = bakes._world;
            foreach (var chunk in world.Query<DayCycle>())
            {
                var cycle = chunk.ReadColumn<DayCycle>()[0];
                var radiance = world.TryGet<DirectionalLightSource>(cycle.Sun, out var light) ? ColorSpace.SrgbToLinear(light.Color) * light.Energy : Vector3.Zero;
                sun = new ProbeSun(new ProbeSunPath(cycle.Latitude, cycle.DayOfYear, cycle.NorthDegrees), cycle.SunSteps, cycle.StepTimeOfDay, radiance);
                return true;
            }

            sun = default;
            return false;
        }

        public void OnBaked() => bakes._world.EventsOf<LightProbesBaked>().Send(new LightProbesBaked(_entity));

        public void OnRebaked() => bakes._world.EventsOf<LightProbesRebaked>().Send(new LightProbesRebaked(_entity));
    }
}
