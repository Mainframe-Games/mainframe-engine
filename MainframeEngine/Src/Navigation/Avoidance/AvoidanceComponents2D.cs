using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// How an entity keeps clear of others in 2D (ORCA, docs/navigation/navigation.md#avoidance-of-entities): what
/// <see cref="NavigationAgent2D"/>'s Avoidance group is for a node. With an <see cref="AvoidanceVelocity2D"/> and a
/// <see cref="LocalTransform2D"/> the entity avoids the other agents and obstacles of the tree's root map, nodes included.
/// <c>default</c> has no size or speed: start from the constructor.
/// </summary>
/// <param name="radius">The size to keep clear, in pixels.</param>
/// <param name="maxSpeed">The most the safe velocity can be, in pixels per second.</param>
[Component]
public struct AvoidanceAgent2D(float radius, float maxSpeed)
{
    /// <summary>The size to keep clear, in pixels.</summary>
    public float Radius = radius;

    /// <summary>The most the safe velocity can be, in pixels per second.</summary>
    public float MaxSpeed = maxSpeed;

    /// <summary>Others within this distance (centre to centre, in pixels) are considered. Smaller is faster in a crowd.</summary>
    public float NeighborDistance = 500f;

    /// <summary>At most this many of the nearest are considered.</summary>
    public int MaxNeighbors = 10;

    /// <summary>How far ahead it avoids other agents, in seconds.</summary>
    public float TimeHorizonAgents = 1f;

    /// <summary>How far ahead it avoids polygon obstacles, in seconds.</summary>
    public float TimeHorizonObstacles = 0.5f;

    /// <summary>It ignores agents of lower priority, which then make way for it alone.</summary>
    public float Priority = 1f;

    /// <summary>The avoidance layers it is on: those whose mask has one of them avoid it.</summary>
    public uint Layers = 1;

    /// <summary>The avoidance layers of the agents and obstacles it avoids.</summary>
    public uint Mask = 1;

    /// <summary>As wide and as fast as a <see cref="NavigationAgent2D"/>.</summary>
    public AvoidanceAgent2D()
        : this(10f, 100f)
    {
    }
}

/// <summary>
/// The velocity an <see cref="AvoidanceAgent2D"/> wants, and the one that keeps it clear, in pixels per second. A system writes
/// <see cref="Preferred"/> in <see cref="Schedule.FixedUpdate"/>; <see cref="Safe"/> is worked out later in the same tick,
/// for the systems of the next one to move by.
/// </summary>
[Component]
public struct AvoidanceVelocity2D
{
    /// <summary>What it would do alone. It holds until it is written again; zero stands still and still makes way.</summary>
    public Vector2 Preferred;

    /// <summary>The velocity to move with. The others expect it to: write it after a teleport or a knock-back.</summary>
    public Vector2 Safe;
}

/// <summary>
/// Something agents keep clear of, which does not make way itself: a vehicle, a boulder, with an <see cref="Outline"/> also a wall. Needs a
/// <see cref="LocalTransform2D"/>. It is not in the way of paths.
/// </summary>
/// <param name="radius">Its size, in pixels.</param>
[Component]
public struct AvoidanceObstacle2D(float radius)
{
    /// <summary>Its size, in pixels; 0 is no obstacle.</summary>
    public float Radius = radius;

    /// <summary>How it moves, in pixels per second, so that agents make way in time.</summary>
    public Vector2 Velocity;

    /// <summary>Its shape, with or without a radius: the outlines of the resource, which turn and scale with the entity. Two points are a wall. Agents do not foresee how it moves.</summary>
    public ResourceHandle<NavigationPolygon> Outline;

    /// <summary>Whether <see cref="GroundBaker"/> cuts the <see cref="Outline"/> out of a <see cref="WalkableArea2D"/>.</summary>
    public bool CutsGround;

    /// <summary>The avoidance layers it is on.</summary>
    public uint Layers = 1;

    /// <summary>One without a size yet.</summary>
    public AvoidanceObstacle2D()
        : this(0f)
    {
    }
}
