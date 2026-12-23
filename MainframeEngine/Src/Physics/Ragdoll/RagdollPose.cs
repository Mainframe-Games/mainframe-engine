using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Mixes the bones that bodies move into the pose of a skeleton, for <see cref="PhysicalBoneSimulator3D"/> and <see cref="EntityRagdolls3D"/>. It remembers the
/// animated pose under what it wrote: a bone that still stands as <see cref="Write"/> left it was not posed by the animation since (no track, paused, clips at
/// the physics rate), and mixing the mixture again would lead away from the animation.
/// </summary>
internal sealed class RagdollPose
{
    private Vector3[] _animatedPositions = [];
    private Quaternion[] _animatedRotations = [];
    private Vector3[] _writtenPositions = [];
    private Quaternion[] _writtenRotations = [];
    private bool[] _written = [];
    private bool[] _moved = []; // by a body, in this frame
    private Transform3D[] _globals = [];
    private Transform3D[] _animatedGlobals = [];

    /// <summary>Starts over with this many bones.</summary>
    public void Reset(int bones)
    {
        if (_written.Length != bones)
        {
            _animatedPositions = new Vector3[bones];
            _animatedRotations = new Quaternion[bones];
            _writtenPositions = new Vector3[bones];
            _writtenRotations = new Quaternion[bones];
            _written = new bool[bones];
            _moved = new bool[bones];
            _globals = new Transform3D[bones];
            _animatedGlobals = new Transform3D[bones];
        }

        Array.Clear(_written);
        Array.Clear(_moved);
    }

    /// <summary>The pose a bone has now is the animation's.</summary>
    public void Forget(int bone) => _written[bone] = false;

    /// <summary>The bones as the animation has them, in the space of the skeleton.</summary>
    public ReadOnlySpan<Transform3D> Animated(SkeletonPose pose)
    {
        for (var i = 0; i < _animatedGlobals.Length; i++)
        {
            var isOurs = IsAsWritten(pose, i);
            var local = Transform3D.FromTrs(isOurs ? _animatedPositions[i] : pose.Positions[i], isOurs ? _animatedRotations[i] : pose.Rotations[i], pose.Scales[i]);
            var parent = pose.ParentOf(i);
            _animatedGlobals[i] = parent >= 0 ? _animatedGlobals[parent] * local : local;
        }

        return _animatedGlobals;
    }

    /// <summary>Says where its body has a bone, in the space of the skeleton, for the next <see cref="Write"/>.</summary>
    public void Place(int bone, in Transform3D global)
    {
        _globals[bone] = global;
        _moved[bone] = true;
    }

    /// <summary>Writes the bones that were placed, <paramref name="influence"/> of the way from the animation. The caller tells the pose that it changed.</summary>
    public void Write(SkeletonPose pose, float influence)
    {
        var (positions, rotations) = (pose.Positions, pose.Rotations);
        for (var i = 0; i < _globals.Length; i++) // parents first: a bone goes under where its parent was just put
        {
            var parent = pose.ParentOf(i);
            var above = parent >= 0 ? _globals[parent] : Transform3D.Identity;
            if (_moved[i])
            {
                _moved[i] = false;
                (above.AffineInverse() * _globals[i]).Decompose(out var position, out var rotation, out _);
                if (!IsAsWritten(pose, i))
                    (_animatedPositions[i], _animatedRotations[i]) = (positions[i], rotations[i]);
                positions[i] = _writtenPositions[i] = Vector3.Lerp(_animatedPositions[i], position, influence);
                rotations[i] = _writtenRotations[i] = Quaternion.Normalize(Quaternion.Slerp(_animatedRotations[i], Quaternion.Normalize(rotation), influence));
                _written[i] = true;
            }

            _globals[i] = above * Transform3D.FromTrs(positions[i], rotations[i], pose.Scales[i]);
        }
    }

    private bool IsAsWritten(SkeletonPose pose, int bone) => _written[bone] && pose.Positions[bone] == _writtenPositions[bone] && pose.Rotations[bone] == _writtenRotations[bone];
}
