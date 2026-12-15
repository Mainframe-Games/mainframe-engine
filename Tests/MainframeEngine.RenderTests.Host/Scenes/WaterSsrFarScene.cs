using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using Color = System.Drawing.Color;

/// <summary>
/// ADR 0299: water's screen-space reflections at strategy-camera distances. A 4 km calm refracting sea, a gently sloped
/// shore, and a bright emissive red tower (40 m wide, 60 m tall) standing at the waterline under a procedural sky. The
/// camera looks at the tower's foot; <c>--count</c> picks the view: 1 = 260 m at a 20° pitch, 2 = 260 m at 48°
/// (Walkaway's default pitch), 3 = 1000 m at 48°. Frame 20 has <see cref="WaterSsrQuality.High"/> at the tier's own
/// distance, frame 30 the same with <see cref="RenderServer.WaterSsrMaxDistance"/> long enough for the whole mirror image,
/// frame 40 SSR off (the sky's reflection only). Every captured frame logs the redness of the tower's mirror image at six
/// heights, with the CPU's <c>facing</c> fade and Fresnel there (the diagnosis of issue #259); at 48° a second tower
/// stands in the sea where the water is seen 62° down (the lower third of the screen), and logs the same. <c>--count 1</c>
/// self-checks the distance knob: the mirror image's foot is red at frame 20 and its top is not, the top is red at frame
/// 30, and nothing is red at frame 40. <c>--count 10</c> to <c>13</c> hold Off, Low, High and High with 400 m at
/// Walkaway's default view (2300 m at 48°) for the cost runs (<c>--profile</c>).
/// </summary>
public sealed class WaterSsrFarScene(HostOptions host) : RenderTestGame(host)
{
    internal const uint TierFrame = 20, FarFrame = 30, OffFrame = 40;
    private const float TowerWidth = 40f, TowerHeight = 60f, TowerDepth = 20f;
    private const float NearX = -80f, NearWidth = 30f, NearHeight = 40f, NearDepression = 62f;
    private static readonly float[] Heights = [5f, 15f, 25f, 35f, 45f, 55f];
    private static readonly float[] NearHeights = [5f, 15f, 25f, 35f];
    private Camera3D _camera = null!;
    private WaterMaterial3D _material = null!;
    private uint _frame;

    private (float Distance, float Pitch) View => Host.Count switch
    {
        2 => (260f, 48f),
        3 => (1000f, 48f),
        >= 10 => (2300f, 48f),
        _ => (260f, 20f),
    };

    // --count 10 to 13: the cost views (Walkaway's default 2300 m at 48°), the quality held: Off, Low, High, High + 400 m.
    private bool CostRun => Host.Count >= 10;

    private float FarDistance => Host.Count is 2 or 3 ? 400f : 250f;

    // At 48°, a second tower stands in the sea where the water is seen 62° down: the lower third of the screen.
    private bool HasNearTower => Host.Count is 2 or 3;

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

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(WaterSsrFarScene) };
        var (distance, pitch) = View;
        var p = pitch * MathF.PI / 180f;
        _camera = new Camera3D
        {
            Name = "Camera",
            Position = new Vector3(0f, distance * MathF.Sin(p), distance * MathF.Cos(p)),
            Fov = 50f,
            Near = 0.5f,
            Far = 12000f,
            Current = true,
        };
        _camera.LookAt(Vector3.Zero);
        scene.AddChild(_camera);
        scene.AddChild(new WorldEnvironment
        {
            Name = "Environment",
            Sky = new Sky { Mode = SkyEnvironmentType.Procedural },
            AmbientSource = AmbientSource.Sky,
            ReflectedLightSource = ReflectedLightSource.Sky,
        });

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
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = Color.FromArgb(255, 40, 10, 10),
                EmissionColor = Color.FromArgb(255, 255, 24, 16),
                EmissionEnergy = 12f,
            },
        });

        if (HasNearTower)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = "NearTower",
                Mesh = new BoxMesh { Size = new Vector3(NearWidth, NearHeight + 12f, NearWidth) },
                Position = new Vector3(NearX, (NearHeight - 12f) * 0.5f, NearZ - NearWidth * 0.5f),
                MaterialOverride = new StandardMaterial3D
                {
                    AlbedoColor = Color.FromArgb(255, 40, 10, 10),
                    EmissionColor = Color.FromArgb(255, 255, 24, 16),
                    EmissionEnergy = 12f,
                },
            });
        }

        _material = new WaterMaterial3D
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
        Tree.ChangeScene(scene);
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

        render.WaterSsr = _frame > FarFrame ? WaterSsrQuality.Off : WaterSsrQuality.High;
        render.WaterSsrMaxDistance = _frame > TierFrame && _frame <= FarFrame ? FarDistance : 0f;
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        base.OnFrameCaptured(capture);
        if (CostRun || _frame is not (TierFrame or FarFrame or OffFrame))
            return;

        var redness = new float[Heights.Length];
        var line = new System.Text.StringBuilder();
        for (var i = 0; i < Heights.Length; i++)
            redness[i] = Measure(capture, line, new Vector3(0f, Heights[i], 0f));
        if (HasNearTower)
        {
            line.Append(" || near tower");
            foreach (var h in NearHeights)
                Measure(capture, line, new Vector3(NearX, h, NearZ));
        }

        var what = _frame switch { TierFrame => "High", FarFrame => $"High + {FarDistance:0} m", _ => "Off" };
        var (distance, pitch) = View;
        Log.Info($"Water SSR far ({distance:0} m, {pitch:0}°, {what}):{line}");

        if (Host.Count is 0 or 1)
            CheckDistance(redness);
    }

    // 260 m at 20°: the mirror image's top needs rays of ~160 m, beyond High's 60 m.
    private void CheckDistance(float[] redness)
    {
        var foot = redness[0];
        var top = redness[^1];
        switch (_frame)
        {
            case TierFrame when !(foot > 40f):
                Fail($"With High the foot of the tower's mirror image is not red (redness {foot:0}).");
                break;
            case TierFrame when top > 20f:
                Fail($"With High (60 m) the top of the tower's mirror image is red (redness {top:0}): its rays need ~160 m.");
                break;
            case FarFrame when !(top > 40f):
                Fail($"With waterSsrMaxDistance {FarDistance:0} the top of the tower's mirror image is not red (redness {top:0}).");
                break;
            case OffFrame when MathF.Max(foot, top) > 20f:
                Fail($"Without SSR the tower's mirror image is red (redness {MathF.Max(foot, top):0}).");
                break;
        }
    }

    // The redness of the mirror image of a point on a tower's front face, logged with what limits it there.
    private float Measure(FrameCapture capture, System.Text.StringBuilder line, Vector3 face)
    {
        var redness = Redness(capture, face with { Y = -face.Y });
        var (facing, fresnel, ray, depression) = Limits(face);
        line.Append(System.Globalization.CultureInfo.InvariantCulture,
            $" | {face.Y:0} m: red {redness:0} (seen {depression:0}° down, ray {ray:0} m, facing {facing:0.00}, F {fresnel:0.000})");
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

    // What limits the reflection of a point on a tower's face: the shader's `facing` fade (view-space R.z from 0 to 0.4),
    // flat water's Schlick Fresnel (F0 = 0.02), the reflected ray's length from the water to the face, and how far
    // below the horizon the camera sees that water.
    private (float Facing, float Fresnel, float Ray, float Depression) Limits(Vector3 face)
    {
        var eye = _camera.GlobalPosition;
        var mirror = face with { Y = -face.Y };
        var t = eye.Y / (eye.Y - mirror.Y);
        var water = eye + (mirror - eye) * t;
        var d = Vector3.Normalize(water - eye);
        var r = Vector3.Reflect(d, Vector3.UnitY);
        var back = Vector3.Normalize(eye); // the camera looks at the origin; view space looks down −Z
        var rz = Vector3.Dot(r, back);
        var s = Math.Clamp(rz / 0.4f, 0f, 1f);
        var facing = 1f - s * s * (3f - 2f * s);
        var cos = MathF.Max(-d.Y, 0f);
        var fresnel = 0.02f + 0.98f * MathF.Pow(1f - cos, 5f);
        return (facing, fresnel, Vector3.Distance(water, face), MathF.Asin(cos) * 180f / MathF.PI);
    }

    protected override void DisposeScene()
    {
    }
}
