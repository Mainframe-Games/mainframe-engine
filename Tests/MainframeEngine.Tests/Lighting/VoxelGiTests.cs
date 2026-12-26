using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>Voxel GI (docs/rendering/voxel-gi.md): the points of a mesh, and what is found in a world. The render tests have its light.</summary>
[Collection(nameof(Scene.SerialResources))] // tree presets go through the process-wide loader
public sealed class VoxelGiTests : IDisposable
{
    private readonly SceneTree _tree = new();

    private World World => _tree.World;

    public void Dispose() => _tree.Shutdown();

    private static GiPoints Points(Mesh mesh, bool leaf = false) => GiPoints.Make(mesh, _ => (new Vector3(0.5f), 1f, leaf));

    private static VoxelGiScene Gathered(World world)
    {
        var scene = new VoxelGiScene();
        scene.Gather(world, default);
        scene.Finish();
        scene.Gather(world, default);
        return scene;
    }

    [Fact]
    public void PointsAreWholeBlocksInsideTheMesh()
    {
        var points = Points(new BoxMesh { Size = new Vector3(4f, 2f, 1f) });
        Assert.NotEmpty(points.Levels);
        for (var l = 0; l < points.Levels.Length; l++)
        {
            var level = points.Levels[l];
            Assert.Equal(0, level.First % GiPoints.Block);
            Assert.Equal(0, level.Count % GiPoints.Block);
            if (l > 0)
                Assert.Equal(points.Levels[l - 1].CellSize * 2f, level.CellSize);
            var room = new Aabb(points.Bounds.Min - new Vector3(level.CellSize), points.Bounds.Max + new Vector3(level.CellSize));
            for (var i = level.First; i < level.First + level.Count; i++)
            {
                if (points.Data[i * 2 + 1] == 0)
                    continue; // fills up the block
                var word = points.Data[i * 2];
                Assert.True(room.Contains(points.Origin + (new Vector3(word & 1023, (word >> 10) & 1023, (word >> 20) & 1023) + new Vector3(0.5f)) * level.CellSize));
            }
        }
    }

    [Fact]
    public void ThePickedLevelIsNoCoarserThanAsked()
    {
        var points = Points(new BoxMesh { Size = new Vector3(8f) });
        Assert.Equal(points.Levels[0], points.Pick(0.01f)); // none is as fine: the finest
        Assert.Equal(0.25f, points.Pick(0.3f).CellSize);
        Assert.Equal(1f, points.Pick(1.9f).CellSize);
    }

    [Fact]
    public void AnEmptyMeshHasNoPoints()
    {
        Assert.Empty(Points(new ArrayMesh()).Data);
    }

    [Fact]
    public void OnlyStaticVisibleMeshesAreFound()
    {
        var box = ResourceHandle.Of<Mesh>(new BoxMesh());
        World.Spawn(new LocalTransform(new Vector3(3f, 0f, 0f)), new MeshInstance(box));
        World.Spawn(LocalTransform.Identity, new MeshInstance(box) { GIMode = GIMode.Dynamic });
        World.Spawn(LocalTransform.Identity, new MeshInstance(box) { Visible = false });
        _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        var item = Assert.Single(Gathered(World).Items.ToArray());
        Assert.Equal(3f, item.Middle.X, 1e-4f);
    }

    [Fact]
    public void ATreeThatIsTakenOutIsGone()
    {
        var trees = new TreePlacements { Species = [new TreeSpecies { Preset = "Aspen Small", Seeds = [1] }] };
        trees.Set([new TreePlacement(Vector3.Zero, 0f, 1f, 0), new TreePlacement(new Vector3(9f, 0f, 0f), 0f, 1f, 0)]);
        World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(trees)));
        _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        var scene = Gathered(World);
        Assert.Equal(2, scene.Items.Length);
        trees.Take(0);
        scene.Gather(World, default);
        Assert.Equal(1, scene.Items.Length);
        Assert.InRange(scene.Items[0].Middle.X, 6f, 12f);
    }

    [Fact]
    public void OnlyTheTreesAroundTheCameraAreFound()
    {
        var trees = new TreePlacements { Species = [new TreeSpecies { Preset = "Aspen Small", Seeds = [1] }] };
        trees.Set([.. Enumerable.Range(0, 40).Select(i => new TreePlacement(new Vector3(i * 50f, 0f, 0f), 0f, 1f, 0))]);
        World.Spawn(new LocalTransform(new Vector3(100f, 0f, 0f)), new Forest(ResourceHandle.Of(trees)));
        _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        var scene = Gathered(World);
        Assert.Equal(40, scene.Items.Length);

        var camera = new Vector3(1100f, 900f, 0f); // how high it is does not matter
        scene.Gather(World, default, camera, 200f);
        var near = scene.Items.ToArray().Select(item => item.Middle.X).ToArray();
        Assert.InRange(near.Length, 9, 14);
        Assert.Equal(9, near.Count(x => MathF.Abs(x - camera.X) < 215f)); // 200 m to each side
        scene.Gather(World, default, camera + new Vector3(0f, 0f, 500f), 200f);
        Assert.Equal(0, scene.Items.Length);
    }
}
