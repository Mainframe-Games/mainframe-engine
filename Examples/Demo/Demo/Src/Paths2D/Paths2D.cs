using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>A curve as a road: a wide line, and a thin one in its middle.</summary>
public sealed class Road : CanvasDrawing
{
    [Export] public Curve2D? Curve { get; set; }

    [Export] public float Width { get; set; } = 18f;

    [Export] public Vector4 Color { get; set; } = new(0.2f, 0.24f, 0.33f, 1);

    /// <summary>Of the thin line; transparent leaves it out.</summary>
    [Export] public Vector4 LineColor { get; set; } = new(0.55f, 0.62f, 0.78f, 0.6f);

    protected override void OnDraw()
    {
        if (Curve is not { } curve || curve.GetBakedPoints() is not { Length: >= 2 } points)
            return;
        DrawPolyline(points, Color, Width, antialiased: true);
        if (LineColor.W > 0)
            DrawPolyline(points, LineColor, 2f, antialiased: true);
    }
}

/// <summary>
/// Walks a route by the "carrot" recipe (docs/navigation/paths.md): each frame it steps toward the place that is <see cref="LookAhead"/> pixels past its own closest point
/// on the curve. So it joins the route from wherever it starts and never needs code of its own for the shape. The route is relative to its <see cref="Parent"/>.
/// </summary>
/// <param name="route">The route, a closed curve.</param>
[Component]
public struct Guard2D(ResourceHandle<Curve2D> route)
{
    public ResourceHandle<Curve2D> Route = route;

    /// <summary>In pixels per second.</summary>
    public float Speed = 120f;

    /// <summary>In pixels.</summary>
    public float LookAhead = 36f;

    public Guard2D()
        : this(default)
    {
    }

    /// <summary>Pixels walked along the route while on it.</summary>
    public float Travelled { readonly get; internal set; }

    /// <summary>The place it steps toward, relative to its <see cref="Parent"/>.</summary>
    public Vector2 Carrot { readonly get; internal set; }

    internal float? Offset;
}

/// <summary>Shows the place that a <see cref="Guard2D"/> steps toward.</summary>
[Component]
public struct CarrotOf : IEntityReferences
{
    public Entity Guard;

    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Guard);
}

/// <summary>The Paths 2D scene: the guard. The engine's <see cref="PathFollowers"/> move the cars and the lift, as fast as <see cref="Pace"/> says.</summary>
public static partial class Paths2D
{
    [System]
    private static void Walk(ref LocalTransform2D place, ref Guard2D guard, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        if (guard.Route.Value is not { } curve || curve.GetBakedLength() is not (> 0f and var length))
            return;
        var offset = curve.GetClosestOffset(place.Translation);
        if (Vector2.Distance(curve.SampleBaked(offset), place.Translation) < 4f) // it is on the route
        {
            guard.Travelled += MathF.Max(0f, Pace.Between(guard.Offset ?? offset, offset, length));
            guard.Offset = offset;
        }

        guard.Carrot = curve.SampleBaked((offset + guard.LookAhead) % length, cubic: true);
        var way = guard.Carrot - place.Translation;
        var distance = way.Length();
        if (distance <= 1e-3f)
            return;
        place.Translation += way * (MathF.Min(guard.Speed * Pace.Of(pages.Value, scene.Value) * (float)time.Value.Delta, distance) / distance);
        place.Rotation = MathF.Atan2(way.Y, way.X);
    }

    [System]
    [After(typeof(Paths2D), nameof(Walk))]
    private static void ShowCarrot(ref LocalTransform2D place, in CarrotOf carrot, Lookup<Guard2D> guards) => place.Translation = guards[carrot.Guard].Carrot;
}
