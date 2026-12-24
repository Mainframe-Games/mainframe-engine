using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>A ray hit from <see cref="PhysicsDirectSpaceState3D.RayCast"/>.</summary>
/// <param name="Entity">The entity whose <see cref="Body3D"/> was hit.</param>
/// <param name="Position">Hit point (world space).</param>
/// <param name="Normal">Surface normal at the hit (zero when the ray starts inside the shape).</param>
/// <param name="Fraction">Where along <c>from → to</c> the hit is (0..1).</param>
public readonly record struct RayHit3D(Entity Entity, Vector3 Position, Vector3 Normal, float Fraction);

/// <summary>The first contact of a swept shape from <see cref="PhysicsDirectSpaceState3D.ShapeCast"/>.</summary>
/// <param name="Entity">The entity whose <see cref="Body3D"/> was hit.</param>
/// <param name="Position">Contact point on the hit body (world space).</param>
/// <param name="Normal">Surface normal of the hit body at the contact (zero when the shape starts overlapping).</param>
/// <param name="Fraction">Safe fraction of the motion (0..1) before contact.</param>
public readonly record struct ShapeCastHit3D(Entity Entity, Vector3 Position, Vector3 Normal, float Fraction);

/// <summary>
/// Immediate queries against a <see cref="World3D"/>'s physics (Godot's <c>PhysicsDirectSpaceState3D</c>): raycasts,
/// shape casts and overlap tests. Obtain it from <see cref="World3D.DirectSpaceState"/>. Queries see the bodies as of
/// the last physics step. A <see cref="Trigger3D"/> is never reported. Main thread only; queries do not allocate.
/// </summary>
public sealed class PhysicsDirectSpaceState3D
{
    private readonly World3D _world;

    internal PhysicsDirectSpaceState3D(World3D world)
    {
        _world = world;
    }

    /// <summary>
    /// Casts a ray from <paramref name="from"/> to <paramref name="to"/> against bodies whose layer is in
    /// <paramref name="collisionMask"/>, skipping the body of <paramref name="exclude"/>. Returns the closest hit. A convex shape
    /// containing <paramref name="from"/> is hit at fraction 0 with a zero normal, or skipped when
    /// <paramref name="hitFromInside"/> is false (Godot's default for <c>intersect_ray</c>).
    /// </summary>
    public bool RayCast(Vector3 from, Vector3 to, out RayHit3D hit, uint collisionMask = CollisionLayers.All, Entity exclude = default,
        bool hitFromInside = true)
    {
        hit = default;
        var direction = to - from;
        if (_world.PhysicsSpace is not { } space || direction.LengthSquared() < 1e-14f
            || !space.Backend.RayCast(from + space.FromWorld, direction, out hit, collisionMask, space.Entities.BodyOf(exclude), hitFromInside))
            return false;
        hit = hit with { Position = hit.Position - space.FromWorld };
        return true;
    }

    /// <summary>
    /// Sweeps <paramref name="shape"/> (convex; at scale 1) from <paramref name="from"/> along <paramref name="motion"/>
    /// and returns the first body it would touch, skipping that of <paramref name="exclude"/>.
    /// </summary>
    public bool ShapeCast(Shape3D shape, in Transform3D from, Vector3 motion, out ShapeCastHit3D hit, uint collisionMask = CollisionLayers.All,
        Entity exclude = default)
    {
        ArgumentNullException.ThrowIfNull(shape);
        hit = default;
        if (_world.PhysicsSpace is not { } space || motion.LengthSquared() < 1e-14f)
            return false;
        from.Decompose(out var position, out var rotation, out _);
        if (!space.Backend.ShapeCast(shape, position + space.FromWorld, rotation, motion, out hit, collisionMask, space.Entities.BodyOf(exclude)))
            return false;
        hit = hit with { Position = hit.Position - space.FromWorld };
        return true;
    }

    /// <summary>
    /// Adds the entities whose bodies overlap <paramref name="shape"/> (convex; at scale 1) placed at <paramref name="transform"/> to
    /// <paramref name="results"/> and returns how many were added.
    /// </summary>
    public int IntersectShape(Shape3D shape, in Transform3D transform, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(results);
        if (_world.PhysicsSpace is not { } space)
            return 0;
        transform.Decompose(out var position, out var rotation, out _);
        return space.Backend.IntersectShape(shape, position + space.FromWorld, rotation, results, collisionMask);
    }

    /// <summary>Adds the entities whose bodies contain <paramref name="point"/> to <paramref name="results"/>; returns how many were added.</summary>
    public int IntersectPoint(Vector3 point, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(results);
        return _world.PhysicsSpace is { } space ? space.Backend.IntersectPoint(point + space.FromWorld, results, collisionMask) : 0;
    }
}
