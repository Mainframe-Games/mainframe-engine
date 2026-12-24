using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>One physics substep, as the Demo runs.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Animation3DSceneTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private uint _frame;

    public Animation3DSceneTests()
    {
        _servers.Register(new UiServer(options: new UiServerOptions { HotReload = false, HeadlessViewport = new Vector2(1280, 720) }));
        _servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _tree = new SceneTree(_servers);
        _tree.Root.SetSize(new Vector2(1280, 720));
        DemoSystems.AddTo(_tree);
        _tree.Show(DemoScenes.ById("animation_3d")!);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private World World => _tree.World;

    private Entity this[string id] => World.Resource<SceneEntities>()[id];

    private UiValues Panel => World.Resource<UiPages>()[this["panel"]];

    private Animator Player => World.Read<Animator>(this["crew"]);

    private Entity Bones => this["crew/Armature"];

    private ref Ragdoll Ragdoll => ref World.Get<Ragdoll>(Bones);

    private Vector3 PlaceOf(string id) => World.Read<LocalTransform>(this[id]).Translation;

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            TestTime.Tick(_tree, ref _frame);
    }

    private void Press(string action) => World.SendEvent(new UiAction(this["panel"], action, ""));

    private Entity BodyOf(string bone)
    {
        foreach (var chunk in World.Query<RagdollBone>())
        {
            var bones = chunk.ReadColumn<RagdollBone>();
            for (var i = 0; i < bones.Length; i++)
            {
                if (bones[i].Bone == bone && bones[i].Skeleton == Bones)
                    return chunk.Entities[i];
            }
        }

        throw new InvalidOperationException(bone);
    }

    private RagdollBone Bone(string bone) => World.Read<RagdollBone>(BodyOf(bone));

    private float HeightOf(string bone) => World.Read<LocalTransform>(BodyOf(bone)).Translation.Y;

    private void Idle()
    {
        Tick(30);
        Panel.Set("clip", "idle");
        Tick(30);
    }

    [Fact]
    public void TheCharacterRunsWithItsHammerAndTorchOnTheHand()
    {
        Tick(2);
        Assert.Equal("run", Player.Clip.Value);
        var pose = World.Resource<Skeletons>().PoseOf(Bones)!;
        Assert.Equal(31, World.Read<Skeleton>(Bones).Rig.Value!.BoneNames.Length);
        var expected = pose.GlobalOf(pose.FindBone("Hand.R")).Origin;
        Assert.True(Vector3.Distance(expected, PlaceOf("hand")) < 1e-4f, $"hand at {PlaceOf("hand")}, bone at {expected}");
        Assert.Equal(this["hand"], World.Read<Parent>(this["torch"]).Value);
        Tick(40);
        Assert.StartsWith("Step", Panel.Get<string>("lastEvent")); // the run's footsteps
    }

    [Fact]
    public void ThePanelIsReadyAndItsButtonsAreActions()
    {
        Tick(3);
        var page = World.Resource<UiPages>().ViewOf(this["panel"])!;
        page.QuerySelector("button[action=ragdoll]")!.PerformClick();
        Tick(2);
        Assert.True(Ragdoll.Simulated);
        Assert.True(Panel.Get<bool>("ragdoll"));
    }

    [Fact]
    public void PickingAClipCrossfadesToIt()
    {
        Tick(20);
        Panel.Set("blend", 0.2f);
        Tick();
        var before = KneeTurn();
        Panel.Set("clip", "walk");
        Tick();
        Assert.Equal("walk", Player.Clip.Value);
        Assert.Equal(0.2f, Player.Blend);
        Assert.True(MathF.Abs(KneeTurn() - before) < 0.35f, $"the knee jumped from {before} to {KneeTurn()} rad");
        Tick(60);
        Assert.Equal("walk", Panel.Get<string>("clip"));

        float KneeTurn()
        {
            var pose = World.Resource<Skeletons>().PoseOf(Bones)!;
            return 2f * MathF.Acos(Math.Clamp(MathF.Abs(pose.GetRotation(pose.FindBone("LowerLeg.L")).W), 0f, 1f));
        }
    }

    [Fact]
    public void AOneShotClipReturnsToIdleAndTheSpeedScales()
    {
        Tick();
        Panel.Set("speed", 2f);
        Panel.Set("clip", "swing");
        Tick(30); // 0.8 s at double speed
        Assert.Equal(2f, Player.Speed);
        Assert.StartsWith("HammerFist", Panel.Get<string>("lastEvent"));
        Tick(3);
        Assert.Equal("idle", Panel.Get<string>("clip"));
        Assert.Equal("idle", Player.Clip.Value);
    }

    [Fact]
    public void RootMotionWalksAndJumpsTheWalkerRoundAClosedLoop()
    {
        Tick();
        var start = PlaceOf("walker");
        Assert.Equal("circle", Clip());

        // Nearly half a circle to its left (+Z, it faces −X): across the circle, about a diameter on.
        Tick(110);
        Assert.Equal(0, Jumps());
        Assert.InRange(PlaceOf("walker").Z - start.Z, 1.4f, 1.8f);
        Assert.InRange(PlaceOf("walker").X - start.X, -0.35f, 0.05f);
        Tick(10);
        Assert.Equal(1, Jumps());
        Assert.Equal("jump", Clip());

        // The jump, the other half circle and the jump back close the loop.
        for (var i = 0; i < 600 && !(Jumps() == 2 && Clip() == "circle"); i++)
            Tick();
        Assert.Equal(2, Jumps());
        Assert.True(Vector3.Distance(start, PlaceOf("walker")) < 0.02f, $"back at {PlaceOf("walker")}, started at {start}");
        Assert.True(World.Read<Character3D>(this["walker"]).OnFloor);

        string Clip() => World.Read<Animator>(this["walker"]).Clip.Value;
        int Jumps() => World.Read<Rounds>(this["walker"]).Jumps;
    }

    [Fact]
    public void TheWorkshopLiftsUnlocksSwingsFlickersAndLocks()
    {
        var floor = PlaceOf("lift").Y;
        Tick();
        Assert.False(Latch().IsOpen);
        Tick(33); // 0.55 s: the lamp's first flicker
        Assert.True(World.Read<OmniLightSource>(this["lamp"]).Energy < 1f);
        Tick(57); // 1.5 s: unlocked at 1.4 s, the lift is rising
        Assert.True(Latch().IsOpen);
        Assert.Equal(1, Latch().Unlocks);
        Assert.Equal(Latch().Open, World.Read<MeshInstance>(this["latch"]).Material);
        Assert.Equal(LatchLight.Of(LatchLight.Open), World.Read<OmniLightSource>(this["latchLight"]).Color);
        Assert.InRange(PlaceOf("lift").Y - floor, 0.2f, 1.2f);
        Tick(48); // 2.3 s: the door is open
        Assert.True(DoorAngle() > 1.4f, $"door at {DoorAngle()} rad");
        Tick(30); // 2.8 s: the lift is at the top
        Assert.Equal(1.4f, PlaceOf("lift").Y - floor, 2);
        Tick(144); // 5.2 s: the door is shut and locked again
        Assert.False(Latch().IsOpen);
        Assert.True(DoorAngle() < 0.01f, $"door at {DoorAngle()} rad");
        Tick(138); // 7.5 s: it looped, unlocked again at 6 + 1.4 s
        Assert.Equal(2, Latch().Unlocks);

        DoorLatch Latch() => World.Read<DoorLatch>(this["latch"]);
        float DoorAngle() => 2f * MathF.Acos(Math.Clamp(MathF.Abs(World.Read<LocalTransform>(this["hinge"]).Rotation.W), 0f, 1f));
    }

    [Fact]
    public void TheChimeIsSilentUntilTheClipSaysSo()
    {
        var stream = World.Read<AudioEmitter3D>(this["chime"]).Stream.Value!;
        Assert.Equal("Assets/Audio/chime.ogg", stream.File);
        Assert.True(stream.Preload(), stream.LoadError); // the recording decodes
        Tick(60);
        Assert.False(World.Read<AudioEmitter3D>(this["chime"]).Playing);
        Tick(90); // 2.5 s; without an audio server nothing ends it
        Assert.True(World.Read<AudioEmitter3D>(this["chime"]).Playing);
    }

    [Fact]
    public void TheCharacterFallsLimpAndStandsUpAgain()
    {
        Tick(30);
        Assert.Equal(1f, Bone("Hips").HoldStrength);
        Assert.Equal(1f, Bone("Head").HoldStrength);
        Assert.Equal(0f, Bone("Chest").HoldStrength);
        Assert.Equal(1, ProjectSettings.Load(Path.Combine(AppContext.BaseDirectory, "project.mfproj")).Physics.Physics3D.SubstepCount);
        var standing = HeightOf("Hips");
        Press("ragdoll");
        Tick(180);
        Assert.True(HeightOf("Hips") < standing - 0.3f, $"collapsed: hips at {HeightOf("Hips")} (from {standing})");
        var pose = World.Resource<Skeletons>().PoseOf(Bones)!;
        var bone = pose.GlobalOf(pose.FindBone("Hips")).Origin;
        Assert.True(bone.Y < standing - 0.2f, $"the skinned bone followed its body: {bone}");

        Press("ragdoll");
        Tick(30);
        Assert.False(Ragdoll.Simulated);
        Assert.InRange(HeightOf("Hips"), standing - 0.15f, standing + 0.15f); // back with the animation
    }

    [Fact]
    public void AnActiveCharacterStandsWithItsPelvisAndHeadOnTheAnimation()
    {
        Idle();
        Press("active");
        Tick(30); // the drives fade in over 0.3 s
        Assert.True(Panel.Get<bool>("active") && Ragdoll.Simulated);
        Assert.Equal((1f, 1f), (Ragdoll.DriveStrength, Ragdoll.HoldStrength));
        for (var i = 0; i < 180; i++)
        {
            Tick();
            Assert.True(Bone("Hips").HoldError < 0.05f, $"frame {i}: the pelvis is {Bone("Hips").HoldError} m off its animated pose");
            Assert.True(Bone("Head").HoldError < 0.10f, $"frame {i}: the head is {Bone("Head").HoldError} m off");
        }
    }

    [Fact]
    public void APushedActiveCharacterStaggersAndRecovers()
    {
        Idle();
        Press("active");
        Tick(60);
        Press("push");
        var furthest = 0f;
        for (var i = 0; i < 30; i++)
        {
            Tick();
            furthest = MathF.Max(furthest, Bone("Chest").HoldError);
        }

        Assert.True(furthest > 0.10f, $"the chest staggered only {furthest} m");
        Tick(60); // 1.5 s after the push
        Assert.True(Bone("Chest").HoldError < 0.05f, $"the chest is still {Bone("Chest").HoldError} m off");
        Assert.True(Bone("Hips").HoldError < 0.05f);
    }

    [Fact]
    public void LettingGoFadesTheDrivesOutAndTheCharacterFalls()
    {
        Idle();
        Press("active");
        Tick(60);
        var standing = HeightOf("Hips");
        Press("active"); // let go
        Tick(120);
        Assert.False(Panel.Get<bool>("active"));
        Assert.Equal((0f, 0f), (Ragdoll.DriveStrength, Ragdoll.HoldStrength));
        Assert.True(Ragdoll.Simulated);
        Assert.True(HeightOf("Hips") < standing - 0.5f, $"it fell: the pelvis at {HeightOf("Hips")} (from {standing})");
        Assert.True(Bone("Hips").HoldError > 0.3f, "its hold error shows it lost its balance");

        Press("ragdoll"); // stand up: held again, the animation plays
        Tick(30);
        Assert.False(Ragdoll.Simulated);
        Assert.InRange(HeightOf("Hips"), standing - 0.15f, standing + 0.15f);
    }

    [Fact]
    public void OneArmCanBeActiveAloneAndReactsToAHit()
    {
        Idle();
        Press("active");
        Tick(30);
        Ragdoll.Simulated = false; // the drives stay on
        foreach (var bone in new[] { "Shoulder.L", "UpperArm.L", "LowerArm.L", "Hand.L" })
            World.Get<RagdollBone>(BodyOf(bone)).Simulated = true;
        Tick(120);
        Assert.Equal(BodyMode.Kinematic, World.Read<Body3D>(BodyOf("Chest")).Mode); // the rest still animates
        Assert.True(Error("LowerArm.L") < 10f, $"the forearm is {Error("LowerArm.L")}° off its animated pose");
        Assert.True(Error("Hand.L") < 10f, $"the hand is {Error("Hand.L")}° off");

        var hand = BodyOf("Hand.L");
        var start = World.Read<LocalTransform>(hand).Translation;
        World.Get<BodyVelocity3D>(hand).Linear += new Vector3(0, 0, 3) / World.Read<Body3D>(hand).Mass;
        var furthest = 0f;
        for (var i = 0; i < 30; i++)
        {
            Tick();
            furthest = MathF.Max(furthest, Vector3.Distance(World.Read<LocalTransform>(hand).Translation, start));
        }

        Assert.True(furthest > 0.10f, $"the hand moved only {furthest} m");
        Tick(90);
        Assert.True(Error("LowerArm.L") < 10f, $"the forearm came back: {Error("LowerArm.L")}°");

        float Error(string bone) => float.RadiansToDegrees(Bone(bone).DriveError);
    }
}
