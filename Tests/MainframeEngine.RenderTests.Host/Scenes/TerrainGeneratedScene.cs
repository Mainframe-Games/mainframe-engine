using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// A generated terrain (docs/worlds/terrain-generation.md): 512 m of mountains with gullies, and the surfaces of the <c>alps</c> preset in plain colours and with its ground map. Seen from the air, and from
/// <see cref="OnFoot"/> on at eye height.
/// </summary>
public sealed class TerrainGeneratedScene(HostOptions host) : RenderTestGame(host)
{
    private const uint OnFoot = 12;
    private Camera3D _camera = null!;
    private TerrainData _data = null!;

    protected override void LoadScene()
    {
        var recipe = TerrainPresets.Create("alps");
        (recipe.Seed, recipe.SizeMeters, recipe.VertexSpacing) = (4, 512, 2f);
        recipe.Steps =
        [
            new MountainShape { WidthMeters = 420f, HeightMeters = 210f, Valleys = 0.3f },
            new GullyErosion { WidthMeters = 70f, Strength = 0.7f },
        ];
        foreach (var rule in recipe.Surfaces)
            rule.Height *= 0.28f; // the preset's mountains are that much higher
        _data = TerrainGenerator.Create(recipe);
        // Nothing drains here, so a square of the ground map is soaked by hand.
        var soaked = new Rect2I(66, 150, 30, 30);
        var looks = new uint[soaked.Area];
        _data.GetCells(TerrainLayers.Ground, 0, soaked, looks);
        for (var i = 0; i < looks.Length; i++)
            looks[i] |= 0xFF000000u;
        _data.SetCells(TerrainLayers.Ground, 0, soaked, looks);

        var scene = new Node3D { Name = nameof(TerrainGeneratedScene) };
        _camera = new Camera3D { Name = "Camera", Position = new Vector3(60, 190, 540), Far = 3000f };
        _camera.LookAt(new Vector3(280, 40, 200));
        scene.AddChild(_camera);
        scene.AddChild(new WorldEnvironment { Name = "Environment", Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        var sun = new DirectionalLight3D { Name = "Sun", Color = new Vector3(1f, 0.95f, 0.86f), Energy = 1.4f };
        sun.LookAt(Vector3.Normalize(new Vector3(0.75f, -0.5f, -0.35f)));
        scene.AddChild(sun);
        var colours = new System.Drawing.Color[TerrainPresets.Layers.Count];
        Array.Fill(colours, System.Drawing.Color.Magenta); // a layer without a rule must not show
        foreach (var rule in recipe.Surfaces)
            colours[rule.Layer] = rule.PreviewColor;
        scene.AddChild(new Terrain3D
        {
            Name = "Terrain",
            Data = _data,
            Material = new TerrainSplatMaterial3D
            {
                LayerTextureSize = 4,
                Layers = [.. colours.Select((colour, i) => new TerrainLayer { Name = TerrainPresets.Layers[i], Tag = TerrainPresets.Layers[i], Tint = colour, ColorMap = i switch { 2 => 0.3f, 3 => 0.6f, 4 => 0f, _ => 1f } })],
            },
        });
        Show(scene);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount != OnFoot)
            return;
        var ground = _data.Heights[190 * _data.VerticesPerSide + 60];
        _camera.Position = new Vector3(120, ground + 1.7f, 380);
        _camera.LookAt(new Vector3(260, ground + 45f, 240));
    }

    protected override void DisposeScene()
    {
    }
}
