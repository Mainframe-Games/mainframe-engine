using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The render scenario of a <see cref="SceneViewport"/> (Godot's <c>World3D</c>): the visuals, lights and
/// environment registered by nodes inside it. The <see cref="RenderServer"/> draws it with the viewport's
/// camera. Separate viewports (the editor's scene views) get separate worlds.
/// </summary>
public sealed class World3D
{
    private readonly List<VisualInstance3D> _visuals = [];
    private readonly List<GeometryInstance3D> _geometry = [];
    private RenderWorld? _renderWorld;
    private readonly List<WorldEnvironment> _environments = [];
    private SceneEnvironment? _resourceEnvironment;
    private readonly List<LightProbeVolume> _probeVolumes = [];
    private readonly List<ReflectionProbe3D> _reflectionProbes = [];
    private readonly List<IReflectionProbe> _allReflectionProbes = [];
    private readonly List<Decal> _decals = [];
    private readonly List<Terrain3D> _terrains = [];
    private readonly List<TerrainGround> _grounds = [];
    private readonly List<Label3D> _labels = [];

    public World3D()
    {
        DirectSpaceState = new PhysicsDirectSpaceState3D(this);
    }

    /// <summary>
    /// Raycasts, shape casts and overlap queries against this world's physics (Godot's
    /// <c>World3D.direct_space_state</c>). Finds nothing until a physics body has entered the world.
    /// </summary>
    public PhysicsDirectSpaceState3D DirectSpaceState { get; }

    /// <summary>The physics space simulating this world, created by the <see cref="PhysicsServer3D"/> for its first body.</summary>
    public PhysicsSpace3D? PhysicsSpace { get; internal set; }

    /// <summary>The 3D navigation map of this world (G3.11), created by the <see cref="NavigationServer3D"/> for its first region or agent.</summary>
    public NavigationMap3D? NavigationMap { get; internal set; }

    /// <summary>
    /// The cell the positions of this world's nodes are relative to the middle of (docs/engine/transforms.md#cells). Set it before
    /// placing nodes in a part of the world kilometres from the origin: their positions are then small numbers again. A change does
    /// not touch the nodes' positions, so it moves all of them.
    /// </summary>
    public WorldCell OriginCell
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            OriginChanges++;
        }
    }

    /// <summary>What this frame's positions on the GPU are relative to, in the nodes' coordinates; the render server moves it.</summary>
    internal Vector3 RenderOrigin { get; set; }

    /// <summary>How often an <see cref="OriginCell"/> of any world changed.</summary>
    internal static int OriginChanges { get; private set; }

    /// <summary>Water queries over this world's water bodies (<see cref="River3D"/>, …): depth, surface height, flow.</summary>
    public WaterQueries Water { get; } = new();

    /// <summary>Lights registered by light nodes, packed into the lights UBO by the renderer.</summary>
    public LightEnvironment Lights { get; } = new();

    /// <summary>Visual nodes, sorted by <see cref="VisualInstance3D.RenderPriority"/> then tree-entry order.</summary>
    public IReadOnlyList<VisualInstance3D> Visuals => _visuals;

    internal List<VisualInstance3D> VisualList => _visuals;

    /// <summary>The particles of the entities that are drawn in this world; null while there are none.</summary>
    internal ParticleEmitters? EntityParticles { get; set; }

    /// <summary>The <see cref="GeometryInstance3D"/>s among <see cref="Visuals"/> (batched by the mesh renderer), in entry order.</summary>
    public IReadOnlyList<GeometryInstance3D> Geometry => _geometry;

    internal List<GeometryInstance3D> GeometryList => _geometry;

    /// <summary>What the mesh renderer keeps of <see cref="Geometry"/>: one entity per node (created with the first).</summary>
    internal RenderWorld RenderWorld => _renderWorld ??= new RenderWorld();

    /// <summary>The first <see cref="WorldEnvironment"/> in the world (sky and ambient light), or null.</summary>
    public WorldEnvironment? Environment => _environments.Count > 0 ? _environments[0] : null;

    /// <summary>
    /// The settings the world is rendered with: <see cref="Environment"/>'s, else, in the world of the tree's root, the
    /// <see cref="SceneEnvironment"/> resource of <see cref="SceneTree.World"/>; null without either.
    /// </summary>
    public SceneEnvironment? ActiveEnvironment => Environment?.Settings ?? _resourceEnvironment;

    /// <summary>Takes the environment a game of systems gave its world (null: none), and lets go of the last one.</summary>
    internal void ShowEnvironment(SceneEnvironment? environment)
    {
        if (ReferenceEquals(environment, _resourceEnvironment))
            return;
        if (_resourceEnvironment is { } last)
        {
            last.World = null;
            last.ReleaseSky();
        }

        _resourceEnvironment = environment;
        if (environment is not null)
            environment.World = this;
        if (ActiveEnvironment is { } current)
            Lights.AmbientColor = current.AmbientColor;
    }

    /// <summary>
    /// An editor preview (G8b.3, the tree inspector's wind toggle): while the world has no wind of its own
    /// (<see cref="WorldEnvironment.WindStrength"/> 0 or no environment), foliage draws in a steady breeze (strength 1,
    /// the environment's default direction and frequency). Off by default; never saved.
    /// </summary>
    public bool PreviewWind { get; set; }

    /// <summary>
    /// The wind and fog the frame's shaders get: <see cref="Environment"/>'s
    /// (<see cref="WorldEnvironment.GetFrameEnvironment"/>), with the <see cref="PreviewWind"/> breeze when it is on.
    /// </summary>
    public FrameEnvironment GetFrameEnvironment(bool volumetricFog = false, bool volumetricClouds = false)
    {
        var environment = ActiveEnvironment;
        var frame = environment?.GetFrameEnvironment(volumetricFog, volumetricClouds) ?? default;
        if (!PreviewWind || frame.Wind.W > 0f)
            return frame;
        var wind = Vector3.Normalize(new Vector3(1f, 0f, 0.3f));
        return frame with
        {
            Wind = new Vector4(wind, 1f),
            WindParams = environment is null ? new Vector4(0.5f, 0.4f, 24f, 0f) : frame.WindParams,
        };
    }

    /// <summary>
    /// The baked light probes this world's lit surfaces sample (ADR 0170): the first visible <see cref="LightProbeVolume"/>
    /// with data, or null.
    /// </summary>
    public LightProbeVolume? ProbeVolume
    {
        get
        {
            foreach (var volume in _probeVolumes)
                if (volume.RenderData is not null && volume.IsVisibleInTree())
                    return volume;
            return null;
        }
    }

    /// <summary>The light probes of the entities, while one has data; <see cref="ProbeVolume"/> goes first.</summary>
    internal ILightProbes? EntityProbes { get; set; }

    internal void AddProbeVolume(LightProbeVolume volume)
    {
        _probeVolumes.Add(volume);
        if (_probeVolumes.Count == 2)
            Log.Warning($"World has more than one LightProbeVolume; the first visible one with data ('{_probeVolumes[0].Name}') is used.");
    }

    internal void RemoveProbeVolume(LightProbeVolume volume) => _probeVolumes.Remove(volume);

    /// <summary>The reflection probes in this world (ADR 0307), in the order they entered.</summary>
    public IReadOnlyList<ReflectionProbe3D> ReflectionProbes => _reflectionProbes;

    /// <summary><see cref="ReflectionProbes"/> and those of entities, in the order they entered.</summary>
    internal List<IReflectionProbe> ReflectionProbeList => _allReflectionProbes;

    /// <summary>The GPU atlas of the probes' captures (the render server's; null without probes or a renderer).</summary>
    internal ReflectionProbeAtlas? ReflectionAtlas { get; set; }

    internal void AddReflectionProbe(IReflectionProbe probe)
    {
        _allReflectionProbes.Add(probe);
        if (probe is ReflectionProbe3D node)
            _reflectionProbes.Add(node);
        if (_allReflectionProbes.Count == ShaderLimits.MaxReflectionProbes + 1)
            Log.Warning($"World has more than {ShaderLimits.MaxReflectionProbes} reflection probes; the first {ShaderLimits.MaxReflectionProbes} are used.");
    }

    internal void RemoveReflectionProbe(IReflectionProbe probe)
    {
        _allReflectionProbes.Remove(probe);
        if (probe is ReflectionProbe3D node)
            _reflectionProbes.Remove(node);
    }

    /// <summary>
    /// The terrain whose macro texture this world's surfaces blend towards (ADR 0175,
    /// <see cref="StandardMaterial3D.TerrainBlend"/>): the first visible <see cref="Terrain3D"/> with a
    /// <see cref="Terrain3D.MacroTexture"/>, or null.
    /// </summary>
    public Terrain3D? MacroTerrain
    {
        get
        {
            foreach (var terrain in _terrains)
                if (terrain.MacroTexture is not null && terrain.IsVisibleInTree())
                    return terrain;
            return null;
        }
    }

    /// <summary>The ground of a node or an entity whose macro texture surfaces blend towards, or null.</summary>
    internal TerrainGround? MacroGround
    {
        get
        {
            foreach (var ground in _grounds)
                if (ground is { MacroTexture: not null, Shown: true })
                    return ground;
            return null;
        }
    }

    /// <summary>The ground in this world, of nodes and entities.</summary>
    internal IReadOnlyList<TerrainGround> Grounds => _grounds;

    /// <summary>The <see cref="Decal"/>s in this world (G6.5), in entry order.</summary>
    public IReadOnlyList<Decal> Decals => _decals;

    internal List<Decal> DecalList => _decals;

    /// <summary>The decals of the entities that are drawn in this world.</summary>
    internal EntityDecals? EntityDecals { get; set; }

    /// <summary>The meshes of the entities that are drawn in this world.</summary>
    internal EntityMeshes? EntityMeshes { get; set; }

    /// <summary>The Spine skeletons of the entities that are drawn in this world.</summary>
    internal SpineFigures? SpineFigures { get; set; }

    /// <summary>The grids of the entities that are drawn in this world.</summary>
    internal ReferenceGrids? ReferenceGrids { get; set; }

    /// <summary>Whether there is something for the mesh renderer.</summary>
    internal bool HasGeometry => _geometry.Count > 0 || EntityMeshes is { Any: true };

    /// <summary>Whether there is something that may cast a shadow.</summary>
    internal bool HasVisuals => _visuals.Count > 0 || HasGeometry || SpineFigures is { HasCasters: true };

    /// <summary>Every <see cref="Label3D"/> in the world (the batched text renderer draws the unshaded ones, ADR 0258).</summary>
    internal List<Label3D> LabelList => _labels;

    /// <summary>The labels of the entities shown in this world, or null.</summary>
    internal EntityLabels? EntityLabels { get; set; }

    /// <summary>Whether <see cref="Text3DRenderer"/> has anything to look at.</summary>
    internal bool HasLabels => _labels.Count > 0 || EntityLabels is { Rows.Length: > 0 };

    /// <summary>The frame the batched text renderer last prepared this world's labels in.</summary>
    internal ulong TextPreparedFrame = ulong.MaxValue;

    internal void AddDecal(Decal decal) => _decals.Add(decal);

    internal void RemoveDecal(Decal decal) => _decals.Remove(decal);

    internal void AddGround(TerrainGround ground)
    {
        if (!_grounds.Contains(ground))
            _grounds.Add(ground);
    }

    internal void RemoveGround(TerrainGround ground) => _grounds.Remove(ground);

    internal void AddTerrain(Terrain3D terrain) => _terrains.Add(terrain);

    internal void RemoveTerrain(Terrain3D terrain) => _terrains.Remove(terrain);

    internal void AddVisual(VisualInstance3D visual)
    {
        // Stable insert: after every visual with a lower or equal priority.
        var index = _visuals.Count;
        while (index > 0 && _visuals[index - 1].RenderPriority > visual.RenderPriority)
            index--;
        _visuals.Insert(index, visual);
        if (visual is GeometryInstance3D geometry)
        {
            _geometry.Add(geometry);
            RenderWorld.Add(geometry);
        }

        if (visual is Label3D label)
            _labels.Add(label);
    }

    internal void RemoveVisual(VisualInstance3D visual)
    {
        var index = _visuals.LastIndexOf(visual);
        if (index >= 0)
            _visuals.RemoveAt(index);
        if (visual is GeometryInstance3D geometry)
        {
            // Swap-remove: the batcher sorts every frame, so order does not matter (O(1) for large worlds).
            var g = _geometry.LastIndexOf(geometry);
            if (g >= 0)
            {
                _geometry[g] = _geometry[^1];
                _geometry.RemoveAt(_geometry.Count - 1);
                RenderWorld.Remove(geometry);
            }
        }

        if (visual is Label3D label)
            _labels.Remove(label); // order kept: labels sort per view, but equal keys stay in tree order
    }

    internal void ResortVisual(VisualInstance3D visual)
    {
        var index = _visuals.LastIndexOf(visual);
        if (index < 0)
            return;
        _visuals.RemoveAt(index);
        index = _visuals.Count;
        while (index > 0 && _visuals[index - 1].RenderPriority > visual.RenderPriority)
            index--;
        _visuals.Insert(index, visual);
    }

    internal void AddEnvironment(WorldEnvironment environment)
    {
        _environments.Add(environment);
        environment.Settings.World = this;
        if (_environments.Count > 1)
            Log.Warning($"World has more than one WorldEnvironment; '{_environments[0].Name}' is used.");
        Lights.AmbientColor = Environment!.AmbientColor;
    }

    internal void RemoveEnvironment(WorldEnvironment environment)
    {
        _environments.Remove(environment);
        environment.Settings.World = null;
        if (ActiveEnvironment is { } current)
            Lights.AmbientColor = current.AmbientColor;
    }
}

/// <summary>
/// The 2D world of a <see cref="SceneViewport"/>: its 2D physics space and queries. 2D rendering arrives with sprites
/// and the UI (M8).
/// </summary>
public sealed class World2D
{
    public World2D()
    {
        DirectSpaceState = new PhysicsDirectSpaceState2D(this);
    }

    /// <summary>Raycasts, shape casts and overlap queries against this world's 2D physics (pixels).</summary>
    public PhysicsDirectSpaceState2D DirectSpaceState { get; }

    /// <summary>The physics space simulating this world, created by the <see cref="PhysicsServer2D"/> for its first body.</summary>
    public PhysicsSpace2D? PhysicsSpace { get; internal set; }

    /// <summary>The navigation map of this world, created by the <see cref="NavigationServer2D"/> for its first region or agent.</summary>
    public NavigationMap2D? NavigationMap { get; internal set; }
}
