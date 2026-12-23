using System.Numerics;
using Jitter2.Dynamics;
using Jitter2.Dynamics.Constraints;
using Jitter2.LinearMath;

namespace MainframeEngine;

/// <summary>The Jitter2 constraints of one joint (ADR 0211).</summary>
internal sealed class JitterJoint3D(RigidBody bodyA, RigidBody bodyB)
{
    /// <summary>The Jitter2 bodies joined (the world's static <c>NullBody</c> for an empty path).</summary>
    public readonly RigidBody BodyA = bodyA, BodyB = bodyB;

    // The Jitter2 constraints a joint type is made of (null: not used by the type).
    public BallSocket? Socket;
    public HingeAngle? Hinge;
    public AngularMotor? AngularMotor;
    public ConeLimit? Cone;
    public TwistAngle? Twist;
    public FixedAngle? Fixed;
    public PointOnLine? Line;
    public LinearMotor? LinearMotor;
    public DistanceLimit? Distance;
    public SixDofLinear? SixDofLinear;
    public SixDofAngular? SixDofAngular;
    public SixDofLinearDrive? SixDofLinearDrive;
    public SixDofAngularDrive? SixDofAngularDrive;
    public PoseDrive? PoseDrive;

    public void SetEnabled(bool enabled)
    {
        SetEnabled(Socket, enabled);
        SetEnabled(Hinge, enabled);
        SetEnabled(AngularMotor, enabled);
        SetEnabled(Cone, enabled);
        SetEnabled(Twist, enabled);
        SetEnabled(Fixed, enabled);
        SetEnabled(Line, enabled);
        SetEnabled(LinearMotor, enabled);
        SetEnabled(Distance, enabled);
        SetEnabled(SixDofLinear, enabled);
        SetEnabled(SixDofAngular, enabled);
        SetEnabled(SixDofLinearDrive, enabled);
        SetEnabled(SixDofAngularDrive, enabled);
        SetEnabled(PoseDrive, enabled);
    }

    private static void SetEnabled(Constraint? constraint, bool enabled)
    {
        if (constraint is { IsValid: true })
            constraint.IsEnabled = enabled;
    }

    /// <summary>Removes the constraints Jitter2 still has (a motion-type change may have removed some already).</summary>
    public void RemoveConstraints(Jitter2.World world)
    {
        Remove(world, Socket);
        Remove(world, Hinge);
        Remove(world, AngularMotor);
        Remove(world, Cone);
        Remove(world, Twist);
        Remove(world, Fixed);
        Remove(world, Line);
        Remove(world, LinearMotor);
        Remove(world, Distance);
        Remove(world, SixDofLinear);
        Remove(world, SixDofAngular);
        Remove(world, SixDofLinearDrive);
        Remove(world, SixDofAngularDrive);
        Remove(world, PoseDrive);
    }

    private static void Remove(Jitter2.World world, Constraint? constraint)
    {
        if (constraint is { IsValid: true })
            world.Remove(constraint);
    }

    /// <summary>Sum of the linear constraint impulses of the last substep (N·s).</summary>
    public float LinearImpulse()
    {
        var sum = 0f;
        if (Socket is { IsValid: true } socket)
            sum += socket.Impulse.Length();
        if (Line is { IsValid: true } line)
            sum += line.Impulse.Length();
        if (Distance is { IsValid: true } distance)
            sum += MathF.Abs(distance.Impulse);
        if (LinearMotor is { IsValid: true } motor)
            sum += MathF.Abs(motor.Impulse);
        if (SixDofLinear is { IsValid: true } sixDof)
            sum += sixDof.Impulse;
        if (SixDofLinearDrive is { IsValid: true } sixDofDrive)
            sum += sixDofDrive.Impulse;
        return sum;
    }

    /// <summary>Sum of the angular constraint impulses of the last substep (N·m·s).</summary>
    public float AngularImpulse()
    {
        var sum = 0f;
        if (Hinge is { IsValid: true } hinge)
            sum += hinge.Impulse.Length();
        if (Fixed is { IsValid: true } fixedAngle)
            sum += fixedAngle.Impulse.Length();
        if (Cone is { IsValid: true } cone)
            sum += MathF.Abs(cone.Impulse);
        if (Twist is { IsValid: true } twist)
            sum += MathF.Abs(twist.Impulse);
        if (SixDofAngular is { IsValid: true } sixDof)
            sum += sixDof.Impulse;
        if (SixDofAngularDrive is { IsValid: true } sixDofDrive)
            sum += sixDofDrive.SpringImpulse; // motors don't count, as for the hinge's
        return sum;
    }
}

internal sealed partial class JitterBackend3D
{
    private readonly List<JointRecord3D> _sprung = [];

    public override void CreateJoint(JointRecord3D record)
    {
        record.Jitter = new JitterJoint3D(record.A?.JitterBody ?? _world.NullBody, record.B?.JitterBody ?? _world.NullBody);
        record.Node.CreateConstraints(this, record, record.Jitter);
    }

    public override void RemoveJoint(JointRecord3D record)
    {
        record.Jitter?.RemoveConstraints(_world);
        record.Jitter = null;
        _sprung.Remove(record);
    }

    public override void SetJointEnabled(JointRecord3D record, bool enabled) => record.Jitter!.SetEnabled(enabled);

    public override void SetJoint(JointRecord3D record)
    {
        var sprung = _sprung.IndexOf(record);
        if (record.Node.HasSpring && sprung < 0)
            _sprung.Add(record);
        else if (!record.Node.HasSpring && sprung >= 0)
            _sprung.RemoveAt(sprung);
        record.Node.ApplyLive(record, record.Jitter!);
    }

    public override void SetPull(JointRecord3D record, in JointPull3D pull)
    {
        if (record.Jitter?.PoseDrive is not { IsValid: true } drive)
            return;
        ref var data = ref drive.Data;
        data.TargetRotation = pull.TargetRotation.ToJ();
        data.TargetPosition = pull.TargetPosition.ToJ();
        data.Flags = (pull.AngularFrequency > 0f && pull.MaxTorque > 0f ? PoseDrive.AngularOn : 0u) |
                     (pull.LinearFrequency > 0f && pull.MaxForce > 0f ? PoseDrive.LinearOn : 0u);
        data.AngularFrequency = pull.AngularFrequency;
        data.AngularDampingRatio = pull.AngularDampingRatio;
        data.MaxTorque = pull.MaxTorque;
        data.LinearFrequency = pull.LinearFrequency;
        data.LinearDampingRatio = pull.LinearDampingRatio;
        data.MaxForce = pull.MaxForce;
    }

    public override JointLoad3D GetJointLoad(JointRecord3D record) =>
        record.Jitter is { } joint ? new JointLoad3D(joint.LinearImpulse(), joint.AngularImpulse()) : default;

    // ---- constraint factories (frames from the record) ----------------------------------------------------------

    internal BallSocket CreateBallSocket(JointRecord3D record)
    {
        var socket = _world.CreateConstraint<BallSocket>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        socket.Initialize(record.Jitter!.BodyA.Position);
        ref var data = ref socket.Data;
        data.LocalAnchor1 = record.FramePositionA.ToJ();
        data.LocalAnchor2 = record.FramePositionB.ToJ();
        return socket;
    }

    /// <summary>A hinge about <paramref name="axis"/> (joint space); angles are measured from the authored pose.</summary>
    internal HingeAngle CreateHingeAngle(JointRecord3D record, Vector3 axis)
    {
        var hinge = _world.CreateConstraint<HingeAngle>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        hinge.Initialize(WorldAxisB(record, axis), AngularLimit.Full);
        ref var data = ref hinge.Data;
        data.Axis = Vector3.Transform(axis, record.FrameRotationB).ToJ();
        data.Q0 = RestRotation(record).ToJ();
        return hinge;
    }

    internal AngularMotor CreateAngularMotor(JointRecord3D record, Vector3 axis)
    {
        var motor = _world.CreateConstraint<AngularMotor>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        motor.Initialize(WorldAxisB(record, axis));
        ref var data = ref motor.Data;
        data.LocalAxis1 = Vector3.Transform(axis, record.FrameRotationA).ToJ();
        data.LocalAxis2 = Vector3.Transform(axis, record.FrameRotationB).ToJ();
        return motor;
    }

    /// <summary>A cone limit on <paramref name="axis"/> (joint space): the angle between the axis on A and on B.</summary>
    internal ConeLimit CreateConeLimit(JointRecord3D record, Vector3 axis)
    {
        var cone = _world.CreateConstraint<ConeLimit>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        var world = WorldAxisB(record, axis);
        cone.Initialize(world, world, new AngularLimit(JAngle.FromRadian(0f), JAngle.FromRadian(MathF.PI / 4)));
        ref var data = ref cone.Data;
        data.LocalAxis1 = Vector3.Transform(axis, record.FrameRotationA).ToJ();
        data.LocalAxis2 = Vector3.Transform(axis, record.FrameRotationB).ToJ();
        return cone;
    }

    /// <summary>A twist limit about <paramref name="axis"/> (joint space), measured from the authored pose.</summary>
    internal TwistAngle CreateTwistAngle(JointRecord3D record, Vector3 axis)
    {
        var twist = _world.CreateConstraint<TwistAngle>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        var world = WorldAxisB(record, axis);
        twist.Initialize(world, world, AngularLimit.Full);
        ref var data = ref twist.Data;
        data.B = Vector3.Transform(axis, record.FrameRotationB).ToJ();
        data.Q0 = RestRotation(record).ToJ();
        return twist;
    }

    /// <summary>Locks the relative rotation at the authored one.</summary>
    internal FixedAngle CreateFixedAngle(JointRecord3D record)
    {
        var fixedAngle = _world.CreateConstraint<FixedAngle>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        fixedAngle.Initialize();
        fixedAngle.Data.Q0 = RestRotation(record).ToJ();
        return fixedAngle;
    }

    /// <summary>B's anchor stays on the line through A's anchor along <paramref name="axis"/> (joint space, fixed in A).</summary>
    internal PointOnLine CreatePointOnLine(JointRecord3D record, Vector3 axis)
    {
        var line = _world.CreateConstraint<PointOnLine>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        var anchor = record.Jitter!.BodyA.Position;
        line.Initialize(WorldAxisB(record, axis), anchor, anchor, LinearLimit.Full);
        ref var data = ref line.Data;
        data.LocalAxis = Vector3.Transform(axis, record.FrameRotationA).ToJ();
        data.LocalAnchor1 = record.FramePositionA.ToJ();
        data.LocalAnchor2 = record.FramePositionB.ToJ();
        return line;
    }

    internal LinearMotor CreateLinearMotor(JointRecord3D record, Vector3 axis)
    {
        var motor = _world.CreateConstraint<LinearMotor>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        var world = WorldAxisB(record, axis);
        motor.Initialize(world, world);
        ref var data = ref motor.Data;
        data.LocalAxis1 = Vector3.Transform(axis, record.FrameRotationA).ToJ();
        data.LocalAxis2 = Vector3.Transform(axis, record.FrameRotationB).ToJ();
        return motor;
    }

    /// <summary>The distance between the two anchors, limited (<see cref="SetDistanceLimit"/>); no limit until set.</summary>
    internal DistanceLimit CreateDistanceLimit(JointRecord3D record)
    {
        var distance = _world.CreateConstraint<DistanceLimit>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        var anchor = record.Jitter!.BodyA.Position;
        distance.Initialize(anchor, anchor + JVector.UnitX, LinearLimit.Full);
        ref var data = ref distance.Data;
        data.LocalAnchor1 = record.FramePositionA.ToJ();
        data.LocalAnchor2 = record.FramePositionB.ToJ();
        data.Distance = 0f; // the limits are absolute lengths
        return distance;
    }

    /// <summary>Keeps the anchors <paramref name="min"/>…<paramref name="max"/> metres apart (equal: a rod).</summary>
    internal static void SetDistanceLimit(DistanceLimit distance, float min, float max)
    {
        ref var data = ref distance.Data;
        data.LimitMin = min;
        data.LimitMax = max;
    }

    /// <summary>
    /// A <see cref="Generic6DofJoint3D"/>'s four constraints (ADR 0234): linear and angular locks and limits, and linear
    /// and angular motors and springs, all from the record's frames. Their settings are written by the node's
    /// <see cref="Joint3D.ApplyLive"/>.
    /// </summary>
    internal void CreateSixDof(JointRecord3D record)
    {
        var a = record.FramePositionA.ToJ();
        var b = record.FramePositionB.ToJ();
        var frameA = record.FrameRotationA.ToJ();
        var frameB = record.FrameRotationB.ToJ();
        record.Jitter!.SixDofLinear = _world.CreateConstraint<SixDofLinear>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        ref var linear = ref record.Jitter!.SixDofLinear.Data;
        (linear.LocalAnchor1, linear.LocalAnchor2, linear.LocalFrame1) = (a, b, frameA);
        record.Jitter!.SixDofAngular = _world.CreateConstraint<SixDofAngular>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        ref var angular = ref record.Jitter!.SixDofAngular.Data;
        (angular.LocalFrame1, angular.LocalFrame2) = (frameA, frameB);
        record.Jitter!.SixDofLinearDrive = _world.CreateConstraint<SixDofLinearDrive>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        ref var linearDrive = ref record.Jitter!.SixDofLinearDrive.Data;
        (linearDrive.LocalAnchor1, linearDrive.LocalAnchor2, linearDrive.LocalFrame1) = (a, b, frameA);
        record.Jitter!.SixDofAngularDrive = _world.CreateConstraint<SixDofAngularDrive>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        ref var angularDrive = ref record.Jitter!.SixDofAngularDrive.Data;
        (angularDrive.LocalFrame1, angularDrive.LocalFrame2) = (frameA, frameB);
    }

    /// <summary>An active-ragdoll drive (ADR 0235): off until <see cref="BoneDrive3D.Drive"/> gives it a target.</summary>
    internal PoseDrive CreatePoseDrive(JointRecord3D record)
    {
        var drive = _world.CreateConstraint<PoseDrive>(record.Jitter!.BodyA, record.Jitter!.BodyB);
        drive.Data.TargetRotation = JQuaternion.Identity;
        return drive;
    }

    /// <summary>The rest rotation of B relative to A (Jitter2's <c>Q0</c>): <c>conj(qB) · qA</c> at the authored pose.</summary>
    private static Quaternion RestRotation(JointRecord3D record) => record.FrameRotationB * Quaternion.Conjugate(record.FrameRotationA);

    private static JVector WorldAxisB(JointRecord3D record, Vector3 axis) =>
        Vector3.Transform(Vector3.Transform(axis, record.FrameRotationB), record.Jitter!.BodyB.Orientation.ToNumerics()).ToJ();

    // ---- springs ------------------------------------------------------------------------------------------------

    // Before the step: the PD springs of hinge, slider and distance joints.
    public override void BeforeStep(float delta)
    {
        foreach (var joint in _sprung)
            if (!joint.Disabled && IsAwake(joint))
                joint.Node.ApplySpring(joint, delta);
    }

    /// <summary>
    /// An implicit (unconditionally stable) PD spring about <paramref name="axis"/> (world) through
    /// <paramref name="anchor"/>: the relative angular velocity the spring would reach after one step, turned into equal
    /// and opposite torques on the dynamic bodies. <paramref name="error"/> is the angle past the target (rad); the
    /// frequency is clamped to a quarter of the step rate.
    /// </summary>
    internal static void ApplyAngularSpring(JointRecord3D record, Vector3 axis, Vector3 anchor, float error, float frequency, float dampingRatio,
        float delta)
    {
        var a = record.Jitter!.BodyA;
        var b = record.Jitter!.BodyB;
        ref var dataA = ref a.Data;
        ref var dataB = ref b.Data;
        var axisJ = axis.ToJ();
        // Each body turns about the joint's anchor (the other constraints see to that): its inertia about the axis there.
        var inverseInertia = InverseInertiaAbout(a, axisJ, anchor) + InverseInertiaAbout(b, axisJ, anchor);
        if (!(inverseInertia > 0f))
            return;
        var speed = JVector.Dot(axisJ, dataB.AngularVelocity - dataA.AngularVelocity);
        var target = SpringVelocity(speed, error, frequency, dampingRatio, delta);
        var magnitude = (target - speed) / inverseInertia / delta;
        if (MathF.Abs(magnitude) < 1e-7f)
            return;
        var torque = axisJ * magnitude;
        if (b.MotionType == MotionType.Dynamic)
        {
            b.Torque += torque;
            if (!b.IsActive)
                b.SetActivationState(true);
        }

        if (a.MotionType == MotionType.Dynamic)
        {
            a.Torque -= torque;
            if (!a.IsActive)
                a.SetActivationState(true);
        }
    }

    /// <summary>
    /// An implicit PD spring along <paramref name="direction"/> (world, unit) between the anchors
    /// <paramref name="pointA"/> and <paramref name="pointB"/>; <paramref name="error"/> is the distance past the target (m).
    /// </summary>
    internal static void ApplyLinearSpring(JointRecord3D record, Vector3 direction, float error, Vector3 pointA, Vector3 pointB, float frequency,
        float dampingRatio, float delta)
    {
        var a = record.Jitter!.BodyA;
        var b = record.Jitter!.BodyB;
        ref var dataA = ref a.Data;
        ref var dataB = ref b.Data;
        var n = direction.ToJ();
        var rA = pointA.ToJ() - dataA.Position;
        var rB = pointB.ToJ() - dataB.Position;
        var rnA = JVector.Cross(rA, n);
        var rnB = JVector.Cross(rB, n);
        var inverseMass = JVector.Dot(JVector.Multiply(n, dataA.InverseMassVector), n) + JVector.Dot(JVector.Multiply(n, dataB.InverseMassVector), n) +
                          JVector.Dot(JVector.Transform(rnA, dataA.InverseInertiaWorld), rnA) +
                          JVector.Dot(JVector.Transform(rnB, dataB.InverseInertiaWorld), rnB);
        if (!(inverseMass > 0f))
            return;
        var velocityA = dataA.Velocity + JVector.Cross(dataA.AngularVelocity, rA);
        var velocityB = dataB.Velocity + JVector.Cross(dataB.AngularVelocity, rB);
        var speed = JVector.Dot(n, velocityB - velocityA);
        var target = SpringVelocity(speed, error, frequency, dampingRatio, delta);
        var force = n * ((target - speed) / inverseMass / delta);
        if (b.MotionType == MotionType.Dynamic)
            b.AddForce(force, pointB.ToJ());
        if (a.MotionType == MotionType.Dynamic)
            a.AddForce(-force, pointA.ToJ());
    }

    // 1 / (inertia about the axis at the centre of mass + m·d² to the anchor); 0 for a body that is not dynamic.
    private static float InverseInertiaAbout(RigidBody body, in JVector axis, Vector3 anchor)
    {
        if (body.MotionType != MotionType.Dynamic)
            return 0f;
        ref var data = ref body.Data;
        var inverse = JVector.Dot(JVector.Transform(axis, data.InverseInertiaWorld), axis);
        if (!(inverse > 0f))
            return 0f;
        var arm = JVector.Cross(axis, data.Position - anchor.ToJ());
        return 1f / (1f / inverse + body.Mass * arm.LengthSquared());
    }

    // Implicit Euler on x'' = −ω²x − 2ζωx': the velocity after one step, independent of the mass.
    private static float SpringVelocity(float speed, float error, float frequency, float dampingRatio, float delta)
    {
        var omega = MathF.Tau * Math.Clamp(frequency, 0f, 0.25f / delta);
        return (speed - delta * omega * omega * error) / (1f + 2f * delta * MathF.Max(0f, dampingRatio) * omega + delta * delta * omega * omega);
    }

    private static bool IsAwake(JointRecord3D record) =>
        record.Jitter!.BodyA is { MotionType: MotionType.Dynamic, IsActive: true } || record.Jitter!.BodyB is { MotionType: MotionType.Dynamic, IsActive: true };
}
