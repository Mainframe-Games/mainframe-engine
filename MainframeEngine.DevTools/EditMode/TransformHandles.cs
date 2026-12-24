using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>What the handles do.</summary>
internal enum HandleMode
{
    Move,
    Turn,
    Scale,
}

/// <summary>A handle to take hold of.</summary>
internal enum Handle
{
    None,

    /// <summary>Along the X axis, or around it.</summary>
    X,
    Y,
    Z,

    /// <summary>The square across the X axis, which moves along the other two.</summary>
    AcrossX,
    AcrossY,
    AcrossZ,

    /// <summary>The middle: moves across the view, or scales all axes alike.</summary>
    Middle,
}

/// <summary>
/// The arrows, circles and boxes on the selected entity that move, turn and scale it. A drag is worked out from where it began, so it can go back, and what the game does to
/// the entity meanwhile does not add up with it.
/// </summary>
internal sealed class TransformHandles
{
    // In window points.
    private const float Length = 84f;
    private const float Reach = 7f;
    private const float MiddleSize = 8f;

    // As parts of the length.
    private const float Begins = 0.18f;
    private const float SquareFrom = 0.28f;
    private const float SquareTo = 0.48f;

    private const float MoveSnap = 0.25f; // metres
    private const float TurnSnap = MathF.PI / 12f;
    private const float ScaleSnap = 0.1f;
    private const float SmallestFactor = 0.01f;
    private const int CirclePoints = 64;

    private static readonly Vector4 s_hoverColor = new(1f, 0.85f, 0.2f, 1f);
    private static readonly Vector4 s_middleColor = new(0.9f, 0.9f, 0.9f, 1f);
    private static readonly Vector4[] s_colors = [new(0.93f, 0.27f, 0.27f, 1f), new(0.4f, 0.8f, 0.27f, 1f), new(0.27f, 0.53f, 0.98f, 1f)];

    // Of the drag.
    private World? _world;
    private Entity _entity;
    private LocalTransform _before;
    private Basis _parent;
    private Vector3 _origin;
    private Basis _axes;
    private Vector2 _from;
    private float _factor = 1f; // of a scale
    private Vector2 _tangent; // where a point of the circle goes in the window, for a radian

    public HandleMode Mode { get; set; }

    /// <summary>Along the entity's own axes, not the world's. A scale always is.</summary>
    public bool IsOwn { get; set; }

    /// <summary>The handle under the mouse, or the one that is held.</summary>
    public Handle Active { get; private set; }

    public bool IsDragging => _world is not null;

    /// <summary>Finds the handle under the mouse.</summary>
    public void Hover(in HandleView view, World world, Entity entity, in Matrix4x4 place, Vector2 mouse)
    {
        if (!IsDragging)
            Active = CanChange(world, entity) ? Hit(view, place.Translation, AxesOf(place), mouse) : Handle.None;
    }

    public void Forget()
    {
        if (!IsDragging)
            Active = Handle.None;
    }

    public static bool CanChange(World world, Entity entity) => !entity.IsNull && world.IsAlive(entity) && world.Has<LocalTransform>(entity);

    /// <summary>Takes hold of the <see cref="Active"/> handle; false when there is none.</summary>
    public bool Begin(in HandleView view, World world, Entity entity, in Matrix4x4 place, Vector2 mouse)
    {
        Hover(view, world, entity, place, mouse);
        if (Active == Handle.None)
            return false;
        (_world, _entity, _from, _factor) = (world, entity, mouse, 1f);
        _before = world.Read<LocalTransform>(entity);
        _parent = world.TryGet<Parent>(entity, out var parent) && EntityPlace.TryNext(world, parent.Value, out var above, out _) ? above.ToTransform3D().Basis : Basis.Identity;
        (_origin, _axes) = (place.Translation, AxesOf(place));
        if (Mode == HandleMode.Turn)
            _tangent = TangentAt(view, mouse);
        return true;
    }

    /// <summary>Puts the entity where the mouse has it.</summary>
    /// <param name="view">The view.</param>
    /// <param name="mouse">Where the mouse is, in window points.</param>
    /// <param name="snaps">In steps of 0.25 m, 15 degrees or a tenth of the size.</param>
    public void Drag(in HandleView view, Vector2 mouse, bool snaps)
    {
        if (_world is not { } world || !CanChange(world, _entity) || mouse == _from)
            return;
        var now = _before;
        var changes = Mode switch
        {
            HandleMode.Move => TryMove(view, mouse, snaps, ref now.Translation),
            HandleMode.Turn => TryTurn(mouse, snaps, ref now.Rotation),
            _ => TryScale(view, mouse, snaps, ref now.Scale),
        };
        if (!changes)
            return;

        // Only what the mode is about: the rest is the game's.
        ref var local = ref world.Get<LocalTransform>(_entity);
        if (Mode == HandleMode.Move)
            local.Translation = now.Translation;
        else if (Mode == HandleMode.Turn)
            local.Rotation = now.Rotation;
        else
            local.Scale = now.Scale;
        if (world.Has<BodyVelocity3D>(_entity)) // a body that falls does not gather speed in the hand
        {
            ref var velocity = ref world.Get<BodyVelocity3D>(_entity);
            (velocity.Linear, velocity.Angular) = (Vector3.Zero, Vector3.Zero);
        }
    }

    /// <summary>Lets go. Says what was changed and how it was before, or null when nothing was.</summary>
    public (string Field, object Before)? End()
    {
        var world = _world;
        _world = null;
        if (world is null || !CanChange(world, _entity))
            return null;
        ref readonly var local = ref world.Read<LocalTransform>(_entity);
        return Mode switch
        {
            HandleMode.Move when local.Translation != _before.Translation => (nameof(LocalTransform.Translation), _before.Translation),
            HandleMode.Turn when local.Rotation != _before.Rotation => (nameof(LocalTransform.Rotation), _before.Rotation),
            HandleMode.Scale when local.Scale != _before.Scale => (nameof(LocalTransform.Scale), _before.Scale),
            _ => null,
        };
    }

    // ── Where the handles are ──────────────────────────────────────────────────

    private Basis AxesOf(in Matrix4x4 place)
    {
        if (!IsOwn && Mode != HandleMode.Scale)
            return Basis.Identity;
        var x = Unit(new Vector3(place.M11, place.M12, place.M13), Vector3.UnitX);
        var y = Unit(new Vector3(place.M21, place.M22, place.M23), Vector3.UnitY);
        return new Basis(x, y, Unit(new Vector3(place.M31, place.M32, place.M33), Vector3.UnitZ));
    }

    private static Vector3 Unit(Vector3 axis, Vector3 otherwise) => axis.LengthSquared() > 1e-12f ? Vector3.Normalize(axis) : otherwise;

    private static Vector3 AxisOf(in Basis axes, int index) => index switch { 0 => axes.X, 1 => axes.Y, _ => axes.Z };

    // An arrow towards the viewer is a dot, and a square seen from its edge a line: neither can be dragged.
    private static bool IsAxisSeen(in HandleView view, Vector3 origin, Vector3 axis) => MathF.Abs(Vector3.Dot(axis, Vector3.Normalize(origin - view.Position))) < 0.985f;

    private static bool IsSquareSeen(in HandleView view, Vector3 origin, Vector3 normal) => MathF.Abs(Vector3.Dot(normal, Vector3.Normalize(origin - view.Position))) > 0.12f;

    internal Handle Hit(in HandleView view, Vector3 origin, in Basis axes, Vector2 mouse)
    {
        if (!view.TryProject(origin, out var middle))
            return Handle.None;
        var length = Length * view.MetresPerPoint(origin);
        var (best, nearest) = (Handle.None, Reach);
        if (Mode == HandleMode.Turn)
        {
            for (var axis = 0; axis < 3; axis++)
            {
                if (NearestOnCircle(view, origin, axes, axis, length, mouse, out _) is var distance && distance < nearest)
                    (best, nearest) = (Handle.X + axis, distance);
            }

            return best;
        }

        if (Vector2.Distance(mouse, middle) <= MiddleSize + 2f)
            return Handle.Middle;
        for (var axis = 0; axis < 3 && Mode == HandleMode.Move; axis++)
        {
            if (IsSquareSeen(view, origin, AxisOf(axes, axis)) && TryAcross(view, mouse, origin, AxisOf(axes, axis), out var at)
                && IsInSquare(Vector3.Dot(at - origin, AxisOf(axes, (axis + 1) % 3)) / length) && IsInSquare(Vector3.Dot(at - origin, AxisOf(axes, (axis + 2) % 3)) / length))
                return Handle.AcrossX + axis;
        }

        for (var axis = 0; axis < 3; axis++)
        {
            var way = AxisOf(axes, axis);
            if (IsAxisSeen(view, origin, way) && view.TryProject(origin + (way * length * Begins), out var a) && view.TryProject(origin + (way * length * 1.1f), out var b)
                && DistanceToLine(mouse, a, b) is var distance && distance < nearest)
                (best, nearest) = (Handle.X + axis, distance);
        }

        return best;
    }

    private static bool IsInSquare(float part) => part is > SquareFrom - 0.02f and < SquareTo + 0.02f;

    private static float DistanceToLine(Vector2 point, Vector2 a, Vector2 b)
    {
        var way = b - a;
        var along = way.LengthSquared() > 0f ? Math.Clamp(Vector2.Dot(point - a, way) / way.LengthSquared(), 0f, 1f) : 0f;
        return Vector2.Distance(point, a + (way * along));
    }

    private static Vector3 OnCircle(in Basis axes, int axis, float angle) => (AxisOf(axes, (axis + 1) % 3) * MathF.Cos(angle)) + (AxisOf(axes, (axis + 2) % 3) * MathF.Sin(angle));

    // The half behind the entity is neither drawn nor taken hold of.
    private static bool IsInFront(in HandleView view, Vector3 origin, Vector3 way) => Vector3.Dot(way, Vector3.Normalize(view.Position - origin)) > -0.05f;

    private static float NearestOnCircle(in HandleView view, Vector3 origin, in Basis axes, int axis, float radius, Vector2 mouse, out float angle)
    {
        (var nearest, angle) = (float.PositiveInfinity, 0f);
        for (var i = 0; i < CirclePoints; i++)
        {
            var (from, to) = (i * MathF.Tau / CirclePoints, (i + 1) * MathF.Tau / CirclePoints);
            var (a, b) = (OnCircle(axes, axis, from), OnCircle(axes, axis, to));
            if (!IsInFront(view, origin, a) || !IsInFront(view, origin, b) || !view.TryProject(origin + (a * radius), out var start) || !view.TryProject(origin + (b * radius), out var end))
                continue;
            var distance = DistanceToLine(mouse, start, end);
            if (distance < nearest)
                (nearest, angle) = (distance, (from + to) * 0.5f);
        }

        return nearest;
    }

    // ── Dragging ───────────────────────────────────────────────────────────────

    private bool TryMove(in HandleView view, Vector2 mouse, bool snaps, ref Vector3 translation)
    {
        var moved = Vector3.Zero;
        if (Active is Handle.X or Handle.Y or Handle.Z)
        {
            var axis = AxisOf(_axes, Active - Handle.X);
            if (!TryAlong(view, mouse, axis, out var to) || !TryAlong(view, _from, axis, out var from))
                return false;
            moved = axis * Snap(to - from, MoveSnap, snaps);
        }
        else
        {
            var normal = Active == Handle.Middle ? view.Forward : AxisOf(_axes, Active - Handle.AcrossX);
            if (!TryAcross(view, mouse, _origin, normal, out var to) || !TryAcross(view, _from, _origin, normal, out var from))
                return false;
            for (var i = 0; i < 3; i++)
                moved += AxisOf(_axes, i) * Snap(Vector3.Dot(to - from, AxisOf(_axes, i)), MoveSnap, snaps);
        }

        var local = _parent == Basis.Identity ? moved : _parent.Inverse() * moved;
        if (!float.IsFinite(local.LengthSquared())) // under something that is scaled to nothing
            return false;
        translation += local;
        return true;
    }

    private bool TryTurn(Vector2 mouse, bool snaps, ref Quaternion rotation)
    {
        var angle = Snap(Vector2.Dot(mouse - _from, _tangent) / _tangent.LengthSquared(), TurnSnap, snaps);
        var axis = Vector3.Transform(AxisOf(_axes, Active - Handle.X), Quaternion.Conjugate(_parent == Basis.Identity ? Quaternion.Identity : _parent.GetRotation()));
        rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle) * rotation);
        return float.IsFinite(rotation.X);
    }

    private bool TryScale(in HandleView view, Vector2 mouse, bool snaps, ref Vector3 scale)
    {
        if (Active == Handle.Middle) // to the right or up is larger
        {
            _factor = Factor((mouse.X - _from.X - (mouse.Y - _from.Y)) / Length, snaps);
            scale *= _factor;
            return true;
        }

        var index = Active - Handle.X;
        var axis = AxisOf(_axes, index);
        if (!TryAlong(view, mouse, axis, out var to) || !TryAlong(view, _from, axis, out var from))
            return false;
        _factor = Factor((to - from) / (Length * view.MetresPerPoint(_origin)), snaps);
        scale[index] *= _factor;
        return true;
    }

    /// <summary>How far out the box of an axis is, as a part of the handles' length: while it is dragged it stays with the mouse, and that in the middle takes all three along.</summary>
    internal float Reaches(int axis) => IsDragging && Mode == HandleMode.Scale && (Active == Handle.Middle || Active == Handle.X + axis) ? _factor : 1f;

    private static float Factor(float more, bool snaps) => MathF.Max(1f + Snap(more, ScaleSnap, snaps), snaps ? ScaleSnap : SmallestFactor);

    private static float Snap(float value, float step, bool snaps) => snaps ? MathF.Round(value / step) * step : value;

    // How far along the axis, from the entity, the mouse is: where the axis passes nearest to what is under it.
    private bool TryAlong(in HandleView view, Vector2 mouse, Vector3 axis, out float along)
    {
        var ray = view.Ray(mouse);
        var from = _origin - view.Position;
        var slant = Vector3.Dot(axis, ray);
        var across = 1f - (slant * slant);
        along = ((slant * Vector3.Dot(ray, from)) - Vector3.Dot(axis, from)) / across;
        return across > 1e-5f && Vector3.Dot(ray, from) + (slant * along) > 0f; // not beyond the horizon
    }

    private static bool TryAcross(in HandleView view, Vector2 mouse, Vector3 origin, Vector3 normal, out Vector3 at)
    {
        var ray = view.Ray(mouse);
        var slant = Vector3.Dot(normal, ray);
        var distance = Vector3.Dot(normal, origin - view.Position) / slant;
        at = view.Position + (ray * distance);
        return MathF.Abs(slant) > 1e-4f && distance > 0f;
    }

    private Vector2 TangentAt(in HandleView view, Vector2 mouse)
    {
        var (axis, radius) = (Active - Handle.X, Length * view.MetresPerPoint(_origin));
        NearestOnCircle(view, _origin, _axes, axis, radius, mouse, out var angle);
        const float Step = 0.02f;
        view.TryProject(_origin + (OnCircle(_axes, axis, angle - Step) * radius), out var a);
        view.TryProject(_origin + (OnCircle(_axes, axis, angle + Step) * radius), out var b);
        var tangent = (b - a) / (2f * Step);
        var length = tangent.Length();
        return length < 0.01f ? new Vector2(Length, 0f) : tangent * (MathF.Max(length, Length * 0.4f) / length); // where it goes away from the viewer, a point would be a whole turn
    }

    // ── Drawing ────────────────────────────────────────────────────────────────

    public void Draw(GizmoDrawList gizmos, in HandleView view, in Matrix4x4 place, float pixelsPerPoint)
    {
        var origin = place.Translation;
        if (!view.TryProject(origin, out _))
            return;
        var axes = AxesOf(place);
        var point = view.MetresPerPoint(origin);
        var length = Length * point;
        var width = 2.5f * pixelsPerPoint;
        if (Mode == HandleMode.Turn)
        {
            for (var axis = 0; axis < 3; axis++)
                DrawCircle(gizmos, view, origin, axes, axis, length, ColorOf(Handle.X + axis), width);
            return;
        }

        for (var axis = 0; axis < 3 && Mode == HandleMode.Move; axis++)
        {
            if (!IsSquareSeen(view, origin, AxisOf(axes, axis)))
                continue;
            var (u, v) = (AxisOf(axes, (axis + 1) % 3) * length, AxisOf(axes, (axis + 2) % 3) * length);
            var corner = origin + ((u + v) * SquareFrom);
            var (right, far, up) = (corner + (u * (SquareTo - SquareFrom)), origin + ((u + v) * SquareTo), corner + (v * (SquareTo - SquareFrom)));
            var color = ColorOf(Handle.AcrossX + axis) with { W = 0.6f };
            gizmos.Triangle(corner, right, far, color);
            gizmos.Triangle(corner, far, up, color);
        }

        // From the farthest to the nearest, as nothing hides them from each other.
        Span<int> order = [0, 1, 2];
        for (var i = 1; i < order.Length; i++)
        {
            for (var j = i; j > 0 && Vector3.Dot(AxisOf(axes, order[j]), view.Forward) > Vector3.Dot(AxisOf(axes, order[j - 1]), view.Forward); j--)
                (order[j], order[j - 1]) = (order[j - 1], order[j]);
        }

        foreach (var axis in order)
        {
            var way = AxisOf(axes, axis);
            if (!IsAxisSeen(view, origin, way))
                continue;
            var color = ColorOf(Handle.X + axis);
            var reach = Reaches(axis);
            if (reach * 0.9f > Begins)
                gizmos.Line(origin + (way * length * Begins), origin + (way * length * reach * 0.9f), color, width);
            if (Mode == HandleMode.Move)
                gizmos.Cone(origin + (way * length * 1.1f), way, length * 0.22f, length * 0.07f, color);
            else
                DrawBox(gizmos, origin + (way * length * reach), axes, 5f * point, color);
        }

        if (Mode == HandleMode.Move)
            gizmos.Circle(origin, view.Right, view.Up, MiddleSize * point, ColorOf(Handle.Middle), width * 0.8f, 24);
        else
            DrawBox(gizmos, origin, axes, 6f * point, ColorOf(Handle.Middle));
    }

    private static void DrawBox(GizmoDrawList gizmos, Vector3 center, in Basis axes, float half, Vector4 color) => gizmos.Box(center, axes.X * half, axes.Y * half, axes.Z * half, color);

    private static void DrawCircle(GizmoDrawList gizmos, in HandleView view, Vector3 origin, in Basis axes, int axis, float radius, Vector4 color, float width)
    {
        var last = OnCircle(axes, axis, 0f);
        for (var i = 1; i <= CirclePoints; i++)
        {
            var next = OnCircle(axes, axis, i * MathF.Tau / CirclePoints);
            if (IsInFront(view, origin, last) && IsInFront(view, origin, next))
                gizmos.Line(origin + (last * radius), origin + (next * radius), color, width);
            last = next;
        }
    }

    private Vector4 ColorOf(Handle handle) => handle == Active ? s_hoverColor : handle switch
    {
        Handle.Middle => s_middleColor,
        >= Handle.AcrossX => s_colors[handle - Handle.AcrossX],
        _ => s_colors[handle - Handle.X],
    };
}
