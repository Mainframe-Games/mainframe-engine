using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>A collision reported by <see cref="CharacterBody2D.MoveAndSlide"/>.</summary>
/// <param name="Position">Contact point (world pixels).</param>
/// <param name="Normal">Surface normal at the contact, pointing towards the character.</param>
/// <param name="Collider">
/// The body hit: a collision object, or a <see cref="TileMapLayer"/> (Godot's <c>get_collider</c>); null for the body of an entity.
/// </param>
public readonly record struct KinematicCollision2D(Vector2 Position, Vector2 Normal, Node2D? Collider)
{
    /// <summary>The entity whose <see cref="Body2D"/> was hit; null for the body of a node.</summary>
    public Entity Entity { get; init; }

    /// <summary>Angle in radians between the normal and <paramref name="up"/>.</summary>
    public float GetAngle(Vector2 up) => MathF.Acos(Math.Clamp(Vector2.Dot(Normal, Vector2.Normalize(up)), -1f, 1f));
}

/// <summary>How <see cref="CharacterBody2D.MoveAndSlide"/> treats surfaces (Godot's <c>motion_mode</c>).</summary>
public enum CharacterMotionMode2D : byte
{
    /// <summary>Floors, walls and ceilings against <see cref="CharacterBody2D.UpDirection"/> (side-on games).</summary>
    Grounded,

    /// <summary>Every surface is a wall and velocity is kept (top-down games): Godot's <c>_move_and_slide_floating</c>.</summary>
    Floating,
}

/// <summary>
/// A 2D body moved by code with collision response (Godot's <c>CharacterBody2D</c>), in pixels. The same
/// <see cref="MoveAndSlide"/> algorithm as <see cref="CharacterBody3D"/>: recover to <see cref="SafeMargin"/>, sweep and
/// slide (Box2D shape casts), classify floor/wall/ceiling against <see cref="UpDirection"/> (−Y: 2D space is Y-down, as in Godot),
/// snap to the floor.
/// </summary>
[EditorIcon("run")]
public class CharacterBody2D : PhysicsBody2D
{
    private const int MaxReportedCollisions = 16;

    private readonly KinematicCollision2D[] _collisions = new KinematicCollision2D[MaxReportedCollisions];
    private int _collisionCount;
    private Vector2 _upDirection = -Vector2.UnitY;
    private float _floorMaxAngle = MathF.PI / 4;
    private CharacterContactState2D _state;
    private Vector2 _lastMotion;
    private Vector2 _realVelocity;

    /// <summary>Grounded (default) or floating, as Godot's <c>motion_mode</c>.</summary>
    [Export]
    public CharacterMotionMode2D MotionMode { get; set; }

    /// <summary>Floating mode: hits closer than this to head-on stop the motion instead of sliding (Godot's 15°).</summary>
    [Export(Range = "0,180,0.1")]
    public float WallMinSlideAngleDegrees { get; set; } = 15f;

    /// <summary>Velocity in px/s used (and updated) by <see cref="MoveAndSlide"/>.</summary>
    [Export]
    public Vector2 Velocity { get; set; }

    /// <summary>"Up" for floor/ceiling classification (normalized on set; default −Y, screen up).</summary>
    [Export]
    public Vector2 UpDirection
    {
        get => _upDirection;
        set
        {
            if (value.LengthSquared() < 1e-12f)
                throw new ArgumentException("UpDirection must not be zero.", nameof(value));
            _upDirection = Vector2.Normalize(value);
        }
    }

    [Export(Range = "0,180,0.1")]
    public float FloorMaxAngleDegrees
    {
        get => float.RadiansToDegrees(_floorMaxAngle);
        set => _floorMaxAngle = float.DegreesToRadians(Math.Clamp(value, 0f, 180f));
    }

    public float FloorMaxAngle
    {
        get => _floorMaxAngle;
        set => _floorMaxAngle = Math.Clamp(value, 0f, MathF.PI);
    }

    /// <summary>Snap distance (px) down onto the floor while walking (0 disables).</summary>
    [Export(Range = "0,100,0.1")]
    public float FloorSnapLength { get; set; } = 1f;

    [Export]
    public bool FloorStopOnSlope { get; set; } = true;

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

    /// <summary>Gap (px) kept between the body and what it touches; anything closer counts as touching.</summary>
    [Export(Range = "0.01,10,0.01")]
    public float SafeMargin
    {
        get;
        set
        {
            if (!(value > 0))
                throw new ArgumentOutOfRangeException(nameof(value), value, "SafeMargin must be positive.");
            field = value;
        }
    } = 1f;

    /// <summary>What <see cref="Velocity"/> keeps of the platform's velocity when the body leaves it (G13.5).</summary>
    [Export]
    public PlatformOnLeave PlatformOnLeave { get; set; } = PlatformOnLeave.AddVelocity;

    /// <summary>The collision layers of the floors that carry the body when they move (all by default).</summary>
    [Export(Flags = true)]
    public uint PlatformFloorLayers { get; set; } = uint.MaxValue;

    internal override PhysicsBodyKind Kind => PhysicsBodyKind.Character;

    /// <summary>The velocity of the moving floor under the body in the last <see cref="MoveAndSlide"/> (zero when none).</summary>
    public Vector2 GetPlatformVelocity() => _state.PlatformVelocity;

    public bool IsOnFloor() => _state.OnFloor;

    public bool IsOnFloorOnly() => _state.OnFloor && !_state.OnWall && !_state.OnCeiling;

    public bool IsOnWall() => _state.OnWall;

    public bool IsOnWallOnly() => _state.OnWall && !_state.OnFloor && !_state.OnCeiling;

    public bool IsOnCeiling() => _state.OnCeiling;

    public bool IsOnCeilingOnly() => _state.OnCeiling && !_state.OnFloor && !_state.OnWall;

    public Vector2 GetFloorNormal() => _state.FloorNormal;

    public Vector2 GetWallNormal() => _state.WallNormal;

    public int GetSlideCollisionCount() => _collisionCount;

    public KinematicCollision2D GetSlideCollision(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, _collisionCount);
        return _collisions[index];
    }

    public KinematicCollision2D? GetLastSlideCollision() => _collisionCount > 0 ? _collisions[_collisionCount - 1] : null;

    public Vector2 GetPositionDelta() => _lastMotion;

    public Vector2 GetRealVelocity() => _realVelocity;

    /// <summary>
    /// Moves the body by <see cref="Velocity"/> × the physics step, sliding along collisions; see
    /// <see cref="CharacterBody3D.MoveAndSlide"/>. Returns true if it collided.
    /// </summary>
    public bool MoveAndSlide()
    {
        if (Record is not { } record || Tree is not { } tree)
            return false;

        var space = record.Space;
        space.FlushForQuery();
        var global = GlobalTransform;
        var start = global.Origin;
        var delta = tree.PhysicsDeltaTime; // game time: scaled by TimeScale, like the step it runs in
        var mover = new CharacterMover2D
        {
            Space = space,
            Shape = new MovingShape2D(CollectionsMarshal.AsSpan(record.Geometry), record.Body, record.Mask),
            Settings = new CharacterSettings2D
            {
                Up = _upDirection,
                FloorMaxAngle = _floorMaxAngle,
                FloorSnapLength = FloorSnapLength,
                SafeMargin = SafeMargin,
                WallMinSlideAngle = float.DegreesToRadians(WallMinSlideAngleDegrees),
                MaxSlides = MaxSlides,
                PlatformFloorLayers = PlatformFloorLayers,
                PlatformOnLeave = PlatformOnLeave,
                MotionMode = MotionMode,
                FloorStopOnSlope = FloorStopOnSlope,
            },
            Rotation = global.Rotation,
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
        _lastMotion = mover.Position - start;
        _realVelocity = _lastMotion / delta;
        if (_lastMotion != Vector2.Zero)
            GlobalPosition = mover.Position;
        return _collisionCount > 0;
    }
}
