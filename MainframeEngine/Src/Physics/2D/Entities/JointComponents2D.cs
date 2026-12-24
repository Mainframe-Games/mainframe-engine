using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>How a <see cref="BodyJoint2D"/> holds two bodies.</summary>
public enum JointKind2D : byte
{
    /// <summary>At one point, turning about it. <see cref="BodyJoint2D.Axis"/> is the angle.</summary>
    Pin,

    /// <summary>
    /// A spring from the joint to <see cref="BodyJoint2D.AnchorB"/>. It pulls to the <see cref="JointAxis.SpringTarget"/> of <see cref="BodyJoint2D.Axis"/> and gets no longer than
    /// its <see cref="JointAxis.Upper"/>; 0 is the length at the start for both.
    /// </summary>
    Spring,

    /// <summary>Moving along the joint's X axis without turning. <see cref="BodyJoint2D.Axis"/> is the distance.</summary>
    Slider,

    /// <summary>
    /// The second body's <see cref="BodyJoint2D.AnchorB"/> slides in a groove of the first, from the joint along its Y axis, and turns freely. The <see cref="JointAxis.Upper"/>
    /// of <see cref="BodyJoint2D.Axis"/> is the length of the groove.
    /// </summary>
    Groove,

    /// <summary>Not at all against each other, or with the give of a <see cref="JointPull2D"/> beside it.</summary>
    Weld,

    /// <summary>
    /// The second body is a wheel: it turns freely and moves along the joint's X axis. The limits and the spring of <see cref="BodyJoint2D.Axis"/> are its suspension, the motor
    /// turns it (rad/s, kg·px²/s²).
    /// </summary>
    Wheel,

    /// <summary>A <see cref="JointPull2D"/> beside it pulls the second body to its place on the first.</summary>
    Pull,
}

/// <summary>
/// Joins the bodies of two entities (docs/physics/physics-joints.md#joints-of-entities), on an entity of its own whose <see cref="LocalTransform2D"/> is where.
/// The place counts when the joint is made: at the first step with both bodies there, or a new <see cref="A"/>, <see cref="B"/> or <see cref="AnchorB"/>.
/// Everything can be changed at any time.
/// </summary>
/// <param name="a">The first body; <c>default</c> is the world.</param>
/// <param name="b">The second body; <c>default</c> is the world.</param>
/// <param name="kind">How it holds them.</param>
[Component]
public struct BodyJoint2D(Entity a, Entity b, JointKind2D kind = JointKind2D.Pin) : IEntityReferences
{
    /// <summary>The first body; null is the world.</summary>
    public Entity A = a;

    /// <summary>The second body; null is the world.</summary>
    public Entity B = b;

    /// <summary>The angle of a pin, the length of a spring, the distance of a slider, the groove, or the suspension of a wheel.</summary>
    public JointAxis Axis = new();

    /// <summary>Where a spring or a groove holds <see cref="B"/>, from the joint.</summary>
    public Vector2 AnchorB;

    /// <summary>How firmly it holds, in Hz: a lower one gives way more.</summary>
    public float Stiffness = 60f;

    /// <summary>How soon it comes to rest when it was pulled apart.</summary>
    public float Damping = 2f;

    /// <summary>It breaks when it takes more force than this (kg·px/s²); 0 is never.</summary>
    public float BreakForce;

    /// <summary>It breaks when it takes more torque than this (kg·px²/s²); 0 is never.</summary>
    public float BreakTorque;

    internal int Slot; // in EntityJoints2D, from 1

    /// <summary>How it holds them.</summary>
    public JointKind2D Kind = kind;

    /// <summary>Its two bodies can touch each other.</summary>
    public bool BodiesCollide;

    /// <summary>False lets go until it is true again. The bodies are then pulled to where they were joined.</summary>
    public bool Enabled = true;

    /// <summary>It broke (<see cref="JointBroke"/>). Set it to false to join the bodies again, where they and the joint are now.</summary>
    public bool Broken;

    /// <summary>A pin that joins nothing yet.</summary>
    public BodyJoint2D()
        : this(default, default)
    {
    }

    /// <summary>What <paramref name="node"/> is, between no bodies.</summary>
    /// <param name="node">One of the engine's joints.</param>
    /// <exception cref="ArgumentException">It is of a type without a counterpart.</exception>
    public static BodyJoint2D From(Joint2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var joint = new BodyJoint2D
        {
            Enabled = node.Enabled,
            BodiesCollide = !node.DisableCollision,
            Stiffness = node.ConstraintHertz,
            Damping = node.ConstraintDampingRatio,
            BreakForce = node.BreakForce,
            BreakTorque = node.BreakTorque,
        };
        switch (node)
        {
            case PinJoint2D pin:
                joint.Axis = BodyJoint3D.AxisOf(pin.AngularLimitEnabled, pin.AngularLimitLower, pin.AngularLimitUpper, pin.MotorEnabled, pin.MotorTargetVelocity, pin.MotorMaxTorque,
                    pin.SpringEnabled, pin.SpringTargetAngle, pin.SpringHertz, pin.SpringDampingRatio);
                break;
            case DampedSpringJoint2D spring:
                (joint.Kind, joint.AnchorB) = (JointKind2D.Spring, new Vector2(0f, spring.Length));
                joint.Axis = JointAxis.Between(0f, spring.Length).WithSpring(spring.SpringHertz, spring.SpringDampingRatio, spring.RestLength);
                break;
            case SliderJoint2D slider:
                joint.Kind = JointKind2D.Slider;
                joint.Axis = BodyJoint3D.AxisOf(slider.UseLimit, slider.LowerTranslation, slider.UpperTranslation, slider.MotorEnabled, slider.MotorTargetVelocity, slider.MotorMaxForce,
                    slider.SpringEnabled, slider.SpringTargetTranslation, slider.SpringHertz, slider.SpringDampingRatio);
                break;
            case GrooveJoint2D groove:
                (joint.Kind, joint.AnchorB) = (JointKind2D.Groove, new Vector2(0f, MathF.Min(groove.InitialOffset, groove.Length)));
                joint.Axis = JointAxis.Between(0f, groove.Length);
                break;
            case WeldJoint2D:
                joint.Kind = JointKind2D.Weld;
                break;
            case WheelJoint2D wheel:
                joint.Kind = JointKind2D.Wheel;
                joint.Axis = BodyJoint3D.AxisOf(wheel.UseLimit, wheel.LowerTranslation, wheel.UpperTranslation, wheel.MotorEnabled, wheel.MotorTargetVelocity, wheel.MotorMaxTorque,
                    wheel.SpringEnabled, 0f, wheel.SpringHertz, wheel.SpringDampingRatio);
                break;
            case MotorJoint2D:
                joint.Kind = JointKind2D.Pull;
                break;
            default:
                throw new ArgumentException($"{node.GetType().Name} has no counterpart.", nameof(node));
        }

        return joint;
    }

    /// <inheritdoc />
    public void VisitEntities(EntityVisitor visitor)
    {
        visitor.Visit(ref A);
        visitor.Visit(ref B);
    }
}

/// <summary>
/// Beside a <see cref="BodyJoint2D"/> of <see cref="JointKind2D.Pull"/>: springs that pull the second body to a place on the first, and a drag to a speed against it.
/// With a <see cref="VelocityMaxForce"/> and no springs it is the friction of a floor seen from above. A <see cref="JointKind2D.Weld"/> takes the
/// frequencies and dampings, and holds firmly without.
/// </summary>
[Component]
public struct JointPull2D
{
    /// <summary>Where the second body goes, from where it was joined, along the joint's axes (px).</summary>
    public Vector2 Offset;

    /// <summary>How far it turns, from how it was joined (rad).</summary>
    public float Angle;

    /// <summary>How stiff the pull to the place is, in Hz; 0 has none.</summary>
    public float Frequency = 4f;

    /// <summary>How soon that comes to rest: 0 swings forever, 1 does not overshoot.</summary>
    public float Damping = 1f;

    /// <summary>The most force of that pull (kg·px/s²).</summary>
    public float MaxForce = 10_000f;

    /// <summary>How stiff the pull to the angle is, in Hz; 0 has none.</summary>
    public float TurnFrequency = 4f;

    /// <summary>How soon that comes to rest.</summary>
    public float TurnDamping = 1f;

    /// <summary>The most torque of that pull (kg·px²/s²).</summary>
    public float MaxTorque = 1_000_000f;

    /// <summary>The speed that the drag brings it to, against the first body (px/s, along the axes of the world).</summary>
    public Vector2 Velocity;

    /// <summary>The spin that the drag brings it to (rad/s).</summary>
    public float Spin;

    /// <summary>The most force of the drag to <see cref="Velocity"/>; 0 has none.</summary>
    public float VelocityMaxForce;

    /// <summary>The most torque of the drag to <see cref="Spin"/>; 0 has none.</summary>
    public float SpinMaxTorque;

    /// <summary>Pulls to where the bodies were joined.</summary>
    public JointPull2D()
    {
    }

    /// <summary>What <paramref name="node"/> does.</summary>
    /// <param name="node">The node.</param>
    public static JointPull2D From(MotorJoint2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new JointPull2D
        {
            Offset = node.LinearOffset,
            Angle = node.AngularOffset,
            Frequency = node.LinearHertz,
            Damping = node.LinearDampingRatio,
            MaxForce = node.MaxSpringForce,
            TurnFrequency = node.AngularHertz,
            TurnDamping = node.AngularDampingRatio,
            MaxTorque = node.MaxSpringTorque,
            Velocity = node.LinearVelocity,
            Spin = node.AngularVelocity,
            VelocityMaxForce = node.MaxVelocityForce,
            SpinMaxTorque = node.MaxVelocityTorque,
        };
    }

    /// <summary>The give of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static JointPull2D From(WeldJoint2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new JointPull2D { Frequency = node.LinearHertz, Damping = node.LinearDampingRatio, TurnFrequency = node.AngularHertz, TurnDamping = node.AngularDampingRatio };
    }

    /// <summary>What a joint without one has.</summary>
    internal static JointPull2D Without(JointKind2D kind) => kind == JointKind2D.Weld ? new JointPull2D { Frequency = 0f, TurnFrequency = 0f } : new JointPull2D();
}
