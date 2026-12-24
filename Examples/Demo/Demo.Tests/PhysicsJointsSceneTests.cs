using System.Numerics;
using MainframeEngine;

namespace Demo.Tests;

/// <summary>The ragdoll of the Animation 3D scene.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class PhysicsJointsSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public PhysicsJointsSceneTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false }));
        _servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _servers.Register(new PhysicsServer2D(new PhysicsSettings2D()));
        _tree = new SceneTree(_servers);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private Node Scene => _tree.CurrentScene!;

    private void Run(int frames)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    [Fact]
    public void TheSkinnedCharacterRagdollsAndStandsUpAgain()
    {
        _tree.ChangeScene(Animation3DScene.Build());
        Run(30);
        var panel = Scene.GetNode<Animation3DPanel>("Ui/Panel");
        var ragdoll = Assert.IsType<PhysicalBoneSimulator3D>(panel.Ragdoll);
        Assert.True(ragdoll.PhysicalBones.Length >= 10, $"{ragdoll.PhysicalBones.Length} physical bones");
        var skeleton = ragdoll.Skeleton!;
        var hips = ragdoll.PhysicalBones[0];
        var standing = hips.GlobalPosition.Y;
        Assert.False(ragdoll.IsSimulating);

        panel.ToggleRagdoll();
        Run(180);
        Assert.True(ragdoll.IsSimulating);
        Assert.True(hips.GlobalPosition.Y < standing - 0.3f, $"collapsed: hips at {hips.GlobalPosition.Y} (from {standing})");
        var bone = (skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(hips.BoneIndex)).Origin;
        Assert.True(bone.Y < standing - 0.2f, $"the skinned bone followed its body: {bone}");
        foreach (var body in ragdoll.PhysicalBones)
            Assert.True(body.Joint is null || body.Joint.GetSeparation() < 0.05f, $"{body.Name}'s joint separated {body.Joint?.GetSeparation()} m");

        panel.ToggleRagdoll();
        Run(30);
        Assert.False(ragdoll.IsSimulating);
        Assert.InRange(hips.GlobalPosition.Y, standing - 0.15f, standing + 0.15f); // back with the animation
    }
}
