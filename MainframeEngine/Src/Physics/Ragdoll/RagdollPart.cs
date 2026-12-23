using System.Numerics;

namespace MainframeEngine;

/// <summary>The body that a ragdoll made for a skeleton gets for one bone: a capsule from the bone to its first child.</summary>
/// <param name="Bone">The index of the bone.</param>
/// <param name="Offset">The body in the bone: halfway along it, its Y, the axis of the capsule, along the bone.</param>
/// <param name="JointOffset">The joint in the body: at the start of the bone, its X, the axis of a cone-twist, along the bone.</param>
/// <param name="Radius">Of the capsule: 20 % of the length.</param>
/// <param name="Length">Of the capsule.</param>
internal readonly record struct RagdollPart(int Bone, Transform3D Offset, Transform3D JointOffset, float Radius, float Length)
{
    /// <summary>One for every bone at least <paramref name="minLength"/> long, parents first. A bone without children has no length.</summary>
    public static List<RagdollPart> Of(SkeletonPose pose, float minLength)
    {
        var parts = new List<RagdollPart>();
        for (var bone = 0; bone < pose.BoneCount; bone++)
        {
            var child = bone + 1;
            while (child < pose.BoneCount && pose.ParentOf(child) != bone)
                child++;
            if (child == pose.BoneCount)
                continue;
            var toChild = pose.RestOf(child).Origin; // in the bone's space
            var length = toChild.Length();
            if (length < minLength)
                continue;
            parts.Add(new RagdollPart(
                bone,
                Transform3D.FromTrs(toChild / 2, FromTo(Vector3.UnitY, toChild / length), Vector3.One),
                Transform3D.FromTrs(new Vector3(0, -length / 2, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), Vector3.One),
                length * 0.2f,
                length));
        }

        return parts;
    }

    // The shortest rotation taking unit vector a to unit vector b.
    private static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        var dot = Vector3.Dot(a, b);
        if (dot > 0.99999f)
            return Quaternion.Identity;
        if (dot < -0.99999f)
            return Quaternion.CreateFromAxisAngle(MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitZ, MathF.PI);
        return Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, b)), MathF.Acos(dot)));
    }
}
