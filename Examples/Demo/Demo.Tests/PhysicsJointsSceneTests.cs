using System.Numerics;
using MainframeEngine;

namespace Demo.Tests;

/// <summary>The G9 joints in the Physics 3D and 2D scenes: the bridges hold, the mannequin falls, the car drives.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class PhysicsJointsSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public PhysicsJointsSceneTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false }));
        _servers.Register(new PhysicsServer3D(new PhysicsSettings3D { MultiThreaded = false }));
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
    public void TheRopeBridgeHoldsAndTheSignHangs()
    {
        _tree.ChangeScene(Physics3DScene.Build());
        Run(120);
        for (var i = 0; i <= Joints3DBuild.Planks; i++)
            Assert.True(Scene.GetNode<HingeJoint3D>($"Bridge/Hinge{i}").IsActive, $"Hinge{i}");
        for (var i = 0; i < Joints3DBuild.Planks; i++)
            Assert.True(Scene.GetNode<RigidBody3D>($"Bridge/Plank{i}").GlobalPosition.Y > 1.5f, $"Plank{i} fell");
        var weld = Scene.GetNode<WeldJoint3D>("SignPost/Weld");
        Assert.True(weld.IsActive);
        Assert.False(weld.IsBroken);
    }

    [Fact]
    public void TheMannequinStandsUntilACrateHitsItThenFallsAndResetStandsItUp()
    {
        _tree.ChangeScene(Physics3DScene.Build());
        var mannequin = Scene.GetNode<Mannequin3D>("Mannequin");
        var head = mannequin.GetNode<RigidBody3D>("Head");
        Run(60);
        Assert.False(mannequin.Simulating);
        var standing = head.GlobalPosition.Y;
        Assert.InRange(standing, 1.8f, 1.95f);

        Scene.GetNode<Dropper3D>("Crates").Drop(head.GlobalPosition + new Vector3(0.1f, 1.5f, 0));
        Run(180);
        Assert.True(mannequin.Simulating);
        Assert.Equal(1, mannequin.Falls);
        Assert.True(head.GlobalPosition.Y < 1f, $"knocked down: head at {head.GlobalPosition}");

        Scene.GetNode<Physics3DPanel>("Ui/Panel").ResetScene();
        Run(2);
        Assert.False(mannequin.Simulating);
        Assert.InRange(head.GlobalPosition.Y, standing - 0.01f, standing + 0.01f);
    }

    [Fact]
    public void ACrateOnTheSignBreaksItsWeld()
    {
        _tree.ChangeScene(Physics3DScene.Build());
        var board = Scene.GetNode<RigidBody3D>("SignPost/Board");
        var weld = Scene.GetNode<WeldJoint3D>("SignPost/Weld");
        Run(30);
        // Thrown at the board's face: a crate dropped from above lands on the static arm and tips off one side or the
        // other on a numerical tie (it hit the board under Jitter2 2.9 and missed it under 2.15, and missed under both
        // 0.2 m to either side). The weld peaks near 370 N here under both versions (break force 90 N).
        var crate = Scene.GetNode<Dropper3D>("Crates").Drop(board.GlobalPosition + new Vector3(0, 0f, 1.2f));
        crate.Mass = 6;
        crate.LinearVelocity = new Vector3(0, 0, -4f);
        var brokeAt = -1;
        weld.Broken += () => brokeAt = (int)_frame;
        Run(240);
        Assert.True(weld.IsBroken);
        Assert.True(board.GlobalPosition.Y < 1f, $"the sign fell: {board.GlobalPosition}, broke at frame {brokeAt} of {_frame}, crate {crate.GlobalPosition}");

        Scene.GetNode<Physics3DPanel>("Ui/Panel").ResetScene();
        Run(30);
        Assert.False(weld.IsBroken);
        Assert.True(weld.IsActive);
    }

    [Fact]
    public void TheGimbalTiltsWithinItsLimitsAndSpringsBackLevel()
    {
        _tree.ChangeScene(Physics3DScene.Build());
        Run(30);
        var gimbal = Scene.GetNode<Generic6DofJoint3D>("SixDof/Gimbal");
        Assert.True(gimbal.IsActive);
        Scene.GetNode<RigidBody3D>("SixDof/Dish").AngularVelocity = new Vector3(4, 0, 3);
        var tilt = Vector3.Zero;
        for (var i = 0; i < 60; i++)
        {
            Run(1);
            var angles = gimbal.GetAngularOffsetDegrees();
            tilt = Vector3.Max(tilt, new Vector3(MathF.Abs(angles.X), MathF.Abs(angles.Y), MathF.Abs(angles.Z)));
        }

        Assert.True(tilt.X > 10f && tilt.Z > 10f, $"it tilted: {tilt}");
        Assert.True(tilt.X < 42f && tilt.Z < 42f && tilt.Y < 2f, $"within its limits: {tilt}");
        Run(60 * 3);
        var level = gimbal.GetAngularOffsetDegrees();
        Assert.True(MathF.Abs(level.X) < 2f && MathF.Abs(level.Z) < 2f, $"level again: {level}");
    }

    [Fact]
    public void TheDrawerSlidesOutToItsStopAndClosesAgain()
    {
        _tree.ChangeScene(Physics3DScene.Build());
        Run(30);
        var slide = Scene.GetNode<Generic6DofJoint3D>("SixDof/Slide");
        Scene.GetNode<RigidBody3D>("SixDof/Drawer").LinearVelocity = new Vector3(0, 0, 6); // yanked out towards the camera (the soft-close damps a gentle pull)
        var furthest = 0f;
        for (var i = 0; i < 60; i++)
        {
            Run(1);
            furthest = MathF.Max(furthest, slide.GetLinearOffset().X);
        }

        Assert.InRange(furthest, Joints3DBuild.DrawerTravel - 0.02f, Joints3DBuild.DrawerTravel + 0.02f);
        Run(60 * 6);
        Assert.InRange(slide.GetLinearOffset().X, 0f, 0.05f); // soft-closed
    }

    // The 2D scene without its rain of bodies (they would land on the bridge and get under the car).
    private void Load2D()
    {
        var root = Physics2DScene.Build();
        root.GetNode<Spawner2D>("Bodies").SpawnStack = false;
        _tree.ChangeScene(root);
    }

    [Fact]
    public void TheChainHangsTheBridgeHoldsAndTheCarDrives()
    {
        Load2D();
        var chassis = Scene.GetNode<RigidBody2D>("Car/Chassis");
        var start = chassis.GlobalPosition.X;
        Run(120);
        for (var i = 0; i < Joints2DBuild.Links; i++)
            Assert.True(Scene.GetNode<PinJoint2D>($"Chain/Pin{i}").IsActive, $"Pin{i}");
        var last = Scene.GetNode<RigidBody2D>($"Chain/Link{Joints2DBuild.Links - 1}");
        Assert.True(last.GlobalPosition.Y > -330 + Joints2DBuild.Links * 24 * 0.7f, $"the chain hangs: {last.GlobalPosition}");
        Assert.True(MathF.Abs(chassis.GlobalPosition.X - start) > 50f, $"the car drove: {start} → {chassis.GlobalPosition.X}");
        Assert.True(Scene.GetNode<WheelJoint2D>("Car/WheelLJoint").IsActive);
        for (var i = 0; i <= Joints2DBuild.Planks; i++)
            Assert.False(Scene.GetNode<PinJoint2D>($"Bridge/Pin{i}").IsBroken, $"Pin{i}");
    }

    [Fact]
    public void TheLiftFollowsItsTargetAndCarriesItsCrates()
    {
        Load2D();
        var lift = Scene.GetNode<Lift2D>("Lift");
        var platform = lift.GetNode<RigidBody2D>("Platform");
        var (top, bottom) = (float.MaxValue, float.MinValue);
        for (var i = 0; i < 60 * 3; i++)
        {
            Run(1);
            Assert.True(Vector2.Distance(platform.GlobalPosition, lift.Target) < 10f, $"frame {i}: the platform at {platform.GlobalPosition}, its target at {lift.Target}");
            (top, bottom) = (MathF.Min(top, platform.GlobalPosition.Y), MathF.Max(bottom, platform.GlobalPosition.Y));
        }

        Assert.True(bottom - top > 150f, $"it travelled: {top} to {bottom}");
        for (var i = 0; i < Joints2DBuild.CratesAt.Length; i++)
        {
            var crate = lift.GetNode<RigidBody2D>($"Crate{i}").GlobalPosition;
            Assert.True(crate.Y < platform.GlobalPosition.Y && MathF.Abs(crate.X - platform.GlobalPosition.X) < Joints2DBuild.PlatformSize.X / 2,
                $"Crate{i} rides the platform: {crate}, the platform at {platform.GlobalPosition}");
        }

        Physics2DPanel.ResetLift(Scene);
        Run(1);
        Assert.InRange(Vector2.Distance(platform.GlobalPosition, Joints2DBuild.PlatformAt), 0f, 3f);
    }

    [Fact]
    public void TheCarTurnsBackAtTheEndsOfItsRange()
    {
        Load2D();
        var car = Scene.GetNode<Car2D>("Car");
        var chassis = car.GetNode<RigidBody2D>("Chassis");
        var lowest = float.MaxValue;
        var highest = float.MinValue;
        for (var i = 0; i < 60 * 12; i++)
        {
            Run(1);
            lowest = MathF.Min(lowest, chassis.GlobalPosition.X);
            highest = MathF.Max(highest, chassis.GlobalPosition.X);
        }

        Assert.True(car.Turns >= 2, $"{car.Turns} turns between {lowest} and {highest}");
        Assert.InRange(highest, car.Range.Y - 10, car.Range.Y + 150);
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
