extern alias DevTools;

using System.Diagnostics;
using System.Numerics;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Localization;
using MainframeEngine.Tests.Localization;
using MainframeEngine.Tests.Resources;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Debugging;

/// <summary>Files that change while the game runs (issue #431): what it loaded from them is brought up to date, and what it did itself stays.</summary>
[Collection(nameof(SerialResources))]
public sealed class AssetHotReloadTests : IDisposable
{
    private const string Level = "Assets/level.mfscene";

    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private readonly string _root = Directory.CreateTempSubdirectory("mf-hot").FullName;
    private readonly string _source;
    private readonly SceneTree _tree = new();
    private readonly AssetHotReload _reload;
    private int _edits;

    public AssetHotReloadTests()
    {
        _source = Path.Combine(_root, "project", "Assets");
        Directory.CreateDirectory(_source);
        var output = Path.Combine(_root, "bin");
        Directory.CreateDirectory(Path.Combine(output, "Assets"));
        AssetDatabase.Current = new AssetDatabase(output);
        ResourceLoader.ClearCache();
        _reload = new AssetHotReload(_tree, [_source], watch: false);
    }

    private World World => _tree.World;

    public void Dispose()
    {
        _reload.Dispose();
        _tree.Shutdown();
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_root, recursive: true);
    }

    // A file of the project; the build has put it beside the game.
    private void Build(string name, string text) => Build(name, System.Text.Encoding.UTF8.GetBytes(text));

    private void Build(string name, byte[] bytes)
    {
        Write(name, bytes);
        var built = Path.Combine(_root, "bin", "Assets", name);
        Directory.CreateDirectory(Path.GetDirectoryName(built)!);
        File.Copy(Path.Combine(_source, name), built, overwrite: true);
    }

    private void Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_source, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(++_edits)); // whatever the clock of the file system is
    }

    // Somebody edits a file, and the game notices.
    private List<AssetReload> Edit(string name, string text)
    {
        Write(name, System.Text.Encoding.UTF8.GetBytes(text));
        return _reload.Reload([Path.Combine(_source, name)]);
    }

    private static string Scene(string entities, string more = "") => $$"""{ "format": 3, {{more}} "entities": [ {{entities}} ] }""";

    private static string At(string id, float x, string more = "") =>
        $$"""{ "id": "{{id}}", "components": { "LocalTransform": { "Translation": [{{x}}, 0, 0] }{{more}} } }""";

    private SceneEntities Start(string scene)
    {
        Build("level.mfscene", scene);
        _tree.ChangeSceneToFile(Level);
        _reload.Update(0f);
        return World.Resource<SceneEntities>();
    }

    private static void Applied(List<AssetReload> results)
    {
        Assert.NotEmpty(results);
        Assert.All(results, static result => Assert.False(result.Failed, $"{result.Path}: {result.Effect}"));
    }

    [Fact]
    public void AssetHotReloadAppliesMfresInPlace()
    {
        static string Material(float roughness) =>
            $$"""{ "format": 1, "uid": "res_000000000001", "type": "StandardMaterial3D", "props": { "Roughness": {{roughness.ToString(System.Globalization.CultureInfo.InvariantCulture)}} } }""";
        Build("rock.mfres", Material(0.25f));
        var material = ResourceLoader.Load<StandardMaterial3D>("Assets/rock.mfres");
        var version = material.Version;

        Applied(Edit("rock.mfres", Material(0.75f)));

        Assert.Equal(0.75f, material.Roughness);
        Assert.True(material.Version > version); // the renderer sees it
        Assert.Same(material, ResourceLoader.Load<StandardMaterial3D>("Assets/rock.mfres"));
        Assert.Empty(_reload.ReloadAll()); // the game has all there is
    }

    [Fact]
    public void SceneHotReloadAppliesDiff()
    {
        var level = Start(Scene($"{At("crate", 1)}, {At("npc", 2)}, {At("barrel", 3)}"));
        var (crate, npc, barrel) = (level["crate"], level["npc"], level["barrel"]);
        World.Get<LocalTransform>(npc).Translation = new Vector3(20, 0, 5); // it walked
        World.Get<LocalTransform>(crate).Rotation = Quaternion.CreateFromYawPitchRoll(1, 0, 0);
        var bullet = World.Spawn(new LocalTransform(Vector3.One));

        Applied(Edit("level.mfscene", Scene($$"""{{At("crate", 9)}}, {{At("npc", 2)}}, {{At("lamp", 4)}}, { "id": "bulb", "parent": "lamp", "components": { "LocalTransform": { } } }""")));

        Assert.Same(level, World.Resource<SceneEntities>());
        Assert.Equal(crate, level["crate"]);
        Assert.Equal(new Vector3(9, 0, 0), World.Read<LocalTransform>(crate).Translation);
        Assert.Equal(Quaternion.CreateFromYawPitchRoll(1, 0, 0), World.Read<LocalTransform>(crate).Rotation); // not what changed in the file
        Assert.Equal(new Vector3(20, 0, 5), World.Read<LocalTransform>(npc).Translation);
        Assert.False(World.IsAlive(barrel));
        Assert.True(level.Find("barrel").IsNull);
        Assert.Equal(new Vector3(4, 0, 0), World.Read<LocalTransform>(level["lamp"]).Translation);
        Assert.Equal(level["lamp"], World.Read<Parent>(level["bulb"]).Value);
        Assert.True(World.Has<GlobalTransform>(level["bulb"]));
        Assert.True(World.IsAlive(bullet));

        _tree.UnloadCurrentScene(); // the new ones belong to the scene
        Assert.Equal(1, World.EntityCount);
    }

    [Fact]
    public void ComponentsComeAndGoWithTheFile()
    {
        var level = Start(Scene($"{At("a", 1)}, {At("b", 2)}, {At("c", 3)}"));
        var a = level["a"];
        Assert.False(World.Has<MeshInstance>(a));

        Applied(Edit("level.mfscene", Scene($$"""{{At("a", 1, """, "MeshInstance": { }""")}}, {{At("b", 2)}}, { "id": "c", "parent": "a", "components": { "LocalTransform": { "Translation": [3, 0, 0] } } }""")));
        Assert.True(World.Has<MeshInstance>(a));
        Assert.Equal(a, World.Read<Parent>(level["c"]).Value);

        Applied(Edit("level.mfscene", Scene($"{At("a", 1)}, {At("b", 2)}, {At("c", 3)}")));
        Assert.False(World.Has<MeshInstance>(a));
        Assert.False(World.Has<Parent>(level["c"]));
    }

    [Fact]
    public void EntitiesWithoutANameAreFoundByTheirPlaceAmongTheirKind()
    {
        static string Nameless(float x, string more = "") => $$"""{ "components": { "LocalTransform": { "Translation": [{{x}}, 0, 0] }{{more}} } }""";
        var level = Start(Scene($"{Nameless(1)}, {Nameless(2)}"));
        var second = level.All[1];

        Applied(Edit("level.mfscene", Scene($$"""{{Nameless(7, """, "MeshInstance": { }""")}}, {{Nameless(1)}}, {{Nameless(3)}}""")));

        Assert.Equal(3, level.All.Length);
        Assert.Equal(second, level.All[2]);
        Assert.Equal(3, World.Read<LocalTransform>(second).Translation.X);
    }

    [Fact]
    public void WhatTheGameDespawnedStaysAway()
    {
        var level = Start(Scene($"{At("crate", 1)}, {At("npc", 2)}"));
        World.Despawn(level["crate"]);

        Applied(Edit("level.mfscene", Scene($$"""{{At("crate", 5)}}, {{At("npc", 3)}}, { "id": "lid", "parent": "crate", "components": { "LocalTransform": { } } }""")));

        Assert.Equal(1, World.EntityCount);
        Assert.Equal(3, World.Read<LocalTransform>(level["npc"]).Translation.X);
    }

    [Fact]
    public void AChangedPartChangesTheLevelsAndTheCopiesItIsIn()
    {
        Build("lamp.mfscene", Scene($$"""{{At("post", 0)}}, { "id": "bulb", "parent": "post", "components": { "LocalTransform": { "Translation": [0, 2, 0] } } }"""));
        var level = Start(Scene("""{ "id": "left", "scene": { "res": "lamp" }, "components": { "LocalTransform": { "Translation": [5, 0, 0] } } }""",
            """ "resources": { "lamp": { "path": "Assets/lamp.mfscene" } }, """));
        var lamp = ResourceLoader.Load<EntityScene>("Assets/lamp.mfscene");
        var own = lamp.Spawn(World);

        Applied(Edit("lamp.mfscene", Scene($$"""{{At("post", 1)}}, { "id": "bulb", "parent": "post", "components": { "LocalTransform": { "Translation": [0, 3, 0] } } }""")));

        Assert.Equal(3, World.Read<LocalTransform>(level["left/bulb"]).Translation.Y);
        Assert.Equal(5, World.Read<LocalTransform>(level["left"]).Translation.X); // the level says where it stands
        Assert.Equal(3, World.Read<LocalTransform>(own["bulb"]).Translation.Y);
        Assert.Equal(1, World.Read<LocalTransform>(World.Spawn(lamp.Prefab)).Translation.X); // and the next ones
    }

    [Fact]
    public void AnEnvironmentKeepsWhatTheGameChanged()
    {
        static string With(float exposure) =>
            Scene(At("a", 0), $$""" "resources": { "env": { "type": "SceneEnvironment", "props": { "AmbientSource": "{{(exposure > 2 ? "Sky" : "Color")}}", "AmbientEnergy": 2 } } }, "environment": { "res": "env" }, """);
        Start(With(1));
        var environment = World.Resource<SceneEnvironment>();
        environment.AmbientEnergy = 0.5f; // night falls

        Applied(Edit("level.mfscene", With(3)));
        Assert.Same(environment, World.Resource<SceneEnvironment>());
        Assert.Equal((AmbientSource.Sky, 0.5f), (environment.AmbientSource, environment.AmbientEnergy));

        Applied(Edit("level.mfscene", Scene(At("a", 0))));
        Assert.False(World.HasResource<SceneEnvironment>() && World.Resource<SceneEnvironment>() is not null);
    }

    [Fact]
    public void AFileThatCannotBeReadLeavesTheGameAsItIs()
    {
        var level = Start(Scene(At("crate", 1)));

        var result = Assert.Single(Edit("level.mfscene", """{ "format": 3, "entities": [ { "id": "crate", "components": { "Nonsense": {} } } ] }"""));
        Assert.True(result.Failed);
        Assert.Contains("Nonsense", result.Effect, StringComparison.Ordinal);
        Assert.Equal(1, World.Read<LocalTransform>(level["crate"]).Translation.X);

        Applied(Edit("level.mfscene", Scene(At("crate", 2)))); // mended
        Assert.Equal(2, World.Read<LocalTransform>(level["crate"]).Translation.X);
    }

    [Fact]
    public void AModelsMeshesGetTheNewShapeWhereverTheyAre()
    {
        static string Triangle(float size) => FormattableString.Invariant($"o leaf\nv 0 0 0\nv {size} 0 0\nv 0 {size} 0\nvn 0 0 1\nf 1//1 2//1 3//1\n");
        Build("leaf.obj", Triangle(1));
        var model = ResourceLoader.Load<EntityScene>("Assets/leaf.obj");
        World.Spawn(model.Prefab);
        var mesh = MeshOf();
        Assert.Equal(1, mesh.Bounds.Size.X, 3);
        var version = mesh.Version;

        Applied(Edit("leaf.obj", Triangle(4)));

        Assert.Same(mesh, MeshOf());
        Assert.Equal(4, mesh.Bounds.Size.X, 3);
        Assert.NotEqual(version, mesh.Version);

        Mesh MeshOf()
        {
            foreach (var chunk in World.Query<MeshInstance>())
                return World.Read<MeshInstance>(chunk.Entities[0]).Mesh.Value!;
            throw new InvalidOperationException("no mesh");
        }
    }

    [Fact]
    public void ATextureIsReadAgainWithItsSettings()
    {
        byte[] Image(int size)
        {
            var path = Path.Combine(_root, "image.png");
            Png.WriteRgba8(path, size, size, new byte[size * size * 4]);
            return File.ReadAllBytes(path);
        }

        Build("rock.png", Image(2));
        var texture = ResourceLoader.Load<Texture2D>("Assets/rock.png");
        Assert.Equal(2, texture.Width);
        var version = texture.Version;

        Write("rock.png", Image(8));
        Applied(_reload.ReloadAll());
        Assert.Equal(8, texture.Width);
        Assert.NotEqual(version, texture.Version);

        Applied(Edit("rock.png.mfmeta", """{ "format": 2, "uid": "tex_000000000001", "settings": { "mipmaps": false } }"""));
        Assert.False(texture.ImportSettings.Mipmaps);
    }

    [Fact]
    public void AShaderIsReloadedWhenItsBuildIsDone()
    {
        var demo = Path.Combine(ExtractionTests.FindRepositoryRoot()!, "Examples", "Demo", "Assets", "Shaders");
        foreach (var file in Directory.EnumerateFiles(demo, "ground.slang*"))
            Build(Path.GetFileName(file).Replace("ground", "x", StringComparison.Ordinal), File.ReadAllBytes(file));
        var shader = ResourceLoader.Load<Shader>("Assets/x.slang");
        var uniforms = shader.Uniforms.Select(static u => u.Name).ToArray();

        var changed = new List<string>();
        foreach (var file in Directory.EnumerateFiles(demo, "dissolve.slang*"))
        {
            var name = Path.GetFileName(file).Replace("dissolve", "x", StringComparison.Ordinal);
            if (name == "x.slang")
                continue; // the source is compiled where there is a slangc: not what this is about
            Write(name, File.ReadAllBytes(file));
            changed.Add(Path.Combine(_source, name));
        }

        var result = Assert.Single(_reload.Reload(changed), static result => result.Path == "Assets/x.slang");
        Assert.False(result.Failed, result.Effect);
        Assert.Equal(1, shader.Version);
        Assert.NotEqual(uniforms, shader.Uniforms.Select(static u => u.Name));
    }

    [Fact]
    public void ATranslationIsCompiledAndRead()
    {
        var before = Tr.CurrentLocale;
        try
        {
            Tr.Configure(new LocalizationOptions { LocaleDirectory = Path.Combine(_root, "bin", "Assets", "locale") }, "de");
            Applied(Edit("locale/de/LC_MESSAGES/messages.po", "msgid \"\"\nmsgstr \"Language: de\\n\"\n\nmsgid \"Play\"\nmsgstr \"Spielen\"\n"));
            Tr.SetLocale("de");
            Assert.Equal("Spielen", Tr._("Play"));

            Applied(Edit("locale/de/LC_MESSAGES/messages.po", "msgid \"\"\nmsgstr \"Language: de\\n\"\n\nmsgid \"Play\"\nmsgstr \"Los\"\n"));
            Assert.Equal("Los", Tr._("Play"));

            Assert.True(Assert.Single(Edit("locale/de/LC_MESSAGES/messages.po", "msgid \"Play\nmsgstr")).Failed);
            Assert.Equal("Los", Tr._("Play"));
        }
        finally
        {
            Tr.Configure(new LocalizationOptions(), before);
        }
    }

    [Fact]
    public void AWatchedFileReloadsByItselfAndWatchingAllocatesNothing()
    {
        Build("level.mfscene", Scene(At("crate", 1)));
        using var watching = new AssetHotReload(_tree, [_source]);
        _tree.ChangeSceneToFile(Level);
        watching.Update(0f);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                watching.Update(0.016f);
        }));

        Write("level.mfscene", System.Text.Encoding.UTF8.GetBytes(Scene(At("crate", 6))));
        var crate = World.Resource<SceneEntities>()["crate"];
        var waited = Stopwatch.StartNew();
        while (World.Read<LocalTransform>(crate).Translation.X != 6 && waited.Elapsed < TimeSpan.FromSeconds(60))
        {
            Thread.Sleep(10);
            watching.Update(0.01f);
        }

        Assert.Equal(6, World.Read<LocalTransform>(crate).Translation.X);
    }
}
