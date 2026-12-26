using System.Diagnostics;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Trees;

/// <summary>The stand of trees that a <see cref="Forest"/> shows: chunks, levels, collision and saving (ADR 0158).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class TreeStandTests(ITestOutputHelper output) : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    // Two species: aspens with two seeds, low-poly bushes with one (fast to generate).
    private static TreeSpecies[] Species() =>
    [
        new TreeSpecies { Preset = "Aspen Small", Seeds = [1, 2] },
        new TreeSpecies { Preset = "Bush 2", Style = TreeStyle.LowPoly },
    ];

    private static TreePlacement[] Grid(int perSide, float spacing, Vector3 origin)
    {
        var placements = new List<TreePlacement>();
        for (var z = 0; z < perSide; z++)
            for (var x = 0; x < perSide; x++)
                placements.Add(new TreePlacement(origin + new Vector3(x * spacing, 0, z * spacing), x * 0.7f, 0.8f + 0.1f * (z % 3), (x + z) % 2));
        return [.. placements];
    }

    private World World => _h.Tree.World;

    private Entity AddForest(TreePlacement[] trees)
    {
        var forest = World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(new TreePlacements(Species(), trees))) { ChunkSize = 16f });
        _h.Run(1);
        return forest;
    }

    private TreeStand StandOf(Entity forest) => World.Forests.Of(forest).Stand;

    private static Material? MaterialOf(TreeBatch batch, int surface) => new SurfaceMaterials(batch.Bark, batch.Leaves).Of(batch.Trees.Mesh!, surface);

    [Fact]
    public void ChunksFloorNegativeCoordinates()
    {
        Assert.Equal(new Vector2I(0, 0), TreePlacements.ChunkOf(new Vector3(0.1f, 5, 15.9f), 16f));
        Assert.Equal(new Vector2I(-1, -1), TreePlacements.ChunkOf(new Vector3(-0.1f, 0, -16f), 16f));
        Assert.Equal(new Vector2I(-2, 1), TreePlacements.ChunkOf(new Vector3(-16.01f, 0, 16f), 16f));
    }

    [Fact]
    public void VariantsAreAStableHashOfThePosition()
    {
        var counts = new int[3];
        for (var i = 0; i < 300; i++)
        {
            var p = new Vector3(i * 1.37f - 200f, 0, i * 0.91f);
            var v = TreePlacements.VariantOf(p, 3);
            Assert.Equal(v, TreePlacements.VariantOf(p, 3));
            counts[v]++;
        }

        Assert.All(counts, c => Assert.InRange(c, 60, 140));
        Assert.Equal(0, TreePlacements.VariantOf(Vector3.One, 1));
    }

    [Fact]
    public void PlacementsAreBucketedPerChunkVariantAndLevel()
    {
        // 6 × 6 trees 5 m apart from (−14, −14): x and z span −14 … 11, so chunks −1 and 0 on both axes.
        var placements = Grid(6, 5f, new Vector3(-14, 0, -14));
        var forest = AddForest(placements);
        var species = World.Read<Forest>(forest).Trees.Value!.Species;
        var settings = World.Read<Forest>(forest);
        var (stand, shown, _) = World.Forests.Of(forest);
        Assert.Equal(4, stand.ChunkCount);
        var batches = stand.Batches;
        Assert.Equal(batches.Select(it => it.Trees), shown.Select(it => World.Read<MultiMeshInstance>(it).Instances.Value));

        // Expected buckets from the placements themselves.
        var expected = placements
            .GroupBy(p => (TreePlacements.ChunkOf(p.Position, 16f), p.Species,
                TreePlacements.VariantOf(p.Position, species[p.Species].VariantCount)))
            .ToDictionary(g => g.Key, g => g.ToArray());
        Assert.Equal(expected.Count * 3, batches.Count);

        foreach (var group in batches.GroupBy(b => (b.Chunk, b.Species, b.Variant)))
        {
            var levels = group.OrderBy(b => b.Lod).ToArray();
            Assert.Equal([0, 1, 2], levels.Select(b => b.Lod));
            var trees = expected[group.Key];
            var bounds = levels[0].Bounds;
            foreach (var batch in levels)
            {
                Assert.Equal(trees.Length, batch.Trees.InstanceCount);
                Assert.Equal(bounds, batch.Bounds);
                Assert.Equal(3, batch.LodCount);
                var (begin, end) = TreeMesh.LodRange(batch.Lod, 3, settings.Lod1Distance, settings.Lod2Distance, settings.MaxDistance);
                Assert.Equal(begin, batch.Begin);
                Assert.Equal(end, batch.End);
                Assert.Same(species[batch.Species].GetVariant(batch.Variant)!.Lods[batch.Lod], batch.Trees.Mesh);
            }

            // Every tree of the bucket stands in its chunk at its position, yaw and scale.
            for (var i = 0; i < trees.Length; i++)
            {
                var transform = levels[0].Trees.GetInstanceTransform(i);
                Assert.Equal(trees[i].Position, transform.Origin);
                Assert.Equal(group.Key.Chunk, TreePlacements.ChunkOf(transform.Origin, 16f));
                Assert.Equal(trees[i].Scale, transform.Basis.GetScale().Y, 1e-4f);
            }
        }

        Assert.Equal(placements.Length, batches.Where(b => b.Lod == 0).Sum(b => b.Trees.InstanceCount));
    }

    [Fact]
    public void ColourVariationGoesOnMaterialCopiesOfTheForest()
    {
        var forest = AddForest(Grid(4, 3f, Vector3.Zero));
        var shared = Assert.IsType<FoliageMaterial3D>(MaterialOf(StandOf(forest).Batches.First(b => b.Species == 0), 1));
        Assert.Equal(0f, shared.InstanceValueJitter);

        // ADR 0175: with variation on, the batches draw copies carrying it; the species' materials stay untouched.
        (World.Get<Forest>(forest).ValueJitter, World.Get<Forest>(forest).HueJitter) = (0.15f, 0.1f);
        _h.Run(1); // builds again, with copies
        var copy = Assert.IsType<FoliageMaterial3D>(MaterialOf(StandOf(forest).Batches.First(b => b.Species == 0), 1));
        Assert.NotSame(shared, copy);
        Assert.Equal((0.15f, 0.1f), (copy.InstanceValueJitter, copy.InstanceHueJitter));
        Assert.Equal(0f, shared.InstanceValueJitter);
        Assert.False(copy.InstanceVisibility); // per-chunk levels: only the colour differs

        // A later change reaches the copies in place.
        World.Get<Forest>(forest).HueJitter = 0.05f;
        _h.Run(1);
        Assert.Equal(0.05f, copy.InstanceHueJitter);
    }

    [Fact]
    public void SpeciesUseTheirStylesMaterialsAndSharedVariants()
    {
        var forest = AddForest(Grid(4, 3f, Vector3.Zero));
        var species = World.Read<Forest>(forest).Trees.Value!.Species;
        var batches = StandOf(forest).Batches;
        Assert.IsType<FoliageMaterial3D>(MaterialOf(batches.First(b => b.Species == 0), 1));
        Assert.IsType<StandardMaterial3D>(MaterialOf(batches.First(b => b.Species == 1), 0));
        Assert.Equal(TreeStyle.LowPoly, species[1].GetVariant(0)!.Style);

        // Variants are generated once per species and seed.
        Assert.Same(species[0].GetVariant(1), species[0].GetVariant(1));
        Assert.NotSame(species[0].GetVariant(0), species[0].GetVariant(1));
        Assert.Equal(2, species[0].GetVariant(1)!.Seed);
    }

    [Fact]
    public void FarLevelsCanSkipShadowsAndDistancesUpdateInPlace()
    {
        var forest = AddForest(Grid(4, 3f, Vector3.Zero));
        var (stand, shown, _) = World.Forests.Of(forest);

        // Changes the forest, and hands back every batch with what its entity says.
        List<(TreeBatch Batch, bool Casts, ShadowCasterLod Lod)> With(Func<Forest, Forest> change)
        {
            World.Get<Forest>(forest) = change(World.Read<Forest>(forest));
            _h.Run(1);
            Assert.Equal(shown, World.Forests.Of(forest).Batches); // in place
            return [.. stand.Batches.Zip(shown, (batch, it) => (batch, World.Read<MultiMeshInstance>(it).CastsShadows, World.Read<MultiMeshInstance>(it).ShadowCasterLod))];
        }

        Assert.All(With(it => it), b => Assert.Equal(b.Batch.Lod <= 1, b.Casts)); // far chunks do not cast by default
        Assert.All(With(it => it with { ShadowMaxLod = 2 }), b => Assert.True(b.Casts));
        Assert.All(With(it => it with { ShadowMaxLod = 0 }), b => Assert.Equal(b.Batch.Lod == 0, b.Casts));
        Assert.All(With(it => it with { CastsShadows = false }), b => Assert.False(b.Casts));

        // ADR 0167: the coarse level casts into the sun's coarse passes from any distance, the finer ones only into the
        // fine passes (up to ShadowMaxLod), the coarser ones not at all.
        var all = With(it => it with { CastsShadows = true, ShadowMaxLod = 1, ShadowCoarseLod = 1 });
        Assert.All(all, b => Assert.Equal(b.Batch.Lod <= 1, b.Casts));
        Assert.All(all.Where(b => b.Batch.Lod == 0), b => Assert.Equal(ShadowCasterLod.Fine, b.Lod));
        Assert.All(all.Where(b => b.Batch.Lod == 1), b => Assert.Equal(ShadowCasterLod.Coarse, b.Lod));

        // ADR 0179: per chunk, the coarse level casts into the fine passes from where level 0 stops (Lod1Distance, by the
        // chunk's centre), not only where it is drawn, so no chunk is without a casting level.
        Assert.Equal(30f, stand.Settings.ShadowHandOff(3, impostor: false));
        foreach (var (batch, _, _) in all.Where(b => b.Batch.Lod == 1))
        {
            Assert.True(batch.HasShadowRange);
            var centre = batch.Bounds.Center;
            var far = centre + new Vector3(0f, 0f, 85f); // past level 1's visibility range
            Assert.Equal(batch.LodCount > 2, !batch.IsDrawn(far, Matrix4x4.Identity, batch.Bounds)); // a 2-level bush draws level 1 on
            Assert.True(batch.Casts(far, Matrix4x4.Identity, batch.Bounds));
            Assert.False(batch.Casts(centre + new Vector3(0f, 0f, 29f), Matrix4x4.Identity, batch.Bounds));
        }

        Assert.All(all.Where(b => b.Batch.Lod != 1), b => Assert.False(b.Batch.HasShadowRange));
        all = With(it => it with { ShadowCoarseLod = -1 });
        Assert.All(all, b => Assert.Equal((ShadowCasterLod.All, b.Batch.Lod <= 1, false), (b.Lod, b.Casts, b.Batch.HasShadowRange)));

        all = With(it => it with { Lod1Distance = 12f, MaxDistance = 400f });
        Assert.All(all.Where(b => b.Batch.Lod == 1), b => Assert.Equal(12f, b.Batch.Begin));
        Assert.All(all.Where(b => b.Batch.Lod == 2), b => Assert.Equal(400f, b.Batch.End));
    }

    // The renderer asks a batch only within its reach: nothing may be drawn, or cast, or be cubes, outside.
    [Theory]
    [InlineData(TreeLodSelection.PerInstance)]
    [InlineData(TreeLodSelection.PerChunk)]
    public void NothingIsSeenOutOfItsReach(TreeLodSelection selection)
    {
        var forest = AddForest(Grid(4, 5f, new Vector3(-9f, 2f, -9f)));
        ref var trees = ref World.Get<Forest>(forest);
        trees = trees with
        {
            Lod1Distance = 12f,
            Lod2Distance = 20f,
            VoxelDistance = 15f,
            ImpostorDistance = 30f,
            MaxDistance = 60f,
            LodFadeMargin = 2f,
            LodSelection = selection,
            ShadowLod1Distance = 8f,
            ShadowMaxLod = 1,
            ShadowCoarseLod = 3,
            ImpostorResolution = 16,
            ImpostorFrames = 2,
        };
        _h.Run(1);
        var stand = StandOf(forest);
        Assert.NotEmpty(stand.Voxels);
        Assert.Equal(stand.Voxels.Count, stand.VoxelChunks.Sum(chunk => chunk.Count));
        var model = Matrix4x4.CreateScale(1.3f) * Matrix4x4.CreateRotationY(0.4f) * Matrix4x4.CreateTranslation(3f, 1f, -2f);
        var random = new Random(5);
        var (seen, unseen) = (0, 0);
        for (var i = 0; i < 400; i++)
        {
            var camera = new Vector3(random.NextSingle() * 160f - 80f, random.NextSingle() * 40f, random.NextSingle() * 160f - 80f);
            foreach (var batch in stand.Batches)
            {
                var bounds = batch.Trees.GetAabb().Transform(model);
                var reach = batch.Reach;
                var box = reach.Bounds.Transform(model);
                var nearest = Vector3.Distance(camera, Vector3.Clamp(camera, box.Min, box.Max));
                var farthest = Vector3.Max(camera - box.Min, box.Max - camera).Length();
                if (nearest < reach.End && farthest >= reach.Begin)
                {
                    seen++;
                    continue;
                }

                unseen++;
                Assert.False(batch.IsDrawn(camera, model, bounds));
                Assert.False(batch.CastsShadows && batch.HasShadowRange && batch.Casts(camera, model, bounds));
            }
        }

        Assert.True(seen > 100 && unseen > 100, $"{seen} in reach, {unseen} out of it");
    }

    // Each tree on its own: those left out are out of the range or the view, and those that follow each other are one run.
    [Fact]
    public void OnlyTheTreesInRangeAndInViewAreDrawn()
    {
        TreeSpecies[] species = [new() { Preset = "Aspen Small", Seeds = [1] }];
        var trees = Enumerable.Range(0, 60).Select(static i => new TreePlacement(new Vector3(i % 10 * 6f + 1f, i % 3, i / 10 * 9f + 1f), i, 0.8f + 0.01f * i, 0)).ToArray();
        var stand = Stand(PerTree with { VoxelDistance = 25f, ShadowLod1Distance = 8f, ShadowMaxLod = 1, ShadowCoarseLod = 3, LodFadeMargin = 2f }, species, trees);
        var model = Matrix4x4.CreateTranslation(-256f, 3f, 512f);
        var random = new Random(3);
        var runs = new List<MultiMeshRun>();
        var (left, taken, cast) = (0, 0, 0);
        for (var view = 0; view < 60; view++)
        {
            var camera = new Vector3(random.NextSingle() * 60f, 2f + random.NextSingle() * 10f, random.NextSingle() * 60f) + model.Translation;
            var turn = random.NextSingle() * MathF.Tau;
            var frustum = new Frustum(Matrix4x4.CreateLookAt(camera, camera + new Vector3(MathF.Sin(turn), 0f, MathF.Cos(turn)), Vector3.UnitY) * DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.6f, 0.1f, 500f)));
            foreach (var batch in stand.Batches.Where(static it => !it.IsImpostor))
            {
                runs.Clear();
                Assert.True(batch.Split(camera, frustum, model, batch.CastsShadows, runs));
                Assert.Equal(runs.OrderBy(static it => it.First), runs);
                for (var i = 0; i < batch.Trees.InstanceCount; i++)
                {
                    var place = batch.Trees.Transforms[i];
                    var distance = TreeStand.Distance(camera, Vector3.Transform(place.Origin, model), Vector3.UnitY * batch.Heights![i]);
                    var bounds = batch.Trees.Mesh!.Bounds.Transform(place.ToMatrix4x4() * model);
                    var run = runs.SingleOrDefault(it => i >= it.First && i < it.First + it.Count);
                    if (distance >= batch.Begin - 2f && distance < batch.End + 2f && frustum.Intersects(bounds))
                        Assert.True(run.IsDrawn);
                    if (batch.CastsShadows && distance >= batch.ShadowBegin && distance < batch.ShadowEnd)
                        Assert.True(run.Casts);
                    if (run.IsDrawn || run.Casts)
                        Assert.Equal(run.Bounds, run.Bounds.Merge(bounds));
                    if (distance > MathF.Max(batch.End, batch.ShadowEnd) + 2.1f)
                        Assert.Equal(0, run.Count);
                    (left, taken, cast) = (left + (run.Count == 0 ? 1 : 0), taken + (run.IsDrawn ? 1 : 0), cast + (run.Casts ? 1 : 0));
                }
            }
        }

        Assert.True(left > 1000 && taken > 200 && cast > 200, $"{left} left out, {taken} drawn, {cast} cast");
    }

    private static TreeStand Stand(TreeStandSettings settings, TreeSpecies[] species, TreePlacement[] trees)
    {
        var stand = new TreeStand();
        stand.Build(species, new TreePlacements(species, trees).Data, settings);
        return stand;
    }

    private static TreeStandSettings PerTree => new Forest
    {
        ChunkSize = 64f,
        Lod1Distance = 12f,
        Lod2Distance = 20f,
        ImpostorDistance = 30f,
        MaxDistance = 400f,
        LodSelection = TreeLodSelection.PerInstance,
        ImpostorResolution = 16,
        ImpostorFrames = 2,
        CastsShadows = true,
    }.Settings;

    [Fact]
    public void ForestsWithTheSameSettingsShareTheirMaterials()
    {
        var settings = PerTree with { InstanceHueJitter = 0.031f }; // no other test's: a stand of theirs that is only forgotten shares the materials too
        var species = Species();
        var (a, b) = (Stand(settings, species, Grid(4, 5f, default)), Stand(settings, species, Grid(4, 5f, default)));
        var other = Stand(settings with { MaxDistance = 401f }, species, Grid(4, 5f, default));
        Assert.All(a.Batches.Zip(b.Batches), both => Assert.True(both.First.Bark == both.Second.Bark && both.First.Leaves == both.Second.Leaves));
        var impostor = a.Batches.FindIndex(it => it.IsImpostor);
        Assert.NotSame(a.Batches[impostor].Bark, other.Batches[impostor].Bark);

        // New numbers for one of them must not change the other: it is built again.
        Assert.False(a.Apply(settings with { MaxDistance = 300f }));
        Assert.Equal(400f, Assert.IsType<ImpostorMaterial3D>(b.Batches[impostor].Bark).InstanceVisibilityEnd);
        a.Release();
        Assert.True(b.Apply(settings with { MaxDistance = 300f }));
        Assert.Equal(300f, Assert.IsType<ImpostorMaterial3D>(b.Batches[impostor].Bark).InstanceVisibilityEnd);
        var third = Stand(settings with { MaxDistance = 300f }, species, Grid(4, 5f, default));
        Assert.Same(b.Batches[impostor].Bark, third.Batches[impostor].Bark);
    }

    [Fact]
    public void LevelsThatNeverShowHaveNoBatches()
    {
        var far = PerTree with { ImpostorDistance = 1f, VoxelDistance = 10f, CastShadows = false, LodSelection = TreeLodSelection.PerChunk };
        var stand = Stand(far with { Lod1Distance = 0f, Lod2Distance = 0f }, Species(), Grid(4, 5f, default));
        Assert.All(stand.Batches, batch => Assert.True(batch.Begin < float.MaxValue));
        Assert.DoesNotContain(stand.Batches, batch => batch.Lod == 1);
        Assert.Empty(stand.Voxels);
        Assert.False(stand.Apply(far with { ImpostorDistance = 60f }));
    }

    [Fact]
    public void ImpostorsOfSingleTreesAreInLargerChunks()
    {
        var trees = Grid(20, 25f, new Vector3(-250f, 0f, -250f));
        var stand = Stand(PerTree, Species(), trees);
        var impostors = stand.Batches.Where(it => it.IsImpostor && it.Species == 0).ToArray(); // the others are LowPoly: they switch with their chunk
        Assert.Equal(4, impostors.Select(it => it.Chunk).Distinct().Count()); // of 256 m, where the meshes have 64
        Assert.True(stand.Batches.Where(it => !it.IsImpostor).Select(it => it.Chunk).Distinct().Count() >= 64);
        Assert.Equal(trees.Count(it => it.Species == 0), impostors.Sum(it => it.Trees.InstanceCount));
        Assert.All(impostors, it => Assert.Equal(it.Trees.Transforms.Select(place => place.Origin), it.Origins!));
        stand.Take(trees[7]);
        Assert.All(stand.Batches.GroupBy(it => it.Lod), level => Assert.Equal(trees.Length - 1, level.Sum(it => it.Trees.InstanceCount)));
    }

    [Fact]
    public void EveryTreeGetsATrunkCapsuleInItsChunk()
    {
        var placements = Grid(6, 5f, new Vector3(-14, 0, -14));
        var forest = AddForest(placements);
        var (stand, _, trunks) = World.Forests.Of(forest);
        Assert.Equal(4, trunks.Length);
        Assert.Equal(placements.Length, stand.Trunks.Sum(it => it.Shapes.Length));

        // A ray at chest height along a row of trees hits the first trunk.
        var first = placements[0];
        var ray = (From: first.Position + new Vector3(-6, 1, 0), To: first.Position + new Vector3(2, 1, 0));
        Assert.True(_h.Query.RayCast(ray.From, ray.To, out var hit));
        var species = World.Read<Forest>(forest).Trees.Value!.Species[first.Species];
        var radius = species.GetVariant(TreePlacements.VariantOf(first.Position, species.VariantCount))!.TrunkRadius;
        Assert.Equal(first.Position.X - radius * first.Scale, hit.Position.X, 0.05f);

        World.Get<Forest>(forest).Collision = false;
        _h.Run(1);
        Assert.Empty(World.Forests.Of(forest).Trunks);
        Assert.False(_h.Query.RayCast(ray.From, ray.To, out _));
    }

    [Fact]
    public void ATreeIsTakenOutWithoutBuildingTheForestAgain()
    {
        var placements = Grid(6, 5f, new Vector3(-14, 0, -14));
        var forest = World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(new TreePlacements(Species(), placements)))
        {
            ChunkSize = 16f,
            VoxelDistance = 25f,
            LodSelection = TreeLodSelection.PerInstance,
        });
        _h.Run(1);
        var (stand, batches, trunks) = World.Forests.Of(forest);
        var trees = World.Read<Forest>(forest).Trees.Value!;
        int Drawn(int lod) => stand.Batches.Where(b => b.Lod == lod).Sum(b => b.Trees.InstanceCount);
        var gone = placements[0];
        bool Hits() => _h.Query.RayCast(gone.Position + new Vector3(-6, 1, 0), gone.Position + new Vector3(2, 1, 0), out _);
        Assert.True(Hits());

        Assert.Equal(gone, trees.Take(0));
        _h.Run(2); // queries see the bodies as of the last step
        Assert.Same(stand, World.Forests.Of(forest).Stand);
        Assert.Equal((batches, trunks), (World.Forests.Of(forest).Batches, World.Forests.Of(forest).Trunks));
        Assert.All(Enumerable.Range(0, 3), lod => Assert.Equal(placements.Length - 1, Drawn(lod)));
        Assert.Equal(placements.Length - 1, stand.Voxels.Sum(v => v.Places.Length));
        Assert.Equal(placements.Length - 1, stand.Trunks.Sum(t => t.Places.Length));
        Assert.All(stand.Batches, b => Assert.Equal(b.Trees.Transforms.Select(t => t.Origin), b.Origins ?? [.. b.Trees.Transforms.Select(t => t.Origin)]));
        Assert.False(Hits());
        Assert.Equal((placements.Length, true, false, placements[1]), (trees.Count, trees.IsTaken(0), trees.IsTaken(1), trees[1]));
        Assert.Throws<InvalidOperationException>(() => trees.Take(0));

        // Built again for another reason, the tree stays away; new trees are all there.
        World.Get<Forest>(forest).ChunkSize = 20f;
        _h.Run(1);
        stand = World.Forests.Of(forest).Stand;
        Assert.Equal(placements.Length - 1, Drawn(0));
        trees.Take(1);
        _h.Run(1);
        Assert.Equal(placements.Length - 2, Drawn(0));
        trees.Set(placements);
        _h.Run(1);
        stand = World.Forests.Of(forest).Stand;
        Assert.Equal((placements.Length, false), (Drawn(0), trees.IsTaken(0)));
    }

    [Fact]
    public void TheLastTreeOfAChunkCanBeTaken()
    {
        var forest = AddForest([new TreePlacement(Vector3.Zero, 0f, 1f, 0)]);
        World.Read<Forest>(forest).Trees.Value!.Take(0);
        _h.Run(2);
        Assert.All(World.Forests.Of(forest).Stand.Batches, b => Assert.Equal(0, b.Trees.InstanceCount));
        Assert.False(_h.Query.RayCast(new Vector3(-6, 1, 0), new Vector3(2, 1, 0), out _));
    }

    [Fact]
    public void PlacementsAreSavedAndBuiltFromTheScene()
    {
        var before = EntityScene.FromWorld(World).Prefab.Count;
        var placements = Grid(3, 4f, new Vector3(1, 2, 3));
        AddForest(placements);
        var saved = EntityScene.FromWorld(World);
        Assert.Equal(before + 1, saved.Prefab.Count); // without the batches and trunks

        using var h = new PhysicsHarness3D();
        EntityScene.Parse(saved.ToJson()).Spawn(h.Tree.World);
        h.Run(1);
        var forest = Entity.Null;
        foreach (var chunk in h.Tree.World.Query<Forest>())
            forest = chunk.Entities[0];
        var loaded = h.Tree.World.Read<Forest>(forest).Trees.Value!;
        Assert.Equal(placements, Enumerable.Range(0, loaded.Count).Select(it => loaded[it]));
        Assert.Equal(2, loaded.Species.Length);
        Assert.Equal([1, 2], loaded.Species[0].Seeds);
        Assert.Equal(placements.Length, h.Tree.World.Forests.Of(forest).Stand.Batches.Where(b => b.Lod == 0).Sum(b => b.Trees.InstanceCount));
    }

    [Fact]
    public void ReportsCollisionCost()
    {
        // Not a gate (timing varies with the machine and the test load): the numbers for the docs. 2,000 trees over
        // 256 m, a capsule per tree in one static body per 32 m chunk, and a character walking among them for 10 s,
        // against the same walk without the trunks.
        var placements = Grid(45, 256f / 45f, new Vector3(-128, 0, -128))[..2000];
        var results = new List<string>();
        foreach (var collision in new[] { true, false, true }) // the first run warms up (JIT)
        {
            using var h = new PhysicsHarness3D();
            WalkSystems.AddSystems(h.Tree.Schedules);
            var world = h.Tree.World;
            world.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(300, 1, 300) }));
            var trees = new TreePlacements(Species(), placements);
            foreach (var species in trees.Species)
                for (var v = 0; v < species.VariantCount; v++)
                    species.GetVariant(v); // generate first: time the build alone
            var build = Stopwatch.StartNew();
            var forest = world.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(trees)) { Collision = collision });
            h.Run(1);
            var buildMs = build.Elapsed.TotalMilliseconds;
            var walker = world.Spawn(new LocalTransform(new Vector3(-100, 1, -100)), new Body3D(BodyMode.Kinematic),
                new Collider3D(new CapsuleShape3D { Radius = 0.35f, Height = 1.8f }), new Character3D(), new Walk { Velocity = new Vector3(1.5f, 0, 1.1f) });
            world.Add(walker, default(BodyVelocity3D));
            h.Run(60); // warm up
            var step = Stopwatch.StartNew();
            h.Run(600);
            results.Add($"collision {(collision ? "on" : "off")}: build {buildMs:F1} ms ({world.Forests.Of(forest).Trunks.Length} bodies), " +
                        $"{step.Elapsed.TotalMilliseconds / 600:F3} ms per physics frame with a walking character");
        }

        foreach (var line in results.Skip(1))
            output.WriteLine(line);
    }

    [Fact]
    public void AForestWithoutTreesBuildsNothing()
    {
        var forest = AddForest([]);
        Assert.Empty(StandOf(forest).Batches);
        Assert.Equal(0, StandOf(forest).ChunkCount);
        World.Read<Forest>(forest).Trees.Value!.Set([new TreePlacement(Vector3.Zero, 0, 1, 7)]); // unknown species: skipped
        _h.Run(1);
        Assert.Empty(StandOf(forest).Batches);
    }
}
