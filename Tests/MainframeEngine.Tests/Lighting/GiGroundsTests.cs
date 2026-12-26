using System.Numerics;

namespace MainframeEngine.Tests.Lighting;

/// <summary>The grounds that voxel GI lights (docs/rendering/voxel-gi.md), above all in a world of tiles.</summary>
public sealed class GiGroundsTests
{
    private static readonly Vector3 Camera = new(200f, 0f, 32f);
    private int _asked;

    private static TerrainGround Tile(float x, float height) => new(TerrainData.Create(TerrainProfile.Realistic, 64, 1f)) { Position = new Vector3(x, height, 0f) };

    private GiGrounds Grounds() => new(ground =>
    {
        _asked++;
        return new GiGrounds.Look(ground.RenderMaterial, [], Vector3.One);
    });

    [Fact]
    public void EachPointHasTheHeightOfItsOwnTile()
    {
        var grounds = Grounds();
        grounds.Gather([Tile(0f, 1f), Tile(64f, 2f), Tile(128f, 3f)], Camera, 500f);
        Assert.Equal(1f, grounds.HeightAt(10f, 10f), 1e-3f);
        Assert.Equal(3f, grounds.HeightAt(140f, 10f), 1e-3f);
        Assert.Equal(2f, grounds.HeightAt(70f, 10f), 1e-3f);
        Assert.Equal(3f, grounds.HeightAt(900f, 10f), 1e-3f); // past the edge: the nearest tile's
        Assert.Equal(1f, grounds.HeightAt(-5f, 900f), 1e-3f);
        Assert.Null(grounds.At(900f, 10f));
        Assert.Equal(1, _asked); // they share a material
    }

    [Fact]
    public void OnlyTheTilesNearTheCameraCountAndTheNearestAlwaysDoes()
    {
        var grounds = Grounds();
        List<TerrainGround> tiles = [Tile(0f, 1f), Tile(64f, 2f), Tile(128f, 3f)];
        grounds.Gather(tiles, Camera, 80f);
        Assert.Equal(2, grounds.Count);
        grounds.Gather(tiles, new Vector3(5000f, 0f, 0f), 80f);
        Assert.Equal(1, grounds.Count);
        Assert.Equal(3f, grounds.HeightAt(5000f, 0f), 1e-3f);
        tiles[2].Shown = false;
        grounds.Gather(tiles, new Vector3(5000f, 0f, 0f), 80f);
        Assert.Equal(2f, grounds.HeightAt(5000f, 0f), 1e-3f);
        grounds.Gather([], Camera, 80f);
        Assert.False(grounds.Any);
    }

    [Fact]
    public void AChangeOfTheTilesIsToldOnceAndFramesAllocateNothing()
    {
        var grounds = Grounds();
        List<TerrainGround> tiles = [Tile(0f, 1f), Tile(64f, 2f)];
        Assert.True(grounds.Gather(tiles, Camera, 500f));
        Assert.False(grounds.Gather(tiles, Camera, 500f));
        tiles.Add(Tile(128f, 3f));
        Assert.True(grounds.Gather(tiles, Camera, 500f));
        Assert.False(grounds.Gather(tiles, Camera, 500f));
        tiles[0].Position = new Vector3(0f, 9f, 0f);
        Assert.True(grounds.Gather(tiles, Camera, 500f));
        grounds.Gather(tiles, Camera, 500f);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            grounds.Gather(tiles, Camera, 500f);
            grounds.HeightAt(i * 3f, 10f);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
