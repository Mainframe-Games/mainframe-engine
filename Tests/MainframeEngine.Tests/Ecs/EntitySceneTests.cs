using System.Numerics;
using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Scene files of entities (docs/assets/entity-scenes.md). Serial with the other tests of the resource cache.</summary>
[Collection(nameof(SerialResources))]
public sealed partial class EntitySceneTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-entity-scenes", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public EntitySceneTests()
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

    [Component]
    internal struct SceneHealth()
    {
        public int Points = 100;
        public float? Shield;
        public Vector3 Home;
        internal int Hits;
    }

    [Component]
    internal struct SceneAim : IEntityReferences
    {
        public Entity Target;

        public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Target);
    }

    [Component, TypeName("Enemy")]
    internal struct SceneEnemyTag : ITag;

    [Component, SerializedVersion(3)]
    internal struct SceneFuel
    {
        public float Litres;

        [SerializedMigration(1)]
        internal static void FromTank(PropertyBag bag) => bag.Rename("Tank", "Amount");

        [SerializedMigration(2)]
        internal static void FromAmount(PropertyBag bag) => bag.Rename("Amount", "Litres");
    }

    [Component]
    internal struct SceneOrbit
    {
        public Vector3D Centre;
        public Vector2D Radii;
        public double Period;
    }

    internal struct SceneUnsaved
    {
        public int Value;
    }

    private static EntityScene Parse(string json) => EntityScene.Parse(Encoding.UTF8.GetBytes(json));

    private void Write(string path, string json)
    {
        var full = Path.Combine(_project, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, json);
    }

    [Fact]
    public void AFileSpawnsItsEntities()
    {
        var scene = Parse("""
            {
              "format": 3,
              "resources": { "box": { "type": "BoxMesh", "props": { "Size": [2, 2, 2] } } },
              "entities": [
                { "id": "guard", "components": { "SceneAim": { "Target": "crate" }, "SceneHealth": { "Shield": 0.5 }, "Enemy": {} } },
                { "id": "crate", "components": { "LocalTransform": { "Translation": [1, 2, 3] }, "MeshInstance": { "Mesh": { "res": "box" } } } },
                { "id": "lid", "parent": "crate", "components": { "LocalTransform": {} } },
                { "components": { "Body3D": { "Mode": "Static" } } }
              ]
            }
            """);
        using var world = new World();
        world.Spawn();
        var entities = scene.Spawn(world);

        Assert.Equal(4, entities.All.Length);
        var guard = entities["guard"];
        Assert.Equal(entities["crate"], world.Read<SceneAim>(guard).Target);
        Assert.Equal(100, world.Read<SceneHealth>(guard).Points);
        Assert.Equal(0.5f, world.Read<SceneHealth>(guard).Shield);
        Assert.True(world.Has<SceneEnemyTag>(guard));
        var crate = entities["crate"];
        Assert.Equal(new LocalTransform(new Vector3(1, 2, 3)), world.Read<LocalTransform>(crate));
        Assert.Equal(new Vector3(2, 2, 2), Assert.IsType<BoxMesh>(world.Read<MeshInstance>(crate).Mesh.Value).Size);
        Assert.True(world.Read<MeshInstance>(crate).Visible);
        Assert.Equal(crate, world.Read<Parent>(entities["lid"]).Value);
        Assert.True(world.Has<GlobalTransform>(crate));
        Assert.True(world.Has<GlobalTransform>(entities["lid"]));
        Assert.True(entities.Find("nobody").IsNull);
        Assert.Contains("guard, crate, lid", Assert.Throws<KeyNotFoundException>(() => entities["nobody"]).Message);

        // A second copy refers to its own entities.
        var second = scene.Spawn(world);
        Assert.Equal(second["crate"], world.Read<SceneAim>(second["guard"]).Target);
        entities.Despawn(world);
        Assert.False(world.IsAlive(crate));
        Assert.True(world.IsAlive(second["crate"]));
    }

    [Fact]
    public void AWorldSavesAndComesBackTheSame()
    {
        using var source = new World();
        var shape = new BoxShape3D();
        var tower = source.Spawn(new LocalTransform(new Vector3(4, 0, 0)), new GlobalTransform(), new Collider3D(shape), new Body3D(3f) { CanSleep = false });
        var gun = source.Spawn(new LocalTransform(Vector3.UnitY), new GlobalTransform(), new Parent(tower), new SceneHealth { Points = 5, Hits = 9 });
        source.Spawn(new SceneAim { Target = gun }, new SceneFuel { Litres = 2f });
        source.Spawn(new DirectionalLightSource { SkyIlluminance = Vector4.One, Shadow = new LightShadow { Casts = true, Bias = 0.25f } }, new Countdown(3f, oneShot: true));
        var environment = new SceneEnvironment { AmbientColor = new Vector3(0.5f, 0.25f, 0f) };

        var saved = EntityScene.FromWorld(source, new Dictionary<string, Entity> { ["tower"] = tower }, environment);
        var json = saved.ToJson("scn_0123456789ab");
        var text = Encoding.UTF8.GetString(json);
        Assert.DoesNotContain("GlobalTransform", text);
        Assert.DoesNotContain("Hits", text);
        Assert.Contains("\"parent\": \"tower\"", text);
        Assert.Contains("\"SceneFuel\": 3", text);

        var loaded = EntityScene.Parse(json);
        Assert.Equal("scn_0123456789ab", loaded.Uid);
        Assert.Equal(text, Encoding.UTF8.GetString(loaded.ToJson(loaded.Uid)));

        using var world = new World();
        var entities = loaded.Spawn(world);
        Assert.Equal(environment.AmbientColor, world.Resource<SceneEnvironment>().AmbientColor);
        var body = world.Read<Body3D>(entities["tower"]);
        Assert.Equal((3f, false, BodyMode.Dynamic), (body.Mass, body.CanSleep, body.Mode));
        Assert.Equal(Quaternion.Identity, world.Read<Collider3D>(entities["tower"]).Rotation);
        var aim = entities.All.ToArray().Single(world.Has<SceneAim>);
        Assert.Equal((5, 0), (world.Read<SceneHealth>(world.Read<SceneAim>(aim).Target).Points, world.Read<SceneHealth>(world.Read<SceneAim>(aim).Target).Hits));
        var light = entities.All.ToArray().Single(world.Has<DirectionalLightSource>);
        Assert.Equal((0.25f, true, (Vector4?)Vector4.One), (world.Read<DirectionalLightSource>(light).Shadow.Bias, world.Read<DirectionalLightSource>(light).Shadow.Casts, world.Read<DirectionalLightSource>(light).SkyIlluminance));

        // A countdown starts over from its time.
        ref var countdown = ref world.Get<Countdown>(light);
        Assert.True(countdown.Running);
        Assert.Equal(3f, countdown.TimeLeft);
        Assert.False(countdown.Advance(2.9f));
        Assert.True(countdown.Advance(0.2f));
        Assert.False(countdown.Running);
    }

    [Fact]
    public void DoublesComeBackToTheLastDigit()
    {
        using var source = new World();
        var orbit = new SceneOrbit { Centre = new Vector3D(149_597_870_700.123, -0.1, 1e-9), Radii = new Vector2D(384_400_000.25, 1.0 / 3), Period = 31_558_149.7635 };
        source.Spawn(orbit);
        using var world = new World();
        var loaded = EntityScene.Parse(EntityScene.FromWorld(source).ToJson()).Spawn(world).All[0];
        Assert.Equal(orbit, world.Read<SceneOrbit>(loaded));
    }

    [Fact]
    public void AComponentThatSaysNothingIsLeftAtItsDefaults()
    {
        using var world = new World();
        foreach (var schema in ComponentSchemas.All.Where(static schema => schema.Type.Assembly == typeof(World).Assembly))
        {
            var entities = Parse($$"""{ "format": 3, "entities": [{ "components": { "{{schema.Name}}": {} } }] }""").Spawn(world);
            var only = Assert.Single(entities.All.ToArray());
            var again = EntityScene.FromWorld(world).ToJson();
            using var root = JsonDocument.Parse(again);
            Assert.Equal("{}", root.RootElement.GetProperty("entities")[0].GetProperty("components").GetProperty(schema.Name).GetRawText());
            world.Despawn(only);
        }
    }

    [Fact]
    public void ASceneInASceneIsPlacedAndChanged()
    {
        Write("Assets/lamp.mfscene", """
            {
              "format": 3, "uid": "scn_aaaaaaaaaaaa",
              "entities": [
                { "id": "post", "components": { "LocalTransform": {}, "SceneHealth": { "Points": 10, "Home": [1, 1, 1] } } },
                { "id": "bulb", "parent": "post", "components": { "LocalTransform": { "Translation": [0, 3, 0] }, "OmniLightSource": { "Energy": 2, "Range": 7 } } }
              ]
            }
            """);
        Write("Assets/street.mfscene", """
            {
              "format": 3,
              "resources": { "lamp": { "path": "Assets/lamp.mfscene" } },
              "entities": [
                { "id": "west", "scene": { "res": "lamp" } },
                {
                  "id": "east", "scene": { "res": "lamp" },
                  "components": { "LocalTransform": { "Translation": [9, 0, 0] }, "SceneHealth": { "Points": 1 } },
                  "overrides": { "bulb": { "OmniLightSource": { "Energy": 5 } } }
                },
                { "id": "moth", "parent": "east/bulb", "components": { "LocalTransform": {}, "SceneAim": { "Target": "west/bulb" } } }
              ]
            }
            """);
        using var world = new World();
        var street = ResourceLoader.Load<EntityScene>("Assets/street.mfscene").Spawn(world);

        Assert.Equal(5, street.All.Length);
        Assert.Equal((2f, 7f), (world.Read<OmniLightSource>(street["west/bulb"]).Energy, world.Read<OmniLightSource>(street["west/bulb"]).Range));
        Assert.Equal((5f, 7f), (world.Read<OmniLightSource>(street["east/bulb"]).Energy, world.Read<OmniLightSource>(street["east/bulb"]).Range));
        Assert.Equal(new Vector3(9, 0, 0), world.Read<LocalTransform>(street["east"]).Translation);
        Assert.Equal((1, Vector3.One), (world.Read<SceneHealth>(street["east"]).Points, world.Read<SceneHealth>(street["east"]).Home));
        Assert.Equal(street["east/bulb"], world.Read<Parent>(street["moth"]).Value);
        Assert.Equal(street["west/bulb"], world.Read<SceneAim>(street["moth"]).Target);
        Assert.Equal(street["west"], street.All[0]);
    }

    [Fact]
    public void AScenesResourcesOutliveIt()
    {
        var mesh = new BoxMesh { Size = new Vector3(3f) };
        ResourceSaver.Save(mesh, "Assets/box.mfres");
        using (var source = new World())
        {
            source.Spawn(new MeshInstance(ResourceHandle.Of<Mesh>(mesh)));
            EntityScene.FromWorld(source).Save("Assets/one.mfscene");
        }

        ResourceLoader.ClearCache();
        var scene = ResourceLoader.Load<EntityScene>("Assets/one.mfscene");
        using var world = new World();
        var only = scene.Spawn(world).All[0];
        scene.Release();
        Assert.False(world.Read<MeshInstance>(only).Mesh.Value!.Unloaded);
        Assert.Equal(new Vector3(3f), ((BoxMesh)world.Read<MeshInstance>(only).Mesh.Value!).Size);
    }

    [Fact]
    public void SavingAgainKeepsTheUid()
    {
        using var world = new World();
        world.Spawn(new SceneHealth());
        var uid = EntityScene.FromWorld(world).Save("Assets/a.mfscene");
        Assert.StartsWith("scn_", uid, StringComparison.Ordinal);
        Assert.Equal(uid, EntityScene.FromWorld(world).Save("Assets/a.mfscene"));
        Assert.Equal(uid, ResourceLoader.Load<EntityScene>(uid).Uid);
        Assert.Throws<ArgumentException>(() => EntityScene.FromWorld(world).Save("Assets/a.json"));
    }

    [Fact]
    public void OldFieldsAreBroughtAlong()
    {
        using var world = new World();
        var first = Parse("""{ "format": 3, "entities": [{ "components": { "SceneFuel": { "Tank": 7 } } }] }""").Spawn(world).All[0];
        Assert.Equal(7f, world.Read<SceneFuel>(first).Litres);
        var second = Parse("""{ "format": 3, "componentVersions": { "SceneFuel": 2 }, "entities": [{ "components": { "SceneFuel": { "Amount": 8 } } }] }""").Spawn(world).All[0];
        Assert.Equal(8f, world.Read<SceneFuel>(second).Litres);
    }

    [Theory]
    [InlineData("""{ "format": 3, "entities": [{ "id": "a", "components": { "Helth": {} } }] }""", "'scene', \"a\": no component type is called 'Helth'")]
    [InlineData("""{ "format": 3, "entities": [{ "components": { "SceneHealth": { "Point": 1 } } }] }""", "Point")]
    [InlineData("""{ "format": 3, "entities": [{ "components": { "SceneHealth": { "Points": "many" } } }] }""", "Points")]
    [InlineData("""{ "format": 3, "entities": [{ "components": { "SceneAim": { "Target": "b" } } }] }""", "there is no entity 'b'")]
    [InlineData("""{ "format": 3, "entities": [{ "id": "a" }, { "id": "a" }] }""", "two entities called \"a\"")]
    [InlineData("""{ "format": 3, "entities": [{ "id": "a", "parent": "b" }, { "id": "b", "parent": "a" }] }""", "attached to itself")]
    [InlineData("""{ "format": 3, "entities": [{ "parent": "b" }] }""", "there is no entity 'b'")]
    [InlineData("""{ "format": 3, "entities": [{ "name": "a" }] }""", "unknown \"name\"")]
    [InlineData("""{ "format": 3, "nodes": [] }""", "unknown \"nodes\"")]
    [InlineData("""{ "format": 3 }""", "no \"entities\"")]
    [InlineData("""{ "format": 4, "entities": [] }""", "Update the engine")]
    [InlineData("""{ "format": 3, "componentVersions": { "SceneFuel": 4 }, "entities": [{ "components": { "SceneFuel": {} } }] }""", "version 4")]
    public void MistakesAreNamed(string json, string expected) =>
        Assert.Contains(expected, Assert.Throws<InvalidDataException>(() => Parse(json)).Message);

    [Fact]
    public void AComponentWithoutASchemaCannotBeSaved()
    {
        using var world = new World();
        world.Spawn(new SceneUnsaved { Value = 1 });
        Assert.Contains("needs [Component]", Assert.Throws<InvalidOperationException>(() => EntityScene.FromWorld(world).ToJson()).Message);
    }

    [Fact]
    public void ASceneCannotHoldItself()
    {
        Write("Assets/a.mfscene", """{ "format": 3, "resources": { "b": { "path": "Assets/b.mfscene" } }, "entities": [{ "scene": { "res": "b" } }] }""");
        Write("Assets/b.mfscene", """{ "format": 3, "resources": { "a": { "path": "Assets/a.mfscene" } }, "entities": [{ "scene": { "res": "a" } }] }""");
        Assert.Contains("references itself", Assert.Throws<InvalidDataException>(() => ResourceLoader.Load<EntityScene>("Assets/a.mfscene")).Message);
    }

    [Fact]
    public void ASceneOfNodesSaysHowToConvertIt()
    {
        Write("Assets/nodes.mfscene", """{ "format": 2, "nodes": [{ "name": "Root", "type": "Node3D" }] }""");
        Assert.Contains("mfe scene upgrade Assets/nodes.mfscene", Assert.Throws<InvalidDataException>(() => ResourceLoader.Load("Assets/nodes.mfscene")).Message);
        Assert.Contains("Update the engine", Assert.Throws<InvalidDataException>(() => EntityScene.Parse("""{ "format": 4, "entities": [] }"""u8.ToArray())).Message);
        var root = System.Text.Json.Nodes.JsonNode.Parse("""{ "format": 3, "entities": [] }""")!.AsObject();
        Assert.False(FileFormats.Upgrade(FileFormats.Scene, root, "a.mfscene"));
    }

    [Fact]
    public void AGameStartsWithALevelOfEntities()
    {
        Write("Assets/level.mfscene", """{ "format": 3, "entities": [{ "id": "door", "components": { "SceneHealth": { "Points": 1 } } }] }""");
        var settings = new ProjectSettings { Name = "Levels", MainScene = "Assets/level.mfscene" };
        var tree = new SceneTree();
        using var session = new GameSession(tree, settings);
        var door = default(Entity);
        session.Setup = game => door = game.World.Resource<SceneEntities>()["door"];
        Assert.True(session.Start());
        Assert.Equal(1, tree.World.Read<SceneHealth>(door).Points);

        // The editor's reload: what the file has now, and only that.
        Write("Assets/level.mfscene", """{ "format": 3, "entities": [{ "id": "door", "components": { "SceneHealth": { "Points": 2 } } }] }""");
        Assert.True(session.ReloadScene());
        Assert.False(tree.World.IsAlive(door));
        Assert.Equal(2, tree.World.Read<SceneHealth>(tree.World.Resource<SceneEntities>()["door"]).Points);

        // One that cannot be read leaves the level as it is.
        Write("Assets/level.mfscene", """{ "format": 3, "entities": [{ "id": "door", "components": { "Nothing": {} } }] }""");
        Assert.False(session.ReloadScene());
        Assert.True(tree.World.IsAlive(tree.World.Resource<SceneEntities>()["door"]));
        using var broken = new GameSession(new SceneTree(), settings);
        Assert.False(broken.Start());
        broken.Setup = _ => throw new InvalidOperationException("There is no level to set up.");
        var failed = broken.StartAsync()!;
        Run(broken.Tree, failed);
        Assert.Equal(SceneLoadStage.Failed, failed.Stage);
    }

    [Fact]
    public void ALevelOfEntitiesLoadsOnAWorkerWhileTheGameGoesOn()
    {
        Write("Assets/level.mfscene", """{ "format": 3, "entities": [{ "id": "door", "components": { "SceneHealth": { "Points": 3 } } }] }""");
        var tree = new SceneTree();
        using var session = new GameSession(tree, new ProjectSettings { Name = "Levels", MainScene = "Assets/level.mfscene" });
        var points = 0;
        session.Setup = game =>
        {
            // Its entities are there, and no frame has gone by yet.
            points = game.World.Get<SceneHealth>(game.World.Resource<SceneEntities>()["door"]).Points;
            SceneChangeSystems.AddSystems(game.Schedules);
        };
        var load = session.StartAsync()!;
        Assert.Equal(0, points);
        Assert.Null(tree.CurrentScenePath);
        Run(tree, load);
        Assert.True(load.IsDone);
        Assert.Equal(1f, load.Progress);
        Assert.Equal(3, points);
        Assert.Equal("Assets/level.mfscene", tree.CurrentScenePath);

        // The old level stays until the new one is ready, and for good when that has a mistake.
        Write("Assets/one.mfscene", """{ "format": 3, "entities": [{ "id": "gate", "components": { "SceneHealth": { "Points": 5 } } }] }""");
        Write("Assets/two.mfscene", """{ "format": 3, "entities": [{ "id": "gate", "components": { "Nothing": {} } }] }""");
        var broken = tree.ChangeSceneToFileAsync("Assets/two.mfscene");
        Assert.False(tree.World.Resource<SceneEntities>().Find("door").IsNull);
        Run(tree, broken);
        Assert.Equal(SceneLoadStage.Failed, broken.Stage);
        Assert.Equal("Assets/level.mfscene", tree.CurrentScenePath);

        // The last change counts, and a cancelled load lets go of what it read.
        var cancelled = tree.ChangeSceneToFileAsync("Assets/level.mfscene");
        var next = tree.ChangeSceneToFileAsync("Assets/one.mfscene");
        Run(tree, next);
        Run(tree, cancelled);
        Assert.Equal(SceneLoadStage.Canceled, cancelled.Stage);
        Assert.Equal("Assets/one.mfscene", tree.CurrentScenePath);
        Assert.True(tree.World.Resource<SceneEntities>().Find("door").IsNull);
        Assert.Equal(5, tree.World.Read<SceneHealth>(tree.World.Resource<SceneEntities>()["gate"]).Points);
    }

    private static void Run(SceneTree tree, SceneLoad load)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!load.IsCompleted)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"Stuck at {load.Stage}.");
            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void TheTreeChangesBetweenScenes()
    {
        var environment = """, "environment": { "type": "SceneEnvironment" } """;
        Write("Assets/one.mfscene", $$"""{ "format": 3 {{environment}}, "entities": [{ "id": "door", "components": { "SceneHealth": { "Points": 1 } } }] }""");
        Write("Assets/two.mfscene", """{ "format": 3, "entities": [{ "id": "gate", "components": { "SceneHealth": { "Points": 2 } } }] }""");
        var tree = new SceneTree();
        Assert.Null(tree.CurrentScenePath);
        Assert.True(tree.World.Resource<SceneEntities>().Find("door").IsNull);

        tree.ChangeSceneToFile("Assets/one.mfscene");
        Assert.Equal("Assets/one.mfscene", tree.CurrentScenePath);
        var door = tree.World.Resource<SceneEntities>()["door"];
        var handle = tree.World.Spawn(new Parent(door));
        var dropped = tree.World.Spawn(new SceneHealth());
        var crate = tree.World.Spawn(new SceneHealth());
        tree.World.Add<WithScene>(crate);
        var label = tree.World.Spawn(new Parent(crate));
        Assert.NotNull(tree.World.Resource<SceneEnvironment>());

        tree.ChangeSceneToFile("Assets/two.mfscene");
        Assert.Equal((false, false, true), (tree.World.IsAlive(door), tree.World.IsAlive(handle), tree.World.IsAlive(dropped)));
        Assert.Equal((false, false), (tree.World.IsAlive(crate), tree.World.IsAlive(label)));
        Assert.Null(tree.World.Resource<SceneEnvironment>());
        var gate = tree.World.Resource<SceneEntities>()["gate"];

        // An environment that the game put there stays.
        var own = new SceneEnvironment();
        tree.World.SetResource(own);
        tree.ChangeSceneToFile("Assets/two.mfscene");
        Assert.False(tree.World.IsAlive(gate));
        Assert.Same(own, tree.World.Resource<SceneEnvironment>());

        tree.UnloadCurrentScene();
        Assert.Same(own, tree.World.Resource<SceneEnvironment>());
        Assert.True(tree.World.Resource<SceneEntities>().All.IsEmpty);
        Assert.Null(tree.CurrentScenePath);
        Assert.True(tree.World.Resource<SceneEntities>().Find("gate").IsNull);
        tree.Shutdown();
    }

    [Fact]
    public void ASystemGoesToAnotherScene()
    {
        Write("Assets/one.mfscene", """{ "format": 3, "entities": [{ "id": "door", "components": { "SceneHealth": { "Points": 1 } } }] }""");
        Write("Assets/two.mfscene", """{ "format": 3, "entities": [{ "id": "gate", "components": { "SceneHealth": { "Points": 2 } } }] }""");
        var tree = new SceneTree();
        SceneChangeSystems.AddSystems(tree.Schedules);
        tree.ChangeSceneToFile("Assets/one.mfscene");
        var frame = new GameTime { DeltaTime = 1f / 60f };
        tree.Tick(frame);
        Assert.Equal("Assets/one.mfscene", tree.CurrentScenePath); // the system ran after the frame's scene changes
        tree.Tick(frame);
        Assert.Equal("Assets/two.mfscene", tree.CurrentScenePath);
        tree.Tick(frame);
        Assert.Equal("Assets/two.mfscene", tree.CurrentScenePath); // asked for once

        // The last change of a frame counts.
        tree.CallDeferred(static state =>
        {
            var tree = (SceneTree)state!;
            tree.ChangeSceneToFile("Assets/two.mfscene");
            tree.ChangeSceneToFile("Assets/one.mfscene");
        }, tree);
        tree.Tick(frame);
        Assert.Equal("Assets/one.mfscene", tree.CurrentScenePath);
        tree.Shutdown();
    }
}

internal static partial class SceneChangeSystems
{
    [System]
    private static void Leave(in EntitySceneTests.SceneHealth health, ResMut<NextScene> next)
    {
        if (health.Points == 1)
            next.Value.Path = "Assets/two.mfscene";
    }
}
