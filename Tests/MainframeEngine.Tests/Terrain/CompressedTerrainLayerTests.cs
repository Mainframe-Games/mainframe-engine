using MainframeEngine.Tests.Imaging;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Terrain;

/// <summary>
/// ADR 0301: block-compressed terrain layer arrays. Albedo BC7 sRGB, normal BC5, ORM BC7 UNORM and a BC4 height array,
/// copied block for block from each texture's own chain when its size allows, resampled and encoded otherwise.
/// </summary>
[Collection(nameof(SerialTextureCompression))]
public sealed class CompressedTerrainLayerTests : IDisposable
{
    private readonly MemoryLogSink _log = new(256);

    public CompressedTerrainLayerTests()
    {
        TextureCache.SetDirectory(null);
        Log.AddSink(_log);
    }

    public void Dispose()
    {
        Log.RemoveSink(_log);
        TextureCache.ResetDirectory();
        TextureCompression.ForceUnavailable = false;
    }

    private static void RequireEncoder() =>
        Assert.SkipUnless(TextureCompression.IsAvailable, $"mfbcn is not available here: {TextureCompression.Problem}");

    private static readonly TextureImportSettings Auto = new() { Compression = TextureCompressionMode.Auto };

    private static Texture2D Image(int size, Func<int, int, (byte R, byte G, byte B, byte A)> texel, TextureImportSettings? settings = null)
    {
        var rgba = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var (r, g, b, a) = texel(x, y);
                var i = (y * size + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, a);
            }

        return Texture2D.FromPixels(size, size, rgba, settings ?? Auto);
    }

    private static Texture2D Pattern(int size, int seed) =>
        Image(size, (x, y) => ((byte)(x * 255 / size), (byte)((y + seed * 40) % 256), (byte)(seed * 60 + x % 7 * 9), 255));

    private static Texture2D Solid(int size, byte r, byte g, byte b, byte a) => Image(size, (_, _) => (r, g, b, a));

    [Fact]
    public void PacksCompressedArraysByCopyingBlocks()
    {
        RequireEncoder();
        var layers = new TerrainLayer?[]
        {
            new() { Albedo = Pattern(64, 0), Normal = Solid(64, 128, 128, 255, 255), Orm = Pattern(64, 1) },
            new() { Albedo = Pattern(64, 2) },
        };

        var packed = TerrainLayerPacker.PackCompressed(layers, 64);

        var levels = MipChain.LevelCount(64, 64);
        Assert.Equal(TerrainLayerPacker.AlbedoFormat, packed.Albedo.Levels!.Format);
        Assert.Equal(TerrainLayerPacker.NormalFormat, packed.Normal.Levels!.Format);
        Assert.Equal(TerrainLayerPacker.OrmFormat, packed.Orm.Levels!.Format);
        Assert.Equal(TerrainLayerPacker.HeightFormat, packed.Height!.Levels!.Format);
        foreach (var array in new[] { packed.Albedo, packed.Normal, packed.Orm, packed.Height })
            Assert.Equal((2, levels, 64, 64), (array.Levels!.Layers, array.Levels.Levels, array.Width, array.Height));

        var own = CompressedTextures.LoadOrEncode(layers[1]!.Albedo!, Format.BC7SrgbBlock, TextureSlot.Albedo);
        for (var level = 0; level < levels; level++)
            Assert.True(own.Level(level).SequenceEqual(packed.Albedo.Levels.Layer(level, 1)), $"level {level}");
    }

    [Fact]
    public void LargerPowerOfTwoSkipsLevels()
    {
        RequireEncoder();
        var texture = Pattern(128, 3);
        var packed = TerrainLayerPacker.PackCompressed([new TerrainLayer { Albedo = texture }], 64);

        var own = CompressedTextures.LoadOrEncode(texture, Format.BC7SrgbBlock, TextureSlot.Albedo);
        Assert.Equal(MipChain.LevelCount(64, 64), packed.Albedo.Levels!.Levels);
        Assert.True(own.Level(1).SequenceEqual(packed.Albedo.Levels.Layer(0, 0)));
        Assert.True(own.Level(own.Levels - 1).SequenceEqual(packed.Albedo.Levels.Layer(packed.Albedo.Levels.Levels - 1, 0)));
        Assert.DoesNotContain(_log.Snapshot(), e => e.Message.Contains("resampled and encoded"));
    }

    [Fact]
    public void OtherSizesResampleAndEncode()
    {
        RequireEncoder();
        var texture = Pattern(48, 4);
        var packed = TerrainLayerPacker.PackCompressed([new TerrainLayer { Albedo = texture }], 64);

        Assert.Equal((64, 64, MipChain.LevelCount(64, 64)), (packed.Albedo.Width, packed.Albedo.Height, packed.Albedo.Levels!.Levels));
        Assert.Contains(_log.Snapshot(), e => e.Level == Log.Level.Warning && e.Message.Contains("48×48") && e.Message.Contains("resampled and encoded"));
    }

    [Fact]
    public void HeightArrayFollowsTodaysPrecedence()
    {
        RequireEncoder();
        var layers = new TerrainLayer?[]
        {
            new() { Albedo = Solid(16, 90, 90, 90, 40), Height = Solid(16, 200, 0, 0, 255) }, // the height's red
            new() { Albedo = Solid(16, 90, 90, 90, 60), Orm = Solid(16, 30, 0, 0, 255) },     // the albedo's alpha
            new() { Albedo = Solid(16, 90, 90, 90, 255), Orm = Solid(16, 90, 0, 0, 255) },    // the ORM's occlusion
            new() { Albedo = Solid(16, 90, 90, 90, 255) },                                     // 128
        };

        var height = TextureCompression.Decode(TerrainLayerPacker.PackCompressed(layers, 16).Height!.Levels!);

        byte[] expected = [200, 60, 90, TerrainLayerPacker.DefaultHeight];
        for (var layer = 0; layer < expected.Length; layer++)
            Assert.InRange(height.Layer(0, layer)[0], expected[layer] - 1, expected[layer] + 1);
    }

    [Fact]
    public void CompressedArraysUseLessThanAThird()
    {
        RequireEncoder();
        var layers = Enumerable.Range(0, 6).Select(i => (TerrainLayer?)new TerrainLayer
        {
            Albedo = Pattern(64, i),
            Normal = Solid(64, 128, 128, 255, 255),
            Orm = Pattern(64, i + 1),
        }).ToArray();

        var packed = TerrainLayerPacker.PackCompressed(layers, 64);

        var compressed = new[] { packed.Albedo, packed.Normal, packed.Orm, packed.Height! }.Sum(a => (long)a.Levels!.ByteCount);
        var rgba8 = 3L * 6 * MipChain.ChainBytes(64, 64);
        Assert.True(compressed * 3 < rgba8, $"{compressed} B compressed against {rgba8} B as RGBA8");
    }

    [Fact]
    public void NoEncoderOrMixedTexturesPackRgba8()
    {
        var compressed = new TerrainSplatMaterial3D { Layers = [new TerrainLayer { Albedo = Pattern(16, 0) }] };
        var mixed = new TerrainSplatMaterial3D
        {
            Layers = [new TerrainLayer { Albedo = Pattern(16, 0), Normal = Solid(16, 128, 128, 255, 255, TextureImportSettings.Default) }],
        };
        var none = new TerrainSplatMaterial3D { Layers = [new TerrainLayer { Albedo = Solid(16, 1, 2, 3, 255, TextureImportSettings.Default) }] };

        Assert.Equal(TextureCompression.IsAvailable, TerrainLayerPacker.UsesCompression(compressed, ctx: null));
        Assert.False(TerrainLayerPacker.UsesCompression(mixed, ctx: null));
        Assert.Contains(_log.Snapshot(), e => e.Message.Contains("stay RGBA8 (one format per array)"));
        Assert.False(TerrainLayerPacker.UsesCompression(none, ctx: null));

        TextureCompression.ForceUnavailable = true;
        Assert.False(TerrainLayerPacker.UsesCompression(compressed, ctx: null));
        var packed = TerrainLayerPacker.Pack(compressed);
        Assert.Null(packed.Height);
        Assert.Null(packed.Albedo.Levels);
    }

    private static Texture2D Solid(int size, byte r, byte g, byte b, byte a, TextureImportSettings settings) => Image(size, (_, _) => (r, g, b, a), settings);
}
