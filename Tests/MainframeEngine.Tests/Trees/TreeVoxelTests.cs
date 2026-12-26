using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Trees;

/// <summary>Trees as cubes (docs/worlds/voxel-trees.md): the bake, the ranges beside the meshes, and which cubes a camera gets.</summary>
[Collection(nameof(Scene.SerialResources))] // presets and textures go through the process-wide loader
public sealed class TreeVoxelTests
{
    private static readonly TreeStandSettings Settings = new()
    {
        ChunkSize = 32f,
        Lod1Distance = 22f,
        Lod2Distance = 55f,
        MaxDistance = 400f,
        ImpostorDistance = 85f,
        VoxelDistance = 30f,
        ImpostorFrames = 2,
        ImpostorResolution = 16,
        ImpostorShadowDensity = 1f,
        LodSelection = TreeLodSelection.PerInstance,
        LodFadeMargin = 3f,
        CastShadows = true,
        ShadowMaxLod = 1,
        ShadowCoarseLod = 3,
    };

    private static TreeSpecies Aspen() => new() { Preset = "Aspen Small", Seeds = [1] };

    private static TreeVoxels Bake(TreeSpecies species)
    {
        var mesh = species.GetVariant(0)!;
        return TreeVoxelBaker.Bake(mesh.Lods[0], species.ResolveBarkMaterial(mesh), species.ResolveLeafMaterial(mesh));
    }

    [Fact]
    public void TheBakeIsDeterministicAndStaysInTheTree()
    {
        var (a, b) = (Bake(Aspen()), Bake(Aspen()));
        Assert.Equal(a.Data, b.Data);
        Assert.Equal(TreeVoxelBaker.LevelCount, a.Levels.Length);
        for (var l = 0; l < a.Levels.Length; l++)
        {
            var level = a.Levels[l];
            Assert.Equal(TreeVoxelBaker.FinestCell * (1 << l), level.CellSize, 1e-6f);
            Assert.InRange(level.Count, 1, l == 0 ? int.MaxValue : a.Levels[l - 1].Count - 1); // coarser: fewer
            for (var i = level.First; i < level.First + level.Count; i++)
            {
                var word = a.Data[i * 2];
                var middle = a.Origin + (new Vector3(word & 1023, (word >> 10) & 1023, (word >> 20) & 1023) + new Vector3(0.5f)) * level.CellSize;
                Assert.True(new Aabb(a.Bounds.Min - new Vector3(level.CellSize), a.Bounds.Max + new Vector3(level.CellSize)).Contains(middle));
            }
        }

        Assert.Equal(a.Levels[0].Count, a.Levels[1].First);
        Assert.Contains(Enumerable.Range(0, a.Levels[0].Count), i => a.Data[i * 2 + 1] >> 31 == 0); // bark
        Assert.Contains(Enumerable.Range(0, a.Levels[0].Count), i => a.Data[i * 2 + 1] >> 31 == 1); // leaves
    }

    [Fact]
    public void Level1CanCastFromNearerThanItIsDrawn()
    {
        var settings = Settings with { Lod1Distance = 50f, VoxelDistance = 50f, ShadowLod1Distance = 22f };
        Assert.Equal((0f, 50f), settings.DrawnRange(0, 4, impostor: true));
        Assert.Equal((float.MaxValue, float.MaxValue), settings.DrawnRange(1, 4, impostor: true));
        Assert.Equal((0f, 22f), settings.ShadowRange(0, 4, impostor: true));
        Assert.Equal((22f, 55f), settings.ShadowRange(1, 4, impostor: true));
        Assert.Equal((55f, 0f), settings.ShadowRange(3, 4, impostor: true));

        // Without cubes too, and not beyond level 2.
        settings = settings with { VoxelDistance = 0f };
        Assert.Equal((0f, 22f), settings.ShadowRange(0, 4, impostor: true));
        settings = settings with { ShadowLod1Distance = 70f };
        Assert.Equal((0f, 55f), settings.ShadowRange(0, 4, impostor: true));
    }

    [Fact]
    public void MeshesEndWhereTheCubesBeginButCastOn()
    {
        Assert.Equal((0f, 22f), Settings.DrawnRange(0, 4, impostor: true));
        Assert.Equal((22f, 30f), Settings.DrawnRange(1, 4, impostor: true));
        Assert.Equal((float.MaxValue, float.MaxValue), Settings.DrawnRange(2, 4, impostor: true));
        Assert.Equal((85f, 400f), Settings.DrawnRange(3, 4, impostor: true));
        Assert.Equal((30f, 85f), Settings.VoxelRange);

        // The shadows are those of the forest without cubes.
        Assert.Equal((22f, 55f), Settings.ShadowRange(1, 4, impostor: true));
        Assert.Equal((55f, 0f), Settings.ShadowRange(3, 4, impostor: true));
        var without = Settings with { VoxelDistance = 0f };
        Assert.Equal((55f, 0f), without.ShadowRange(3, 4, impostor: true));
        Assert.Equal((-1f, -1f), without.ShadowRange(1, 4, impostor: true));
        Assert.Equal((22f, 55f), without.DrawnRange(1, 4, impostor: true));
        Assert.False(Settings.BuildsSame(without));
        Assert.True(Settings.BuildsSame(Settings with { VoxelDistance = 45f }));
    }

    private static TreePlacement At(float ahead) => new(new Vector3(0f, 0f, -ahead), 0f, 1f, 0);

    [Fact]
    public void ACameraGetsTheTreesInRangeNearestFirst()
    {
        var stand = new TreeStand();
        var trees = new TreePlacements([], [At(10f), At(200f), At(60f), At(30f), At(40f), At(-50f)]); // the last behind the camera
        stand.Build([Aspen()], trees.Data, Settings);
        var voxels = stand.Voxels[0].Voxels;
        Assert.All(stand.Voxels, batch => Assert.Same(voxels, batch.Voxels));

        var forests = new List<VoxelForest> { new(stand, Matrix4x4.Identity) };
        var first = new Dictionary<TreeVoxels, uint>(ReferenceEqualityComparer.Instance) { [voxels] = 100 };
        var eye = new Vector3(0f, 2f, 0f);
        var view = Matrix4x4.CreateLookAt(eye, eye - Vector3.UnitZ, Vector3.UnitY);
        var frustum = new Frustum(view * DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.6f, 0.1f, 1000f)));
        var plan = new VoxelTreePlan();
        plan.Build(forests, first, eye, frustum, 1000f, new Vector3(5f, 0f, 0f));

        var rows = plan.Rows.ToArray();
        Assert.Equal([30f, 40f, 60f], rows.Select(row => MathF.Round(voxels.Origin.Z - row.Row3.Z)));
        Assert.Equal(voxels.Origin.X - 5f, rows[0].Row3.X, 1e-4f); // relative to the render origin
        Assert.InRange(rows[0].Row1.W, 0.4f, 0.6f); // in the middle of its fade
        Assert.Equal(1f, rows[1].Row1.W);
        Assert.Equal(100u + (uint)voxels.Levels[1].First, rows[1].First); // 0.05 m would be 1.25 pixels
        Assert.Equal(rows.Sum(row => (long)row.Count), plan.Cubes);

        Assert.Equal(0, AllocationGate.SmallestWindow(() => plan.Build(forests, first, eye, frustum, 1000f, Vector3.Zero)));
    }

    // Measured to its root, a tall tree beside a camera in the tree tops would be far away, and cubes.
    [Fact]
    public void HighUpATreeIsAsNearAsItsCrown()
    {
        var species = Aspen();
        var height = species.GetVariant(0)!.Lods[0].Bounds.Max.Y;
        var scale = 60f / height; // 60 m tall
        var stand = new TreeStand();
        stand.Build([species], new TreePlacements([], [new TreePlacement(new Vector3(0f, 0f, -10f), 0f, scale, 0)]).Data, Settings);
        var voxels = stand.Voxels[0].Voxels;
        var plan = new VoxelTreePlan();

        (int Cubes, int[] Meshes) At(Vector3 eye)
        {
            var view = Matrix4x4.CreateLookAt(eye, new Vector3(0f, 30f, -10f), Vector3.UnitY);
            var frustum = new Frustum(view * DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(1f, 1.6f, 0.1f, 1000f)));
            plan.Build([new VoxelForest(stand, Matrix4x4.Identity)], new Dictionary<TreeVoxels, uint> { [voxels] = 0 }, eye, frustum, 1000f, Vector3.Zero);
            return (plan.Rows.Length, [.. stand.Batches.Where(batch => batch.IsDrawn(eye, Matrix4x4.Identity, batch.Bounds)).Select(batch => batch.Lod)]);
        }

        var beside = At(new Vector3(0f, 50f, 0f)); // 51 m from the root
        Assert.Equal(0, beside.Cubes);
        Assert.Equal([0], beside.Meshes);
        var above = At(new Vector3(0f, 110f, 0f)); // 51 m from the top
        Assert.Equal(1, above.Cubes);
        Assert.Empty(above.Meshes);
        Assert.Equal(5f, TreeStand.Distance(new Vector3(3f, 14f, 0f), Vector3.Zero, new Vector3(0f, 10f, 0f)), 1e-5f);
    }

    [Fact]
    public void ARowIsAsTheShadersReadIt() => Assert.Equal(112, Unsafe.SizeOf<VoxelTreeRow>());
}
