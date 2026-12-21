using MainframeEngine.Tests.Animation.Procedural;


namespace MainframeEngine.Tests.Animation.Matching;

/// <summary>G1g.4 phase b: the search finds the nearest frame, keeps to a tag and a skip range, and allocates nothing.</summary>
public class MotionSearchTests
{
    // Frames of random features (seeded), as one clip; poses and contacts empty.
    internal static MotionDatabase Synthetic(int frames, int seed = 7)
    {
        var random = new Random(seed);
        var features = new float[frames * MotionFeatures.Count];
        for (var i = 0; i < features.Length; i++)
            features[i] = (float)(random.NextDouble() * 2 - 1) + (float)(random.NextDouble() * 2 - 1);
        var mean = new float[MotionFeatures.Count];
        var scale = Enumerable.Repeat(1f, MotionFeatures.Count).ToArray();
        var database = new MotionDatabase();
        database.SetData(60f, [new MotionClip("random", "random", 0, frames, false)], new float[frames * MotionDatabase.PoseStride], features,
            new byte[frames], mean, scale, MotionFeatureWeights.Default);
        return database;
    }

    private static (MotionDatabase Database, GaitScene[] Scenes) Recorded()
    {
        var (walkScene, walk) = MotionDatabaseTests.Record("walk");
        var (turnScene, turn) = MotionDatabaseTests.Record("turn", turn: true);
        var builder = new MotionDatabaseBuilder(walkScene.Rig, "Skeleton");
        builder.Add(walk, "walk");
        builder.Add(walk, "walk", mirror: true);
        builder.Add(turn, "turn");
        builder.Add(turn, "turn", mirror: true);
        return (builder.Build(), [walkScene, turnScene]);
    }

    [Fact]
    public void FindsItsOwnFrame()
    {
        var (database, scenes) = Recorded();
        try
        {
            for (var f = 0; f < database.FrameCount; f += 13)
            {
                var found = database.Search(database.FeaturesOf(f), out var cost);
                // Its own frame, or one exactly like it.
                Assert.True(found == f || cost == 0f, $"frame {f} found {found} at {cost}");
                Assert.True(database.FeaturesOf(found).SequenceEqual(database.FeaturesOf(f)));
            }

            // A query made from raw features normalises the same way.
            var raw = new float[MotionFeatures.Count];
            var query = new float[MotionFeatures.Count];
            for (var i = 0; i < raw.Length; i++)
                raw[i] = database.FeaturesOf(100)[i] * database.FeatureScale[i] + database.FeatureMean[i];
            database.Normalise(raw, query);
            Assert.Equal(100, database.Search(query, out _));
        }
        finally
        {
            foreach (var scene in scenes)
                scene.Dispose();
        }
    }

    [Fact]
    public void ATagLimitsTheSearchAndASkipRangeLeavesFramesOut()
    {
        var (database, scenes) = Recorded();
        try
        {
            var turn = database.Clips[2];
            var frame = turn.Start + 20;
            var query = database.FeaturesOf(frame).ToArray();
            Assert.Equal(frame, database.Search(query, out _, "TURN"));
            var walking = database.Search(query, out var walkCost, "walk");
            Assert.Equal("walk", database.Clips[database.ClipAt(walking)].Tag);
            Assert.True(walkCost > 0f);
            Assert.Equal(-1, database.Search(query, out var none, "swim"));
            Assert.Equal(float.MaxValue, none);

            // Nothing beats a cost of zero; a little more admits the frame itself.
            Assert.Equal(-1, database.Search(query, out _, maxCost: 0f));
            Assert.Equal(frame, database.Search(query, out _, maxCost: 1e-3f));

            // A skip range past a clip's end (or the database's) leaves the rest of it searched.
            var last = database.FrameCount - 1;
            Assert.Equal(last, database.Search(database.FeaturesOf(last).ToArray(), out _, skipFrom: last + 5, skipTo: last + 40));
            Assert.True(database.Search(query, out _, skipFrom: last - 5, skipTo: last + 40) >= 0);

            var skipped = database.Search(query, out var skipCost, skipFrom: frame - 10, skipTo: frame + 10);
            Assert.True(skipped < frame - 10 || skipped >= frame + 10, $"found {skipped} inside the skipped frames");
            Assert.True(skipCost > 0f);
        }
        finally
        {
            foreach (var scene in scenes)
                scene.Dispose();
        }
    }

    [Fact]
    public void SimdAndScalarAgree()
    {
        var database = Synthetic(5000);
        var random = new Random(3);
        var query = new float[MotionFeatures.Count];
        for (var t = 0; t < 50; t++)
        {
            for (var i = 0; i < query.Length; i++)
                query[i] = (float)(random.NextDouble() * 3 - 1.5);
            float simdCost = float.MaxValue, scalarCost = float.MaxValue;
            var simd = MotionSearch.Best(database.Features, query, 0, database.FrameCount, ref simdCost);
            var scalar = MotionSearch.Best(database.Features, query, 0, database.FrameCount, ref scalarCost, simd: false);
            Assert.Equal(scalar, simd);
            Assert.Equal(scalarCost, simdCost, 3);
            Assert.Equal(MotionSearch.Cost(database.FeaturesOf(simd), query), simdCost, 3);

            // The brute force is right: no frame is nearer.
            for (var f = 0; f < database.FrameCount; f += 97)
                Assert.True(MotionSearch.Cost(database.FeaturesOf(f), query) >= simdCost - 1e-4f);
        }

        // The block bounds skip only what cannot win: the same frames as the brute force, on drifting and random data.
        var bounds = new MotionSearchBounds(database.Features);
        for (var t = 0; t < 50; t++)
        {
            for (var i = 0; i < query.Length; i++)
                query[i] = (float)(random.NextDouble() * 3 - 1.5);
            var first = random.Next(0, 300);
            var count = random.Next(0, database.FrameCount - first);
            float plainCost = float.MaxValue, boundedCost = float.MaxValue;
            Assert.Equal(MotionSearch.Best(database.Features, query, first, count, ref plainCost),
                MotionSearch.Best(database.Features, bounds, query, first, count, ref boundedCost));
            Assert.Equal(plainCost, boundedCost);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            var best = float.MaxValue;
            MotionSearch.Best(database.Features, query, 4990, 20, ref best);
        });
    }

    [Fact]
    public void SearchingAllocatesNothing()
    {
        var database = Synthetic(2000);
        var query = database.FeaturesOf(500).ToArray();
        database.Search(query, out _, "random", 490, 510);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
            database.Search(query, out _, "random", 490, 510);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
