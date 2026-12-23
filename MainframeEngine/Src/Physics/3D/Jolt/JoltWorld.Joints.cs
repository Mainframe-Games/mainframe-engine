namespace MainframeEngine;

/// <summary>Joints and pulls. A joint is a pointer that is good until <see cref="RemoveJoint"/>, which comes before its bodies go.</summary>
internal sealed unsafe partial class JoltWorld
{
    /// <exception cref="ArgumentException">A frame or an axis has a value that is not a number, or a body is not in the world.</exception>
    public nint AddJoint(in JoltJointDesc desc)
    {
        fixed (JoltJointDesc* d = &desc)
            return Added(MfJolt.JointAdd(World, d));
    }

    /// <summary>Draws body 2 towards a pose in body 1's space, once <see cref="SetPull"/> says where.</summary>
    /// <exception cref="ArgumentException">A body is not in the world.</exception>
    public nint AddPull(uint body1, uint body2) => Added(MfJolt.PullAdd(World, body1, body2));

    private static nint Added(nint joint) => joint != 0 ? joint : throw new ArgumentException($"Jolt: {MfJolt.LastError}");

    /// <summary>The axes of a joint that is not a pull.</summary>
    public static void SetJoint(nint joint, in JoltJointDesc desc)
    {
        fixed (JoltJointDesc* d = &desc)
            MfJolt.JointSet(joint, &d->Linear, &d->Angular);
    }

    public static void SetPull(nint pull, JoltPull settings) => MfJolt.PullsSet(&pull, &settings, 1);

    public static void SetJointEnabled(nint joint, bool enabled) => MfJolt.JointSetEnabled(joint, enabled ? 1 : 0);

    public void RemoveJoint(nint joint) => MfJolt.JointRemove(World, joint);

    public static JointLoad3D ReadJoint(nint joint)
    {
        JointLoad3D load;
        MfJolt.JointsRead(&joint, &load, 1);
        return load;
    }
}
