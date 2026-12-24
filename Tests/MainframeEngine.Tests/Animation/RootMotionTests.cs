using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>
/// ADR 0210: <see cref="Animator.RootBone"/> on bones built in code (hips at rest 1 m up with a spine): the pose keeps the hips at
/// their rest horizontally (and vertically with <see cref="Animator.RootVertical"/>) and facing their rest yaw, while the movement
/// and the turn come out per update; loop wraps add the clip's whole displacement, turns carry the movement into the character's
/// facing, crossfades mix both clips' motion.
/// </summary>
public sealed class RootMotionTests : IDisposable
{
    private const float Epsilon = 1e-4f;

    private static Quaternion Yaw(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(degrees));

    private readonly World _world = new();
    private readonly JobScheduler _jobs = new(0, "Root motion test");
    private readonly Animators _animators;
    private readonly Entity _entity;

    public RootMotionTests()
    {
        _animators = new Animators(_world);
        var rig = new Rig
        {
            BoneNames = ["Hips", "Spine"],
            BoneParents = [-1, 0],
            BoneRests = [Transform3D.FromTrs(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One), Transform3D.FromTrs(new Vector3(0, 0.2f, 0), Quaternion.Identity, Vector3.One)],
        };
        _entity = _world.Spawn(new Skeleton(ResourceHandle.Of(rig)), new Animator(ResourceHandle.Of(Clips())) { RootBone = "Hips" });
    }

    private ref Animator Animator => ref _world.Get<Animator>(_entity);

    private SkeletonPose Pose => _world.Skeletons.PoseOf(_entity)!;

    public void Dispose()
    {
        _jobs.Dispose();
        _world.Dispose();
    }

    private void Advance(double seconds) => _animators.Advance((float)seconds, fixedStep: false, _jobs);

    // From its start, which the first step shows.
    private void Start(string clip, float blend = 0f)
    {
        Animator.Play(clip, blend);
        Animator.Restart();
        Advance(0);
    }

    private static AnimationLibrary Clips()
    {
        // walk: 2 m/s forward (+Z), the hips bobbing down 0.1 m mid-stride.
        var walk = new MainframeEngine.Animation { Length = 1f, LoopMode = AnimationLoopMode.Linear };
        walk.AddTrack(new Position3DTrack
        {
            Path = "Skeleton",
            Bone = "Hips",
            Times = [0, 0.5f, 1],
            Values = [new Vector3(0, 1, 0), new Vector3(0, 0.9f, 1), new Vector3(0, 1, 2)],
        });
        walk.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Spine", Times = [0, 1], Values = [Quaternion.Identity, Quaternion.Identity] });
        // strafe: 1 m/s to the left (+X).
        var strafe = new MainframeEngine.Animation { Length = 1f, LoopMode = AnimationLoopMode.Linear };
        strafe.AddTrack(new Position3DTrack { Path = "Skeleton", Bone = "Hips", Times = [0, 1], Values = [new Vector3(0, 1, 0), new Vector3(1, 1, 0)] });
        // circle: a quarter turn left per loop on a 1 m arc, the hips' yaw following the path.
        var circle = new MainframeEngine.Animation { Length = 1f, LoopMode = AnimationLoopMode.Linear };
        var times = new float[9];
        var positions = new Vector3[9];
        var rotations = new Quaternion[9];
        for (var k = 0; k < times.Length; k++)
        {
            var t = k / 8f;
            var angle = MathF.PI / 2 * t;
            times[k] = t;
            positions[k] = new Vector3(1 - MathF.Cos(angle), 1, MathF.Sin(angle));
            rotations[k] = Yaw(90 * t);
        }

        circle.AddTrack(new Position3DTrack { Path = "Skeleton", Bone = "Hips", Times = times, Values = positions });
        circle.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Hips", Times = times, Values = rotations });
        // spin: a whole turn in place per loop (more than half a circle between its ends).
        var spin = new MainframeEngine.Animation { Length = 1f, LoopMode = AnimationLoopMode.Linear };
        spin.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Hips", Times = [0, 0.25f, 0.5f, 0.75f, 1], Values = [Yaw(0), Yaw(90), Yaw(180), Yaw(270), Yaw(360)] });
        // still: no root track.
        var still = new MainframeEngine.Animation { Length = 1f, LoopMode = AnimationLoopMode.Linear };
        still.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Spine", Times = [0], Values = [Quaternion.Identity] });

        var library = new AnimationLibrary();
        library.Add("walk", walk);
        library.Add("strafe", strafe);
        library.Add("circle", circle);
        library.Add("spin", spin);
        library.Add("still", still);
        return library;
    }

    private static void AssertNear(Vector3 expected, Vector3 actual, float epsilon = Epsilon) =>
        Assert.True(Vector3.Distance(expected, actual) < epsilon, $"expected {expected}, got {actual}");

    // Follows the motion the way a body would: move by the delta in the current facing, then turn.
    private (Vector3 Position, float Yaw) Integrate(int steps, double step, Vector3 position = default, float yaw = 0)
    {
        for (var i = 0; i < steps; i++)
        {
            Advance(step);
            position += Vector3.Transform(Animator.RootPosition, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw));
            yaw += Animator.RootYaw;
        }

        return (position, yaw);
    }

    [Fact]
    public void TheHorizontalMovementLeavesThePoseAndComesOutPerUpdate()
    {
        Start("walk");
        AssertNear(new Vector3(0, 1, 0), Pose.GetPosition(0));
        Assert.Equal(Vector3.Zero, Animator.RootPosition); // the start of a clip does not move

        Advance(0.25);
        AssertNear(new Vector3(0, 0, 0.5f), Animator.RootPosition);
        AssertNear(new Vector3(0, 0.95f, 0), Pose.GetPosition(0)); // the bob stays, the stride goes
        Advance(0.25);
        AssertNear(new Vector3(0, 0, 0.5f), Animator.RootPosition); // each update replaces the last one's
        Assert.Equal(0f, Animator.RootYaw);

        Animator.Paused = true;
        Advance(0.25);
        Assert.Equal(Vector3.Zero, Animator.RootPosition); // consumed: nothing moved in this update
    }

    [Fact]
    public void VerticalRootMotionMovesTheCharacterInsteadOfTheHips()
    {
        Animator.RootVertical = true;
        Start("walk");
        Advance(0.25);
        AssertNear(new Vector3(0, -0.05f, 0.5f), Animator.RootPosition);
        AssertNear(new Vector3(0, 1, 0), Pose.GetPosition(0));
    }

    [Fact]
    public void LoopWrapsAddTheClipsWholeDisplacement()
    {
        Start("walk");
        Advance(0.75);
        Advance(0.5); // 0.75 → 1 → 0 → 0.25
        AssertNear(new Vector3(0, 0, 1), Animator.RootPosition);
        Advance(2.5); // two and a half loops in one update
        AssertNear(new Vector3(0, 0, 5), Animator.RootPosition);

        var (position, _) = Integrate(180, 1.0 / 60);
        AssertNear(new Vector3(0, 0, 6), position, 1e-3f);

        Animator.Speed = -1f; // backwards walks back
        Advance(0.5);
        AssertNear(new Vector3(0, 0, -1), Animator.RootPosition);
    }

    [Fact]
    public void TurnsComeOutOfThePoseAndCarryTheMovementRound()
    {
        Start("circle");
        Advance(0.5);
        Assert.Equal(float.DegreesToRadians(45), Animator.RootYaw, 3);
        Assert.Equal(0f, RootMotionTracks.Yaw(Pose.GetRotation(0)), 4); // the hips keep facing forward
        AssertNear(new Vector3(0, 1, 0), Pose.GetPosition(0));

        // Four loops close the circle: back at the start, a whole turn later, in small steps or in big ones.
        Start("circle");
        var (position, yaw) = Integrate(240, 1.0 / 60);
        AssertNear(Vector3.Zero, position, 2e-3f);
        Assert.Equal(MathF.Tau, yaw, 3);
        // After one loop the character is a quarter circle on, facing +X.
        Start("circle");
        (position, yaw) = Integrate(4, 0.25);
        AssertNear(new Vector3(1, 0, 1), position, 2e-3f);
        Assert.Equal(MathF.PI / 2, yaw, 3);
        Start("circle");
        (position, yaw) = Integrate(3, 0.7);
        Start("circle");
        var (expected, expectedYaw) = Integrate(126, 1.0 / 60);
        AssertNear(expected, position, 3e-2f); // big steps chord the arc a little
        Assert.Equal(expectedYaw, yaw, 3);
    }

    [Fact]
    public void AClipTurningMoreThanHalfACircleLoopsByItsWholeTurn()
    {
        Start("spin");
        Advance(1.0); // exactly one loop in one update: 0 → 1
        Assert.Equal(MathF.Tau, Animator.RootYaw, 3);
        var (_, yaw) = Integrate(60, 1.0 / 60);
        Assert.Equal(MathF.Tau, yaw, 3);
    }

    [Fact]
    public void CrossfadesMixBothClipsMotionByTheBlendWeight()
    {
        Start("walk");
        Advance(0.1);
        Start("strafe", 0.5f);
        Advance(0.25); // half way: walk 0.5 m forward, strafe 0.25 m left, mixed 50/50
        AssertNear(new Vector3(0.125f, 0, 0.25f), Animator.RootPosition);
        Advance(0.5); // the blend ends: strafe only
        AssertNear(new Vector3(0.5f, 0, 0), Animator.RootPosition);

        Start("still", 0.5f); // a clip without root tracks blends the motion out
        Advance(0.25);
        AssertNear(new Vector3(0.125f, 0, 0), Animator.RootPosition);
    }

    [Fact]
    public void WithoutARootBoneTheBoneMovesAsKeyed()
    {
        Animator.RootBone = default;
        Start("walk");
        Advance(0.25);
        Assert.Equal(Vector3.Zero, Animator.RootPosition);
        AssertNear(new Vector3(0, 0.95f, 0.5f), Pose.GetPosition(0));

        // It applies from the next update on.
        Animator.RootBone = "Hips";
        Advance(0.25);
        AssertNear(new Vector3(0, 0, 0.5f), Animator.RootPosition);
        AssertNear(new Vector3(0, 0.9f, 0), Pose.GetPosition(0));
    }

    [Fact]
    public void YawIsTheTwistAboutUpWhicheverSideTheSwingIsOn()
    {
        var swing = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.6f);
        var twist = Yaw(30);
        Assert.Equal(float.DegreesToRadians(30), RootMotionTracks.Yaw(twist * swing), 4);
        Assert.Equal(float.DegreesToRadians(30), RootMotionTracks.Yaw(swing * twist), 4);
        Assert.Equal(float.DegreesToRadians(30), RootMotionTracks.Yaw(-twist), 4); // the same rotation
        Assert.Equal(0f, RootMotionTracks.Yaw(Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI)), 4);
    }
}
