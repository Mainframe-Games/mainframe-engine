using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Localization;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation;

/// <summary>
/// The generated Blender-style character as entities: what a glTF file with bones, a skin and clips is read into, how the skin follows a pose, and how the character walks by
/// its clips' root motion, with a window or on a server.
/// </summary>
/// <remarks>Needs the Assimp native library.</remarks>
[Collection(nameof(LocalizationState))] // the host of a server sets the catalogs
public sealed class CharacterEntityTests
{
    private static string CharacterPath => Path.Combine(AppContext.BaseDirectory, "Assets", "Models", "Character", SkinnedCharacter.File);

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) => Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    private static Entity With<T>(World world, SceneEntities entities) where T : unmanaged => entities.All.ToArray().Single(entity => world.Has<T>(entity));

    private static ArrayMesh MeshOf(World world, Entity body) => Assert.IsType<ArrayMesh>(world.Read<MeshInstance>(body).Mesh.Value);

    // The file

    [Fact]
    public void AFileIsReadIntoBonesASkinnedMeshAndItsClips()
    {
        using var world = new World();
        var meta = new AssetDatabase(AppContext.BaseDirectory).ReadOrCreateMeta(CharacterPath, create: false);
        var model = ModelImporter.ImportEntities(CharacterPath, ModelImportSettings.FromMeta(meta)).Spawn(world);
        var bones = With<Skeleton>(world, model);
        var pose = world.Skeletons.PoseOf(bones)!;
        Assert.Equal((SkinnedCharacter.BoneCount, 0, -1), (pose.BoneCount, pose.FindBone("Hips"), pose.ParentOf(0)));
        var hand = pose.FindBone(SkinnedCharacter.HandBone);
        Assert.Equal("LowerArm.R", pose.NameOf(pose.ParentOf(hand)));
        Near(new Vector3(0, 1, 0), pose.RestOf(0).Origin);
        Near(new Vector3(-0.72f, 1.52f, 0), pose.GlobalRestOf(hand).Origin);
        Near(new Vector3(-0.72f, 1.52f, 0), pose.GlobalOf(hand).Origin);

        var body = With<Skinned>(world, model);
        Assert.Equal(bones, world.Read<Skinned>(body).Skeleton);
        var mesh = MeshOf(world, body);
        Assert.Equal((2, true), (mesh.SurfaceCount, mesh.IsSkinned));
        var triangles = 0;
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            var surface = mesh.GetSurface(s);
            surface.Validate();
            triangles += surface.IndexCount / 3;
            Assert.All(surface.Weights, w => Assert.Equal(1f, w.X + w.Y + w.Z + w.W, 3));
        }

        Assert.Equal(SkinnedCharacter.TriangleCount, triangles);
        var skin = world.Read<Skinned>(body).Skin.Value!;
        Assert.Equal(SkinnedCharacter.BoneCount, skin.BindCount);
        Assert.All(skin.BindNames, name => Assert.True(pose.FindBone(name) >= 0, name));

        var animator = world.Read<Animator>(With<Animator>(world, model));
        Assert.Equal((true, bones), (animator.Clip.IsEmpty, animator.Skeleton));
        MainframeEngine.Animation Clip(string name) => animator.Library.Value!.Get(name)!;
        Assert.Equal(SkinnedCharacter.Clips.Order(), animator.Library.Value!.Animations.Select(clip => clip.ResourceName).Order());
        Assert.All(["run", "idle", "craft", "circle"], name => Assert.Equal(AnimationLoopMode.Linear, Clip(name).LoopMode)); // from the file and from its .mfmeta
        Assert.All(["swing", "jump"], name => Assert.Equal(AnimationLoopMode.None, Clip(name).LoopMode));
        Assert.Equal(SkinnedCharacter.JumpDistance, Clip("jump").Tracks.OfType<Position3DTrack>().Single(track => track.Bone == "Hips").Sample(SkinnedCharacter.JumpLength).Z, 3);
        Assert.Equal(0.66f, Clip("run").Length, 2);
        Assert.Equal([("HammerFist", SkinnedCharacter.SwingEventTime)], Clip("swing").GetEvents().ToArray());
        Assert.Equal(["Step", "Step"], Clip("run").GetEvents().Select(e => e.Name));
        Assert.Equal([("Tap", 0.5f)], Clip("craft").GetEvents().ToArray());
    }

    [Fact]
    public void TheSettingsOfAFileScaleItAndChangeItsClips()
    {
        using var world = new World();
        var settings = new ModelImportSettings
        {
            Scale = 0.5f,
            Clips = [new ModelClipSettings { Name = "run", Loop = AnimationLoopMode.PingPong, Rename = "jog" }, new ModelClipSettings { Name = "swing", Events = [new ModelClipEvent("Hit", 0.25f)] }],
        };
        var model = ModelImporter.ImportEntities(CharacterPath, settings).Spawn(world);
        world.PropagateTransforms();
        var bones = With<Skeleton>(world, model);
        var pose = world.Skeletons.PoseOf(bones)!;
        var hand = world.Read<GlobalTransform>(bones).ToTransform3D() * pose.GlobalOf(pose.FindBone(SkinnedCharacter.HandBone));
        Assert.Equal(0.76f, hand.Origin.Y, 3);
        var clips = world.Read<Animator>(With<Animator>(world, model)).Library.Value!;
        Assert.Null(clips.Get("run"));
        Assert.Equal(AnimationLoopMode.PingPong, clips.Get("jog")!.LoopMode);
        Assert.Equal([("Hit", 0.25f)], clips.Get("swing")!.GetEvents().ToArray());

        var still = ModelImporter.ImportEntities(CharacterPath, new ModelImportSettings { ImportAnimations = false }).Spawn(world);
        Assert.DoesNotContain(still.All.ToArray(), entity => world.Has<Animator>(entity));
        Assert.Equal(1, still.All.ToArray().Count(entity => world.Has<Skeleton>(entity)));
    }

    [Fact]
    public void TheSkinFollowsThePoseAndItsBoundsHoldEveryPoint()
    {
        using var world = new World();
        var model = ModelImporter.ImportEntities(CharacterPath).Spawn(world);
        var pose = world.Skeletons.PoseOf(With<Skeleton>(world, model))!;
        var body = With<Skinned>(world, model);
        var (mesh, skin) = (MeshOf(world, body), world.Read<Skinned>(body).Skin.Value);
        var state = new SkinState();
        Assert.True(state.Update(mesh, skin, pose, Matrix4x4.Identity));
        var surface = mesh.GetSurface(0);
        for (var v = 0; v < surface.VertexCount; v += 97) // as it was modelled
            Near(surface.Positions[v], state.SkinPoint(surface.Positions[v], surface.Joints.AsSpan(v * 4, 4), surface.Weights[v]));
        var rest = state.Bounds;

        ref var animator = ref world.Get<Animator>(With<Animator>(world, model));
        animator.Play("swing");
        animator.Seek(0.3); // the hand is over the head
        using var jobs = new JobScheduler(0, "Skin test");
        new Animators(world).Advance(0f, fixedStep: false, jobs);
        Assert.True(pose.GlobalOf(pose.FindBone(SkinnedCharacter.HandBone)).Origin.Y > 1.8f);
        Assert.True(state.Update(mesh, skin, pose, Matrix4x4.Identity));
        Assert.True(state.Bounds.Max.Y > rest.Max.Y + 0.1f);
        var (min, max) = (new Vector3(float.MaxValue), new Vector3(float.MinValue));
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            surface = mesh.GetSurface(s);
            for (var v = 0; v < surface.VertexCount; v++)
            {
                var point = state.SkinPoint(surface.Positions[v], surface.Joints.AsSpan(v * 4, 4), surface.Weights[v]);
                (min, max) = (Vector3.Min(min, point), Vector3.Max(max, point));
            }
        }

        Assert.Equal(state.Bounds.Min, Vector3.Min(state.Bounds.Min, min + new Vector3(1e-4f)));
        Assert.Equal(state.Bounds.Max, Vector3.Max(state.Bounds.Max, max - new Vector3(1e-4f)));
    }

    // Root motion

    // A body that its clips move, with the character standing in it.
    private static Entity Walker(SceneTree tree, EntityScene model, Vector3 at, float degrees, string clip)
    {
        var world = tree.World;
        var parts = model.Spawn(world);
        var body = world.Spawn(new LocalTransform(at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(degrees)), Vector3.One), default(GlobalTransform),
            new Body3D(BodyMode.Kinematic), new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }) { Offset = new Vector3(0, 0.9f, 0) }, default(BodyVelocity3D));
        world.Add(body, new Character3D());
        world.Add(body, new Animator(world.Read<Animator>(With<Animator>(world, parts)).Library, clip) { Skeleton = With<Skeleton>(world, parts), RootBone = "Hips", FixedStep = true });
        world.Remove<Animator>(parts.All[0]);
        world.Add(parts.All[0], new Parent(body));
        return body;
    }

    [Fact]
    public void AJumpCarriesTheBodyForwardAndACircleBringsItBack()
    {
        using var h = new PhysicsHarness3D();
        var world = h.Tree.World;
        world.SetResource(new Swing());
        ByRootMotion.AddSystems(h.Tree.Schedules);
        h.AddFloor();
        var body = Walker(h.Tree, ModelImporter.ImportEntities(CharacterPath), new Vector3(2, 0.05f, -1), 90, ""); // towards +X
        h.Run(10);
        Vector3 Place() => world.Read<LocalTransform>(body).Translation;
        Vector3 Forward() => Vector3.Transform(Vector3.UnitZ, world.Read<LocalTransform>(body).Rotation);
        var start = Place();
        world.Get<Animator>(body).Play("jump");
        h.RunSeconds((float)SkinnedCharacter.JumpLength + 0.2f);
        Near(start + new Vector3(SkinnedCharacter.JumpDistance, 0, 0), Place(), 0.06f); // on the floor: the arc stays in the pose
        Assert.True(world.Read<Character3D>(body).OnFloor);
        var hips = world.Skeletons.PoseOf(world.Read<Animator>(body).Skeleton)!.GetPosition(0);
        Assert.Equal((0f, 0f), (hips.X, hips.Z));

        start = Place();
        world.Get<Animator>(body).Play("circle");
        h.RunSeconds(1f);
        Near(start + new Vector3(SkinnedCharacter.CircleRadius, 0, -SkinnedCharacter.CircleRadius), Place(), 0.1f); // a quarter to the left
        Near(-Vector3.UnitZ, Forward(), 0.08f);
        h.RunSeconds(3f);
        Near(start, Place(), 0.1f);
        Near(Vector3.UnitX, Forward(), 0.08f);
    }

    [Fact]
    public void AServerPlaysTheSameEveryTime()
    {
        static (Vector3 Position, Quaternion Rotation, uint Hit, uint End) Run()
        {
            var settings = new ProjectSettings { Name = "CharacterEntityTest" };
            settings.Audio.Enabled = false;
            using var host = new HeadlessHost(settings, new GameHostOptions { MaxFrames = 120, FixedFps = 60 });
            var world = host.Tree.World;
            world.SetResource(new Swing());
            ByRootMotion.AddSystems(host.Tree.Schedules);
            world.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(40, 1, 40) }));
            var model = ModelImporter.ImportEntities(CharacterPath);
            var walker = Walker(host.Tree, model, new Vector3(0, 0.05f, 0), 0, "circle");
            var fighter = model.Spawn(world);
            var animator = With<Animator>(world, fighter);
            world.Get<Animator>(animator).Play("swing");
            Assert.Equal(ExitCode.Ok, host.Run());
            Assert.Null(host.Tree.Servers.Render);
            var place = world.Read<LocalTransform>(walker);
            var swing = world.Resource<Swing>()!;
            return (place.Translation, place.Rotation, swing.Hit, swing.End);
        }

        var first = Run();
        Near(new Vector3(2 * SkinnedCharacter.CircleRadius, 0, 0), first.Position, 0.1f); // half of the circle
        Assert.InRange(first.Hit, 23u, 26u); // at 0.4 of a second
        Assert.InRange(first.End, 47u, 50u);
        Assert.Equal(first, Run());
    }

    internal sealed class Swing
    {
        public uint Frames, Hit, End;
    }
}

internal static partial class ByRootMotion
{
    [System(Schedule.FixedUpdate)]
    private static void Go(ref LocalTransform place, ref BodyVelocity3D velocity, in Animator animator, Res<ScheduleTime> time)
    {
        var motion = Vector3.Transform(animator.RootPosition, place.Rotation) / (float)time.Value.Delta;
        velocity.Linear = motion with { Y = velocity.Linear.Y - (9.81f * (float)time.Value.Delta) };
        place.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, animator.RootYaw);
    }

    [System(Schedule.PostUpdate)]
    private static void Listen(EventReader<ClipEvent> events, EventReader<ClipFinished> ends, ResMut<CharacterEntityTests.Swing> swing)
    {
        var told = swing.Value;
        told.Frames++;
        foreach (ref readonly var e in events)
        {
            if (e.Name == "HammerFist")
                told.Hit = told.Frames;
        }

        foreach (ref readonly var _ in ends)
            told.End = told.Frames;
    }
}
