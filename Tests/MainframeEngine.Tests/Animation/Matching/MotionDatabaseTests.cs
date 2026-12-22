using System.Numerics;
using MainframeEngine.Tests.Animation.Procedural;

namespace MainframeEngine.Tests.Animation.Matching;

/// <summary>
/// G1g.4 phase a: a <see cref="MotionDatabase"/> built from walks recorded off the procedural walker (outcomes: where
/// the trajectory goes, which foot is where, what survives the file), not solver numbers.
/// </summary>
public class MotionDatabaseTests
{
    // Walks for a second to get going, then records: straight ahead (+Z), or turning to the left after half a second.
    internal static (GaitScene Scene, global::MainframeEngine.Animation Clip) Record(string name, bool turn = false, float seconds = 3f, Action<GaitStyle>? style = null)
    {
        var gait = GaitStyle.Create(Gait.Walk);
        gait.TurnRate = 90f;
        style?.Invoke(gait);
        var scene = new GaitScene(setup: legs => legs.Styles = [gait]);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1.5f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        var t = 0f;
        recorder.Capture(0f);
        scene.Run(seconds, () =>
        {
            t += GaitScene.Dt;
            if (turn && MathF.Abs(t - 0.5f) < GaitScene.Dt / 2f)
                scene.Legs.SetDirection(Vector3.UnitX); // the character's left
            recorder.Capture(t);
        });
        scene.Legs.Enabled = false;
        return (scene, recorder.ToAnimation(name));
    }

    private static float[] Raw(MotionDatabase database, int frame)
    {
        var raw = new float[MotionFeatures.Count];
        var features = database.FeaturesOf(frame);
        for (var i = 0; i < raw.Length; i++)
            raw[i] = features[i] * database.FeatureScale[i] + database.FeatureMean[i];
        return raw;
    }

    [Fact]
    public void AStraightWalksTrajectoryRunsStraightAhead()
    {
        var (scene, clip) = Record("walk");
        using var _ = scene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        builder.Add(clip);
        var database = builder.Build();

        Assert.Equal(builder.FrameCount, database.FrameCount);
        for (var f = 10; f < database.FrameCount - 60; f += 7)
        {
            var raw = Raw(database, f);
            // Ahead and further ahead at each sample, never more than a few centimetres to the side.
            Assert.True(raw[1] > 0.2f && raw[3] > raw[1] && raw[5] > raw[3], $"frame {f}: {raw[1]:0.00} {raw[3]:0.00} {raw[5]:0.00}");
            for (var k = 0; k < 3; k++)
            {
                Assert.True(MathF.Abs(raw[k * 2]) < 0.1f * raw[k * 2 + 1], $"frame {f}: sample {k} is {raw[k * 2]:0.00} m to the side");
                Assert.True(raw[6 + k * 2 + 1] > 0.95f, $"frame {f}: facing {raw[6 + k * 2]:0.00}, {raw[6 + k * 2 + 1]:0.00}");
            }

            // The hips move forwards; the feet are either side of the root.
            Assert.True(raw[26] > 0.5f, $"frame {f}: hips at {raw[26]:0.00} m/s");
            Assert.True(raw[12] > raw[15], $"frame {f}: the left foot is not left of the right one");
        }
    }

    [Fact]
    public void ATurnToTheLeftLooksLeftAhead()
    {
        var (scene, clip) = Record("turn", turn: true);
        using var _ = scene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        builder.Add(clip);
        var database = builder.Build();
        // Just before the turn starts, the trajectory a second ahead bends left and faces left.
        var raw = Raw(database, 25);
        Assert.True(raw[4] > 0.15f, $"a second ahead it is {raw[4]:0.00} m to the left");
        Assert.True(raw[10] > 0.5f, $"a second ahead it faces {raw[10]:0.00}, {raw[11]:0.00}");
    }

    [Fact]
    public void FeaturesAreNormalisedPerGroup()
    {
        var (scene, walk) = Record("walk");
        using var _ = scene;
        var (turnScene, turn) = Record("turn", turn: true);
        using var __ = turnScene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        builder.Add(walk);
        builder.Add(turn);
        var database = builder.Build();

        var features = database.Features;
        var frames = database.FrameCount;
        var weights = new[] { 1f, 1.5f, 0.75f, 1f, 1f };
        for (var g = 0; g < MotionFeatures.Groups.Count; g++)
        {
            var (start, length) = MotionFeatures.Groups[g];
            var spread = 0.0;
            for (var i = start; i < start + length; i++)
            {
                double sum = 0, squares = 0;
                for (var f = 0; f < frames; f++)
                {
                    var v = features[f * MotionFeatures.Count + i];
                    sum += v;
                    squares += v * v;
                }

                Assert.True(Math.Abs(sum / frames) < 1e-3, $"feature {i}: mean {sum / frames}");
                spread += Math.Sqrt(Math.Max(squares / frames - (sum / frames) * (sum / frames), 0));
            }

            Assert.Equal(weights[g], spread / length, 3);
        }
    }

    [Fact]
    public void AMirroredWalkSwapsItsFeet()
    {
        var (scene, clip) = Record("walk");
        using var _ = scene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        var plain = builder.Add(clip);
        var mirrored = builder.Add(clip, mirror: true);
        var database = builder.Build();

        Assert.True(mirrored.Mirrored);
        Assert.Equal(plain.Count, mirrored.Count);
        for (var f = 0; f < plain.Count; f += 5)
        {
            var a = Raw(database, plain.Start + f);
            var b = Raw(database, mirrored.Start + f);
            // The mirrored left foot is where the right one was, across the root.
            Assert.True(Vector3.Distance(new Vector3(-a[15], a[16], a[17]), new Vector3(b[12], b[13], b[14])) < 0.03f,
                $"frame {f}: right ({a[15]:0.00}, {a[16]:0.00}, {a[17]:0.00}), mirrored left ({b[12]:0.00}, {b[13]:0.00}, {b[14]:0.00})");
            Assert.Equal(database.IsPlanted(plain.Start + f, Foot.Right), database.IsPlanted(mirrored.Start + f, Foot.Left));
        }
    }

    [Fact]
    public void AWalkPlantsEachFootPartOfTheTime()
    {
        var (scene, clip) = Record("walk");
        using var _ = scene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        builder.Add(clip);
        var database = builder.Build();
        int left = 0, right = 0, neither = 0;
        for (var f = 0; f < database.FrameCount; f++)
        {
            var l = database.IsPlanted(f, Foot.Left);
            var r = database.IsPlanted(f, Foot.Right);
            left += l ? 1 : 0;
            right += r ? 1 : 0;
            neither += l || r ? 0 : 1;
        }

        Assert.InRange(left / (float)database.FrameCount, 0.3f, 0.85f);
        Assert.InRange(right / (float)database.FrameCount, 0.3f, 0.85f);
        Assert.True(neither < database.FrameCount / 10, $"{neither} of {database.FrameCount} frames have no foot down: a walk is never in the air");
    }

    [Fact]
    public void ItsFileKeepsTheFramesAndTheirPoses()
    {
        var (scene, clip) = Record("walk", seconds: 1.5f);
        using var _ = scene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        builder.Add(clip, tag: "walk");
        builder.Add(clip, tag: "walk", mirror: true);
        var database = builder.Build("Test credit");

        var copy = new MotionDatabase();
        copy.FromBytes(database.ToBytes());
        Assert.Equal(database.FrameCount, copy.FrameCount);
        Assert.Equal(database.Clips, copy.Clips);
        Assert.Equal(database.Weights, copy.Weights);
        Assert.True(copy.HasTag("WALK") && !copy.HasTag("run"));
        Assert.Equal(1, copy.ClipAt(database.Clips[1].Start));
        Assert.Equal(0, copy.ClipAt(database.Clips[1].Start - 1));
        for (var i = 0; i < database.Features.Length; i++)
            Assert.True(MathF.Abs(database.Features[i] - copy.Features[i]) <= 0.01f * MathF.Max(1f, MathF.Abs(database.Features[i])), $"feature float {i}");

        // A frame's pose comes back (half floats: within a tenth of a degree, a millimetre), and poses the rig as it was.
        var expected = new HumanoidPose();
        var actual = new HumanoidPose();
        for (var f = 0; f < database.FrameCount; f += 11)
        {
            database.GetPose(f, expected);
            copy.GetPose(f, actual);
            Assert.True(expected.Hips.ApproximatelyEquals(actual.Hips, 0.002f, 0.1f), $"frame {f}: hips");
            for (var b = MotionDatabase.FirstBone; b < MotionDatabase.FirstBone + MotionDatabase.BoneCount; b++)
                Assert.True(expected[(HumanoidBone)b].ApproximatelyEquals(actual[(HumanoidBone)b], 0.1f), $"frame {f}: {(HumanoidBone)b}");
            for (var c = 0; c < 2; c++)
                Assert.Equal(database.IsPlanted(f, (Foot)c), copy.IsPlanted(f, (Foot)c));
        }

        Assert.Throws<InvalidDataException>(() => new MotionDatabase().FromBytes([1, 2, 3]));
        var bytes = database.ToBytes();
        Assert.Throws<InvalidDataException>(() => new MotionDatabase().FromBytes(bytes[..^5]));
    }

    // Issue #488: the cached resource is shared, and its frames are read on first use. Threads that use it for the first
    // time together (two scene trees, as a game's parallel tests have) all search the loaded frames.
    [Fact]
    public void ThreadsThatUseItFirstTogetherAllSeeTheFrames()
    {
        var (scene, clip) = Record("walk", seconds: 1.5f);
        using var _ = scene;
        var builder = new MotionDatabaseBuilder(scene.Rig, "Skeleton");
        builder.Add(clip, tag: "walk");
        var built = builder.Build();
        var query = built.FeaturesOf(built.FrameCount / 2).ToArray();
        var expected = built.Search(query, out var _);

        var folder = Directory.CreateTempSubdirectory("mf-motiondb-").FullName;
        try
        {
            built.WriteDataFile(Path.Combine(folder, "walk.mfmotiondb"));
            const int Threads = 8;
            for (var round = 0; round < 25; round++)
            {
                var database = new MotionDatabase { DataFile = "walk.mfmotiondb", ResourcePath = Path.Combine(folder, "walk.mfres") };
                using var barrier = new Barrier(Threads);
                var found = new int[Threads];
                var errors = new Exception?[Threads];
                var threads = new Thread[Threads];
                for (var t = 0; t < Threads; t++)
                {
                    var index = t;
                    threads[t] = new Thread(() =>
                    {
                        barrier.SignalAndWait();
                        try
                        {
                            found[index] = database.Search(query, out var _);
                        }
                        catch (Exception e)
                        {
                            errors[index] = e;
                        }
                    });
                    threads[t].Start();
                }

                foreach (var thread in threads)
                    thread.Join();
                Assert.All(errors, Assert.Null);
                Assert.All(found, frame => Assert.Equal(expected, frame));
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void MirroringTwiceIsThePose()
    {
        using var scene = new GaitScene();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1.3f);
        var pose = scene.Rig.ReadPose();
        var once = new HumanoidPose();
        var twice = new HumanoidPose();
        MotionDatabaseBuilder.Mirror(pose, once);
        MotionDatabaseBuilder.Mirror(once, twice);
        Assert.True(pose.Hips.ApproximatelyEquals(twice.Hips, 1e-4f, 0.01f));
        foreach (var bone in HumanoidBones.All)
            Assert.True(pose[bone].ApproximatelyEquals(twice[bone], 0.01f), $"{bone}: {pose[bone]} vs {twice[bone]}");
        // Mirrored, the left knee bends as the right one did.
        Assert.Equal(pose[HumanoidBone.RightLowerLeg].Flex, once[HumanoidBone.LeftLowerLeg].Flex, 0.5f);
    }
}
