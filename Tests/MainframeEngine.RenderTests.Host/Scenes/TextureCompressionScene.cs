using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// ADR 0301: block-compressed textures. Five boxes under a sun: a PNG albedo with <c>compression: bc7</c>, a box whose normal
/// map (BC5) and ORM map (BC7 UNORM) ask for <c>auto</c>, a BC7 KTX2 albedo loaded as stored, and a one-level KTX2 on a
/// material with mipmaps (a warning, one level). Checks each texture's GPU format and mip count. With
/// <paramref name="decode"/> (<c>texture-compression-decode</c>) the device "lacks" BC7: the KTX2 is decoded to RGBA8 on the
/// CPU and the PNGs stay RGBA8. Where <c>mfbcn</c> has no binary the PNGs stay RGBA8 and the KTX2 files are still read.
/// </summary>
public sealed class TextureCompressionScene(HostOptions host, bool decode = false) : RenderTestGame(host)
{
    private const uint CheckFrame = 4;
    private const int Size = 128;

    private readonly MemoryLogSink _log = new(512);
    private string _folder = null!;
    private Texture2D _albedo = null!, _normal = null!, _orm = null!, _stored = null!, _single = null!;

    protected override void LoadScene()
    {
        Log.AddSink(_log);
        _folder = Path.Combine(Host.OutputDirectory, "texture-compression-assets");
        Directory.CreateDirectory(_folder);
        TextureCache.SetDirectory(Path.Combine(_folder, "cache"));
        if (decode)
        {
            VulkanRenderer.ForcedUnsupportedFormats.Add(Format.BC7SrgbBlock);
            VulkanRenderer.ForcedUnsupportedFormats.Add(Format.BC7UnormBlock);
        }

        var bc7 = new TextureImportSettings { Compression = TextureCompressionMode.Bc7 };
        var auto = new TextureImportSettings { Compression = TextureCompressionMode.Auto };
        _albedo = Texture2D.FromFile(WritePng("tiles.png", Tiles()), bc7);
        _normal = Texture2D.FromFile(WritePng("bumps.png", Bumps()), auto);
        _orm = Texture2D.FromFile(WritePng("orm.png", Orm()), auto);
        _stored = Texture2D.FromFile(WriteKtx2("stored.ktx2", Rings(), mipmaps: true));
        _single = Texture2D.FromFile(WriteKtx2("single.ktx2", Rings(), mipmaps: false));

        var scene = new Node3D { Name = nameof(TextureCompressionScene) };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0, 3f, 8.5f) };
        camera.LookAt(new Vector3(0, 0.4f, 0));
        scene.AddChild(camera);
        scene.AddChild(new WorldEnvironment { Name = "Environment", Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        var sun = new DirectionalLight3D { Name = "Sun", Position = new Vector3(0, 8, 0), Energy = 1.2f };
        sun.LookAt(sun.Position + Vector3.Normalize(new Vector3(-0.5f, -0.8f, -0.4f)));
        scene.AddChild(sun);
        scene.AddChild(new MeshInstance3D
        {
            Name = "Floor",
            Mesh = new PlaneMesh { Size = new Vector2(14, 8) },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.FromArgb(255, 110, 110, 110) },
        });

        var box = new BoxMesh { Size = new Vector3(1.2f, 1.2f, 1.2f) };
        Material[] materials =
        [
            new StandardMaterial3D { AlbedoTexture = _albedo },
            new StandardMaterial3D { AlbedoColor = System.Drawing.Color.FromArgb(255, 200, 170, 140), NormalTexture = _normal, OrmTexture = _orm },
            new StandardMaterial3D { AlbedoTexture = _stored },
            new StandardMaterial3D { AlbedoTexture = _single },
        ];
        for (var i = 0; i < materials.Length; i++)
        {
            scene.AddChild(new MeshInstance3D
            {
                Name = $"Box{i}",
                Position = new Vector3(-3f + i * 2f, 0.6f, 0),
                RotationDegrees = new Vector3(0, 30, 0),
                Mesh = box,
                MaterialOverride = materials[i],
            });
        }

        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount != CheckFrame)
            return;
        var meshes = Servers.Render!.Meshes!;
        var encoder = TextureCompression.IsAvailable;
        var full = (uint)MipChain.LevelCount(Size, Size);

        Expect("the bc7 PNG albedo", meshes.FindTexture(_albedo, TextureSlot.Albedo),
            encoder && !decode ? Format.BC7SrgbBlock : Format.R8G8B8A8Srgb, full);
        Expect("the auto normal map", meshes.FindTexture(_normal, TextureSlot.Normal),
            encoder ? Format.BC5UnormBlock : Format.R8G8B8A8Unorm, full);
        Expect("the auto ORM map", meshes.FindTexture(_orm, TextureSlot.Data),
            encoder && !decode ? Format.BC7UnormBlock : Format.R8G8B8A8Unorm, full);
        // Without the encoder the KTX2 files were written RGBA8 (WriteKtx2), so nothing is decoded either.
        Expect("the BC7 KTX2 albedo", meshes.FindTexture(_stored, TextureSlot.Albedo),
            encoder && !decode ? Format.BC7SrgbBlock : Format.R8G8B8A8Srgb, full);
        Expect("the one-level KTX2", meshes.FindTexture(_single, TextureSlot.Albedo),
            encoder && !decode ? Format.BC7SrgbBlock : Format.R8G8B8A8Srgb, 1);

        var messages = _log.Snapshot().Select(e => e.Message).ToArray();
        if (!messages.Any(m => m.Contains("block formats cannot generate mips", StringComparison.Ordinal)))
            Fail("no warning that the one-level KTX2 keeps one level");
        if (decode && encoder && !messages.Any(m => m.Contains("decoded to RGBA8 on the CPU", StringComparison.Ordinal)))
            Fail("no warning that BC7 is decoded on the CPU");
    }

    private void Expect(string what, GpuTexture? gpu, Format format, uint levels)
    {
        if (gpu is null)
            Fail($"{what} was not uploaded");
        else if (gpu.Image.Description.Format != format || gpu.Image.MipLevels != levels)
            Fail($"{what} is {gpu.Image.Description.Format} with {gpu.Image.MipLevels} levels, not {format} with {levels}");
    }

    protected override void DisposeScene()
    {
        Log.RemoveSink(_log);
        VulkanRenderer.ForcedUnsupportedFormats.Clear();
        TextureCache.ResetDirectory();
    }

    private string WritePng(string name, byte[] rgba)
    {
        var path = Path.Combine(_folder, name);
        Png.WriteRgba8(path, Size, Size, rgba);
        return path;
    }

    private string WriteKtx2(string name, byte[] rgba, bool mipmaps)
    {
        var path = Path.Combine(_folder, name);
        // Without the encoder, the KTX2 files are written uncompressed (RGBA8 KTX2 is read as stored too).
        var image = TextureCompression.IsAvailable
            ? TextureCompression.Encode(rgba, Size, Size, Format.BC7SrgbBlock, mipmaps)
            : new CompressedImage(Format.R8G8B8A8Srgb, Size, Size, 1, mipmaps ? MipChain.LevelCount(Size, Size) : 1,
                mipmaps ? MipChain.Build(rgba, Size, Size, srgb: true) : rgba);
        File.WriteAllBytes(path, Ktx2.Write(image));
        return path;
    }

    private static byte[] Image(Func<int, int, (byte R, byte G, byte B)> texel)
    {
        var rgba = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var (r, g, b) = texel(x, y);
                var i = (y * Size + x) * 4;
                (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
            }

        return rgba;
    }

    // Brick-like tiles with mortar lines and a colour gradient.
    private static byte[] Tiles() => Image((x, y) =>
    {
        var mortar = y % 32 < 3 || (x + (y / 32 % 2) * 16) % 32 < 3;
        return mortar ? ((byte)200, (byte)195, (byte)185) : ((byte)(150 + x / 3), (byte)(60 + y / 4), (byte)45);
    });

    // A grid of hemispherical bumps, tangent-space normals.
    private static byte[] Bumps() => Image((x, y) =>
    {
        float u = (x % 32 - 15.5f) / 14f, v = (y % 32 - 15.5f) / 14f;
        var d = u * u + v * v;
        var n = d < 1f ? new Vector3(u, -v, MathF.Sqrt(1f - d)) : Vector3.UnitZ;
        return ((byte)(n.X * 127.5f + 127.5f), (byte)(n.Y * 127.5f + 127.5f), (byte)(n.Z * 127.5f + 127.5f));
    });

    // Occlusion 1, roughness in stripes, metallic in a checker.
    private static byte[] Orm() => Image((x, y) =>
        (255, (byte)(x / 16 % 2 == 0 ? 60 : 220), (byte)((x / 32 + y / 32) % 2 == 0 ? 0 : 255)));

    // Concentric colour rings.
    private static byte[] Rings() => Image((x, y) =>
    {
        var r = MathF.Sqrt((x - 64f) * (x - 64f) + (y - 64f) * (y - 64f));
        var band = (int)(r / 8) % 3;
        return band switch { 0 => ((byte)230, (byte)70, (byte)60), 1 => ((byte)60, (byte)180, (byte)90), _ => ((byte)70, (byte)90, (byte)220) };
    });
}
