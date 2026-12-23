using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Moves an entity with collision response, by the rules and defaults of <see cref="CharacterBody2D"/> (docs/physics/physics.md#characters-of-entities). The
/// entity needs a kinematic <see cref="Body2D"/>, a <see cref="Collider2D"/> with a convex shape and a <see cref="BodyVelocity2D"/>. Systems write the velocity in
/// <see cref="Schedule.FixedUpdate"/>, gravity included; the step that follows moves the entity by it, takes out of it what goes into a surface, and
/// says here what the entity touches. <c>default</c> does not work: start from <c>new Character2D()</c>.
/// </summary>
[Component]
public struct Character2D()
{
    /// <summary>Away from the ground, of length 1; Y points down in 2D.</summary>
    public Vector2 Up = -Vector2.UnitY;

    /// <summary>The steepest slope that is still floor, in radians.</summary>
    public float FloorMaxAngle = MathF.PI / 4f;

    /// <summary>On the floor and not moving up, it is pulled down onto floor up to this far below (px), over edges and down slopes. 0 never does.</summary>
    public float FloorSnapLength = 1f;

    /// <summary>The gap (px) it keeps from what it touches.</summary>
    public float SafeMargin = 1f;

    /// <summary>How often it may slide along something in a step.</summary>
    public int MaxSlides = 4;

    /// <summary>The layers of floors that take it along when they move.</summary>
    public uint PlatformFloorLayers = CollisionLayers.All;

    /// <summary>Floating: a surface it meets closer to head-on than this, in radians, stops it.</summary>
    public float WallMinSlideAngle = MathF.PI / 12f;

    /// <summary>What it keeps of a platform's velocity when it leaves it.</summary>
    public PlatformOnLeave PlatformOnLeave;

    /// <summary>Whether there is a floor (side view), or every surface is a wall (top view).</summary>
    public CharacterMotionMode2D MotionMode;

    /// <summary>It does not slide down a slope while it stands still.</summary>
    public bool FloorStopOnSlope = true;

    internal CharacterContactState2D State;

    /// <summary>It stood on floor after the last step.</summary>
    public readonly bool OnFloor => State.OnFloor;

    /// <summary>It touched a wall in the last step.</summary>
    public readonly bool OnWall => State.OnWall;

    /// <summary>It touched a ceiling in the last step.</summary>
    public readonly bool OnCeiling => State.OnCeiling;

    /// <summary>Of the floor it stands on; zero without one.</summary>
    public readonly Vector2 FloorNormal => State.FloorNormal;

    /// <summary>Of the wall it touched; zero without one.</summary>
    public readonly Vector2 WallNormal => State.WallNormal;

    /// <summary>How fast the floor under it moves; after it left one, how fast that moved then.</summary>
    public readonly Vector2 PlatformVelocity => State.PlatformVelocity;

    /// <summary>The entity it stands on; null when that is a node's body, or nothing.</summary>
    public Entity Floor { readonly get; internal set; }
}
