using System.Diagnostics;
using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// ADR 0302 phase 3 measurement (not a gate): a 512 m terrain with four 8192² layers (BC7 albedo and ORM, BC5 normal,
/// as KTX2 files of synthetic blocks: no 8K encode, only the BC4 heights are encoded, once, into a cache in the temp
/// folder), walked in first person at 1.4 m/s (fixed 1/60 s a frame) under <c>textureStreaming</c> and the default
/// 1024 MB budget. Logs <c>[TS8K]</c> lines: the arrays' full and resident sizes, the bias, frames until the requests are
/// met and frame times. <c>MainframeEngine.RenderTests.Host texture-streaming-8k --out dir --frames 1200 --size 1920x1080</c>.
/// </summary>
public sealed class TextureStreaming8kScene(HostOptions host) : RenderTestGame(host)
{
    private const int Size = 8192;
    private const int LayerCount = 4;

    private Camera3D _camera = null!;
    private TerrainSplatMaterial3D _splat = null!;
    private readonly Stopwatch _clock = new();
    private readonly List<double> _frameMs = new(4096);
    private uint _settledFrame;

    protected override void LoadScene()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mf-texture-streaming-8k");
        Directory.CreateDirectory(folder);
        TextureCache.SetDirectory(Path.Combine(folder, "cache"));
        var layers = new TerrainLayer[LayerCount];
        for (var i = 0; i < LayerCount; i++)
        {
            layers[i] = new TerrainLayer
            {
                Name = $"layer {i}",
                Albedo = Texture2D.FromFile(Blocks(folder, $"albedo{i}", Format.BC7SrgbBlock, i)),
                Normal = Texture2D.FromFile(Blocks(folder, $"normal{i}", Format.BC5UnormBlock, i)),
                Orm = Texture2D.FromFile(Blocks(folder, $"orm{i}", Format.BC7UnormBlock, i + 7)),
                TilingMeters = 4f,
            };
        }

        _splat = new TerrainSplatMaterial3D { LayerTextureSize = Size, Layers = layers };
        var data = TerrainData.Create(TerrainProfile.Realistic, 512, 1f, 32);
        data.SetHeightsFrom(static (x, z) => 2f * MathF.Sin(x * 0.02f) * MathF.Cos(z * 0.017f));
        for (var i = 1; i < LayerCount; i++)
            for (var z = 0; z < 512; z += 24)
                data.PaintSurface(new Vector2(256 + (i - 2) * 6, z), 5f, layer: i); // three strips along the walk

        var scene = new Node3D { Name = nameof(TextureStreaming8kScene) };
        _camera = new Camera3D { Name = "Camera", Fov = 70f, Near = 0.05f, Far = 800f };
        scene.AddChild(_camera);
        scene.AddChild(new WorldEnvironment { Name = "Environment", Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        var sun = new DirectionalLight3D { Name = "Sun" };
        sun.LookAt(Vector3.Normalize(new Vector3(0.4f, -0.7f, -0.5f)));
        scene.AddChild(sun);
        scene.AddChild(new Terrain3D { Name = "Terrain", Position = new Vector3(-256, 0, -256), Data = data, Material = _splat });
        Show(scene);

        Servers.Render!.TextureStreaming = true; // the default budget, 1024 MB
    }

    // A full 8192² chain of one repeated block per level (any bits are a valid BC block): the bytes of a real layer.
    private static string Blocks(string folder, string name, Format format, int seed)
    {
        var path = Path.Combine(folder, name + ".ktx2");
        if (File.Exists(path))
            return path;
        var levels = MipChain.LevelCount(Size, Size);
        var block = (int)FormatInfo.LevelBytes(format, 4, 4);
        long total = 0;
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(Size, Size, level);
            total += (long)FormatInfo.LevelBytes(format, (uint)w, (uint)h);
        }

        var data = new byte[total];
        var random = new Random(seed);
        var pattern = new byte[block];
        random.NextBytes(pattern);
        if (format != Format.BC5UnormBlock)
            pattern[0] = 0x40; // BC7 mode 6
        for (long at = 0; at < total; at += block)
            pattern.CopyTo(data, at);
        File.WriteAllBytes(path, Ktx2.Write(new CompressedImage(format, Size, Size, 1, levels, data)));
        return path;
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = gameTime.FrameCount;
        if (frame > 1)
            _frameMs.Add(_clock.Elapsed.TotalMilliseconds);
        _clock.Restart();

        var z = 200f - frame * (1.4f / 60f);
        _camera.Position = new Vector3(0, 1.7f + 2f * MathF.Sin(256 * 0.02f) * MathF.Cos((z + 256) * 0.017f), z); // eye height over the terrain at x = 0
        _camera.LookAt(_camera.Position + new Vector3(0.05f, -0.25f, -1f));

        var entry = Servers.Render!.Meshes?.FindSplat(_splat)?.Streamed;
        if (entry is null)
            return;
        if (_settledFrame == 0 && entry.Requested >= 0 && entry.Resident == Math.Clamp(entry.Requested + Servers.Render.TextureStreamingStats.BudgetBias, 0, entry.TailLevel))
            _settledFrame = frame;
        if (frame is 2 or 60 or 300 or 600 or 1199)
            Report(frame, entry);
    }

    private void Report(uint frame, StreamedEntry entry)
    {
        var stats = Servers.Render!.TextureStreamingStats;
        var sorted = _frameMs.Order().ToArray();
        double P(double q) => sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)(q * sorted.Length))];
        Console.WriteLine($"[TS8K] frame {frame}: arrays full {entry.ImageBytes(0) / 1048576.0:F0} MiB, resident from level {entry.Resident} " +
                          $"({entry.ImageBytes(entry.Resident) / 1048576.0:F0} MiB), requested {entry.Requested}, bias {stats.BudgetBias}, over {stats.OverBudget}, " +
                          $"resident total {stats.ResidentBytes / 1048576.0:F0} of {stats.BudgetBytes / 1048576.0:F0} MiB, in flight {stats.InFlightBytes / 1048576.0:F0} MiB, " +
                          $"settled at frame {_settledFrame}; frame ms median {P(0.5):F2}, p95 {P(0.95):F2}, max {P(1):F2}");
    }

    protected override void DisposeScene() => TextureCache.ResetDirectory();
}
