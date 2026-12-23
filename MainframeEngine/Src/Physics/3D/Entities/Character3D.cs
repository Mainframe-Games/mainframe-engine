using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Moves an entity with collision response, by the rules and defaults of <see cref="CharacterBody3D"/> (docs/physics/physics.md#characters-of-entities). The
/// entity needs a kinematic <see cref="Body3D"/>, a <see cref="Collider3D"/> with a convex shape and a <see cref="BodyVelocity3D"/>. Systems write the velocity in
/// <see cref="Schedule.FixedUpdate"/>, gravity included; the step that follows moves the entity by it, takes out of it what goes into a surface, and
/// says here what the entity touches. <c>default</c> does not work: start from <c>new Character3D()</c>.
/// </summary>
[Component]
public struct Character3D()
{
    /// <summary>Away from the ground, of length 1.</summary>
    public Vector3 Up = Vector3.UnitY;

    /// <summary>The steepest slope that is still floor, in radians.</summary>
    public float FloorMaxAngle = MathF.PI / 4f;

    /// <summary>On the floor and not moving up, it is pulled down onto floor up to this far below (m), over edges and down slopes. 0 never does.</summary>
    public float FloorSnapLength = 0.1f;

    /// <summary>It steps up to this high (m) onto a kerb or a stair, and down as far. 0 never does.</summary>
    public float MaxStepHeight;

    /// <summary>The gap (m) it keeps from what it touches.</summary>
    public float SafeMargin = 0.01f;

    /// <summary>How often it may slide along something in a step.</summary>
    public int MaxSlides = 4;

    /// <summary>The layers of floors that take it along when they move.</summary>
    public uint PlatformFloorLayers = CollisionLayers.All;

    /// <summary>What it keeps of a platform's velocity when it leaves it.</summary>
    public PlatformOnLeave PlatformOnLeave;

    /// <summary>It does not slide down a slope while it stands still.</summary>
    public bool FloorStopOnSlope = true;

    internal CharacterContactState3D State;

    /// <summary>It stood on floor after the last step.</summary>
    public readonly bool OnFloor => State.OnFloor;

    /// <summary>It touched a wall in the last step.</summary>
    public readonly bool OnWall => State.OnWall;

    /// <summary>It touched a ceiling in the last step.</summary>
    public readonly bool OnCeiling => State.OnCeiling;

    /// <summary>Of the floor it stands on; zero without one.</summary>
    public readonly Vector3 FloorNormal => State.FloorNormal;

    /// <summary>Of the wall it touched; zero without one.</summary>
    public readonly Vector3 WallNormal => State.WallNormal;

    /// <summary>How fast the floor under it moves; after it left one, how fast that moved then.</summary>
    public readonly Vector3 PlatformVelocity => State.PlatformVelocity;

    /// <summary>The entity it stands on; null when that is a node's body, or nothing.</summary>
    public Entity Floor { readonly get; internal set; }
}
