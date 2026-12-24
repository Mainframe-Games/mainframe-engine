using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Trees;

/// <summary><see cref="TreeMesh"/>, <see cref="TreeMaterials"/>, and how one <see cref="TreeInstance"/> is drawn (ADR 0158).</summary>
[Collection(nameof(Scene.SerialResources))] // presets and bakes go through the process-wide loader
public sealed class TreeMeshTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity[] Add(TreeSpecies species, Vector3 position = default)
    {
        var tree = World.Spawn(new LocalTransform(position), new TreeInstance(ResourceHandle.Of(species)));
        _h.Run(1);
        return World.TreeInstances.Of(tree);
    }

    private ArrayMesh MeshOf(Entity level) => Assert.IsType<ArrayMesh>(World.Read<MeshInstance>(level).Mesh.Value);

    private Material? MaterialOf(Entity level, int surface) =>
        Assert.IsType<SurfaceMaterials>(World.Read<MeshInstance>(level).Material.Value).Of(MeshOf(level), surface);

    [Fact]
    public void SurfacesCarryCustom0AndLowPolyColours()
    {
        var options = TreePresets.Load("Aspen Small");
        var realistic = TreeMesh.Generate(options, options.Seed, TreeStyle.Realistic).Lods[0];
        Assert.Equal(2, realistic.SurfaceCount);
        Assert.All(Enumerable.Range(0, 2), s =>
        {
            var surface = realistic.GetSurface(s);
            Assert.Equal(surface.VertexCount, surface.Custom0.Length);
            Assert.Empty(surface.Colors);
            Assert.True(surface.HasVertexStreams);
            surface.Validate();
        });
        Assert.All(realistic.GetSurface(1).Custom0, c => Assert.Equal(1f, c.Y)); // leaves flutter

        var lowPoly = TreeMesh.Generate(options, options.Seed, TreeStyle.LowPoly).Lods[0];
        Assert.Empty(lowPoly.GetSurface(0).Colors);
        Assert.Equal(lowPoly.GetSurface(1).VertexCount, lowPoly.GetSurface(1).Colors.Length);
    }

    [Fact]
    public void LodRangesAreContiguousAndCoverEveryDistanceOnce()
    {
        Assert.Equal((0f, 30f), TreeMesh.LodRange(0, 3, 30f, 75f, 0f));
        Assert.Equal((30f, 75f), TreeMesh.LodRange(1, 3, 30f, 75f, 0f));
        Assert.Equal((75f, 300f), TreeMesh.LodRange(2, 3, 30f, 75f, 300f));
        Assert.Equal((0f, 0f), TreeMesh.LodRange(0, 1, 30f, 75f, 0f));
        foreach (var distance in (float[])[0f, 10f, 29.99f, 30f, 50f, 74.9f, 75f, 200f, 299f])
        {
            var shown = Enumerable.Range(0, 3).Count(l =>
            {
                var (begin, end) = TreeMesh.LodRange(l, 3, 30f, 75f, 300f);
                return GeometryInstance3D.IsInVisibilityRange(distance, begin, end);
            });
            Assert.Equal(1, shown);
        }

        // A level with an empty range (LOD 1 at distance 0) never draws instead of reading as unbounded.
        var (b0, e0) = TreeMesh.LodRange(0, 3, 0f, 75f, 0f);
        Assert.False(GeometryInstance3D.IsInVisibilityRange(5f, b0, e0));
        Assert.True(GeometryInstance3D.IsInVisibilityRange(5f, TreeMesh.LodRange(1, 3, 0f, 75f, 0f).Begin, 75f));
    }

    [Fact]
    public void OneLevelIsShownAtAnyDistance()
    {
        var before = EntityScene.FromWorld(World).Prefab.Count;
        var tree = World.Spawn(new LocalTransform(new Vector3(3, 0, 0)), new TreeInstance(ResourceHandle.Of(new TreeSpecies { Preset = "Aspen Small" })));
        _h.Run(1);
        var levels = World.TreeInstances.Of(tree);
        Assert.Equal(3, levels.Length);
        var bounds = MeshOf(levels[0]).Bounds;
        Assert.All(levels, it => Assert.Equal(bounds, MeshOf(it).Bounds)); // one distance for every level
        foreach (var (distance, lod) in ((float, int)[])[(5f, 0), (45f, 1), (120f, 2)])
        {
            Assert.Equal([lod], Enumerable.Range(0, 3).Where(it =>
            {
                var range = World.Read<VisibilityRange>(levels[it]);
                return GeometryInstance3D.IsInVisibilityRange(distance, range.Begin, range.End);
            }));
        }

        Assert.Equal(before + 1, EntityScene.FromWorld(World).Prefab.Count); // the levels are not saved
    }

    [Fact]
    public void ATrunkIsACapsuleOnTheGroundThatCanBeLeftOut()
    {
        var species = new TreeSpecies { Preset = "Aspen Small" };
        var tree = World.Spawn(new LocalTransform(new Vector3(4, 0, -3)), new TreeInstance(ResourceHandle.Of(species)));
        _h.Run(1);
        var trunk = species.GetVariant(0)!.TrunkShape!;
        Assert.True(trunk.Radius > 0.05f && trunk.Height > 2f * trunk.Radius);

        // A ray at chest height towards the trunk hits the capsule; one just over it does not.
        Assert.True(_h.Query.RayCast(new Vector3(4, 1f, 5), new Vector3(4, 1f, -10), out var hit));
        Assert.Equal(-3f + trunk.Radius, hit.Position.Z, 0.05f);
        Assert.False(_h.Query.RayCast(new Vector3(4, trunk.Height + 0.1f, 5), new Vector3(4, trunk.Height + 0.1f, -10), out _));

        World.Get<TreeInstance>(tree).Collision = false;
        _h.Run(1);
        Assert.False(_h.Query.RayCast(new Vector3(4, 1f, 5), new Vector3(4, 1f, -10), out _));
    }

    [Fact]
    public void StylesPickTheirSharedMaterials()
    {
        var realistic = Add(new TreeSpecies { Preset = "Aspen Small" });
        var bark = Assert.IsType<FoliageMaterial3D>(MaterialOf(realistic[0], 0));
        Assert.Equal(ShadingMode.Pbr, bark.ShadingMode);
        Assert.False(bark.AlphaCutout);
        Assert.Equal(FoliageBackFace.Cull, bark.BackFace);
        Assert.NotNull(bark.AlbedoTexture);
        Assert.NotNull(bark.NormalTexture);
        Assert.NotNull(bark.OrmTexture);
        var leaves = Assert.IsType<FoliageMaterial3D>(MaterialOf(realistic[0], 1));
        Assert.True(leaves.AlphaCutout);
        Assert.Equal(FoliageBackFace.Flip, leaves.BackFace);
        Assert.Equal(0.5f, leaves.Translucency);
        Assert.Equal(ShadingMode.Pbr, leaves.ShadingMode);
        Assert.Equal(bark.WindBranchBend, leaves.WindBranchBend); // leaves stay on the swaying twigs

        // Same preset, seed and style: the same mesh and materials (instanced together), whichever species they are of.
        var twin = Add(new TreeSpecies { Preset = "Aspen Small" }, new Vector3(10, 0, 0));
        Assert.Same(MeshOf(realistic[0]), MeshOf(twin[0]));
        Assert.Same(bark, MaterialOf(twin[0], 0));

        var low = new TreeSpecies { Preset = "Aspen Small", Style = TreeStyle.LowPoly };
        var levels = Add(low);
        Assert.IsType<StandardMaterial3D>(MaterialOf(levels[0], 0));
        Assert.IsType<StandardMaterial3D>(MaterialOf(levels[0], 1));

        // Overrides win.
        var custom = new StandardMaterial3D();
        var own = Add(new TreeSpecies { Preset = "Aspen Small", Style = TreeStyle.LowPoly, LeafMaterial = custom });
        Assert.Same(custom, MaterialOf(own[0], 1));
        Assert.Same(MaterialOf(levels[0], 0), MaterialOf(own[0], 0));
    }

    [Fact]
    public void AnEditOfTheOptionsGrowsTheTreeAgain()
    {
        var options = TreePresets.Load("Aspen Small");
        var species = new TreeSpecies { Options = options, Seeds = [4242] };
        var tree = World.Spawn(new LocalTransform(Vector3.Zero), new TreeInstance(ResourceHandle.Of(species)));
        _h.Run(1);
        var before = species.GetVariant(0)!;
        Assert.Equal((4242, options), (before.Seed, before.Options));
        Assert.Same(before.Lods[0], MeshOf(World.TreeInstances.Of(tree)[0]));

        options.Level[0].Length *= 0.5;
        _h.Run(1);
        var after = MeshOf(World.TreeInstances.Of(tree)[0]);
        Assert.NotSame(before.Lods[0], after);
        Assert.True(after.Bounds.Size.Y < before.Lods[0].Bounds.Size.Y);
    }

    [Fact]
    public void BakeRoundTripsEveryLevelAndSkipsTheGenerator()
    {
        var project = Path.Combine(Path.GetTempPath(), "mf-tree-bake", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, AssetDatabase.ContentFolder));
        var previous = AssetDatabase.Current;
        AssetDatabase.Current = new AssetDatabase(project);
        ResourceLoader.ClearCache();
        try
        {
            var species = new TreeSpecies { Preset = "Aspen Small", Style = TreeStyle.LowPoly, Seeds = [77] };
            var baked = Assert.Single(species.Bake());
            Assert.Same(baked, species.GetVariant(0));
            ResourceSaver.Save(baked, "Assets/Trees/aspen_77.mfres");
            ResourceLoader.ClearCache();

            var loaded = ResourceLoader.Load<TreeMesh>("Assets/Trees/aspen_77.mfres");
            Assert.NotSame(baked, loaded);
            Assert.Equal(3, loaded.Lods.Length);
            Assert.Equal(77, loaded.Seed);
            Assert.Equal(TreeStyle.LowPoly, loaded.Style);
            Assert.Equal(baked.Trunk, loaded.Trunk);
            Assert.Equal(TreeGenerator.GeneratorVersion, loaded.GeneratorVersion);
            Assert.Equal(baked.Options!.LeafTexture, loaded.Options!.LeafTexture);
            for (var l = 0; l < 3; l++)
            {
                for (var s = 0; s < 2; s++)
                {
                    var a = baked.Lods[l].GetSurface(s);
                    var b = loaded.Lods[l].GetSurface(s);
                    Assert.Equal(a.Positions, b.Positions);
                    Assert.Equal(a.Normals, b.Normals);
                    Assert.Equal(a.UVs, b.UVs);
                    Assert.Equal(a.Custom0, b.Custom0);
                    Assert.Equal(a.Colors, b.Colors);
                    Assert.Equal(a.Indices, b.Indices);
                }
            }

            // A species with only the bake draws it as is: no preset, no options, no generator.
            var levels = Add(new TreeSpecies { Baked = [loaded] }, new Vector3(4, 0, 0));
            Assert.Equal(loaded.Lods, levels.Select(MeshOf));
            Assert.IsType<StandardMaterial3D>(MaterialOf(levels[0], 1));
            Assert.Equal(loaded.TrunkRadius, Assert.IsType<CapsuleShape3D>(World.Read<Collider3D>(levels[0]).Shape.Value).Radius);
        }
        finally
        {
            ResourceLoader.ClearCache();
            AssetDatabase.Current = previous;
            try
            {
                Directory.Delete(project, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void ASpeciesWithoutOptionsDrawsNothing()
    {
        var empty = new TreeSpecies();
        Assert.Empty(Add(empty));
        Assert.Throws<InvalidOperationException>(empty.Bake);
    }
}
