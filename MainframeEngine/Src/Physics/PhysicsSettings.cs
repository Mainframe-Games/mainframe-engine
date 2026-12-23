using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Project settings of the 3D physics server (<see cref="PhysicsServer3D"/>, Jitter2). Read when a physics space is
/// created; set them before nodes enter the tree (<see cref="EngineOptions.Physics3D"/>).
/// </summary>
public sealed class PhysicsSettings3D
{
    /// <summary>Gravity in m/s² (default 9.81 down, −Y).</summary>
    public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);

    /// <summary>Jitter2 sub-steps per fixed step (1 = no sub-stepping).</summary>
    public int SubstepCount
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 1;

    /// <summary>Constraint solver iterations per sub-step (Jitter2 default 6).</summary>
    public int SolverIterations
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 6;

    /// <summary>Velocity relaxation iterations per sub-step (Jitter2 default 4).</summary>
    public int RelaxationIterations
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 4;

    /// <summary>Lets resting bodies sleep (deactivate) until something wakes them.</summary>
    public bool AllowDeactivation { get; set; } = true;

    /// <summary>Steps on Jitter2's worker pool (faster for large worlds).</summary>
    public bool MultiThreaded { get; set; } = true;

    /// <summary>
    /// Use Jitter2's island-based deterministic solver instead of the (faster) regular one, so the same build on the same
    /// machine produces identical results run to run — for golden-image tests and replays. It is not a cross-platform
    /// lockstep guarantee (ADR 0020). Read when a space is created.
    /// </summary>
    public bool Deterministic { get; set; }

    /// <summary>
    /// Runs 3D physics on Jolt instead of Jitter2 (ADR 0313), while 2.0 has both: the environment variable
    /// <c>MAINFRAME_PHYSICS=jolt</c>. It goes when Jitter2 does.
    /// </summary>
    internal bool UsesJolt { get; set; } = string.Equals(Environment.GetEnvironmentVariable("MAINFRAME_PHYSICS"), "jolt", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Project settings of the 2D physics server (<see cref="PhysicsServer2D"/>, Box2D.NET). 2D nodes work in pixels; the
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
