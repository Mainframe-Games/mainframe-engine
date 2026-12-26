using System.Numerics;
using MainframeEngine.Cli.ContactSheet;
using MainframeEngine.Ecs;
using Silk.NET.Maths;

namespace MainframeEngine.Cli.TerrainPreview;

/// <summary>The views of a terrain that the engine draws: from the air and on foot, in a hidden window, one frame capture each.</summary>
internal sealed class TerrainPreviewRenderer : Engine
{
    private const float EyeHeight = 1.7f;

    private readonly TerrainData _data;
    private readonly PreviewGround _ground;
    private readonly IReadOnlyList<string> _views;
    private readonly Dictionary<string, FrameCapture> _captures = [];
    private Entity _camera;
    private int _index;
    private int _settled;
    private bool _waiting;

    private TerrainPreviewRenderer(TerrainData data, PreviewGround ground, IReadOnlyList<string> views, int width, int height)
        : base(new EngineOptions
        {
            GameName = "mfe terrain render",
            WindowSize = new Vector2D<int>(width, height),
            ContentScale = 1f,
            WindowVisible = false,
            EnableFrameCapture = true,
            VSync = false,
            FixedDeltaTime = 1f / 60f,
            MaxFrames = views.Count * 40 + 240, // a safety net: never hang
            Audio = new AudioOptions { Device = AudioDeviceMode.Null, BusLayoutPath = null },
            DevOverlayVisible = false,
            Locale = "en",
        })
    {
        _data = data;
        _ground = ground;
        _views = views;
    }

    public static IReadOnlyDictionary<string, FrameCapture> Render(TerrainData data, PreviewGround ground, IReadOnlyList<string> views, int width, int height, TextWriter error)
    {
        using var quiet = EngineLogToError.Redirect(error);
        TerrainPreviewRenderer renderer;
        try
        {
            renderer = new TerrainPreviewRenderer(data, ground, views, width, height);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new RenderUnavailableException(
                $"the views air and foot need a GPU and a display (macOS: keep it awake, `caffeinate -u -t 600 &`): {e.Message}. `--views above,ridges` works without.", e);
        }

        using (renderer)
        {
            try
            {
                renderer.Run();
            }
            catch (Exception e) when (e is not OutOfMemoryException && renderer._captures.Count == 0)
            {
                throw new RenderUnavailableException($"mfe terrain render could not render: {e.Message}", e);
            }

            if (renderer._captures.Count < views.Count)
                throw new RenderUnavailableException($"mfe terrain render captured {renderer._captures.Count} of {views.Count} views before the window closed.",
                    new InvalidOperationException("incomplete capture"));
            return renderer._captures;
        }
    }

    protected override void OnLoad()
    {
        base.OnLoad();
        var world = Tree.World;
        var toSun = Vector3.Normalize(new Vector3(-0.75f, 0.5f, 0.35f));
        var haze = new Vector3(0.70f, 0.80f, 0.90f);
        world.SetResource(new SceneEnvironment
        {
            Sky = new Sky { Mode = SkyEnvironmentType.Procedural, SunDirection = toSun, SkyColor = new Vector3(0.27f, 0.47f, 0.76f), HorizonColor = haze, GroundColor = haze, HorizonSharpness = 3f },
            FogEnabled = true,
            FogDensity = 0.16f / Math.Max(_data.SizeMeters, 512),
            FogLightColor = haze,
            FogHeight = _data.HeightMax,
            FogSunScatter = 0.2f,
        });
        _camera = world.Spawn(new LocalTransform(Vector3.Zero), new CameraView { Fov = 45f, Near = 0.3f, Far = _data.SizeMeters * 6f });
        world.Spawn(Looking(toSun * 100f, Vector3.Zero), new DirectionalLightSource
        {
            Color = new Vector3(1f, 0.93f, 0.82f),
            Energy = 2.1f,
            ShadowMaxDistance = _data.SizeMeters * 1.5f,
            ShadowCascades = 4,
        });
        if (_views.Contains("foot"))
            _ground.Plant(OnFoot().Translation);
        world.Spawn(new LocalTransform(Vector3.Zero), new Terrain(ResourceHandle.Of(_data), ResourceHandle.Of<Material>(_ground.Material())) { LodBias = 4f });
        if (_ground.Sea)
            world.Spawn(new LocalTransform(Vector3.Zero), new Ocean(ResourceHandle.Of(new WaterMaterial3D())));
    }

    private protected override void OnHostUpdate(in GameTime gameTime)
    {
        if (_waiting || _index >= _views.Count)
            return;
        if (_settled == 0)
        {
            Tree.World.Get<CameraView>(_camera).Fov = _views[_index] == "air" ? 48f : 55f;
            Tree.World.Set(_camera, _views[_index] == "air" ? FromTheAir() : OnFoot());
        }
        // A few frames for the terrain and the camera to reach the GPU (more for the first: pipelines, textures and shadows warm up).
        if (++_settled < (_index == 0 ? 12 : 4))
            return;
        _waiting = true;
        CaptureFrame();
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        _captures[_views[_index]] = capture;
        _index++;
        _settled = 0;
        _waiting = false;
        if (_index >= _views.Count)
            Quit(ExitCode.Ok);
    }

    // From over the lower of the two southern corners, so that the high land is behind and the sun lights what is seen.
    private LocalTransform FromTheAir()
    {
        var (lowest, highest) = _data.BedRange;
        var size = (float)_data.SizeMeters;
        var west = Mean(0f, size * 0.6f) <= Mean(size * 0.6f, size * 0.6f);
        var eye = new Vector3(west ? size * 0.12f : size * 0.88f, 0f, size * 0.98f);
        eye.Y = Math.Max(Height(eye.X, eye.Z) + size * 0.1f, lowest + (highest - lowest) * 0.75f);
        return Looking(eye, new Vector3(west ? size * 0.55f : size * 0.45f, lowest + (highest - lowest) * 0.36f, size * 0.42f));
    }

    private float Mean(float fromX, float fromZ)
    {
        var (sum, part) = (0f, _data.SizeMeters * 0.4f / 8f);
        for (var i = 0; i < 64; i++)
            sum += Height(fromX + i % 8 * part, fromZ + i / 8 * part);
        return sum / 64f;
    }

    // Where somebody would stop to look: on walkable ground, with a clear view of high land some hundred metres off.
    private LocalTransform OnFoot()
    {
        var size = (float)_data.SizeMeters;
        var step = size / 48f;
        var (best, bestEye, bestTarget) = (float.NegativeInfinity, new Vector3(size / 2f, _data.HeightMax, size / 2f), new Vector3(size / 2f, 0f, 0f));
        for (var z = step * 2f; z < size - step; z += step)
        {
            for (var x = step * 2f; x < size - step; x += step)
            {
                var ground = Height(x, z);
                if (_ground.Sea && ground < 1f || Slope(x, z) > 0.3f)
                    continue;
                for (var direction = 0; direction < 16; direction++)
                {
                    var (dz, dx) = MathF.SinCos(direction * MathF.Tau / 16f);
                    if (-0.75f * dx + 0.35f * dz > 0.15f)
                        continue; // against the sun everything is in the shade
                    // The skyline that way: how high it stands over the eye, and how far off it is. Ground close by must not fill the view.
                    var (skyline, far, near) = (0f, 0f, float.NegativeInfinity);
                    for (var d = 12f; d < size; d *= 1.15f)
                    {
                        var (px, pz) = (x + dx * d, z + dz * d);
                        if (px < 0f || pz < 0f || px > size || pz > size)
                            break;
                        var rise = (Height(px, pz) - ground - EyeHeight) / d;
                        if (d < size * 0.1f)
                            near = Math.Max(near, rise);
                        if (rise > skyline)
                            (skyline, far) = (rise, d);
                    }

                    // Where the map ends there is a wall, not land.
                    var (endX, endZ) = (x + dx * far, z + dz * far);
                    if (Math.Min(Math.Min(endX, size - endX), Math.Min(endZ, size - endZ)) < size * 0.06f)
                        skyline *= 0.4f;
                    var score = Math.Min(skyline, 0.32f) * 2f - Math.Max(skyline - 0.42f, 0f) * 3f + Math.Min(far / size, 0.35f) - Math.Max(near + 0.04f, 0f) * 3f;
                    if (score <= best)
                        continue;
                    best = score;
                    bestEye = new Vector3(x, ground + EyeHeight, z);
                    bestTarget = bestEye + new Vector3(dx, Math.Clamp(skyline * 0.5f - 0.02f, -0.05f, 0.2f), dz) * 100f;
                }
            }
        }

        return Looking(bestEye, bestTarget);
    }

    private float Height(float x, float z)
    {
        var last = _data.VerticesPerSide - 1;
        return _data.Heights[Math.Clamp((int)MathF.Round(z / _data.VertexSpacing), 0, last) * (last + 1) + Math.Clamp((int)MathF.Round(x / _data.VertexSpacing), 0, last)];
    }

    private float Slope(float x, float z)
    {
        var (dx, dz) = ((Height(x + 3f, z) - Height(x - 3f, z)) / 6f, (Height(x, z + 3f) - Height(x, z - 3f)) / 6f);
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static LocalTransform Looking(Vector3 eye, Vector3 target) =>
        new(eye, Transform3D.LookingAt(eye, target, Vector3.UnitY).Basis.GetRotation());
}
