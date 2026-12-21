using System.Numerics;

namespace MainframeEngine.Tests.Rendering.Streaming;

/// <summary>ADR 0302, texture streaming phase 1: the CPU mip request maths (docs/rendering/texture-streaming.md scenarios).</summary>
public sealed class TextureMipRequestTests
{
    // A 90° camera with a 1024-px-tall render: half the height × cot(45°) pixels per metre at 1 m.
    private static readonly float PixelScale = LodSelection.PixelScale(
        Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1f, 0.1f, 100f), 1024);

    // A 1 m quad with a 1024² texture across its UVs, seen square-on.
    private static int QuadLevel(float distance, float uvScale = 1f, float nodeScale = 1f, float speed = 0f)
    {
        var quad = new QuadMesh { Size = Vector2.One }.GetSurface(0);
        var texels = TextureMipRequest.MeshTexelsPerMetre(1024, uvScale, TextureMipRequest.MetresPerUv(quad), nodeScale);
        var pixels = TextureMipRequest.PixelsPerMetre(PixelScale, true, TextureMipRequest.LookaheadDistance(distance, 0.05f, speed));
        return TextureMipRequest.Level(texels, pixels, TextureMipRequest.Levels(1024, 1024));
    }

    [Fact]
    public void RequestedMipFollowsDistance()
    {
        Assert.Equal(2, QuadLevel(2f));
        Assert.Equal(4, QuadLevel(8f));
        Assert.Equal(0, QuadLevel(0.5f));
        Assert.Equal(0, QuadLevel(0.2f));
        Assert.Equal(10, QuadLevel(10_000f)); // the chain's last level at most
    }

    [Fact]
    public void RequestedMipFollowsUvDensityScaleAndNodeScale()
    {
        Assert.Equal(6, QuadLevel(8f, uvScale: 4f)); // more texels share each pixel
        Assert.Equal(2, QuadLevel(8f, nodeScale: 4f)); // the texture spreads over 4 m
    }

    [Fact]
    public void MetresPerUvIsTheSurfaceOverItsUvArea()
    {
        Assert.Equal(1f, TextureMipRequest.MetresPerUv(new QuadMesh { Size = Vector2.One }.GetSurface(0)), 4);
        Assert.Equal(3f, TextureMipRequest.MetresPerUv(new QuadMesh { Size = new Vector2(3, 3) }.GetSurface(0)), 4);
        // No UVs: no density, so its textures ask for the coarsest level.
        var bare = new MeshSurface([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [], [], [0, 1, 2]);
        Assert.Equal(0f, TextureMipRequest.MetresPerUv(bare));
        Assert.Equal(10, TextureMipRequest.Level(0f, 100f, 11));
    }

    [Fact]
    public void RequestsLookAheadAlongCameraMotion()
    {
        var tracker = new CameraSpeedTracker();
        var position = new Vector3(0, 0, 0);
        for (var frame = 0; frame < 120; frame++)
        {
            position.Z -= 10f / 60f;
            tracker.Update(position, 1f / 60f);
        }

        Assert.Equal(10f, tracker.Speed, 2);
        // 8 m away at 10 m/s: the level for 3 m (0.5 s ahead).
        Assert.Equal(QuadLevel(3f), QuadLevel(8f, speed: tracker.Speed));
        Assert.Equal(3f, TextureMipRequest.LookaheadDistance(8f, 0.05f, 10f), 4);
        Assert.Equal(0.05f, TextureMipRequest.LookaheadDistance(1f, 0.05f, 10f)); // never nearer than the near plane

        // A teleport is a cut, not motion.
        tracker.Update(position + new Vector3(0, 0, -500), 1f / 60f);
        Assert.Equal(0f, tracker.Speed);
    }

    [Fact]
    public void TerrainLayerRequestUsesTilingAndBand()
    {
        // 8192² layers tiled at 4 m, a 75° camera with a 1898-px-tall render, 1.7 m above the chunk: level 1.
        var scale = LodSelection.PixelScale(Matrix4x4.CreatePerspectiveFieldOfView(75f * MathF.PI / 180f, 1f, 0.1f, 100f), 1898);
        var levels = TextureMipRequest.Levels(8192, 8192);
        var near = TextureMipRequest.TerrainTexelsPerMetre(8192, 4f, farBand: false, farTilingScale: 4f);
        Assert.Equal(2048f, near);
        Assert.Equal(1, TextureMipRequest.Level(near, TextureMipRequest.PixelsPerMetre(scale, true, 1.7f), levels));

        // Past the far distance the layer repeats 4× wider: two levels coarser.
        var far = TextureMipRequest.TerrainTexelsPerMetre(8192, 4f, farBand: true, farTilingScale: 4f);
        Assert.Equal(512f, far);
        var pixels = TextureMipRequest.PixelsPerMetre(scale, true, 200f);
        Assert.Equal(TextureMipRequest.Level(near, pixels, levels) - 2, TextureMipRequest.Level(far, pixels, levels));
    }

    [Fact]
    public void BytesAndTailFollowTheChain()
    {
        Assert.Equal(13, TextureMipRequest.Levels(4096, 1024));
        Assert.Equal(4, TextureMipRequest.TailLevel(4096, 4096)); // 256²
        Assert.Equal(0, TextureMipRequest.TailLevel(256, 64));
        // An RGBA8 1024² chain: level 1 onwards is a quarter of the texels after level 0.
        ulong total = 0;
        for (var l = 0; l < 11; l++)
            total += (ulong)((1024 >> l) * (1024 >> l) * 4);
        Assert.Equal(total, TextureMipRequest.BytesFrom(total, 1024, 1024, 11, 0));
        Assert.InRange((long)TextureMipRequest.BytesFrom(total, 1024, 1024, 11, 1) - (long)(total - 1024 * 1024 * 4), -1, 1);
    }
}
