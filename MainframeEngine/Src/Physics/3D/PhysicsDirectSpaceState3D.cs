using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>A ray hit from <see cref="PhysicsDirectSpaceState3D.RayCast"/>.</summary>
/// <param name="Collider">The body hit; null for the body of an entity.</param>
/// <param name="Shape">The <see cref="CollisionShape3D"/> hit, when known.</param>
/// <param name="Position">Hit point (world space).</param>
/// <param name="Normal">Surface normal at the hit (zero when the ray starts inside the shape).</param>
/// <param name="Fraction">Where along <c>from → to</c> the hit is (0..1).</param>
public readonly record struct RayHit3D(CollisionObject3D? Collider, CollisionShape3D? Shape, Vector3 Position, Vector3 Normal, float Fraction)
{
    /// <summary>The entity whose <see cref="Body3D"/> was hit; null for the body of a node.</summary>
    public Entity Entity { get; init; }
}

/// <summary>The first contact of a swept shape from <see cref="PhysicsDirectSpaceState3D.ShapeCast"/>.</summary>
/// <param name="Collider">The body hit; null for the body of an entity.</param>
/// <param name="Shape">The <see cref="CollisionShape3D"/> hit, when known.</param>
/// <param name="Position">Contact point on the hit body (world space).</param>
/// <param name="Normal">Surface normal of the hit body at the contact (zero when the shape starts overlapping).</param>
/// <param name="Fraction">Safe fraction of the motion (0..1) before contact.</param>
public readonly record struct ShapeCastHit3D(CollisionObject3D? Collider, CollisionShape3D? Shape, Vector3 Position, Vector3 Normal, float Fraction)
{
    /// <summary>The entity whose <see cref="Body3D"/> was hit; null for the body of a node.</summary>
    public Entity Entity { get; init; }
}

/// <summary>
/// Immediate queries against a <see cref="World3D"/>'s physics (Godot's <c>PhysicsDirectSpaceState3D</c>): raycasts,
/// shape casts and overlap tests. Obtain it from <see cref="World3D.DirectSpaceState"/>. Queries see the bodies as of
/// the last physics step plus node moves made since (pushed before the query); kinematic and character moves apply at
/// the next step. The bodies of entities are as of the last step. Areas are never reported. Main thread only; queries do not allocate.
/// </summary>
public sealed class PhysicsDirectSpaceState3D
{
    private readonly World3D _world;

    internal PhysicsDirectSpaceState3D(World3D world)
    {
        _world = world;
    }

    private PhysicsSpace3D? Space => _world.PhysicsSpace;

    /// <summary>
    /// Casts a ray from <paramref name="from"/> to <paramref name="to"/> against bodies whose layer is in
    /// <paramref name="collisionMask"/>, skipping <paramref name="exclude"/>. Returns the closest hit. A convex shape
    /// containing <paramref name="from"/> is hit at fraction 0 with a zero normal, or skipped when
    /// <paramref name="hitFromInside"/> is false (Godot's default for <c>intersect_ray</c> and <see cref="PhysicsDirectSpaceState3D"/>).
    /// </summary>
    public bool RayCast(Vector3 from, Vector3 to, out RayHit3D hit, uint collisionMask = CollisionLayers.All, CollisionObject3D? exclude = null,
        bool hitFromInside = true) => RayCast(from, to, out hit, collisionMask, JoltBackend3D.IdOf(exclude?.Record), hitFromInside);

    /// <summary>As above, skipping the body of an entity.</summary>
    public bool RayCast(Vector3 from, Vector3 to, Entity exclude, out RayHit3D hit, uint collisionMask = CollisionLayers.All,
        bool hitFromInside = true) => RayCast(from, to, out hit, collisionMask, IdOf(exclude), hitFromInside);

    private bool RayCast(Vector3 from, Vector3 to, out RayHit3D hit, uint mask, uint exclude, bool hitFromInside)
    {
        hit = default;
        var direction = to - from;
        if (Space is not { } space || direction.LengthSquared() < 1e-14f)
            return false;
        space.FlushForQuery();
        return space.Backend.RayCast(from, direction, out hit, mask, exclude, hitFromInside);
    }

    private uint IdOf(Entity entity) => Space?.Entities?.BodyOf(entity) ?? MfJolt.NoBody;

    /// <summary>
    /// Sweeps <paramref name="shape"/> (convex; at scale 1) from <paramref name="from"/> along <paramref name="motion"/>
    /// and returns the first body it would touch.
    /// </summary>
    public bool ShapeCast(Shape3D shape, in Transform3D from, Vector3 motion, out ShapeCastHit3D hit,
        uint collisionMask = CollisionLayers.All, CollisionObject3D? exclude = null) =>
        ShapeCast(shape, from, motion, out hit, collisionMask, JoltBackend3D.IdOf(exclude?.Record));

    /// <summary>As above, skipping the body of an entity.</summary>
    public bool ShapeCast(Shape3D shape, in Transform3D from, Vector3 motion, Entity exclude, out ShapeCastHit3D hit,
        uint collisionMask = CollisionLayers.All) => ShapeCast(shape, from, motion, out hit, collisionMask, IdOf(exclude));

    private bool ShapeCast(Shape3D shape, in Transform3D from, Vector3 motion, out ShapeCastHit3D hit, uint mask, uint exclude)
    {
        ArgumentNullException.ThrowIfNull(shape);
        hit = default;
        if (Space is not { } space || motion.LengthSquared() < 1e-14f)
            return false;
        space.FlushForQuery();
        from.Decompose(out var position, out var rotation, out _);
        return space.Backend.ShapeCast(shape, position, rotation, motion, out hit, mask, exclude);
    }

    /// <summary>
    /// Adds the bodies overlapping <paramref name="shape"/> (convex; at scale 1) placed at <paramref name="transform"/> to
    /// <paramref name="results"/> (each once) and returns how many were added.
    /// </summary>
    public int IntersectShape(Shape3D shape, in Transform3D transform, List<CollisionObject3D> results,
        uint collisionMask = CollisionLayers.All, CollisionObject3D? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(results);
        if (Space is not { } space)
            return 0;
        space.FlushForQuery();
        transform.Decompose(out var position, out var rotation, out _);
        return space.Backend.IntersectShape(shape, position, rotation, results, collisionMask, exclude?.Record);
    }

    /// <summary>
    /// Adds the entities whose bodies overlap <paramref name="shape"/> to <paramref name="results"/>, as above for nodes: call both when
    /// there are bodies of both.
    /// </summary>
    public int IntersectShape(Shape3D shape, in Transform3D transform, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(results);
        if (Space is not { } space)
            return 0;
        space.FlushForQuery();
        transform.Decompose(out var position, out var rotation, out _);
        return space.Backend.IntersectShape(shape, position, rotation, results, collisionMask);
    }

    /// <summary>Adds the bodies containing <paramref name="point"/> to <paramref name="results"/>; returns how many were added.</summary>
    public int IntersectPoint(Vector3 point, List<CollisionObject3D> results, uint collisionMask = CollisionLayers.All, CollisionObject3D? exclude = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (Space is not { } space)
            return 0;
        space.FlushForQuery();
        return space.Backend.IntersectPoint(point, results, collisionMask, exclude?.Record);
    }

    /// <summary>Adds the entities whose bodies contain <paramref name="point"/> to <paramref name="results"/>; returns how many were added.</summary>
    public int IntersectPoint(Vector3 point, List<Entity> results, uint collisionMask = CollisionLayers.All)
    {
        ArgumentNullException.ThrowIfNull(results);
        if (Space is not { } space)
            return 0;
        space.FlushForQuery();
        return space.Backend.IntersectPoint(point, results, collisionMask);
    }
}
