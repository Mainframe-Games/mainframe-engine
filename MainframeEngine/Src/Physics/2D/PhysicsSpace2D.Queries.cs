using System.Numerics;
using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2Manifolds;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;
using static Box2D.NET.B2Worlds;

namespace MainframeEngine;

/// <summary>One query of a Box2D world, and what its callbacks found. Every thread has its own, so that characters can ask at the same time.</summary>
internal sealed class SpaceQuery2D
{
    // One delegate each, no allocation per call.
    private static readonly b2CastResultFcn HitCallback = OnHit;
    private static readonly b2OverlapResultFcn OverlapCallback = OnOverlap;

    [ThreadStatic]
    private static SpaceQuery2D? t_own;

    private readonly List<B2ShapeId> _found = [];
    private B2BodyId _exclude;
    private bool _areas;

    /// <summary>The one of this thread. What it found is good until the next query.</summary>
    public static SpaceQuery2D Own => t_own ??= new SpaceQuery2D();

    /// <summary>The closest shape a cast hit, and where (metres).</summary>
    public B2ShapeId Shape { get; private set; }
    public Vector2 Point { get; private set; }
    public Vector2 Normal { get; private set; }
    public float Fraction { get; private set; }

    public bool CastRay(B2WorldId world, Vector2 from, Vector2 motion, uint mask, B2BodyId exclude)
    {
        Begin(exclude);
        b2World_CastRay(world, PhysicsSpace2D.ToB2(from), PhysicsSpace2D.ToB2(motion), Filter(mask), HitCallback, this);
        return Fraction <= 1f;
    }

    public bool Cast(B2WorldId world, B2ShapeProxy proxy, Vector2 motion, uint mask, B2BodyId exclude)
    {
        Begin(exclude);
        b2World_CastShape(world, ref proxy, PhysicsSpace2D.ToB2(motion), Filter(mask), HitCallback, this);
        return Fraction <= 1f;
    }

    /// <summary>The shapes that overlap <paramref name="proxy"/>: of bodies, or of areas.</summary>
    public List<B2ShapeId> Overlap(B2WorldId world, B2ShapeProxy proxy, uint mask, B2BodyId exclude, bool areas = false)
    {
        Begin(exclude);
        _areas = areas;
        b2World_OverlapShape(world, ref proxy, Filter(mask), OverlapCallback, this);
        _areas = false;
        return _found;
    }

    public List<B2ShapeId> Overlap(B2WorldId world, B2AABB box, uint mask, B2BodyId exclude)
    {
        Begin(exclude);
        b2World_OverlapAABB(world, box, Filter(mask), OverlapCallback, this);
        return _found;
    }

    private void Begin(B2BodyId exclude)
    {
        _exclude = exclude;
        _found.Clear();
        Fraction = float.MaxValue;
    }

    private static B2QueryFilter Filter(uint mask) => new(ulong.MaxValue, mask);

    private static float OnHit(B2ShapeId shape, B2Vec2 point, B2Vec2 normal, float fraction, object context)
    {
        var query = (SpaceQuery2D)context;
        if (b2Shape_IsSensor(shape) || b2Shape_GetBody(shape) == query._exclude)
            return -1f; // ignore and continue
        if (fraction < query.Fraction)
        {
            query.Fraction = fraction;
            query.Shape = shape;
            query.Point = PhysicsSpace2D.ToNumerics(point);
            query.Normal = PhysicsSpace2D.ToNumerics(normal);
        }

        return fraction; // clip to the closest so far
    }

    private static bool OnOverlap(B2ShapeId shape, object context)
    {
        var query = (SpaceQuery2D)context;
        if (b2Shape_IsSensor(shape) == query._areas && b2Shape_GetBody(shape) != query._exclude)
            query._found.Add(shape);
        return true;
    }
}

/// <content>Queries: pixels in, pixels out.</content>
public sealed partial class PhysicsSpace2D
{
    // ------------------------------------------------------------------------------------------------------------
    // Of the game
    // ------------------------------------------------------------------------------------------------------------

    internal bool RayCast(Vector2 from, Vector2 to, out RayHit2D hit, uint mask, B2BodyId exclude)
    {
        hit = default;
        var motion = (to - from) / PixelsPerMeter;
        if (motion.LengthSquared() < 1e-14f)
            return false;
        FlushForQuery();
        var query = SpaceQuery2D.Own;
        if (!query.CastRay(_world, from / PixelsPerMeter, motion, mask, exclude))
            return false;
        var body = b2Shape_GetBody(query.Shape);
        hit = new RayHit2D(NodeOf(body), OwnerOf(query.Shape), query.Point * PixelsPerMeter, query.Normal, query.Fraction) { Entity = EntityOf(body) };
        return true;
    }

    internal bool ShapeCast(in B2ShapeProxy proxy, Vector2 motion, out ShapeCastHit2D hit, uint mask, B2BodyId exclude)
    {
        hit = default;
        if (motion.LengthSquared() < 1e-10f)
            return false;
        FlushForQuery();
        var query = SpaceQuery2D.Own;
        if (!query.Cast(_world, proxy, motion / PixelsPerMeter, mask, exclude))
            return false;
        var body = b2Shape_GetBody(query.Shape);
        hit = new ShapeCastHit2D(NodeOf(body), OwnerOf(query.Shape), query.Point * PixelsPerMeter, query.Normal, query.Fraction) { Entity = EntityOf(body) };
        return true;
    }

    internal int IntersectShape(in B2ShapeProxy proxy, List<Node2D> results, uint mask, B2BodyId exclude)
    {
        FlushForQuery();
        var added = 0;
        foreach (var shape in SpaceQuery2D.Own.Overlap(_world, proxy, mask, exclude))
            added += AddNode(shape, results);
        return added;
    }

    internal int IntersectShape(in B2ShapeProxy proxy, List<Entity> results, uint mask)
    {
        FlushForQuery();
        var added = 0;
        foreach (var shape in SpaceQuery2D.Own.Overlap(_world, proxy, mask, exclude: default))
            added += AddEntity(shape, results);
        return added;
    }

    internal int IntersectPoint(Vector2 point, List<Node2D> results, uint mask, B2BodyId exclude)
    {
        FlushForQuery();
        var p = ToB2(point / PixelsPerMeter);
        var box = BoxAround(p);
        var added = 0;
        foreach (var shape in SpaceQuery2D.Own.Overlap(_world, box, mask, exclude))
            if (b2Shape_TestPoint(shape, p))
                added += AddNode(shape, results);
        return added;
    }

    internal int IntersectPoint(Vector2 point, List<Entity> results, uint mask)
    {
        FlushForQuery();
        var p = ToB2(point / PixelsPerMeter);
        var added = 0;
        foreach (var shape in SpaceQuery2D.Own.Overlap(_world, BoxAround(p), mask, exclude: default))
            if (b2Shape_TestPoint(shape, p))
                added += AddEntity(shape, results);
        return added;
    }

    private static B2AABB BoxAround(B2Vec2 p) => new(new B2Vec2(p.X - 1e-4f, p.Y - 1e-4f), new B2Vec2(p.X + 1e-4f, p.Y + 1e-4f));

    private int AddEntity(B2ShapeId shape, List<Entity> results)
    {
        var entity = EntityOf(b2Shape_GetBody(shape));
        if (entity.IsNull || results.Contains(entity))
            return 0;
        results.Add(entity);
        return 1;
    }

    private static int AddNode(B2ShapeId shape, List<Node2D> results)
    {
        if (NodeOf(b2Shape_GetBody(shape)) is not { } node || results.Contains(node))
            return 0;
        results.Add(node);
        return 1;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Bodies by id: a node's body has its record as user data, an entity's its slot
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The collision object or tile layer that a body belongs to; null for an entity's.</summary>
    internal static Node2D? NodeOf(B2BodyId body) => b2Body_GetUserData(body).GetRef<BodyRecord2D>()?.Owner;

    internal Entity EntityOf(B2BodyId body) => EntityBodies2D.TryGetSlot(b2Body_GetUserData(body), out var slot) ? Entities!.EntityOf(slot) : Entity.Null;

    private CollisionShape2D? OwnerOf(B2ShapeId shape) => _shapes.TryGetValue(Key(shape), out var known) ? known.Owner : null;

    // ------------------------------------------------------------------------------------------------------------
    // Of characters: they only read, so many can run at the same time
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>False for <c>default</c> and for a body that is gone.</summary>
    internal static bool Exists(B2BodyId body) => body.index1 != 0 && b2Body_IsValid(body);

    /// <summary>Whether a body takes along what stands on it.</summary>
    internal bool Carries(B2BodyId body, uint layers)
    {
        var data = b2Body_GetUserData(body);
        return data.GetRef<BodyRecord2D>() is { } record
            ? record.Kind is PhysicsBodyKind.Kinematic or PhysicsBodyKind.Dynamic && (record.Layer & layers) != 0
            : EntityBodies2D.TryGetSlot(data, out var slot) && Entities!.Carries(slot, layers);
    }

    /// <summary>How far a body moves a point of its own in the coming step of <paramref name="delta"/> seconds.</summary>
    /// <param name="body">The body.</param>
    /// <param name="point">In the world.</param>
    /// <param name="delta">In seconds.</param>
    /// <param name="inStep">The velocities in the simulation are those of the coming step, and nodes may not be asked.</param>
    internal Vector2 Displacement(B2BodyId body, Vector2 point, float delta, bool inStep)
    {
        if (!inStep && b2Body_GetUserData(body).GetRef<BodyRecord2D>() is { } record)
            return record.PlatformDisplacement(point, delta);
        var offset = point - ToNumerics(b2Body_GetWorldCenterOfMass(body)) * PixelsPerMeter;
        var (sin, cos) = MathF.SinCos(b2Body_GetAngularVelocity(body) * delta);
        return Rotate(offset, sin, cos) - offset + ToNumerics(b2Body_GetLinearVelocity(body)) * PixelsPerMeter * delta;
    }

    /// <summary>
    /// The first body that <paramref name="shape"/> touches on its way. One it touches already is hit at fraction 0, with its surface normal
    /// where one can be found.
    /// </summary>
    internal bool Cast(in MovingShape2D shape, Vector2 position, float rotation, Vector2 motion, out BodyCastHit2D hit)
    {
        hit = default;
        if (motion.LengthSquared() < 1e-10f)
            return false;
        var origin = ToB2(position / PixelsPerMeter);
        var rot = b2MakeRot(rotation);
        var best = float.MaxValue;
        var query = SpaceQuery2D.Own;
        foreach (ref readonly var geometry in shape.Shapes)
        {
            if (!query.Cast(_world, geometry.MakeProxy(origin, rot), motion / PixelsPerMeter, shape.Mask, shape.Body) || query.Fraction >= best)
                continue;
            best = query.Fraction;
            hit.Fraction = best;
            hit.Point = query.Point * PixelsPerMeter;
            hit.Body = b2Shape_GetBody(query.Shape);
            var normal = query.Normal;
            if (normal.LengthSquared() < 1e-12f && Penetration(geometry, origin, rot, query.Shape, out var n, out _, out var point))
            {
                normal = n;
                hit.Point = point * PixelsPerMeter;
            }

            hit.Normal = normal.LengthSquared() < 1e-12f ? Vector2.Zero : Vector2.Normalize(normal);
        }

        return best <= 1f;
    }

    /// <summary>
    /// Pushes <paramref name="position"/> out of everything that <paramref name="shape"/> penetrates or is closer to than
    /// <paramref name="margin"/>. Everything within twice the margin counts as a contact (that is how a resting character stays "on the
    /// floor"). Returns how many there were, up to the length of <paramref name="contacts"/>.
    /// </summary>
    internal int Recover(in MovingShape2D shape, ref Vector2 position, float rotation, float margin, Span<CharacterContact2D> contacts, out bool pushed)
    {
        pushed = false;
        var rot = b2MakeRot(rotation);
        var found = 0;
        var contactDistance = margin * 2 / PixelsPerMeter;
        foreach (ref readonly var geometry in shape.Shapes)
        {
            var proxy = geometry.MakeProxy(ToB2(position / PixelsPerMeter), rot);
            proxy.radius += contactDistance; // candidates within the contact distance
            foreach (var other in SpaceQuery2D.Own.Overlap(_world, proxy, shape.Mask, shape.Body))
            {
                if (!Penetration(geometry, ToB2(position / PixelsPerMeter), rot, other, out var normal, out var separation, out var point))
                    continue;
                var separationPx = separation * PixelsPerMeter;
                if (separationPx >= margin * 2)
                    continue;
                var push = MathF.Max(0f, margin - separationPx);
                position += normal * push;
                pushed |= push > 0;
                if (found < contacts.Length)
                    contacts[found++] = new CharacterContact2D { Normal = normal, Point = point * PixelsPerMeter, Body = b2Shape_GetBody(other) };
            }
        }

        return found;
    }

    /// <summary>
    /// Separation (metres; negative when penetrating) and the normal pushing our geometry away from shape
    /// <paramref name="otherId"/>, from Box2D's manifold functions (which also report nearby, speculative contacts).
    /// </summary>
    private static bool Penetration(in ShapeGeometry2D own, B2Vec2 position, B2Rot rotation, B2ShapeId otherId,
        out Vector2 normal, out float separation, out Vector2 point)
    {
        normal = default;
        separation = 0;
        point = default;
        var xfB = new B2Transform(position, rotation);
        var xfA = b2Body_GetTransform(b2Shape_GetBody(otherId));
        var ownGeometry = own;
        B2Manifold m;
        var flip = false; // the functions put the other shape first (A); flipped calls put ours first
        switch (b2Shape_GetType(otherId), own.Type)
        {
            case (B2ShapeType.b2_circleShape, B2ShapeType.b2_circleShape):
                m = b2CollideCircles(b2Shape_GetCircle(otherId), xfA, own.Circle, xfB);
                break;
            case (B2ShapeType.b2_circleShape, B2ShapeType.b2_capsuleShape):
                m = b2CollideCapsuleAndCircle(own.Capsule, xfB, b2Shape_GetCircle(otherId), xfA);
                flip = true;
                break;
            case (B2ShapeType.b2_circleShape, B2ShapeType.b2_polygonShape):
                m = b2CollidePolygonAndCircle(ref ownGeometry.Polygon, xfB, b2Shape_GetCircle(otherId), xfA);
                flip = true;
                break;
            case (B2ShapeType.b2_capsuleShape, B2ShapeType.b2_circleShape):
                m = b2CollideCapsuleAndCircle(b2Shape_GetCapsule(otherId), xfA, own.Circle, xfB);
                break;
            case (B2ShapeType.b2_capsuleShape, B2ShapeType.b2_capsuleShape):
                m = b2CollideCapsules(b2Shape_GetCapsule(otherId), xfA, own.Capsule, xfB);
                break;
            case (B2ShapeType.b2_capsuleShape, B2ShapeType.b2_polygonShape):
                m = b2CollidePolygonAndCapsule(ref ownGeometry.Polygon, xfB, b2Shape_GetCapsule(otherId), xfA);
                flip = true;
                break;
            case (B2ShapeType.b2_polygonShape, B2ShapeType.b2_circleShape):
                {
                    var polygon = b2Shape_GetPolygon(otherId);
                    m = b2CollidePolygonAndCircle(ref polygon, xfA, own.Circle, xfB);
                    break;
                }
            case (B2ShapeType.b2_polygonShape, B2ShapeType.b2_capsuleShape):
                {
                    var polygon = b2Shape_GetPolygon(otherId);
                    m = b2CollidePolygonAndCapsule(ref polygon, xfA, own.Capsule, xfB);
                    break;
                }
            case (B2ShapeType.b2_polygonShape, B2ShapeType.b2_polygonShape):
                {
                    var polygon = b2Shape_GetPolygon(otherId);
                    m = b2CollidePolygons(ref polygon, xfA, ref ownGeometry.Polygon, xfB);
                    break;
                }
            case (B2ShapeType.b2_segmentShape, B2ShapeType.b2_circleShape):
                m = b2CollideSegmentAndCircle(b2Shape_GetSegment(otherId), xfA, own.Circle, xfB);
                break;
            case (B2ShapeType.b2_segmentShape, B2ShapeType.b2_capsuleShape):
                m = b2CollideSegmentAndCapsule(b2Shape_GetSegment(otherId), xfA, own.Capsule, xfB);
                break;
            case (B2ShapeType.b2_segmentShape, B2ShapeType.b2_polygonShape):
                m = b2CollideSegmentAndPolygon(b2Shape_GetSegment(otherId), xfA, ref ownGeometry.Polygon, xfB);
                break;
            default:
                return false; // segment characters and chain shapes are not supported
        }

        if (m.pointCount == 0)
            return false;
        separation = float.MaxValue;
        for (var i = 0; i < m.pointCount; i++)
        {
            ref var p = ref m.points[i];
            if (p.separation < separation)
            {
                separation = p.separation;
                point = ToNumerics(p.point);
            }
        }

        // The manifold normal points from shape A to shape B: from the other shape towards ours unless flipped.
        normal = ToNumerics(m.normal);
        if (flip)
            normal = -normal;
        return normal.LengthSquared() > 1e-12f;
    }
}
