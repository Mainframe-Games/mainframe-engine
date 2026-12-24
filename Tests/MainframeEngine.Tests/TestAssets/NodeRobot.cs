using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.TestAssets;

using MeshInstance3D = MainframeEngine.Upgrade.MeshInstance3D;
using Node3D = MainframeEngine.Upgrade.Node3D;

/// <summary>
/// A humanoid of <see cref="Node3D"/> joints with box parts and no skeleton, built like MOTH's robots (issue #347): origin
/// at the feet, forward −Z; Pelvis, Torso, Head, ShoulderL/R with an Elbow, HipL/R with a Knee; no ankles or hands (the
/// foot is a box at the bottom of the Knee). Left is −X (facing −Z).
/// </summary>
public static class NodeRobot
{
    /// <summary>The foot end under each Knee, in the Knee's local space (MOTH's <c>LegEndOffset</c>).</summary>
    public static readonly Vector3 LegEnd = new(0, -0.44f, 0);

    /// <summary>The robot: a root (the body's stand-in) with a <c>Body</c> node holding the joints.</summary>
    public static Node3D Build()
    {
        var root = new Node3D { Name = "Robot" };
        var body = Joint(root, "Body", Vector3.Zero);
        var pelvis = Joint(body, "Pelvis", new Vector3(0, 0.95f, 0));
        Part(pelvis, Vector3.Zero, new Vector3(0.34f, 0.16f, 0.22f));
        var torso = Joint(pelvis, "Torso", new Vector3(0, 0.08f, 0));
        Part(torso, new Vector3(0, 0.33f, 0), new Vector3(0.46f, 0.4f, 0.27f));
        var head = Joint(torso, "Head", new Vector3(0, 0.62f, 0));
        Part(head, new Vector3(0, 0.12f, 0), new Vector3(0.22f, 0.25f, 0.25f));
        foreach (var side in new[] { -1f, 1f })
        {
            var shoulder = Joint(torso, side < 0 ? "ShoulderL" : "ShoulderR", new Vector3(side * 0.3f, 0.48f, 0));
            Part(shoulder, new Vector3(0, -0.17f, 0), new Vector3(0.09f, 0.28f, 0.09f));
            var elbow = Joint(shoulder, "Elbow", new Vector3(0, -0.32f, 0));
            elbow.RotationDegrees = new Vector3(15f, 0, 0);
            Part(elbow, new Vector3(0, -0.14f, 0), new Vector3(0.11f, 0.27f, 0.11f));
            var hip = Joint(pelvis, side < 0 ? "HipL" : "HipR", new Vector3(side * 0.11f, -0.05f, 0));
            Part(hip, new Vector3(0, -0.2f, 0), new Vector3(0.14f, 0.4f, 0.15f));
            var knee = Joint(hip, "Knee", new Vector3(0, -0.42f, 0));
            Part(knee, new Vector3(0, -0.2f, 0), new Vector3(0.12f, 0.4f, 0.12f));
            Part(knee, new Vector3(0, -0.44f, -0.04f), new Vector3(0.13f, 0.06f, 0.24f));
        }

        return root;
    }

    /// <summary>The robot's joints as canonical bones (node paths relative to the root), as MOTH would bind them.</summary>
    public static HumanoidMap Map() => new(new Dictionary<HumanoidBone, string>
    {
        [HumanoidBone.Hips] = "Body/Pelvis",
        [HumanoidBone.Spine] = "Body/Pelvis/Torso",
        [HumanoidBone.Head] = "Body/Pelvis/Torso/Head",
        [HumanoidBone.LeftUpperArm] = "Body/Pelvis/Torso/ShoulderL",
        [HumanoidBone.LeftLowerArm] = "Body/Pelvis/Torso/ShoulderL/Elbow",
        [HumanoidBone.RightUpperArm] = "Body/Pelvis/Torso/ShoulderR",
        [HumanoidBone.RightLowerArm] = "Body/Pelvis/Torso/ShoulderR/Elbow",
        [HumanoidBone.LeftUpperLeg] = "Body/Pelvis/HipL",
        [HumanoidBone.LeftLowerLeg] = "Body/Pelvis/HipL/Knee",
        [HumanoidBone.RightUpperLeg] = "Body/Pelvis/HipR",
        [HumanoidBone.RightLowerLeg] = "Body/Pelvis/HipR/Knee",
    });

    // Its joints in the order of Build, with the angle about X they rest at.
    private static readonly (string Path, Vector3 At, float Degrees)[] s_joints =
    [
        ("Body", Vector3.Zero, 0f), ("Body/Pelvis", new(0, 0.95f, 0), 0f), ("Body/Pelvis/Torso", new(0, 0.08f, 0), 0f), ("Body/Pelvis/Torso/Head", new(0, 0.62f, 0), 0f),
        ("Body/Pelvis/Torso/ShoulderL", new(-0.3f, 0.48f, 0), 0f), ("Body/Pelvis/Torso/ShoulderL/Elbow", new(0, -0.32f, 0), 15f),
        ("Body/Pelvis/HipL", new(-0.11f, -0.05f, 0), 0f), ("Body/Pelvis/HipL/Knee", new(0, -0.42f, 0), 0f),
        ("Body/Pelvis/Torso/ShoulderR", new(0.3f, 0.48f, 0), 0f), ("Body/Pelvis/Torso/ShoulderR/Elbow", new(0, -0.32f, 0), 15f),
        ("Body/Pelvis/HipR", new(0.11f, -0.05f, 0), 0f), ("Body/Pelvis/HipR/Knee", new(0, -0.42f, 0), 0f),
    ];

    /// <summary>The robot as entities under <paramref name="parent"/>, its joints those of <paramref name="walker"/>.</summary>
    /// <returns>The joints by their paths.</returns>
    public static Dictionary<string, Entity> Spawn(World world, Entity parent, Entity walker)
    {
        var bones = Map().ToDictionary().ToDictionary(pair => pair.Value, pair => pair.Key);
        var joints = new Dictionary<string, Entity>();
        foreach (var (path, at, degrees) in s_joints)
        {
            var under = path.Contains('/') ? joints[path[..path.LastIndexOf('/')]] : parent;
            var joint = world.Spawn(new LocalTransform(at, Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(degrees)), Vector3.One), default(GlobalTransform), new Parent(under));
            if (bones.TryGetValue(path, out var bone))
                world.Add(joint, new WalkerJoint(walker, bone));
            joints.Add(path, joint);
        }

        return joints;
    }

    /// <summary>The robot in <paramref name="world"/>, its joints read and a rig on them.</summary>
    internal static (Dictionary<string, Entity> Robot, EntityJoints Joints, HumanoidRig Rig) Rig(World world, Vector3 legEnd)
    {
        var root = world.Spawn(LocalTransform.Identity, default(GlobalTransform));
        var robot = Spawn(world, root, root);
        var joints = EntityJoints.Of(world, root, [.. Map().ToDictionary().Select(joint => (robot[joint.Value], joint.Key))], legEnd, out var problem);
        Assert.True(joints is not null, problem);
        return (robot, joints, new HumanoidRig(new RigJoints(joints.Pose, 1f, joints.Count), joints.Map));
    }

    /// <summary>The robot's joints as <see cref="HumanoidDetector"/> takes them.</summary>
    internal static List<HumanoidDetector.Joint> Joints()
    {
        var joints = new List<HumanoidDetector.Joint>();
        foreach (var (path, at, _) in s_joints)
        {
            var split = path.LastIndexOf('/');
            var parent = split < 0 ? -1 : joints.FindIndex(joint => joint.Path == path[..split]);
            joints.Add(new HumanoidDetector.Joint(path, path[(split + 1)..], parent, parent < 0 ? at : joints[parent].Position + at));
        }

        return joints;
    }

    private static Node3D Joint(Node3D parent, string name, Vector3 at)
    {
        var joint = new Node3D { Name = name, Position = at };
        parent.AddChild(joint);
        return joint;
    }

    private static void Part(Node3D parent, Vector3 centre, Vector3 size) =>
        parent.AddChild(new MeshInstance3D { Position = centre, Mesh = new BoxMesh { Size = size } });
}
