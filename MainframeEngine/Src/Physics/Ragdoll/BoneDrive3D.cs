using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// One active-ragdoll drive (G9.10c, ADR 0235): an internal joint node a <see cref="PhysicalBoneSimulator3D"/> creates
/// (no owner: never saved, not in the editor's tree) holding a <see cref="PoseDrive"/> between a bone's body and its
/// parent's body (a local drive) or the world (a hold). The simulator writes its target and strength every fixed step
/// through <see cref="Drive"/>, straight into the constraint, without re-applying the joint's state.
/// </summary>
/// <remarks>
/// Being a joint gives it deferred creation, bodies leaving and returning, and waiting while neither body is dynamic.
/// It never excludes collisions (the simulator's exclusion group does) and never breaks.
/// </remarks>
internal sealed class BoneDrive3D : Joint3D
{
    private JointPull3D _pull = new() { TargetRotation = Quaternion.Identity };

    public BoneDrive3D()
    {
        ExcludeNodesFromCollision = false;
    }

    /// <summary>The drive is on (some part has a strength above 0).</summary>
    public bool IsDriving => (_pull.AngularFrequency > 0f && _pull.MaxTorque > 0f) || (_pull.LinearFrequency > 0f && _pull.MaxForce > 0f);

    /// <summary>The simulator gave it a target this simulation (its readbacks mean something), driving or not.</summary>
    public bool HasTarget { get; private set; }

    /// <summary>Body B's target rotation in body A's frame (the world for a hold).</summary>
    public Quaternion TargetRotation => _pull.TargetRotation;

    /// <summary>
    /// Sets the drive for the next step: body B's target rotation (and, for a hold, centre) in body A's frame (the world
    /// for a hold), and each part's frequency, damping ratio and maximum; a frequency of 0 turns that part off.
    /// </summary>
    public void Drive(Quaternion targetRotation, Vector3 targetPosition, float angularFrequency, float angularDampingRatio, float maxTorque,
        float linearFrequency, float linearDampingRatio, float maxForce)
    {
        _pull = new JointPull3D
        {
            TargetRotation = targetRotation,
            TargetPosition = targetPosition,
            AngularFrequency = angularFrequency,
            AngularDampingRatio = angularDampingRatio,
            MaxTorque = maxTorque,
            LinearFrequency = linearFrequency,
            LinearDampingRatio = linearDampingRatio,
            MaxForce = maxForce,
        };
        HasTarget = true;
        if (Record is { } record)
            Write(record, wake: IsDriving);
    }

    /// <summary>Turns the drive off and forgets its target (a held bone, or the simulation stopped).</summary>
    public void Stop()
    {
        HasTarget = false;
        if (!IsDriving)
            return;
        _pull.AngularFrequency = _pull.LinearFrequency = 0f;
        if (Record is { } record)
            Write(record, wake: true); // a body asleep in a perfect hold must wake to fall
    }

    /// <summary>How far body B's rotation is from its target, in degrees (0 while not created).</summary>
    public float GetErrorDegrees()
    {
        if (Record is not { HasJoint: true } record)
            return 0f;
        GetPoses(record, out _, out var a, out _, out var b);
        return float.RadiansToDegrees(PoseDrive.RotationError(b, Quaternion.Normalize(a * _pull.TargetRotation)).Length());
    }

    /// <summary>How far body B's centre is from its target position, in metres (0 while not created).</summary>
    public float GetPositionError()
    {
        if (Record is not { HasJoint: true } record)
            return 0f;
        GetPoses(record, out var a, out var rotation, out var b, out _);
        return Vector3.Distance(b, a + Vector3.Transform(_pull.TargetPosition, rotation));
    }

    private static void GetPoses(JointRecord3D record, out Vector3 positionA, out Quaternion rotationA, out Vector3 positionB, out Quaternion rotationB)
    {
        (positionA, rotationA) = (positionB, rotationB) = (Vector3.Zero, Quaternion.Identity);
        if (record.A is { } a)
            record.Space.GetPose(a, out positionA, out rotationA);
        if (record.B is { } b)
            record.Space.GetPose(b, out positionB, out rotationB);
    }

    internal override void CreateConstraints(JitterBackend3D backend, JointRecord3D record, JitterJoint3D joint) => joint.PoseDrive = backend.CreatePoseDrive(record);

    internal override void ApplyLive(JointRecord3D record, JitterJoint3D joint) => Write(record, wake: false);

    /// <summary>The drive as it is now.</summary>
    internal ref readonly JointPull3D Pull => ref _pull;

    // No debug shape: a drive is not a joint a person placed.
    internal override void DrawDebugShape(DebugLines lines, in Transform3D frame, Vector3 anchorB, float value, Vector4 color)
    {
    }

    internal override bool IsStretched(JointRecord3D record, Vector3 anchorA, Vector3 anchorB) => false;

    private void Write(JointRecord3D record, bool wake)
    {
        if (record is not { HasJoint: true, Space: var space })
            return;
        space.SetPull(record, _pull);
        // Waking also restarts the sleep timer: a driven body follows a moving target and must not fall asleep in a still
        // hold, and one whose drive stops must fall even if it had been still for long enough to sleep.
        if (wake)
            space.WakeBodyB(record);
    }
}
