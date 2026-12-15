using System.Text.Json;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Imaging;

[CollectionDefinition(nameof(SerialTextureCompression), DisableParallelization = true)]
public sealed class SerialTextureCompression;

/// <summary>
/// ADR 0301: the <c>mfbcn</c> encoder and decoder, the <c>.mfmeta</c> <c>compression</c> setting, the per-machine cache and
/// encoding on workers during scene loads. Encoder tests skip where the native library has no binary yet.
/// </summary>
[Collection(nameof(SerialTextureCompression))]
public sealed class TextureCompressionTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mf-bcn").FullName;
    private readonly MemoryLogSink _log = new(256);

    public TextureCompressionTests()
    {
        TextureCache.SetDirectory(Path.Combine(_folder, "cache"));
        Log.AddSink(_log);
    }

    public void Dispose()
    {
        Log.RemoveSink(_log);
        TextureCache.ResetDirectory();
        TextureCompression.ForceUnavailable = false;
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static void RequireEncoder() =>
        Assert.SkipUnless(TextureCompression.IsAvailable, $"mfbcn is not available here: {TextureCompression.Problem}");

    // A smooth image with some detail: block compression keeps it well above 35 dB.
    private static byte[] Pattern(int width, int height, bool cutout = false)
    {
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var i = (y * width + x) * 4;
                rgba[i] = (byte)(x * 255 / Math.Max(1, width - 1));
                rgba[i + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
                rgba[i + 2] = (byte)(128 + 100 * MathF.Sin(x * 0.2f) * MathF.Cos(y * 0.15f));
                rgba[i + 3] = cutout ? (byte)((x / 3 + y / 5) % 3 == 0 ? 255 : 30) : (byte)255;
            }

        return rgba;
    }

    private static double Psnr(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++)
        {
            double d = a[i] - b[i];
            sum += d * d;
        }

        var mse = sum / a.Length;
        return mse == 0 ? 99 : 10 * Math.Log10(255.0 * 255.0 / mse);
    }

    private string WritePng(string name, int width, int height)
    {
        var path = Path.Combine(_folder, name);
        Png.WriteRgba8(path, width, height, Pattern(width, height));
        return path;
    }

    [Fact]
    public void Bc7HasAFullChainBuiltBeforeEncoding()
    {
        RequireEncoder();
        var rgba = Pattern(64, 32);
        var image = TextureCompression.Encode(rgba, 64, 32, Format.BC7SrgbBlock, mipmaps: true);

        Assert.Equal(Format.BC7SrgbBlock, image.Format);
        Assert.Equal(MipChain.LevelCount(64, 32), image.Levels);
        Assert.Equal(16 * 8 * 16, image.Level(0).Length);
        Assert.Equal(16, image.Level(image.Levels - 1).Length); // 1×1 is one block
        var (decoded, w, h) = TextureCompression.DecodeTopLevel(image);
        Assert.Equal((64, 32), (w, h));
        Assert.True(Psnr(rgba, decoded) > 35, $"PSNR {Psnr(rgba, decoded):F1} dB");
    }

    [Theory]
    [InlineData(30, 18)]
    [InlineData(5, 3)]
    [InlineData(1, 1)]
    public void EncodesSizesThatAreNotMultiplesOfFour(int width, int height)
    {
        RequireEncoder();
        var rgba = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var grey = (byte)((i % width + i / width) * 255 / (width + height));
            (rgba[i * 4], rgba[i * 4 + 1], rgba[i * 4 + 2], rgba[i * 4 + 3]) = (grey, grey, grey, 255);
        }

        foreach (var format in new[] { Format.BC7UnormBlock, Format.BC5UnormBlock, Format.BC4UnormBlock, Format.BC1RgbaUnormBlock })
        {
            var image = TextureCompression.Encode(rgba, width, height, format, mipmaps: true);
            Assert.Equal((width, height), (image.Width, image.Height));
            Assert.Equal((int)FormatInfo.LevelBytes(format, (uint)width, (uint)height), image.Level(0).Length);
            var (decoded, w, h) = TextureCompression.DecodeTopLevel(image);
            Assert.Equal(width * height * 4, decoded.Length);
            Assert.Equal((width, height), (w, h));
            // The red channel survives every format (a grey ramp: BC1 holds one colour line per block).
            for (var i = 0; i < decoded.Length; i += 4)
                Assert.True(Math.Abs(decoded[i] - rgba[i]) <= 24, $"{format} texel {i / 4}: {decoded[i]} vs {rgba[i]}");
        }
    }

    [Fact]
    public void CoverageMipsSurviveEncoding()
    {
        RequireEncoder();
        const float cutoff = 0.5f;
        var rgba = Pattern(64, 64, cutout: true);
        var image = TextureCompression.Encode(rgba, 64, 64, Format.BC7SrgbBlock, mipmaps: true, coverageCutoff: cutoff);
        var decoded = TextureCompression.Decode(image);
        var chain = new CompressedImage(Format.R8G8B8A8Srgb, 64, 64, 1, image.Levels, MipChain.Build(rgba, 64, 64, srgb: true, cutoff));
        for (var level = 0; level < 5; level++)
        {
            var expected = MipChain.Coverage(chain.Level(level), cutoff);
            var actual = MipChain.Coverage(decoded.Level(level), cutoff);
            Assert.True(Math.Abs(actual - expected) <= 0.05f, $"level {level}: coverage {actual} after encoding, {expected} before");
        }
    }

    [Theory]
    [InlineData(TextureCompressionMode.Auto, TextureSlot.Albedo, Format.BC7SrgbBlock)]
    [InlineData(TextureCompressionMode.Auto, TextureSlot.Normal, Format.BC5UnormBlock)]
    [InlineData(TextureCompressionMode.Auto, TextureSlot.Data, Format.BC7UnormBlock)]
    [InlineData(TextureCompressionMode.Bc7, TextureSlot.Normal, Format.BC7UnormBlock)]
    [InlineData(TextureCompressionMode.Bc5, TextureSlot.Data, Format.BC5UnormBlock)]
    [InlineData(TextureCompressionMode.Bc4, TextureSlot.Data, Format.BC4UnormBlock)]
    public void AutoResolvesBySlot(TextureCompressionMode mode, TextureSlot slot, Format expected)
    {
        var settings = new TextureImportSettings { Compression = mode };
        Assert.Equal(expected, settings.ResolveFormat(slot, out var problem));
        Assert.Null(problem);
    }

    [Theory]
    [InlineData(TextureCompressionMode.Bc5, TextureSlot.Albedo)]
    [InlineData(TextureCompressionMode.Bc4, TextureSlot.Normal)]
    public void FormatsThatCannotHoldTheSlotStayRgba8WithAReason(TextureCompressionMode mode, TextureSlot slot)
    {
        var settings = new TextureImportSettings { Compression = mode };
        Assert.Null(settings.ResolveFormat(slot, out var problem));
        Assert.Contains("does not hold", problem);
    }

    [Fact]
    public void AutoLeavesCanvasAndUiUncompressed()
    {
        foreach (var mode in Enum.GetValues<TextureCompressionMode>())
        {
            Assert.Null(new TextureImportSettings { Compression = mode }.ResolveFormat(TextureSlot.Canvas, out var problem));
            Assert.Null(problem);
        }
    }

    [Fact]
    public void CompressionRoundTripsThroughTheMetaAndAnInvalidValueWarns()
    {
        var settings = new TextureImportSettings { Compression = TextureCompressionMode.Bc5 };
        var meta = new AssetMeta { Settings = settings.ToMetaSettings() };
        Assert.Equal(TextureCompressionMode.Bc5, TextureImportSettings.FromMeta(meta).Compression);

        var bad = new AssetMeta { Settings = new() { ["compression"] = JsonSerializer.SerializeToElement("astc") } };
        Assert.Equal(TextureCompressionMode.None, TextureImportSettings.FromMeta(bad, "rock.png").Compression);
        Assert.Contains(_log.Snapshot(), e => e.Level == Log.Level.Warning && e.Message.Contains("'compression'"));
    }

    [Fact]
    public void MissingEncoderKeepsRgba8()
    {
        var texture = Texture2D.FromFile(WritePng("missing.png", 16, 16), new TextureImportSettings { Compression = TextureCompressionMode.Bc7 });
        TextureCompression.ForceUnavailable = true;

        Assert.False(TextureCompression.IsAvailable);
        Assert.Null(CompressedTextures.EncodeFormat(texture, TextureSlot.Albedo, ctx: null));
        Assert.Null(CompressedTextures.Levels(texture, TextureSlot.Albedo, TextureColorSpace.Srgb, ctx: null));
        Assert.Throws<InvalidOperationException>(() => TextureCompression.Encode(new byte[64], 4, 4, Format.BC7UnormBlock, mipmaps: false));
    }

    [Fact]
    public void DecodePixelsOfAKtx2Texture()
    {
        RequireEncoder();
        var rgba = Pattern(32, 16);
        var path = Path.Combine(_folder, "stored.ktx2");
        File.WriteAllBytes(path, Ktx2.Write(TextureCompression.Encode(rgba, 32, 16, Format.BC7UnormBlock, mipmaps: true)));

        var texture = Texture2D.FromFile(path);
        Assert.True(texture.IsKtx2);
        Assert.Equal((32, 16), (texture.Width, texture.Height));
        var (decoded, w, h) = texture.DecodePixels();
        Assert.Equal((32, 16), (w, h));
        Assert.True(Psnr(rgba, decoded) > 35);
    }

    [Fact]
    public void TheCacheHitsMissesAndInvalidates()
    {
        RequireEncoder();
        var path = WritePng("cached.png", 32, 32);
        var settings = new TextureImportSettings { Compression = TextureCompressionMode.Bc7 };
        var before = TextureCompression.EncodeCount;

        var first = CompressedTextures.LoadOrEncode(Texture2D.FromFile(path, settings), Format.BC7SrgbBlock, TextureSlot.Albedo);
        Assert.Equal(before + 1, TextureCompression.EncodeCount);
        var second = CompressedTextures.LoadOrEncode(Texture2D.FromFile(path, settings), Format.BC7SrgbBlock, TextureSlot.Albedo);
        Assert.Equal(before + 1, TextureCompression.EncodeCount); // read from the cache
        Assert.Equal(first.Data, second.Data);

        // Another slot, other settings or a changed file are other entries.
        CompressedTextures.LoadOrEncode(Texture2D.FromFile(path, settings), Format.BC5UnormBlock, TextureSlot.Normal);
        Assert.Equal(before + 2, TextureCompression.EncodeCount);
        CompressedTextures.LoadOrEncode(Texture2D.FromFile(path, settings with { Mipmaps = false }), Format.BC7SrgbBlock, TextureSlot.Albedo);
        Assert.Equal(before + 3, TextureCompression.EncodeCount);
        Png.WriteRgba8(path, 32, 32, Pattern(32, 32, cutout: true));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        CompressedTextures.LoadOrEncode(Texture2D.FromFile(path, settings), Format.BC7SrgbBlock, TextureSlot.Albedo);
        Assert.Equal(before + 4, TextureCompression.EncodeCount);
    }

    [Fact]
    public void ACorruptCacheEntryIsAMiss()
    {
        RequireEncoder();
        var path = WritePng("corrupt.png", 16, 16);
        var texture = Texture2D.FromFile(path, new TextureImportSettings { Compression = TextureCompressionMode.Bc7 });
        CompressedTextures.LoadOrEncode(texture, Format.BC7SrgbBlock, TextureSlot.Albedo);
        var key = TextureCache.Key(texture, Format.BC7SrgbBlock, TextureSlot.Albedo)!;
        File.WriteAllBytes(Path.Combine(TextureCache.Directory!, key), [1, 2, 3]);

        var before = TextureCompression.EncodeCount;
        var image = CompressedTextures.LoadOrEncode(texture, Format.BC7SrgbBlock, TextureSlot.Albedo);
        Assert.Equal(before + 1, TextureCompression.EncodeCount);
        Assert.Equal(Format.BC7SrgbBlock, image.Format);
        Assert.Contains(_log.Snapshot(), e => e.Level == Log.Level.Warning && e.Message.Contains("Ignoring the texture cache entry"));
    }

    [Fact]
    public async Task EncodingRunsOnWorkersDuringLoads()
    {
        RequireEncoder();
        var path = WritePng("late.png", 64, 64);
        var texture = Texture2D.FromFile(path, new TextureImportSettings { Compression = TextureCompressionMode.Auto });
        using var prefetch = ImagePrefetch.Begin();
        prefetch.AcceptLateTextures();

        // The first upload attempt queues the encode and waits for a later frame; the encode runs off this thread.
        Assert.True(ImagePrefetch.DeferEncode(texture, TextureSlot.Albedo, Format.BC7SrgbBlock));
        while (ImagePrefetch.DeferEncode(texture, TextureSlot.Albedo, Format.BC7SrgbBlock))
            await Task.Delay(5, TestContext.Current.CancellationToken);

        Assert.True(ImagePrefetch.TryGetEncoded(texture, Format.BC7SrgbBlock, out var levels));
        Assert.Equal(Format.BC7SrgbBlock, levels.Format);
        Assert.Equal(MipChain.LevelCount(64, 64), levels.Levels);
    }
}
