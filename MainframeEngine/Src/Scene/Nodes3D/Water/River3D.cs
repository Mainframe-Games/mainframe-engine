using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A spline stream (G8c): a <see cref="Curve3D"/> (anchor Y = water surface, per-point width and depth) generates a
/// ribbon mesh at the downhill-clamped surface height, with flow speed from the slope, and answers water queries
/// (<see cref="IWaterBody3D"/>, registered with <see cref="World3D.Water"/> while in the tree).
/// </summary>
/// <remarks>
/// <para>The river regenerates when the curve raises <see cref="Resource.Changed"/> or a Shape or Flow export changes;
/// nothing is generated per frame. Generation is <see cref="RiverBuilder"/> (plain C#). The ribbon is an internal,
/// unowned (so unsaved) <see cref="MeshInstance3D"/> child named <c>Ribbon</c>, created when the river is ready.</para>
/// <para>The ribbon renders with <see cref="Material"/>, by default a <see cref="WaterMaterial3D"/>; its
/// <see cref="MeshSurface.Custom0"/> stream carries the column depth, flow and foam. <see cref="Carve"/> cuts the channel
/// into a <see cref="Terrain3D"/> (ADR 0159). Where the profile drops steeply (<see cref="FallSlope"/>,
/// <see cref="FallMinHeight"/>) the ribbon stops at the lip and a fall takes over (ADR 0173): a ballistic jet to the foot
/// drawn with <see cref="FallMaterial"/> (an unowned child <c>Falls</c>), plunge foam on the ribbon below it and, with
/// <see cref="Spray"/>, <see cref="SprayCards3D"/> at its foot (unowned children <c>Spray</c>, <c>Spray2</c>, …). Pond
/// joins and audio come later (docs/worlds/water.md). Rivers are meant to be translated and turned about Y; queries and
/// carving assume no tilt or scale.</para>
/// </remarks>
[EditorIcon("ripple", Family = EditorIconFamily.Space3D)]
public class River3D : Node3D, IWaterBody3D
{
    private readonly RiverWater _water = new();
    private readonly List<SprayCards3D> _sprays = [];
    private Material? _material;
    private MeshInstance3D? _ribbon;
    private MeshInstance3D? _fallsNode;
    private Material? _fallMaterial;
    private SprayMaterial3D? _sprayMaterial;
    private World3D? _world;

    public River3D()
    {
        _water.Invalidated += OnInvalidated;
    }

    /// <summary>The river itself: its meshes and the answers to water queries, whoever shows it.</summary>
    internal RiverWater Water
    {
        get
        {
            if (_water.EnsureBuilt())
                Show();
            _water.Place = GlobalTransform;
            return _water;
        }
    }

    /// <summary>The centreline; anchor Y is the water surface height, per-point width and depth shape the channel.</summary>
    [Export]
    public Curve3D? Curve { get => _water.Curve; set => _water.Curve = value; }

    /// <summary>The ribbon's material (null: a default <see cref="WaterMaterial3D"/>).</summary>
    [Export]
    public Material? Material
    {
        get => _material;
        set
        {
            _material = value;
            if (_ribbon is not null)
                _ribbon.MaterialOverride = _material ?? RiverWater.DefaultMaterial;
        }
    }

    /// <summary>Distance between cross-sections in metres (Shape).</summary>
    [Export(Range = "0.1,10,0.05")]
    public float SectionLength { get => _water.Settings.SectionLength; set => _water.Settings = _water.Settings with { SectionLength = MathF.Max(value, 0.05f) }; }

    /// <summary>Quads across the ribbon (Shape).</summary>
    [Export(Range = "1,32,1")]
    public int CrossSegments { get => _water.Settings.CrossSegments; set => _water.Settings = _water.Settings with { CrossSegments = Math.Clamp(value, 1, 64) }; }

    /// <summary>Metres of river per UV.v repeat (Shape).</summary>
    [Export(Range = "0.1,100,0.1")]
    public float UvLength { get => _water.Settings.UvLength; set => _water.Settings = _water.Settings with { UvLength = MathF.Max(value, 0.01f) }; }

    /// <summary>Clamp the surface heights so they never rise downstream (Shape; the curve itself is unchanged).</summary>
    [Export]
    public bool EnforceDownhill { get => _water.Settings.EnforceDownhill; set => _water.Settings = _water.Settings with { EnforceDownhill = value }; }

    /// <summary>Slowest flow in m/s (Flow): still stretches still drift.</summary>
    [Export(Range = "0,10,0.05")]
    public float MinSpeed { get => _water.Settings.MinSpeed; set => _water.Settings = _water.Settings with { MinSpeed = MathF.Max(value, 0f) }; }

    /// <summary>Fastest flow in m/s (Flow).</summary>
    [Export(Range = "0,20,0.1")]
    public float MaxSpeed { get => _water.Settings.MaxSpeed; set => _water.Settings = _water.Settings with { MaxSpeed = MathF.Max(value, 0f) }; }

    /// <summary>Speed gained per √slope (Flow): speed = MinSpeed + this × √slope, clamped (1 % ≈ 0.9 m/s, 10 % ≈ 2.2 m/s).</summary>
    [Export(Range = "0,50,0.1")]
    public float SpeedPerSqrtSlope { get => _water.Settings.SpeedPerSqrtSlope; set => _water.Settings = _water.Settings with { SpeedPerSqrtSlope = MathF.Max(value, 0f) }; }

    /// <summary>Arc length in metres over which the slope is measured (Flow).</summary>
    [Export(Range = "0.1,100,0.1")]
    public float SlopeWindow { get => _water.Settings.SlopeWindow; set => _water.Settings = _water.Settings with { SlopeWindow = MathF.Max(value, 0.01f) }; }

    /// <summary>
    /// Drop per horizontal metre from which the profile is a fall (Falls; ADR 0173): the ribbon stops at the lip and a jet
    /// falls to the foot. 0 turns falls off.
    /// </summary>
    [ExportGroup("Falls")]
    [Export(Range = "0,10,0.05")]
    public float FallSlope { get => _water.Settings.FallSlope; set => _water.Settings = _water.Settings with { FallSlope = MathF.Max(value, 0f) }; }

    /// <summary>The smallest drop in metres a steep run needs to be a fall (Falls).</summary>
    [Export(Range = "0,50,0.05")]
    public float FallMinHeight { get => _water.Settings.FallMinHeight; set => _water.Settings = _water.Settings with { FallMinHeight = MathF.Max(value, 0f) }; }

    /// <summary>The falls' material (null: a default <see cref="WaterfallMaterial3D"/>).</summary>
    [Export]
    public Material? FallMaterial
    {
        get => _fallMaterial;
        set
        {
            _fallMaterial = value;
            if (_fallsNode is not null)
                _fallsNode.MaterialOverride = _fallMaterial ?? RiverWater.DefaultFallMaterial;
        }
    }

    /// <summary>Mist and spray cards (<see cref="SprayCards3D"/>) at the foot of every fall (Falls).</summary>
    [Export]
    public bool Spray
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            UpdateSpray();
        }
    } = true;

    /// <summary>The spray cards' material (null: the default <see cref="SprayMaterial3D"/>).</summary>
    [Export]
    public SprayMaterial3D? SprayMaterial
    {
        get => _sprayMaterial;
        set
        {
            _sprayMaterial = value;
            foreach (var spray in _sprays)
                spray.Material = value;
        }
    }

    /// <summary>
    /// The terrain <see cref="Carve"/> writes into (Carve). Empty: <see cref="Terrain"/> if set, else the first
    /// <see cref="Terrain3D"/> in the tree under the river's start.
    /// </summary>
    [ExportGroup("Carve")]
    [Export]
    public NodePath TerrainPath { get; set; } = "";

    /// <summary>Width in metres of the bank that blends from the channel's lip back to the original ground (Carve).</summary>
    [Export(Range = "0,20,0.1")]
    public float BankWidth { get; set; } = 2f;

    /// <summary>
    /// How far the carved banks stand above the water surface, in metres (Carve): the ribbon's freeboard, so the
    /// shoreline is a clean cut with no z-fighting.
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float ShoreLift { get; set; } = 0.05f;

    /// <summary>
    /// Names the carve record (set by the first <see cref="Carve"/>, cleared by <see cref="Uncarve"/>): the terrain keeps
    /// the original heights under this id (<c>carve_&lt;id&gt;.json</c> beside its layers once it saves).
    /// </summary>
    [Export]
    public string CarveId { get; set; } = "";

    /// <summary>The terrain to carve, set from code (wins over <see cref="TerrainPath"/>; not saved).</summary>
    public Terrain3D? Terrain { get; set; }

    /// <summary>The terrain edit the last carve, re-carve or uncarve recorded (undo with <see cref="TerrainEditRecord.Undo"/>), or null.</summary>
    public TerrainEditRecord? LastCarveEdit { get; private set; }

    /// <summary>
    /// The last carve, re-carve or uncarve as one undoable change (the editor's history entry): the height tiles, the
    /// terrain's carve record and <see cref="CarveId"/>, before and after. Null before the first.
    /// </summary>
    public RiverCarveChange? LastCarveChange { get; private set; }

    /// <summary>Raised after the ribbon and the query data were rebuilt.</summary>
    [Signal]
    public event Action? Regenerated;

    /// <summary>The generated vertex streams (rebuilt on change; valid until the next regeneration).</summary>
    public RiverMeshData MeshData => Water.MeshData;

    /// <summary>Arc length of the river in metres.</summary>
    public float Length => Water.Length;

    /// <summary>The ribbon node (null until the river is ready in a tree).</summary>
    public MeshInstance3D? Ribbon => _ribbon;

    /// <summary>The falls' jets (null until the river is ready in a tree; no mesh without falls).</summary>
    public MeshInstance3D? FallsNode => _fallsNode;

    /// <summary>The falls of the generated river (river-local; ADR 0173).</summary>
    public IReadOnlyList<RiverFall> Falls => Water.Falls;

    /// <summary>The spray cards at the falls' feet (while <see cref="Spray"/> and ready in a tree).</summary>
    public IReadOnlyList<SprayCards3D> SprayNodes => _sprays;

    /// <summary>The flow speed in m/s <paramref name="offset"/> metres along the river.</summary>
    public float FlowSpeedAt(float offset) => Water.FlowSpeedAt(offset);

    /// <summary>The (downhill-clamped) surface height, river-local, <paramref name="offset"/> metres along the river.</summary>
    public float SurfaceHeightAtOffset(float offset) => Water.SurfaceHeightAtOffset(offset);

    /// <summary>Rebuilds the ribbon and the query data now.</summary>
    public void Regenerate()
    {
        _water.Build();
        Show();
    }

    /// <inheritdoc />
    public Aabb WaterBounds => Water.WaterBounds;

    /// <inheritdoc />
    public bool TrySample(Vector3 position, out WaterSample sample) => Water.TrySample(position, out sample);

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _world = GetWorld3D();
        _world?.Water.Register(this);
        if (_ribbon is not null)
            OnInvalidated();
    }

    protected override void OnReady()
    {
        base.OnReady();
        if (_ribbon is null)
        {
            _ribbon = new MeshInstance3D { Name = "Ribbon", MaterialOverride = _material ?? RiverWater.DefaultMaterial };
            AddChild(_ribbon); // unowned: generated, never saved
        }

        if (_fallsNode is null)
        {
            _fallsNode = new MeshInstance3D { Name = "Falls", MaterialOverride = _fallMaterial ?? RiverWater.DefaultFallMaterial };
            AddChild(_fallsNode); // unowned too
        }

        if (!_water.EnsureBuilt())
            UpdateRibbon();
        else
            Show();
    }

    protected override void OnExitTree()
    {
        _world?.Water.Unregister(this);
        _world = null;
        base.OnExitTree();
    }

    // ── Carving ────────────────────────────────────────────────────────────────

    /// <summary>
    /// Carves the river's channel into the terrain as one height edit (<see cref="LastCarveEdit"/>): a parabolic bed
    /// <c>Depth</c> below the surface, banks <see cref="ShoreLift"/> above it blending back to the ground over
    /// <see cref="BankWidth"/> (docs/worlds/water.md). The original heights are kept under <see cref="CarveId"/>, so
    /// carving again first restores them (as <see cref="Recarve"/>). False when there is no terrain under the river.
    /// </summary>
    public bool Carve() => CarveInto(ResolveTerrain());

    /// <summary>Restores the last carve's heights, then carves the current curve; false when there was no carve.</summary>
    public bool Recarve()
    {
        var terrain = ResolveTerrain();
        return terrain?.Data?.GetCarveRecord(CarveId) is not null && CarveInto(terrain);
    }

    /// <summary>Restores the heights the last carve replaced (one edit) and forgets the carve; false when there was none.</summary>
    public bool Uncarve() => ResolveTerrain()?.Ground is { } ground && RiverChannel.Uncarve(ground, CarveId, out var done) && Remember(ground, done, "");

    /// <summary>
    /// Moves every curve point's height to the terrain under it minus <paramref name="depthBelow"/> metres (the water
    /// surface sits in the ground, so a carve makes a channel), in one curve change. For code-made streams: call it
    /// before <see cref="Carve"/> (it samples the current, possibly carved, ground). False without a terrain or curve.
    /// </summary>
    public bool FitToTerrain(float depthBelow = 0.3f) =>
        ResolveTerrain() is { Data: not null } terrain && Curve is { PointCount: > 0 } curve &&
        CurveTerrainFit.Fit(curve, GlobalTransform, terrain, -depthBelow);

    private bool CarveInto(Terrain3D? terrain) =>
        terrain?.Ground is { } ground && RiverChannel.Carve(Water, ground, CarveId, BankWidth, ShoreLift, out var done) && Remember(ground, done, done.Id);

    private bool Remember(TerrainGround ground, in CarveResult done, string id)
    {
        LastCarveEdit = done.Edit;
        LastCarveChange = new RiverCarveChange(this, ground.Data, done.Edit, done.Id, done.Before, done.After, CarveId, id);
        CarveId = id;
        return true;
    }

    /// <summary><see cref="Terrain"/>, else <see cref="TerrainPath"/>, else the first terrain in the tree under the river's start.</summary>
    private Terrain3D? ResolveTerrain()
    {
        if (Terrain is { } explicitTerrain)
            return explicitTerrain;
        if (!TerrainPath.IsEmpty)
            return GetNodeOrNull<Terrain3D>(TerrainPath);
        Node root = this;
        while (root.Parent is { } parent)
            root = parent;
        var start = Curve is { PointCount: > 0 } curve ? GlobalTransform.TransformPoint(curve.GetPointPosition(0)) : GlobalPosition;
        return FindTerrain(root, start.X, start.Z);

        static Terrain3D? FindTerrain(Node node, float x, float z)
        {
            if (node is Terrain3D { Data: not null } terrain && terrain.Contains(x, z))
                return terrain;
            foreach (var child in node.Children)
                if (FindTerrain(child, x, z) is { } found)
                    return found;
            return null;
        }
    }

    private void OnInvalidated()
    {
        if (IsInsideTree && _ribbon is not null && _water.EnsureBuilt())
            Show();
    }

    private void Show()
    {
        UpdateRibbon();
        Regenerated?.Invoke();
    }

    private void UpdateRibbon()
    {
        if (_ribbon is null || _fallsNode is null)
            return;
        _ribbon.Mesh = _water.Ribbon;
        _fallsNode.Mesh = _water.FallSheet;
        UpdateSpray();
    }

    // One SprayCards3D per fall, at its foot, turned to the flow and sized by the river's width and the drop.
    private void UpdateSpray()
    {
        if (_ribbon is null)
            return;
        var falls = Spray ? _water.Falls : [];
        while (_sprays.Count > falls.Count)
        {
            var last = _sprays[^1];
            _sprays.RemoveAt(_sprays.Count - 1);
            last.QueueFree();
        }

        while (_sprays.Count < falls.Count)
        {
            var spray = new SprayCards3D { Name = _sprays.Count == 0 ? "Spray" : $"Spray{_sprays.Count + 1}", Material = _sprayMaterial };
            _sprays.Add(spray);
            AddChild(spray); // unowned: generated, never saved
        }

        for (var i = 0; i < falls.Count; i++)
        {
            var spray = _sprays[i];
            var shape = RiverWater.SprayAt(falls[i], out var position, out var rotation);
            (spray.Position, spray.Rotation) = (position, rotation);
            (spray.Extents, spray.CardSize, spray.Count) = (shape.Extents, shape.CardSize, shape.Count);
        }
    }
}

/// <summary>
/// One <see cref="River3D.Carve"/>, <see cref="River3D.Recarve"/> or <see cref="River3D.Uncarve"/> as an undoable change
/// (<see cref="River3D.LastCarveChange"/>): <see cref="Undo"/> writes the height tiles, the terrain's carve record and the
/// river's <see cref="River3D.CarveId"/> back as they were; <see cref="Redo"/> as they became.
/// </summary>
public sealed class RiverCarveChange
{
    private readonly River3D _river;
    private readonly TerrainData _data;
    private readonly string _key;
    private readonly TerrainCarveRecord? _before, _after;
    private readonly string _idBefore, _idAfter;

    internal RiverCarveChange(River3D river, TerrainData data, TerrainEditRecord? edit, string key, TerrainCarveRecord? before,
        TerrainCarveRecord? after, string idBefore, string idAfter)
    {
        _river = river;
        _data = data;
        Edit = edit;
        _key = key;
        _before = before;
        _after = after;
        _idBefore = idBefore;
        _idAfter = idAfter;
    }

    /// <summary>The heights the change wrote (null when it ran inside an edit someone else had opened).</summary>
    public TerrainEditRecord? Edit { get; }

    public void Undo()
    {
        Edit?.Undo();
        _data.SetCarveRecord(_key, _before);
        _river.CarveId = _idBefore;
    }

    public void Redo()
    {
        Edit?.Redo();
        _data.SetCarveRecord(_key, _after);
        _river.CarveId = _idAfter;
    }
}
