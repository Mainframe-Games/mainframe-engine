using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Project settings of the 3D physics server (<see cref="PhysicsServer3D"/>, Jolt). Read when a physics space is
/// created; set them before the first fixed step (<see cref="EngineOptions.Physics3D"/>).
/// </summary>
public sealed class PhysicsSettings3D
{
    /// <summary>Gravity in m/s² (default 9.81 down, −Y).</summary>
    public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);

    /// <summary>
    /// Collision steps per fixed step (default 1). More of them hold fast bodies, stacks and strong joints better; each costs a whole step.
    /// </summary>
    public int SubstepCount
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1;

    /// <summary>Velocity steps of the contact and joint solver per collision step (default 10).</summary>
    public int VelocitySteps
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 10;

    /// <summary>
    /// Position steps of the solver per collision step (default 2): they push bodies out of each other and joints back together. Bodies with joints
    /// always get at least 10.
    /// </summary>
    public int PositionSteps
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 2;

    /// <summary>Lets resting bodies sleep (deactivate) until something wakes them.</summary>
    public bool AllowDeactivation { get; set; } = true;

    /// <summary>
    /// How far, in metres along an axis, the player may be from where the simulation counts from before it counts from the player's place (default 2,048), see
    /// <see cref="PhysicsSpace3D.Origin"/>. 0 leaves it at the origin of the world.
    /// </summary>
    public float OriginReach
    {
        get;
        set
        {
            if (!(value >= 0f))
                throw new ArgumentOutOfRangeException(nameof(value), value, "OriginReach must not be negative.");
            field = value;
        }
    } = 2048f;

    /// <summary>The most job workers a step may use; the results do not depend on it. For tests and measurements.</summary>
    internal int MaxWorkers { get; set; } = int.MaxValue;
}

/// <summary>
/// Project settings of the 2D physics server (<see cref="PhysicsServer2D"/>, Box2D.NET). 2D works in pixels; the
/// server converts to Box2D's metres with <see cref="PixelsPerMeter"/> at its boundary.
/// </summary>
public sealed class PhysicsSettings2D
{
    /// <summary>Gravity in px/s² (default 980 down, +Y: 9.8 m/s² at 100 px/m). 2D space is Y-down, as in Godot.</summary>
    public Vector2 Gravity { get; set; } = new(0, 980f);

    /// <summary>
    /// Pixels per metre (default 100). Box2D is tuned for objects of 0.1–10 m, so a 100 px crate is 1 m inside
    /// the solver.
    /// </summary>
    public float PixelsPerMeter
    {
        get;
        set
        {
            if (!(value > 0) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "PixelsPerMeter must be positive and finite.");
            field = value;
        }
    } = 100f;

    /// <summary>Box2D sub-steps per fixed step (Box2D recommends 4).</summary>
    public int SubstepCount
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 4;

    /// <summary>Lets resting bodies sleep.</summary>
    public bool AllowSleep { get; set; } = true;

    /// <summary>Continuous collision against static geometry for dynamic bodies (Box2D default on).</summary>
    public bool EnableContinuous { get; set; } = true;
}
