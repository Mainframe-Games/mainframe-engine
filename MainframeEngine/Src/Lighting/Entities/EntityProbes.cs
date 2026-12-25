using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>A reflection probe as its atlas sees it: a <see cref="ReflectionProbe3D"/>, or an entity's.</summary>
internal interface IReflectionProbe
{
    Vector3 Center { get; }
    Vector3 Extents { get; }
    bool BoxProjection { get; }
    float BlendDistance { get; }
    float Intensity { get; }

    /// <summary>Surfaces reflect it.</summary>
    bool Shown { get; }

    /// <summary>It is in the world.</summary>
    bool Placed { get; }

    int CaptureCount { get; set; }
    bool CapturePending { get; set; }

    /// <summary>The atlas holding its capture (render server), or null.</summary>
    ReflectionProbeAtlas? Atlas { get; set; }

    /// <summary>Its cube in <see cref="Atlas"/> minus one (cube 0 is the sky), or −1.</summary>
    int AtlasSlot { get; set; }

    /// <summary>Once a frame: queues a capture when it is time for one.</summary>
    void Poll();
}

/// <summary>The light probes that the renderer binds: a <see cref="LightProbeVolume"/>, or an entity's.</summary>
internal interface ILightProbes
{
    LightProbeData? RenderData { get; }
    float Energy { get; }
    float SkyOcclusion { get; }
    Vector3 OcclusionTintLinear { get; }
    Texture3DGpu? Gpu { get; set; }

    /// <summary>The render server uploads it: a shutdown must free it.</summary>
    void TrackRenderResources(RenderServer server);

    /// <inheritdoc cref="LightProbeVolume.TakeDirtySlices"/>
    bool TakeDirtySlices(out int z0, out int z1, out bool visibility);
}

/// <summary>The <see cref="ReflectionProbe"/>s of a tree's entities (#371): each has an entry among the world's probes.</summary>
internal sealed class EntityReflectionProbes
{
    private readonly Query _query;
    private readonly EntitySlots<Probe> _slots = new();
    private readonly Action<Probe> _release;
    private World3D? _world3D;
    private long _sunSteps;

    public EntityReflectionProbes(World world)
    {
        _query = world.Query<ReflectionProbe, LocalTransform>();
        _release = Release;
    }

    private sealed class Probe : IReflectionProbe
    {
        public Vector3 Center { get; set; }
        public Vector3 Extents { get; set; }
        public bool BoxProjection { get; set; }
        public float BlendDistance { get; set; }
        public float Intensity { get; set; }
        public bool Shown => Placed;
        public bool Placed { get; set; }
        public int CaptureCount { get; set; }
        public bool CapturePending { get; set; }
        public ReflectionProbeAtlas? Atlas { get; set; }
        public int AtlasSlot { get; set; } = -1;

        public void Poll()
        {
        }
    }

    /// <param name="sunSteps">How often the sun of the <see cref="DayCycle"/> has moved.</param>
    public void Gather(World3D world3D, long sunSteps)
    {
        var sunMoved = _sunSteps != sunSteps;
        _sunSteps = sunSteps;
        if (!ReferenceEquals(_world3D, world3D))
        {
            Clear();
            _world3D = world3D;
        }

        _slots.Begin();
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<ReflectionProbe>();
            for (var i = 0; i < rows.Length; i++)
            {
                ref readonly var row = ref rows[i];
                var entity = chunk.Entities[i];
                var has = _slots.Meet(row.Slot, entity);
                // The old one goes with its last capture: a new entity must not show it.
                var slot = has ? row.Slot : _slots.Give(entity, static () => new Probe());
                var probe = _slots[slot];
                if (!has)
                {
                    probe.CaptureCount = 0;
                    probe.CapturePending = true;
                    probe.Placed = true;
                    _world3D.AddReflectionProbe(probe);
                }

                probe.CapturePending |= row.Updating || (sunMoved && row.FollowsSun);
                probe.Center = EntityPlace.Model(chunk, i, world3D.OriginCell).Translation;
                (probe.Extents, probe.BoxProjection, probe.BlendDistance, probe.Intensity) = (row.Extents, row.BoxProjection, row.BlendDistance, row.Intensity);
                if (has && !row.Updating && row.CaptureCount == probe.CaptureCount)
                    continue;
                ref var written = ref chunk.Column<ReflectionProbe>()[i];
                (written.Slot, written.Updating, written.CaptureCount) = (slot, false, probe.CaptureCount);
            }
        }

        _slots.TakeBack(_release);
    }

    public void Clear() => _slots.Clear(_release);

    private void Release(Probe probe)
    {
        _world3D?.RemoveReflectionProbe(probe);
        probe.Placed = false;
        probe.Atlas = null; // the atlas frees the cube
        probe.AtlasSlot = -1;
    }
}

/// <summary>The <see cref="LightProbes"/> of a tree's entities (#371): the first with data is the world's.</summary>
internal sealed class EntityLightProbes(World world) : ILightProbes, IRenderResourceOwner
{
    private readonly Query _query = world.Query<LightProbes>();
    private World3D? _world3D;
    private RenderServer? _server;
    private Color _tint;
    private Entity _shown;

    public LightProbeData? RenderData { get; private set; }
    public float Energy { get; private set; }
    public float SkyOcclusion { get; private set; }
    public Vector3 OcclusionTintLinear { get; private set; }
    public Texture3DGpu? Gpu { get; set; }

    public void Gather(World3D world3D)
    {
        RenderData = null;
        foreach (var chunk in _query)
        {
            var rows = chunk.ReadColumn<LightProbes>();
            for (var i = 0; i < rows.Length; i++)
            {
                ref readonly var row = ref rows[i];
                if (RenderData is not null || row.Data.Value is not { HasData: true } data)
                    continue;
                (RenderData, _shown) = (data, chunk.Entities[i]);
                (Energy, SkyOcclusion) = (row.Energy, row.SkyOcclusion);
                if (OcclusionTintLinear == default || _tint != row.OcclusionTint)
                    OcclusionTintLinear = ColorSpace.SrgbToLinear(new Vector3(row.OcclusionTint.R, row.OcclusionTint.G, row.OcclusionTint.B));
                _tint = row.OcclusionTint;
            }
        }

        if (RenderData is null)
        {
            Clear();
        }
        else if (!ReferenceEquals(_world3D, world3D))
        {
            Clear(keepData: true);
            _world3D = world3D;
            world3D.EntityProbes = this;
        }
    }

    public void TrackRenderResources(RenderServer server)
    {
        if (ReferenceEquals(_server, server))
            return;
        _server?.Untrack(this);
        _server = server;
        server.Track(this);
    }

    public bool TakeDirtySlices(out int z0, out int z1, out bool visibility) => world.LightProbeBakes.TakeDirtySlices(_shown, out z0, out z1, out visibility);

    public void Clear() => Clear(keepData: false);

    private void Clear(bool keepData)
    {
        if (!keepData)
            RenderData = null;
        if (_world3D is not null)
            _world3D.EntityProbes = null;
        _world3D = null;
        Gpu?.Dispose(); // deletion-queued: frames in flight keep it
        Gpu = null;
        _server?.Untrack(this);
        _server = null;
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        Gpu?.Dispose();
        Gpu = null;
        _server = null;
    }
}

/// <summary>What the entities of a world add to the world of a viewport besides particles: a camera, an environment, meshes, lights, decals, labels and probes. Gathered once a frame, when transforms are final.</summary>
internal sealed class EntityLighting(SceneViewport viewport, World world)
{
    private readonly EntityCamera _camera = new(viewport, world);
    private readonly EntityLights<DirectionalLightSource, DirectionalLight> _suns = new(world);
    private readonly EntityLights<OmniLightSource, PointLight> _omnis = new(world);
    private readonly EntityLights<SpotLightSource, SpotLight> _spots = new(world);
    private readonly EntityMeshes _meshes = new(world);
    private readonly EntityDecals _decals = new(world);
    private readonly EntityLabels _labels = new(world);
    private readonly EntityReflectionProbes _reflections = new(world);
    private readonly EntityLightProbes _probes = new(world);
    private readonly DayCycles _days = new(world);

    public void Gather()
    {
        var world3D = viewport.World3D;
        _camera.Gather();
        world3D.ShowEnvironment(world.HasResource<SceneEnvironment>() ? world.Resource<SceneEnvironment>() : null);
        _suns.Gather(world3D);
        if (_days.TrySun(out var sun, out var sunSteps) && _suns.LightOf(world, sun) is { } light)
            world3D.Lights.PutFirst(light);
        _omnis.Gather(world3D);
        _spots.Gather(world3D);
        _meshes.ShowIn(world3D); // the renderer reads them
        _decals.Gather(world3D);
        _labels.Gather(world3D);
        _reflections.Gather(world3D, sunSteps);
        world.LightProbeBakes.Update();
        _probes.Gather(world3D);
    }

    public void Clear()
    {
        _camera.Clear();
        viewport.World3D.ShowEnvironment(null);
        _suns.Clear();
        _omnis.Clear();
        _spots.Clear();
        _meshes.Clear();
        _decals.Clear();
        _labels.Clear();
        _reflections.Clear();
        _probes.Clear();
    }
}
