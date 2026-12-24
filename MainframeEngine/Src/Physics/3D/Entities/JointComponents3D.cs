using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>How a <see cref="BodyJoint3D"/> holds two bodies.</summary>
public enum JointKind3D : byte
{
    /// <summary>At one point, turning freely.</summary>
    Pin,

    /// <summary>Turning about the joint's Z axis. <see cref="BodyJoint3D.Axis"/> is the angle.</summary>
    Hinge,

    /// <summary>Moving along the joint's X axis. <see cref="BodyJoint3D.Axis"/> is the distance.</summary>
    Slider,

    /// <summary>At one point, with the X axes within <see cref="BodyJoint3D.Swing"/> of each other and a <see cref="BodyJoint3D.Twist"/> about them: a shoulder.</summary>
    Cone,

    /// <summary>
    /// A rope or a spring from the joint to <see cref="BodyJoint3D.AnchorB"/>. The length stays between the limits of <see cref="BodyJoint3D.Axis"/>; an
    /// <see cref="JointAxis.Upper"/> of 0 is the length at the start for a rope and boundless for a spring, a <see cref="JointAxis.SpringTarget"/> of 0 the length at the start.
    /// </summary>
    Distance,

    /// <summary>Not at all against each other.</summary>
    Weld,

    /// <summary>As the <see cref="JointAxes3D"/> beside it says.</summary>
    Axes,
}

/// <summary>
/// Joins the bodies of two entities (docs/physics/physics-joints.md#joints-of-entities), on an entity of its own whose <see cref="LocalTransform"/> is where.
/// The place counts when the joint is made: at the first step with both bodies there, or a new <see cref="A"/>, <see cref="B"/> or <see cref="AnchorB"/>.
/// It holds while one of the bodies is dynamic. Everything can be changed at any time.
/// </summary>
/// <param name="a">The first body; <c>default</c> is the world.</param>
/// <param name="b">The second body; <c>default</c> is the world.</param>
/// <param name="kind">How it holds them.</param>
[Component]
public struct BodyJoint3D(Entity a, Entity b, JointKind3D kind = JointKind3D.Pin) : IEntityReferences
{
    /// <summary>The first body; null is the world.</summary>
    public Entity A = a;

    /// <summary>The second body; null is the world.</summary>
    public Entity B = b;

    /// <summary>The angle of a hinge, the distance of a slider or the length of a distance joint.</summary>
    public JointAxis Axis = new();

    /// <summary>How far a cone swings, in radians; π is no limit.</summary>
    public float Swing = MathF.PI / 4f;

    /// <summary>How far a cone twists either way, in radians; π is no limit.</summary>
    public float Twist = MathF.PI;

    /// <summary>Where a distance joint holds <see cref="B"/>, from the joint.</summary>
    public Vector3 AnchorB;

    /// <summary>It breaks when it takes more force than this (N); 0 is never.</summary>
    public float BreakForce;

    /// <summary>It breaks when it takes more torque than this (N·m); 0 is never.</summary>
    public float BreakTorque;

    internal int Slot; // in EntityJoints3D, from 1

    /// <summary>How it holds them.</summary>
    public JointKind3D Kind = kind;

    /// <summary>Lets a slider turn about its axis.</summary>
    public bool SliderTurns;

    /// <summary>Its two bodies can touch each other.</summary>
    public bool BodiesCollide;

    /// <summary>False lets go until it is true again. The bodies are then pulled to where they were joined.</summary>
    public bool Enabled = true;

    /// <summary>It broke (<see cref="JointBroke"/>). Set it to false to join the bodies again, where they and the joint are now.</summary>
    public bool Broken;

    /// <summary>A pin that joins nothing yet.</summary>
    public BodyJoint3D()
        : this(default, default)
    {
    }

    /// <summary>What <paramref name="node"/> is, between no bodies.</summary>
    /// <param name="node">One of the engine's joints.</param>
    /// <exception cref="ArgumentException">It is of a type without a counterpart.</exception>
    public static BodyJoint3D From(Joint3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var joint = new BodyJoint3D
        {
            Enabled = node.Enabled,
            BodiesCollide = !node.ExcludeNodesFromCollision,
            BreakForce = node.BreakForce,
            BreakTorque = node.BreakTorque,
        };
        switch (node)
        {
            case PinJoint3D:
                break;
            case HingeJoint3D hinge:
                joint.Kind = JointKind3D.Hinge;
                joint.Axis = AxisOf(hinge.UseLimit, hinge.LowerAngle, hinge.UpperAngle, hinge.MotorEnabled, hinge.MotorTargetVelocity, hinge.MotorMaxTorque,
                    hinge.SpringEnabled, hinge.SpringTargetAngle, hinge.SpringFrequency, hinge.SpringDampingRatio);
                break;
            case SliderJoint3D slider:
                joint.Kind = JointKind3D.Slider;
                joint.SliderTurns = slider.AllowTwist;
                joint.Axis = AxisOf(slider.UseLimit, slider.LowerDistance, slider.UpperDistance, slider.MotorEnabled, slider.MotorTargetVelocity, slider.MotorMaxForce,
                    slider.SpringEnabled, slider.SpringTargetPosition, slider.SpringFrequency, slider.SpringDampingRatio);
                break;
            case ConeTwistJoint3D cone:
                (joint.Kind, joint.Swing, joint.Twist) = (JointKind3D.Cone, cone.SwingSpan, cone.TwistSpan);
                break;
            case DistanceJoint3D distance:
                (joint.Kind, joint.AnchorB) = (JointKind3D.Distance, distance.AnchorB);
                joint.Axis = JointAxis.Between(distance.MinLength, distance.MaxLength).WithSpring(distance.SpringFrequency, distance.SpringDampingRatio, distance.RestLength);
                break;
            case WeldJoint3D:
                joint.Kind = JointKind3D.Weld;
                break;
            case Generic6DofJoint3D:
                joint.Kind = JointKind3D.Axes;
                break;
            default:
                throw new ArgumentException($"{node.GetType().Name} has no counterpart.", nameof(node));
        }

        return joint;
    }

    internal static JointAxis AxisOf(bool limited, float lower, float upper, bool motor, float speed, float max, bool spring, float target, float frequency, float damping) =>
        AxisOf(limited ? JointAxisMode.Limited : JointAxisMode.Free, lower, upper, motor, speed, max, spring, target, frequency, damping);

    internal static JointAxis AxisOf(JointAxisMode mode, float lower, float upper, bool motor, float speed, float max, bool spring, float target, float frequency, float damping)
    {
        var axis = mode == JointAxisMode.Limited ? JointAxis.Between(lower, upper) : new JointAxis { Mode = mode };
        if (motor)
            axis = axis.WithMotor(speed, max);
        return spring ? axis.WithSpring(frequency, damping, target) : axis;
    }

    /// <summary>What it is for the simulation. The frames are set.</summary>
    /// <param name="axes">For <see cref="JointKind3D.Axes"/>.</param>
    /// <param name="length">Between the anchors when it was made.</param>
    /// <param name="joint">Every axis of it is free.</param>
    internal readonly void Describe(in JointAxes3D axes, float length, ref JoltJointDesc joint)
    {
        switch (Kind)
        {
            case JointKind3D.Pin:
                joint.Linear.Lock();
                break;
            case JointKind3D.Hinge:
                joint.MakeHinge();
                Describe(Axis, ref joint.Angular[0]);
                break;
            case JointKind3D.Slider:
                joint.MakeSlider();
                if (SliderTurns)
                    joint.Angular[0] = default;
                Describe(Axis, ref joint.Linear[0]);
                break;
            case JointKind3D.Cone:
                joint.MakeCone(Swing, Twist);
                break;
            case JointKind3D.Distance:
                joint.Flags = JoltJointFlags.Length;
                var springs = Axis.SpringFrequency > 0f;
                var max = LongestOf(length);
                joint.Linear[0].Limit(MathF.Min(MathF.Max(Axis.Lower, 0f), max), max);
                if (springs)
                    joint.Linear[0].Spring(Axis.SpringTarget > 0f ? Axis.SpringTarget : length, Axis.SpringFrequency, Axis.SpringDamping);
                break;
            case JointKind3D.Weld:
                joint.Linear.Lock();
                joint.Angular.Lock();
                break;
            default:
                for (var i = 0; i < 3; i++)
                {
                    Describe(axes.Linear(i), ref joint.Linear[i]);
                    Describe(axes.Angular(i), ref joint.Angular[i]);
                }

                break;
        }
    }

    /// <summary>The longest a distance joint gets.</summary>
    /// <param name="length">Between the anchors when it was made.</param>
    internal readonly float LongestOf(float length) => Axis.Upper > 0f ? Axis.Upper : Axis.SpringFrequency > 0f ? float.PositiveInfinity : length;

    private static void Describe(in JointAxis from, ref JoltJointAxis axis)
    {
        if (from.Mode == JointAxisMode.Locked)
            axis.Lock();
        else if (from.Mode == JointAxisMode.Limited)
            axis.Limit(from.Lower, from.Upper);
        if (from.MotorMax > 0f)
            axis.Drive(from.MotorSpeed, from.MotorMax);
        if (from.SpringFrequency > 0f)
            axis.Spring(from.SpringTarget, from.SpringFrequency, from.SpringDamping);
    }

    /// <inheritdoc />
    public void VisitEntities(EntityVisitor visitor)
    {
        visitor.Visit(ref A);
        visitor.Visit(ref B);
    }
}

/// <summary>
/// Beside a <see cref="BodyJoint3D"/> of <see cref="JointKind3D.Axes"/>: how the second body may move along the joint's axes and turn about them. All six are locked
/// at first. The angles are Euler angles of the second body against the first; the one about Y stays within ±90°.
/// </summary>
[Component]
public struct JointAxes3D
{
    /// <summary>Along X (m).</summary>
    public JointAxis X = JointAxis.Locked;

    /// <summary>Along Y (m).</summary>
    public JointAxis Y = JointAxis.Locked;

    /// <summary>Along Z (m).</summary>
    public JointAxis Z = JointAxis.Locked;

    /// <summary>About X (rad).</summary>
    public JointAxis TurnX = JointAxis.Locked;

    /// <summary>About Y (rad).</summary>
    public JointAxis TurnY = JointAxis.Locked;

    /// <summary>About Z (rad).</summary>
    public JointAxis TurnZ = JointAxis.Locked;

    /// <summary>Nothing moves.</summary>
    public JointAxes3D()
    {
    }

    /// <summary>The axes of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static JointAxes3D From(Generic6DofJoint3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new JointAxes3D
        {
            X = BodyJoint3D.AxisOf(node.LinearXMode, node.LinearXLower, node.LinearXUpper, node.LinearXMotorEnabled, node.LinearXMotorTargetVelocity, node.LinearXMotorMaxForce,
                node.LinearXSpringEnabled, node.LinearXSpringTarget, node.LinearXSpringFrequency, node.LinearXSpringDampingRatio),
            Y = BodyJoint3D.AxisOf(node.LinearYMode, node.LinearYLower, node.LinearYUpper, node.LinearYMotorEnabled, node.LinearYMotorTargetVelocity, node.LinearYMotorMaxForce,
                node.LinearYSpringEnabled, node.LinearYSpringTarget, node.LinearYSpringFrequency, node.LinearYSpringDampingRatio),
            Z = BodyJoint3D.AxisOf(node.LinearZMode, node.LinearZLower, node.LinearZUpper, node.LinearZMotorEnabled, node.LinearZMotorTargetVelocity, node.LinearZMotorMaxForce,
                node.LinearZSpringEnabled, node.LinearZSpringTarget, node.LinearZSpringFrequency, node.LinearZSpringDampingRatio),
            TurnX = BodyJoint3D.AxisOf(node.AngularXMode, node.AngularXLower, node.AngularXUpper, node.AngularXMotorEnabled, node.AngularXMotorTargetVelocity, node.AngularXMotorMaxTorque,
                node.AngularXSpringEnabled, node.AngularXSpringTarget, node.AngularXSpringFrequency, node.AngularXSpringDampingRatio),
            TurnY = BodyJoint3D.AxisOf(node.AngularYMode, node.AngularYLower, node.AngularYUpper, node.AngularYMotorEnabled, node.AngularYMotorTargetVelocity, node.AngularYMotorMaxTorque,
                node.AngularYSpringEnabled, node.AngularYSpringTarget, node.AngularYSpringFrequency, node.AngularYSpringDampingRatio),
            TurnZ = BodyJoint3D.AxisOf(node.AngularZMode, node.AngularZLower, node.AngularZUpper, node.AngularZMotorEnabled, node.AngularZMotorTargetVelocity, node.AngularZMotorMaxTorque,
                node.AngularZSpringEnabled, node.AngularZSpringTarget, node.AngularZSpringFrequency, node.AngularZSpringDampingRatio),
        };
    }

    internal readonly JointAxis Linear(int i) => i switch { 0 => X, 1 => Y, _ => Z };

    internal readonly JointAxis Angular(int i) => i switch { 0 => TurnX, 1 => TurnY, _ => TurnZ };
}
