using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// World lines (issue #305): <see cref="GizmoDrawList"/> lines with a width in metres, depth-tested in
/// <see cref="SceneViewport.Gizmos"/>. The camera stands <see cref="EyeHeight"/> above a long grey floor and looks
/// level down −Z. A white line <see cref="GroundWidth"/> wide lies on the floor along the view to the horizon (it must
/// stay whole far away, not dashed), and one <see cref="CrossWidth"/> wide across the view <see cref="CrossDistance"/>
/// ahead (a camera-facing quad on a floor: its near half must not sink into it). Two orange posts <see cref="PostWidth"/>
/// wide stand <see cref="PostDistance"/> in front of the camera above the horizon: the left one ignores exposure, the
/// right one does not. The exposure is <see cref="HighExposure"/> (or 1 with <c>--count 1</c>). Re-added every frame.
/// </summary>
public sealed class WorldLinesScene(HostOptions host) : ShadowSceneBase(host)
{
    public const float EyeHeight = 1.6f;
    public const float Fov = 60f;
    public const float GroundWidth = 0.04f;
    public const float CrossWidth = 0.1f;
    public const float CrossDistance = 5f;
    public const float PostWidth = 0.15f;
    public const float PostDistance = 6f;
    public const float PostX = 1.5f;
    public const float PostBottom = 2.0f, PostTop = 3.2f;
    public const float HighExposure = 4f;
    public const uint ShotFrame = 8;

    private static readonly Vector4 White = new(1f, 1f, 1f, 1f);
    private static readonly Vector4 Orange = new(0.95f, 0.55f, 0.15f, 1f);

    /// <summary>Framebuffer pixels per metre at <paramref name="distance"/> in front of the camera.</summary>
    public static float PixelsPerMeter(float distance, int imageHeight) =>
        imageHeight * 0.5f / MathF.Tan(Fov * MathF.PI / 360f) / distance;

    /// <summary>The framebuffer pixel of a point (the camera at (0, <see cref="EyeHeight"/>, 0) looking down −Z).</summary>
    public static Vector2 ToPixel(Vector3 point, int width, int height)
    {
        var scale = PixelsPerMeter(-point.Z, height);
        return new Vector2(width * 0.5f + point.X * scale, height * 0.5f - (point.Y - EyeHeight) * scale);
    }

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        Vulkan.Exposure = Host.Count == 1 ? 1f : HighExposure;
        Camera.Position = new Vector3(0, EyeHeight, 0);
        Camera.Fov = Fov;
        Camera.Far = 2000f;
        Camera.LookAt(new Vector3(0, EyeHeight, -100f));
        scene.AddChild(Sun(new Vector3(-0.3f, -0.6f, -0.5f)));
        scene.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Position = new Vector3(0, 0, -600f),
            Mesh = new PlaneMesh { Size = new Vector2(40f, 1220f) },
            MaterialOverride = Plain(70, 72, 78),
        });
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (Scene.GetViewport() is not { } viewport)
            return;
        var lines = viewport.Gizmos;
        lines.Line(new Vector3(0, 0, 4f), new Vector3(0, 0, -1200f), White, GroundWidth, LineWidthUnit.Meters);
        lines.Line(new Vector3(-12f, 0, -CrossDistance), new Vector3(12f, 0, -CrossDistance), White, CrossWidth, LineWidthUnit.Meters);
        lines.Line(new Vector3(-PostX, PostBottom, -PostDistance), new Vector3(-PostX, PostTop, -PostDistance), Orange, PostWidth,
            LineWidthUnit.Meters, ignoreExposure: true);
        lines.Line(new Vector3(PostX, PostBottom, -PostDistance), new Vector3(PostX, PostTop, -PostDistance), Orange, PostWidth,
            LineWidthUnit.Meters);
    }
}
