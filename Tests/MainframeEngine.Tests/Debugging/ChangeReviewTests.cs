extern alias DevTools;

using System.Numerics;
using System.Text.Json.Nodes;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;
using EditColors = DevTools::MainframeEngine.DevTools.Colors;

namespace MainframeEngine.Tests.Debugging;

/// <summary>Keeping and reverting what was changed in edit mode (docs/tools/edit-mode.md#keeping-changes, issue #414).</summary>
[Collection(nameof(SerialResources))]
public sealed class ChangeReviewTests : IDisposable
{
    private const string Level = """
        {
          "format": 3,
          "uid": "scn_0000000000aa",
          "resources": {
            "BoxMesh_aaaaa": { "type": "BoxMesh", "props": { "Size": [2, 2, 2] } },
            "Paint": { "type": "StandardMaterial3D", "v": 2, "props": { "Roughness": 0.25 } },
            "Rock": { "ref": "res_000000000001", "path": "Assets/rock.mfres" },
            "Lamp": { "path": "Assets/lamp.mfscene" }
          },
          "entities": [
            {
              "id": "crate",
              "components": {
                "GlobalTransform": {},
                "LocalTransform": { "Translation": [1, 0, 0] },
                "MeshInstance": { "Mesh": { "res": "BoxMesh_aaaaa" }, "Material": { "res": "Paint" } }
              }
            },
            { "id": "lid", "parent": "crate", "components": { "LocalTransform": { "Translation": [0, 1, 0] } } },
            { "components": { "LocalTransform": { "Translation": [5, 0, 0] }, "OmniLightSource": { "Energy": 2 } } },
            { "id": "stone", "components": { "LocalTransform": {}, "MeshInstance": { "Mesh": { "res": "BoxMesh_aaaaa" }, "Material": { "res": "Rock" } } } },
            { "id": "left", "scene": { "res": "Lamp" }, "components": { "LocalTransform": { "Translation": [8, 0, 0] } } }
          ]
        }
        """;

    private const string Lamp = """
        {
          "format": 3,
          "entities": [
            { "id": "post", "components": { "LocalTransform": {} } },
            { "id": "bulb", "parent": "post", "components": { "LocalTransform": { "Translation": [0, 2, 0] }, "OmniLightSource": { "Energy": 3 } } }
          ]
        }
        """;

    private const string Rock = """{ "format": 1, "uid": "res_000000000001", "type": "StandardMaterial3D", "v": 2, "props": { "Roughness": 0.5 } }""";

    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private readonly string _root = Directory.CreateTempSubdirectory("mf-review").FullName;
    private readonly string _source;
    private readonly SceneTree _tree = new();
    private readonly AssetHotReload _reload;
    private readonly EditMode _mode;

    public ChangeReviewTests()
    {
        _source = Path.Combine(_root, "project", "Assets");
        var output = Path.Combine(_root, "bin", "Assets");
        Directory.CreateDirectory(_source);
        Directory.CreateDirectory(output);
        foreach (var (name, text) in new[] { ("level.mfscene", Level), ("lamp.mfscene", Lamp), ("rock.mfres", Rock) })
        {
            var laidOut = SceneJsonLayout.Format(System.Text.Encoding.UTF8.GetBytes(text)); // as the engine writes them, so that a difference is one of content
            File.WriteAllBytes(Path.Combine(_source, name), laidOut);
            File.Copy(Path.Combine(_source, name), Path.Combine(output, name));
        }

        AssetDatabase.Current = new AssetDatabase(Path.Combine(_root, "bin"));
        ResourceLoader.ClearCache();
        _reload = new AssetHotReload(_tree, [_source], watch: false);
        _tree.ChangeSceneToFile("Assets/level.mfscene");
        _reload.Update(0f);
        _mode = new EditMode(_tree);
    }

    public void Dispose()
    {
        _mode.Inspector.History.Clear(); // or it would be put on a list
        _mode.Dispose();
        _reload.Dispose();
        _tree.Shutdown();
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_root, recursive: true);
    }

    private World World => _tree.World;

    private SceneEntities Scene => World.Resource<SceneEntities>();

    private static ComponentSlot Component<T>(World world, Entity entity) => new(world, entity, ComponentSchemas.Find(typeof(T))!);

    // As the inspector does it.
    private void Set<T>(Entity entity, string field, object value)
    {
        var slot = FieldSlot.Of(Component<T>(World, entity)).First(slot => slot.Name == field);
        var before = slot.Get();
        slot.Set(value);
        _mode.Inspector.History.Add(new ValueChange(slot, before, slot.Get(), FilePlace.Of(World, entity)));
    }

    private void Set(Resource resource, string property, object value)
    {
        var slot = PropertySlot.Of(resource).First(slot => slot.Name == property);
        var before = slot.Get();
        slot.Set(value);
        _mode.Inspector.History.Add(new ValueChange(slot, before, value, null));
    }

    private Entity Pasted(Entity source)
    {
        _mode.Select(source);
        _mode.Copy();
        _mode.Paste();
        return _mode.Selected;
    }

    private void Delete(Entity entity)
    {
        _mode.Select(entity);
        _mode.Delete();
    }

    private string Text(string file) => File.ReadAllText(Path.Combine(_source, file));

    // The lines that are only in one of the two.
    private static (string[] Gone, string[] New) Difference(string before, string now)
    {
        var (a, b) = (before.Split('\n').Select(static line => line.TrimEnd(',')).ToArray(), now.Split('\n').Select(static line => line.TrimEnd(',')).ToArray());
        return ([.. a.Except(b).Select(static line => line.Trim())], [.. b.Except(a).Select(static line => line.Trim())]);
    }

    private JsonObject Edits() => JsonNode.Parse(File.ReadAllText(Assert.Single(Directory.GetFiles(Path.Combine(_root, "project", "edits"))))) is JsonObject root ? root : throw new InvalidDataException();

    private int Count => _mode.Review.Rows.Count;

    [Fact]
    public void KeepOneRevertTwo()
    {
        var (crate, stone, light) = (Scene["crate"], Scene["stone"], Scene.All[2]);
        var before = Text("level.mfscene");
        Set<LocalTransform>(crate, "Translation", new Vector3(3, 4, 5));
        Set<LocalTransform>(crate, "Translation", new Vector3(3, 4, 6));
        Set<LocalTransform>(stone, "Scale", new Vector3(2));
        Set<OmniLightSource>(light, "Energy", 9f);
        World.Get<LocalTransform>(stone).Translation = new Vector3(0, -1, 0); // the game went on

        _mode.ToggleReview();
        Assert.Equal(3, Count);
        Assert.Equal(("crate", "LocalTransform.Translation", "1, 0, 0 » 3, 4, 6"), (_mode.Review.Rows[0].Owner, _mode.Review.Rows[0].What, _mode.Review.Rows[0].Values));
        _mode.Review.Toggle(1);
        _mode.Review.Toggle(2);
        _mode.KeepSelected();

        Assert.Equal(0, Count);
        var (gone, added) = Difference(before, Text("level.mfscene"));
        Assert.Equal(["\"Translation\": [1, 0, 0]"], gone);
        Assert.Equal(["\"Translation\": [3, 4, 6]"], added);
        Assert.Equal(new Vector3(3, 4, 6), World.Read<LocalTransform>(crate).Translation);
        Assert.Equal((Vector3.One, new Vector3(0, -1, 0)), (World.Read<LocalTransform>(stone).Scale, World.Read<LocalTransform>(stone).Translation));
        Assert.Equal(2f, World.Read<OmniLightSource>(light).Energy);
        Assert.Contains("1 change written to Assets/level.mfscene", _mode.Review.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "project", "edits")));

        // And it is there after the level is loaded again.
        _tree.ChangeSceneToFile("Assets/level.mfscene");
        Assert.Equal(new Vector3(3, 4, 6), World.Read<LocalTransform>(Scene["crate"]).Translation);
    }

    [Fact]
    public void AnEntityWithoutAnIdIsFoundByItsPlace()
    {
        Set<OmniLightSource>(Scene.All[2], "Energy", 9f);
        _mode.KeepAll();
        Assert.Equal(9f, JsonNode.Parse(Text("level.mfscene"))!["entities"]![2]!["components"]!["OmniLightSource"]!["Energy"]!.GetValue<float>());
    }

    [Fact]
    public void WhatIsBackAsItWasIsNoChange()
    {
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(3, 4, 5));
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(1, 0, 0));
        Delete(Pasted(Scene["crate"]));
        _mode.Review.Update();
        Assert.Equal(0, Count);
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(3, 4, 5));
        _mode.Inspector.Undo();
        _mode.Review.Update();
        Assert.Equal(0, Count);
    }

    [Fact]
    public void ARevertedDeletionBringsTheEntityBackWithItsFormerValues()
    {
        var before = Text("level.mfscene");
        var (crate, lid) = (Scene["crate"], Scene["lid"]);
        Set<LocalTransform>(crate, "Translation", new Vector3(3, 4, 5));
        Delete(crate);
        _mode.Review.Update();
        Assert.Equal(("crate", "deleted"), (Assert.Single(_mode.Review.Rows).Owner, _mode.Review.Rows[0].Values));
        _mode.RevertAll();
        Assert.Equal(new Vector3(1, 0, 0), World.Read<LocalTransform>(crate).Translation);
        Assert.Equal(crate, World.Read<Parent>(lid).Value);
        Assert.Equal(before, Text("level.mfscene"));
    }

    [Fact]
    public void AKeptDeletionTakesWhatIsAttachedAndWhatOnlyItUsed()
    {
        Delete(Scene["crate"]);
        _mode.KeepAll();
        var root = JsonNode.Parse(Text("level.mfscene"))!;
        Assert.Equal([null, "stone", "left"], root["entities"]!.AsArray().Select(static entity => entity!["id"]?.GetValue<string>()));
        Assert.Equal(["BoxMesh_aaaaa", "Rock", "Lamp"], root["resources"]!.AsObject().Select(static pair => pair.Key)); // the stone has the mesh as well
        Assert.True(Scene.Find("crate").IsNull);
    }

    [Fact]
    public void AKeptPasteIsAnEntityOfTheScene()
    {
        var count = World.EntityCount;
        var copy = Pasted(Scene["crate"]);
        Set<LocalTransform>(copy, "Translation", new Vector3(0, 0, 7));
        World.Get<LocalTransform>(copy).Translation = new Vector3(0, -50, 0); // it fell since
        _mode.Review.Update();
        Assert.Equal("pasted", Assert.Single(_mode.Review.Rows).Values);
        _mode.KeepAll();

        var made = Scene["crate 2"];
        Assert.Equal(made, _mode.Selected);
        Assert.Equal(new Vector3(0, 0, 7), World.Read<LocalTransform>(made).Translation);
        Assert.Equal(count + 2, World.EntityCount); // with its lid, and nothing twice
        World.Hierarchy.Update();
        Assert.Single(World.Hierarchy.ChildrenOf(made).ToArray());
        var entity = JsonNode.Parse(Text("level.mfscene"))!["entities"]!.AsArray().Single(static it => it!["id"]?.GetValue<string>() == "crate 2")!;
        Assert.Equal("Paint", entity["components"]!["MeshInstance"]!["Material"]!["res"]!.GetValue<string>()); // the same one, not a copy

        // It can be changed again at once.
        Set<LocalTransform>(made, "Translation", new Vector3(0, 0, 8));
        _mode.KeepAll();
        Assert.Contains("[0, 0, 8]", Text("level.mfscene"), StringComparison.Ordinal);
    }

    [Fact]
    public void ACopyOfASceneWithinTheSceneRefersToItToo()
    {
        Set<OmniLightSource>(Scene["left/bulb"], "Energy", 5f); // a part of it is said as an override
        var copy = Pasted(Scene["left"]);
        World.Hierarchy.Update();
        Set<OmniLightSource>(Assert.Single(World.Hierarchy.ChildrenOf(copy).ToArray()), "Energy", 6f);
        _mode.KeepAll();
        var entities = JsonNode.Parse(Text("level.mfscene"))!["entities"]!.AsArray();
        Assert.Equal(6, entities.Count);
        Assert.Equal(5f, entities[4]!["overrides"]!["bulb"]!["OmniLightSource"]!["Energy"]!.GetValue<float>());
        Assert.Equal("Lamp", entities[5]!["scene"]!["res"]!.GetValue<string>());
        Assert.Equal(6f, World.Read<OmniLightSource>(Scene["left 2/bulb"]).Energy);
        Assert.Equal(Lamp.ReplaceLineEndings("").Replace(" ", "", StringComparison.Ordinal), Text("lamp.mfscene").ReplaceLineEndings("").Replace(" ", "", StringComparison.Ordinal));
    }

    [Fact]
    public void ResourcesAreWrittenWhereTheyAre()
    {
        var paint = (StandardMaterial3D)World.Read<MeshInstance>(Scene["crate"]).Material.Value!;
        var rock = (StandardMaterial3D)World.Read<MeshInstance>(Scene["stone"]).Material.Value!;
        Set(paint, "Roughness", 0.75f);
        Set(rock, "Roughness", 0.125f);
        _mode.KeepAll();
        Assert.Equal(0.75f, JsonNode.Parse(Text("level.mfscene"))!["resources"]!["Paint"]!["props"]!["Roughness"]!.GetValue<float>());
        Assert.Equal(0.125f, JsonNode.Parse(Text("rock.mfres"))!["props"]!["Roughness"]!.GetValue<float>());
        Assert.Equal(0.75f, ((StandardMaterial3D)World.Read<MeshInstance>(Scene["crate"]).Material.Value!).Roughness);
        Assert.Same(rock, World.Read<MeshInstance>(Scene["stone"]).Material.Value);

        // The mesh was not touched, and the file was read again since: it is still known which one it is.
        var mesh = World.Read<MeshInstance>(Scene["crate"]).Mesh.Value!;
        Set(mesh, "Size", new Vector3(1, 1, 1));
        _mode.KeepAll();
        Assert.Contains("\"Size\": [1, 1, 1]", Text("level.mfscene"), StringComparison.Ordinal);
    }

    [Fact]
    public void AColourIsListedAsItsHexDigitsUnderTheEntityThatHasIt()
    {
        var paint = (StandardMaterial3D)World.Read<MeshInstance>(Scene["crate"]).Material.Value!;
        var slot = PropertySlot.Of(paint).First(static slot => slot.Name == nameof(StandardMaterial3D.AlbedoColor));
        slot.Set(EditColors.With(slot.Get()!, new Vector4(1f, 0.4f, 0f, 1f)));
        _mode.Inspector.History.Add(new ValueChange(slot, EditColors.With(slot.Get()!, Vector4.One), slot.Get(), null) { SeenOn = "crate" });
        _mode.Review.Update();
        var row = Assert.Single(_mode.Review.Rows);
        Assert.Equal(("crate", "StandardMaterial3D.AlbedoColor", "#ffffff » #ff6600"), (row.Owner, row.What, row.Values));
    }

    [Theory]
    [InlineData(1f, 0.4f, 0f, 0.5f, "#ff6600 50%")]
    [InlineData(2.5f, 1f, 0f, 1f, "2.5, 1, 0")] // brighter than white
    public void AColourSaysWhatHexDigitsDoNot(float red, float green, float blue, float alpha, string text) => Assert.Equal(text, EditColors.Show(new Vector4(red, green, blue, alpha)));

    [Fact]
    public void AMaterialMadeUniqueIsOneMoreInTheFile()
    {
        var stone = Scene["stone"];
        var unique = (StandardMaterial3D)World.Read<MeshInstance>(stone).Material.Value!.Duplicate();
        Set<MeshInstance>(stone, "Material", ResourceHandle.Of<Material>(unique));
        Set(unique, "Roughness", 0.875f);
        _mode.Review.Update();
        Assert.Single(_mode.Review.Rows); // what was changed on it comes with it
        _mode.KeepAll();
        var root = JsonNode.Parse(Text("level.mfscene"))!;
        var key = root["entities"]![3]!["components"]!["MeshInstance"]!["Material"]!["res"]!.GetValue<string>();
        Assert.Equal(0.875f, root["resources"]![key]!["props"]!["Roughness"]!.GetValue<float>());
        Assert.Null(root["resources"]!["Rock"]); // nobody else had it
        Assert.Contains("0.5", Text("rock.mfres"), StringComparison.Ordinal);
    }

    [Fact]
    public void ComponentsAreAddedAndRemoved()
    {
        var (crate, stone) = (Scene["crate"], Scene["stone"]);
        var added = new ComponentSwitch(World, crate, ComponentSchemas.Find(typeof(OmniLightSource))!);
        _mode.Inspector.History.Add(new ComponentChange(added, null, added.New(), FilePlace.Of(World, crate)));
        Set<OmniLightSource>(crate, "Energy", 7f);
        var removed = new ComponentSwitch(World, stone, ComponentSchemas.Find(typeof(MeshInstance))!);
        var place = FilePlace.Of(World, stone);
        _mode.Inspector.History.Add(new ComponentChange(removed, removed.Schema.Box(World, stone), null, place));
        removed.Apply(null);
        _mode.Review.Update();
        Assert.Equal(["added", "removed"], _mode.Review.Rows.Select(static row => row.Values));
        _mode.KeepAll();
        var entities = JsonNode.Parse(Text("level.mfscene"))!["entities"]!;
        Assert.Equal("""{"Energy":7}""", entities[0]!["components"]!["OmniLightSource"]!.ToJsonString());
        Assert.Null(entities[3]!["components"]!["MeshInstance"]);
        Assert.Equal(7f, World.Read<OmniLightSource>(crate).Energy);
    }

    [Fact]
    public void WhatCodeMadeGoesIntoAPatchFile()
    {
        var before = Text("level.mfscene");
        var paint = new StandardMaterial3D { Roughness = 0.5f };
        var house = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh())) { Material = ResourceHandle.Of<Material>(paint) });
        Set<LocalTransform>(house, "Translation", new Vector3(4, 5, 6));
        Set(paint, "Roughness", 1f);
        _mode.KeepAll();
        Assert.Equal(before, Text("level.mfscene"));
        Assert.Equal(new Vector3(4, 5, 6), World.Read<LocalTransform>(house).Translation); // it stays in the game

        var edits = Edits();
        Assert.Equal("Assets/level.mfscene", edits["scene"]!.GetValue<string>());
        var (place, look) = (edits["edits"]![0]!, edits["edits"]![1]!);
        Assert.Equal((EntityList.NameOf(World, house), "LocalTransform", "Translation"), (place["entity"]!.GetValue<string>(), place["component"]!.GetValue<string>(), place["field"]!.GetValue<string>()));
        Assert.Equal(("[1,2,3]", "[4,5,6]"), (place["before"]!.ToJsonString(), place["after"]!.ToJsonString()));
        Assert.Equal(("StandardMaterial3D", "Roughness", 0.5f, 1f), (look["resource"]!.GetValue<string>(), look["property"]!.GetValue<string>(), look["before"]!.GetValue<float>(), look["after"]!.GetValue<float>()));
        Assert.Equal(EntityList.NameOf(World, house), Assert.Single(look["usedBy"]!.AsArray())!.GetValue<string>());
    }

    [Fact]
    public void APartOfAnotherSceneCannotBeLeftOut()
    {
        Delete(Scene["left/bulb"]);
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(3, 4, 5));
        _mode.KeepAll();
        Assert.Contains("[3, 4, 5]", Text("level.mfscene"), StringComparison.Ordinal);
        Assert.Equal(("left/bulb", "deleted"), (Edits()["edits"]![0]!["entity"]!.GetValue<string>(), Edits()["edits"]![0]!["change"]!.GetValue<string>()));
        Assert.Equal("a part of another scene or a model cannot be left out", Edits()["edits"]![0]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public void ChangesOutliveTheScene()
    {
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(3, 4, 5));
        _tree.ChangeSceneToFile("Assets/lamp.mfscene");
        _tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
        _mode.KeepAll();
        Assert.Contains("[3, 4, 5]", Text("level.mfscene"), StringComparison.Ordinal);
    }

    [Fact]
    public void AFileThatCannotBeWrittenLeavesEverythingAsItIs()
    {
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(3, 4, 5));
        File.WriteAllText(Path.Combine(_source, "level.mfscene"), "{ half");
        _mode.KeepAll();
        Assert.Equal(1, Count);
        Assert.StartsWith("Nothing was kept or reverted", _mode.Review.Message, StringComparison.Ordinal);
        Assert.Equal("{ half", Text("level.mfscene"));
        Assert.True(_mode.Inspector.History.CanUndo);
    }

    [Fact]
    public void AGameThatEndsAsksFirstAndLosesNothing()
    {
        var quits = 0;
        _tree.QuitRequested += _ => quits++;
        Assert.True(_mode.MayQuit());
        Set<LocalTransform>(Scene["crate"], "Translation", new Vector3(3, 4, 5));
        Assert.False(_mode.MayQuit());
        Assert.True(_mode.Review.IsOpen);
        Assert.False(_mode.MayQuit()); // the same click
        _mode.Update(1f / 60f);
        Assert.True(_mode.MayQuit()); // closed once more
        _mode.ToggleReview(); // "Not now"
        Assert.Equal(1, quits);
        Assert.True(_mode.MayQuit());
        _mode.Dispose();
        Assert.Equal("[3,4,5]", Edits()["edits"]![0]!["after"]!.ToJsonString());
    }
}
