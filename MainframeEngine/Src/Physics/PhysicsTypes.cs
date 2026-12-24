namespace MainframeEngine;

/// <summary>Axes a body may not move or rotate along (world space). 2D bodies use LinearX/LinearY/AngularZ.</summary>
[Flags]
public enum AxisLock
{
    None = 0,
    LinearX = 1,
    LinearY = 2,
    LinearZ = 4,
    AngularX = 8,
    AngularY = 16,
    AngularZ = 32,
}

/// <summary>Collision layer/mask helpers (Godot semantics, ADR 0021).</summary>
public static class CollisionLayers
{
    /// <summary>Layer 1, the default layer and mask of every body.</summary>
    public const uint Default = 1;

    /// <summary>Every layer.</summary>
    public const uint All = uint.MaxValue;

    /// <summary>
    /// Whether two bodies collide: <c>(A.layer &amp; B.mask) != 0 || (B.layer &amp; A.mask) != 0</c> —
    /// either one scanning the other's layer is enough. A trigger notices a body when <c>(trigger.mask &amp; body.layer) != 0</c>.
    /// </summary>
    public static bool ShouldCollide(uint layerA, uint maskA, uint layerB, uint maskB) =>
        (layerA & maskB) != 0 || (layerB & maskA) != 0;

    /// <summary>The bit for layer <paramref name="layerNumber"/> (1..32, as numbered in the editor).</summary>
    public static uint Layer(int layerNumber)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(layerNumber, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(layerNumber, 32);
        return 1u << (layerNumber - 1);
    }
}

/// <summary>
/// What a character keeps of the platform's velocity when it leaves it (Godot's <c>platform_on_leave</c>,
/// G13.5): a jump off a rising lift goes higher, a step off a conveyor keeps going.
/// </summary>
public enum PlatformOnLeave : byte
{
    /// <summary>Add the platform's velocity to the character's.</summary>
    AddVelocity,

    /// <summary>Add only the platform's upward velocity (against gravity, along the character's <c>Up</c>).</summary>
    AddUpwardVelocity,

    /// <summary>Keep the velocity as it is.</summary>
    DoNothing,
}

/// <summary>How a joint treats one axis (<see cref="Ecs.JointAxis.Mode"/>).</summary>
public enum JointAxisMode
{
    /// <summary>The axis moves freely (a motor or spring may still drive it).</summary>
    Free,

    /// <summary>The axis moves between its lower and upper limits.</summary>
    Limited,

    /// <summary>The axis keeps its authored offset (0).</summary>
    Locked,
}
