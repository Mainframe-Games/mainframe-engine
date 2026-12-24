using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Pins two bodies together at the joint's position, letting them turn freely about it (Godot's <c>PinJoint3D</c>; a
/// ball socket).
/// </summary>
[EditorIcon("point", Family = EditorIconFamily.Physics)]
public class PinJoint3D : Joint3D
{
}

/// <summary>
/// A hinge (Godot's <c>HingeJoint3D</c>): the bodies turn about the joint's local Z axis through its position. Optional
/// angle limits, measured from the pose the joint was created in, a motor and a spring; all of them change live.
/// </summary>
[EditorIcon("door", Family = EditorIconFamily.Physics)]
public class HingeJoint3D : Joint3D
{
    /// <summary>Limit the angle to <see cref="LowerAngle"/>…<see cref="UpperAngle"/>.</summary>
    [ExportGroup("Limit")]
    [Export]
    public bool UseLimit
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The lowest angle in degrees (from the authored pose, right-handed about the joint's Z).</summary>
    [Export(Range = "-180,180,0.1")]
    public float LowerAngleDegrees
    {
        get => float.RadiansToDegrees(LowerAngle);
        set => LowerAngle = float.DegreesToRadians(value);
    }

    /// <summary>The highest angle in degrees.</summary>
    [Export(Range = "-180,180,0.1")]
    public float UpperAngleDegrees
    {
        get => float.RadiansToDegrees(UpperAngle);
        set => UpperAngle = float.DegreesToRadians(value);
    }

    /// <summary>The lowest angle in radians (default −90°).</summary>
    public float LowerAngle
    {
        get;
        set => Live(ref field, Math.Clamp(value, -MathF.PI, MathF.PI));
    } = -MathF.PI / 2;

    /// <summary>The highest angle in radians (default 90°).</summary>
    public float UpperAngle
    {
        get;
        set => Live(ref field, Math.Clamp(value, -MathF.PI, MathF.PI));
    } = MathF.PI / 2;

    /// <summary>Drive body B about the axis at <see cref="MotorTargetVelocity"/>.</summary>
    [ExportGroup("Motor")]
    [Export]
    public bool MotorEnabled
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The motor's target speed in radians per second (B relative to A, right-handed about Z).</summary>
    [Export(Range = "-100,100,0.01")]
    public float MotorTargetVelocity
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The most torque the motor applies (N·m).</summary>
    [Export(Range = "0,100000,0.1")]
    public float MotorMaxTorque
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 100f;

    /// <summary>Pull the hinge toward <see cref="SpringTargetAngle"/> (a PD spring the engine applies each step).</summary>
    [ExportGroup("Spring")]
    [Export]
    public bool SpringEnabled
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The spring's frequency in Hz: higher is stiffer (clamped to a quarter of the physics tick rate).</summary>
    [Export(Range = "0,60,0.01")]
    public float SpringFrequency
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 2f;

    /// <summary>The spring's damping ratio: 0 swings forever, 1 settles without overshoot.</summary>
    [Export(Range = "0,10,0.01")]
    public float SpringDampingRatio
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 0.5f;

    /// <summary>The angle the spring pulls toward, in degrees from the authored pose.</summary>
    [Export(Range = "-180,180,0.1")]
    public float SpringTargetAngleDegrees
    {
        get => float.RadiansToDegrees(SpringTargetAngle);
        set => SpringTargetAngle = float.DegreesToRadians(value);
    }

    /// <summary>The angle the spring pulls toward in radians.</summary>
    public float SpringTargetAngle
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The current angle in radians: body B relative to A about the axis, from the authored pose (0 when inactive).</summary>
    public float GetAngle() => Record is { HasJoint: true } record ? AngleAbout(record.GetRelativeRotation(), Vector3.UnitZ) : 0f;
}

/// <summary>
/// A slider (Godot's <c>SliderJoint3D</c>; a prismatic joint): body B's anchor moves along the joint's local X
/// axis, fixed in body A. Optional distance limits, a motor and a spring change live; <see cref="AllowTwist"/> lets B
/// also turn about the axis.
/// </summary>
[EditorIcon("arrows-right-left", Family = EditorIconFamily.Physics)]
public class SliderJoint3D : Joint3D
{
    /// <summary>B may turn about the slide axis (a cylinder joint); off keeps the relative rotation. Re-creates the joint.</summary>
    [Export]
    public bool AllowTwist
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            if (Record is { } record)
                record.Space.MarkJointDirty(record, recapture: false);
        }
    }

    /// <summary>Limit the position to <see cref="LowerDistance"/>…<see cref="UpperDistance"/>.</summary>
    [ExportGroup("Limit")]
    [Export]
    public bool UseLimit
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The lowest position along the axis in metres (from the authored pose).</summary>
    [Export(Range = "-1000,1000,0.01")]
    public float LowerDistance
    {
        get;
        set => Live(ref field, value);
    } = -1f;

    /// <summary>The highest position along the axis in metres.</summary>
    [Export(Range = "-1000,1000,0.01")]
    public float UpperDistance
    {
        get;
        set => Live(ref field, value);
    } = 1f;

    /// <summary>Drive body B along the axis at <see cref="MotorTargetVelocity"/>.</summary>
    [ExportGroup("Motor")]
    [Export]
    public bool MotorEnabled
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The motor's target speed in metres per second (B relative to A, along +X).</summary>
    [Export(Range = "-100,100,0.01")]
    public float MotorTargetVelocity
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The most force the motor applies (N).</summary>
    [Export(Range = "0,100000,0.1")]
    public float MotorMaxForce
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 100f;

    /// <summary>Pull B toward <see cref="SpringTargetPosition"/> (a PD spring the engine applies each step).</summary>
    [ExportGroup("Spring")]
    [Export]
    public bool SpringEnabled
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>The spring's frequency in Hz (clamped to a quarter of the physics tick rate).</summary>
    [Export(Range = "0,60,0.01")]
    public float SpringFrequency
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 2f;

    /// <summary>The spring's damping ratio.</summary>
    [Export(Range = "0,10,0.01")]
    public float SpringDampingRatio
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 0.5f;

    /// <summary>The position the spring pulls toward, in metres along the axis.</summary>
    [Export(Range = "-1000,1000,0.01")]
    public float SpringTargetPosition
    {
        get;
        set => Live(ref field, value);
    }

    /// <summary>B's position along the axis in metres, from the authored pose (0 when inactive).</summary>
    public float GetPosition()
    {
        if (Record is not { HasJoint: true } record)
            return 0f;
        record.GetFrameA(out var a, out var frame);
        record.GetFrameB(out var b, out _);
        return Vector3.Dot(b - a, Vector3.Transform(Vector3.UnitX, frame));
    }
}

/// <summary>
/// A ball joint with a swing cone and a twist range (Godot's <c>ConeTwistJoint3D</c>): body B's local X axis stays
/// within <see cref="SwingSpanDegrees"/> of A's, and its twist about it within ±<see cref="TwistSpanDegrees"/> of the
/// authored pose. Shoulders, hips, necks. Both spans change live.
/// </summary>
[EditorIcon("ripple", Family = EditorIconFamily.Physics)]
public class ConeTwistJoint3D : Joint3D
{
    /// <summary>How far B's X axis may swing from A's, in degrees (180: no limit).</summary>
    [Export(Range = "0,180,0.1")]
    public float SwingSpanDegrees
    {
        get => float.RadiansToDegrees(SwingSpan);
        set => SwingSpan = float.DegreesToRadians(value);
    }

    /// <summary>How far B may twist about its X axis either way, in degrees (180: no limit).</summary>
    [Export(Range = "0,180,0.1")]
    public float TwistSpanDegrees
    {
        get => float.RadiansToDegrees(TwistSpan);
        set => TwistSpan = float.DegreesToRadians(value);
    }

    /// <summary>The swing span in radians (default 45°).</summary>
    public float SwingSpan
    {
        get;
        set => Live(ref field, Math.Clamp(value, 0f, MathF.PI));
    } = MathF.PI / 4;

    /// <summary>The twist span in radians (default 180°: free).</summary>
    public float TwistSpan
    {
        get;
        set => Live(ref field, Math.Clamp(value, 0f, MathF.PI));
    } = MathF.PI;

    /// <summary>The angle between A's and B's X axes in radians (0 when inactive).</summary>
    public float GetSwingAngle() => Record is { HasJoint: true } record ? JointMath.Swing(record.GetRelativeRotation()) : 0f;

    /// <summary>B's twist about the axis in radians, from the authored pose (0 when inactive).</summary>
    public float GetTwistAngle() => Record is { HasJoint: true } record ? AngleAbout(record.GetRelativeRotation(), Vector3.UnitX) : 0f;
}

/// <summary>
/// A rope or a spring between the joint's position on body A and <see cref="AnchorB"/> on body B. The anchors stay
/// <see cref="MinLength"/>…<see cref="MaxLength"/> apart (a rope: slack up to the authored distance). With a
/// <see cref="SpringFrequency"/> the joint also pulls toward <see cref="RestLength"/>. Everything but the anchor is live.
/// </summary>
[EditorIcon("ruler-2", Family = EditorIconFamily.Physics)]
public class DistanceJoint3D : Joint3D
{
    /// <summary>Body B's anchor in the joint's local space. Changing it re-creates the joint like <see cref="Joint3D.Rebuild"/> (clears <see cref="Joint3D.IsBroken"/>).</summary>
    [Export]
    public Vector3 AnchorB
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Rebuild();
        }
    } = new(0, -1, 0);

    /// <summary>The shortest the anchors get (m); 0 = no minimum (slack).</summary>
    [Export(Range = "0,1000,0.01")]
    public float MinLength
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    }

    /// <summary>The longest the anchors get (m); 0 = the authored distance for a rope, no maximum for a spring.</summary>
    [Export(Range = "0,1000,0.01")]
    public float MaxLength
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    }

    /// <summary>The spring's frequency in Hz; 0 = no spring (a rope or a rod).</summary>
    [ExportGroup("Spring")]
    [Export(Range = "0,60,0.01")]
    public float SpringFrequency
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    }

    /// <summary>The spring's damping ratio.</summary>
    [Export(Range = "0,10,0.01")]
    public float SpringDampingRatio
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    } = 0.5f;

    /// <summary>The length the spring pulls toward (m); 0 = the authored distance.</summary>
    [Export(Range = "0,1000,0.01")]
    public float RestLength
    {
        get;
        set => Live(ref field, MathF.Max(0f, value));
    }

    /// <summary>The current distance between the anchors in metres (0 when inactive).</summary>
    public float GetLength() => GetSeparation();

    internal override Vector3 GetAnchorB(in Transform3D pose) => pose.TransformPoint(AnchorB);
}

/// <summary>
/// Glues two bodies together at the authored relative pose (all six axes locked). Usually
/// with a <see cref="Joint3D.BreakForce"/> for breakable props.
/// </summary>
[EditorIcon("lock", Family = EditorIconFamily.Physics)]
public class WeldJoint3D : Joint3D
{
}
