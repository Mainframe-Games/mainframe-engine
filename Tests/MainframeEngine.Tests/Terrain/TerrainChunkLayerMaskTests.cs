using System.Numerics;

namespace MainframeEngine.Tests.Terrain;

/// <summary>ADR 0302: the splat layers painted per chunk, which terrain mip requests read.</summary>
public sealed class TerrainChunkLayerMaskTests
{
    // 32 m at 1 m, 16 m chunks: 2 × 2 chunks of 16 × 16 cells.
    private static TerrainData Small() => TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);

    [Fact]
    public void NewTerrainHasLayerZeroEverywhere()
    {
        var data = Small();
        for (var z = 0; z < 2; z++)
            for (var x = 0; x < 2; x++)
                Assert.Equal(1, data.ChunkLayerMask(x, z));
        Assert.Equal(1, data.ChunkLayerMask(5, 0)); // outside the grid: layer 0
    }

    [Fact]
    public void PaintingUpdatesTheChunkLayerMask()
    {
        var data = Small();
        Assert.Equal(1, data.ChunkLayerMask(1, 1)); // computed before the stroke

        data.PaintSurface(new Vector2(24, 24), 2f, layer: 3, strength: 1f);
        Assert.Equal(1 | 1 << 3, data.ChunkLayerMask(1, 1));
        Assert.Equal(1, data.ChunkLayerMask(0, 0));
        Assert.Equal(1, data.ChunkLayerMask(1, 0));

        // A layer painted into the third map (layers 8–11) and a stroke that replaces layer 0 fully.
        data.PaintSurface(new Vector2(8, 8), 40f, layer: 9, strength: 1f);
        Assert.Equal(1 << 9, data.ChunkLayerMask(0, 0));
        Assert.Equal(1 << 9, data.ChunkLayerMask(1, 1));
    }

    [Fact]
    public void FaintWeightsDoNotCount()
    {
        var data = Small();
        data.PaintSurface(new Vector2(8, 8), 3f, layer: 2, strength: 0.02f); // about 5/255
        Assert.Equal(1, data.ChunkLayerMask(0, 0));
        data.PaintSurface(new Vector2(8, 8), 3f, layer: 2, strength: 0.2f);
        Assert.Equal(1 | 1 << 2, data.ChunkLayerMask(0, 0));
    }
}
