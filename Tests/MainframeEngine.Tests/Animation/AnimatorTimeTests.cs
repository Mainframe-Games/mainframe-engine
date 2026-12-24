using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>
/// What an <see cref="Animator"/> makes of time, with numbers worked out by hand: crossfades, speed, loops, events in both directions, and root motion. The first step after a
/// clip starts shows its start; the ones after it go on.
/// </summary>
public sealed class AnimatorTimeTests : IDisposable
{
    private static readonly Quaternion s_quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
    private static readonly Quaternion s_tilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 4);

    private readonly World _world = new();
    private readonly JobScheduler _jobs = new(0, "Animator time test");
    private readonly Animators _animators;
    private readonly AnimationLibrary _library = new();
    private readonly Rig _rig = new()
    {
        BoneNames = ["Hips", "Spine"],
        BoneParents = [-1, 0],
        BoneRests = [Transform3D.FromTrs(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One), Transform3D.FromTrs(new Vector3(0, 0.2f, 0), Quaternion.Identity, Vector3.One)],
    };

    public AnimatorTimeTests() => _animators = new Animators(_world);

    public void Dispose()
    {
        _jobs.Dispose();
        _world.Dispose();
    }

    private static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(degrees));

    private static Position3DTrack Hips(float[] times, params Vector3[] values) => new Position3DTrack { Path = "Skeleton", Bone = "Hips", Times = times, Values = values };

    private static Rotation3DTrack Turns(string bone, float[] times, params Quaternion[] values) => new Rotation3DTrack { Path = "Skeleton", Bone = bone, Times = times, Values = values };

    private MainframeEngine.Animation Clip(string name, float length, AnimationLoopMode loop, params AnimationTrack[] tracks)
    {
        var clip = new MainframeEngine.Animation { Length = length, LoopMode = loop };
        foreach (var track in tracks)
            clip.AddTrack(track);
        _library.Add(name, clip);
        return clip;
    }

    // Shows the start of the clip.
    private Entity Start(string clip, float speed = 1f, string root = "")
    {
        var entity = _world.Spawn(new Skeleton(ResourceHandle.Of(_rig)), new Animator(ResourceHandle.Of(_library), clip) { Speed = speed, RootBone = root });
        Step(0f);
        return entity;
    }

    private void Step(float seconds, int times = 1)
    {
        for (var i = 0; i < times; i++)
            _animators.Advance(seconds, fixedStep: false, _jobs);
    }

    private void Play(Entity entity, string clip, float blend = 0f)
    {
        _world.Get<Animator>(entity).Play(clip, blend);
        Step(0f);
    }

    private SkeletonPose Pose(Entity entity) => _world.Skeletons.PoseOf(entity)!;

    private (Vector3 Position, float Yaw) Root(Entity entity) => (_world.Read<Animator>(entity).RootPosition, _world.Read<Animator>(entity).RootYaw);

    // Moves and turns as a body would by the root motion.
    private (Vector3 Position, float Yaw) Walk(Entity entity, int steps, float seconds)
    {
        var (position, yaw) = (Vector3.Zero, 0f);
        for (var i = 0; i < steps; i++)
        {
            Step(seconds);
            var (moved, turned) = Root(entity);
            position += Vector3.Transform(moved, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
            yaw += turned;
        }

        return (position, yaw);
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) => Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    private static void Near(Quaternion expected, Quaternion actual) =>
        Assert.True(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(expected), Quaternion.Normalize(actual))) > 1f - 1e-5f, $"expected {expected}, got {actual}");

    // Poses

    [Fact]
    public void ACrossfadeMixesBothClipsWhileTheyGoOn()
    {
        Clip("wave", 1f, AnimationLoopMode.Linear, Turns("Spine", [0, 0.5f, 1], Quaternion.Identity, s_quarter, Quaternion.Identity));
        Clip("lean", 2f, AnimationLoopMode.Linear, Turns("Spine", [0], s_tilt));
        Clip("still", 1f, AnimationLoopMode.Linear);
        var entity = Start("wave");
        Step(0.1f, 5);
        Near(s_quarter, Pose(entity).GetRotation(1));

        Play(entity, "lean", 0.2f);
        Step(0.1f); // half of it, with the wave at 0.6
        Near(Quaternion.Slerp(Quaternion.Slerp(s_quarter, Quaternion.Identity, 0.2f), s_tilt, 0.5f), Pose(entity).GetRotation(1));
        Step(0.15f);
        Near(s_tilt, Pose(entity).GetRotation(1));

        Play(entity, "wave", 0.4f);
        Step(0.2f);
        var mix = Pose(entity).GetRotation(1);
        Play(entity, "still", 0.4f); // has nothing for the bone, which goes to its rest from where it was
        Step(0.001f);
        Assert.True(MathF.Abs(Quaternion.Dot(mix, Pose(entity).GetRotation(1))) > 0.9999f, "it jumped");
        Step(0.5f);
        Near(Quaternion.Identity, Pose(entity).GetRotation(1));
    }

    [Fact]
    public void ALoopGoesFromTheLastKeyToTheFirst()
    {
        var track = new Position3DTrack { Path = "Skeleton", Bone = "Hips", Times = [0f, 1f], Values = [Vector3.Zero, new Vector3(10, 0, 0)] };
        Clip("loop", 2f, AnimationLoopMode.Linear, track);
        Clip("hold", 2f, AnimationLoopMode.Linear, new Position3DTrack { Path = "Skeleton", Bone = "Hips", Times = [0f, 1f], Values = track.Values, LoopWrap = false });
        var (loop, hold) = (Start("loop"), Start("hold"));
        Step(1.5f);
        Near(new Vector3(5, 0, 0), Pose(loop).GetPosition(0));
        Near(new Vector3(10, 0, 0), Pose(hold).GetPosition(0));
    }

    // Time and events

    private static List<string> Told(EventCursor<ClipEvent> events, Entity of)
    {
        var names = new List<string>();
        foreach (ref readonly var e in events.Read())
        {
            if (e.Entity == of)
                names.Add(e.Name.Value);
        }

        return names;
    }

    [Fact]
    public void AClipFitsADurationThroughItsSpeed()
    {
        var once = Clip("once", 0.5f, AnimationLoopMode.None, Hips([0, 0.5f], Vector3.Zero, Vector3.UnitY));
        once.AddEvent("Mid", 0.25f);
        once.AddEvent("End", 0.5f);
        using var events = _world.ReadEvents<ClipEvent>();
        using var ends = _world.ReadEvents<ClipFinished>();
        var entity = Start("once", speed: once.Length / 2f); // two seconds
        Step(0.1f, 19);
        Assert.Equal(["Mid"], Told(events, entity));
        Assert.Equal(0, ends.Read().Length);
        Step(0.1f, 2);
        Assert.Equal(["End"], Told(events, entity));
        Assert.Equal(new ClipFinished(entity, "once"), Assert.Single(ends.Read().ToArray()));
        Near(Vector3.UnitY, Pose(entity).GetPosition(0)); // stays there
    }

    [Fact]
    public void EventsComeInTheDirectionOfPlayAndOnceAPass()
    {
        var run = Clip("run", 1f, AnimationLoopMode.Linear);
        run.AddEvent("Left", 0.25f);
        run.AddEvent("Right", 0.75f);
        Clip("bounce", 1f, AnimationLoopMode.PingPong).AddEvent("Top", 0.9f);
        using var events = _world.ReadEvents<ClipEvent>();
        var back = Start("run", speed: -1f);
        Assert.Equal(1.0, _world.Read<Animator>(back).Position);
        var bounce = Start("bounce");
        Step(0.1f, 10);
        var read = events.Read().ToArray();
        Assert.Equal(["Right", "Left"], read.Where(e => e.Entity == back).Select(e => e.Name.Value));
        Assert.Equal(["Top"], read.Where(e => e.Entity == bounce).Select(e => e.Name.Value));
        Step(0.1f, 10);
        Assert.Equal(["Top"], Told(events, bounce)); // on its way back

        _world.Despawn(back);
        _world.Despawn(bounce);
        var far = Start("run");
        Step(2.5f); // over two loops at once
        Assert.Equal(["Left", "Right", "Left", "Right", "Left"], Told(events, far));
        _world.Get<Animator>(far).Seek(0.8);
        Step(0f);
        Step(0.1f);
        Assert.Empty(Told(events, far)); // what a seek goes over is not told
        Step(0.4f); // to 1.3
        Assert.Equal(["Left"], Told(events, far));
    }

    // Root motion

    private void Walks()
    {
        Clip("walk", 1f, AnimationLoopMode.Linear, Hips([0, 0.5f, 1], new Vector3(0, 1, 0), new Vector3(0, 0.9f, 1), new Vector3(0, 1, 2)));
        Clip("strafe", 1f, AnimationLoopMode.Linear, Hips([0, 1], new Vector3(0, 1, 0), new Vector3(1, 1, 0)));
        Clip("still", 1f, AnimationLoopMode.Linear, Turns("Spine", [0], Quaternion.Identity));
        Clip("spin", 1f, AnimationLoopMode.Linear, Turns("Hips", [0, 0.25f, 0.5f, 0.75f, 1], Yaw(0), Yaw(90), Yaw(180), Yaw(270), Yaw(360)));
        // A quarter of a circle of 1 m to the left in a loop, facing along it.
        var parts = Enumerable.Range(0, 9).Select(k => k / 8f).ToArray();
        Clip("circle", 1f, AnimationLoopMode.Linear, Hips(parts, [.. parts.Select(t => new Vector3(1 - MathF.Cos(MathF.PI / 2 * t), 1, MathF.Sin(MathF.PI / 2 * t)))]),
            Turns("Hips", parts, [.. parts.Select(t => Yaw(90 * t))]));
    }

    [Fact]
    public void TheStrideLeavesThePoseAndTheBobStays()
    {
        Walks();
        var entity = Start("walk", root: "Hips");
        Assert.Equal(Vector3.Zero, Root(entity).Position);
        Step(0.25f);
        Near(new Vector3(0, 0, 0.5f), Root(entity).Position);
        Near(new Vector3(0, 0.95f, 0), Pose(entity).GetPosition(0));

        _world.Get<Animator>(entity).RootVertical = true; // then up and down is the entity's too
        Play(entity, "still");
        Play(entity, "walk");
        Step(0.25f);
        Near(new Vector3(0, -0.05f, 0.5f), Root(entity).Position);
        Near(new Vector3(0, 1, 0), Pose(entity).GetPosition(0));

        var keyed = Start("walk");
        Step(0.25f);
        Assert.Equal(Vector3.Zero, Root(keyed).Position);
        Near(new Vector3(0, 0.95f, 0.5f), Pose(keyed).GetPosition(0));
    }

    [Fact]
    public void LoopsAddWhatTheWholeClipMoves()
    {
        Walks();
        var entity = Start("walk", root: "Hips");
        Step(0.75f);
        Step(0.5f); // to 0.25 of the next
        Near(new Vector3(0, 0, 1), Root(entity).Position);
        Step(2.5f);
        Near(new Vector3(0, 0, 5), Root(entity).Position);
        Near(new Vector3(0, 0, 6), Walk(entity, 180, 1f / 60f).Position, 1e-3f);
        _world.Get<Animator>(entity).Speed = -1f;
        Step(0.5f);
        Near(new Vector3(0, 0, -1), Root(entity).Position);
    }

    [Fact]
    public void ATurnCarriesTheMovementRound()
    {
        Walks();
        var entity = Start("circle", root: "Hips");
        Step(0.5f);
        Assert.Equal(MathF.PI / 4, Root(entity).Yaw, 3);
        Near(Quaternion.Identity, Pose(entity).GetRotation(0));
        Near(new Vector3(0, 1, 0), Pose(entity).GetPosition(0));

        var (position, yaw) = Walk(Start("circle", root: "Hips"), 240, 1f / 60f); // four loops
        Near(Vector3.Zero, position, 2e-3f);
        Assert.Equal(MathF.Tau, yaw, 3);
        (position, yaw) = Walk(Start("circle", root: "Hips"), 4, 0.25f);
        Near(new Vector3(1, 0, 1), position, 2e-3f);
        Assert.Equal(MathF.PI / 2, yaw, 3);

        var spin = Start("spin", root: "Hips"); // more than half a turn between its ends
        Step(1f);
        Assert.Equal(MathF.Tau, Root(spin).Yaw, 3);
        Assert.Equal(MathF.Tau, Walk(spin, 60, 1f / 60f).Yaw, 3);
    }

    [Fact]
    public void ACrossfadeMixesTheMovement()
    {
        Walks();
        var entity = Start("walk", root: "Hips");
        Step(0.1f);
        Play(entity, "strafe", 0.5f);
        Step(0.25f); // half of 0.5 forward and of 0.25 to the left
        Near(new Vector3(0.125f, 0, 0.25f), Root(entity).Position);
        Step(0.5f);
        Near(new Vector3(0.5f, 0, 0), Root(entity).Position);
        Play(entity, "still", 0.5f);
        Step(0.25f);
        Near(new Vector3(0.125f, 0, 0), Root(entity).Position);
    }
}
