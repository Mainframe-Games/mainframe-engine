using MainframeEngine.Tests.Imaging;

namespace MainframeEngine.Tests.Terrain;

/// <summary>
/// ADR 0302, texture streaming phase 3: the KTX2 sources of streamed terrain layer arrays. A layer texture that is a square
/// of size × 2ᵏ streams from its own chain from level k; other sizes and every height are encoded once into the texture
/// cache; missing textures are one repeated block. Up to 8192 per layer with streaming; whole packs stop at 4096.
/// </summary>
[Collection(nameof(SerialTextureCompression))]
public sealed class StreamedTerrainLayerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mf-terrain-stream").FullName;

    public StreamedTerrainLayerTests() => TextureCache.SetDirectory(Path.Combine(_folder, "cache"));

    public void Dispose()
    {
        TextureCache.ResetDirectory();
        Directory.Delete(_folder, recursive: true);
    }

    private static void RequireEncoder() =>
        Assert.SkipUnless(TextureCompression.IsAvailable, $"mfbcn is not available here: {TextureCompression.Problem}");

    private static byte[] Pattern(int size, int seed)
    {
        var rgba = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = ((byte)(i % size * 255 / size), (byte)(i / size + seed * 40), (byte)(seed * 60), 255);
        return rgba;
    }

    private Texture2D Png(string name, int size, int seed)
    {
        var path = Path.Combine(_folder, name);
        MainframeEngine.Png.WriteRgba8(path, size, size, Pattern(size, seed));
        return Texture2D.FromFile(path, new TextureImportSettings { Compression = TextureCompressionMode.Auto });
    }

    [Fact]
    public void LayerTextureSizeAllows8192AndWholePacksStopAt4096()
    {
        var material = new TerrainSplatMaterial3D { LayerTextureSize = 9000 };
        Assert.Equal(8192, material.LayerTextureSize);
        Assert.Equal(TerrainLayerPacker.MaxWholeSize, TerrainLayerPacker.WholeSize(material));
        material.LayerTextureSize = 2048;
        Assert.Equal(2048, TerrainLayerPacker.WholeSize(material));
    }

    [Fact]
    public void LayersStreamFromTheirOwnChainOrOneCachedEncode()
    {
        RequireEncoder();
        const int size = 64;
        var ktx2 = Path.Combine(_folder, "albedo.ktx2");
        File.WriteAllBytes(ktx2, Ktx2.Write(TextureCompression.Encode(Pattern(128, 0), 128, 128, TerrainLayerPacker.AlbedoFormat, mipmaps: true)));
        var layers = new TerrainLayer?[]
        {
            new() { Albedo = Texture2D.FromFile(ktx2), Normal = Png("normal.png", 48, 1) },
            null,
        };

        var sources = TerrainLayerPacker.PrepareStreamed(layers, size);

        Assert.NotNull(sources);
        var (albedo, normal, orm, height) = (sources.Maps[0][0], sources.Maps[1][0], sources.Maps[2][0], sources.Maps[3][0]);
        Assert.Equal((ktx2, 1), (albedo.Path, albedo.Skip)); // 128² = 64² × 2: its own chain from level 1, nothing encoded
        Assert.Null(orm.Path); // no texture: one block
        Assert.Equal(16, orm.Solid!.Length);
        Assert.All(sources.Maps, map => Assert.Null(map[1].Path)); // the empty layer
        foreach (var (layer, format) in new[] { (normal, TerrainLayerPacker.NormalFormat), (height, TerrainLayerPacker.HeightFormat) })
        {
            // 48² is not 64² × 2ᵏ, and heights are always encoded: a cache entry at the array's size.
            Assert.StartsWith(TextureCache.Directory!, layer.Path);
            var header = TerrainLayerPacker.ReadKtx2Header(layer.Path!)!;
            Assert.Equal((format, size, MipChain.LevelCount(size, size)), (header.Format, header.Width, header.Levels.Length));
        }

        // A second preparation (the next run) finds the entries: the same files, not encoded again.
        var written = File.GetLastWriteTimeUtc(normal.Path!);
        var again = TerrainLayerPacker.PrepareStreamed(layers, size)!;
        Assert.Equal(normal.Path, again.Maps[1][0].Path);
        Assert.Equal(written, File.GetLastWriteTimeUtc(normal.Path!));
    }

    [Fact]
    public void WithoutATextureCacheEncodedLayersCannotStream()
    {
        RequireEncoder();
        TextureCache.SetDirectory(null);
        Assert.Null(TerrainLayerPacker.PrepareStreamed([new TerrainLayer { Albedo = Png("albedo.png", 48, 0) }], 64));
    }
}
