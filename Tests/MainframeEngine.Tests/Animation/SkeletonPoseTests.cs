using System.Numerics;

namespace MainframeEngine.Tests.Animation;

/// <summary><see cref="SkeletonPose"/>: bones that follow their parents, and the palette of the skin on them.</summary>
public sealed class SkeletonPoseTests
{
    private static readonly Quaternion s_quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);

    private static Transform3D At(float x, float y) => Transform3D.FromTrs(new Vector3(x, y, 0), Quaternion.Identity, Vector3.One);

    private static void AssertNear(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");

    [Fact]
    public void GlobalPosesChainParentsFirst()
    {
        var pose = new Rig { BoneNames = ["A", "B"], BoneParents = [-1, 0], BoneRests = [At(0, 1), At(0, 1)] }.CreatePose();
        AssertNear(new Vector3(0, 2, 0), pose.GlobalOf(1).Origin);
        pose.SetRotation(0, s_quarter); // +Y turns to −X
        AssertNear(new Vector3(-1, 1, 0), pose.GlobalOf(1).Origin);
        pose.SetScale(0, new Vector3(2));
        AssertNear(new Vector3(-2, 1, 0), pose.GlobalOf(1).Origin);
        AssertNear(new Vector3(0, 2, 0), pose.GlobalRestOf(1).Origin);
        pose.Reset();
        AssertNear(new Vector3(0, 2, 0), pose.GlobalOf(1).Origin);
        Assert.Equal(-1, pose.FindBone("C"));
    }

    [Fact]
    public void AVertexWithoutWeightsStaysAndNewPosesAllocateNothing()
    {
        // Two vertices on bone 0, one shared by bones 1 and 2, one with no weights.
        var surface = new MeshSurface([new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 1, 0)], [], [], [0, 1, 2, 0, 2, 3])
        {
            Joints = [0, 1, 0, 0, 1, 2, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0],
            Weights = [new Vector4(1, 0, 0, 0), new Vector4(0.5f, 0.5f, 0, 0), new Vector4(1, 0, 0, 0), Vector4.Zero],
        };
        var mesh = new ArrayMesh();
        mesh.AddSurface(surface);
        var pose = new Rig { BoneNames = ["Root", "Arm", "Hand"], BoneParents = [-1, 0, 1], BoneRests = [Transform3D.Identity, At(0, 1), At(1, 0)] }.CreatePose();
        var state = new SkinState();
        Assert.True(state.Update(mesh, null, pose, Matrix4x4.Identity)); // no skin: joint i is bone i at its rest
        pose.SetPosition(0, new Vector3(0, 3, 0));
        Assert.True(state.Update(mesh, null, pose, Matrix4x4.Identity));
        AssertNear(surface.Positions[0] + new Vector3(0, 3, 0), state.SkinPoint(surface.Positions[0], surface.Joints.AsSpan(0, 4), surface.Weights[0]));
        AssertNear(surface.Positions[3], state.SkinPoint(surface.Positions[3], surface.Joints.AsSpan(12, 4), surface.Weights[3]));
        Assert.True(state.Bounds.Max.Y >= 3f);

        var turn = 0f;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                pose.SetRotation(1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, turn += 0.01f));
                state.Update(mesh, null, pose, Matrix4x4.Identity);
            }
        }));
    }
}
