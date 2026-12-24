using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// ADR 0302, texture streaming phase 1: the renderer's mip requests. A 90° camera at eye height looks down −Z over a flat
/// 128 m splat terrain. 1 m quads with 1024² textures stand square-on at 2 m and 8 m; a third quad 20 m away shares the
/// 2 m quad's texture; quads at 8 m are scaled ×4 or have <c>UvScale</c> 4; one quad is behind the camera. Terrain layer 1
/// is painted only on chunks behind the camera, layer 2 on one far chunk in front. Checks each request against the
/// formula at the driver's render height, and the Textures panel's report. The dev overlay shows that panel expanded, so
/// the allocation gate covers the request walk and the panel's refresh.
/// </summary>
public sealed class TextureRequestScene(HostOptions host) : RenderTestGame(host)
{
    private const int Size = 1024;
    private const float EyeHeight = 1.7f;

    private Camera3D _camera = null!;
    private Texture2D _near = null!, _mid = null!, _behind = null!, _scaled = null!, _tiled = null!;
    private TerrainSplatMaterial3D _splat = null!;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = nameof(TextureRequestScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(0, EyeHeight, 0), Fov = 90f, Near = 0.05f, Far = 500f };
        _camera.LookAt(new Vector3(0, EyeHeight, -10));
        scene.AddChild(_camera);
        scene.AddChild(new WorldEnvironment { Name = "Environment", Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        var sun = new DirectionalLight3D { Name = "Sun" };
        sun.LookAt(Vector3.Normalize(new Vector3(0.5f, -0.7f, -0.4f)));
        scene.AddChild(sun);

        (_near, _mid, _behind, _scaled, _tiled) = (Checker(0), Checker(1), Checker(2), Checker(3), Checker(4));
        scene.AddChild(Quad("Near", _near, new Vector3(0, EyeHeight, -2)));
        scene.AddChild(Quad("Mid", _mid, new Vector3(0, EyeHeight, -8)));
        scene.AddChild(Quad("FarShared", _near, new Vector3(3, EyeHeight, -20)));
        scene.AddChild(Quad("Behind", _behind, new Vector3(0, EyeHeight, 5)));
        var scaled = Quad("Scaled", _scaled, new Vector3(0.2f, EyeHeight, -8));
        scaled.Scale = new Vector3(4f);
        scene.AddChild(scaled);
        var tiled = Quad("Tiled", _tiled, new Vector3(-0.2f, EyeHeight, -8));
        ((StandardMaterial3D)tiled.MaterialOverride!).UvScale = new Vector2(4f, 4f);
        scene.AddChild(tiled);

        // 4 × 4 chunks of 32 m around the camera (terrain-local = world + 64); flat at height 0.
        var data = TerrainData.Create(TerrainProfile.Realistic, 128, 1f, 32);
        data.SetHeightsFrom(static (_, _) => 0f);
        data.PaintSurface(new Vector2(64, 112), 10f, layer: 1); // chunks z ∈ [32, 64]: behind the camera
        data.PaintSurface(new Vector2(50, 15), 4f, layer: 2);   // chunk (1, 0): x ∈ [−32, 0], z ∈ [−64, −32]
        _splat = new TerrainSplatMaterial3D
        {
            LayerTextureSize = Size,
            Layers = [Layer("grass", LayerTextures.Kind.Grass, 1f), Layer("dirt", LayerTextures.Kind.Dirt, 1f), Layer("rock", LayerTextures.Kind.Rock, 2f)],
        };
        scene.AddChild(new Terrain3D { Name = "Terrain", Position = new Vector3(-64, 0, -64), Data = data, Material = _splat });
        Show(scene);

        Servers.Render!.TextureRequests = true;
        DevOverlayVisible = true;
        foreach (var panel in DevOverlay!.Panels)
            panel.Expanded = panel.Id == "textures";
    }

    private static TerrainLayer Layer(string name, LayerTextures.Kind kind, float tiling)
    {
        var (albedo, normal, orm) = LayerTextures.Generate(kind, 64);
        return new TerrainLayer { Name = name, Albedo = albedo, Normal = normal, Orm = orm, TilingMeters = tiling };
    }

    private static MeshInstance3D Quad(string name, Texture2D texture, Vector3 position) => new()
    {
        Name = name,
        Position = position,
        Mesh = new QuadMesh { Size = Vector2.One },
        MaterialOverride = new StandardMaterial3D { AlbedoTexture = texture, CullMode = CullMode.Disabled },
    };

    private static Texture2D Checker(int seed)
    {
        var pixels = new byte[Size * Size * 4];
        for (var y = 0; y < Size; y++)
            for (var x = 0; x < Size; x++)
            {
                var on = ((x >> 6) + (y >> 6) + seed) % 2 == 0;
                var o = (y * Size + x) * 4;
                (pixels[o], pixels[o + 1], pixels[o + 2], pixels[o + 3]) = (on ? (byte)230 : (byte)40, (byte)(60 * seed), on ? (byte)40 : (byte)200, 255);
            }

        return Texture2D.FromPixels(Size, Size, pixels, new TextureImportSettings());
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount != 8) // culled on the GPU, the first requests are a few frames late
            return;
        var render = Servers.Render!;
        var meshes = render.Meshes!;
        var pixelScale = LodSelection.PixelScale(_camera.SyncRenderCamera(AspectRatio).ProjectionMatrix, Vulkan.RenderExtent.Height);
        const int levels = 11; // 1024²
        int Expected(float texelsPerMetre, float distance) =>
            TextureMipRequest.Level(texelsPerMetre, TextureMipRequest.PixelsPerMetre(pixelScale, true, distance), levels);

        void ExpectLevel(string what, Texture2D texture, int expected)
        {
            var gpu = meshes.FindTexture(texture, TextureColorSpace.Srgb);
            if (gpu is null || gpu.RequestFrame == 0)
                Fail($"{what}: no request");
            else if (gpu.RequestedLevel != expected)
                Fail($"{what}: requested level {gpu.RequestedLevel}, expected {expected}");
        }

        // RequestedMipFollowsDistance, SharedTextureTakesTheFinestRequest: the 2 m quad and its 20 m twin ask for the 2 m level.
        var farLevel = Expected(Size, Vector2.Distance(Vector2.Zero, new Vector2(2.5f, 20f)));
        if (farLevel <= Expected(Size, 2f))
            Fail($"the 20 m quad's level {farLevel} is not coarser than the 2 m quad's: the sharing check proves nothing");
        ExpectLevel("2 m quad (shared with a 20 m one)", _near, Expected(Size, 2f));
        ExpectLevel("8 m quad", _mid, Expected(Size, 8f));
        // RequestedMipFollowsUvDensityScaleAndNodeScale.
        ExpectLevel("8 m quad scaled ×4", _scaled, Expected(Size / 4f, 8f));
        ExpectLevel("8 m quad with UvScale 4", _tiled, Expected(Size * 4f, 8f));
        // CulledSurfacesRequestNothing.
        if (meshes.FindTexture(_behind, TextureColorSpace.Srgb) is { RequestFrame: not 0 })
            Fail("the quad behind the camera requested its texture");

        // TerrainLayerRequestUsesTilingAndBand, TerrainLayerAbsentFromVisibleChunksRequestsNothing.
        var splat = meshes.FindSplat(_splat);
        if (splat is null)
        {
            Fail("the splat material was not prepared");
            return;
        }

        if (splat.LayerRequestFrames[0] == 0 || splat.LayerRequests[0] != Expected(Size / 1f, EyeHeight))
            Fail($"layer 0 requested {splat.LayerRequests[0]} (frame {splat.LayerRequestFrames[0]}), expected {Expected(Size, EyeHeight)}");
        if (splat.LayerRequestFrames[1] != 0)
            Fail("layer 1, painted only behind the camera, requested a level");
        var layer2 = Expected(Size / 2f, MathF.Sqrt(32f * 32f + EyeHeight * EyeHeight));
        if (splat.LayerRequestFrames[2] == 0 || splat.LayerRequests[2] != layer2)
            Fail($"layer 2 requested {splat.LayerRequests[2]} (frame {splat.LayerRequestFrames[2]}), expected {layer2}");

        // The Textures panel's report: every material texture and the terrain's arrays, the three layers.
        var report = new TextureReport();
        render.CollectTextureReport(report);
        if (!report.Tracking || report.Streamable < 1 || report.Layers.Count != 3 || report.Layers[1].Requested != 0 ||
            report.Layers[0].Requested != Size >> Expected(Size, EyeHeight) || report.StreamedBytes > report.ResidentBytes)
            Fail($"report: tracking {report.Tracking}, {report.Count} textures ({report.Streamable} streamable), {report.Layers.Count} layers");
        if (!report.Largest.Exists(r => r.Name == "Terrain layer arrays"))
            Fail("the terrain's arrays are not among the largest textures");
    }

    protected override void DisposeScene()
    {
    }
}
