using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>A collision reported by <see cref="CharacterBody3D.MoveAndSlide"/>.</summary>
/// <param name="Position">Contact point (world space).</param>
/// <param name="Normal">Surface normal at the contact, pointing away from the collider (towards the character).</param>
/// <param name="Collider">The body hit; null for the body of an entity.</param>
public readonly record struct KinematicCollision3D(Vector3 Position, Vector3 Normal, CollisionObject3D? Collider)
{
    /// <summary>The entity whose <see cref="Body3D"/> was hit; null for the body of a node.</summary>
    public Entity Entity { get; init; }

    /// <summary>Angle in radians between the normal and <paramref name="up"/> (0 for flat floor).</summary>
    public float GetAngle(Vector3 up) => MathF.Acos(Math.Clamp(Vector3.Dot(Normal, Vector3.Normalize(up)), -1f, 1f));
}

/// <summary>
/// A body moved by code with collision response (Godot's <c>CharacterBody3D</c>): set <see cref="Velocity"/> and call
/// <see cref="MoveAndSlide"/> from <see cref="Node.OnPhysicsProcess"/>. It sweeps the body's shapes along the motion,
/// slides along what it hits (up to <see cref="MaxSlides"/> times), classifies contacts as floor, wall or ceiling
/// against <see cref="UpDirection"/> and <see cref="FloorMaxAngle"/>, and snaps down to the floor
/// (<see cref="FloorSnapLength"/>) when walking over edges and down slopes. Dynamic bodies it walks into are pushed
/// (it is a kinematic body in the simulation). Standing on a moving body (an <see cref="AnimatableBody3D"/>, a kinematic
/// or dynamic <see cref="RigidBody3D"/>) carries it along, turning platforms included, and leaving one keeps its velocity
/// as <see cref="PlatformOnLeave"/> says (G13.5).
/// </summary>
[EditorIcon("run")]
public class CharacterBody3D : PhysicsBody3D
{
    private const int MaxReportedCollisions = 16;

    private readonly KinematicCollision3D[] _collisions = new KinematicCollision3D[MaxReportedCollisions];
    private int _collisionCount;
    private Vector3 _upDirection = Vector3.UnitY;
    private float _floorMaxAngle = MathF.PI / 4;
    private CharacterContactState3D _state;
    private Vector3 _lastMotion;
    private Vector3 _realVelocity;

    /// <summary>Velocity in m/s used (and updated) by <see cref="MoveAndSlide"/>.</summary>
    [Export]
    public Vector3 Velocity { get; set; }

    /// <summary>World "up" for floor/ceiling classification (normalized on set).</summary>
    [Export]
    public Vector3 UpDirection
    {
        get => _upDirection;
        set
        {
            if (value.LengthSquared() < 1e-12f)
                throw new ArgumentException("UpDirection must not be zero.", nameof(value));
            _upDirection = Vector3.Normalize(value);
        }
    }

    /// <summary>Steepest slope (degrees) that still counts as floor.</summary>
    [Export(Range = "0,180,0.1")]
    public float FloorMaxAngleDegrees
    {
        get => float.RadiansToDegrees(_floorMaxAngle);
        set => _floorMaxAngle = float.DegreesToRadians(Math.Clamp(value, 0f, 180f));
    }

    /// <summary>Steepest slope (radians) that still counts as floor (default 45°).</summary>
    public float FloorMaxAngle
    {
        get => _floorMaxAngle;
        set => _floorMaxAngle = Math.Clamp(value, 0f, MathF.PI);
    }

    /// <summary>
    /// While on the floor and not moving up, the body is pulled down onto floor up to this far below (m), so it
    /// sticks to slopes and steps down small ledges. 0 disables snapping.
    /// </summary>
    [Export(Range = "0,10,0.01")]
    public float FloorSnapLength { get; set; } = 0.1f;

    /// <summary>
    /// Steps up to this high (m) onto what the body walks into while on the floor: a kerb, a stair. The body rises, moves
    /// on and settles onto the step's top (Unreal's <c>MaxStepHeight</c>); a step must have room above it and a top that
    /// faces up. While stepping is on, the floor snap reaches down this far too, so the body walks down the same steps.
    /// 0 (the default) never steps: a step is a wall, as in Godot.
    /// </summary>
    [Export(Range = "0,2,0.01")]
    public float MaxStepHeight
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>Don't slide down floor slopes when the only motion is into the floor (gravity).</summary>
    [Export]
    public bool FloorStopOnSlope { get; set; } = true;

    /// <summary>Maximum slide iterations per <see cref="MoveAndSlide"/>.</summary>
    [Export(Range = "1,16,1")]
    public int MaxSlides
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 4;

    /// <summary>
    /// Gap (m) kept between the body and what it touches; anything closer counts as touching (default 1 cm).
    /// </summary>
    [Export(Range = "0.001,0.1,0.001")]
    public float SafeMargin
    {
        get;
        set
        {
            if (!(value > 0))
                throw new ArgumentOutOfRangeException(nameof(value), value, "SafeMargin must be positive.");
            field = value;
        }
    } = 0.01f;

    /// <summary>What <see cref="Velocity"/> keeps of the platform's velocity when the body leaves it.</summary>
    [Export]
    public PlatformOnLeave PlatformOnLeave { get; set; } = PlatformOnLeave.AddVelocity;

    /// <summary>The collision layers of the floors that carry the body when they move (all by default).</summary>
    [Export(Flags = true)]
    public uint PlatformFloorLayers { get; set; } = uint.MaxValue;

    internal override PhysicsBodyKind Kind => PhysicsBodyKind.Character;

    /// <summary>The velocity of the moving floor under the body in the last <see cref="MoveAndSlide"/> (zero when none).</summary>
    public Vector3 GetPlatformVelocity() => _state.PlatformVelocity;

    public bool IsOnFloor() => _state.OnFloor;

    public bool IsOnFloorOnly() => _state.OnFloor && !_state.OnWall && !_state.OnCeiling;

    public bool IsOnWall() => _state.OnWall;

    public bool IsOnWallOnly() => _state.OnWall && !_state.OnFloor && !_state.OnCeiling;

    public bool IsOnCeiling() => _state.OnCeiling;

    public bool IsOnCeilingOnly() => _state.OnCeiling && !_state.OnFloor && !_state.OnWall;

    /// <summary>Normal of the floor touched in the last <see cref="MoveAndSlide"/> (zero if none).</summary>
    public Vector3 GetFloorNormal() => _state.FloorNormal;

    /// <summary>Normal of the wall touched in the last <see cref="MoveAndSlide"/> (zero if none).</summary>
    public Vector3 GetWallNormal() => _state.WallNormal;

    /// <summary>Collisions in the last <see cref="MoveAndSlide"/> (at most 16 are kept).</summary>
    public int GetSlideCollisionCount() => _collisionCount;

    public KinematicCollision3D GetSlideCollision(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _collisionCount);
        return _collisions[index];
    }

    /// <summary>The last collision of the last <see cref="MoveAndSlide"/>, if any.</summary>
    public KinematicCollision3D? GetLastSlideCollision() => _collisionCount > 0 ? _collisions[_collisionCount - 1] : null;

    /// <summary>How far the last <see cref="MoveAndSlide"/> moved the body.</summary>
    public Vector3 GetPositionDelta() => _lastMotion;

    /// <summary>The velocity actually achieved by the last <see cref="MoveAndSlide"/> (position delta / step).</summary>
    public Vector3 GetRealVelocity() => _realVelocity;

    /// <summary>
    /// Moves the body by <see cref="Velocity"/> × the physics step, sliding along collisions, and updates
    /// <see cref="Velocity"/> (velocity into surfaces is removed) and the floor/wall/ceiling state. Returns true if it
    /// collided. Call from <see cref="Node.OnPhysicsProcess"/>; outside a tree it does nothing.
    /// </summary>
    public bool MoveAndSlide()
    {
        if (Record is not { } record || Tree is not { } tree)
            return false;

        var delta = tree.PhysicsDeltaTime; // game time: scaled by TimeScale, like the step it runs in
        record.Space.FlushForQuery();
        GlobalTransform.Decompose(out var start, out var rotation, out _);
        if (record.Jolt is not { Shape: { } shape } body)
        {
            // Nothing to touch anything with.
            _state = default;
            _collisionCount = 0;
            Moved(start, start + Velocity * delta, delta);
            return false;
        }

        var mover = new CharacterMover3D
        {
            Backend = record.Space.Backend,
            Shape = new MovingShape3D(shape, body.Id, record.Mask),
            Settings = new CharacterSettings3D
            {
                Up = _upDirection,
                FloorMaxAngle = _floorMaxAngle,
                FloorSnapLength = FloorSnapLength,
                MaxStepHeight = MaxStepHeight,
                SafeMargin = SafeMargin,
                MaxSlides = MaxSlides,
                PlatformFloorLayers = PlatformFloorLayers,
                PlatformOnLeave = PlatformOnLeave,
                FloorStopOnSlope = FloorStopOnSlope,
            },
            Rotation = rotation,
            Delta = delta,
            Collisions = _collisions,
            Position = start,
            Velocity = Velocity,
            State = _state,
        };
        mover.Move();
        _state = mover.State;
        _collisionCount = mover.CollisionCount;
        Velocity = mover.Velocity;
        Moved(start, mover.Position, delta);
        return _collisionCount > 0;
    }

    private void Moved(Vector3 from, Vector3 to, float delta)
    {
        _lastMotion = to - from;
        _realVelocity = _lastMotion / delta;
        if (_lastMotion != Vector3.Zero)
            GlobalPosition = to; // pushed to the physics body as a kinematic move this step
    }

    /// <summary>
    /// Moves and turns the body by <paramref name="player"/>'s root motion of its last update (ADR 0210): sets
    /// <see cref="Velocity"/> so that the next <see cref="MoveAndSlide"/> covers the motion in one physics step, and turns the
    /// body by the motion's yaw now. Without <see cref="AnimationPlayer.RootMotionVertical"/> only the horizontal velocity is
    /// replaced, so gravity the game adds still applies. Call it from <see cref="Node.OnPhysicsProcess"/> before
    /// <see cref="MoveAndSlide"/>; the player should run in <see cref="AnimationCallbackMode.Physics"/>, so there is one
    /// motion per step (if the body processes before the player, it moves by the previous step's motion).
    /// </summary>
    public void ApplyRootMotion(AnimationPlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (Tree is not { } tree || tree.PhysicsDeltaTime <= 0f)
            return;

        // The motion is in the skeleton's space, relative to the facing at the start of the player's update: the
        // skeleton's global basis (scale included: an FBX armature's 0.01) takes it to the world.
        var global = GlobalTransform;
        var frame = player.RootMotionSkeleton is { } skeleton ? skeleton.GlobalTransform.Basis : global.Basis;
        var up = _upDirection;
        var motion = frame.Transform(player.GetRootMotionPosition()) / tree.PhysicsDeltaTime;
        Velocity = player.RootMotionVertical ? motion : motion - up * Vector3.Dot(motion, up) + up * Vector3.Dot(Velocity, up);

        var yaw = player.RootMotionYaw;
        if (yaw == 0f)
            return;
        var axis = frame.Y;
        if (axis.LengthSquared() < 1e-12f)
            return;
        if (frame.Determinant() < 0f)
            yaw = -yaw; // a mirrored skeleton turns the other way
        var turn = Basis.FromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), yaw));
        GlobalTransform = new Transform3D(turn * global.Basis, global.Origin);
    }
}
