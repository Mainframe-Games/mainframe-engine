using System.Numerics;

namespace MainframeEngine;

/// <summary>A collision reported by <see cref="CharacterBody3D.MoveAndSlide"/>.</summary>
/// <param name="Position">Contact point (world space).</param>
/// <param name="Normal">Surface normal at the contact, pointing away from the collider (towards the character).</param>
/// <param name="Collider">The body hit.</param>
public readonly record struct KinematicCollision3D(Vector3 Position, Vector3 Normal, CollisionObject3D Collider)
{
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
    private readonly CharacterContact3D[] _recoveryContacts = new CharacterContact3D[8];
    private int _collisionCount;
    private Vector3 _upDirection = Vector3.UnitY;
    private float _floorMaxAngle = MathF.PI / 4;
    private bool _onFloor, _onWall, _onCeiling;
    private Vector3 _floorNormal, _wallNormal;
    private Vector3 _floorPoint; // where the body last touched the floor (steps are measured from it)
    private Vector3 _lastMotion;
    private Vector3 _realVelocity;
    private Vector3 _platformVelocity;
    private BodyRecord3D? _platform;
    private CollisionObject3D? _floorCollider;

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
    /// Gap (m) kept between the body and what it touches; anything closer counts as touching. Jitter2's sweeps resolve
    /// contacts to a few millimetres, so the default is 1 cm.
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
    public Vector3 GetPlatformVelocity() => _platformVelocity;

    public bool IsOnFloor() => _onFloor;

    public bool IsOnFloorOnly() => _onFloor && !_onWall && !_onCeiling;

    public bool IsOnWall() => _onWall;

    public bool IsOnWallOnly() => _onWall && !_onFloor && !_onCeiling;

    public bool IsOnCeiling() => _onCeiling;

    public bool IsOnCeilingOnly() => _onCeiling && !_onFloor && !_onWall;

    /// <summary>Normal of the floor touched in the last <see cref="MoveAndSlide"/> (zero if none).</summary>
    public Vector3 GetFloorNormal() => _floorNormal;

    /// <summary>Normal of the wall touched in the last <see cref="MoveAndSlide"/> (zero if none).</summary>
    public Vector3 GetWallNormal() => _wallNormal;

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
        var wasOnFloor = _onFloor;
        _onFloor = _onWall = _onCeiling = false;
        _floorNormal = _wallNormal = Vector3.Zero;
        _collisionCount = 0;
        var platform = _platform is { Removed: false } previous && previous.Node.IsInsideTree ? previous : null;
        _platform = null;
        _floorCollider = null;

        var space = record.Space;
        var global = GlobalTransform;
        global.Decompose(out var start, out var rotation, out _);
        var position = start;
        var margin = SafeMargin;
        var up = _upDirection;
        var velocity = Velocity;

        // 1. Recover: back out of penetrations and to the safe margin from anything closer (those are contacts too:
        //    resting on the floor is a contact within the margin).
        var contacts = _recoveryContacts.AsSpan();
        for (var pass = 0; pass < 4; pass++)
        {
            var found = space.RecoverBody(record, ref position, rotation, margin, contacts, out var pushed);
            for (var i = 0; i < found; i++)
            {
                // A contact the body is leaving (a jump off the floor) is not touched this step, as in Godot, where
                // only the motion's collisions set the floor/wall/ceiling state (ADR 0128).
                if (Vector3.Dot(velocity, contacts[i].Normal) > 1e-4f)
                    continue;
                Classify(contacts[i].Normal, contacts[i].Point, contacts[i].Collider, up, ref velocity, report: pass == 0);
            }
            if (!pushed)
                break; // nothing closer than the margin is left
        }

        // Left a moving platform (jumped or walked off it): keep its velocity as PlatformOnLeave says (G13.5).
        if (platform is not null && !_onFloor)
        {
            var carried = platform.PlatformDisplacement(position, delta) / delta;
            velocity += PlatformOnLeave switch
            {
                PlatformOnLeave.AddVelocity => carried,
                PlatformOnLeave.AddUpwardVelocity => up * MathF.Max(0f, Vector3.Dot(carried, up)),
                _ => Vector3.Zero,
            };
            _platformVelocity = carried;
        }

        // 2. Slide. Standing on a slope with no sideways intent (only gravity): stay put rather than slide down it.
        var intent = Velocity;
        var horizontalIntent = intent - up * Vector3.Dot(intent, up);
        var standingStill = horizontalIntent.LengthSquared() < 1e-10f;
        var motion = velocity * delta;
        if (_onFloor && FloorStopOnSlope && standingStill && Vector3.Dot(intent, up) <= 0)
            motion = Vector3.Zero;
        CollisionObject3D? floorHit = null;
        for (var slide = 0; slide < MaxSlides && motion.LengthSquared() > 1e-12f; slide++)
        {
            // Cast a margin further than the motion: anything within the margin counts as touched (floor while resting).
            var length = motion.Length();
            var direction = motion / length;
            if (!space.CastBody(record, position, rotation, direction * (length + margin), out var hit))
            {
                position += motion;
                break;
            }

            var travel = Math.Clamp(hit.Fraction * (length + margin) - margin, 0f, length);
            position += direction * travel;
            if (hit.Normal == Vector3.Zero)
                break; // started overlapping (recovery could not separate): stay put

            // Walking into something on the floor: step onto it if it is a step (not a wall, ceiling or floor).
            var ahead = direction * (length - travel);
            ahead -= up * Vector3.Dot(ahead, up);
            if (MaxStepHeight > 0f && (wasOnFloor || _onFloor) && !IsFloor(hit.Normal, up) && Vector3.Dot(hit.Normal, up) > -0.1f &&
                StepUp(record, rotation, ref position, ahead, up, margin, ref velocity) is { } stepped)
            {
                floorHit = stepped;
                break;
            }

            var kind = Classify(hit.Normal, hit.Point, hit.Collider, up, ref velocity, report: true);
            if (kind == SurfaceKind.Floor)
                floorHit = hit.Collider;
            var remaining = direction * (length - travel);
            if (kind == SurfaceKind.Floor && FloorStopOnSlope && standingStill)
                break; // standing still on a slope: don't slide down it

            remaining -= hit.Normal * Vector3.Dot(remaining, hit.Normal);
            motion = remaining;
        }

        // 3. Snap down to the floor (stick to slopes and small steps down).
        var snapReach = MathF.Max(FloorSnapLength, MaxStepHeight);
        if (wasOnFloor && !_onFloor && snapReach > 0 && Vector3.Dot(velocity, up) <= 0)
        {
            var snapLength = snapReach + margin;
            if (space.CastBody(record, position, rotation, -up * snapLength, out var hit) && hit.Normal != Vector3.Zero &&
                (IsFloor(hit.Normal, up) || Perched(hit.Normal, hit.Point, up, out _)))
            {
                position += -up * Math.Clamp(hit.Fraction * snapLength - margin, 0f, snapReach);
                Classify(hit.Normal, hit.Point, hit.Collider, up, ref velocity, report: false);
                floorHit = hit.Collider;
            }
        }

        // 4. A cast that found the floor stops a little short of it: settle onto the margin with EPA (ADR 0128).
        if (floorHit is not null)
            space.SettleBody(record, ref position, rotation, margin, floorHit, maxGap: 0.02f);

        // On the floor, vertical velocity picked up by sliding along it (walking up a slope) is dropped, so stopping on
        // a slope doesn't launch the body; a jump (upward intent) is kept.
        if (_onFloor && Vector3.Dot(intent, up) <= 0)
            velocity -= up * Vector3.Dot(velocity, up);

        // 5. Ride a moving floor: move by where the platform takes this point in its coming step (exact for turntables).
        if (_onFloor && _floorCollider is { Record: { } floor } && (floor.Node.CollisionLayer & PlatformFloorLayers) != 0 &&
            floor.Kind is PhysicsBodyKind.Kinematic or PhysicsBodyKind.Dynamic)
        {
            var carry = floor.PlatformDisplacement(position, delta);
            position += carry;
            _platformVelocity = carry / delta;
            _platform = floor;
        }
        else if (platform is null || _onFloor)
        {
            _platformVelocity = Vector3.Zero;
        }

        Velocity = velocity;
        _lastMotion = position - start;
        _realVelocity = _lastMotion / delta;
        if (_lastMotion != Vector3.Zero)
            GlobalPosition = position; // pushed to the physics body as a kinematic move this step
        return _collisionCount > 0;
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

    private enum SurfaceKind
    {
        Floor,
        Wall,
        Ceiling,
    }

    /// <summary>The least the body moves across a step it climbs (m), so a step met at the end of a motion is still taken.</summary>
    private const float MinStepForward = 0.02f;

    // Up by MaxStepHeight (less if something is above), across by the motion left (at least MinStepForward), then down
    // onto the step: taken when the body lands higher than it was on something that faces up, and the floor just beyond
    // the contact is walkable (a capsule meets a step's edge with a steep normal). Returns the step's collider, or null
    // with the body where it was.
    private CollisionObject3D? StepUp(BodyRecord3D record, Quaternion rotation, ref Vector3 position, Vector3 ahead, Vector3 up, float margin,
        ref Vector3 velocity)
    {
        var space = record.Space;
        var across = ahead.Length();
        if (across < 1e-5f)
            return null;
        var forward = ahead / across;
        across = MathF.Max(across, MinStepForward);

        var rise = MaxStepHeight;
        if (space.CastBody(record, position, rotation, up * (rise + margin), out var above))
            rise = Math.Clamp(above.Fraction * (rise + margin) - margin, 0f, rise);
        if (rise < 0.01f)
            return null;
        var raised = position + up * rise;

        var moved = across;
        if (space.CastBody(record, raised, rotation, forward * (across + margin), out var front))
            moved = Math.Clamp(front.Fraction * (across + margin) - margin, 0f, across);
        if (moved < 0.005f)
            return null;
        var over = raised + forward * moved;

        if (!space.CastBody(record, over, rotation, -up * (rise + margin), out var top) || top.Normal == Vector3.Zero ||
            Vector3.Dot(top.Normal, up) < 0.05f)
            return null;
        var fall = Math.Clamp(top.Fraction * (rise + margin) - margin, 0f, rise);
        if (rise - fall < 0.005f)
            return null; // no higher than before: not a step
        var normal = top.Normal;
        var stepTop = top.Point;
        if (!IsFloor(normal, up))
        {
            // On the step's edge: the step counts if its top, just past the contact, is walkable.
            var probe = top.Point + forward * 0.05f + up * 0.05f;
            if (GetWorld3D() is not { DirectSpaceState: { } state } ||
                !state.RayCast(probe, probe - up * 0.1f, out var tread, CollisionMask, this) || !IsFloor(tread.Normal, up))
                return null;
            normal = tread.Normal;
            stepTop = tread.Position;
        }

        // A rounded body perches on the edge of something taller than it rose: measure the step itself from the floor.
        if (Vector3.Dot(stepTop - _floorPoint, up) > MaxStepHeight + 0.005f)
            return null;

        position = over - up * fall;
        Classify(normal, top.Point, top.Collider, up, ref velocity, report: true);
        return top.Collider;
    }

    private bool IsFloor(Vector3 normal, Vector3 up) => MathF.Acos(Math.Clamp(Vector3.Dot(normal, up), -1f, 1f)) <= _floorMaxAngle + 0.001f;

    // While stepping is on, a rounded body resting on a step's edge (a stair's nose) touches it with a steep normal: it
    // stands on the step (Unreal's perching) when the ground just past the contact, away from the body, is walkable. A
    // steep slope fails that test and stays a wall. Gives that ground's normal.
    private bool Perched(Vector3 normal, Vector3 point, Vector3 up, out Vector3 floorNormal)
    {
        floorNormal = default;
        if (MaxStepHeight <= 0f || Vector3.Dot(normal, up) < 0.05f)
            return false;
        var away = point - GlobalPosition;
        away -= up * Vector3.Dot(away, up);
        if (away.LengthSquared() < 1e-8f || GetWorld3D() is not { DirectSpaceState: { } state })
            return false;
        var probe = point + Vector3.Normalize(away) * 0.05f + up * 0.05f;
        if (!state.RayCast(probe, probe - up * 0.1f, out var ground, CollisionMask, this) || !IsFloor(ground.Normal, up))
            return false;
        floorNormal = ground.Normal;
        return true;
    }

    private SurfaceKind Classify(Vector3 normal, Vector3 point, CollisionObject3D collider, Vector3 up, ref Vector3 velocity, bool report)
    {
        SurfaceKind kind;
        if (!IsFloor(normal, up) && Perched(normal, point, up, out var perch))
            normal = perch;
        if (IsFloor(normal, up))
        {
            kind = SurfaceKind.Floor;
            _onFloor = true;
            _floorNormal = normal;
            _floorPoint = point;
            _floorCollider = collider;
        }
        else if (MathF.Acos(Math.Clamp(Vector3.Dot(normal, -up), -1f, 1f)) <= _floorMaxAngle + 0.001f)
        {
            kind = SurfaceKind.Ceiling;
            _onCeiling = true;
        }
        else
        {
            kind = SurfaceKind.Wall;
            _onWall = true;
            _wallNormal = normal;
        }

        // Remove the velocity going into the surface.
        var into = Vector3.Dot(velocity, normal);
        if (into < 0)
            velocity -= normal * into;

        if (report && _collisionCount < MaxReportedCollisions)
            _collisions[_collisionCount++] = new KinematicCollision3D(point, normal, collider);
        return kind;
    }
}

/// <summary>A penetration found while recovering a character body (internal to <see cref="CharacterBody3D"/>).</summary>
internal struct CharacterContact3D
{
    public Vector3 Normal;
    public Vector3 Point;
    public CollisionObject3D Collider;
}

/// <summary>The first thing a swept body hits.</summary>
internal struct BodyCastHit3D
{
    public float Fraction;
    public Vector3 Normal;
    public Vector3 Point;
    public CollisionObject3D Collider;
}
