namespace MainframeEngine.Ecs;

/// <summary>
/// One way that the bodies of a joint can move against each other: how far, and what drives it. For a <see cref="BodyJoint3D"/> in metres or
/// radians, for a <see cref="BodyJoint2D"/> in pixels or radians, from where they were when the joint was made.
/// </summary>
public struct JointAxis
{
    /// <summary>Free, between <see cref="Lower"/> and <see cref="Upper"/>, or held at 0.</summary>
    public JointAxisMode Mode;

    /// <summary>The lowest it goes when it is <see cref="JointAxisMode.Limited"/>.</summary>
    public float Lower;

    /// <summary>The highest it goes when it is <see cref="JointAxisMode.Limited"/>.</summary>
    public float Upper;

    /// <summary>The speed a motor turns or pushes it with, per second.</summary>
    public float MotorSpeed;

    /// <summary>The most force or torque of the motor; 0 has none. Keep it finite: a boundless one drives through the limits.</summary>
    public float MotorMax;

    /// <summary>Where a spring pulls it to.</summary>
    public float SpringTarget;

    /// <summary>How stiff the spring is, in Hz; 0 has none.</summary>
    public float SpringFrequency;

    /// <summary>How soon the spring comes to rest: 0 swings forever, 1 does not overshoot.</summary>
    public float SpringDamping = 0.5f;

    /// <summary>One that moves freely.</summary>
    public JointAxis()
    {
    }

    /// <summary>One that is held where it is.</summary>
    public static JointAxis Locked => new() { Mode = JointAxisMode.Locked };

    /// <summary>One that moves between two limits.</summary>
    /// <param name="lower">The lowest.</param>
    /// <param name="upper">The highest.</param>
    public static JointAxis Between(float lower, float upper) => new() { Mode = JointAxisMode.Limited, Lower = lower, Upper = upper };

    /// <summary>With a motor.</summary>
    /// <param name="speed"><see cref="MotorSpeed"/>.</param>
    /// <param name="max"><see cref="MotorMax"/>.</param>
    public readonly JointAxis WithMotor(float speed, float max) => this with { MotorSpeed = speed, MotorMax = max };

    /// <summary>With a spring.</summary>
    /// <param name="frequency"><see cref="SpringFrequency"/>.</param>
    /// <param name="damping"><see cref="SpringDamping"/>.</param>
    /// <param name="target"><see cref="SpringTarget"/>.</param>
    public readonly JointAxis WithSpring(float frequency, float damping = 0.5f, float target = 0f) =>
        this with { SpringTarget = target, SpringFrequency = frequency, SpringDamping = damping };
}

/// <summary>
/// Beside a <see cref="BodyJoint3D"/> or <see cref="BodyJoint2D"/>: how it is after each fixed step. Give it to the joints that a system asks about.
/// </summary>
[Component(Computed = true)]
public struct JointState
{
    /// <summary>It holds its bodies: both are there, it is enabled and it did not break.</summary>
    public bool Holds;

    /// <summary>
    /// The angle of a hinge or a 2D pin, how far a cone swings (radians), the place of a slider, a groove or a wheel on its axis, or the length of a
    /// distance joint or a 2D spring (metres in 3D, pixels in 2D). 0 for others.
    /// </summary>
    public float Value;

    /// <summary>The force it applied (N, in 2D kg·px/s²). For one that broke, what broke it.</summary>
    public float Force;

    /// <summary>The torque it applied (N·m, in 2D kg·px²/s²). For one that broke, what broke it.</summary>
    public float Torque;

    /// <summary>How far apart its two anchors are.</summary>
    public float Separation;
}

/// <summary>An event (docs/engine/ecs.md#events): a joint was pulled harder than it holds, and let go. Its component is <c>Broken</c> from now on.</summary>
/// <param name="Joint">The entity with the <see cref="BodyJoint3D"/> or <see cref="BodyJoint2D"/>.</param>
/// <param name="Force">The force that it applied.</param>
/// <param name="Torque">The torque that it applied.</param>
public readonly record struct JointBroke(Entity Joint, float Force, float Torque);
