using System.Numerics;

namespace MainframeEngine.Tests.Animation;

/// <summary>#366: poses worked out together are the ones each player alone would have set, whoever reads them and when.</summary>
public sealed class SkeletonPoseTests
{
    private const int Bones = 12;
    private static readonly GameTime Frame = new() { DeltaTime = 1f / 60f };

    private static Skeleton3D Skeleton(string name)
    {
        var skeleton = new Skeleton3D { Name = name };
        for (var i = 0; i < Bones; i++)
            skeleton.AddBone($"B{i}", i - 1, new Transform3D(Basis.Identity, new Vector3(0f, i, 0f)));
        return skeleton;
    }

    private static MainframeEngine.Animation Clip(string name, int seed, int bones)
    {
        var random = new Random(seed);
        var clip = new MainframeEngine.Animation { ResourceName = name, Length = 1f, LoopMode = AnimationLoopMode.Linear };
        for (var i = 0; i < bones; i++)
        {
            clip.AddTrack(new Rotation3DTrack
            {
                Path = "Skeleton",
                Bone = $"B{i}",
                Times = [0f, 0.4f, 0.8f],
                Values = [.. Enumerable.Range(0, 3).Select(_ => Quaternion.CreateFromYawPitchRoll(random.NextSingle(), random.NextSingle(), random.NextSingle()))],
                Interpolation = i % 2 == 0 ? AnimationInterpolation.Linear : AnimationInterpolation.Cubic,
            });
            if (i % 3 == 0)
                clip.AddTrack(new Position3DTrack { Path = "Skeleton", Bone = $"B{i}", Times = [0f, 0.5f], Values = [Vector3.UnitY, new Vector3(random.NextSingle())] });
            if (i % 5 == 0)
                clip.AddTrack(new Scale3DTrack { Path = "Skeleton", Bone = $"B{i}", Times = [0f, 0.5f], Values = [Vector3.One, new Vector3(1f + random.NextSingle())] });
        }

        return clip;
    }

    private sealed class Crowd : IDisposable
    {
        public readonly SceneTree Tree = new(new ServerRegistry());
        public readonly List<AnimationPlayer> Players = [];
        public readonly List<Skeleton3D> Skeletons = [];
        private readonly JobScheduler _jobs;

        public Crowd(int count, int workers)
        {
            _jobs = new JobScheduler(workers, "Poses test");
            SkeletonPoseQueue.Of(Tree).Scheduler = _jobs;
            var library = new AnimationLibrary();
            library.Animations.Add(Clip("a", 1, Bones));
            library.Animations.Add(Clip("b", 2, Bones / 2)); // the rest blends to the rest pose
            for (var i = 0; i < count; i++)
            {
                var root = new Node3D { Name = $"C{i}" };
                var skeleton = Skeleton("Skeleton");
                var player = new AnimationPlayer { Name = "Player" };
                player.AddAnimationLibrary("", library);
                root.AddChild(skeleton);
                root.AddChild(player);
                Tree.Root.AddChild(root);
                Players.Add(player);
                Skeletons.Add(skeleton);
                player.Play("a", customSpeed: 0.5f + i * 0.03f);
            }
        }

        public void Dispose() => _jobs.Dispose();
    }

    private static string Pose(Skeleton3D skeleton) => string.Join("\n", Enumerable.Range(0, Bones).Select(b =>
        $"{skeleton.GetBonePosePosition(b)} {skeleton.GetBonePoseRotation(b)} {skeleton.GetBonePoseScale(b)} {skeleton.GetBoneGlobalPoseMatrix(b)}"));

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(7)]
    public void PosesTogetherAreThePosesOneByOne(int workers)
    {
        const int count = 40;
        using var together = new Crowd(count, workers);
        using var alone = new Crowd(count, 0);
        for (var frame = 0; frame < 40; frame++)
        {
            foreach (var crowd in new[] { together, alone })
            {
                for (var i = 0; i < count; i++)
                {
                    var player = crowd.Players[i];
                    if (frame == 5 + i % 4)
                        player.Play("b", customBlend: 0.3);
                    if (frame == 12 + i % 4) // during the crossfade: from the pose as it is
                        player.Play("a", customBlend: 0.2);
                    if (frame == 30 && i % 3 == 0)
                        player.Stop();
                    if (ReferenceEquals(crowd, alone))
                    {
                        player.Advance(Frame.DeltaTime);
                        Pose(crowd.Skeletons[i]); // reading it now has it worked out now
                    }
                }

                if (ReferenceEquals(crowd, together))
                    crowd.Tree.Tick(Frame);
            }

            for (var i = 0; i < count; i++)
                Assert.Equal(Pose(alone.Skeletons[i]), Pose(together.Skeletons[i]));
        }
    }

    [Fact]
    public void AReaderRightAfterTheUpdateSeesIt()
    {
        using var crowd = new Crowd(1, 0);
        var (player, skeleton) = (crowd.Players[0], crowd.Skeletons[0]);
        var before = Pose(skeleton);
        var version = skeleton.PoseVersion;
        player.Advance(0.2);
        Assert.NotEqual(version, skeleton.PoseVersion);
        Assert.NotEqual(before, Pose(skeleton));

        // What code sets after the update stays, and what it set before is animated over.
        skeleton.SetBonePoseRotation(1, Quaternion.Identity);
        player.Advance(0.1);
        skeleton.SetBonePoseRotation(2, Quaternion.Identity);
        Assert.NotEqual(Quaternion.Identity, skeleton.GetBonePoseRotation(1));
        Assert.Equal(Quaternion.Identity, skeleton.GetBonePoseRotation(2));
    }

    [Fact]
    public void APoseThatWaitsIsNotLostToAnotherClip()
    {
        using var read = new Crowd(1, 0);
        using var unread = new Crowd(1, 0);
        foreach (var crowd in new[] { read, unread })
        {
            crowd.Players[0].Advance(0.2);
            if (ReferenceEquals(crowd, read))
                Pose(crowd.Skeletons[0]);
            crowd.Players[0].Play("b", customBlend: 0); // moves half of the bones: the others keep the pose of a
            crowd.Players[0].Advance(0.1);
        }

        Assert.Equal(Pose(read.Skeletons[0]), Pose(unread.Skeletons[0]));
        Assert.NotEqual(Quaternion.Identity, unread.Skeletons[0].GetBonePoseRotation(Bones - 1));
    }

    [Fact]
    public void FreeingASkeletonThatWaitsIsHarmless()
    {
        using var crowd = new Crowd(3, 0);
        crowd.Players[1].Advance(0.1);
        var skeleton = crowd.Skeletons[1];
        skeleton.Parent!.RemoveChild(skeleton);
        skeleton.Dispose();
        crowd.Tree.Tick(Frame);
        crowd.Tree.Tick(Frame);
        crowd.Players[1].Play("b");
    }

    [Fact]
    public void SteadyPosesAllocateNothing()
    {
        using var crowd = new Crowd(30, 0);
        for (var i = 0; i < 120; i++)
            crowd.Tree.Tick(Frame);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 60; i++)
                crowd.Tree.Tick(Frame);
        }));
    }
}
