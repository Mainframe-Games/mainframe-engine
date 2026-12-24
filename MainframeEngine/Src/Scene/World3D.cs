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
    private readonly List<IReflectionProbe> _reflectionProbes = [];
    private readonly List<TerrainGround> _grounds = [];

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

    /// <summary>The 3D navigation map of this world (G3.11), created by the <see cref="NavigationServer3D"/> for its first entity.</summary>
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

    /// <summary>Water queries over this world's water bodies (<see cref="Ecs.River"/>, …): depth, surface height, flow.</summary>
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

    /// <summary>
    /// The settings the world is rendered with: in the world of the tree's root the <see cref="SceneEnvironment"/> resource of
    /// <see cref="SceneTree.World"/>; null without.
    /// </summary>
    public SceneEnvironment? ActiveEnvironment { get; private set; }

    /// <summary>Takes the environment a game of systems gave its world (null: none), and lets go of the last one.</summary>
    internal void ShowEnvironment(SceneEnvironment? environment)
    {
        if (ReferenceEquals(environment, ActiveEnvironment))
            return;
        if (ActiveEnvironment is { } last)
        {
            last.World = null;
            last.ReleaseSky();
        }

        ActiveEnvironment = environment;
        if (environment is null)
            return;
        environment.World = this;
        Lights.AmbientColor = environment.AmbientColor;
    }

    /// <summary>
    /// An editor preview (G8b.3, the tree inspector's wind toggle): while the world has no wind of its own
    /// (<see cref="SceneEnvironment.WindStrength"/> 0 or no environment), foliage draws in a steady breeze (strength 1,
    /// the environment's default direction and frequency). Off by default; never saved.
    /// </summary>
    public bool PreviewWind { get; set; }

    /// <summary>
    /// The wind and fog the frame's shaders get: <see cref="ActiveEnvironment"/>'s
    /// (<see cref="SceneEnvironment.GetFrameEnvironment"/>), with the <see cref="PreviewWind"/> breeze when it is on.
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

    /// <summary>The baked light probes this world's lit surfaces sample (ADR 0170), while an entity has some.</summary>
    internal EntityLightProbes? EntityProbes { get; set; }

    /// <summary>The reflection probes in this world (ADR 0307), in the order they entered.</summary>
    internal List<IReflectionProbe> ReflectionProbeList => _reflectionProbes;

    /// <summary>The GPU atlas of the probes' captures (the render server's; null without probes or a renderer).</summary>
    internal ReflectionProbeAtlas? ReflectionAtlas { get; set; }

    internal void AddReflectionProbe(IReflectionProbe probe)
    {
        _reflectionProbes.Add(probe);
        if (_reflectionProbes.Count == ShaderLimits.MaxReflectionProbes + 1)
            Log.Warning($"World has more than {ShaderLimits.MaxReflectionProbes} reflection probes; the first {ShaderLimits.MaxReflectionProbes} are used.");
    }

    internal void RemoveReflectionProbe(IReflectionProbe probe) => _reflectionProbes.Remove(probe);

    /// <summary>The first shown ground with a macro texture, which this world's surfaces with a <see cref="StandardMaterial3D.TerrainBlend"/> blend towards (ADR 0175), or null.</summary>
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

    /// <summary>The ground in this world.</summary>
    internal IReadOnlyList<TerrainGround> Grounds => _grounds;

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

    /// <summary>The labels of the entities shown in this world, or null.</summary>
    internal EntityLabels? EntityLabels { get; set; }

    /// <summary>Whether <see cref="Text3DRenderer"/> has anything to look at.</summary>
    internal bool HasLabels => EntityLabels is { Rows.Length: > 0 };

    /// <summary>The frame the batched text renderer last prepared this world's labels in.</summary>
    internal ulong TextPreparedFrame = ulong.MaxValue;

    internal void AddGround(TerrainGround ground)
    {
        if (!_grounds.Contains(ground))
            _grounds.Add(ground);
    }

    internal void RemoveGround(TerrainGround ground) => _grounds.Remove(ground);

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

    /// <summary>The navigation map of this world, created by the <see cref="NavigationServer2D"/> for its first entity.</summary>
    public NavigationMap2D? NavigationMap { get; internal set; }
}
