using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using Color = System.Drawing.Color;

/// <summary>What an <see cref="OceanScene"/> run renders and checks (G8c.10/G8c.11, ADR 0298).</summary>
public enum OceanTest
{
    /// <summary>Goldens: the sea plane from the strategy view (50° FOV pitched 50° down) at 70, 260 and 2300 m.</summary>
    Strategy,
    /// <summary>The strategy view with today's sea (the issue's settings): the cost baseline for <c>--perf</c> runs.</summary>
    StrategyToday,
    /// <summary>Straight down at 70, 260 and 2300 m with the ocean exports: no ripple layer repeats.</summary>
    Tiling,
    /// <summary>The control: today's look (the issue's settings) at 2300 m, whose 90 m layer the metric must see.</summary>
    TodaysTiling,
    /// <summary>Waves only, wind towards +X then +Z: the crests turn with it.</summary>
    Wind,
    /// <summary>WindResponse 1 in a calm: the frame equals one without waves.</summary>
    Calm,
    /// <summary>Surf on a plain plane over a beach and a reef ridge, from 70 m and 2300 m.</summary>
    Surf,
    /// <summary>
    /// Distance-stable foam: a plane whose <c>Custom0</c> carries a 50 m column and vertex foam 0.5 (refraction off), from
    /// 5 m (the texture thresholded) and from 2300 m (the coverage table).
    /// </summary>
    Coverage,
    /// <summary>A 40 km plane's X edge, with and without RibbonEdgeFoam.</summary>
    EdgeBands,
    /// <summary>Golden: Ocean3D's displaced swell from the strategy view at 70 m.</summary>
    Waves,
    /// <summary>Ocean3D: markers 5 cm above the queried surface show, 5 cm below it are under water.</summary>
    Queries,
    /// <summary>Ocean3D: a camera 3 m up flying along X over a red floor 40 m down sees no red below the horizon.</summary>
    Cracks,
    /// <summary>Ocean3D: the camera flies and zooms from 50 m to 3 km (allocation and validation gates).</summary>
    Fly,
    /// <summary>
    /// Ocean3D without wave displacement, from 300 m pitched 25° down over the coast, equals a flat plane drawn with the
    /// same material (#296: no stripes where a level meets the next).
    /// </summary>
    Seams,
}

/// <summary>
/// The open ocean (G8c.10, G8c.11, ADR 0298): a coast along X (land, a beach sloping into a 3 m lagoon, a reef ridge
/// 0.5 m under the surface at its crest, then a sea floor 40 m down) under a procedural sky, with a 40 km
/// <see cref="PlaneMesh"/> sea drawn with <see cref="WaterMaterial3D"/> (refraction on, as Walkaway draws it) or an
/// <see cref="Ocean3D"/>. Each <see cref="OceanTest"/> sets its frames up and checks its captures.
/// </summary>
public sealed partial class OceanScene(HostOptions host, OceanTest test) : RenderTestGame(host)
{
    private const float ReefStart = 20f, ReefCrest = 50f, ReefEnd = 80f; // x of the ridge (crest 0.5 m deep, flanks 2 m)
    private const float BeachStart = -60f, BeachEnd = -20f;              // x of the beach slope (+0.5 m to −3 m)

    private readonly Dictionary<uint, FrameCapture> _captures = [];
    private Camera3D _camera = null!;
    private WorldEnvironment _environment = null!;
    private WaterMaterial3D _sea = null!;
    private MeshInstance3D? _plane;
    private Ocean3D? _ocean;
    private readonly List<MeshInstance3D> _markers = [];
    private readonly Vector3[] _markerPoints = new Vector3[16];
    private readonly Vector3[] _markersAbove = new Vector3[16], _markersBelow = new Vector3[16];
    private uint _frame;

    /// <summary>The issue's settings (Walkaway's sea today).</summary>
    public static WaterMaterial3D TodaysSea() => new()
    {
        RefractionEnabled = true,
        ScreenSpaceReflections = true,
        NormalScaleNear = 11f,
        NormalScaleFar = 90f,
        NormalStrength = 0.3f,
    };

    /// <summary>Today's sea with the ocean exports of docs/worlds/water.md (G8c.10).</summary>
    public static WaterMaterial3D OceanSea()
    {
        var sea = TodaysSea();
        sea.WaveHeight = 1.5f;
        sea.WaveLength = 60f;
        sea.AntiTiling = true;
        sea.MacroVariation = 0.35f;
        sea.SurfFoamDepth = 1.2f;
        sea.RibbonEdgeFoam = false;
        return sea;
    }

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(OceanScene) };
        _camera = new Camera3D { Name = "Camera", Fov = 50f, Near = 0.5f, Far = 60_000f };
        scene.AddChild(_camera);

        // The straight-down measures have the sun overhead: its glint shows the ripples (a dark sea straight down shows
        // nothing to measure), and a sun to one side brightens the slopes facing it, which would turn the measured crest
        // orientation towards the sun's azimuth.
        var overhead = test is OceanTest.Wind or OceanTest.Tiling or OceanTest.TodaysTiling;
        var lightDirection = Vector3.Normalize(overhead ? new Vector3(0.02f, -1f, 0.01f) : new Vector3(0.35f, -0.6f, 0.72f));
        _environment = new WorldEnvironment
        {
            Name = "Environment",
            Sky = test == OceanTest.Cracks ? null : new Sky { Mode = SkyEnvironmentType.Procedural, SunDirection = -lightDirection },
            AmbientSource = AmbientSource.Sky,
            ReflectedLightSource = ReflectedLightSource.Sky,
            WindDirection = new Vector3(1f, 0f, 0.3f),
            WindStrength = 1f,
        };
        scene.AddChild(_environment);
        var sun = new DirectionalLight3D { Name = "Sun", Color = new Vector3(1f, 0.95f, 0.88f), Energy = 1.2f };
        sun.LookAt(lightDirection);
        scene.AddChild(sun);
        if (test == OceanTest.Cracks)
        {
            // A red floor 40 m down under absorbing water: through the sea it is dark, through a crack it is red.
            scene.AddChild(new MeshInstance3D
            {
                Name = "Floor",
                Mesh = new PlaneMesh { Size = new Vector2(40_000f, 40_000f) },
                Position = new Vector3(0f, -40f, 0f),
                MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = Color.FromArgb(255, 255, 0, 0) },
            });
        }
        else
            AddCoast(scene);

        _sea = test switch
        {
            OceanTest.TodaysTiling or OceanTest.EdgeBands or OceanTest.StrategyToday => TodaysSea(),
            OceanTest.Waves or OceanTest.Fly => OceanSurface.CreateDefaultMaterial(),
            OceanTest.Seams => SeamsSea(),
            OceanTest.Queries => QueriesSea(),
            OceanTest.Cracks => new WaterMaterial3D
            {
                WaveHeight = 1.5f,
                WaveDisplacement = true,
                RibbonEdgeFoam = false,
                SoftEdgeDistance = 0f,
                RefractionEnabled = true,
                Absorption = new Vector3(1f, 1f, 1f),
            },
            OceanTest.Coverage => CoverageSea(),
            _ => OceanSea(),
        };
        if (test is OceanTest.Tiling or OceanTest.Surf or OceanTest.Coverage)
            _sea.WaveHeight = 0f; // a lone Gerstner wave correlates with itself near any multiple of its wavelength
        if (test is OceanTest.Tiling or OceanTest.TodaysTiling)
            _sea.Roughness = 0.25f; // a wide glint: the measure sees the ripples over most of the frame
        if (test is OceanTest.Wind)
        {
            _sea.NormalStrength = 0f; // the waves alone
            _sea.MacroVariation = 0f;
        }

        if (test is OceanTest.Waves or OceanTest.Queries or OceanTest.Cracks or OceanTest.Fly or OceanTest.Seams)
        {
            _ocean = new Ocean3D { Name = "Ocean", Material = _sea };
            scene.AddChild(_ocean);
        }

        if (test is OceanTest.Seams)
        {
            _plane = new MeshInstance3D { Name = "Sea", Mesh = new PlaneMesh { Size = new Vector2(40_000f, 40_000f) }, MaterialOverride = _sea };
            scene.AddChild(_plane);
        }
        else if (_ocean is null)
        {
            Mesh mesh = test == OceanTest.Coverage ? FoamPlane() : new PlaneMesh { Size = new Vector2(40_000f, 40_000f) };
            _plane = new MeshInstance3D { Name = "Sea", Mesh = mesh, MaterialOverride = _sea };
            scene.AddChild(_plane);
        }

        if (test == OceanTest.Queries)
        {
            var red = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = Color.FromArgb(255, 255, 0, 0) };
            for (var i = 0; i < _markerPoints.Length; i++)
            {
                _markerPoints[i] = new Vector3(-10f + 20f * (i % 4) / 3f, 0f, -6f + 12f * (i / 4) / 3f);
                var marker = new MeshInstance3D { Name = $"Marker{i}", Mesh = new BoxMesh { Size = new Vector3(0.4f, 0.02f, 0.4f) }, MaterialOverride = red };
                _markers.Add(marker);
                scene.AddChild(marker);
            }

            Tree.Schedules.Add(new FollowSurfaceSystem());
        }

        if (test == OceanTest.Cracks)
            Renderer.SetClearColor(1f, 0f, 0f);
        Show(scene);
        for (var i = 0; i < _markers.Count; i++)
            World.Add(Shown[_markers[i]], new OnSurface { Point = _markerPoints[i] });
    }

    private static WaterMaterial3D CoverageSea()
    {
        var sea = OceanSea();
        sea.RefractionEnabled = false; // the column comes from Custom0, not from the scene copy's depth
        sea.ScreenSpaceReflections = false;
        sea.WaveHeight = 0f;
        sea.SurfFoamDepth = 0f;
        sea.ShoreFoamDistance = 0f;
        return sea;
    }

    // A 4 km square at sea level over the deep water east of the reef whose Custom0 is a 50 m column and vertex foam 0.5.
    private static ArrayMesh FoamPlane()
    {
        const float x0 = 120f, x1 = 4120f, z0 = -2000f, z1 = 2000f;
        Vector3[] positions = [new(x0, 0f, z0), new(x1, 0f, z0), new(x0, 0f, z1), new(x1, 0f, z1)];
        Vector3[] normals = [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY];
        Vector2[] uvs = [new(0.5f, 0f), new(0.5f, 0f), new(0.5f, 1f), new(0.5f, 1f)];
        var foam = new Vector4(50f, 0f, 0f, 0.5f);
        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, [0, 2, 1, 1, 2, 3]) { Custom0 = [foam, foam, foam, foam] });
        return mesh;
    }

    // The game's sea from #296, held still between frames: no displacement, no wind (the ripples do not drift), no
    // animated surf or shore foam.
    private static WaterMaterial3D SeamsSea()
    {
        var sea = OceanSurface.CreateDefaultMaterial();
        sea.WaveDisplacement = false;
        sea.SurfFoamDepth = 0f;
        sea.ShoreFoamDistance = 0f;
        return sea;
    }

    private static WaterMaterial3D QueriesSea()
    {
        var sea = OceanSurface.CreateDefaultMaterial();
        sea.Absorption = new Vector3(30f, 30f, 30f); // 5 cm of water hides a red marker
        sea.SoftEdgeDistance = 0f;
        sea.SurfFoamDepth = 0f;
        sea.ShoreFoamDistance = 0f;
        sea.RefractionStrength = 0f;
        return sea;
    }

    // The coast along X: land, a beach, a lagoon, a reef ridge, then a sea floor 40 m down.
    private static void AddCoast(Node3D scene)
    {
        var sand = new StandardMaterial3D { ShadingMode = ShadingMode.Pbr, AlbedoColor = Color.FromArgb(255, 196, 178, 136), Roughness = 0.9f };
        var rock = new StandardMaterial3D { ShadingMode = ShadingMode.Pbr, AlbedoColor = Color.FromArgb(255, 120, 112, 96), Roughness = 0.9f };
        scene.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Mesh = new PlaneMesh { Size = new Vector2(40_000f, 40_000f) },
            Position = new Vector3(0f, -40f, 0f),
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Pbr, AlbedoColor = Color.FromArgb(255, 70, 80, 72), Roughness = 0.9f },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Land",
            Mesh = new BoxMesh { Size = new Vector3(400f, 10f, 800f) },
            Position = new Vector3(BeachStart - 200f, -4.5f, 0f),
            MaterialOverride = sand,
        });
        scene.AddChild(new MeshInstance3D { Name = "Beach", Mesh = Slope(BeachStart, 0.5f, BeachEnd, -3f), MaterialOverride = sand });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Lagoon",
            Mesh = new PlaneMesh { Size = new Vector2(ReefStart - BeachEnd, 800f) },
            Position = new Vector3((BeachEnd + ReefStart) / 2f, -3f, 0f),
            MaterialOverride = sand,
        });
        scene.AddChild(new MeshInstance3D { Name = "ReefIn", Mesh = Slope(ReefStart, -3f, ReefCrest, -0.5f), MaterialOverride = rock });
        scene.AddChild(new MeshInstance3D { Name = "ReefOut", Mesh = Slope(ReefCrest, -0.5f, ReefEnd, -2f), MaterialOverride = rock });
        scene.AddChild(new MeshInstance3D { Name = "Dropoff", Mesh = Slope(ReefEnd, -2f, ReefEnd + 40f, -40f), MaterialOverride = rock });
    }

    // A ramp from height y0 at x0 to y1 at x1, 800 m along Z, facing up.
    private static ArrayMesh Slope(float x0, float y0, float x1, float y1)
    {
        Vector3[] positions = [new(x0, y0, -400f), new(x1, y1, -400f), new(x0, y0, 400f), new(x1, y1, 400f)];
        var up = Vector3.Normalize(new Vector3(y0 - y1, x1 - x0, 0f));
        Vector3[] normals = [up, up, up, up];
        Vector2[] uvs = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];
        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, [0, 2, 1, 1, 2, 3]));
        return mesh;
    }

    private void Lens(float near, float far = 60_000f)
    {
        ref var view = ref Shown.Get<CameraView>(_camera);
        (view.Near, view.Far) = (near, far);
    }

    // The near plane follows the camera's height, as a strategy camera's does: the column depth under a 2300 m view
    // otherwise drowns in the depth buffer's precision.
    private void Down(float x, float height, float z)
    {
        Lens(MathF.Max(0.5f, height * 0.02f));
        _camera.Position = new Vector3(x, height, z);
        _camera.LookAt(new Vector3(x, height - 1f, z), -Vector3.UnitZ);
    }

    // The strategy view: pitched 50° down towards +Z, `distance` metres from the point it looks at.
    private void Strategy(float distance, Vector3 target)
    {
        Lens(MathF.Max(0.5f, distance * 0.02f));
        var pitch = 50f * MathF.PI / 180f;
        _camera.Position = target + new Vector3(0f, MathF.Sin(pitch), -MathF.Cos(pitch)) * distance;
        _camera.LookAt(target);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        _frame = gameTime.FrameCount;
        var f = _frame;
        switch (test)
        {
            case OceanTest.Strategy or OceanTest.StrategyToday:
                Strategy(f <= 10 ? 70f : f <= 20 ? 260f : 2300f, new Vector3(0f, 0f, 30f));
                break;
            case OceanTest.Tiling or OceanTest.TodaysTiling:
                Down(6000f, f <= 10 ? 70f : f <= 20 ? 260f : 2300f, 5000f);
                break;
            case OceanTest.Wind:
                Down(6000f, 260f, 5000f);
                ActiveEnvironment!.WindDirection = f <= 10 ? Vector3.UnitX : Vector3.UnitZ;
                break;
            case OceanTest.Calm:
                Down(6000f, 260f, 5000f);
                ActiveEnvironment!.WindStrength = 0f;
                _sea.WindResponse = 1f;
                _sea.WaveHeight = f <= 10 ? 1.5f : 0f;
                break;
            case OceanTest.Surf:
                // Frame 10 with foam and 20 without, 70 m above the lagoon. Then straight above the reef: frames 21-30 at
                // 70 m with foam (one surf period: 10 frames at the host's fixed 60 fps, so ten phases of the bands) and 31
                // without; frames 40-59 at 2300 m in pairs, with foam then without, the camera moved 0.8 m along X each
                // pair (a tenth of a pixel at 480 × 270: the surf is 3 pixels across there).
                _sea.SurfPeriod = 1f / 6f;
                _sea.FoamStrength = f is <= 10 or >= 21 and <= 30 || f >= 40 && f % 2 == 0 ? 1f : 0f;
                if (f <= 20)
                    Down(10f, 70f, 0f);
                else if (f <= 31)
                    Down(ReefCrest, 70f, 0f);
                else
                    Down(ReefCrest + FarShift(f), 2300f, 0f);
                break;
            case OceanTest.Coverage:
                // Frames 10/20 at 5 m and 30/40 at 2300 m, with foam and then without.
                _sea.FoamStrength = f is <= 10 or > 20 and <= 30 ? 1f : 0f;
                Down(2000f, f <= 20 ? 5f : 2300f, 0f);
                break;
            case OceanTest.EdgeBands:
                Down(19_850f, 300f, 0f); // the plane's edge (x = 20 km) a third of the way in from the right
                _sea.RibbonEdgeFoam = f <= 10;
                _sea.FoamStrength = f <= 20 ? 1f : 0f;
                break;
            case OceanTest.Waves:
                Strategy(70f, new Vector3(150f, 0f, 30f));
                break;
            case OceanTest.Queries:
                Down(0f, 20f, 0f);
                foreach (var marker in _markers)
                    Shown.Get<OnSurface>(marker).Offset = f <= 10 ? 0.05f : -0.05f;
                break;
            case OceanTest.Cracks:
                _camera.Position = new Vector3(f * 0.37f, 3f, 0f);
                _camera.LookAt(_camera.Position + new Vector3(0.3f, -0.12f, 1f));
                break;
            case OceanTest.Seams:
                // Frame 10 draws the Ocean3D, frame 20 the plane, from the same still camera under a held clock (the
                // ripples and wave normals as they were). The far plane hides both edges (the grid's is past 20 km).
                Tree.AdvanceShaderTime(-gameTime.DeltaTime);
                ActiveEnvironment!.WindStrength = 0f;
                Lens(1f, 15_000f);
                _camera.Position = new Vector3(0f, 300f, -600f);
                _camera.LookAt(_camera.Position + new Vector3(0f, -MathF.Sin(25f * MathF.PI / 180f), MathF.Cos(25f * MathF.PI / 180f)));
                Shown.Get<Ocean>(_ocean!).Visible = f <= 10;
                Shown.Get<MeshInstance>(_plane!).Visible = f > 10;
                break;
            case OceanTest.Fly:
                var t = f % 240 / 240f;
                var height = 50f * MathF.Pow(60f, MathF.Sin(t * MathF.PI)); // 50 m → 3 km → 50 m
                Strategy(height, new Vector3(f * 2f, 0f, 200f));
                break;
        }
    }

    // Queries: the markers move to the queried surface ± 5 cm in a system, where SceneTree.ShaderTime is the clock this
    // frame renders with (frame 10: above, frame 20: below).
    private struct OnSurface
    {
        public Vector3 Point;
        public float Offset;
    }

    [System(Schedule.Update)]
    private static void FollowSurface(ref LocalTransform place, in OnSurface marker, Res<WaterQueries> water) =>
        place.Translation = new Vector3(marker.Point.X, water.Value.SurfaceHeightAt(marker.Point) + marker.Offset, marker.Point.Z);

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        _captures[_frame] = capture;
        switch (test)
        {
            case OceanTest.Tiling when _frame == 30:
                CheckTiling(expectRepeat: false);
                break;
            case OceanTest.TodaysTiling when _frame == 30:
                CheckTiling(expectRepeat: true);
                break;
            case OceanTest.Wind when _frame == 20:
                CheckWind();
                break;
            case OceanTest.Calm when _frame == 20:
                CheckCalm();
                break;
            case OceanTest.Surf when _frame == 59:
                CheckSurf();
                break;
            case OceanTest.Coverage when _frame == 40:
                CheckCoverage();
                break;
            case OceanTest.EdgeBands when _frame == 30:
                CheckEdgeBands();
                break;
            case OceanTest.Queries when _frame == 10:
                for (var i = 0; i < _markers.Count; i++)
                    _markersAbove[i] = Shown.PlaceOf(_markers[i]).Origin;
                break;
            case OceanTest.Queries when _frame == 20:
                for (var i = 0; i < _markers.Count; i++)
                    _markersBelow[i] = Shown.PlaceOf(_markers[i]).Origin;
                CheckQueries();
                break;
            case OceanTest.Cracks:
                CheckCracks(capture);
                break;
            case OceanTest.Seams when _frame == 20:
                CheckSeams();
                break;
        }
    }

    // ── Checks ────────────────────────────────────────────────────────────────────────────────────────────────────────

    private void CheckTiling(bool expectRepeat)
    {
        var worst = 0f;
        var at = "";
        foreach (var (frame, height) in new (uint, float)[] { (10, 70f), (20, 260f), (30, 2300f) })
        {
            if (expectRepeat && frame != 30)
                continue;
            if (!_captures.TryGetValue(frame, out var capture))
            {
                Fail($"frame {frame} was not captured");
                return;
            }

            Down(6000f, height, 5000f);
            var image = OceanMetrics.Luminance(capture);
            // The near layer's repeat lattice (world X, Z), and the far layer's (rotated 36.87°).
            var near = _sea.NormalScaleNear;
            var far = _sea.NormalScaleFar;
            Vector2[] offsets = expectRepeat
                ? [new(0.8f * far, -0.6f * far), new(0.6f * far, 0.8f * far)]
                : [new(near, 0f), new(0f, near), new(0.8f * far, -0.6f * far), new(0.6f * far, 0.8f * far)];
            foreach (var world in offsets)
            {
                if (OceanMetrics.ScreenOffset(_camera, capture, new Vector3(6000f, 0f, 5000f), world) is not { } pixels)
                    continue;
                if (pixels.Length() < 2f || pixels.Length() > capture.Width / 3f)
                    continue;
                var r = OceanMetrics.Autocorrelation(image, capture.Width, capture.Height, pixels);
                Log.Info($"Ocean tiling at {height} m, world offset {world}: {pixels.Length():0.0} px, autocorrelation {r:0.000}");
                if (r > worst)
                {
                    worst = r;
                    at = $"{height} m, offset {world} ({pixels.Length():0.0} px)";
                }
            }
        }

        if (expectRepeat && !(worst > 0.5f))
            Fail($"Today's sea at 2300 m: the 90 m layer's autocorrelation is {worst:0.000}, not above 0.5: the metric cannot see tiling.");
        if (!expectRepeat && worst >= 0.2f)
            Fail($"The ocean repeats: autocorrelation {worst:0.000} at {at} (must be below 0.2).");
    }

    private void CheckWind()
    {
        var x = OceanMetrics.Orientation(_captures[10]);
        var z = OceanMetrics.Orientation(_captures[20]);
        var turn = MathF.Abs(z - x) * 180f / MathF.PI % 180f;
        turn = MathF.Min(turn, 180f - turn);
        Log.Info($"Ocean wind: crest orientation {x * 180f / MathF.PI:0.0}° towards +X, {z * 180f / MathF.PI:0.0}° towards +Z: turned {turn:0.0}°");
        if (MathF.Abs(turn - 90f) > 15f)
            Fail($"The crests turned {turn:0.0}° with the wind, not 90° ± 15°.");
    }

    private void CheckCalm()
    {
        var difference = OceanMetrics.MaxChannelDifference(_captures[10], _captures[20]);
        Log.Info($"Ocean calm: waves in a calm differ from no waves by {difference} at most");
        if (difference > 2)
            Fail($"In a calm with WindResponse 1 the frame differs from one without waves by {difference}.");
    }

    private void CheckSurf()
    {
        // 70 m: foam over the beach's surf band and the reef, none over the lagoon (3 m) and deep water.
        Down(10f, 70f, 0f);
        var near = _captures[10];
        var nearOff = _captures[20];
        var beach = OceanMetrics.FoamShare(_camera, near, nearOff, -53f, -38f, -20f, 20f);
        var reef = OceanMetrics.FoamShare(_camera, near, nearOff, 35f, 47f, -20f, 20f);
        var lagoon = OceanMetrics.FoamShare(_camera, near, nearOff, -14f, 14f, -20f, 20f);
        Log.Info($"Ocean surf at 70 m: foam on {beach:P1} of the beach band, {reef:P1} of the reef, {lagoon:P1} of the lagoon");
        if (!(beach > 0.02f))
            Fail($"Only {beach:P1} of the beach's surf band has foam.");
        if (!(reef > 0.02f))
            Fail($"Only {reef:P1} of the reef crest has foam.");
        if (lagoon > 0.005f)
            Fail($"{lagoon:P1} of the lagoon (3 m deep, beyond the surf depth) has foam.");

        // 2300 m: the reef's surf (the column under 1.2 m: x 41.6 to 64 m, 3 pixels across at 480 × 270) keeps its
        // foam. Measured as the mean brightening, as in CheckCoverage (far away each pixel mixes foam and water, so a
        // thresholded share would shrink with distance), over the pixels whose centres see x 30 to 75 m (the surf with
        // foam-free margins), straight above the reef at both heights (an oblique view's Fresnel brightens the water
        // under the foam). At 70 m over ten phases of the bands (the window holds 1.75 band periods); at 2300 m over ten
        // sub-pixel camera offsets (3 pixel centres sample the surf's profile). With the copy's depth in fp16 (2 m steps
        // there) the surf vanished; with unfiltered bands it aliased into the few pixels whose centres fell on a band.
        var reefNear = 0f;
        Down(ReefCrest, 70f, 0f);
        for (uint frame = 21; frame <= 30; frame++)
            reefNear += OceanMetrics.FoamAmountByCentres(_camera, _captures[frame], _captures[31], 30f, 75f, -20f, 20f) / 10f;
        var reefFar = 0f;
        for (uint frame = 40; frame <= 58; frame += 2)
        {
            Down(ReefCrest + FarShift(frame), 2300f, 0f);
            reefFar += OceanMetrics.FoamAmountByCentres(_camera, _captures[frame], _captures[frame + 1], 30f, 75f, -300f, 300f) / 10f;
        }

        Log.Info($"Ocean surf on the reef: mean brightening {reefNear:0.00} at 70 m, {reefFar:0.00} at 2300 m");
        if (!(reefNear > 0f) || MathF.Abs(reefFar / reefNear - 1f) > 0.25f)
            Fail($"The reef's surf brightens the sea by {reefNear:0.00} at 70 m and {reefFar:0.00} at 2300 m (more than ±25 %).");
    }

    // The 2300 m surf frames' camera offset along X: 0.8 m per pair from frame 40.
    private static float FarShift(uint frame) => frame < 40 ? 0f : (frame - 40) / 2 * 0.8f;

    private void CheckCoverage()
    {
        // The mean brightening by the foam: thresholded texels at 5 m, the coverage table at 2300 m.
        Down(2000f, 5f, 0f);
        var near = OceanMetrics.FoamAmount(_camera, _captures[10], _captures[20], 1997f, 2003f, -2f, 2f);
        Down(2000f, 2300f, 0f);
        var far = OceanMetrics.FoamAmount(_camera, _captures[30], _captures[40], 1600f, 2400f, -400f, 400f);
        Log.Info($"Ocean foam coverage: {near:0.00} at 5 m, {far:0.00} at 2300 m");
        if (!(near > 0f) || MathF.Abs(far / near - 1f) > 0.25f)
            Fail($"The foam's mean brightening changes from {near:0.00} at 5 m to {far:0.00} at 2300 m (more than ±25 %).");
    }

    private void CheckEdgeBands()
    {
        var on = OceanMetrics.MeanLuminance(_captures[10]);
        var off = OceanMetrics.MeanLuminance(_captures[20]);
        var none = OceanMetrics.MeanLuminance(_captures[30]);
        Log.Info($"Ocean plane edge: mean luminance {on:0.0} with the ribbon band, {off:0.0} without, {none:0.0} without foam");
        if (!(on > none + 2f))
            Fail("With RibbonEdgeFoam the plane's edge shows no band: the control does not see it.");
        if (MathF.Abs(off - none) > 0.5f)
            Fail($"Without RibbonEdgeFoam the plane's edge still has foam ({off:0.0} against {none:0.0} without any).");
    }

    private void CheckQueries()
    {
        var above = _captures[10];
        var below = _captures[20];
        var bad = 0;
        for (var i = 0; i < _markerPoints.Length; i++)
        {
            // Each frame's marker where it sat (the swell lifts it up to a metre: 10 m off centre that moves it 0.5 m).
            if (WaterSceneKit.Pixel(_camera, above, _markersAbove[i]) is not { } pa || WaterSceneKit.Pixel(_camera, below, _markersBelow[i]) is not { } pb)
            {
                Fail($"marker {i} is off screen");
                continue;
            }

            var a = WaterSceneKit.Mean(above, pa.X, pa.Y);
            var b = WaterSceneKit.Mean(below, pb.X, pb.Y);
            var shows = a.X > 200f && a.Y < 60f && a.Z < 60f;
            var hidden = b.X < a.X * 0.8f; // any water over its top dims it: at the surface it would show in full
            if (!shows || !hidden)
            {
                bad++;
                Log.Info($"Ocean query marker {i}: above {a}, below {b}");
            }
        }

        if (bad > 0)
            Fail($"{bad} of {_markerPoints.Length} markers do not sit within 5 cm of the rendered surface.");
    }

    private void CheckCracks(FrameCapture capture)
    {
        // The camera looks 6.8° down: the horizon is above the screen's centre. Rows below the centre are all sea.
        var red = 0;
        for (var y = capture.Height / 2 + 2; y < capture.Height; y++)
        {
            for (var x = 0; x < capture.Width; x++)
            {
                var i = (y * capture.Width + x) * 4;
                if (capture.Pixels[i] > 200 && capture.Pixels[i + 1] < 60 && capture.Pixels[i + 2] < 60)
                    red++;
            }
        }

        if (red > 0)
            Fail($"Frame {_frame}: {red} red pixels below the horizon (cracks in the ocean grid).");
    }

    private void CheckSeams()
    {
        // The skirts of #296 drew stripes across the whole sea, one band per level. Interpolation differs between a
        // 2-triangle plane and the grid only in the last bit.
        var ocean = _captures[10];
        var plane = _captures[20];
        var different = 0;
        for (var i = 0; i < ocean.Pixels.Length; i += 4)
        {
            var d = 0;
            for (var c = 0; c < 3; c++)
                d = Math.Max(d, Math.Abs(ocean.Pixels[i + c] - plane.Pixels[i + c]));
            if (d > 4)
                different++;
        }

        var share = different / (float)(ocean.Width * ocean.Height);
        Log.Info($"Ocean seams: {share:P2} of the pixels differ from the flat plane by more than 4");
        if (share > 0.001f)
            Fail($"Ocean3D differs from a flat plane with the same material on {share:P2} of the pixels (seams between levels).");
    }

    protected override void DisposeScene()
    {
    }
}

/// <summary>Image measures for the ocean checks.</summary>
internal static class OceanMetrics
{
    public static float[] Luminance(FrameCapture capture)
    {
        var l = new float[capture.Width * capture.Height];
        for (var i = 0; i < l.Length; i++)
            l[i] = 0.2126f * capture.Pixels[i * 4] + 0.7152f * capture.Pixels[i * 4 + 1] + 0.0722f * capture.Pixels[i * 4 + 2];
        return l;
    }

    /// <summary>The screen offset (pixels) of world XZ offset <paramref name="world"/> at <paramref name="origin"/>.</summary>
    public static Vector2? ScreenOffset(Camera3D camera, FrameCapture capture, Vector3 origin, Vector2 world)
    {
        var a = Project(camera, capture, origin);
        var b = Project(camera, capture, origin + new Vector3(world.X, 0f, world.Y));
        return a is { } pa && b is { } pb ? pb - pa : null;
    }

    private static Vector2? Project(Camera3D camera, FrameCapture capture, Vector3 world)
    {
        var render = camera.SyncRenderCamera((float)capture.Width / capture.Height);
        var clip = Vector4.Transform(new Vector4(world, 1f), render.ViewMatrix * render.ProjectionMatrix);
        if (clip.W <= 0f)
            return null;
        return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * capture.Width, (0.5f - clip.Y / clip.W * 0.5f) * capture.Height);
    }

    /// <summary>
    /// The normalised autocorrelation of the luminance at <paramref name="offset"/> pixels (bilinear), over the image's
    /// central 80 %, after a high-pass relative to the local mean (minus, then over, a box blur a quarter of the offset
    /// wide): smooth structure larger than the offset (swell, the sky's gradient) correlates at any offset, repetition
    /// only at its period, and the sun's glint, which shows the ripples, brightens them unevenly.
    /// </summary>
    public static float Autocorrelation(float[] image, int width, int height, Vector2 offset)
    {
        var radius = Math.Max(1, (int)(offset.Length() / 4f));
        var high = HighPass(image, width, height, radius);
        int x0 = width / 10, x1 = width - width / 10, y0 = height / 10, y1 = height - height / 10;
        double mean = 0;
        var count = 0;
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
            {
                mean += high[y * width + x];
                count++;
            }

        mean /= count;
        double covariance = 0, variance = 0;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var sx = x + offset.X;
                var sy = y + offset.Y;
                if (sx < x0 || sy < y0 || sx > x1 - 2 || sy > y1 - 2)
                    continue;
                var a = high[y * width + x] - mean;
                var b = Sample(high, width, sx, sy) - mean;
                covariance += a * b;
                variance += a * a;
            }
        }

        return variance > 0 ? (float)(covariance / variance) : 0f;
    }

    private static float[] HighPass(float[] image, int width, int height, int radius)
    {
        // Separable box blur via running sums (edges clamped).
        var horizontal = new float[image.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sum = 0f;
                for (var k = -radius; k <= radius; k++)
                    sum += image[y * width + Math.Clamp(x + k, 0, width - 1)];
                horizontal[y * width + x] = sum / (2 * radius + 1);
            }

        var high = new float[image.Length];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sum = 0f;
                for (var k = -radius; k <= radius; k++)
                    sum += horizontal[Math.Clamp(y + k, 0, height - 1) * width + x];
                var mean = sum / (2 * radius + 1);
                high[y * width + x] = (image[y * width + x] - mean) / MathF.Max(mean, 1f);
            }

        return high;
    }

    private static float Sample(float[] image, int width, float x, float y)
    {
        var ix = (int)MathF.Floor(x);
        var iy = (int)MathF.Floor(y);
        var fx = x - ix;
        var fy = y - iy;
        var a = image[iy * width + ix];
        var b = image[iy * width + ix + 1];
        var c = image[(iy + 1) * width + ix];
        var d = image[(iy + 1) * width + ix + 1];
        return (a + (b - a) * fx) + ((c + (d - c) * fx) - (a + (b - a) * fx)) * fy;
    }

    /// <summary>The dominant orientation (radians, 0..π) of the luminance gradient: the structure tensor's main axis.</summary>
    public static float Orientation(FrameCapture capture)
    {
        var l = Luminance(capture);
        int w = capture.Width, h = capture.Height;
        double jxx = 0, jyy = 0, jxy = 0;
        for (var y = h / 10; y < h - h / 10; y++)
            for (var x = w / 10; x < w - w / 10; x++)
            {
                var gx = (l[y * w + x + 1] - l[y * w + x - 1]) * 0.5;
                var gy = (l[(y + 1) * w + x] - l[(y - 1) * w + x]) * 0.5;
                jxx += gx * gx;
                jyy += gy * gy;
                jxy += gx * gy;
            }

        var angle = 0.5 * Math.Atan2(2 * jxy, jxx - jyy);
        return (float)(angle < 0 ? angle + Math.PI : angle);
    }

    public static int MaxChannelDifference(FrameCapture a, FrameCapture b)
    {
        var max = 0;
        for (var i = 0; i < a.Pixels.Length; i++)
        {
            if (i % 4 != 3)
                max = Math.Max(max, Math.Abs(a.Pixels[i] - b.Pixels[i]));
        }

        return max;
    }

    public static float MeanLuminance(FrameCapture capture) => Luminance(capture).Average();

    /// <summary>The share of on-screen world points over [x0, x1] × [z0, z1] where foam brightens the frame by more than 8.</summary>
    public static float FoamShare(Camera3D camera, FrameCapture foam, FrameCapture none, float x0, float x1, float z0, float z1)
    {
        int count = 0, foamy = 0;
        ForEachPixel(camera, foam, x0, x1, z0, z1, i =>
        {
            count++;
            if (Lum(foam, i) - Lum(none, i) > 8f)
                foamy++;
        });
        return count > 0 ? foamy / (float)count : 0f;
    }

    /// <summary>
    /// The mean brightening by the foam over [x0, x1] × [z0, z1] (on-screen pixels), in linear light (× 255): averaged
    /// sRGB values would weigh a few fully foamed texels up close below a thin foam mixed into every pixel far away.
    /// </summary>
    public static float FoamAmount(Camera3D camera, FrameCapture foam, FrameCapture none, float x0, float x1, float z0, float z1)
    {
        var count = 0;
        var sum = 0f;
        ForEachPixel(camera, foam, x0, x1, z0, z1, i =>
        {
            count++;
            sum += LinearLum(foam, i) - LinearLum(none, i);
        });
        return count > 0 ? sum / count * 255f : 0f;
    }

    /// <summary>
    /// <see cref="FoamAmount"/> over the pixels whose centres see the plane y = 0 inside [x0, x1] × [z0, z1]: a fixed
    /// world area at any distance (no pixel straddling the window's edge counted in full; the surf is 3 pixels across at
    /// 2300 m).
    /// </summary>
    public static float FoamAmountByCentres(Camera3D camera, FrameCapture foam, FrameCapture none, float x0, float x1, float z0, float z1)
    {
        var render = camera.SyncRenderCamera((float)foam.Width / foam.Height);
        Matrix4x4.Invert(render.ViewMatrix * render.ProjectionMatrix, out var inverse);
        var count = 0;
        var sum = 0f;
        for (var y = 0; y < foam.Height; y++)
        {
            for (var x = 0; x < foam.Width; x++)
            {
                var ndcX = (x + 0.5f) / foam.Width * 2f - 1f;
                var ndcY = 1f - (y + 0.5f) / foam.Height * 2f;
                var a = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), inverse);
                var b = Vector4.Transform(new Vector4(ndcX, ndcY, 0.5f, 1f), inverse);
                var pa = new Vector3(a.X, a.Y, a.Z) / a.W;
                var pb = new Vector3(b.X, b.Y, b.Z) / b.W;
                if (MathF.Abs(pb.Y - pa.Y) < 1e-6f)
                    continue;
                var hit = pa + (pb - pa) * (-pa.Y / (pb.Y - pa.Y));
                if (hit.X < x0 || hit.X > x1 || hit.Z < z0 || hit.Z > z1)
                    continue;
                var i = y * foam.Width + x;
                count++;
                sum += LinearLum(foam, i) - LinearLum(none, i);
            }
        }

        return count > 0 ? sum / count * 255f : 0f;
    }

    private static float LinearLum(FrameCapture capture, int pixel) =>
        0.2126f * Linear(capture.Pixels[pixel * 4]) + 0.7152f * Linear(capture.Pixels[pixel * 4 + 1]) + 0.0722f * Linear(capture.Pixels[pixel * 4 + 2]);

    private static float Linear(byte srgb)
    {
        var c = srgb / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    private static void ForEachPixel(Camera3D camera, FrameCapture capture, float x0, float x1, float z0, float z1, Action<int> visit)
    {
        var seen = new HashSet<int>();
        for (var j = 0; j <= 200; j++)
            for (var k = 0; k <= 200; k++)
            {
                var world = new Vector3(x0 + (x1 - x0) * j / 200f, 0f, z0 + (z1 - z0) * k / 200f);
                if (WaterSceneKit.Pixel(camera, capture, world) is { } p && seen.Add(p.Y * capture.Width + p.X))
                    visit(p.Y * capture.Width + p.X);
            }
    }

    private static float Lum(FrameCapture capture, int pixel) =>
        0.2126f * capture.Pixels[pixel * 4] + 0.7152f * capture.Pixels[pixel * 4 + 1] + 0.0722f * capture.Pixels[pixel * 4 + 2];
}
