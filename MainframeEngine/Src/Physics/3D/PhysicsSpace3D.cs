using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// One Jolt simulation with the bodies and joints of the entities: the physics side of a <see cref="World3D"/>, owned by the
/// <see cref="PhysicsServer3D"/>.
/// </summary>
/// <remarks>Not thread-safe: the game uses it from the main thread; a step may use the job workers.</remarks>
public sealed class PhysicsSpace3D : IDisposable
{
    private static readonly ProfilerMarker OriginMarker = new("Physics origin", ProfilerCategory.Physics);

    private static int s_exclusionGroups;
    private readonly JoltBackend3D _backend;
    private readonly PhysicsFocus3D _focus;
    private readonly int _substeps;
    private float _delta = 1f / 60f;
    private long _step;
    private bool _disposed;

    internal PhysicsSpace3D(World3D world, World entities, PhysicsSettings3D settings)
    {
        World3D = world;
        _substeps = Math.Max(1, settings.SubstepCount);
        _backend = new JoltBackend3D(settings);
        _focus = new PhysicsFocus3D(entities, settings.OriginReach);
        Entities = new EntityBodies3D(entities, this);
        world.PhysicsSpace = this;
    }

    /// <summary>The world it is of.</summary>
    public World3D World3D { get; }

    /// <summary>Bodies in the space.</summary>
    public int ObjectCount => Entities.Count;

    /// <summary>Bodies currently awake (simulated).</summary>
    public int ActiveBodyCount => _backend.ActiveBodyCount;

    /// <summary>Joints in the space (made or waiting for their bodies).</summary>
    public int JointCount => Entities.Joints.Count.All;

    /// <summary>Joints that hold something now.</summary>
    public int ActiveJointCount => Entities.Joints.Count.Holding;

    /// <summary>Joints that broke so far (the dev overlay shows the rate).</summary>
    public long BrokenJointTotal { get; private set; }

    /// <summary>Physics steps run so far.</summary>
    public long StepCount => _step;

    /// <summary>
    /// The cell whose middle the simulation counts metres from (docs/physics/physics.md#far-from-the-origin). It follows the player in steps of
    /// <see cref="PhysicsSettings3D.OriginReach"/>, so that bodies are as precise 20 km out as at the origin. Nothing else moves with it: components, queries and forces
    /// have the coordinates they always had.
    /// </summary>
    public WorldCell Origin { get; private set; }

    /// <summary>What turns a position of the world (from <see cref="World3D.OriginCell"/>) into one of the simulation.</summary>
    internal Vector3 FromWorld => World3D.OriginCell.RelativeTo(Origin);

    /// <summary>Gravity in m/s².</summary>
    public Vector3 Gravity
    {
        get => _backend.Gravity;
        set => _backend.Gravity = value;
    }

    /// <summary>Queries against this space (also <see cref="World3D.DirectSpaceState"/>).</summary>
    public PhysicsDirectSpaceState3D DirectSpaceState => World3D.DirectSpaceState;

    internal JoltBackend3D Backend => _backend;

    /// <summary>The <see cref="Body3D"/>s.</summary>
    internal EntityBodies3D Entities { get; }

    /// <summary>Seconds of one substep.</summary>
    internal float SubstepDelta => _delta / _substeps;

    /// <summary>
    /// Pushes an entity's dynamic body once, now, by <paramref name="impulse"/> (N·s) at a point of the world, or at its centre of mass; its
    /// <see cref="BodyVelocity3D"/> changes with it. False when it has none in this space yet: a body is made in the first fixed step.
    /// </summary>
    /// <param name="entity">The entity.</param>
    /// <param name="impulse">In N·s.</param>
    /// <param name="position">Where, in the world; null for its centre of mass.</param>
    public bool ApplyImpulse(Entity entity, Vector3 impulse, Vector3? position = null) => Entities.ApplyImpulse(entity, impulse, position + FromWorld);

    /// <summary>As <see cref="ApplyImpulse"/>, with a force (N) that acts during the next step.</summary>
    /// <param name="entity">The entity.</param>
    /// <param name="force">In N.</param>
    /// <param name="position">Where, in the world; null for its centre of mass.</param>
    public bool ApplyForce(Entity entity, Vector3 force, Vector3? position = null) => Entities.ApplyForce(entity, force, position + FromWorld);

    /// <summary>A number for bodies that never touch each other.</summary>
    internal static int NewExclusionGroup() => Interlocked.Increment(ref s_exclusionGroups);

    /// <summary>A joint broke.</summary>
    internal void CountBrokenJoint() => BrokenJointTotal++;

    internal void Step(float delta)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _delta = delta;
        if (_focus.IsBeyond(Origin, out var origin))
            MoveOrigin(origin);
        Entities.Push(delta);
        _backend.Step(delta);
        Entities.WriteBack();
        _step++;
        Entities.SendContacts();
    }

    /// <summary>Has the simulation count from another cell. Every body stays where it is in the world, asleep if it was, and in touch with what it touched.</summary>
    internal void MoveOrigin(WorldCell origin)
    {
        if (origin == Origin)
            return;
        using var scope = OriginMarker.Auto();
        var by = Origin.RelativeTo(origin);
        Origin = origin;
        Entities.MoveAll(by);
    }

    /// <summary>The velocity that turns <paramref name="from"/> to <paramref name="to"/> in one second, the short way.</summary>
    internal static Vector3 AngularVelocityBetween(Quaternion from, Quaternion to)
    {
        var delta = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        if (delta.W < 0)
            delta = Quaternion.Negate(delta); // shortest arc
        var sinHalf = new Vector3(delta.X, delta.Y, delta.Z).Length();
        if (sinHalf < 1e-7f)
            return Vector3.Zero;
        var angle = 2f * MathF.Atan2(sinHalf, delta.W);
        return new Vector3(delta.X, delta.Y, delta.Z) / sinHalf * angle;
    }

    private static readonly Vector4 StaticColor = new(0.35f, 0.85f, 0.35f, 1f);
    private static readonly Vector4 DynamicColor = new(1f, 0.6f, 0.2f, 1f);
    private static readonly Vector4 SleepingColor = new(0.55f, 0.55f, 0.6f, 1f);
    private static readonly Vector4 KinematicColor = new(0.35f, 0.65f, 1f, 1f);

    /// <summary>Adds the joints and, with <paramref name="shapes"/>, the wireframe of every collider to <paramref name="lines"/>.</summary>
    internal void DrawDebug(DebugLines lines, bool shapes = true)
    {
        if (shapes)
            Entities.DrawDebug(lines, StaticColor, DynamicColor, SleepingColor, KinematicColor);
        Entities.Joints.DrawDebug(lines);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (ReferenceEquals(World3D.PhysicsSpace, this))
            World3D.PhysicsSpace = null;
        _backend.Dispose();
    }
}
