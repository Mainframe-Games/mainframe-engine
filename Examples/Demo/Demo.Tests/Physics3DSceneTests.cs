using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Physics 3D: the crates, the pusher, the mannequin, the joints and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Physics3DSceneTests() : SceneTest("physics_3d", static servers => servers.Register(new PhysicsServer3D(new PhysicsSettings3D())))
{
    private PhysicsServer3D Physics => Servers.Get<PhysicsServer3D>()!;

    private int Crates => World.Query<Crate>().EntityCount;

    private Vector3 PlaceOf(string id) => Read<LocalTransform>(id).Translation;

    private Vector3 PlaceOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    private Entity Drop(Vector3 at) => Physics3D.Drop(World, this["crates"], at);

    [Fact]
    public void TheStackStartsWithFifteenCratesAndResetRestoresIt()
    {
        Assert.Equal((15, 15), (Crates, Panel.Get<int>("count")));
        Press("rain");
        Assert.Equal((25, 25), (Crates, Panel.Get<int>("count")));
        Press("reset");
        Assert.Equal(15, Crates);
        Tree.Show(DemoScenes.ById("basic_3d")!);
        Tick(); // the bodies of the ragdoll go after its skeleton
        Assert.Equal(0, World.Query<Body3D>().EntityCount);
    }

    [Fact]
    public void CratesLandOnTheFloorAndOnEachOther()
    {
        var lower = Drop(new Vector3(-9, 0.6f, -4));
        var upper = Drop(new Vector3(-9, 2f, -4));
        Tick(120);
        Assert.InRange(PlaceOf(lower).Y, 0.35f, 0.45f);
        Assert.InRange(PlaceOf(upper).Y - PlaceOf(lower).Y, 0.75f, 0.85f);
    }

    [Fact]
    public void ThePusherSlidesAlongTheFloorAndShovesTheStack()
    {
        var first = Physics3D.Snapshot(World, this["crates"]).Crates[0].Position;
        var start = PlaceOf("pusher");
        Tick(180);
        var pusher = PlaceOf("pusher");
        Assert.True(pusher.X > start.X + 2f, $"pusher stayed at {pusher}");
        Assert.InRange(pusher.Y, start.Y - 0.1f, start.Y + 0.1f); // stays on the floor
        var shoved = Physics3D.Snapshot(World, this["crates"]).Crates[0].Position;
        Assert.True(shoved.X > first.X + 0.2f, $"crate stayed at {shoved}");
    }

    [Fact]
    public void AClickDropsACrateOverWhatItPointsAt()
    {
        Click(new Vector2(200, 650)); // the floor, at the left in front
        Assert.Equal(16, Crates);
        var crate = Physics3D.Snapshot(World, this["crates"]).Crates[^1].Position;
        Assert.InRange(crate.Y, 3.8f, 4.1f);
        Assert.True(crate is { X: < -2f, Z: > 3f }, $"{crate}");

        Click(new Vector2(640, 5)); // the sky
        Assert.Equal(16, Crates);
        Tree.Input.ActionPress("drop"); // sends nothing by itself
        Tree.Input.ActionRelease("drop");
        Tree.PushInput(new InputEventAction { Action = "drop", Pressed = true }); // as from a gamepad
        Tick(2);
        Assert.Equal(17, Crates);
        Assert.InRange(Physics3D.Snapshot(World, this["crates"]).Crates[^1].Position.X, -2f, 2f);
    }

    [Fact]
    public void TheRopeBridgeHoldsAndTheSignHangs()
    {
        Tick(120);
        for (var i = 0; i <= Physics3DScene.Planks; i++)
            Assert.True(Read<JointState>($"hinge{i}").Holds, $"hinge{i}");
        for (var i = 0; i < Physics3DScene.Planks; i++)
            Assert.True(PlaceOf($"plank{i}").Y > 1.5f, $"plank{i} fell");
        Assert.True(Read<JointState>("sign weld").Holds);
        Assert.False(Read<BodyJoint3D>("sign weld").Broken);
    }

    [Fact]
    public void TheMannequinStandsUntilACrateHitsItThenFallsAndResetStandsItUp()
    {
        Tick(60);
        Assert.False(Read<Ragdoll>("mannequinFigure/Armature").Simulated);
        var head = BodyOf("Head");
        var standing = PlaceOf(head);
        Assert.InRange(standing.Y, 1.55f, 1.85f);

        Drop(standing + new Vector3(0.1f, 1.5f, 0));
        Tick(180);
        Assert.Equal((true, 1), (Read<Ragdoll>("mannequinFigure/Armature").Simulated, Read<Mannequin3D>("mannequinFigure/Armature").Falls));
        Assert.True(PlaceOf(head).Y < 1f, $"knocked down: head at {PlaceOf(head)}");

        Press("reset");
        Tick(30);
        Assert.False(Read<Ragdoll>("mannequinFigure/Armature").Simulated);
        Assert.InRange(Vector3.Distance(PlaceOf(head), standing), 0f, 0.05f); // it breathes
    }

    private Entity BodyOf(string bone)
    {
        foreach (var chunk in World.Query<RagdollBone>())
        {
            var bones = chunk.ReadColumn<RagdollBone>();
            for (var i = 0; i < chunk.Count; i++)
            {
                if (bones[i].Bone.Value == bone)
                    return chunk.Entities[i];
            }
        }

        throw new InvalidOperationException($"No body for {bone}.");
    }

    [Fact]
    public void ACrateOnTheSignBreaksItsWeld()
    {
        Tick(30);
        // Thrown at the face of the board: one dropped from above lands on the arm and tips off either side.
        var crate = Drop(PlaceOf("sign") + new Vector3(0, 0f, 1.2f));
        World.Get<Body3D>(crate).Mass = 6;
        World.Get<BodyVelocity3D>(crate).Linear = new Vector3(0, 0, -4f);
        Tick(240);
        Assert.True(Read<BodyJoint3D>("sign weld").Broken);
        Assert.True(PlaceOf("sign").Y < 1f, $"the sign fell: {PlaceOf("sign")}, crate {PlaceOf(crate)}");

        Press("reset");
        Tick(30);
        Assert.False(Read<BodyJoint3D>("sign weld").Broken);
        Assert.True(Read<JointState>("sign weld").Holds);
        Assert.InRange(PlaceOf("sign").Y, 2.75f, 2.85f);
    }

    [Fact]
    public void TheDishTiltsWithinItsLimitsAndSpringsBackLevel()
    {
        Tick(30);
        World.Get<BodyVelocity3D>(this["dish"]).Angular = new Vector3(4, 0, 3);
        var tilt = 0f;
        for (var i = 0; i < 60; i++)
        {
            Tick();
            tilt = MathF.Max(tilt, Tilt());
        }

        Assert.InRange(tilt, 14f, 58f); // up to 40 degrees about both axes at once
        Tick(60 * 3);
        Assert.True(Tilt() < 3f, $"level again: {Tilt()}");

        float Tilt() => float.RadiansToDegrees(MathF.Acos(MathF.Min(Vector3.Transform(Vector3.UnitY, Read<LocalTransform>("dish").Rotation).Y, 1f)));
    }

    [Fact]
    public void TheDrawerSlidesOutToItsStopAndClosesAgain()
    {
        Tick(30);
        var closed = PlaceOf("drawer").Z;
        World.Get<BodyVelocity3D>(this["drawer"]).Linear = new Vector3(0, 0, 6); // yanked, as the spring damps a gentle pull
        var furthest = 0f;
        for (var i = 0; i < 60; i++)
        {
            Tick();
            furthest = MathF.Max(furthest, PlaceOf("drawer").Z - closed);
        }

        Assert.InRange(furthest, Physics3DScene.DrawerTravel - 0.02f, Physics3DScene.DrawerTravel + 0.02f);
        Tick(60 * 6);
        Assert.InRange(PlaceOf("drawer").Z - closed, -0.02f, 0.05f);
    }

    [Fact]
    public void ThePanelDrivesTheDebugDrawAndRestoresIt()
    {
        Assert.Equal((false, false), (Physics.DebugDrawEnabled, Physics.DebugDrawJoints));
        Panel.Set("shapes", true);
        Panel.Set("joints", true);
        Tick();
        Assert.Equal((true, true), (Physics.DebugDrawEnabled, Physics.DebugDrawJoints));
        Tree.Show(DemoScenes.ById("basic_3d")!);
        Tick(2);
        Assert.Equal((false, false), (Physics.DebugDrawEnabled, Physics.DebugDrawJoints));
    }
}
