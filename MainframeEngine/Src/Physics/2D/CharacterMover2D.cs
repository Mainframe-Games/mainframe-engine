using System.Numerics;
using Box2D.NET;

namespace MainframeEngine;

/// <summary>How a character moves: the settings of a <see cref="CharacterBody2D"/> or <see cref="Ecs.Character2D"/>.</summary>
internal record struct CharacterSettings2D
{
    public Vector2 Up; // of length 1
    public float FloorMaxAngle;
    public float FloorSnapLength;
    public float SafeMargin;
    public float WallMinSlideAngle;
    public int MaxSlides;
    public uint PlatformFloorLayers;
    public PlatformOnLeave PlatformOnLeave;
    public CharacterMotionMode2D MotionMode;
    public bool FloorStopOnSlope;
}

/// <summary>What a character touched in its last move, and what it has to remember until the next.</summary>
internal struct CharacterContactState2D
{
    public Vector2 FloorNormal;
    public Vector2 WallNormal;
    public Vector2 PlatformVelocity;
    public B2BodyId Floor;    // the floor of this move
    public B2BodyId Platform; // the moving floor that carries it
    public bool OnFloor;
    public bool OnWall;
    public bool OnCeiling;
}

/// <summary>
/// Moves a character for one step with collision response: sweeps, slides, snaps to the floor and rides platforms, as
/// <see cref="CharacterBody2D"/> describes. It only reads the simulation, so many may run at the same time.
/// </summary>
internal ref struct CharacterMover2D
{
    private enum SurfaceKind
    {
        Floor,
        Wall,
        Ceiling,
    }

    public required PhysicsSpace2D Space;
    public required MovingShape2D Shape;
    public required CharacterSettings2D Settings;
    public required float Rotation;
    public required float Delta;

    /// <summary>On the job workers, inside a step: nodes are not asked for anything.</summary>
    public bool InStep;

    /// <summary>Where the hits go, up to its length; may be empty.</summary>
    public Span<KinematicCollision2D> Collisions;
    public int CollisionCount;

    /// <summary>Before and after.</summary>
    public Vector2 Position;
    public Vector2 Velocity;
    public CharacterContactState2D State;

    /// <summary>One step.</summary>
    public void Move()
    {
        CollisionCount = 0;
        if (Settings.MotionMode == CharacterMotionMode2D.Floating)
        {
            MoveFloating();
            return;
        }

        var wasOnFloor = State.OnFloor;
        var platform = PhysicsSpace2D.Exists(State.Platform) ? State.Platform : default;
        State.OnFloor = State.OnWall = State.OnCeiling = false;
        State.FloorNormal = State.WallNormal = Vector2.Zero;
        State.Platform = State.Floor = default;
        var margin = Settings.SafeMargin;
        var up = Settings.Up;
        var intent = Velocity;

        Span<CharacterContact2D> contacts = stackalloc CharacterContact2D[8];
        for (var pass = 0; pass < 4; pass++)
        {
            var found = Space.Recover(Shape, ref Position, Rotation, margin, contacts, out var pushed);
            for (var i = 0; i < found; i++)
                Classify(contacts[i].Normal, contacts[i].Point, contacts[i].Body, report: pass == 0);
            if (!pushed)
                break;
        }

        // Left a moving platform (jumped or walked off it): keep its velocity as PlatformOnLeave says (G13.5).
        if (platform != default && !State.OnFloor)
        {
            var carried = Space.Displacement(platform, Position, Delta, InStep) / Delta;
            Velocity += Settings.PlatformOnLeave switch
            {
                PlatformOnLeave.AddVelocity => carried,
                PlatformOnLeave.AddUpwardVelocity => up * MathF.Max(0f, Vector2.Dot(carried, up)),
                _ => Vector2.Zero,
            };
            State.PlatformVelocity = carried;
        }

        var horizontalIntent = intent - up * Vector2.Dot(intent, up);
        var standingStill = horizontalIntent.LengthSquared() < 1e-6f;
        var motion = Velocity * Delta;
        if (State.OnFloor && Settings.FloorStopOnSlope && standingStill && Vector2.Dot(intent, up) <= 0)
            motion = Vector2.Zero;

        for (var slide = 0; slide < Settings.MaxSlides && motion.LengthSquared() > 1e-8f; slide++)
        {
            // Cast a margin further than the motion: anything within the margin counts as touched (floor while resting).
            var length = motion.Length();
            var direction = motion / length;
            if (!Space.Cast(Shape, Position, Rotation, direction * (length + margin), out var hit))
            {
                Position += motion;
                break;
            }

            var travel = Math.Clamp(hit.Fraction * (length + margin) - margin, 0f, length);
            Position += direction * travel;
            if (hit.Normal == Vector2.Zero)
                break;

            var kind = Classify(hit.Normal, hit.Point, hit.Body, report: true);
            var remaining = direction * (length - travel);
            if (kind == SurfaceKind.Floor && Settings.FloorStopOnSlope && standingStill)
                break;

            remaining -= hit.Normal * Vector2.Dot(remaining, hit.Normal);
            motion = remaining;
        }

        if (wasOnFloor && !State.OnFloor && Settings.FloorSnapLength > 0 && Vector2.Dot(Velocity, up) <= 0)
        {
            var snapLength = Settings.FloorSnapLength + margin;
            if (Space.Cast(Shape, Position, Rotation, -up * snapLength, out var hit) && hit.Normal != Vector2.Zero && IsFloor(hit.Normal))
            {
                Position += -up * Math.Clamp(hit.Fraction * snapLength - margin, 0f, Settings.FloorSnapLength);
                Classify(hit.Normal, hit.Point, hit.Body, report: false);
            }
        }

        if (State.OnFloor && Vector2.Dot(intent, up) <= 0)
            Velocity -= up * Vector2.Dot(Velocity, up);

        // Ride a moving floor: move by where the platform takes this point in its coming step (exact for turntables).
        if (State.OnFloor && Space.Carries(State.Floor, Settings.PlatformFloorLayers))
        {
            var carry = Space.Displacement(State.Floor, Position, Delta, InStep);
            Position += carry;
            State.PlatformVelocity = carry / Delta;
            State.Platform = State.Floor;
        }
        else if (platform == default || State.OnFloor)
        {
            State.PlatformVelocity = Vector2.Zero;
        }
    }

    // Godot's _move_and_slide_floating: each iteration is a move_and_collide (recovery counts as a collision), every hit
    // is a wall, the first slide keeps the motion's remaining length, velocity itself is never changed.
    private void MoveFloating()
    {
        const float AngleThreshold = 0.01f;
        State.OnFloor = State.OnWall = State.OnCeiling = false;
        State.FloorNormal = State.WallNormal = Vector2.Zero;
        State.Floor = default;
        var margin = Settings.SafeMargin;
        var motion = Velocity * Delta;
        var minSlide = Settings.WallMinSlideAngle;
        Span<CharacterContact2D> contacts = stackalloc CharacterContact2D[8];
        var firstSlide = true;
        for (var iteration = 0; iteration < Settings.MaxSlides; iteration++)
        {
            var collided = false;
            var normal = Vector2.Zero;
            var point = Position;
            var body = default(B2BodyId);
            if (Space.Recover(Shape, ref Position, Rotation, margin, contacts, out _) > 0)
            {
                collided = true;
                (normal, point, body) = (contacts[0].Normal, contacts[0].Point, contacts[0].Body);
            }

            var length = motion.Length();
            var travel = Vector2.Zero;
            if (length > 1e-8f)
            {
                var direction = motion / length;
                if (Space.Cast(Shape, Position, Rotation, direction * (length + margin), out var hit) && hit.Normal != Vector2.Zero)
                {
                    travel = direction * Math.Clamp(hit.Fraction * (length + margin) - margin, 0f, length);
                    collided = true;
                    (normal, point, body) = (hit.Normal, hit.Point, hit.Body);
                }
                else
                {
                    travel = motion;
                }
            }

            Position += travel;
            if (collided)
            {
                State.OnWall = true;
                State.WallNormal = normal;
                Report(normal, point, body);
                var remainder = motion - travel;
                if (remainder.LengthSquared() < 1e-10f)
                    break;

                var head = Velocity.LengthSquared() > 0 ? Vector2.Normalize(-Velocity) : Vector2.Zero;
                if (minSlide != 0 && MathF.Acos(Math.Clamp(Vector2.Dot(normal, head), -1f, 1f)) < minSlide + AngleThreshold)
                    motion = Vector2.Zero;
                else if (firstSlide)
                {
                    var slide = remainder - normal * Vector2.Dot(remainder, normal);
                    motion = slide.LengthSquared() > 0 ? Vector2.Normalize(slide) * (motion.Length() - travel.Length()) : Vector2.Zero;
                }
                else
                {
                    motion = remainder - normal * Vector2.Dot(remainder, normal);
                }

                if (Vector2.Dot(motion, Velocity) <= 0)
                    motion = Vector2.Zero;
            }

            if (!collided || motion.LengthSquared() < 1e-10f)
                break;
            firstSlide = false;
        }
    }

    private readonly bool IsFloor(Vector2 normal) => IsWithinFloorAngle(Vector2.Dot(normal, Settings.Up));

    private readonly bool IsWithinFloorAngle(float cosine) => MathF.Acos(Math.Clamp(cosine, -1f, 1f)) <= Settings.FloorMaxAngle + 0.001f;

    private SurfaceKind Classify(Vector2 normal, Vector2 point, B2BodyId body, bool report)
    {
        SurfaceKind kind;
        if (IsFloor(normal))
        {
            kind = SurfaceKind.Floor;
            State.OnFloor = true;
            State.FloorNormal = normal;
            State.Floor = body;
        }
        else if (IsWithinFloorAngle(Vector2.Dot(normal, -Settings.Up)))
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
        var into = Vector2.Dot(Velocity, normal);
        if (into < 0)
            Velocity -= normal * into;

        if (report)
            Report(normal, point, body);
        return kind;
    }

    private void Report(Vector2 normal, Vector2 point, B2BodyId body)
    {
        if (CollisionCount < Collisions.Length)
            Collisions[CollisionCount++] = new KinematicCollision2D(point, normal, PhysicsSpace2D.NodeOf(body)) { Entity = Space.EntityOf(body) };
    }
}

/// <summary>The shapes of a body that asks what is around it, not counting itself.</summary>
internal readonly ref struct MovingShape2D(ReadOnlySpan<ShapeGeometry2D> shapes, B2BodyId body, uint mask)
{
    public readonly ReadOnlySpan<ShapeGeometry2D> Shapes = shapes;
    public readonly B2BodyId Body = body;
    public readonly uint Mask = mask;
}

/// <summary>Something closer to a character than its margin, found while recovering.</summary>
internal struct CharacterContact2D
{
    public Vector2 Normal;
    public Vector2 Point;
    public B2BodyId Body;
}

/// <summary>The first thing a moved shape touches.</summary>
internal struct BodyCastHit2D
{
    public float Fraction;
    public Vector2 Point;
    public Vector2 Normal;
    public B2BodyId Body;
}
