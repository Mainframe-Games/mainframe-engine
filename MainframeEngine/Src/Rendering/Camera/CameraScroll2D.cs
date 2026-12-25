using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Where a 2D camera is on its way to where it should be: Godot's <c>Camera2D::get_camera_transform</c>, of nodes and entities.</summary>
internal struct CameraScroll2D()
{
    /// <summary>How far in front of the canvas a 3D world is seen from.</summary>
    public const float DefaultDistance = 500f;

    private bool _starts = true;
    private Vector2 _position;

    /// <summary>The position after smoothing.</summary>
    public Vector2 Smoothed;

    /// <summary>The view's rotation in radians.</summary>
    public float Angle { readonly get; private set; }

    /// <summary>The middle of the view on the canvas.</summary>
    public Vector2 Center { readonly get; private set; }

    /// <summary>Where the view is within the margins, from −1 to 1, while it does not drag; or once after <see cref="DragOffsetChangedX"/>.</summary>
    public Vector2 DragOffset;

    public bool DragOffsetChangedX;
    public bool DragOffsetChangedY;

    /// <summary>The next update goes to the camera at once.</summary>
    public void Start() => _starts = true;

    /// <summary>Takes away what the smoothing has left.</summary>
    public void Arrive() => Smoothed = _position;

    /// <summary>A camera for the 3D world as the canvas has it: along +Z, with Y down.</summary>
    public static OrthographicCamera NewRenderCamera() => new() { Forward = Vector3.UnitZ, Up = -Vector3.UnitY };

    /// <summary>Has a <see cref="NewRenderCamera"/> show a 3D world where the view is on the canvas, one unit as large as a pixel.</summary>
    public readonly void Aim(OrthographicCamera camera, Vector2 size, float scale, float distance)
    {
        camera.Position = new Vector3(Center, -distance);
        camera.Size = size;
        camera.Zoom = scale;
    }

    /// <summary>From the canvas to the view, <paramref name="delta"/> seconds after the last time.</summary>
    /// <param name="view">The settings.</param>
    /// <param name="at">Where the camera is.</param>
    /// <param name="rotation">Its rotation in radians.</param>
    /// <param name="size">The size of the view, in canvas units at a zoom of 1.</param>
    /// <param name="delta">Seconds.</param>
    public Transform2D Update(in CameraView2D view, Vector2 at, float rotation, Vector2 size, float delta)
    {
        var scale = Vector2.One / view.Zoom;
        var half = view.AnchorMode == Camera2DAnchorMode.DragCenter ? size * 0.5f * scale : Vector2.Zero;
        Vector2 position;
        if (_starts)
        {
            position = Smoothed = _position = at;
            _starts = false;
        }
        else
        {
            if (view.AnchorMode == Camera2DAnchorMode.DragCenter)
            {
                _position.X = Drag(_position.X, at.X, size.X * 0.5f, scale.X, view.DragHorizontal, view.DragMin.X, view.DragMax.X, DragOffset.X, ref DragOffsetChangedX);
                _position.Y = Drag(_position.Y, at.Y, size.Y * 0.5f, scale.Y, view.DragVertical, view.DragMin.Y, view.DragMax.Y, DragOffset.Y, ref DragOffsetChangedY);
            }
            else
            {
                _position = at;
            }

            if (view.LimitSmoothed)
            {
                var seen = new Rect2(_position - half, size * scale);
                _position.X -= Over(seen.Position.X, seen.Size.X, view.LimitMin.X, view.LimitMax.X);
                _position.Y -= Over(seen.Position.Y, seen.Size.Y, view.LimitMin.Y, view.LimitMax.Y);
            }

            position = Smoothed = view.Smoothing > 0f ? (_position - Smoothed) * (view.Smoothing * delta) + Smoothed : _position;
        }

        if (view.Rotates)
        {
            Angle = view.RotationSmoothing > 0f ? LerpAngle(Angle, rotation, view.RotationSmoothing * delta) : rotation;
            half = Rotated(half, Angle);
        }

        var corner = position - half;
        if (view.Smoothing <= 0f || !view.LimitSmoothed)
        {
            var far = corner + 2f * (position - corner);
            corner.X = Within(corner.X, far.X, view.LimitMin.X, view.LimitMax.X);
            corner.Y = Within(corner.Y, far.Y, view.LimitMin.Y, view.LimitMax.Y);
        }

        corner += view.Offset;
        var place = view.Rotates ? Transform2D.FromTrs(corner, Angle, scale) : new Transform2D(new Vector2(scale.X, 0), new Vector2(0, scale.Y), corner);
        Center = place.TransformPoint(0.5f * size);
        return place.AffineInverse();
    }

    private static float Drag(float from, float to, float half, float scale, bool drags, float before, float after, float offset, ref bool changed)
    {
        if (drags && !changed)
            return MathF.Max(MathF.Min(from, to + half * scale * before), to - half * scale * after);
        changed = false;
        return to + half * (offset < 0f ? after : before) * offset;
    }

    // How far a view goes over the limits; one that is larger than what they leave is put in their middle.
    private static float Over(float start, float length, float min, float max)
    {
        if (min > max - length)
            return start + (length - max - min) / 2f;
        return start < min ? start - min : start + length > max ? start + length - max : 0f;
    }

    private static float Within(float start, float end, float min, float max)
    {
        if (min > max - (end - start))
            return (min + max - (end - start)) / 2f;
        return start < min ? min : end > max ? max - (end - start) : start;
    }

    private static Vector2 Rotated(Vector2 v, float angle)
    {
        var (sin, cos) = MathF.SinCos(angle);
        return new Vector2(v.X * cos - v.Y * sin, v.X * sin + v.Y * cos);
    }

    private static float LerpAngle(float from, float to, float weight)
    {
        var difference = (to - from) % MathF.Tau;
        var distance = (2f * difference) % MathF.Tau - difference;
        return from + distance * weight;
    }
}
