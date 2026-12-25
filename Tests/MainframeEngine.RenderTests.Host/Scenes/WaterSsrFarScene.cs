using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using Color = System.Drawing.Color;

/// <summary>
/// ADR 0299: water's screen-space reflections at strategy-camera distances. A 4 km calm refracting sea, a gently sloped
/// shore, and a bright emissive red tower (40 m wide, 60 m tall) standing at the waterline under a procedural sky. The
/// camera looks at the tower's foot; <c>--count</c> picks the view: 1 = 260 m at a 20° pitch, 2 = 260 m at 48°
/// (Walkaway's default pitch), 3 = 1000 m at 48°, 4 = 260 m at 20° with a red canopy overhanging the sea. Frame 20 has
/// <see cref="WaterSsrQuality.High"/> to the screen edge, frame 30 the same capped at 60 m
/// (<see cref="RenderServer.WaterSsrMaxDistance"/>: the reach before the Hi-Z trace), frame 40 SSR off (the sky's
/// reflection only). Every captured frame logs the redness of the tower's mirror image at six heights, with the old
/// <c>facing</c> fade and Fresnel there (the diagnosis of issue #259); at 48° a second tower stands in the sea where the
/// water is seen about 60° down (the lower third of the screen, where the <c>facing</c> fade removed SSR), and logs the
/// same. Self-checks: at 20° the top of the mirror image (rays over 60 m) is red at frame 20 and not at frame 30; at 48°
/// both towers' mirror images are red at frame 20; under the canopy, whose mirror image would show its underside (a back
/// face, not on screen), the water is not red; nothing is red at frame 40. <c>--count 10</c> to <c>13</c> hold Off,
/// Low, High and High capped at 400 m at Walkaway's default view (2300 m at 48°) for the cost runs (<c>--profile</c>).
/// <c>--count 5</c> is issue #298's lagoon: the ocean's default material (waves in the normals only, 0.8 m), a physical
/// sky with a sun and opaque SSR on, the camera 30 m up and 200 m out, pitched 4° down, and the tower lit, not glowing.
/// The distant sea's filtered slope variance turned the water's roughness past SSR's fade, so its mirror image was
/// mostly the sky's; at frame 20 it is red to 25 m. <c>ReflectionStrength</c> is 5, as in the issue, to make hits obvious.
/// <c>--count 6</c> is the same lagoon with <see cref="WaterMaterial3D.ReflectionRipple"/> 0.08 at frame 20 and 1 (the
/// default) at frame 30, both to the screen edge: the calm mirror image scatters fewer red pixels past its edges.
/// With <c>--alloc</c> the camera sways with High held.
/// </summary>
public sealed class WaterSsrFarScene(HostOptions host) : RenderTestGame(host)
{
    internal const uint EdgeFrame = 20, CapFrame = 30, OffFrame = 40;
    private const float Cap = 60f;
    private const float TowerWidth = 40f, TowerHeight = 60f, TowerDepth = 20f;
    private const float NearX = -80f, NearWidth = 30f, NearHeight = 40f, NearDepression = 62f;
    private const float CanopyX = -70f, CanopyHeight = 20f, CanopyDepth = 50f;
    private static readonly float[] Heights = [5f, 15f, 25f, 35f, 45f, 55f];
    private static readonly float[] NearHeights = [5f, 15f, 25f, 35f];
    private static readonly float[] CanopyZ = [15f, 30f];
    private Camera3D _camera = null!;
    private WaterMaterial3D _material = null!;
    private uint _frame;
    private float _calmSpeckle;

    private (float Distance, float Pitch) View => Host.Count switch
    {
        2 => (260f, 48f),
        3 => (1000f, 48f),
        >= 10 => (2300f, 48f),
        _ => (260f, 20f),
    };

    // --count 10 to 13: the cost views (Walkaway's default 2300 m at 48°), the quality held: Off, Low, High, High + 400 m.
    private bool CostRun => Host.Count >= 10;

    private bool Sway => Host.AllocationMeasuredFrames > 0;

    // At 48°, a second tower stands in the sea where the water is seen 62° down: the lower third of the screen.
    private bool HasNearTower => Host.Count is 2 or 3;

    private bool HasCanopy => Host.Count == 4;

    // Issue #298: a low camera over a lagoon of the ocean's default material.
    private bool Lagoon => Host.Count is 5 or 6;

    // ReflectionRipple: the lagoon's mirror image calm, then as rippled as the surface.
    private bool Ripple => Host.Count == 6;

    // The near tower's front face (z), on the water seen NearDepression below the horizon.
    private float NearZ
    {
        get
        {
            var (distance, pitch) = View;
            var p = pitch * MathF.PI / 180f;
            return distance * MathF.Cos(p) - distance * MathF.Sin(p) / MathF.Tan(NearDepression * MathF.PI / 180f);
        }
    }

    private static StandardMaterial3D Glowing() => new()
    {
        AlbedoColor = Color.FromArgb(255, 40, 10, 10),
        EmissionColor = Color.FromArgb(255, 255, 24, 16),
        EmissionEnergy = 12f,
    };

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(WaterSsrFarScene) };
        _camera = new Camera3D { Name = "Camera", Fov = 50f, Near = 0.5f, Far = 12000f, Current = true };
        PlaceCamera(0f);
        scene.AddChild(_camera);
        scene.AddChild(new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky { Mode = Lagoon ? SkyEnvironmentType.Physical : SkyEnvironmentType.Procedural },
            AmbientSource = AmbientSource.Sky,
            ReflectedLightSource = ReflectedLightSource.Sky,
            PostProcess = Lagoon ? new PostProcessProfile { SsrEnabled = true } : null,
        });
        if (Lagoon)
        {
            // The sun behind the camera, low, lighting the tower's face.
            var sun = new DirectionalLight3D { Name = "Sun" };
            sun.LookAt(Vector3.Normalize(new Vector3(0.3f, -0.5f, -1f)));
            scene.AddChild(sun);
        }

        // The shore: land rising 2° inland from the waterline (z = 0), a cliff below the water.
        var shore = new Node3D { Name = "Shore", RotationDegrees = new Vector3(2f, 0f, 0f) };
        shore.AddChild(new MeshInstance3D
        {
            Name = "Land",
            Mesh = new BoxMesh { Size = new Vector3(4000f, 40f, 2000f) },
            Position = new Vector3(0f, -20f, -1000f),
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = Color.FromArgb(255, 70, 85, 55) },
        });
        scene.AddChild(shore);
        scene.AddChild(new MeshInstance3D
        {
            Name = "Bed",
            Mesh = new PlaneMesh { Size = new Vector2(4000f, 4000f) },
            Position = new Vector3(0f, -10f, 2000f),
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = Color.FromArgb(255, 30, 40, 35) },
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "Tower",
            Mesh = new BoxMesh { Size = new Vector3(TowerWidth, TowerHeight + 4f, TowerDepth) },
            Position = new Vector3(0f, (TowerHeight - 4f) * 0.5f, -TowerDepth * 0.5f),
            MaterialOverride = Lagoon ? new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 210, 30, 20), Roughness = 0.9f } : Glowing(),
        });
        if (HasNearTower)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = "NearTower",
                Mesh = new BoxMesh { Size = new Vector3(NearWidth, NearHeight + 12f, NearWidth) },
                Position = new Vector3(NearX, (NearHeight - 12f) * 0.5f, NearZ - NearWidth * 0.5f),
                MaterialOverride = Glowing(),
            });
        }

        if (HasCanopy)
        {
            // A thin canopy overhanging the sea (z 0 … 50 m) 20 m up: its mirror image would show its underside.
            scene.AddChild(new MeshInstance3D
            {
                Name = "Canopy",
                Mesh = new BoxMesh { Size = new Vector3(40f, 2f, CanopyDepth) },
                Position = new Vector3(CanopyX, CanopyHeight + 1f, CanopyDepth * 0.5f),
                MaterialOverride = Glowing(),
            });
        }

        _material = Lagoon ? LagoonMaterial() : new WaterMaterial3D
        {
            RefractionEnabled = true,
            Absorption = new Vector3(4f, 4f, 4f),
            ScatterStrength = 0f,
            NormalStrength = 0f,
            Roughness = 0.02f,
            FoamStrength = 0f,
            ShoreFoamDistance = 0f,
            SoftEdgeDistance = 0f,
            CausticsStrength = 0f,
        };
        scene.AddChild(new MeshInstance3D { Name = "Sea", Mesh = WaterSceneKit.Quad(-2000f, 2000f, -10f, 3990f, 0f, 10f), MaterialOverride = _material });
        if (Ripple)
            _material.NormalStrength = 2f; // choppy, so the ripples scatter the rays as they do off a near lagoon
        Show(scene);
    }

    // The ocean's default material as solarpunk-colonysim's lagoon sets it (issue #298): waves in the normals only.
    private static WaterMaterial3D LagoonMaterial()
    {
        var water = OceanSurface.CreateDefaultMaterial();
        water.WaveHeight = 0.8f;
        water.WaveDisplacement = false;
        water.Absorption = new Vector3(1.2f, 0.2f, 0.12f);
        water.ScatterColor = Color.FromArgb(255, 15, 70, 110);
        water.ScatterStrength = 1.2f;
        water.ScreenSpaceReflections = true;
        water.ReflectionStrength = 5f; // as the issue, to make hits obvious
        return water;
    }

    // The camera at the view's distance and pitch from the tower's foot, turned `yaw` radians about it (the lagoon's
    // camera is fixed: 30 m up, 200 m out, 4° down).
    private void PlaceCamera(float yaw)
    {
        if (Lagoon)
        {
            _camera.Position = new Vector3(0f, 30f, 200f);
            _camera.RotationDegrees = new Vector3(-4f, 0f, 0f);
            return;
        }

        var (distance, pitch) = View;
        var p = pitch * MathF.PI / 180f;
        var flat = distance * MathF.Cos(p);
        _camera.Position = new Vector3(flat * MathF.Sin(yaw), distance * MathF.Sin(p), flat * MathF.Cos(yaw));
        _camera.LookAt(Vector3.Zero);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        _frame = gameTime.FrameCount;
        var render = Servers.Render!;
        if (CostRun)
        {
            render.WaterSsr = Host.Count switch { 10 => WaterSsrQuality.Off, 11 => WaterSsrQuality.Low, _ => WaterSsrQuality.High };
            render.WaterSsrMaxDistance = Host.Count == 13 ? 400f : 0f;
            return;
        }

        if (Sway)
        {
            PlaceCamera(0.15f * MathF.Sin(_frame / 60f * MathF.Tau));
            render.WaterSsr = WaterSsrQuality.High;
            return;
        }

        render.WaterSsr = _frame > CapFrame ? WaterSsrQuality.Off : WaterSsrQuality.High;
        render.WaterSsrMaxDistance = _frame > EdgeFrame && _frame <= CapFrame && !Ripple ? Cap : 0f;
        if (Ripple)
            _material.ReflectionRipple = _frame > EdgeFrame ? 1f : 0.08f;
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        if (CostRun || Sway || _frame is not (EdgeFrame or CapFrame or OffFrame))
            return;

        var line = new System.Text.StringBuilder();
        var tower = new float[Heights.Length];
        for (var i = 0; i < Heights.Length; i++)
            tower[i] = Measure(capture, line, new Vector3(0f, Heights[i], 0f));
        var near = new float[NearHeights.Length];
        if (HasNearTower)
        {
            line.Append(" || near tower");
            for (var i = 0; i < NearHeights.Length; i++)
                near[i] = Measure(capture, line, new Vector3(NearX, NearHeights[i], NearZ));
        }

        var canopy = new float[CanopyZ.Length];
        if (HasCanopy)
        {
            line.Append(" || under the canopy");
            for (var i = 0; i < CanopyZ.Length; i++)
                canopy[i] = Measure(capture, line, new Vector3(CanopyX, CanopyHeight, CanopyZ[i]));
        }

        var what = _frame switch { EdgeFrame => "High", CapFrame => $"High capped at {Cap:0} m", _ => "Off" };
        var (distance, pitch) = View;
        Log.Info(Lagoon ? $"Water SSR lagoon (30 m up, 4° down, {what}):{line}" : $"Water SSR far ({distance:0} m, {pitch:0}°, {what}):{line}");
        Check(tower, near, canopy);
        if (Ripple)
            CheckRipple(capture);
    }

    // The mirror image's speckle, calm at frame 20 and rippled at frame 30.
    private void CheckRipple(FrameCapture capture)
    {
        if (_frame == OffFrame)
            return;
        var speckle = Speckle(capture);
        Log.Info($"Water SSR lagoon, ReflectionRipple {_material.ReflectionRipple:0.00}: speckle {speckle:0.0}");
        if (_frame == EdgeFrame)
            _calmSpeckle = speckle;
        else if (!(_calmSpeckle < 0.75f * speckle)) // 4.2 and 7.2 on lavapipe
            Fail($"ReflectionRipple 0.08 does not calm the mirror image (speckle {_calmSpeckle:0.0}, {speckle:0.0} at 1).");
    }

    // The mean difference in redness between neighbouring pixels of a row, around the tower's mirror image (15 to 50 m up,
    // 15 m to each side): red pixels scattered past its edges raise it.
    private float Speckle(FrameCapture capture)
    {
        if (WaterSceneKit.Pixel(_camera, capture, new Vector3(-35f, -15f, 0f)) is not { } from ||
            WaterSceneKit.Pixel(_camera, capture, new Vector3(35f, -50f, 0f)) is not { } to)
        {
            Fail("The tower's mirror image is off screen.");
            return 0f;
        }

        var sum = 0f;
        var count = 0;
        for (var y = from.Y; y <= to.Y; y++)
        {
            for (var x = from.X; x < to.X; x++, count++)
                sum += MathF.Abs(RednessAt(capture, x + 1, y) - RednessAt(capture, x, y));
        }

        return sum / Math.Max(count, 1);
    }

    private static float RednessAt(FrameCapture capture, int x, int y)
    {
        var i = (y * capture.Width + x) * 4;
        return capture.Pixels[i] - MathF.Max(capture.Pixels[i + 1], capture.Pixels[i + 2]);
    }

    private void Check(float[] tower, float[] near, float[] canopy)
    {
        const float Red = 30f, NotRed = 15f;
        if (_frame == OffFrame)
        {
            // Without SSR nothing reflects red (at 1000 m both towers' feet touch their own images, 1-2 pixels away:
            // skipped; lavapipe's rasterisation reaches the main tower's probe).
            var worst = Host.Count == 3 ? MathF.Max(tower.Skip(1).Max(), near.Skip(1).Max()) : MathF.Max(tower.Max(), near.Max());
            if (worst > NotRed)
                Fail($"Without SSR a mirror image is red (redness {worst:0}).");
            return;
        }

        var label = _frame == EdgeFrame ? "To the screen edge" : $"Capped at {Cap:0} m";
        if (!(tower[0] > Red))
            Fail($"{label}, the foot of the tower's mirror image is not red (redness {tower[0]:0}).");
        if (Host.Count is 0 or 1 && _frame == EdgeFrame && !(tower[^1] > Red))
            Fail($"{label}, the top of the tower's mirror image (rays of ~110 m) is not red (redness {tower[^1]:0}).");
        if (Host.Count is 0 or 1 && _frame == CapFrame && tower[^1] > NotRed)
            Fail($"{label}, the top of the tower's mirror image (rays of ~110 m) is red (redness {tower[^1]:0}).");
        if (HasNearTower && _frame == EdgeFrame && !(tower.Min() > Red))
            Fail($"{label}, at 48° the tower's whole mirror image should be red (lowest redness {tower.Min():0}).");
        if (HasNearTower && _frame == EdgeFrame && !(near[1] > Red && near[2] > Red))
            Fail($"{label}, the near tower's mirror image in the lower third of the screen is not red (redness {near[1]:0}, {near[2]:0}).");
        // The lagoon before the fix: 35, 23 and 11 (the sky's reflection with a little red), after it about 108, 90, 73.
        const float LagoonRed = 50f;
        if (Lagoon && !Ripple && _frame == EdgeFrame && !(tower[0] > LagoonRed && tower[1] > LagoonRed && tower[2] > LagoonRed))
            Fail($"{label}, the lagoon's mirror image of the lit tower is not red to 25 m (redness {tower[0]:0}, {tower[1]:0}, {tower[2]:0}): issue #298.");
        if (HasCanopy && canopy.Max() > NotRed)
            Fail($"{label}, the water under the canopy reflects its top (redness {canopy.Max():0}): rays meeting a back face must fall back to the sky.");
    }

    // The redness of the mirror image of a point on a face, logged with what limits it there.
    private float Measure(FrameCapture capture, System.Text.StringBuilder line, Vector3 face)
    {
        var redness = Redness(capture, face with { Y = -face.Y });
        var (facing, fresnel, ray, depression) = Limits(face);
        line.Append(System.Globalization.CultureInfo.InvariantCulture,
            $" | {face.Y:0} m: red {redness:0} (seen {depression:0}° down, ray {ray:0} m, old facing {facing:0.00}, F {fresnel:0.000})");
        return redness;
    }

    // Red minus the larger of green and blue (display values) around a world point.
    private float Redness(FrameCapture capture, Vector3 world)
    {
        if (WaterSceneKit.Pixel(_camera, capture, world) is not { } p)
        {
            Fail($"The mirror image at {world} is off screen.");
            return 0f;
        }

        var c = WaterSceneKit.Mean(capture, p.X, p.Y);
        return c.X - MathF.Max(c.Y, c.Z);
    }

    // What limits the reflection of a point on a face: the old `facing` fade (view-space R.z from 0 to 0.4, before
    // ADR 0299), flat water's Schlick Fresnel (F0 = 0.02), the reflected ray's length from the water to the face, and how
    // far below the horizon the camera sees that water.
    private (float Facing, float Fresnel, float Ray, float Depression) Limits(Vector3 face)
    {
        var eye = _camera.GlobalPosition;
        var mirror = face with { Y = -face.Y };
        var t = eye.Y / (eye.Y - mirror.Y);
        var water = eye + (mirror - eye) * t;
        var d = Vector3.Normalize(water - eye);
        var r = Vector3.Reflect(d, Vector3.UnitY);
        var back = Vector3.Normalize(eye - Vector3.Zero); // the camera looks at the origin; view space looks down −Z
        var s = Math.Clamp(Vector3.Dot(r, back) / 0.4f, 0f, 1f);
        var facing = 1f - s * s * (3f - 2f * s);
        var cos = MathF.Max(-d.Y, 0f);
        var fresnel = 0.02f + 0.98f * MathF.Pow(1f - cos, 5f);
        return (facing, fresnel, Vector3.Distance(water, face), MathF.Asin(cos) * 180f / MathF.PI);
    }

    protected override void DisposeScene()
    {
    }
}
