using System.Numerics;

namespace MainframeEngine;

/// <summary>The physics state of one <see cref="Joint3D"/> in a <see cref="PhysicsSpace3D"/> (ADR 0211).</summary>
internal sealed class JointRecord3D(Joint3D node, PhysicsSpace3D space, long sequence)
{
    public readonly Joint3D Node = node;
    public readonly PhysicsSpace3D Space = space;
    public readonly long Sequence = sequence;

    /// <summary>The bodies joined (null: the world).</summary>
    public BodyRecord3D? A, B;

    public bool HasJoint;
    public bool Removed;
    public bool Broken;
    public bool InDirtyList;
    public bool LoggedError;

    /// <summary>The constraints are disabled (<see cref="Joint3D.Enabled"/> off or the node disabled); they are kept.</summary>
    public bool Disabled;

    /// <summary>The two bodies are in each other's <see cref="BodyRecord3D.Excluded"/> list for this joint.</summary>
    public bool Excluding;

    /// <summary>
    /// The authored frames: the joint's pose (and, for a type with a second anchor, that anchor) in each body's local
    /// space, captured on the first creation and kept while the paths stay the same. Re-creation (a body returning,
    /// Dynamic ↔ Kinematic, <see cref="Joint3D.Enabled"/>) joins the bodies there, with limits measured from that pose.
    /// </summary>
    public Vector3 FramePositionA, FramePositionB;
    public Quaternion FrameRotationA = Quaternion.Identity, FrameRotationB = Quaternion.Identity;
    public CollisionObject3D? FramedA, FramedB;
    public bool HasFrames;

    /// <summary>The distance between the two anchors at the authored pose (m).</summary>
    public float AuthoredLength;

    /// <summary>Applied force (N) and torque (N·m) when the joint broke.</summary>
    public float BrokenForce, BrokenTorque;

    /// <summary>What <see cref="JoltBackend3D"/> keeps for it: its <c>mfjolt_joint</c>, or 0.</summary>
    public nint Jolt;

    /// <summary>The joint's frame on body A (world space, the physics pose).</summary>
    public void GetFrameA(out Vector3 position, out Quaternion rotation) => GetFrame(A, FramePositionA, FrameRotationA, out position, out rotation);

    /// <summary>The joint's frame on body B (world space, the physics pose).</summary>
    public void GetFrameB(out Vector3 position, out Quaternion rotation) => GetFrame(B, FramePositionB, FrameRotationB, out position, out rotation);

    /// <summary>The rotation of frame B in frame A (the physics poses).</summary>
    public Quaternion GetRelativeRotation()
    {
        GetFrameA(out _, out var a);
        GetFrameB(out _, out var b);
        return JointMath.Relative(a, b);
    }

    private void GetFrame(BodyRecord3D? body, Vector3 localPosition, Quaternion localRotation, out Vector3 position, out Quaternion rotation)
    {
        if (body is null)
        {
            position = localPosition;
            rotation = localRotation;
            return;
        }

        Space.GetPose(body, out var origin, out var q);
        position = origin + Vector3.Transform(localPosition, q);
        rotation = q * localRotation;
    }
}

public sealed partial class PhysicsSpace3D
{
    private readonly List<JointRecord3D> _joints = [];
    private readonly List<JointRecord3D> _dirtyJoints = [];
    private readonly List<JointRecord3D> _brokenJoints = [];
    private readonly List<JointRecord3D> _breakable = [];
    private readonly int _substeps;
    private bool _retryPendingJoints;
    private long _jointSequence;
    private static int s_exclusionGroups;

    /// <summary>A number for bodies that never touch each other.</summary>
    internal static int NewExclusionGroup() => Interlocked.Increment(ref s_exclusionGroups);

    /// <summary>Joints in the space (created or waiting for their bodies).</summary>
    public int JointCount => _joints.Count + (Entities?.Joints.Count.All ?? 0);

    /// <summary>Joints that hold their bodies now.</summary>
    public int ActiveJointCount
    {
        get
        {
            var n = 0;
            foreach (var joint in _joints)
                if (joint.HasJoint)
                    n++;
            return n + (Entities?.Joints.Count.Holding ?? 0);
        }
    }

    /// <summary>Joints that broke so far (the dev overlay shows the rate).</summary>
    public long BrokenJointTotal { get; private set; }

    /// <summary>A joint of an entity broke.</summary>
    internal void CountBrokenJoint() => BrokenJointTotal++;

    internal JointRecord3D AddJoint(Joint3D node)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var record = new JointRecord3D(node, this, ++_jointSequence);
        _joints.Add(record);
        MarkJointDirty(record, recapture: true);
        return record;
    }

    internal void RemoveJoint(JointRecord3D record)
    {
        if (record.Removed)
            return;
        record.Removed = true;
        DestroyJoint(record);
        _joints.Remove(record);
    }

    /// <summary>Re-creates the joint at the next flush; <paramref name="recapture"/> takes new frames from the joint's pose.</summary>
    internal void MarkJointDirty(JointRecord3D record, bool recapture)
    {
        if (record.Removed)
            return;
        if (recapture)
            record.HasFrames = false;
        if (record.InDirtyList)
            return;
        record.InDirtyList = true;
        _dirtyJoints.Add(record);
    }

    /// <summary>A property that changes in place (enabled, exclusion, thresholds, limits, motor, spring).</summary>
    internal void OnJointPropertyChanged(JointRecord3D record)
    {
        if (record.HasJoint)
            ApplyJointState(record);
    }

    /// <summary>Force (N) the joint applied in the last substep.</summary>
    internal float GetJointForce(JointRecord3D record) => record.HasJoint ? JoltBackend3D.GetJointLoad(record).LinearImpulse / SubstepDelta : 0f;

    /// <summary>Torque (N·m) the joint applied in the last substep.</summary>
    internal float GetJointTorque(JointRecord3D record) => record.HasJoint ? JoltBackend3D.GetJointLoad(record).AngularImpulse / SubstepDelta : 0f;

    internal float SubstepDelta => _delta / _substeps;

    // A body changed between static, kinematic and dynamic: a joint with no dynamic body does nothing, so its
    // joints are re-created from their frames at the next flush (or wait until a body is dynamic again).
    private void OnJointBodyKindChanged(BodyRecord3D body)
    {
        if (_joints.Count == 0)
            return;
        _retryPendingJoints = true; // joints waiting because neither body was dynamic
        if (body.Joints is not { Count: > 0 } joints)
            return;
        foreach (var joint in joints)
            MarkJointDirty(joint, recapture: false);
    }

    // A body leaving the space: its joints are destroyed now (before the body goes) and wait for it (or another
    // body at the same path) to join again.
    private void DetachJoints(BodyRecord3D body)
    {
        if (body.Joints is not { Count: > 0 } joints)
            return;
        for (var i = joints.Count - 1; i >= 0; i--)
        {
            var joint = joints[i];
            DestroyJoint(joint);
            MarkJointDirty(joint, recapture: false);
        }
    }

    private void DestroyJoint(JointRecord3D record)
    {
        if (!record.HasJoint)
            return;
        SetExclusion(record, false);
        record.A?.Joints?.Remove(record);
        record.B?.Joints?.Remove(record);
        if (!_disposed)
            _backend.RemoveJoint(record);
        record.HasJoint = false;
        record.A = record.B = null;
        record.Disabled = false;
        _breakable.Remove(record);
    }

    private void FlushJoints()
    {
        if (_retryPendingJoints)
        {
            _retryPendingJoints = false;
            foreach (var joint in _joints)
                if (!joint.HasJoint && !joint.Broken && !joint.InDirtyList)
                {
                    joint.InDirtyList = true;
                    _dirtyJoints.Add(joint);
                }
        }

        if (_dirtyJoints.Count == 0)
            return;
        // Index loop: creating a joint never adds to the list, but keep it robust to re-entrant marks.
        for (var i = 0; i < _dirtyJoints.Count; i++)
        {
            var joint = _dirtyJoints[i];
            joint.InDirtyList = false;
            if (joint.Removed || joint.Broken)
                continue;
            DestroyJoint(joint);
            TryCreate(joint);
        }

        _dirtyJoints.Clear();
    }

    private void TryCreate(JointRecord3D record)
    {
        var node = record.Node;
        if (!TryResolve(record, node.NodeA, out var a) || !TryResolve(record, node.NodeB, out var b))
            return;
        if (a is null && b is null)
            return; // nothing to join yet (the editor warns): silent, as in 2D
        if (ReferenceEquals(a, b))
        {
            LogOnce(record, $"[Physics] Joint '{node.Name}': NodeA and NodeB are the same body; not created.");
            return;
        }

        if (!record.HasFrames || !ReferenceEquals(record.FramedA, a?.Node) || !ReferenceEquals(record.FramedB, b?.Node))
        {
            // Captured as soon as both bodies are there, even if the joint must wait (below): the authored pose is the
            // one the scene starts in, not wherever kinematic bodies happen to be when one turns dynamic (ragdolls).
            node.GlobalTransform.Decompose(out var position, out var rotation, out _);
            rotation = Quaternion.Normalize(rotation);
            var anchorB = node.GetAnchorB(node.GlobalTransform);
            LocalFrame(a, position, rotation, out record.FramePositionA, out record.FrameRotationA);
            LocalFrame(b, anchorB, rotation, out record.FramePositionB, out record.FrameRotationB);
            record.AuthoredLength = Vector3.Distance(position, anchorB);
            record.FramedA = a?.Node;
            record.FramedB = b?.Node;
            record.HasFrames = true;
        }

        // A joint without a dynamic body has nothing to move: wait until one is dynamic (OnJointBodyKindChanged retries).
        if (a?.Kind != PhysicsBodyKind.Dynamic && b?.Kind != PhysicsBodyKind.Dynamic)
            return;

        record.A = a;
        record.B = b;
        try
        {
            _backend.CreateJoint(record);
        }
        catch (ArgumentException e)
        {
            // Degenerate data (a zero axis, a non-finite pose): the joint stays pending until something changes.
            _backend.RemoveJoint(record);
            record.A = record.B = null;
            LogOnce(record, $"[Physics] Joint '{node.Name}' is invalid ({e.Message}); not created.");
            return;
        }

        record.HasJoint = true;
        if (a is not null)
            (a.Joints ??= []).Add(record);
        if (b is not null)
            (b.Joints ??= []).Add(record);
        record.LoggedError = false;
        record.Disabled = false;
        ApplyJointState(record);
    }

    /// <summary>Enabled state, collision exclusion, breakable/spring membership and the type's live properties.</summary>
    private void ApplyJointState(JointRecord3D record)
    {
        var node = record.Node;
        var disabled = !node.Enabled || node.ResolvedProcessMode == ProcessMode.Disabled;
        if (disabled != record.Disabled)
        {
            record.Disabled = disabled;
            JoltBackend3D.SetJointEnabled(record, !disabled);
        }

        SetExclusion(record, !disabled && node.ExcludeNodesFromCollision);
        SetMember(_breakable, record, node.BreakForce > 0f || node.BreakTorque > 0f);
        JoltBackend3D.SetJoint(record);
        WakeJointBodies(record);
    }

    /// <summary>The target and strength of a <see cref="BoneDrive3D"/>, for the next step; wakes nothing.</summary>
    internal static void SetPull(JointRecord3D record, in JointPull3D pull) => JoltBackend3D.SetPull(record, pull);

    internal void WakeBodyB(JointRecord3D record)
    {
        if (record.B is { HasBody: true } b)
            _backend.Wake(b);
    }

    internal void GetPose(BodyRecord3D record, out Vector3 position, out Quaternion rotation) => _backend.GetPose(record, out position, out rotation);

    private static void SetMember(List<JointRecord3D> list, JointRecord3D record, bool member)
    {
        var index = list.IndexOf(record);
        if (member && index < 0)
            list.Add(record);
        else if (!member && index >= 0)
            list.RemoveAt(index);
    }

    private void WakeJointBodies(JointRecord3D record)
    {
        if (record.A is { HasBody: true, Kind: not PhysicsBodyKind.Static } a)
            _backend.Wake(a);
        if (record.B is { HasBody: true, Kind: not PhysicsBodyKind.Static } b)
            _backend.Wake(b);
    }

    // False: the path names something that cannot be joined yet (missing, not in this space, not a body).
    private bool TryResolve(JointRecord3D record, NodePath path, out BodyRecord3D? body)
    {
        body = null;
        if (path.IsEmpty)
            return true;
        switch (record.Node.GetNodeOrNull(path))
        {
            case null:
                return false; // not in the tree (yet): wait
            case PhysicsBody3D { Record: { HasBody: true } found } when ReferenceEquals(found.Space, this):
                body = found;
                return true;
            case PhysicsBody3D { Record: null }:
                return false; // disabled or not yet added: wait for it to join
            case PhysicsBody3D:
                LogOnce(record, $"[Physics] Joint '{record.Node.Name}': '{path}' is in another world; not created.");
                return false;
            default:
                LogOnce(record, $"[Physics] Joint '{record.Node.Name}': '{path}' is not a PhysicsBody3D; not created.");
                return false;
        }
    }

    private static void LogOnce(JointRecord3D record, string message)
    {
        if (record.LoggedError)
            return;
        record.LoggedError = true;
        Log.Error(message);
    }

    // The joint's pose in the body's frame, where the body is authored to be: a kinematic body's node move is only a
    // target until the step applies it (a ragdoll moved to its spawn point right after it was added), so its node pose
    // counts, not where the library still has it.
    private void LocalFrame(BodyRecord3D? record, Vector3 position, Quaternion rotation, out Vector3 localPosition,
        out Quaternion localRotation)
    {
        var origin = Vector3.Zero;
        var orientation = Quaternion.Identity;
        if (record is { HasTarget: true })
        {
            origin = record.TargetPosition;
            orientation = record.TargetRotation;
        }
        else if (record is { TransformDirty: true })
        {
            record.Node.GlobalTransform.Decompose(out origin, out orientation, out _);
        }
        else if (record is not null)
        {
            _backend.GetPose(record, out origin, out orientation);
        }

        var inverse = Quaternion.Conjugate(Quaternion.Normalize(orientation));
        localPosition = Vector3.Transform(position - origin, inverse);
        localRotation = Quaternion.Normalize(inverse * rotation);
    }

    // ---- collision exclusion ----------------------------------------------------------------------------------------

    private void SetExclusion(JointRecord3D record, bool exclude)
    {
        if (record.Excluding == exclude)
            return;
        if (record.A is not { } a || record.B is not { } b)
        {
            record.Excluding = false; // the world collides with nothing anyway
            return;
        }

        record.Excluding = exclude;
        if (exclude)
        {
            a.Excluded = With(a.Excluded, b);
            b.Excluded = With(b.Excluded, a);
        }
        else
        {
            a.Excluded = Without(a.Excluded, b);
            b.Excluded = Without(b.Excluded, a);
        }

        if (a.HasBody)
            _backend.OnExclusionsChanged(a, exclude);
        if (b.HasBody)
            _backend.OnExclusionsChanged(b, exclude);
    }

    // Copy-on-write: a library's worker threads may read the old array during a step (this runs between steps).
    private static BodyRecord3D[] With(BodyRecord3D[]? list, BodyRecord3D other)
    {
        var length = list?.Length ?? 0;
        var result = new BodyRecord3D[length + 1];
        list?.CopyTo(result, 0);
        result[length] = other;
        return result;
    }

    private static BodyRecord3D[]? Without(BodyRecord3D[]? list, BodyRecord3D other)
    {
        if (list is null)
            return null;
        var index = Array.IndexOf(list, other);
        if (index < 0)
            return list;
        if (list.Length == 1)
            return null;
        var result = new BodyRecord3D[list.Length - 1];
        Array.Copy(list, 0, result, 0, index);
        Array.Copy(list, index + 1, result, index, list.Length - index - 1);
        return result;
    }

    // ---- per step ---------------------------------------------------------------------------------------------------

    // After the step: joints over their force or torque threshold break (destroyed now, Broken dispatched after the
    // body signals). Reverse loop: breaking removes the joint from the list.
    private void CheckJointBreaks(float delta)
    {
        if (_breakable.Count == 0)
            return;
        var substep = delta / _substeps;
        for (var i = _breakable.Count - 1; i >= 0; i--)
        {
            var joint = _breakable[i];
            if (joint.Disabled || !joint.HasJoint)
                continue;
            var node = joint.Node;
            var load = JoltBackend3D.GetJointLoad(joint);
            var force = load.LinearImpulse / substep;
            var torque = load.AngularImpulse / substep;
            if (!(node.BreakForce > 0f && force > node.BreakForce) && !(node.BreakTorque > 0f && torque > node.BreakTorque))
                continue;
            joint.BrokenForce = force;
            joint.BrokenTorque = torque;
            DestroyJoint(joint);
            joint.Broken = true;
            BrokenJointTotal++;
            _brokenJoints.Add(joint);
        }
    }

    private void DispatchJointBreaks()
    {
        if (_brokenJoints.Count == 0)
            return;
        if (_brokenJoints.Count > 1)
            _brokenJoints.Sort(JointOrder.Instance); // creation order
        // Index loop: a handler may break or free other joints. A freed joint is skipped, and so is one a body signal
        // handler rebuilt since it broke (no longer broken).
        for (var i = 0; i < _brokenJoints.Count; i++)
            if (_brokenJoints[i] is { Removed: false, Broken: true } joint)
                joint.Node.EmitBroken();
        _brokenJoints.Clear();
    }

    private sealed class JointOrder : IComparer<JointRecord3D>
    {
        public static readonly JointOrder Instance = new();

        public int Compare(JointRecord3D? x, JointRecord3D? y) => x!.Sequence.CompareTo(y!.Sequence);
    }

    // ---- debug draw -------------------------------------------------------------------------------------------------

    private static readonly Vector4 JointColor = new(1f, 0.75f, 0.2f, 1f);
    private static readonly Vector4 StretchedJointColor = new(1f, 0.25f, 0.2f, 1f);
    private static readonly Vector4 InactiveJointColor = new(0.55f, 0.55f, 0.6f, 1f);

    private void DrawJointsDebug(DebugLines lines)
    {
        foreach (var joint in _joints)
        {
            var node = joint.Node;
            if (!node.IsVisibleInTree())
                continue;
            if (!joint.HasJoint)
            {
                node.DrawDebug(lines, InactiveJointColor); // pending (edit mode, missing bodies) or broken: greyed
                continue;
            }

            JointFrames(joint, out var frame, out var anchorB);
            var color = joint.Disabled ? InactiveJointColor : node.IsStretched(joint, frame.Origin, anchorB) ? StretchedJointColor : JointColor;
            node.DrawDebugShape(lines, frame, anchorB, node.GetDebugValue(joint), color);
        }

        Entities?.Joints.DrawDebug(lines, JointColor);
    }

    /// <summary>The joint's frame on body A and its anchor on body B at the bodies' interpolated (rendered) poses.</summary>
    internal static void JointFrames(JointRecord3D joint, out Transform3D frame, out Vector3 anchorB)
    {
        InterpolatedFrame(joint.A, joint.FramePositionA, joint.FrameRotationA, out var positionA, out var rotationA);
        InterpolatedFrame(joint.B, joint.FramePositionB, joint.FrameRotationB, out anchorB, out _);
        frame = Transform3D.FromTrs(positionA, rotationA, Vector3.One);
    }

    // A body's frame at its interpolated (rendered) pose, so the lines match what is drawn.
    private static void InterpolatedFrame(BodyRecord3D? body, Vector3 localPosition, Quaternion localRotation, out Vector3 position,
        out Quaternion rotation)
    {
        if (body is null)
        {
            position = localPosition;
            rotation = localRotation;
            return;
        }

        body.Node.GlobalTransform.Decompose(out var origin, out var q, out _);
        q = Quaternion.Normalize(q);
        position = origin + Vector3.Transform(localPosition, q);
        rotation = q * localRotation;
    }
}
