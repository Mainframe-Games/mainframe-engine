using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>A sign where a light, a camera or a sound is, which has nothing else to see or click; and the shape of the one that is selected.</summary>
internal sealed class EntityIcons
{
    private const float Radius = 12f; // window points
    private const float Farthest = 300f; // metres
    private const int Most = 1000;

    private static readonly Vector4 s_back = new(0.04f, 0.06f, 0.12f, 0.75f);
    private static readonly Vector4 s_camera = new(0.8f, 0.86f, 1f, 1f);
    private static readonly Vector4 s_sound = new(0.55f, 0.9f, 0.75f, 1f);

    private readonly List<(Entity Entity, Vector2 At, float Distance)> _drawn = [];

    private enum Sign
    {
        Sun,
        Lamp,
        Spot,
        Camera,
        Sound,
    }

    public bool Visible { get; set; } = true;

    /// <summary>The entity whose sign is at a point of the window; the nearest to the camera of several.</summary>
    public Entity At(Vector2 point)
    {
        var (found, nearest) = (Entity.Null, float.PositiveInfinity);
        foreach (var (entity, at, distance) in _drawn)
        {
            if (distance < nearest && Vector2.Distance(at, point) <= Radius)
                (found, nearest) = (entity, distance);
        }

        return found;
    }

    public void Draw(GizmoDrawList gizmos, in HandleView view, World world, WorldCell origin, float pixelsPerPoint)
    {
        _drawn.Clear();
        if (!Visible)
            return;
        var pen = new Pen(gizmos, view, 1.5f * pixelsPerPoint);
        foreach (var chunk in world.Query<DirectionalLightSource, LocalTransform>())
        {
            for (var i = 0; i < chunk.Count; i++)
                Add(pen, Sign.Sun, chunk.Entities[i], EntityPlace.In3D(chunk, i, origin), ColorOf(chunk.ReadColumn<DirectionalLightSource>()[i].Color));
        }

        foreach (var chunk in world.Query<OmniLightSource, LocalTransform>())
        {
            for (var i = 0; i < chunk.Count; i++)
                Add(pen, Sign.Lamp, chunk.Entities[i], EntityPlace.In3D(chunk, i, origin), ColorOf(chunk.ReadColumn<OmniLightSource>()[i].Color));
        }

        foreach (var chunk in world.Query<SpotLightSource, LocalTransform>())
        {
            for (var i = 0; i < chunk.Count; i++)
                Add(pen, Sign.Spot, chunk.Entities[i], EntityPlace.In3D(chunk, i, origin), ColorOf(chunk.ReadColumn<SpotLightSource>()[i].Color));
        }

        foreach (var chunk in world.Query<CameraView, LocalTransform>())
        {
            for (var i = 0; i < chunk.Count; i++)
                Add(pen, Sign.Camera, chunk.Entities[i], EntityPlace.In3D(chunk, i, origin), s_camera);
        }

        foreach (var chunk in world.Query<AudioEmitter3D, LocalTransform>())
        {
            for (var i = 0; i < chunk.Count; i++)
                Add(pen, Sign.Sound, chunk.Entities[i], EntityPlace.In3D(chunk, i, origin), s_sound);
        }
    }

    // A dark light still has a sign to be seen.
    private static Vector4 ColorOf(Vector3 light) => new(Vector3.Clamp(Vector3.Lerp(light, Vector3.One, 0.25f), Vector3.Zero, Vector3.One), 1f);

    private void Add(Pen pen, Sign sign, Entity entity, Vector3 place, Vector4 color)
    {
        var distance = Vector3.Distance(place, pen.View.Position);
        if (_drawn.Count >= Most || distance > Farthest || !pen.View.TryProject(place, out var at) || at.X < -Radius || at.Y < -Radius || at.X > pen.View.Size.X + Radius || at.Y > pen.View.Size.Y + Radius)
            return;
        _drawn.Add((entity, at, distance));
        pen.Begin(place, color);
        switch (sign)
        {
            case Sign.Sun:
                pen.Circle(0f, 0f, 3.5f);
                for (var i = 0; i < 8; i++)
                {
                    var (y, x) = MathF.SinCos(i * MathF.Tau / 8f);
                    pen.Line(x * 5.5f, y * 5.5f, x * 8f, y * 8f);
                }

                break;
            case Sign.Lamp:
                pen.Circle(0f, 1.5f, 4.5f);
                pen.Line(-2f, -5f, 2f, -5f);
                pen.Line(-1.5f, -7.5f, 1.5f, -7.5f);
                break;
            case Sign.Spot:
                pen.Line(-2f, 6f, 2f, 6f);
                pen.Line(-2f, 6f, -6f, -3f);
                pen.Line(2f, 6f, 6f, -3f);
                pen.Line(-6f, -3f, 6f, -3f);
                pen.Line(0f, -5f, 0f, -8f);
                break;
            case Sign.Camera:
                pen.Box(-7f, -4f, 3f, 4f);
                pen.Line(3f, 1f, 7f, 4f);
                pen.Line(7f, 4f, 7f, -4f);
                pen.Line(7f, -4f, 3f, -1f);
                break;
            case Sign.Sound:
                pen.Box(-7f, -2.5f, -4f, 2.5f);
                pen.Line(-4f, 2.5f, 0f, 6f);
                pen.Line(0f, 6f, 0f, -6f);
                pen.Line(0f, -6f, -4f, -2.5f);
                pen.Line(3f, 3f, 4f, 0f);
                pen.Line(4f, 0f, 3f, -3f);
                pen.Line(6f, 5f, 7.5f, 0f);
                pen.Line(7.5f, 0f, 6f, -5f);
                break;
        }
    }

    // Draws in points, to the right and up from the middle of a sign.
    private struct Pen(GizmoDrawList gizmos, HandleView view, float width)
    {
        private Vector3 _middle;
        private Vector4 _color;
        private float _point;

        public readonly HandleView View => view;

        public void Begin(Vector3 middle, Vector4 color)
        {
            (_middle, _color, _point) = (middle, color, view.MetresPerPoint(middle));
            gizmos.Disc(middle, view.Right, view.Up, Radius * _point, s_back, 24);
        }

        public readonly void Line(float x, float y, float toX, float toY) => gizmos.Line(At(x, y), At(toX, toY), _color, width);

        public readonly void Circle(float x, float y, float radius) => gizmos.Circle(At(x, y), view.Right, view.Up, radius * _point, _color, width, 16);

        public readonly void Box(float left, float bottom, float right, float top)
        {
            Line(left, bottom, right, bottom);
            Line(right, bottom, right, top);
            Line(right, top, left, top);
            Line(left, top, left, bottom);
        }

        private readonly Vector3 At(float x, float y) => _middle + (((view.Right * x) + (view.Up * y)) * _point);
    }

    // ── The selected one ───────────────────────────────────────────────────────

    /// <summary>Draws how far a light or a sound reaches, or what a camera sees. False for anything else.</summary>
    public static bool DrawShape(GizmoDrawList gizmos, World world, Entity entity, in Matrix4x4 place, float aspect, float width)
    {
        var at = place.Translation;
        var x = Vector3.Normalize(new Vector3(place.M11, place.M12, place.M13));
        var y = Vector3.Normalize(new Vector3(place.M21, place.M22, place.M23));
        var forward = -Vector3.Normalize(new Vector3(place.M31, place.M32, place.M33));
        var drawn = false;
        if (world.TryGet<OmniLightSource>(entity, out var omni))
            drawn = Sphere(gizmos, at, omni.Range, ColorOf(omni.Color), width);
        if (world.TryGet<AudioEmitter3D>(entity, out var sound))
            drawn = Sphere(gizmos, at, sound.MaxDistance > 0f ? sound.MaxDistance : sound.UnitSize, s_sound, width);
        if (world.TryGet<SpotLightSource>(entity, out var spot))
        {
            var color = ColorOf(spot.Color);
            var (sin, cos) = MathF.SinCos(float.DegreesToRadians(Math.Clamp(spot.OuterConeAngle, 0f, 90f)));
            var end = at + (forward * spot.Range * cos);
            gizmos.Circle(end, x, y, spot.Range * sin, color, width);
            gizmos.Line(at, end + (x * spot.Range * sin), color, width);
            gizmos.Line(at, end - (x * spot.Range * sin), color, width);
            gizmos.Line(at, end + (y * spot.Range * sin), color, width);
            gizmos.Line(at, end - (y * spot.Range * sin), color, width);
            drawn = true;
        }

        if (world.TryGet<DirectionalLightSource>(entity, out var sun))
        {
            gizmos.Line(at, at + (forward * 1.6f), ColorOf(sun.Color), width);
            gizmos.Cone(at + (forward * 2f), forward, 0.4f, 0.14f, ColorOf(sun.Color));
            drawn = true;
        }

        if (world.TryGet<CameraView>(entity, out var camera))
        {
            const float Shown = 3f; // metres of what it sees
            var depth = MathF.Min(camera.Far, Shown);
            var up = y * (MathF.Tan(float.DegreesToRadians(camera.Fov) * 0.5f) * depth);
            var right = x * (up.Length() * aspect);
            var end = at + (forward * depth);
            Span<Vector3> corners = [end - right - up, end + right - up, end + right + up, end - right + up];
            for (var i = 0; i < corners.Length; i++)
            {
                gizmos.Line(at, corners[i], s_camera, width);
                gizmos.Line(corners[i], corners[(i + 1) % corners.Length], s_camera, width);
            }

            drawn = true;
        }

        return drawn;
    }

    private static bool Sphere(GizmoDrawList gizmos, Vector3 center, float radius, Vector4 color, float width)
    {
        gizmos.Circle(center, Vector3.UnitX, Vector3.UnitY, radius, color, width);
        gizmos.Circle(center, Vector3.UnitY, Vector3.UnitZ, radius, color, width);
        gizmos.Circle(center, Vector3.UnitZ, Vector3.UnitX, radius, color, width);
        return true;
    }
}
