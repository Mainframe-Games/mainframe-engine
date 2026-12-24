using System.Numerics;

namespace MainframeEngine.DevTools;

/// <summary>Between places in the world and points of the window, for the camera of edit mode.</summary>
internal readonly struct HandleView
{
    private readonly Vector3 _right;
    private readonly Vector3 _up;
    private readonly float _reach; // half the height of what is seen, a metre away
    private readonly float _near;

    /// <param name="camera">The camera.</param>
    /// <param name="size">The size of the view, in window points.</param>
    public HandleView(PerspectiveCamera camera, Vector2 size)
    {
        (Position, Forward, Size, _near) = (camera.Position, camera.Forward, size, camera.Near);
        _right = Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up));
        _up = Vector3.Cross(_right, camera.Forward);
        _reach = MathF.Tan(float.DegreesToRadians(camera.FieldOfView) * 0.5f);
    }

    public Vector3 Position { get; }

    public Vector3 Forward { get; }

    /// <summary>In window points.</summary>
    public Vector2 Size { get; }

    public Vector3 Right => _right;

    public Vector3 Up => _up;

    /// <summary>Where a place is seen; false behind the camera.</summary>
    public bool TryProject(Vector3 place, out Vector2 point)
    {
        var from = place - Position;
        var depth = Vector3.Dot(from, Forward);
        point = default;
        if (depth <= _near)
            return false;
        var metre = Size.Y * 0.5f / (depth * _reach);
        point = (Size * 0.5f) + new Vector2(Vector3.Dot(from, _right) * metre, -Vector3.Dot(from, _up) * metre);
        return true;
    }

    /// <summary>The direction from the camera through a point.</summary>
    public Vector3 Ray(Vector2 point)
    {
        var from = (point - (Size * 0.5f)) * (2f * _reach / Size.Y);
        return Vector3.Normalize(Forward + (_right * from.X) - (_up * from.Y));
    }

    /// <summary>How long a point of the window is at the distance of a place.</summary>
    public float MetresPerPoint(Vector3 place) => MathF.Max(Vector3.Dot(place - Position, Forward), _near) * _reach * 2f / Size.Y;
}
