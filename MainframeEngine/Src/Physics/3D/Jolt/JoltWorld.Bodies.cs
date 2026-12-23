using System.Numerics;

namespace MainframeEngine;

/// <summary>Changes to one body, and what one body or shape touches. A body that is not in the world is ignored.</summary>
internal sealed unsafe partial class JoltWorld
{
    public void SetGravity(Vector3 gravity) => MfJolt.WorldSetGravity(World, &gravity);

    public void Set(uint body, JoltBodySettings settings) => MfJolt.BodySet(World, body, &settings);

    /// <summary>Needs <see cref="JoltBodyFlags.ChangesMotion"/>. Follow it with <see cref="Set"/>.</summary>
    public void SetMotion(uint body, JoltMotion motion) => MfJolt.BodySetMotion(World, body, motion);

    /// <summary>Follow it with <see cref="Set"/> for a dynamic body.</summary>
    /// <exception cref="ArgumentException">The shape is concave and the body dynamic.</exception>
    public void SetShape(uint body, JoltShape shape)
    {
        if (MfJolt.BodySetShape(World, body, shape.Pointer) != 0)
            throw new ArgumentException($"Jolt: {MfJolt.LastError}", nameof(shape));
        GC.KeepAlive(shape);
    }

    public void SetFilter(uint body, uint layer, uint mask, uint group) => MfJolt.BodySetFilter(World, body, layer, mask, group);

    /// <summary>The bodies that <paramref name="body"/> never collides with; each of them must be told of it as well.</summary>
    public void SetExcluded(uint body, ReadOnlySpan<uint> others)
    {
        fixed (uint* o = others)
            MfJolt.BodySetExcluded(World, body, o, (uint)others.Length);
    }

    public void SetPlace(uint body, JoltPlace place) => MfJolt.BodySetPlace(World, body, &place);

    /// <summary>Wakes the body when a velocity is not zero.</summary>
    public void SetVelocity(uint body, Vector3 linear, Vector3 angular) => MfJolt.BodySetVelocity(World, body, &linear, &angular);

    /// <summary>In newtons, for the next step, at a point in the world or the centre of mass. Wakes the body.</summary>
    public void AddForce(uint body, Vector3 force, Vector3? at)
    {
        var point = at.GetValueOrDefault();
        MfJolt.BodyAddForce(World, body, &force, at.HasValue ? &point : null);
    }

    public void AddTorque(uint body, Vector3 torque) => MfJolt.BodyAddTorque(World, body, &torque);

    public void AddImpulse(uint body, Vector3 impulse, Vector3? at)
    {
        var point = at.GetValueOrDefault();
        MfJolt.BodyAddImpulse(World, body, &impulse, at.HasValue ? &point : null);
    }

    public void Wake(uint body) => MfJolt.BodyWake(World, body);

    /// <summary>Wakes the bodies within 5 cm of this one: what rests on it, before it goes or changes.</summary>
    public void WakeNeighbours(uint body) => MfJolt.BodyWakeNeighbours(World, body);

    /// <summary>
    /// The user data of the bodies that touch a <see cref="JoltBodyFlags.ReportsTouch"/> body after the last step. Returns how many there are, which
    /// may be more than <paramref name="found"/> holds; so do the other calls that fill a span here.
    /// </summary>
    public int ReadTouching(uint body, Span<ulong> found)
    {
        fixed (ulong* f = found)
            return (int)MfJolt.ReadTouching(World, body, f, (uint)found.Length);
    }

    /// <summary>The first body in the way of a convex shape (or a compound of them) that moves along <paramref name="motion"/>.</summary>
    public bool CastShape(JoltShape shape, JoltPlace from, Vector3 motion, uint mask, uint exclude, out JoltShapeHit hit)
    {
        fixed (JoltShapeHit* h = &hit)
        {
            var found = MfJolt.CastShape(World, shape.Pointer, &from, &motion, mask, exclude, h) != 0;
            GC.KeepAlive(shape);
            return found;
        }
    }

    /// <summary>Everything closer to the shape than <paramref name="distance"/>, the deepest first.</summary>
    public int CollideShape(JoltShape shape, JoltPlace place, float distance, uint mask, uint exclude, Span<JoltShapeHit> hits)
    {
        fixed (JoltShapeHit* h = hits)
        {
            var found = MfJolt.CollideShape(World, shape.Pointer, &place, distance, mask, exclude, h, (uint)hits.Length);
            GC.KeepAlive(shape);
            return (int)found;
        }
    }

    /// <summary>The user data of each body that overlaps the shape.</summary>
    public int OverlapShape(JoltShape shape, JoltPlace place, uint mask, uint exclude, Span<ulong> found)
    {
        fixed (ulong* f = found)
        {
            var count = MfJolt.OverlapShape(World, shape.Pointer, &place, mask, exclude, f, (uint)found.Length);
            GC.KeepAlive(shape);
            return (int)count;
        }
    }

    public int OverlapPoint(Vector3 point, uint mask, uint exclude, Span<ulong> found)
    {
        fixed (ulong* f = found)
            return (int)MfJolt.OverlapPoint(World, &point, mask, exclude, f, (uint)found.Length);
    }

    public static bool Overlap(JoltShape first, JoltPlace firstPlace, JoltShape second, JoltPlace secondPlace)
    {
        var overlap = MfJolt.ShapesOverlap(first.Pointer, &firstPlace, second.Pointer, &secondPlace) != 0;
        GC.KeepAlive(first);
        GC.KeepAlive(second);
        return overlap;
    }
}
