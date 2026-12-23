using System.Numerics;

namespace MainframeEngine;

/// <summary>How a character moves: the settings of a <see cref="CharacterBody3D"/> or <see cref="Ecs.Character3D"/>.</summary>
internal record struct CharacterSettings3D
{
    public Vector3 Up; // of length 1
    public float FloorMaxAngle;
    public float FloorSnapLength;
    public float MaxStepHeight;
    public float SafeMargin;
    public int MaxSlides;
    public uint PlatformFloorLayers;
    public PlatformOnLeave PlatformOnLeave;
    public bool FloorStopOnSlope;
}

/// <summary>What a character touched in its last move, and what it has to remember until the next.</summary>
internal struct CharacterContactState3D
{
    public Vector3 FloorNormal;
    public Vector3 WallNormal;
    public Vector3 FloorPoint; // where it last touched the floor (steps are measured from it)
    public Vector3 PlatformVelocity;
    public BodyRef3D Floor;    // the floor of this move
    public BodyRef3D Platform; // the moving floor that carries it
    public bool OnFloor;
    public bool OnWall;
    public bool OnCeiling;
}

/// <summary>A body by its slot; <see cref="Id"/> tells whether the slot still holds the same one. <c>default</c> is none.</summary>
internal readonly record struct BodyRef3D(int Slot, uint Id)
{
    public bool Exists(JoltBackend3D backend) => Id != 0 && backend.BodyOf(Slot) == Id;
}

/// <summary>A shape that asks what is around it, not counting the body it belongs to.</summary>
internal readonly record struct MovingShape3D(JoltShape Shape, uint Body, uint Mask);

/// <summary>
/// Moves a character for one step with collision response: sweeps, slides, steps up, snaps to the floor and rides platforms, as
/// <see cref="CharacterBody3D"/> describes. It only reads the simulation, so many may run at the same time.
/// </summary>
internal ref struct CharacterMover3D
{
    /// <summary>The least the body moves across a step it climbs (m), so a step met at the end of a motion is still taken.</summary>
    private const float MinStepForward = 0.02f;

    private enum SurfaceKind
    {
        Floor,
        Wall,
        Ceiling,
    }

    public required JoltBackend3D Backend;
    public required MovingShape3D Shape;
    public required CharacterSettings3D Settings;
    public required Quaternion Rotation;
    public required float Delta;

    /// <summary>On the job workers, inside a step: velocities are those of the coming step, and nodes are not asked for anything.</summary>
    public bool InStep;

    /// <summary>Where the hits go, up to its length; may be empty.</summary>
    public Span<KinematicCollision3D> Collisions;
    public int CollisionCount;

    /// <summary>Before and after.</summary>
    public Vector3 Position;
    public Vector3 Velocity;
    public CharacterContactState3D State;

    private Vector3 _start;

    /// <summary>One step. Returns whether it touched something.</summary>
    public bool Move()
    {
        _start = Position;
        CollisionCount = 0;
        var wasOnFloor = State.OnFloor;
        var platform = State.Platform.Exists(Backend) ? State.Platform : default;
        State.OnFloor = State.OnWall = State.OnCeiling = false;
        State.FloorNormal = State.WallNormal = Vector3.Zero;
        State.Platform = State.Floor = default;
        var margin = Settings.SafeMargin;
        var up = Settings.Up;
        var intent = Velocity;

        // 1. Recover: back out of penetrations and to the safe margin from anything closer (those are contacts too:
        //    resting on the floor is a contact within the margin).
        Span<CharacterContact3D> contacts = stackalloc CharacterContact3D[8];
        for (var pass = 0; pass < 4; pass++)
        {
            var found = Backend.Recover(Shape, ref Position, Rotation, margin, contacts, out var pushed);
            for (var i = 0; i < found; i++)
            {
                // A contact the body is leaving (a jump off the floor) is not touched this step, as in Godot, where
                // only the motion's collisions set the floor/wall/ceiling state (ADR 0128).
                if (Vector3.Dot(Velocity, contacts[i].Normal) > 1e-4f)
                    continue;
                Classify(contacts[i].Normal, contacts[i].Point, contacts[i].Slot, report: pass == 0);
            }

            if (!pushed)
                break; // nothing closer than the margin is left
        }

        // Left a moving platform (jumped or walked off it): keep its velocity as PlatformOnLeave says (G13.5).
        if (platform != default && !State.OnFloor)
        {
            var carried = Backend.Displacement(platform.Slot, Position, Delta, InStep) / Delta;
            Velocity += Settings.PlatformOnLeave switch
            {
                PlatformOnLeave.AddVelocity => carried,
                PlatformOnLeave.AddUpwardVelocity => up * MathF.Max(0f, Vector3.Dot(carried, up)),
                _ => Vector3.Zero,
            };
            State.PlatformVelocity = carried;
        }

        // 2. Slide. Standing on a slope with no sideways intent (only gravity): stay put rather than slide down it.
        var horizontalIntent = intent - up * Vector3.Dot(intent, up);
        var standingStill = horizontalIntent.LengthSquared() < 1e-10f;
        var motion = Velocity * Delta;
        if (State.OnFloor && Settings.FloorStopOnSlope && standingStill && Vector3.Dot(intent, up) <= 0)
            motion = Vector3.Zero;
        var floorHit = -1;
        for (var slide = 0; slide < Settings.MaxSlides && motion.LengthSquared() > 1e-12f; slide++)
        {
            // Cast a margin further than the motion: anything within the margin counts as touched (floor while resting).
            var length = motion.Length();
            var direction = motion / length;
            if (!Cast(Position, direction * (length + margin), out var hit))
            {
                Position += motion;
                break;
            }

            var travel = Math.Clamp(hit.Fraction * (length + margin) - margin, 0f, length);
            Position += direction * travel;
            if (hit.Normal == Vector3.Zero)
                break; // started overlapping (recovery could not separate): stay put

            // Walking into something on the floor: step onto it if it is a step (not a wall, ceiling or floor).
            var ahead = direction * (length - travel);
            ahead -= up * Vector3.Dot(ahead, up);
            if (Settings.MaxStepHeight > 0f && (wasOnFloor || State.OnFloor) && !IsFloor(hit.Normal) && Vector3.Dot(hit.Normal, up) > -0.1f &&
                StepUp(ahead) is >= 0 and var stepped)
            {
                floorHit = stepped;
                break;
            }

            var kind = Classify(hit.Normal, hit.Position, (int)hit.UserData, report: true);
            if (kind == SurfaceKind.Floor)
                floorHit = (int)hit.UserData;
            var remaining = direction * (length - travel);
            if (kind == SurfaceKind.Floor && Settings.FloorStopOnSlope && standingStill)
                break; // standing still on a slope: don't slide down it

            remaining -= hit.Normal * Vector3.Dot(remaining, hit.Normal);
            motion = remaining;
        }

        // 3. Snap down to the floor (stick to slopes and small steps down).
        var snapReach = MathF.Max(Settings.FloorSnapLength, Settings.MaxStepHeight);
        if (wasOnFloor && !State.OnFloor && snapReach > 0 && Vector3.Dot(Velocity, up) <= 0)
        {
            var snapLength = snapReach + margin;
            if (Cast(Position, -up * snapLength, out var hit) && hit.Normal != Vector3.Zero &&
                (IsFloor(hit.Normal) || Perched(hit.Normal, hit.Position, out _)))
            {
                Position += -up * Math.Clamp(hit.Fraction * snapLength - margin, 0f, snapReach);
                floorHit = (int)hit.UserData;
                Classify(hit.Normal, hit.Position, floorHit, report: false);
            }
        }

        // 4. A cast that found the floor stops a little short of it: settle onto the margin with EPA (ADR 0128).
        if (floorHit >= 0)
            Backend.Settle(Shape, ref Position, Rotation, margin, floorHit, maxGap: 0.02f);

        // On the floor, vertical velocity picked up by sliding along it (walking up a slope) is dropped, so stopping on
        // a slope doesn't launch the body; a jump (upward intent) is kept.
        if (State.OnFloor && Vector3.Dot(intent, up) <= 0)
            Velocity -= up * Vector3.Dot(Velocity, up);

        // 5. Ride a moving floor: move by where the platform takes this point in its coming step (exact for turntables).
        if (State.OnFloor && Backend.Carries(State.Floor.Slot, Settings.PlatformFloorLayers))
        {
            var carry = Backend.Displacement(State.Floor.Slot, Position, Delta, InStep);
            Position += carry;
            State.PlatformVelocity = carry / Delta;
            State.Platform = State.Floor;
        }
        else if (platform == default || State.OnFloor)
        {
            State.PlatformVelocity = Vector3.Zero;
        }

        return State.OnFloor || State.OnWall || State.OnCeiling;
    }

    private readonly bool Cast(Vector3 from, Vector3 motion, out JoltShapeHit hit) => Backend.Cast(Shape, from, Rotation, motion, out hit);

    // Up by MaxStepHeight (less if something is above), across by the motion left (at least MinStepForward), then down
    // onto the step: taken when the body lands higher than it was on something that faces up, and the floor just beyond
    // the contact is walkable (a capsule meets a step's edge with a steep normal). Returns the step's slot, or -1
    // with the body where it was.
    private int StepUp(Vector3 ahead)
    {
        var up = Settings.Up;
        var margin = Settings.SafeMargin;
        var across = ahead.Length();
        if (across < 1e-5f)
            return -1;
        var forward = ahead / across;
        across = MathF.Max(across, MinStepForward);

        var rise = Settings.MaxStepHeight;
        if (Cast(Position, up * (rise + margin), out var above))
            rise = Math.Clamp(above.Fraction * (rise + margin) - margin, 0f, rise);
        if (rise < 0.01f)
            return -1;
        var raised = Position + up * rise;

        var moved = across;
        if (Cast(raised, forward * (across + margin), out var front))
            moved = Math.Clamp(front.Fraction * (across + margin) - margin, 0f, across);
        if (moved < 0.005f)
            return -1;
        var over = raised + forward * moved;

        if (!Cast(over, -up * (rise + margin), out var top) || top.Normal == Vector3.Zero || Vector3.Dot(top.Normal, up) < 0.05f)
            return -1;
        var fall = Math.Clamp(top.Fraction * (rise + margin) - margin, 0f, rise);
        if (rise - fall < 0.005f)
            return -1; // no higher than before: not a step
        var normal = top.Normal;
        var stepTop = top.Position;
        if (!IsFloor(normal))
        {
            // On the step's edge: the step counts if its top, just past the contact, is walkable.
            var probe = top.Position + forward * 0.05f + up * 0.05f;
            if (!Backend.CastRay(probe, up * -0.1f, Shape, out var tread) || !IsFloor(tread.Normal))
                return -1;
            normal = tread.Normal;
            stepTop = tread.Position;
        }

        // A rounded body perches on the edge of something taller than it rose: measure the step itself from the floor.
        if (Vector3.Dot(stepTop - State.FloorPoint, up) > Settings.MaxStepHeight + 0.005f)
            return -1;

        Position = over - up * fall;
        Classify(normal, top.Position, (int)top.UserData, report: true);
        return (int)top.UserData;
    }

    private readonly bool IsFloor(Vector3 normal) => IsWithinFloorAngle(Vector3.Dot(normal, Settings.Up));

    private readonly bool IsWithinFloorAngle(float cosine) => MathF.Acos(Math.Clamp(cosine, -1f, 1f)) <= Settings.FloorMaxAngle + 0.001f;

    // While stepping is on, a rounded body resting on a step's edge (a stair's nose) touches it with a steep normal: it
    // stands on the step (Unreal's perching) when the ground just past the contact, away from the body, is walkable. A
    // steep slope fails that test and stays a wall. Gives that ground's normal.
    private readonly bool Perched(Vector3 normal, Vector3 point, out Vector3 floorNormal)
    {
        var up = Settings.Up;
        floorNormal = default;
        if (Settings.MaxStepHeight <= 0f || Vector3.Dot(normal, up) < 0.05f)
            return false;
        var away = point - _start;
        away -= up * Vector3.Dot(away, up);
        if (away.LengthSquared() < 1e-8f)
            return false;
        var probe = point + Vector3.Normalize(away) * 0.05f + up * 0.05f;
        if (!Backend.CastRay(probe, up * -0.1f, Shape, out var ground) || !IsFloor(ground.Normal))
            return false;
        floorNormal = ground.Normal;
        return true;
    }

    private SurfaceKind Classify(Vector3 normal, Vector3 point, int slot, bool report)
    {
        SurfaceKind kind;
        if (!IsFloor(normal) && Perched(normal, point, out var perch))
            normal = perch;
        if (IsFloor(normal))
        {
            kind = SurfaceKind.Floor;
            State.OnFloor = true;
            State.FloorNormal = normal;
            State.FloorPoint = point;
            State.Floor = new BodyRef3D(slot, Backend.BodyOf(slot));
        }
        else if (IsWithinFloorAngle(Vector3.Dot(normal, -Settings.Up)))
        {
            kind = SurfaceKind.Ceiling;
            State.OnCeiling = true;
        }
        else
        {
            kind = SurfaceKind.Wall;
            State.OnWall = true;
            State.WallNormal = normal;
        }

        // Remove the velocity going into the surface.
        var into = Vector3.Dot(Velocity, normal);
        if (into < 0)
            Velocity -= normal * into;

        if (report && CollisionCount < Collisions.Length)
            Collisions[CollisionCount++] = new KinematicCollision3D(point, normal, Backend.NodeOf(slot)) { Entity = Backend.EntityOf(slot) };
        return kind;
    }
}

/// <summary>Something closer to a character than its margin, found while recovering.</summary>
internal struct CharacterContact3D
{
    public Vector3 Normal;
    public Vector3 Point;
    public int Slot;
}
