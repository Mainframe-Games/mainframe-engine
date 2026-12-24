using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2DistanceJoints;
using static Box2D.NET.B2Joints;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2MotorJoints;
using static Box2D.NET.B2PrismaticJoints;
using static Box2D.NET.B2RevoluteJoints;
using static Box2D.NET.B2WeldJoints;
using static Box2D.NET.B2WheelJoints;

namespace MainframeEngine;

/// <summary>Makes and changes Box2D's joints for <see cref="Joint2D"/>s and <see cref="BodyJoint2D"/>s. Box2D is in metres, the settings in pixels.</summary>
internal readonly struct JointMaker2D(float pixelsPerMeter)
{
    /// <summary>What the frames are turned by: Box2D's wheel moves along X, and a groove is along Y.</summary>
    public static float FrameAngle(JointKind2D kind) => kind == JointKind2D.Groove ? MathF.PI / 2f : 0f;

    /// <param name="world">The world.</param>
    /// <param name="def">With the bodies and the frames. The rest is set here.</param>
    /// <param name="joint">The joint.</param>
    /// <param name="pull">For a <see cref="JointKind2D.Pull"/> and a <see cref="JointKind2D.Weld"/>.</param>
    /// <param name="length">Between the anchors when it was made (m).</param>
    public B2JointId Create(B2WorldId world, B2JointDef def, in BodyJoint2D joint, in JointPull2D pull, float length)
    {
        def.collideConnected = joint.BodiesCollide;
        var id = Create(world, def, joint.Kind);
        Set(id, joint, pull, def.localFrameA, length);
        return id;
    }

    private static B2JointId Create(B2WorldId world, in B2JointDef @base, JointKind2D kind)
    {
        switch (kind)
        {
            case JointKind2D.Pin:
                var pin = b2DefaultRevoluteJointDef();
                pin.@base = @base;
                return b2CreateRevoluteJoint(world, in pin);
            case JointKind2D.Spring:
                var spring = b2DefaultDistanceJointDef();
                spring.@base = @base;
                spring.enableSpring = spring.enableLimit = true;
                return b2CreateDistanceJoint(world, in spring);
            case JointKind2D.Slider:
                var slider = b2DefaultPrismaticJointDef();
                slider.@base = @base;
                return b2CreatePrismaticJoint(world, in slider);
            case JointKind2D.Weld:
                var weld = b2DefaultWeldJointDef();
                weld.@base = @base;
                return b2CreateWeldJoint(world, in weld);
            case JointKind2D.Pull:
                var pull = b2DefaultMotorJointDef();
                pull.@base = @base;
                return b2CreateMotorJoint(world, in pull);
            default:
                var wheel = b2DefaultWheelJointDef();
                wheel.@base = @base;
                return b2CreateWheelJoint(world, in wheel);
        }
    }

    /// <summary>Everything but the kind, the bodies and where it holds them.</summary>
    /// <param name="id">The joint in Box2D.</param>
    /// <param name="joint">What it is to be.</param>
    /// <param name="pull">As for <see cref="Create(B2WorldId, B2JointDef, in BodyJoint2D, in JointPull2D, float)"/>.</param>
    /// <param name="frame">Where it holds the first body, in that body.</param>
    /// <param name="length">Between the anchors when it was made (m).</param>
    public void Set(B2JointId id, in BodyJoint2D joint, in JointPull2D pull, in B2Transform frame, float length)
    {
        var (toMeters, toNewtonMeters) = (1f / pixelsPerMeter, 1f / (pixelsPerMeter * pixelsPerMeter));
        b2Joint_SetCollideConnected(id, joint.BodiesCollide);
        b2Joint_SetConstraintTuning(id, joint.Stiffness, joint.Damping);
        b2Joint_SetForceThreshold(id, joint.BreakForce > 0f ? joint.BreakForce * toMeters : float.MaxValue);
        b2Joint_SetTorqueThreshold(id, joint.BreakTorque > 0f ? joint.BreakTorque * toNewtonMeters : float.MaxValue);

        ref readonly var axis = ref joint.Axis;
        var limited = axis.Mode != JointAxisMode.Free;
        var (lower, upper) = axis.Mode == JointAxisMode.Limited ? (MathF.Min(axis.Lower, axis.Upper), MathF.Max(axis.Lower, axis.Upper)) : (0f, 0f);
        switch (joint.Kind)
        {
            case JointKind2D.Pin:
                b2RevoluteJoint_EnableLimit(id, limited);
                b2RevoluteJoint_SetLimits(id, lower, upper);
                b2RevoluteJoint_EnableMotor(id, axis.MotorMax > 0f);
                b2RevoluteJoint_SetMotorSpeed(id, axis.MotorSpeed);
                b2RevoluteJoint_SetMaxMotorTorque(id, axis.MotorMax * toNewtonMeters);
                b2RevoluteJoint_EnableSpring(id, axis.SpringFrequency > 0f);
                b2RevoluteJoint_SetSpringHertz(id, axis.SpringFrequency);
                b2RevoluteJoint_SetSpringDampingRatio(id, axis.SpringDamping);
                b2RevoluteJoint_SetTargetAngle(id, axis.SpringTarget);
                break;
            case JointKind2D.Spring:
                var longest = axis.Upper > 0f ? axis.Upper * toMeters : length;
                b2DistanceJoint_SetLengthRange(id, 0f, longest);
                b2DistanceJoint_SetLength(id, axis.SpringTarget > 0f ? MathF.Min(axis.SpringTarget * toMeters, longest) : axis.Upper > 0f ? longest : length);
                b2DistanceJoint_SetSpringHertz(id, axis.SpringFrequency);
                b2DistanceJoint_SetSpringDampingRatio(id, axis.SpringDamping);
                break;
            case JointKind2D.Slider:
                b2PrismaticJoint_EnableLimit(id, limited);
                b2PrismaticJoint_SetLimits(id, lower * toMeters, upper * toMeters);
                b2PrismaticJoint_EnableMotor(id, axis.MotorMax > 0f);
                b2PrismaticJoint_SetMotorSpeed(id, axis.MotorSpeed * toMeters);
                b2PrismaticJoint_SetMaxMotorForce(id, axis.MotorMax * toMeters);
                b2PrismaticJoint_EnableSpring(id, axis.SpringFrequency > 0f);
                b2PrismaticJoint_SetSpringHertz(id, axis.SpringFrequency);
                b2PrismaticJoint_SetSpringDampingRatio(id, axis.SpringDamping);
                b2PrismaticJoint_SetTargetTranslation(id, axis.SpringTarget * toMeters);
                break;
            case JointKind2D.Groove:
                b2WheelJoint_EnableSpring(id, false);
                b2WheelJoint_EnableLimit(id, true);
                b2WheelJoint_SetLimits(id, 0f, MathF.Max(axis.Upper, 0f) * toMeters);
                break;
            case JointKind2D.Weld:
                b2WeldJoint_SetLinearHertz(id, pull.Frequency);
                b2WeldJoint_SetAngularHertz(id, pull.TurnFrequency);
                b2WeldJoint_SetLinearDampingRatio(id, pull.Damping);
                b2WeldJoint_SetAngularDampingRatio(id, pull.TurnDamping);
                break;
            case JointKind2D.Wheel:
                b2WheelJoint_EnableSpring(id, axis.SpringFrequency > 0f);
                b2WheelJoint_SetSpringHertz(id, axis.SpringFrequency);
                b2WheelJoint_SetSpringDampingRatio(id, axis.SpringDamping);
                b2WheelJoint_EnableLimit(id, limited);
                b2WheelJoint_SetLimits(id, lower * toMeters, upper * toMeters);
                b2WheelJoint_EnableMotor(id, axis.MotorMax > 0f);
                b2WheelJoint_SetMotorSpeed(id, axis.MotorSpeed);
                b2WheelJoint_SetMaxMotorTorque(id, axis.MotorMax * toNewtonMeters);
                break;
            default:
                // Box2D pulls the second frame onto the first, so the place it goes to is the first one moved.
                var offset = new B2Transform(new B2Vec2(pull.Offset.X * toMeters, pull.Offset.Y * toMeters), b2MakeRot(pull.Angle));
                var target = b2MulTransforms(in frame, in offset);
                b2Joint_SetLocalFrameA(id, in target);
                b2MotorJoint_SetLinearHertz(id, pull.Frequency);
                b2MotorJoint_SetLinearDampingRatio(id, pull.Damping);
                b2MotorJoint_SetMaxSpringForce(id, pull.Frequency > 0f ? pull.MaxForce * toMeters : 0f);
                b2MotorJoint_SetAngularHertz(id, pull.TurnFrequency);
                b2MotorJoint_SetAngularDampingRatio(id, pull.TurnDamping);
                b2MotorJoint_SetMaxSpringTorque(id, pull.TurnFrequency > 0f ? pull.MaxTorque * toNewtonMeters : 0f);
                b2MotorJoint_SetLinearVelocity(id, new B2Vec2(pull.Velocity.X * toMeters, pull.Velocity.Y * toMeters));
                b2MotorJoint_SetAngularVelocity(id, pull.Spin);
                b2MotorJoint_SetMaxVelocityForce(id, pull.VelocityMaxForce * toMeters);
                b2MotorJoint_SetMaxVelocityTorque(id, pull.SpinMaxTorque * toNewtonMeters);
                break;
        }

        b2Joint_WakeBodies(id);
    }
}
