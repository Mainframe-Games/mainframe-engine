using System.Drawing;
using System.Numerics;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Scene;

using Color = System.Drawing.Color;

/// <summary>
/// Resources in scene and resource files: entities with primitive and array meshes, materials, and textures (external, with
/// import settings).
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class MeshSerializationTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-mesh-tests", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public MeshSerializationTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        try
        {
            Directory.Delete(_project, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string ContentPath(string relative) => Path.Combine(_project, AssetDatabase.ContentFolder, relative);

    // Saves a scene of entities, reads it back and gives what is on each.
    private static (string Id, T Component)[] RoundTrip<T>(params (string Id, T Component)[] entities)
        where T : unmanaged
    {
        using var source = new World();
        var ids = new Dictionary<string, Entity>();
        foreach (var (id, component) in entities)
            ids[id] = source.Spawn(component);
        var json = EntityScene.FromWorld(source, ids).ToJson();
        using var world = new World();
        var loaded = EntityScene.Parse(json).Spawn(world);
        return [.. entities.Select(entity => (entity.Id, world.Read<T>(loaded[entity.Id])))];
    }

    private static MeshInstance RoundTrip(MeshInstance instance) => RoundTrip(("A", instance))[0].Component;

    private static MeshInstance Show(Mesh mesh, Material? material = null) =>
        new(ResourceHandle.Of(mesh), material is null ? default : ResourceHandle.Of(material));

    [Fact]
    public void MeshLevelsOfDetailAndLodBiasRoundTrip()
    {
        var surface = new MeshSurface(
            [new(-1, 0, -1), new(1, 0, -1), new(1, 0, 1), new(-1, 0, 1)], [], [], [0, 2, 1, 0, 3, 2])
        {
            Lods =
            [
                new MeshLod(0.25f, [0, 2, 1]),
                new MeshLod(0.75f, new MeshSurface([new(-1, 0, -1), new(1, 0, -1), new(0, 0, 1)], [], [], [0, 2, 1])),
            ],
        };
        var mesh = new ArrayMesh();
        mesh.AddSurface(surface);

        var loaded = RoundTrip(Show(mesh) with { LodBias = 2.5f });

        Assert.Equal(2.5f, loaded.LodBias);
        var lods = Assert.IsType<ArrayMesh>(loaded.Mesh.Value).GetSurface(0).Lods;
        Assert.Equal(2, lods.Length);
        Assert.Equal(0.25f, lods[0].Error);
        Assert.Equal([0, 2, 1], lods[0].Indices);
        Assert.Null(lods[0].Geometry);
        Assert.Equal(0.75f, lods[1].Error);
        Assert.Equal(3, lods[1].Geometry!.VertexCount);
        loaded.Mesh.Value!.GetSurface(0).Validate();
    }

    [Fact]
    public void OverlaysNextPassesAndOutlinesRoundTrip()
    {
        var outline = new OutlineMaterial3D { Color = Color.FromArgb(255, 250, 10, 20), Width = 7f };
        var highlight = new StandardMaterial3D { Transparency = AlphaMode.Blend, NextPass = outline };
        var overlay = ResourceHandle.Of<Material>(highlight);
        var loaded = RoundTrip(("A", Show(new BoxMesh()) with { Overlay = overlay }), ("B", Show(new BoxMesh()) with { Overlay = overlay }));
        Assert.Equal(loaded[0].Component.Overlay, loaded[1].Component.Overlay);
        var next = Assert.IsType<OutlineMaterial3D>(loaded[0].Component.Overlay.Value!.NextPass);
        Assert.Equal(7f, next.Width);
        Assert.Equal(Color.FromArgb(255, 250, 10, 20).ToArgb(), next.Color.ToArgb());
        Assert.Null(next.NextPass);
    }

    [Fact]
    public void PbrMaterialsAndSkyLightingSettingsRoundTrip()
    {
        var material = new StandardMaterial3D
        {
            ShadingMode = ShadingMode.Pbr,
            Metallic = 0.75f,
            Roughness = 0.3f,
            AmbientOcclusion = 0.6f,
        };
        var m = (StandardMaterial3D)RoundTrip(Show(new SphereMesh(), material)).Material.Value!;
        Assert.Equal(ShadingMode.Pbr, m.ShadingMode);
        Assert.Equal(0.75f, m.Metallic);
        Assert.Equal(0.3f, m.Roughness);
        Assert.Equal(0.6f, m.AmbientOcclusion);

        var environment = SavedEnvironment.Copy(new SceneEnvironment { Sky = new Sky(), AmbientSource = AmbientSource.Sky, AmbientEnergy = 0.5f, ReflectedLightSource = ReflectedLightSource.Disabled });
        Assert.NotNull(environment.Sky);
        Assert.Equal(AmbientSource.Sky, environment.AmbientSource);
        Assert.Equal(0.5f, environment.AmbientEnergy);
        Assert.Equal(ReflectedLightSource.Disabled, environment.ReflectedLightSource);
    }

    [Fact]
    public void PrimitivesAndMaterialsRoundTrip()
    {
        var shared = new BoxMesh { Size = new Vector3(1, 2, 3) };
        var material = new StandardMaterial3D
        {
            AlbedoColor = Color.FromArgb(255, 200, 100, 50),
            Transparency = AlphaMode.Cutout,
            AlphaCutoff = 0.25f,
            CullMode = CullMode.Disabled,
            DoubleSided = true,
            Specular = 0.8f,
            Shininess = 128,
            EmissionColor = Color.FromArgb(255, 10, 20, 30),
            EmissionEnergy = 3f,
            ShadingMode = ShadingMode.Unshaded,
            UvScale = new Vector2(4, 2),
            RenderPriority = 3,
        };
        var loaded = RoundTrip(
            ("A", Show(shared, material) with { CastsShadows = false }),
            ("B", Show(shared)),
            ("S", Show(new SphereMesh { Radius = 2, Rings = 7, Material = material })),
            ("Q", Show(new QuadMesh { FlipFaces = true, Size = new Vector2(3, 1) })),
            ("C", Show(new CapsuleMesh { Height = 4 })),
            ("Y", Show(new CylinderMesh { TopRadius = 0, CapBottom = false })),
            ("P", Show(new PlaneMesh { Size = new Vector2(8, 8), SubdivideDepth = 2 }))).ToDictionary(static entity => entity.Id, static entity => entity.Component);
        var a = loaded["A"];
        var b = loaded["B"];
        Assert.Equal(a.Mesh, b.Mesh); // a shared inline resource stays shared
        Assert.Equal(new Vector3(1, 2, 3), ((BoxMesh)a.Mesh.Value!).Size);
        Assert.False(a.CastsShadows);
        var m = (StandardMaterial3D)a.Material.Value!;
        Assert.Equal(Color.FromArgb(255, 200, 100, 50).ToArgb(), m.AlbedoColor.ToArgb());
        Assert.Equal(AlphaMode.Cutout, m.Transparency);
        Assert.Equal(0.25f, m.AlphaCutoff);
        Assert.Equal(CullMode.Disabled, m.CullMode);
        Assert.True(m.DoubleSided);
        Assert.Equal(0.8f, m.Specular);
        Assert.Equal(128f, m.Shininess);
        Assert.Equal(3f, m.EmissionEnergy);
        Assert.Equal(ShadingMode.Unshaded, m.ShadingMode);
        Assert.Equal(new Vector2(4, 2), m.UvScale);
        Assert.Equal(3, m.RenderPriority);
        Assert.Null(b.Material.Value);

        var sphere = (SphereMesh)loaded["S"].Mesh.Value!;
        Assert.Equal(2f, sphere.Radius);
        Assert.Equal(7, sphere.Rings);
        Assert.Same(m, sphere.Material); // one material resource referenced twice
        Assert.True(((QuadMesh)loaded["Q"].Mesh.Value!).FlipFaces);
        Assert.Equal(4f, ((CapsuleMesh)loaded["C"].Mesh.Value!).Height);
        Assert.False(((CylinderMesh)loaded["Y"].Mesh.Value!).CapBottom);
        Assert.Equal(2, ((PlaneMesh)loaded["P"].Mesh.Value!).SubdivideDepth);
    }

    [Fact]
    public void ArrayMeshSurfacesRoundTripInline()
    {
        var mesh = new ArrayMesh();
        var red = new StandardMaterial3D { AlbedoColor = Color.Red };
        mesh.AddSurface([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            [Vector2.Zero, Vector2.UnitX, Vector2.UnitY], [0, 1, 2], red);
        mesh.AddSurface([Vector3.Zero, -Vector3.UnitX, -Vector3.UnitY], [], [], [0, 2, 1]);

        var copy = (ArrayMesh)RoundTrip(Show(mesh)).Mesh.Value!;
        Assert.Equal(2, copy.SurfaceCount);
        Assert.Equal(mesh.GetSurface(0).Positions, copy.GetSurface(0).Positions);
        Assert.Equal(mesh.GetSurface(0).Normals, copy.GetSurface(0).Normals);
        Assert.Equal(mesh.GetSurface(0).UVs, copy.GetSurface(0).UVs);
        Assert.Equal([0, 2, 1], copy.GetSurface(1).Indices);
        Assert.Empty(copy.GetSurface(1).Normals);
        Assert.Equal(Color.Red.ToArgb(), ((StandardMaterial3D)copy.GetSurfaceMaterial(0)!).AlbedoColor.ToArgb());
        Assert.Null(copy.GetSurfaceMaterial(1));
        Assert.Equal(new Aabb(new Vector3(-1, -1, 0), new Vector3(1, 1, 0)), copy.Bounds);
    }

    [Fact]
    public void VertexColoursAndCustom0RoundTripInline()
    {
        var mesh = new ArrayMesh();
        var surface = new MeshSurface([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [], [], [0, 1, 2])
        {
            Colors = [new Vector4(1, 0, 0, 1), new Vector4(0, 0.5f, 0, 1), new Vector4(0, 0, 1, 0.25f)],
            Custom0 = [new Vector4(0, 0.25f, 0.1f, 1), new Vector4(0.5f, 1, 0.2f, 0.8f), new Vector4(1, 1, 0.3f, 0.6f)],
        };
        mesh.AddSurface(surface);
        mesh.AddSurface([Vector3.Zero, Vector3.UnitZ, Vector3.UnitY], [], [], [0, 1, 2]);

        var loaded = RoundTrip(Show(mesh, new FoliageMaterial3D { WindBranchBend = 0.5f }));
        var copy = (ArrayMesh)loaded.Mesh.Value!;
        Assert.Equal(surface.Colors, copy.GetSurface(0).Colors);
        Assert.Equal(surface.Custom0, copy.GetSurface(0).Custom0);
        Assert.True(copy.GetSurface(0).HasVertexStreams);
        Assert.Empty(copy.GetSurface(1).Colors);
        Assert.Empty(copy.GetSurface(1).Custom0);
        Assert.False(copy.GetSurface(1).HasVertexStreams);
        Assert.Equal(0.5f, Assert.IsType<FoliageMaterial3D>(loaded.Material.Value).WindBranchBend);
    }

    [Fact]
    public void MultiMeshesAndVisibilityRangesRoundTrip()
    {
        var multimesh = new MultiMesh { Mesh = new BoxMesh(), InstanceCount = 3, VisibleInstanceCount = 2 };
        multimesh.SetInstanceTransform(1, new Transform3D(Basis.FromRotationScale(Quaternion.Identity, new Vector3(2)), new Vector3(1, 2, 3)));
        var copy = RoundTrip(("Grass", new MultiMeshInstance(ResourceHandle.Of(multimesh))))[0].Component.Instances.Value!;
        Assert.IsType<BoxMesh>(copy.Mesh);
        Assert.Equal(3, copy.InstanceCount);
        Assert.Equal(2, copy.VisibleInstanceCount);
        Assert.Equal(multimesh.Transforms, copy.Transforms);
        var range = RoundTrip(("Grass", new VisibilityRange(5f, 80f) { EndMargin = 2f }))[0].Component;
        Assert.Equal((5f, 80f, 0f, 2f), (range.Begin, range.End, range.BeginMargin, range.EndMargin));
    }

    [Fact]
    public void MaterialsSaveAsResourceFilesAndTexturesAsReferences()
    {
        WritePng(ContentPath("Textures/brick.png"), 4, 2);
        File.WriteAllText(ContentPath("Textures/brick.png.mfmeta"), """
            { "uid": "tex_0123456789ab", "importer": "texture",
              "settings": { "colorSpace": "linear", "mipmaps": false, "filter": "nearest", "wrap": "clamp", "anisotropy": 4 } }
            """);
        AssetDatabase.Current.Scan();

        var texture = ResourceLoader.Load<Texture2D>("Assets/Textures/brick.png");
        Assert.Equal("tex_0123456789ab", texture.Uid);
        Assert.Equal(4, texture.Width);
        Assert.Equal(2, texture.Height);
        Assert.Equal(TextureImportColorSpace.Linear, texture.ImportSettings.ColorSpace);
        Assert.False(texture.ImportSettings.Mipmaps);
        Assert.Equal(TextureFilter.Nearest, texture.ImportSettings.Filter);
        Assert.Equal(TextureWrap.Clamp, texture.ImportSettings.Wrap);
        Assert.Equal(4, texture.ImportSettings.Anisotropy);
        Assert.Same(texture, ResourceLoader.Load<Texture2D>("tex_0123456789ab")); // cached by UID

        var material = new StandardMaterial3D { AlbedoTexture = texture, NormalTexture = texture };
        var materialUid = ResourceSaver.Save(material, ContentPath("Materials/Brick.mfres"));
        var json = File.ReadAllText(ContentPath("Materials/Brick.mfres"));
        Assert.Contains("\"ref\": \"tex_0123456789ab\"", json, StringComparison.Ordinal);
        Assert.Contains("\"path\": \"Assets/Textures/brick.png\"", json, StringComparison.Ordinal);

        texture.Release();
        texture.Release();
        ResourceLoader.ClearCache();
        var reloaded = ResourceLoader.Load<StandardMaterial3D>(materialUid);
        Assert.NotNull(reloaded.AlbedoTexture);
        Assert.Same(reloaded.AlbedoTexture, reloaded.NormalTexture);
        var (pixels, w, h) = reloaded.AlbedoTexture!.DecodePixels();
        Assert.Equal((4, 2), (w, h));
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, pixels[..4]);
        reloaded.Release();
    }

    [Fact]
    public void TexturesWithoutMetaUseDefaultSettings()
    {
        WritePng(ContentPath("plain.png"), 1, 1);
        var texture = ResourceLoader.Load<Texture2D>("Assets/plain.png");
        Assert.Null(texture.Uid);
        Assert.Equal(TextureImportSettings.Default, texture.ImportSettings);
        Assert.Equal(TextureColorSpace.Srgb, texture.ImportSettings.ResolveColorSpace(colorUsage: true));
        Assert.Equal(TextureColorSpace.Linear, texture.ImportSettings.ResolveColorSpace(colorUsage: false));
        texture.Release();
    }

    [Fact]
    public void TextureImportSettingsReadAndWriteMeta()
    {
        var meta = new AssetMeta
        {
            Uid = "tex_aaaaaaaaaaaa",
            Importer = TextureImportSettings.ImporterName,
            Settings = new TextureImportSettings
            {
                ColorSpace = TextureImportColorSpace.Srgb,
                Mipmaps = false,
                Filter = TextureFilter.Nearest,
                Wrap = TextureWrap.Mirror,
                Anisotropy = 2,
            }.ToMetaSettings(),
        };
        var settings = TextureImportSettings.FromMeta(meta);
        Assert.Equal(TextureImportColorSpace.Srgb, settings.ColorSpace);
        Assert.False(settings.Mipmaps);
        Assert.Equal(TextureFilter.Nearest, settings.Filter);
        Assert.Equal(TextureWrap.Mirror, settings.Wrap);
        Assert.Equal(2, settings.Anisotropy);

        var sampling = settings.ToSampling();
        Assert.Equal(Silk.NET.Vulkan.Filter.Nearest, sampling.Filter);
        Assert.Equal(Silk.NET.Vulkan.SamplerAddressMode.MirroredRepeat, sampling.AddressMode);
        Assert.Equal(2f, sampling.MaxAnisotropy);

        // Bad and unknown values fall back to the defaults.
        var bad = new AssetMeta
        {
            Uid = "tex_bbbbbbbbbbbb",
            Settings = new Dictionary<string, JsonElement>
            {
                ["filter"] = JsonElement.Parse("\"blurry\""),
                ["anisotropy"] = JsonElement.Parse("99"),
                ["mystery"] = JsonElement.Parse("1"),
            },
        };
        var fallback = TextureImportSettings.FromMeta(bad);
        Assert.Equal(TextureFilter.Linear, fallback.Filter);
        Assert.Equal(16, fallback.Anisotropy); // clamped
        Assert.Equal(TextureImportSettings.Default, TextureImportSettings.FromMeta(null));
    }

    [Fact]
    public void CodeCreatedTexturesKeepTheirPixels()
    {
        byte[] rgba = [1, 2, 3, 4, 5, 6, 7, 8];
        var texture = Texture2D.FromPixels(2, 1, rgba);
        Assert.Equal((2, 1), (texture.Width, texture.Height));
        Assert.Equal(rgba, texture.DecodePixels().Rgba);
        Assert.Throws<ArgumentException>(() => Texture2D.FromPixels(2, 2, rgba));

        var version = texture.Version;
        texture.ImportSettings = texture.ImportSettings with { Wrap = TextureWrap.Clamp };
        Assert.NotEqual(version, texture.Version);
    }

    /// <summary>A <paramref name="width"/>×<paramref name="height"/> PNG: blue first pixel, then white.</summary>
    internal static void WritePng(string path, int width, int height)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var pixels = new byte[width * height * 4];
        pixels.AsSpan().Fill(255);
        pixels[0] = 0;
        pixels[1] = 0;
        Png.WriteRgba8(path, width, height, pixels);
    }
}
