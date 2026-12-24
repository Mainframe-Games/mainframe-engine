using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// Issue #312 (ADR 0308): global shader parameters. Two quads facing the camera in front of a dark wall, lit by a sun from
/// the camera's side: <c>spatial_globals.slang</c> (globals only) on the left, <c>spatial_globals_textured.slang</c> (a
/// material with a texture, then the globals) on the right. Both read <c>tint</c> and <c>lift</c> from their
/// <c>struct Globals</c>. Until <see cref="SetFrame"/> nothing is set: both are white at rest (their defaults). Then
/// <see cref="RenderServer.SetGlobalShaderParameter(string, Color)"/> makes both red and lifts them by <see cref="Lift"/>
/// in every pass: the colour pass, the depth prepass (the TAA variant), the shadow casters (their shadows on the wall move
/// up) and the object-ID pass (self-checked picks above the quads' resting tops). <c>animate</c> moves the lift every
/// frame after that (the allocation gate's variant).
/// </summary>
public sealed class SpatialGlobalsScene(HostOptions host, bool animate = false) : ShadowSceneBase(host)
{
    public const uint RestFrame = 4, SetFrame = 6, PickFrame = 10, CheckFrame = 18, Frame = 20;
    public const float Fov = 60f, CameraDistance = 6f, WallDistance = 8f, Lift = 0.6f, QuadX = 1.2f, Half = 0.5f;

    /// <summary>The sun's direction: each quad's shadow on the wall 2 m behind it falls 1.2 m right and 0.8 m down.</summary>
    public static readonly Vector3 SunDirection = new(0.6f, -0.4f, -1f);

    private readonly List<(string What, Task<PickResult> Task, Node Expected)> _picks = [];
    private readonly MeshInstance3D[] _quads = new MeshInstance3D[2];
    private bool _checked;

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        Camera.Fov = Fov;
        Camera.Position = new Vector3(0, 0, CameraDistance);
        Camera.LookAt(Vector3.Zero);
        scene.AddChild(Sun(SunDirection, energy: 1.2f));
        scene.AddChild(new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0, 0, CameraDistance - WallDistance),
            RotationDegrees = new Vector3(90, 0, 0),
            Mesh = new PlaneMesh { Size = new Vector2(30, 30) },
            MaterialOverride = Plain(30, 40, 70),
        });

        var plain = Shader.Load(ContentPaths.Resolve("Assets/Shaders/spatial_globals.slang"));
        var textured = new ShaderMaterial { Shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/spatial_globals_textured.slang")) };
        ReadOnlySpan<byte> grey = [235, 235, 235, 255, 225, 225, 225, 255, 225, 225, 225, 255, 235, 235, 235, 255];
        textured.SetShaderParameter("pattern", Texture2D.FromPixels(2, 2, grey));
        for (var i = 0; i < _quads.Length; i++)
        {
            _quads[i] = new MeshInstance3D
            {
                Name = $"Quad{i}",
                Position = new Vector3(i == 0 ? -QuadX : QuadX, 0, 0),
                Mesh = new QuadMesh { Size = new Vector2(2 * Half, 2 * Half) },
                MaterialOverride = i == 0 ? new ShaderMaterial { Shader = plain } : textured,
            };
            scene.AddChild(_quads[i]);
        }
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var render = Servers.Render!;
        var frame = gameTime.FrameCount;
        if (frame == SetFrame)
        {
            render.SetGlobalShaderParameter("tint", new Color(0.9f, 0.08f, 0.08f));
            render.SetGlobalShaderParameter("lift", Lift);
            if (!render.TryGetGlobalShaderParameter("lift", out var lift) || lift.X != Lift)
                Fail($"TryGetGlobalShaderParameter(\"lift\") gave {lift}");
        }
        else if (animate && frame > SetFrame)
        {
            render.SetGlobalShaderParameter("lift", Lift * (0.5f + 0.5f * MathF.Sin(frame * 0.1f)));
        }

        if (frame == PickFrame && !animate)
        {
            // Above the quads' resting tops, inside the lifted quads: only the ID pass's lifted vertices hit them there.
            var extent = Vulkan.SwapchainExtent;
            var y = ScreenY(Half + Lift / 2, CameraDistance);
            for (var i = 0; i < _quads.Length; i++)
            {
                var x = ScreenX(i == 0 ? -QuadX : QuadX, CameraDistance, extent.Width / (float)extent.Height);
                _picks.Add(($"lifted quad {i}", render.PickAsync((int)(x * extent.Width), (int)(y * extent.Height)), _quads[i]));
            }
        }

        if (frame == CheckFrame && !animate)
        {
            _checked = true;
            foreach (var (what, task, expected) in _picks)
            {
                if (!task.IsCompletedSuccessfully)
                    Fail($"pick '{what}' did not complete ({task.Status})");
                else if (task.Result.Entity != Shown[expected])
                    Fail($"pick '{what}': expected {expected.Name}, got {task.Result.Entity} (id {task.Result.ObjectId})");
            }
        }
    }

    /// <summary>A world X at <paramref name="distance"/> from the camera as a fraction of the frame's width.</summary>
    public static float ScreenX(float x, float distance, float aspect) => 0.5f + x / (2f * distance * MathF.Tan(Fov * MathF.PI / 360f) * aspect);

    /// <summary>A world Y at <paramref name="distance"/> from the camera as a fraction of the frame's height (0 at the top).</summary>
    public static float ScreenY(float y, float distance) => 0.5f - y / (2f * distance * MathF.Tan(Fov * MathF.PI / 360f));

    protected override void DisposeScene()
    {
        if (!_checked && !animate)
            Fail($"the picking self-check did not run (frame {CheckFrame})");
    }
}
