using System.Numerics;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>A body for the gait: gravity, and either the node's velocity (<see cref="ProceduralLocomotion3D.DriveBody"/>) or <see cref="Walk"/>.</summary>
internal sealed class GaitBody : CharacterBody3D
{
    public Vector3? Walk { get; set; }

    protected override void OnPhysicsProcess(float delta)
    {
        var velocity = Velocity;
        if (Walk is { } walk)
        {
            velocity.X = walk.X;
            velocity.Z = walk.Z;
        }

        velocity.Y -= 9.81f * delta;
        Velocity = velocity;
        MoveAndSlide();
    }
}

/// <summary>Characters of nodes that walk, for the tests that compare them with entities and those of <see cref="LocomotionCrowd"/>.</summary>
internal static class NodeWalkers
{
    /// <summary>A body with a capsule and a humanoid (a skeleton, or the robot of nodes) and its locomotion node, not yet in a tree.</summary>
    public static (GaitBody Body, ProceduralLocomotion3D Legs) Character(string name, bool robot = false, Func<Skeleton3D>? skeleton = null)
    {
        var body = new GaitBody { Name = name };
        body.AddChild(new CollisionShape3D { Position = new Vector3(0, 0.9f, 0), Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
        var legs = new ProceduralLocomotion3D { Name = "Locomotion" };
        if (robot)
        {
            body.AddChild(NodeRobot.Build());
            legs.JointsRoot = "../Robot";
            legs.LegEndOffset = NodeRobot.LegEnd;
            legs.Hips = "../Robot/Body/Pelvis";
            legs.Spine = "../Robot/Body/Pelvis/Torso";
            legs.Head = "../Robot/Body/Pelvis/Torso/Head";
            legs.LeftUpperLeg = "../Robot/Body/Pelvis/HipL";
            legs.LeftLowerLeg = "../Robot/Body/Pelvis/HipL/Knee";
            legs.RightUpperLeg = "../Robot/Body/Pelvis/HipR";
            legs.RightLowerLeg = "../Robot/Body/Pelvis/HipR/Knee";
            legs.LeftUpperArm = "../Robot/Body/Pelvis/Torso/ShoulderL";
            legs.LeftLowerArm = "../Robot/Body/Pelvis/Torso/ShoulderL/Elbow";
            legs.RightUpperArm = "../Robot/Body/Pelvis/Torso/ShoulderR";
            legs.RightLowerArm = "../Robot/Body/Pelvis/Torso/ShoulderR/Elbow";
        }
        else
        {
            var rig = skeleton?.Invoke() ?? SyntheticHumanoid.Build(RigFamily.Mixamo);
            rig.Name = "Skeleton";
            body.AddChild(rig);
            legs.Skeleton = "../Skeleton";
        }

        body.AddChild(legs);
        return (body, legs);
    }
}
