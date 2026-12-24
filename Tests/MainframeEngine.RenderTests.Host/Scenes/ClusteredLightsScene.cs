using System.Globalization;
using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

using Color = System.Drawing.Color;

/// <summary>
/// ADR 0306 (issue #301): 200 unshadowed omni lights of range 12 m in a 20 × 10 grid over a floor (Blinn-Phong on the
/// left half, PBR on the right), four unshadowed spot lights on boxes and one shadowed omni light. The camera looks down
/// the floor from one end, so most lamps are far from it: before the clusters only the 16 nearest lit the ground. The
/// lamps bob by frame number (deterministic), so every frame bins changed lights. Self-checks on the capture frame that
/// the shadowed light alone is in the lights UBO and that the clusters hold the lamps in view.
/// </summary>
public sealed class ClusteredLightsScene(HostOptions host) : ShadowSceneBase(host)
{
    public const uint Captured = 8;
    public const int Columns = 20;
    public const int Rows = 10;
    private const float Spacing = 7f;

    private readonly List<OmniLight3D> _lamps = [];
    private int _checks;

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        Camera.Position = new Vector3(0f, 18f, 44f);
        Camera.LookAt(new Vector3(0f, 0f, -10f));
        Camera.Far = 300f;
        Environment.AmbientColor = new Vector3(0.03f, 0.03f, 0.035f);

        var width = Columns * Spacing;
        var depth = Rows * Spacing;
        scene.AddChild(new MeshInstance3D
        {
            Name = "FloorBlinnPhong",
            Position = new Vector3(-width / 4f, 0f, -depth / 2f + 20f),
            Mesh = new PlaneMesh { Size = new Vector2(width / 2f, depth + 20f) },
            MaterialOverride = Plain(200, 200, 200),
        });
        scene.AddChild(new MeshInstance3D
        {
            Name = "FloorPbr",
            Position = new Vector3(width / 4f, 0f, -depth / 2f + 20f),
            Mesh = new PlaneMesh { Size = new Vector2(width / 2f, depth + 20f) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 200, 200, 200), Roughness = 0.6f },
        });

        for (var row = 0; row < Rows; row++)
        {
            for (var column = 0; column < Columns; column++)
            {
                var n = row * Columns + column;
                var lamp = new OmniLight3D
                {
                    Name = string.Create(CultureInfo.InvariantCulture, $"Lamp{n}"),
                    Position = LampPosition(n, 0),
                    Color = Hue(n),
                    Energy = 1.5f,
                    Range = 12f,
                    CastsShadows = false,
                };
                scene.AddChild(lamp);
                _lamps.Add(lamp);
            }
        }

        var box = new BoxMesh();
        for (var i = 0; i < 4; i++)
        {
            var x = -30f + i * 20f;
            scene.AddChild(new MeshInstance3D { Name = $"Box{i}", Position = new Vector3(x, 1f, 10f), Scale = new Vector3(2f), Mesh = box, MaterialOverride = Plain(230, 230, 230) });
            var spot = new SpotLight3D
            {
                Name = $"Spot{i}",
                Position = new Vector3(x, 8f, 10f),
                Color = new Vector3(1f, 0.95f, 0.8f),
                Energy = 3f,
                Range = 14f,
                OuterConeAngle = 25f,
                InnerConeAngle = 15f,
                CastsShadows = false,
            };
            scene.AddChild(spot);
            spot.LookAt(new Vector3(x, 0f, 10f), Vector3.UnitZ);
        }

        scene.AddChild(new OmniLight3D { Name = "Shadowed", Position = new Vector3(0f, 3f, 14f), Color = new Vector3(1f, 1f, 1f), Energy = 2f, Range = 10f, CastsShadows = true });
    }

    private static Vector3 LampPosition(int n, ulong frame)
    {
        var column = n % Columns;
        var row = n / Columns;
        var bob = 0.25f * MathF.Sin(frame * 0.3f + n);
        return new Vector3((column - (Columns - 1) / 2f) * Spacing, 1.2f + bob, -row * Spacing);
    }

    private static Vector3 Hue(int n)
    {
        var h = n * 0.618034f % 1f * 6f;
        var x = 1f - MathF.Abs(h % 2f - 1f);
        var (r, g, b) = (int)h switch
        {
            0 => (1f, x, 0f),
            1 => (x, 1f, 0f),
            2 => (0f, 1f, x),
            3 => (0f, x, 1f),
            4 => (x, 0f, 1f),
            _ => (1f, 0f, x),
        };
        return new Vector3(0.35f + 0.65f * r, 0.35f + 0.65f * g, 0.35f + 0.65f * b);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        for (var n = 0; n < _lamps.Count; n++)
            _lamps[n].Position = LampPosition(n, gameTime.FrameCount);
    }

    private protected override void OnHostMainPass(in GameTime gameTime)
    {
        base.OnHostMainPass(gameTime);
        if (gameTime.FrameCount != Captured)
            return;
        _checks++;
        var lights = Root.World3D.Lights;
        if (lights.ShadedPointCount != 1 || lights.ShadedSpotCount != 0)
            Fail(string.Create(CultureInfo.InvariantCulture, $"the lights UBO holds {lights.ShadedPointCount} point and {lights.ShadedSpotCount} spot lights, expected only the shadowed omni"));
        if (lights.ClusteredLightCount < 150)
            Fail(string.Create(CultureInfo.InvariantCulture, $"the clusters hold {lights.ClusteredLightCount} lights, expected most of the 204 unshadowed ones"));
    }

    protected override void DisposeScene()
    {
        if (_checks != 1 && Host.AllocationMeasuredFrames == 0)
            Fail($"the clustered lights self-check ran {_checks} times, expected 1");
        base.DisposeScene();
    }
}
