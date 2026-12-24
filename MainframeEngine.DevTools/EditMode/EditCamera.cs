using System.Numerics;

namespace MainframeEngine.DevTools;

/// <summary>The camera of edit mode, which flies where the developer wants. Those of the game stay as they are.</summary>
internal sealed class EditCamera
{
    private const float DegreesPerPoint = 0.15f;
    private const float FastFactor = 4f;
    private const float SlowestSpeed = 0.1f;
    private const float FastestSpeed = 2000f;

    /// <summary>What the root viewport is drawn with meanwhile.</summary>
    public PerspectiveCamera View { get; private set; } = new();

    /// <summary>Metres a second.</summary>
    public float Speed { get; private set; } = 6f;

    /// <summary>Goes to where the game's camera is, without its roll; without a camera, to a place some metres from the origin.</summary>
    public void StartFrom(SceneViewport viewport)
    {
        View = new PerspectiveCamera { Far = 4000f, FieldOfView = 60f, Position = new Vector3(0f, 4f, 10f) };
        var target = Vector3.Zero;
        if (viewport.ViewCamera is { } game && game.SyncRenderCamera(CameraProjection.AspectOf(viewport.Size)) is PerspectiveCamera seen)
        {
            (View.Position, View.FieldOfView, View.Near, View.Far) = (seen.Position, seen.FieldOfView, seen.Near, seen.Far);
            target = seen.Position + seen.Forward;
        }

        View.LookAt(target);
    }

    public void Look(Vector2 points) => View.ModifyDirection(points.X * DegreesPerPoint, points.Y * DegreesPerPoint);

    /// <summary>Moves it for a frame.</summary>
    /// <param name="direction">To the right, up in the world, and forward; each from -1 to 1.</param>
    /// <param name="fast">Four times as fast.</param>
    /// <param name="delta">Seconds.</param>
    public void Fly(Vector3 direction, bool fast, float delta)
    {
        if (direction == Vector3.Zero)
            return;
        var right = Vector3.Normalize(Vector3.Cross(View.Forward, Vector3.UnitY));
        var way = Vector3.Normalize((right * direction.X) + (Vector3.UnitY * direction.Y) + (View.Forward * direction.Z));
        if (float.IsFinite(way.X)) // up against forward can cancel out
            View.Position += way * (Speed * (fast ? FastFactor : 1f) * delta);
    }

    /// <summary>Faster or slower, by the notches of a mouse wheel.</summary>
    public void ChangeSpeed(float notches) => Speed = Math.Clamp(Speed * MathF.Pow(1.2f, notches), SlowestSpeed, FastestSpeed);

    /// <summary>Goes back or forward, looking the same way, until a box fills the view.</summary>
    public void Frame(in Aabb box)
    {
        var radius = MathF.Max(box.Extents.Length(), 0.05f);
        var distance = radius / MathF.Sin(float.DegreesToRadians(View.FieldOfView) * 0.5f);
        View.Position = box.Center - (View.Forward * MathF.Max(distance, View.Near + radius));
    }
}
