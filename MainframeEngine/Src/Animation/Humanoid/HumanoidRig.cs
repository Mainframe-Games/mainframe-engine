using System.Numerics;

namespace MainframeEngine;

/// <summary>What a rig's rest pose looks like, from its upper arms' angle below horizontal.</summary>
public enum RestPoseKind : byte
{
    /// <summary>Arms within 15° of horizontal.</summary>
    TPose,

    /// <summary>Arms 15–65° below horizontal.</summary>
    APose,

    /// <summary>Anything else (arms down, raised, or unmapped).</summary>
    Other,
}

/// <summary>A rig's sizes in metres, measured on its rest pose.</summary>
/// <param name="Height">Ground to the highest bone.</param>
/// <param name="HipHeight">Ground to the hips bone.</param>
/// <param name="LegLength">Upper leg plus lower leg (hip to ankle).</param>
/// <param name="ArmLength">Upper arm plus lower arm (shoulder joint to wrist).</param>
/// <param name="ShoulderWidth">Between the two upper arm joints.</param>
public readonly record struct HumanoidProportions(float Height, float HipHeight, float LegLength, float ArmLength, float ShoulderWidth);

/// <summary>
/// A <see cref="HumanoidMap"/> bound to one skeleton's rest pose (G1c, ADR 0281): turns canonical joint angles into the rig's
/// local bone rotations and back. Built once per skeleton (the frames depend only on the rest pose). A rig can also be
/// made of <see cref="Node3D"/> joints with no skeleton (G1g): see the <see cref="HumanoidRig(Node3D, HumanoidMap, Vector3?)"/>
/// constructor.
/// </summary>
/// <remarks>
/// <para>The rig's character frame <see cref="CharacterRotation"/> maps the canonical axes (Y up, +Z forward, +X left) into
/// skeleton space, from the rest pose: up from the ankles to the hips, left from the right to the left upper leg.</para>
/// <para>In the canonical T-pose every bone's global rotation is identity. The rig's T-pose is its rest with the legs and
/// arms straightened (<see cref="HumanoidBones.IsDirectionCorrected"/>: each turned by the shortest arc from its rest
/// direction to the canonical one), every other bone keeping its rest relation to its parent; that is how an A-pose rig
/// takes the same angles as a T-pose rig. A canonical pose with global rotations <c>P</c> gives a mapped rig bone the global
/// rotation <c>C·P·K</c>, where <c>C</c> is the character frame and <c>K = Q_fix·C⁻¹·G_rest</c>; unmapped rig bones keep
/// their rest local rotation.</para>
/// </remarks>
public sealed class HumanoidRig
{
    private readonly int[] _rigIndex = new int[HumanoidBones.Count];
    private readonly Quaternion[] _fix = new Quaternion[HumanoidBones.Count];
    private readonly Quaternion[] _k = new Quaternion[HumanoidBones.Count];
    private readonly HumanoidBone?[] _canonicalOf;
    private readonly Quaternion[] _restLocal;
    private readonly Quaternion[] _restGlobal;
    private readonly Vector3[] _restPosition;
    private readonly Vector3[] _restLocalPosition;
    private readonly int[] _order;
    private readonly Quaternion _c;
    private readonly Quaternion _cInverse;
    private readonly RigJoints _joints;
    private readonly int[] _parents;
    private readonly ulong _used; // canonical bones the rig has, or has something below
    private readonly Transform3D? _hipsParentInverse; // of the joint above the hips, at rest

    // Scratch for the 0 B whole-pose paths.
    private readonly Quaternion[] _rigGlobal;
    private readonly Quaternion[] _canonicalGlobal = new Quaternion[HumanoidBones.Count];

    public HumanoidRig(Skeleton3D skeleton, HumanoidMap map)
        : this(new SkeletonJoints(skeleton ?? throw new ArgumentNullException(nameof(skeleton))), map, map)
    {
    }

    /// <summary>A rig of the bones of <paramref name="pose"/>, which an entity has (docs/animation/entities.md).</summary>
    /// <param name="pose">The pose it reads and writes. A new rig is needed when its <see cref="SkeletonPose.BonesVersion"/> changes.</param>
    /// <param name="map">Which bone is which.</param>
    /// <param name="metresPerUnit">The size of a unit of the skeleton in the world: the scale of its entity.</param>
    public HumanoidRig(SkeletonPose pose, HumanoidMap map, float metresPerUnit = 1f)
        : this(new PoseJoints(pose ?? throw new ArgumentNullException(nameof(pose)), metresPerUnit), map, map)
    {
    }

    /// <summary>
    /// A rig of <see cref="Node3D"/> joints under <paramref name="jointsRoot"/> (G1g: MOTH's robots, the <c>Ragdoll3D</c>
    /// mannequin), for a <paramref name="map"/> whose names are node paths relative to the root. Hips and both upper and
    /// lower legs are required. A leg with no <see cref="HumanoidBone.LeftFoot"/>/<see cref="HumanoidBone.RightFoot"/> ends
    /// at a virtual joint <paramref name="legEndOffset"/> from its lower leg (lower-leg local space; default: the upper leg's
    /// length along the hip-to-knee direction), which takes no writes. The rest pose is the joints' local transforms now;
    /// whole-pose writes set only mapped joints, so unmapped ancestors (a game's body node) stay the game's.
    /// </summary>
    public HumanoidRig(Node3D jointsRoot, HumanoidMap map, Vector3? legEndOffset = null)
        : this(NodeJointsFor(jointsRoot, map, legEndOffset, out var lookup), map, lookup)
    {
    }

    internal HumanoidRig(PoseJoints joints, HumanoidMap map)
        : this(joints, map, map)
    {
    }

    private HumanoidRig(RigJoints joints, HumanoidMap map, HumanoidMap lookup)
    {
        ArgumentNullException.ThrowIfNull(map);
        _joints = joints;
        Map = map;

        var count = joints.Count;
        _rigGlobal = new Quaternion[count];
        _canonicalOf = new HumanoidBone?[count];
        _restLocal = new Quaternion[count];
        _restGlobal = new Quaternion[count];
        _restPosition = new Vector3[count];
        _restLocalPosition = new Vector3[count];
        var depth = new int[count];
        _parents = new int[count];
        for (var i = 0; i < count; i++)
        {
            var rest = joints.GetRest(i);
            _restLocal[i] = rest.Basis.GetRotation();
            _restLocalPosition[i] = rest.Origin;
            _parents[i] = joints.GetParent(i);
            var global = joints.GetGlobalRest(i);
            _restGlobal[i] = global.Basis.GetRotation();
            _restPosition[i] = global.Origin;
            for (var p = joints.GetParent(i); p >= 0; p = joints.GetParent(p))
                depth[i]++;
        }

        _order = [.. Enumerable.Range(0, count).OrderBy(i => depth[i])];

        foreach (var bone in HumanoidBones.All)
        {
            var index = lookup.Get(bone) is { } name ? joints.Find(name) : -1;
            _rigIndex[(int)bone] = index;
            if (index < 0)
                continue;
            _canonicalOf[index] = bone;
            MappedBones |= 1UL << (int)bone;
        }

        foreach (var required in new[]
                 {
                     HumanoidBone.Hips, HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg, HumanoidBone.LeftFoot,
                     HumanoidBone.RightFoot,
                 })
        {
            if (_rigIndex[(int)required] < 0)
                throw new ArgumentException($"The humanoid map has no {required} on this skeleton.", nameof(map));
        }

        foreach (var bone in HumanoidBones.All)
            if (_rigIndex[(int)bone] >= 0)
                for (HumanoidBone? at = bone; at is { } used; at = HumanoidBones.GetParent(used))
                    _used |= 1UL << (int)used;
        if (_parents[_rigIndex[(int)HumanoidBone.Hips]] is var aboveHips and >= 0)
            _hipsParentInverse = joints.GetGlobalRest(aboveHips).AffineInverse();

        MetresPerUnit = joints.MetresPerUnit;
        _c = CharacterFrame();
        _cInverse = Quaternion.Conjugate(_c);

        foreach (var bone in HumanoidBones.All)
        {
            var fix = HumanoidBones.GetParent(bone) is { } parent ? _fix[(int)parent] : Quaternion.Identity;
            if (HumanoidBones.IsDirectionCorrected(bone) && RestDirection(bone) is { } direction)
                fix = FromTo(direction, HumanoidBones.GetDirection(bone));
            _fix[(int)bone] = fix;
            var index = _rigIndex[(int)bone];
            if (index >= 0)
                _k[(int)bone] = Quaternion.Normalize(fix * _cInverse * _restGlobal[index]);
        }

        (RestKind, RestArmAngle) = MeasureRestKind();
        Proportions = MeasureProportions();
    }

    /// <summary>The skeleton the rig is bound to. Throws for a rig of nodes (<see cref="JointsRoot"/>) and of a <see cref="SkeletonPose"/>.</summary>
    public Skeleton3D Skeleton =>
        (_joints as SkeletonJoints)?.Skeleton ?? throw new InvalidOperationException("This rig has no Skeleton3D.");

    /// <summary>The bones that the rig reads and writes. Throws for a rig of nodes (<see cref="JointsRoot"/>).</summary>
    public SkeletonPose Pose => _joints switch
    {
        PoseJoints joints => joints.Pose,
        SkeletonJoints joints => joints.Skeleton.Pose,
        _ => throw new InvalidOperationException("This rig has nodes for joints, and no skeleton."),
    };

    /// <summary>The root of a rig of nodes, or null for a skeleton rig.</summary>
    public Node3D? JointsRoot => (_joints as NodeJoints)?.Root;

    internal RigJoints Joints => _joints;

    /// <summary>The joint node of a mapped canonical bone on a rig of nodes, or null (unmapped, a virtual leg end, a skeleton).</summary>
    public Node3D? GetJointNode(HumanoidBone bone) =>
        _joints is NodeJoints nodes && _rigIndex[(int)bone] >= 0 ? nodes.GetNode(_rigIndex[(int)bone]) : null;

    /// <summary>A rig joint's current transform in the rig's space (the skeleton's, or the joints root's).</summary>
    public Transform3D GetJointGlobalPose(int rigJoint) => _joints.GetGlobalPose(rigJoint);

    /// <summary>The map the rig uses.</summary>
    public HumanoidMap Map { get; }

    /// <summary>Rotation from the canonical axes to the skeleton's (the character frame).</summary>
    public Quaternion CharacterRotation => _c;

    /// <summary>World metres per skeleton unit (the skeleton's global scale; 0.01 for a centimetre rig imported at 0.01).</summary>
    public float MetresPerUnit { get; }

    /// <summary>The rest pose's kind, from <see cref="RestArmAngle"/>.</summary>
    public RestPoseKind RestKind { get; }

    /// <summary>The upper arms' mean angle below horizontal in the rest pose (degrees; NaN when unmapped).</summary>
    public float RestArmAngle { get; }

    /// <summary>The rig's sizes in metres.</summary>
    public HumanoidProportions Proportions { get; }

    /// <summary>The rig bone index of <paramref name="bone"/>, or −1 when unmapped.</summary>
    public int GetRigBone(HumanoidBone bone) => _rigIndex[(int)bone];

    /// <summary>The canonical bone a rig bone is mapped to, or null.</summary>
    public HumanoidBone? GetCanonicalBone(int rigBone) => _canonicalOf[rigBone];

    // ── Single bones ────────────────────────────────────────────────────────

    /// <summary>
    /// The rig-local rotation of <paramref name="bone"/> for <paramref name="angles"/>, with every other bone in the canonical
    /// T-pose. Throws for an unmapped bone. For <see cref="HumanoidBone.Hips"/> the angles are read as yaw (twist), roll
    /// (abduct) and pitch (flex), composed as <see cref="HipsRotation"/>; use <see cref="ApplyPose"/> for whole poses.
    /// </summary>
    public Quaternion ToBoneRotation(HumanoidBone bone, in JointAngles angles)
    {
        var index = RequireRigBone(bone);
        var local = JointRotation(bone, angles);
        return Quaternion.Normalize(Quaternion.Conjugate(ParentFrame(index)) * _c * local * _k[(int)bone]);
    }

    /// <summary>The inverse of <see cref="ToBoneRotation"/>: a rig-local rotation of <paramref name="bone"/> as joint angles.</summary>
    public JointAngles FromBoneRotation(HumanoidBone bone, Quaternion local)
    {
        var index = RequireRigBone(bone);
        var canonical = _cInverse * ParentFrame(index) * local * Quaternion.Conjugate(_k[(int)bone]);
        return JointAnglesOf(bone, canonical);
    }

    /// <summary>
    /// <paramref name="canonicalDirection"/> (a direction in the canonical T-pose frame of <paramref name="bone"/>, e.g. +Z,
    /// the knee's forward) turned by the bone's current pose into skeleton space.
    /// </summary>
    public Vector3 CurrentDirection(HumanoidBone bone, Vector3 canonicalDirection)
    {
        var index = RequireRigBone(bone);
        var global = _joints.GetGlobalPose(index).Basis.GetRotation();
        var canonical = Quaternion.Normalize(_cInverse * global * Quaternion.Conjugate(_k[(int)bone]));
        return Vector3.Transform(Vector3.Transform(canonicalDirection, canonical), _c);
    }

    /// <summary>A position in the character's canonical space (metres, from the skeleton origin) in skeleton space.</summary>
    public Vector3 ToSkeletonSpace(Vector3 canonicalPosition) => Vector3.Transform(canonicalPosition, _c) / MetresPerUnit;

    /// <summary>The inverse of <see cref="ToSkeletonSpace"/>: a skeleton-space position in the character's canonical space (metres).</summary>
    public Vector3 ToCharacterSpace(Vector3 skeletonPosition) => Vector3.Transform(skeletonPosition, _cInverse) * MetresPerUnit;

    // The T-pose global rotation of a rig bone's parent (skeleton space): a mapped ancestor's C·K times the rest locals of
    // the unmapped bones below it, or the rest when no ancestor is mapped.
    private Quaternion ParentFrame(int index)
    {
        var parent = _joints.GetParent(index);
        var chain = Quaternion.Identity;
        for (var at = parent; at >= 0; at = _joints.GetParent(at))
        {
            if (_canonicalOf[at] is { } mapped)
                return _c * _k[(int)mapped] * chain;
            chain = _restLocal[at] * chain;
        }

        return chain;
    }

    private int RequireRigBone(HumanoidBone bone) =>
        _rigIndex[(int)bone] is var index and >= 0
            ? index
            : throw new ArgumentException($"{bone} is not mapped on this rig.", nameof(bone));

    // ── Whole poses ─────────────────────────────────────────────────────────

    /// <summary>
    /// Poses the rig as <paramref name="pose"/>: every mapped bone's rotation, the hips' position, every other bone at its
    /// rest (a rig of nodes leaves its unmapped joints alone). Canonical bones the rig lacks pass their rotation on to their
    /// mapped children. Allocates nothing.
    /// </summary>
    public void ApplyPose(HumanoidPose pose) => ApplyPose(pose, ulong.MaxValue, 1f, full: true);

    /// <summary>
    /// Poses only the mapped canonical bones whose bit is set in <paramref name="writeMask"/> (bit <c>1 &lt;&lt; bone</c>),
    /// blended from their current rotation by <paramref name="weight"/> (0–1); every other joint keeps what it has, and the
    /// hips' position is written only with the hips. Allocates nothing.
    /// </summary>
    internal void ApplyPose(HumanoidPose pose, ulong writeMask, float weight) => ApplyPose(pose, writeMask, weight, full: false);

    private void ApplyPose(HumanoidPose pose, ulong writeMask, float weight, bool full)
    {
        ArgumentNullException.ThrowIfNull(pose);
        var global = CanonicalGlobals(pose, _canonicalGlobal);
        var rigGlobal = _rigGlobal;
        var writesUnmapped = full && _joints.WritesUnmapped;
        // A skeleton's arrays are written directly: one check for the whole pose, not one a bone.
        var (positions, rotations) = _joints.OpenPose();
        foreach (var i in _order)
        {
            var parent = _parents[i];
            var parentGlobal = parent >= 0 ? rigGlobal[parent] : Quaternion.Identity;
            var mapped = _canonicalOf[i];
            var writes = mapped is { } b ? (writeMask & (1UL << (int)b)) != 0 : writesUnmapped;
            if (!writes)
            {
                // A whole-pose write keeps unmapped joints at rest; a masked one leaves every unwritten joint as it is.
                rigGlobal[i] = parentGlobal * (full ? _restLocal[i] : rotations is null ? _joints.GetPoseRotation(i) : rotations[i]);
                continue;
            }

            var target = mapped is { } bone
                ? Quaternion.Normalize(_c * global[(int)bone] * _k[(int)bone])
                : parentGlobal * _restLocal[i];
            var local = Quaternion.Normalize(Quaternion.Conjugate(parentGlobal) * target);
            if (weight < 1f)
            {
                local = Quaternion.Normalize(Quaternion.Slerp(rotations is null ? _joints.GetPoseRotation(i) : rotations[i], local, Math.Max(weight, 0f)));
                target = parentGlobal * local;
            }

            rigGlobal[i] = target;
            if (rotations is null)
                _joints.SetPoseRotation(i, local);
            else
                rotations[i] = local;
            if (!full)
                continue;
            if (positions is null)
                _joints.SetPosePosition(i, _restLocalPosition[i]);
            else
                positions[i] = _restLocalPosition[i];
        }

        if ((writeMask & 1UL) != 0)
            WriteHips(pose, weight, positions);
        _joints.PoseWritten();
    }

    private void WriteHips(HumanoidPose pose, float weight, Vector3[]? positions)
    {
        var hips = _rigIndex[(int)HumanoidBone.Hips];
        var position = _restPosition[hips] + Vector3.Transform(pose.Hips.Offset, _c) / MetresPerUnit;
        if (_hipsParentInverse is { } inverse)
            position = inverse.TransformPoint(position);
        if (weight < 1f)
            position = Vector3.Lerp(positions is null ? _joints.GetPosePosition(hips) : positions[hips], position, Math.Max(weight, 0f));
        if (positions is null)
            _joints.SetPosePosition(hips, position);
        else
            positions[hips] = position;
    }

    // ── For the walkers ─────────────────────────────────────────────────────

    /// <summary>A mapped bone's rest position in the character's canonical space (metres, from the rig's origin).</summary>
    internal Vector3 RestCanonicalPosition(HumanoidBone bone) => ToCharacterSpace(_restPosition[RequireRigBone(bone)]);

    /// <summary>A rig joint's local pose rotation, as last written.</summary>
    internal Quaternion PoseRotation(int rigJoint) => _joints.GetPoseRotation(rigJoint);

    /// <summary>A rig joint's local pose position, as last written.</summary>
    internal Vector3 PosePosition(int rigJoint) => _joints.GetPosePosition(rigJoint);

    /// <summary>The bone is where a leg without a foot ends (it takes no writes).</summary>
    internal bool IsVirtual(HumanoidBone bone) => _rigIndex[(int)bone] >= 0 && _joints.IsEnd(_rigIndex[(int)bone]);

    /// <summary>The world transform of the rig's space: the skeleton's, or the joints root's.</summary>
    internal Transform3D SpaceTransform => _joints.Space;

    /// <summary>Reads the rig's current pose as a canonical pose (unmapped canonical bones read as zero).</summary>
    public HumanoidPose ReadPose()
    {
        var pose = new HumanoidPose();
        ReadPose(pose);
        return pose;
    }

    /// <summary>Reads the rig's current pose into <paramref name="into"/> (unmapped canonical bones read as zero). Allocates nothing.</summary>
    public void ReadPose(HumanoidPose into) => ReadPose(into, ulong.MaxValue);

    /// <summary>The canonical bones this rig has, a bit each.</summary>
    internal ulong MappedBones { get; }

    /// <summary><see cref="ReadPose(HumanoidPose)"/> for the bones in the mask <paramref name="bones"/>; what the others get is undefined.</summary>
    internal void ReadPose(HumanoidPose into, ulong bones)
    {
        ArgumentNullException.ThrowIfNull(into);
        var rigGlobal = _rigGlobal;
        var (_, rotations) = _joints.OpenPose();
        foreach (var i in _order)
        {
            var parent = _parents[i];
            var local = rotations is null ? _joints.GetPoseRotation(i) : rotations[i];
            rigGlobal[i] = parent >= 0 ? rigGlobal[parent] * local : local;
        }

        var global = _canonicalGlobal;
        for (var b = 0; b < HumanoidBones.Count; b++)
        {
            var bone = (HumanoidBone)b;
            var parentGlobal = HumanoidBones.GetParent(bone) is { } parent ? global[(int)parent] : Quaternion.Identity;
            var index = _rigIndex[b];
            if (index < 0)
            {
                global[b] = parentGlobal;
                into[bone] = default;
                continue;
            }

            global[b] = Quaternion.Normalize(_cInverse * rigGlobal[index] * Quaternion.Conjugate(_k[b]));
            if (bone == HumanoidBone.Hips || (bones & (1UL << b)) == 0)
                continue;
            into[bone] = JointAnglesOf(bone, Quaternion.Conjugate(parentGlobal) * global[b]);
        }

        var hips = _rigIndex[(int)HumanoidBone.Hips];
        var hipsAngles = HipsAnglesOf(global[(int)HumanoidBone.Hips]);
        var offset = Vector3.Transform(_joints.GetGlobalPose(hips).Origin - _restPosition[hips], _cInverse) * MetresPerUnit;
        into.Hips = new HipsPose(offset, hipsAngles.Yaw, hipsAngles.Pitch, hipsAngles.Roll);
    }

    /// <summary>The rig's own rest pose as a canonical pose (the <c>rest</c> named pose).</summary>
    public HumanoidPose RestPose()
    {
        var saved = _joints.SavePoses();
        _joints.ResetPoses();
        var pose = ReadPose();
        _joints.RestorePoses(saved);
        return pose;
    }

    // Global rotations of the canonical bones the rig uses (canonical space) for a pose, into global.
    private Quaternion[] CanonicalGlobals(HumanoidPose pose, Quaternion[] global)
    {
        global[0] = HipsRotation(pose.Hips);
        for (var b = 1; b < HumanoidBones.Count; b++)
        {
            if ((_used & (1UL << b)) == 0)
                continue; // most rigs have no fingers
            var bone = (HumanoidBone)b;
            var parent = HumanoidBones.GetParent(bone)!.Value;
            global[b] = Quaternion.Normalize(global[(int)parent] * JointRotation(bone, pose[bone]));
        }

        return global;
    }

    // ── Angle conventions ───────────────────────────────────────────────────

    /// <summary>
    /// The canonical local rotation of <paramref name="bone"/> for <paramref name="angles"/>: intrinsic twist, then abduct,
    /// then flex about the bone's joint-frame axes. Hinges use flex only.
    /// </summary>
    public static Quaternion JointRotation(HumanoidBone bone, in JointAngles angles)
    {
        if (bone == HumanoidBone.Hips)
            return HipsRotation(new HipsPose(default, angles.Twist, angles.Flex, angles.Abduct));
        var flex = Rotation(HumanoidBones.GetAxis(bone, JointComponent.Flex), angles.Flex);
        if (HumanoidBones.IsHinge(bone))
            return flex;
        var twist = Rotation(HumanoidBones.GetAxis(bone, JointComponent.Twist), angles.Twist);
        var abduct = Rotation(HumanoidBones.GetAxis(bone, JointComponent.Abduct), angles.Abduct);
        return Quaternion.Normalize(twist * abduct * flex);
    }

    /// <summary>
    /// The inverse of <see cref="JointRotation"/> for any rotation (hinges included: off-axis motion shows up in abduct and
    /// twist, which checks report). At abduct ±90° the decomposition is singular; twist is then 0.
    /// </summary>
    public static JointAngles JointAnglesOf(HumanoidBone bone, Quaternion canonicalLocal)
    {
        if (bone == HumanoidBone.Hips)
        {
            var (yaw, pitch, roll) = HipsAnglesOf(canonicalLocal);
            return new JointAngles(pitch, roll, yaw);
        }

        var (t, a, f) = Decompose(canonicalLocal, HumanoidBones.GetAxis(bone, JointComponent.Twist),
            HumanoidBones.GetAxis(bone, JointComponent.Abduct), HumanoidBones.GetAxis(bone, JointComponent.Flex));
        return new JointAngles(f, a, t);
    }

    /// <summary>The flex of <see cref="JointAnglesOf"/> alone.</summary>
    internal static float FlexOf(HumanoidBone bone, Quaternion canonicalLocal)
    {
        var first = HumanoidBones.GetAxis(bone, JointComponent.Twist);
        var second = HumanoidBones.GetAxis(bone, JointComponent.Abduct);
        var third = HumanoidBones.GetAxis(bone, JointComponent.Flex);
        // The turned second and third axes seen along the first, as in Decompose.
        var along = Vector3.Transform(first, Quaternion.Conjugate(Quaternion.Normalize(canonicalLocal)));
        var (x, y) = (Vector3.Dot(along, first), Vector3.Dot(along, second));
        if (x * x + y * y < 2e-6f)
            return JointAnglesOf(bone, canonicalLocal).Flex;
        var sign = Vector3.Dot(first, Vector3.Cross(second, third)) < 0f ? -1f : 1f;
        return sign * MathF.Atan2(-y, x) * (180f / MathF.PI);
    }

    /// <summary>The hips' canonical global rotation: intrinsic yaw (turn left), pitch (lean forward), roll (lean left).</summary>
    public static Quaternion HipsRotation(in HipsPose hips) =>
        Quaternion.Normalize(Rotation(Vector3.UnitY, hips.Yaw) * Rotation(Vector3.UnitX, hips.Pitch) *
                             Rotation(-Vector3.UnitZ, hips.Roll));

    /// <summary>The inverse of <see cref="HipsRotation"/> (offset not included).</summary>
    public static (float Yaw, float Pitch, float Roll) HipsAnglesOf(Quaternion rotation)
    {
        var (yaw, pitch, roll) = Decompose(rotation, Vector3.UnitY, Vector3.UnitX, -Vector3.UnitZ);
        return (yaw, pitch, roll);
    }

    private static Quaternion Rotation(Vector3 axis, float degrees) =>
        degrees == 0f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis, degrees * (MathF.PI / 180f));

    // q = R(first, x)·R(second, y)·R(third, z) about three orthogonal unit axes; returns (x, y, z) in degrees.
    private static (float First, float Second, float Third) Decompose(Quaternion q, Vector3 first, Vector3 second, Vector3 third)
    {
        q = Quaternion.Normalize(q);
        // A left-handed axis set turns into a right-handed one by flipping the third axis (and its angle).
        var sign = Vector3.Dot(first, Vector3.Cross(second, third)) < 0f ? -1f : 1f;
        var e2 = third * sign;
        // M(i, j) = basis[i] · (q basis[j]); no array or closure, so the whole-pose paths stay at 0 B.
        var q0 = Vector3.Transform(first, q);
        var q1 = Vector3.Transform(second, q);
        var q2 = Vector3.Transform(e2, q);

        // M = Rx(x)·Ry(y)·Rz(z) in the basis.
        var m02 = Math.Clamp(Vector3.Dot(first, q2), -1f, 1f);
        var y = MathF.Asin(m02);
        float x, z;
        if (MathF.Abs(m02) < 0.999999f)
        {
            x = MathF.Atan2(-Vector3.Dot(second, q2), Vector3.Dot(e2, q2));
            z = MathF.Atan2(-Vector3.Dot(first, q1), Vector3.Dot(first, q0));
        }
        else
        {
            x = 0f;
            z = MathF.Atan2(Vector3.Dot(second, q0), Vector3.Dot(second, q1));
        }

        const float toDegrees = 180f / MathF.PI;
        return (x * toDegrees, y * toDegrees, z * sign * toDegrees);
    }

    private static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Vector3.Dot(from, to);
        if (dot < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f)
                axis = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
    }

    // ── Measuring the rest ──────────────────────────────────────────────────

    // The joints of a rig of nodes: the map's nodes, plus a virtual end under each lower leg that has no foot node; the
    // lookup map names those ends as the feet.
    private static NodeJoints NodeJointsFor(Node3D jointsRoot, HumanoidMap map, Vector3? legEndOffset, out HumanoidMap lookup)
    {
        ArgumentNullException.ThrowIfNull(jointsRoot);
        ArgumentNullException.ThrowIfNull(map);
        var missing = new List<HumanoidBone>();
        foreach (var required in new[]
                 {
                     HumanoidBone.Hips, HumanoidBone.LeftUpperLeg, HumanoidBone.RightUpperLeg, HumanoidBone.LeftLowerLeg,
                     HumanoidBone.RightLowerLeg,
                 })
            if (!map.Has(required))
                missing.Add(required);
        if (missing.Count > 0)
            throw new ArgumentException($"The humanoid map has no {string.Join(", ", missing)} on these joints.", nameof(map));

        var names = map.ToDictionary().ToDictionary(e => e.Key, e => e.Value);
        var ends = new List<(string, string, Vector3)>();
        foreach (var (upper, lower, foot) in new[]
                 {
                     (HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot),
                     (HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot),
                 })
        {
            if (map.Has(foot))
                continue;
            var lowerPath = map.Get(lower)!;
            var offset = legEndOffset ?? DefaultLegEnd(jointsRoot, map.Get(upper)!, lowerPath);
            var name = $"{lowerPath}#{foot}";
            ends.Add((name, lowerPath, offset));
            names[foot] = name;
        }

        lookup = new HumanoidMap(names);
        return new NodeJoints(jointsRoot, map.ToDictionary().Values, ends);
    }

    // The upper leg's length along the hip-to-knee direction, in the lower leg's local space.
    private static Vector3 DefaultLegEnd(Node3D root, string upperPath, string lowerPath)
    {
        var upper = root.GetNodeOrNull<Node3D>(upperPath)
                    ?? throw new ArgumentException($"The joint '{upperPath}' is not a Node3D under '{root.Name}'.", nameof(upperPath));
        var lower = root.GetNodeOrNull<Node3D>(lowerPath)
                    ?? throw new ArgumentException($"The joint '{lowerPath}' is not a Node3D under '{root.Name}'.", nameof(lowerPath));
        var upperGlobal = InRoot(upper, root);
        var lowerGlobal = InRoot(lower, root);
        var thigh = lowerGlobal.Origin - upperGlobal.Origin;
        return lowerGlobal.Basis.Inverse().Transform(thigh);
    }

    private static Transform3D InRoot(Node3D node, Node3D root)
    {
        var transform = node.Transform;
        for (var at = node.Parent as Node3D; at is not null && at != root; at = at.Parent as Node3D)
            transform = at.Transform * transform;
        return transform;
    }

    private Vector3 RestPositionOf(HumanoidBone bone) => _restPosition[_rigIndex[(int)bone]];

    private Quaternion CharacterFrame()
    {
        var ankles = (RestPositionOf(HumanoidBone.LeftFoot) + RestPositionOf(HumanoidBone.RightFoot)) * 0.5f;
        var up = RestPositionOf(HumanoidBone.Hips) - ankles;
        up = up.LengthSquared() > 1e-10f ? Vector3.Normalize(up) : Vector3.UnitY;
        var lateral = RestPositionOf(HumanoidBone.LeftUpperLeg) - RestPositionOf(HumanoidBone.RightUpperLeg);
        if (lateral.LengthSquared() < 1e-10f && _rigIndex[(int)HumanoidBone.LeftUpperArm] >= 0 &&
            _rigIndex[(int)HumanoidBone.RightUpperArm] >= 0)
            lateral = RestPositionOf(HumanoidBone.LeftUpperArm) - RestPositionOf(HumanoidBone.RightUpperArm);
        lateral -= up * Vector3.Dot(lateral, up);
        var left = lateral.LengthSquared() > 1e-10f ? Vector3.Normalize(lateral) : Vector3.UnitX;
        var forward = Vector3.Cross(left, up);
        return new Basis(left, up, forward).GetRotation();
    }

    // A limb bone's rest direction in canonical space: from its joint to the next joint of the limb.
    private Vector3? RestDirection(HumanoidBone bone)
    {
        var index = _rigIndex[(int)bone];
        if (index < 0 || EndOf(bone) is not { } end || _rigIndex[(int)end] < 0)
            return null;
        var direction = _restPosition[_rigIndex[(int)end]] - _restPosition[index];
        return direction.LengthSquared() > 1e-12f ? Vector3.Transform(Vector3.Normalize(direction), _cInverse) : null;
    }

    private static HumanoidBone? EndOf(HumanoidBone bone) => bone switch
    {
        HumanoidBone.LeftUpperLeg => HumanoidBone.LeftLowerLeg,
        HumanoidBone.LeftLowerLeg => HumanoidBone.LeftFoot,
        HumanoidBone.LeftUpperArm => HumanoidBone.LeftLowerArm,
        HumanoidBone.LeftLowerArm => HumanoidBone.LeftHand,
        HumanoidBone.RightUpperLeg => HumanoidBone.RightLowerLeg,
        HumanoidBone.RightLowerLeg => HumanoidBone.RightFoot,
        HumanoidBone.RightUpperArm => HumanoidBone.RightLowerArm,
        HumanoidBone.RightLowerArm => HumanoidBone.RightHand,
        _ => null,
    };

    private (RestPoseKind, float) MeasureRestKind()
    {
        var angles = new List<float>();
        foreach (var arm in new[] { HumanoidBone.LeftUpperArm, HumanoidBone.RightUpperArm })
            if (RestDirection(arm) is { } direction)
                angles.Add(MathF.Asin(Math.Clamp(-direction.Y, -1f, 1f)) * (180f / MathF.PI));
        if (angles.Count == 0)
            return (RestPoseKind.Other, float.NaN);
        var angle = angles.Average();
        var kind = MathF.Abs(angle) < 15f ? RestPoseKind.TPose : angle is >= 15f and <= 65f ? RestPoseKind.APose : RestPoseKind.Other;
        return (kind, angle);
    }

    private HumanoidProportions MeasureProportions()
    {
        var up = Vector3.Transform(Vector3.UnitY, _c);
        var ground = float.PositiveInfinity;
        foreach (var foot in new[] { HumanoidBone.LeftFoot, HumanoidBone.RightFoot, HumanoidBone.LeftToes, HumanoidBone.RightToes })
            if (_rigIndex[(int)foot] >= 0)
                ground = MathF.Min(ground, Vector3.Dot(RestPositionOf(foot), up));
        var top = _restPosition.Max(p => Vector3.Dot(p, up));

        float Distance(HumanoidBone a, HumanoidBone b) =>
            _rigIndex[(int)a] >= 0 && _rigIndex[(int)b] >= 0 ? Vector3.Distance(RestPositionOf(a), RestPositionOf(b)) : 0f;

        var s = MetresPerUnit;
        return new HumanoidProportions(
            Height: (top - ground) * s,
            HipHeight: (Vector3.Dot(RestPositionOf(HumanoidBone.Hips), up) - ground) * s,
            LegLength: (Distance(HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg) +
                        Distance(HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot)) * s,
            ArmLength: (Distance(HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm) +
                        Distance(HumanoidBone.LeftLowerArm, HumanoidBone.LeftHand)) * s,
            ShoulderWidth: Distance(HumanoidBone.LeftUpperArm, HumanoidBone.RightUpperArm) * s);
    }
}
