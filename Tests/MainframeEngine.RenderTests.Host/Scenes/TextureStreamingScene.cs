using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// ADR 0302, texture streaming phase 2: two 2048² RGBA8 KTX2 textures whose every level is one flat colour, on 32 m
/// unshaded walls 1.5 m in front of and behind a 90° camera, with <c>textureStreaming</c> on and a 32 MB budget (one of
/// them whole, not both). The camera faces wall A, then turns to wall B at <see cref="TurnFrame"/>. Checks every frame:
/// a streamed texture starts at its tail, its resident level moves one level per swap, and resident plus in-flight bytes
/// stay in the budget. Before the turn A's resident level is its requested one; at the end B's is, and A, its request gone
/// stale, has made room. The capture shows B's finest levels. With <paramref name="walk"/>
/// (<c>texture-streaming-walk</c>, the allocation gate) the camera turns every <see cref="WalkTurnFrames"/> frames, so
/// gains, drops and the reads behind them keep running, with the dev overlay's Textures panel open, a 48 MB budget and,
/// where the encoder runs, a streamed terrain (phase 3: two block-compressed 1024² layers from PNGs through the texture
/// cache) under the camera, whose arrays must stream with no managed pixels and reach the finest layer request.
/// </summary>
public sealed class TextureStreamingScene(HostOptions host, bool walk = false) : RenderTestGame(host)
{
    public const int WalkTurnFrames = 150;
    public const int TurnFrame = 60;
    public const uint EndFrame = 240; // A goes stale 120 frames after the turn; B then fills in
    private const int Size = 2048;
    private int BudgetMB => walk ? 48 : 32;

    private Camera3D _camera = null!;
    private Texture2D _a = null!, _b = null!;
    private int _lastA = -1, _lastB = -1, _lastTerrain = -1;
    private TerrainSplatMaterial3D? _splat;
    private bool _checkedBeforeTurn;

    protected override void LoadScene()
    {
        var folder = Path.Combine(Host.OutputDirectory, "texture-streaming-assets");
        Directory.CreateDirectory(folder);
        _a = Texture2D.FromFile(WriteMips(Path.Combine(folder, "a.ktx2"), warm: true));
        _b = Texture2D.FromFile(WriteMips(Path.Combine(folder, "b.ktx2"), warm: false));

        var scene = new Node3D { Name = nameof(TextureStreamingScene) };
        _camera = new Camera3D { Name = "Camera", Position = Vector3.Zero, Fov = 90f, Near = 0.05f, Far = 100f };
        _camera.LookAt(new Vector3(0, 0, -1));
        scene.AddChild(_camera);
        scene.AddChild(Wall("A", _a, new Vector3(0, 0, -1.5f)));
        scene.AddChild(Wall("B", _b, new Vector3(0, 0, 1.5f)));
        if (walk && TextureCompression.IsAvailable)
        {
            TextureCache.SetDirectory(Path.Combine(folder, "cache"));
            _splat = new TerrainSplatMaterial3D { LayerTextureSize = 1024, Layers = [Layer(folder, 0), Layer(folder, 1)] };
            var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 32);
            data.SetHeightsFrom(static (_, _) => 0f);
            data.PaintSurface(new Vector2(32, 31), 4f, layer: 1); // just in front of the camera
            scene.AddChild(new Terrain3D { Name = "Terrain", Position = new Vector3(-32, -1.5f, -32), Data = data, Material = _splat });
        }

        Show(scene);

        var render = Servers.Render!;
        render.TextureBudgetMB = BudgetMB;
        render.TextureStreaming = true;
        if (walk)
        {
            DevOverlayVisible = true;
            foreach (var panel in DevOverlay!.Panels)
                panel.Expanded = panel.Id == "textures";
        }
    }

    // A 1024² layer from PNGs asking for compression: its own chain is encoded once into the texture cache and streams from there.
    private static TerrainLayer Layer(string folder, int seed)
    {
        Texture2D Png(string map, Func<int, int, (byte, byte, byte)> texel)
        {
            const int size = 1024;
            var rgba = new byte[size * size * 4];
            for (var y = 0; y < size; y++)
                for (var x = 0; x < size; x++)
                {
                    var (r, g, b) = texel(x, y);
                    var i = (y * size + x) * 4;
                    (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]) = (r, g, b, 255);
                }

            var path = Path.Combine(folder, $"layer{seed}-{map}.png");
            MainframeEngine.Png.WriteRgba8(path, size, size, rgba);
            return Texture2D.FromFile(path, new TextureImportSettings { Compression = TextureCompressionMode.Auto });
        }

        return new TerrainLayer
        {
            Name = $"layer {seed}",
            Albedo = Png("albedo", (x, y) => ((byte)(((x >> 5) + (y >> 5) + seed) % 2 == 0 ? 200 : 60), (byte)(90 + seed * 80), 50)),
            Normal = Png("normal", (_, _) => (128, 128, 255)),
            Orm = Png("orm", (x, _) => (255, (byte)(150 + x % 64), 0)),
            TilingMeters = 8f, // 128 texels a metre: finer than the tail at the test's 240-pixel height
        };
    }

    private static MeshInstance3D Wall(string name, Texture2D texture, Vector3 position) => new()
    {
        Name = name,
        Position = position,
        Mesh = new QuadMesh { Size = new Vector2(32f, 32f) },
        MaterialOverride = new StandardMaterial3D { AlbedoTexture = texture, ShadingMode = ShadingMode.Unshaded, CullMode = CullMode.Disabled },
    };

    // Every level one flat colour (a ramp through the palette), so the capture shows which levels are resident.
    private static string WriteMips(string path, bool warm)
    {
        var levels = MipChain.LevelCount(Size, Size);
        var data = new byte[ChainBytes(levels)];
        var offset = 0;
        for (var level = 0; level < levels; level++)
        {
            var s = Math.Max(1, Size >> level);
            var t = level / (float)(levels - 1);
            var (r, g, b) = warm
                ? ((byte)(230 - 150 * t), (byte)(60 + 160 * t), (byte)40)
                : ((byte)40, (byte)(200 - 120 * t), (byte)(60 + 170 * t));
            for (var i = 0; i < s * s; i++, offset += 4)
                (data[offset], data[offset + 1], data[offset + 2], data[offset + 3]) = (r, g, b, 255);
        }

        File.WriteAllBytes(path, Ktx2.Write(new CompressedImage(Format.R8G8B8A8Srgb, Size, Size, 1, levels, data)));
        return path;
    }

    private static int ChainBytes(int levels)
    {
        var bytes = 0;
        for (var level = 0; level < levels; level++)
        {
            var s = Math.Max(1, Size >> level);
            bytes += s * s * 4;
        }

        return bytes;
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        if (walk ? frame % WalkTurnFrames == 0 : frame == TurnFrame)
            _camera.LookAt(new Vector3(0, 0, walk && frame / WalkTurnFrames % 2 == 0 ? -1 : 1));

        var meshes = Servers.Render!.Meshes!;
        var a = meshes.FindTexture(_a, TextureColorSpace.Srgb)?.Streamed;
        var b = meshes.FindTexture(_b, TextureColorSpace.Srgb)?.Streamed;
        if (frame > 3 && (a is null || b is null))
        {
            Fail($"frame {frame}: a texture is not streamed (A {a is not null}, B {b is not null})");
            return;
        }

        Track("A", a, ref _lastA, frame);
        Track("B", b, ref _lastB, frame);
        if (_splat is not null)
            CheckTerrain(meshes, frame);

        // BudgetIsRespected: what is resident, and the images swaps are building, stay inside it.
        var stats = Servers.Render.TextureStreamingStats;
        if (stats.ResidentBytes + stats.InFlightBytes > (ulong)BudgetMB << 20)
            Fail($"frame {frame}: {stats.ResidentBytes} resident + {stats.InFlightBytes} in flight is over the {BudgetMB} MB budget");

        // ResidentMipsFollowTheRequestedLevel: A, faced since the start, is at its request before the turn.
        if (!walk && frame == TurnFrame - 1 && a is not null)
        {
            _checkedBeforeTurn = true;
            if (a.Requested < 0 || a.Requested >= a.TailLevel)
                Fail($"A requested level {a.Requested}: too coarse to stream (tail {a.TailLevel}); the walls are too small");
            else if (a.Resident != a.Requested)
                Fail($"before the turn A is resident from level {a.Resident}, requested {a.Requested}");
        }

        if (!walk && frame == EndFrame && b is not null && a is not null)
        {
            if (!_checkedBeforeTurn)
                Fail("the run ended before the turn");
            if (b.Resident != b.Requested)
                Fail($"at the end B is resident from level {b.Resident}, requested {b.Requested}");
            if (a.Resident == 0)
                Fail("A, stale and over the budget beside B, kept level 0");
        }
    }

    // Phase 3: the arrays stream as one entry, hold no pixels on the CPU and reach the finest layer request before the first turn.
    private void CheckTerrain(MeshRenderer meshes, uint frame)
    {
        var arrays = meshes.FindSplat(_splat!);
        var entry = arrays?.Streamed;
        Track("terrain arrays", entry, ref _lastTerrain, frame);
        if (frame != WalkTurnFrames - 1)
            return;
        if (entry is null)
            Fail("the terrain's arrays are not streamed");
        else if (entry.Requested < 0 || entry.Requested >= entry.TailLevel)
            Fail($"the terrain requested level {entry.Requested}: too coarse to stream (tail {entry.TailLevel})");
        else if (entry.Resident != entry.Requested)
            Fail($"the terrain's arrays are resident from level {entry.Resident}, requested {entry.Requested}");
        if (arrays?.Albedo?.Texture.Layers is not (null or 0) || arrays?.Albedo?.Texture.Pixels.Length is not (null or 0))
            Fail("the streamed terrain arrays hold managed pixels");
    }

    private void Track(string what, StreamedEntry? entry, ref int last, uint frame)
    {
        if (entry is null)
            return;
        // StreamedTextureLoadsItsTailFirst.
        if (last < 0 && entry.Resident != entry.TailLevel)
            Fail($"frame {frame}: {what} first appeared resident from level {entry.Resident}, not its tail {entry.TailLevel}");
        // NoMoreThanOneLevelPerSwap.
        if (last >= 0 && Math.Abs(entry.Resident - last) > 1)
            Fail($"frame {frame}: {what} moved from level {last} to {entry.Resident} in one swap");
        last = entry.Resident;
    }

    protected override void DisposeScene()
    {
        if (_splat is not null)
            TextureCache.ResetDirectory();
    }
}
