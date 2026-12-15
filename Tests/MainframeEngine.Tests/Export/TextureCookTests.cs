using System.Text.Json;
using MainframeEngine.Export;
using MainframeEngine.Tests.Imaging;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Export;

/// <summary>
/// ADR 0301: the export's texture cook writes <c>&lt;image&gt;.&lt;slot&gt;.ktx2</c> for the slots the scenes use and drops
/// the source; the shipped game loads the cooked file, indexes the texture's UID, and re-encodes a slot the cook missed.
/// </summary>
[Collection(nameof(SerialTextureCompression))]
public sealed class TextureCookTests : IDisposable
{
    private readonly string _stage = Directory.CreateTempSubdirectory("mf-cook").FullName;
    private readonly MemoryLogSink _log = new(256);
    private readonly List<string> _lines = [];

    public TextureCookTests()
    {
        TextureCache.SetDirectory(null);
        Log.AddSink(_log);
    }

    public void Dispose()
    {
        Log.RemoveSink(_log);
        TextureCache.ResetDirectory();
        try
        {
            Directory.Delete(_stage, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Asset(string relative) => Path.Combine(_stage, relative);

    private void WriteImage(string relative, string compression, string uid)
    {
        var path = Asset(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var rgba = new byte[32 * 32 * 4];
        for (var i = 0; i < rgba.Length; i++)
            rgba[i] = (byte)(i % 4 == 3 ? 255 : i * 5 % 256);
        Png.WriteRgba8(path, 32, 32, rgba);
        var settings = new TextureImportSettings { Compression = Enum.Parse<TextureCompressionMode>(compression, ignoreCase: true) };
        var meta = new AssetMeta { Format = AssetMeta.CurrentFormat, Uid = uid, Importer = TextureImportSettings.ImporterName, Settings = settings.ToMetaSettings() };
        File.WriteAllBytes(path + FileExtensions.Meta, JsonSerializer.SerializeToUtf8Bytes(meta, AssetJsonContext.Default.AssetMeta));
    }

    private void WriteScene()
    {
        File.WriteAllText(Asset("Assets/Scenes/main.mfscene"), """
            {
              "format": 2,
              "uid": "scn_000000000001",
              "resources": {
                "Texture2D_a": { "ref": "tex_000000000001", "path": "Assets/Textures/rock.png" },
                "Texture2D_n": { "ref": "tex_000000000002", "path": "Assets/Textures/rock_normal.png" },
                "StandardMaterial3D_m": {
                  "type": "StandardMaterial3D",
                  "props": { "AlbedoTexture": { "res": "Texture2D_a" }, "NormalTexture": { "res": "Texture2D_n" } }
                }
              },
              "nodes": [ { "name": "main", "type": "Node3D" } ]
            }
            """);
    }

    [Fact]
    public void CooksCompressedTexturesAndDropsSources()
    {
        Assert.SkipUnless(TextureCompression.IsAvailable, $"mfbcn is not available here: {TextureCompression.Problem}");
        WriteImage("Assets/Textures/rock.png", "auto", "tex_000000000001");
        WriteImage("Assets/Textures/rock_normal.png", "auto", "tex_000000000002");
        WriteImage("Assets/Textures/loose.png", "bc7", "tex_000000000003"); // named by no scene: the albedo slot
        WriteImage("Assets/Textures/ui.png", "none", "tex_000000000004");
        Directory.CreateDirectory(Asset("Assets/Scenes"));
        WriteScene();

        Assert.Equal(3, TextureCook.Run(_stage, project: null, _lines.Add));

        Assert.True(File.Exists(Asset("Assets/Textures/rock.png.albedo.ktx2")));
        Assert.True(File.Exists(Asset("Assets/Textures/rock_normal.png.normal.ktx2")));
        Assert.True(File.Exists(Asset("Assets/Textures/loose.png.albedo.ktx2")));
        Assert.False(File.Exists(Asset("Assets/Textures/rock.png")));
        Assert.False(File.Exists(Asset("Assets/Textures/rock_normal.png.albedo.ktx2")));
        Assert.True(File.Exists(Asset("Assets/Textures/rock.png.mfmeta")));
        Assert.True(File.Exists(Asset("Assets/Textures/ui.png")));
        Assert.Equal(Format.BC5UnormBlock, Ktx2.Read(File.ReadAllBytes(Asset("Assets/Textures/rock_normal.png.normal.ktx2")), "normal").Format);

        // The shipped game: the UID still finds the texture, which loads its cooked file without encoding.
        var database = new AssetDatabase(_stage);
        database.Scan();
        Assert.Equal("Assets/Textures/rock.png", database.GetPath("tex_000000000001"));
        Assert.True(Texture2D.IsCookedSource(Asset("Assets/Textures/rock.png"))); // loaders accept it (ResourceLoader, models)
        Assert.False(Texture2D.IsCookedSource(Asset("Assets/Textures/ui.png"))); // still there
        var texture = Texture2D.FromFile(Asset("Assets/Textures/rock.png"), new TextureImportSettings { Compression = TextureCompressionMode.Auto });
        Assert.Equal((32, 32), (texture.Width, texture.Height));
        var before = TextureCompression.EncodeCount;
        var levels = CompressedTextures.Levels(texture, TextureSlot.Albedo, TextureColorSpace.Srgb, ctx: null);
        Assert.Equal(Format.BC7SrgbBlock, levels!.Format);
        Assert.Equal(before, TextureCompression.EncodeCount);
    }

    [Fact]
    public void MissingCookedSlotReencodesWithAWarning()
    {
        Assert.SkipUnless(TextureCompression.IsAvailable, $"mfbcn is not available here: {TextureCompression.Problem}");
        WriteImage("Assets/Textures/rock.png", "auto", "tex_000000000001");
        TextureCook.Run(_stage, project: null, _lines.Add); // no scene: the albedo slot only

        var texture = Texture2D.FromFile(Asset("Assets/Textures/rock.png"), new TextureImportSettings { Compression = TextureCompressionMode.Auto });
        var before = TextureCompression.EncodeCount;
        var levels = CompressedTextures.Levels(texture, TextureSlot.Normal, TextureColorSpace.Linear, ctx: null);

        Assert.Equal(Format.BC5UnormBlock, levels!.Format);
        Assert.Equal(before + 1, TextureCompression.EncodeCount);
        Assert.Contains(_log.Snapshot(), e => e.Level == Log.Level.Warning && e.Message.Contains("no cooked file for the normal slot"));
    }

    [Fact]
    public void ATextureASpriteAlsoDrawsKeepsItsSource()
    {
        Assert.SkipUnless(TextureCompression.IsAvailable, $"mfbcn is not available here: {TextureCompression.Problem}");
        WriteImage("Assets/Textures/rock.png", "auto", "tex_000000000001");
        Directory.CreateDirectory(Asset("Assets/Scenes"));
        File.WriteAllText(Asset("Assets/Scenes/both.mfscene"), """
            {
              "format": 2,
              "resources": {
                "Texture2D_a": { "ref": "tex_000000000001", "path": "Assets/Textures/rock.png" },
                "StandardMaterial3D_m": { "type": "StandardMaterial3D", "props": { "AlbedoTexture": { "res": "Texture2D_a" } } }
              },
              "nodes": [ { "name": "main", "type": "Node2D" },
                         { "name": "Sprite", "parent": ".", "type": "Sprite2D", "props": { "Texture": { "res": "Texture2D_a" } } } ]
            }
            """);

        Assert.Equal(1, TextureCook.Run(_stage, project: null, _lines.Add));

        Assert.True(File.Exists(Asset("Assets/Textures/rock.png.albedo.ktx2")));
        Assert.True(File.Exists(Asset("Assets/Textures/rock.png"))); // the sprite draws exact pixels
        Assert.False(File.Exists(Asset("Assets/Textures/rock.png.canvas.ktx2")));
    }

    [Theory]
    [InlineData("AlbedoTexture", TextureSlot.Albedo)]
    [InlineData("Texture", TextureSlot.Albedo)]
    [InlineData("NormalTexture", TextureSlot.Normal)]
    [InlineData("Normal", TextureSlot.Normal)]
    [InlineData("OrmTexture", TextureSlot.Data)]
    [InlineData("Height", TextureSlot.Data)]
    public void PropertiesNameTheirSlot(string property, TextureSlot slot) => Assert.Equal(slot, TextureCook.SlotOf(property));

    [Fact]
    public void WithoutAnEncoderTheSourcesShip()
    {
        WriteImage("Assets/Textures/rock.png", "auto", "tex_000000000001");
        TextureCompression.ForceUnavailable = true;
        try
        {
            Assert.Equal(0, TextureCook.Run(_stage, project: null, _lines.Add));
        }
        finally
        {
            TextureCompression.ForceUnavailable = false;
        }

        Assert.True(File.Exists(Asset("Assets/Textures/rock.png")));
        Assert.Contains(_lines, l => l.Contains("Texture cook skipped"));
    }
}
