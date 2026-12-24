using System.Drawing;
using System.Numerics;
using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Resources;

using Color = System.Drawing.Color;

/// <summary>
/// What scene and resource files have in common (docs/assets/scene-serialization.md): the values, the layout, the names of the
/// resources in a file, and the loader's cache and the asset database, which are of the process: serial. Each test has a project folder of its own.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class ResourceFileTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-resource-tests", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public ResourceFileTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_project, recursive: true);
    }

    private string ContentPath(string relative) => Path.Combine(_project, AssetDatabase.ContentFolder, relative);

    private static JsonElement Json(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes);
        return doc.RootElement.Clone();
    }

    private T SaveAndLoad<T>(T resource) where T : Resource
    {
        var uid = ResourceSaver.Save(resource, ContentPath("Copy.mfres"));
        ResourceLoader.ClearCache();
        return ResourceLoader.Load<T>(uid);
    }

    private T Read<T>(string json) where T : Resource
    {
        File.WriteAllText(ContentPath("Written.mfres"), json);
        ResourceLoader.ClearCache();
        return ResourceLoader.Load<T>(ContentPath("Written.mfres"));
    }

    private JsonElement Saved(Resource resource)
    {
        ResourceSaver.Save(resource, ContentPath("Saved.mfres"));
        return Json(File.ReadAllBytes(ContentPath("Saved.mfres")));
    }

    // An entity each, with the first called "first".
    private static EntityScene SceneOf(params TestResource[] resources)
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>();
        foreach (var resource in resources)
        {
            var entity = world.Spawn(new HoldsResource(ResourceHandle.Of(resource)));
            ids.TryAdd("first", entity);
        }

        return EntityScene.FromWorld(world, ids);
    }

    private static string[] ResourceKeys(JsonElement file) => [.. file.GetProperty("resources").EnumerateObject().Select(static it => it.Name)];

    // Values

    [Fact]
    public void EveryPropertyTypeRoundTrips()
    {
        var shared = new TestResource { Value = 42, Label = "shared" };
        var source = new AllTypesResource
        {
            Flag = true,
            Byte = 200,
            Int = -5,
            Long = long.MaxValue,
            UInt = uint.MaxValue,
            ULong = ulong.MaxValue,
            Short = short.MinValue,
            Float = 0.1f,
            Double = Math.PI,
            Text = "line 1\nline \"2\" ünïcode",
            NullableText = null,
            Mode = TestMode.Third,
            Flags = TestFlags.A | TestFlags.C,
            Vec2 = new Vector2(1.5f, -2.25f),
            Vec4 = new Vector4(float.Epsilon, float.MaxValue, -0f, 1e-30f),
            Quat = Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, 0.9f)),
            Tint = Color.FromArgb(10, 230, 120, 80),
            Xform = Transform3D.FromTrs(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1f), new Vector3(2)),
            Xform2D = Transform2D.FromTrs(new Vector2(4, 5), 0.25f, Vector2.One),
            Weights = [1f, 2.5f, float.PositiveInfinity],
            Tags = ["a", "b"],
            Data = new TestResource { Value = 1, Next = shared },
            DataList = [shared, new TestResource { Value = 3 }],
            Field = 99,
        };

        var copy = SaveAndLoad(source);

        var info = TypeRegistry.Get(typeof(AllTypesResource))!;
        foreach (var property in info.Properties.Where(p => !typeof(Resource).IsAssignableFrom(p.ValueType)
                                                             && p.ValueType != typeof(List<TestResource>)))
            Assert.True(property.ValueEquals(source, copy), $"{property.Name}: {property.GetValue(source)} != {property.GetValue(copy)}");

        // Resources: same structure, and a resource used twice is still one shared instance.
        Assert.Equal(1, copy.Data!.Value);
        Assert.Equal(42, copy.Data.Next!.Value);
        Assert.Equal("shared", copy.Data.Next.Label);
        Assert.Same(copy.Data.Next, copy.DataList![0]);
        Assert.Equal(3, copy.DataList[1].Value);
        Assert.NotSame(source.Data, copy.Data);
    }

    [Fact]
    public void OnlyNonDefaultValuesAreWritten()
    {
        var json = Saved(new AllTypesResource());
        Assert.False(json.TryGetProperty("props", out _));
        Assert.False(json.TryGetProperty("resources", out _));

        var props = Saved(new AllTypesResource { Int = 8, Vec2 = new Vector2(0, 1) }).GetProperty("props");
        Assert.Equal(["Int", "Vec2"], props.EnumerateObject().Select(p => p.Name));
        Assert.Equal("[0, 1]", props.GetProperty("Vec2").GetRawText()); // short arrays stay on one line
    }

    [Fact]
    public void ValuesUseReadableEncodings()
    {
        var props = Saved(new AllTypesResource { Mode = TestMode.Second, Flags = TestFlags.A | TestFlags.B, Tint = Color.FromArgb(255, 255, 0, 51) }).GetProperty("props");
        Assert.Equal("Second", props.GetProperty("Mode").GetString());
        Assert.Equal("A, B", props.GetProperty("Flags").GetString());
        Assert.Equal([1f, 0f, 0.2f, 1f], props.GetProperty("Tint").EnumerateArray().Select(e => e.GetSingle()));
    }

    [Fact]
    public void SavedFilesUseLfLineEndingsOnEveryOs()
    {
        // Scene, resource, .mfmeta and index files are committed content: byte-identical on Windows, macOS and Linux.
        var scene = ContentPath("Lf.mfscene");
        SceneOf(new TestResource { Value = 1 }).Save(scene);
        ResourceSaver.Save(new TestResource { Value = 1, Label = "a" }, ContentPath("Lf.mfres"));
        File.WriteAllBytes(ContentPath("lf.png"), [1, 2, 3]);
        var db = new AssetDatabase(_project);
        db.Scan(createMissingMeta: true);
        db.WriteIndex();

        string[] files = [scene, ContentPath("Lf.mfres"), ContentPath("lf.png.mfmeta"), ContentPath(AssetDatabase.IndexFileName)];
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            Assert.Contains((byte)'\n', bytes);
            Assert.DoesNotContain((byte)'\r', bytes);
        }
    }

    // Layout

    [Fact]
    public void LayoutKeepsShortScalarArraysAndReferencesOnOneLine()
    {
        var input = """
            {"a":[1,2.5,-3E-05,true,null],"b":{"res":"Box_1"},"c":[],"d":{},"e":[[1,2],{"x":1}],
             "f":["x\"y","é"],"g":[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17],"h":{"res":"A","other":1}}
            """;
        var expected = """
            {
              "a": [1, 2.5, -3E-05, true, null],
              "b": { "res": "Box_1" },
              "c": [],
              "d": {},
              "e": [
                [1, 2],
                {
                  "x": 1
                }
              ],
              "f": ["x\"y", "é"],
              "g": [
                1,
                2,
                3,
                4,
                5,
                6,
                7,
                8,
                9,
                10,
                11,
                12,
                13,
                14,
                15,
                16,
                17
              ],
              "h": {
                "res": "A",
                "other": 1
              }
            }
            """.ReplaceLineEndings("\n");
        Assert.Equal(expected, Encoding.UTF8.GetString(SceneFormat.FormatJson(Encoding.UTF8.GetBytes(input))));
    }

    [Fact]
    public void LayoutOnlyChangesWhitespace()
    {
        ResourceSaver.Save(new AllTypesResource
        {
            Tags = ["a", "b"],
            Weights = [0.25f, float.NaN],
            Quat = new Quaternion(0, 0.70710677f, 0, 0.70710677f),
            Data = new TestResource { Value = 2, Label = "naïve \"quoted\"" },
        }, ContentPath("Laid.mfres"));
        var laidOut = File.ReadAllBytes(ContentPath("Laid.mfres"));

        Assert.True(JsonElement.DeepEquals(Json(laidOut), Json(SceneFormat.FormatJson(laidOut))));
        Assert.Equal(laidOut, SceneFormat.FormatJson(laidOut)); // idempotent
        Assert.DoesNotContain((byte)'\r', laidOut);
    }

    // What a file calls its resources

    [Fact]
    public void SavingTheSameWorldTwiceWritesTheSameBytes()
    {
        static EntityScene Build() => SceneOf(new TestResource { Value = 1, Next = new TestResource { Value = 2 } }, new TestResource { Value = 3 });

        // Two separately built worlds (new resource objects): keys come from where the resources are used.
        var bytes = Build().ToJson();
        Assert.Equal(bytes, Build().ToJson());

        // Loaded and saved again: the keys come back from the file.
        Assert.Equal(bytes, EntityScene.Parse(bytes).ToJson());
    }

    [Fact]
    public void AddingAResourceDoesNotRenameTheOthers()
    {
        var before = SceneOf(new TestResource { Value = 1 }, new TestResource { Value = 2 }).ToJson();
        using var world = new World();
        world.Spawn(new HoldsResource(ResourceHandle.Of(new TestResource { Value = 0 }))); // found before the others
        EntityScene.Parse(before).Spawn(world);
        var (old, now) = (Json(before), Json(EntityScene.FromWorld(world).ToJson()));

        Assert.Equal(3, ResourceKeys(now).Length);
        Assert.Equal(ResourceKeys(old), ResourceKeys(now).Intersect(ResourceKeys(old)));
        foreach (var key in ResourceKeys(old))
            Assert.True(JsonElement.DeepEquals(old.GetProperty("resources").GetProperty(key), now.GetProperty("resources").GetProperty(key)));
    }

    [Fact]
    public void KeysNameTheTypeAndAreUniqueInTheFile()
    {
        var shared = new TestResource { Value = 9 };
        var file = Saved(new AllTypesResource { Data = shared, DataList = [new TestResource(), new TestResource(), shared] });

        var keys = ResourceKeys(file);
        Assert.Equal(3, keys.Length); // the shared resource is written once
        Assert.All(keys, k => Assert.Matches("^TestResource_[0-9a-z]{5}$", k));
        var props = file.GetProperty("props");
        Assert.Equal(props.GetProperty("Data").GetProperty("res").GetString(), props.GetProperty("DataList")[2].GetProperty("res").GetString());
    }

    // UIDs and the cache

    [Fact]
    public void ExternalResourcesAreReferencedByUidAndShared()
    {
        var resource = new TestResource { Value = 5, Label = "external", Next = new TestResource { Value = 6 } };
        var resourcePath = ContentPath("Data/Stats.mfres");
        var uid = ResourceSaver.Save(resource, resourcePath);
        Assert.StartsWith("res_", uid, StringComparison.Ordinal);
        Assert.True(resource.IsExternal);
        Assert.Equal("Assets/Data/Stats.mfres", resource.ResourcePath);

        var scenePath = ContentPath("Scenes/UsesStats.mfscene");
        SceneOf(resource).Save(scenePath);

        var table = Json(File.ReadAllBytes(scenePath)).GetProperty("resources");
        var reference = table.EnumerateObject().Single().Value;
        Assert.Equal(uid, reference.GetProperty("ref").GetString());
        Assert.Equal("Assets/Data/Stats.mfres", reference.GetProperty("path").GetString());

        ResourceLoader.ClearCache();
        var scene = ResourceLoader.Load<EntityScene>(scenePath);
        using var world = new World();
        var a = world.Read<HoldsResource>(scene.Spawn(world)["first"]).Data.Value!;
        var b = world.Read<HoldsResource>(scene.Spawn(world)["first"]).Data.Value!;
        Assert.Same(a, b);
        Assert.Equal(5, a.Value);
        Assert.Equal(6, a.Next!.Value); // the inline sub-resource of the .mfres
        Assert.Same(a, ResourceLoader.Load<TestResource>(uid));
        Assert.Same(a, ResourceLoader.Load<TestResource>("Assets/Data/Stats.mfres"));
    }

    [Fact]
    public void ReleasingTheLastReferenceEvictsTheResource()
    {
        var uid = ResourceSaver.Save(new TestResource { Value = 1 }, ContentPath("R.mfres"));
        ResourceLoader.ClearCache();

        var first = ResourceLoader.Load<TestResource>(uid);
        var second = ResourceLoader.Load<TestResource>(uid);
        Assert.Same(first, second);
        Assert.Equal(2, first.ReferenceCount);

        first.Release();
        Assert.True(ResourceLoader.IsCached(uid));
        second.Release();
        Assert.False(ResourceLoader.IsCached(uid));
        Assert.Throws<InvalidOperationException>(first.Release);

        var reloaded = ResourceLoader.Load<TestResource>(uid);
        Assert.NotSame(first, reloaded);
    }

    [Fact]
    public void LoadsAndReleasesOnManyThreadsKeepTheCountExact()
    {
        // TreePresets.Load is Load, Clone, Release, from parallel tests: a Release racing another thread's Load once lost
        // a reference (the count dropped outside the cache's lock), and the next Release threw.
        var uid = ResourceSaver.Save(new TestResource { Value = 1 }, ContentPath("Shared.mfres"));
        ResourceLoader.ClearCache();
        var held = ResourceLoader.Load<TestResource>(uid); // keeps it cached, as a parallel holder would

        Parallel.For(0, 8, _ =>
        {
            for (var i = 0; i < 20_000; i++)
                ResourceLoader.Load<TestResource>(uid).Release();
        });

        Assert.Equal(1, held.ReferenceCount);
        held.Release();
        Assert.False(ResourceLoader.IsCached(uid));
    }

    [Fact]
    public void UidsSurviveResavingAndMovingFiles()
    {
        var lamp = ContentPath("Scenes/Lamp.mfscene");
        var uid = SceneOf(new TestResource { Value = 1 }).Save(lamp);
        Assert.Equal(uid, SceneOf(new TestResource { Value = 1 }).Save(lamp)); // stable on re-save
        Assert.True(AssetUid.IsUid(uid));
        Assert.StartsWith("scn_", uid, StringComparison.Ordinal);

        var street = ContentPath("Scenes/Street.mfscene");
        using (var world = new World())
        {
            var it = ResourceLoader.Load<EntityScene>(lamp).Spawn(world);
            EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["west"] = it["first"] }, scenes: [it]).Save(street);
        }

        // Move the inner scene: the outer one's path is out of date, but its UID still finds it.
        AssetDatabase.Current.Move("Assets/Scenes/Lamp.mfscene", "Assets/Moved/Renamed.mfscene");
        ResourceLoader.ClearCache();
        Assert.Equal("Assets/Moved/Renamed.mfscene", AssetDatabase.Current.GetPath(uid));
        using var loaded = new World();
        Assert.Equal(1, loaded.Read<HoldsResource>(ResourceLoader.Load<EntityScene>(street).Spawn(loaded)["west"]).Data.Value!.Value);
        Assert.True(ResourceLoader.IsCached(uid));

        // A fresh database finds it again by scanning.
        var scanned = new AssetDatabase(_project);
        scanned.Scan();
        Assert.Equal("Assets/Moved/Renamed.mfscene", scanned.GetPath(uid));
    }

    [Fact]
    public void AssetDatabaseScansMetaSidecarsAndWritesAnIndex()
    {
        File.WriteAllBytes(ContentPath("icon.png"), [1, 2, 3]);
        // A surface shader's SPIR-V, layout and lock are part of the shader, not assets: no .mfmeta of their own.
        File.WriteAllText(ContentPath("wave.slang"), "import mainframe.canvas;");
        File.WriteAllBytes(ContentPath("wave.slang.vert.spv"), [1]);
        File.WriteAllBytes(ContentPath("wave.slang.frag.spv"), [1]);
        File.WriteAllText(ContentPath("wave.slang.mfspvlock"), "x");
        File.WriteAllText(ContentPath("wave.slang.mflayout.json"), "{}");
        File.WriteAllBytes(ContentPath("wave.slang.shadow-point.vert.spv"), [1]); // a spatial shader's other passes (ADR 0205)
        // Nor is a light-probe bake's coefficients file, which belongs to its .mfres.
        File.WriteAllBytes(ContentPath("lighting.mfprobes"), [1]);
        // Nor is a file being written (a save's or a bake's temporary file); a .mfmeta left for one that is gone is removed.
        File.WriteAllBytes(ContentPath("theme.ogg.baking.wav.tmp"), [1]);
        File.WriteAllText(ContentPath("old.ogg.baking.wav.tmp.mfmeta"), """{"uid":"snd_stale"}""");
        var sceneUid = SceneOf().Save(ContentPath("S.mfscene"));
        // A video timeline carries its own uid (ADR 0241), like a scene.
        File.WriteAllText(ContentPath("Edit.mftimeline"), """{ "version": 1, "uid": "vtl_0123456789ab", "settings": {} }""");

        var db = new AssetDatabase(_project);
        db.Scan(createMissingMeta: true);
        Assert.Equal("Assets/Edit.mftimeline", db.GetPath("vtl_0123456789ab"));
        Assert.False(File.Exists(ContentPath("Edit.mftimeline.mfmeta")));
        Assert.Equal(AssetUid.TimelinePrefix, AssetUid.PrefixForExtension(".mftimeline"));
        var meta = db.ReadOrCreateMeta("Assets/icon.png", create: false)!;
        Assert.StartsWith("tex_", meta.Uid, StringComparison.Ordinal);
        Assert.True(File.Exists(ContentPath("icon.png.mfmeta")));
        Assert.True(File.Exists(ContentPath("wave.slang.mfmeta")));
        Assert.False(File.Exists(ContentPath("wave.slang.vert.spv.mfmeta")));
        Assert.False(File.Exists(ContentPath("wave.slang.frag.spv.mfmeta")));
        Assert.False(File.Exists(ContentPath("wave.slang.mfspvlock.mfmeta")));
        Assert.False(File.Exists(ContentPath("wave.slang.mflayout.json.mfmeta")));
        Assert.False(File.Exists(ContentPath("wave.slang.shadow-point.vert.spv.mfmeta")));
        Assert.False(File.Exists(ContentPath("lighting.mfprobes.mfmeta")));
        Assert.False(File.Exists(ContentPath("theme.ogg.baking.wav.tmp.mfmeta")));
        Assert.False(File.Exists(ContentPath("old.ogg.baking.wav.tmp.mfmeta")));
        Assert.Equal("Assets/icon.png", db.GetPath(meta.Uid));
        Assert.Equal("Assets/S.mfscene", db.GetPath(sceneUid));
        Assert.Equal(meta.Uid, db.GetUid("Assets/icon.png"));

        // A second scan keeps the meta's UID.
        var again = new AssetDatabase(_project);
        again.Scan();
        Assert.Equal("Assets/icon.png", again.GetPath(meta.Uid));

        // Shipped builds read the index instead of scanning.
        db.WriteIndex();
        var index = Json(File.ReadAllBytes(ContentPath(AssetDatabase.IndexFileName)));
        Assert.Equal(1, index.GetProperty("format").GetInt32());
        Assert.Equal("Assets/S.mfscene", index.GetProperty("assets").GetProperty(sceneUid).GetString());

        File.Delete(ContentPath("S.mfscene"));
        var fromIndex = new AssetDatabase(_project);
        fromIndex.Refresh();
        Assert.Equal("Assets/S.mfscene", fromIndex.GetPath(sceneUid)); // came from the index, not a scan
    }

    [Fact]
    public void AssetUidFormat()
    {
        var uid = AssetUid.Generate("scn");
        Assert.Matches("^scn_[0-9a-f]{12}$", uid);
        Assert.True(AssetUid.IsUid(uid));
        Assert.True(AssetUid.IsUid("res_7b21aa90")); // the 8-digit form from the design sketch
        Assert.False(AssetUid.IsUid("Assets/Scenes/Main.mfscene"));
        Assert.False(AssetUid.IsUid("SCN_3f9a1c2e"));
        Assert.Throws<ArgumentException>(() => AssetUid.Generate("toolong"));
        Assert.Equal("aud", AssetUid.PrefixForExtension(".OGG"));
    }

    [Fact]
    public void ResourceDuplicateCopiesValues()
    {
        var original = new TestResource { Value = 3, Label = "x", Next = new TestResource { Value = 4 } };
        var shallow = (TestResource)original.Duplicate();
        var deep = (TestResource)original.Duplicate(deep: true);
        Assert.Equal(3, shallow.Value);
        Assert.Same(original.Next, shallow.Next);
        Assert.NotSame(original.Next, deep.Next);
        Assert.Equal(4, deep.Next!.Value);
    }

    // Versions, and what this version does not know

    [Fact]
    public void OldTypeVersionsAreMigratedOnLoad()
    {
        var old = Read<MigratedResource>("""{ "format": 1, "type": "MigratedResource", "v": 1, "props": { "Velocity": 3.5, "Size": 2 } }""");
        Assert.Equal(3.5f, old.Speed);
        Assert.Equal(new Vector3(2), old.Size);

        var saved = Saved(old);
        Assert.Equal(3, saved.GetProperty("v").GetInt32());
        Assert.True(saved.GetProperty("props").TryGetProperty("Speed", out _));
    }

    [Fact]
    public void UnknownTypesArePreserved()
    {
        const string json = """
            { "format": 1, "type": "Gone", "v": 2, "props": { "Health": 100, "Next": { "res": "1" } },
              "resources": { "1": { "type": "TestResource", "props": { "Value": 4 } } } }
            """;
        var gone = Read<MissingResource>(json);
        Assert.Equal("Gone", gone.OriginalType);
        var file = Saved(gone);
        Assert.Equal(("Gone", 2, 100), (file.GetProperty("type").GetString(), file.GetProperty("v").GetInt32(), file.GetProperty("props").GetProperty("Health").GetInt32()));
        var next = file.GetProperty("props").GetProperty("Next").GetProperty("res").GetString()!;
        Assert.Equal(4, file.GetProperty("resources").GetProperty(next).GetProperty("props").GetProperty("Value").GetInt32());

        // Whoever needs one of a certain type has none.
        using var world = new World();
        var holder = EntityScene.Parse("""
            { "format": 3, "resources": { "1": { "type": "Gone" } }, "entities": [ { "components": { "HoldsResource": { "Data": { "res": "1" } } } } ] }
            """u8.ToArray()).Spawn(world).All[0];
        Assert.Null(world.Read<HoldsResource>(holder).Data.Value);
    }

    [Fact]
    public void UnknownPropertiesAreIgnoredAndBadValuesReportTheirLocation()
    {
        Assert.Equal(1, Read<TestResource>("""{ "type": "TestResource", "props": { "Gone": 1, "Value": 1 } }""").Value);
        var e = Assert.Throws<InvalidDataException>(() => Read<AllTypesResource>("""{ "type": "AllTypesResource", "props": { "Vec4": [1, 2] } }"""));
        Assert.Contains("AllTypesResource.Vec4", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CommentsAndTrailingCommasAreTolerated() =>
        Assert.Equal(3, Read<TestResource>("""
            // hand-edited
            { "type": "TestResource", "props": { "Value": 3, }, }
            """).Value);
}
