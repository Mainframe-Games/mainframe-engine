using System.Numerics;
using System.Text;
using MainframeEngine.Cli;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Ecs;

using MainframeEngine.Upgrade;

/// <summary>Scenes of nodes turned into scenes of entities, and <c>mfe scene upgrade</c> (docs/assets/entity-scenes.md#from-nodes).</summary>
[Collection(nameof(SerialResources))]
public sealed class NodeSceneConverterTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-scene-upgrade", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public NodeSceneConverterTests()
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

    private static Node3D Room()
    {
        var root = new Node3D { Name = "Room", Position = new Vector3(10, 0, 0) };
        var table = new MeshInstance3D { Name = "Table", Mesh = new BoxMesh { Size = new Vector3(2f) }, Position = Vector3.UnitZ };
        table.AddChild(new OmniLight3D { Name = "Lamp", Energy = 3f, Range = 4f, Position = Vector3.UnitY });
        var ball = new RigidBody3D { Name = "Ball", Mass = 7f, Position = new Vector3(0, 5, 0), PhysicsMaterial = new PhysicsMaterial { Bounce = 0.8f } };
        ball.AddChild(new CollisionShape3D { Name = "Shape", Shape = new SphereShape3D { Radius = 0.25f }, Position = new Vector3(0, 0.5f, 0) });
        ball.AddChild(new MeshInstance3D { Name = "Look", Mesh = new SphereMesh() });
        var hidden = new Node3D { Name = "Hidden", Visible = false };
        hidden.AddChild(new MeshInstance3D { Name = "Ghost", Mesh = new BoxMesh() });
        foreach (var node in new Node[] { table, ball, hidden, new WorldEnvironment { Name = "Sky", AmbientEnergy = 0.25f }, new Camera3D { Name = "Eye", Fov = 60f, Current = true } })
            root.AddChild(node);
        return root;
    }

    private void Write(string path, string json) => File.WriteAllText(Path.Combine(_project, path), json);

    [Fact]
    public void AMultiMeshComesAlongWithItsInstances()
    {
        var grass = new MultiMesh { Mesh = new BoxMesh(), InstanceCount = 4, VisibleInstanceCount = 3 };
        grass.SetInstanceTransform(2, new Transform3D(Basis.Identity, new Vector3(5, 6, 7)));
        var root = new Node3D { Name = "Field" };
        root.AddChild(new MultiMeshInstance3D { Name = "Grass", Multimesh = grass, CastShadows = false, LodBias = 2f, VisibilityRangeEnd = 40f });
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var entity = EntityScene.Parse(scene!.ToJson()).Spawn(world)["Grass"];
        var drawn = world.Read<MultiMeshInstance>(entity);
        Assert.Equal((false, 2f, true), (drawn.CastsShadows, drawn.LodBias, drawn.Visible));
        Assert.Equal((4, 3), (drawn.Instances.Value!.InstanceCount, drawn.Instances.Value.VisibleInstanceCount));
        Assert.Equal(new Vector3(5, 6, 7), drawn.Instances.Value.GetInstanceTransform(2).Origin);
        Assert.Equal(40f, world.Read<VisibilityRange>(entity).End);
    }

    [Fact]
    public void ASoundKeepsHowItFadesUnlessByACurveOfItsOwn()
    {
        var bell = new AudioPlayer3D { Name = "Bell", AttenuationModel = AttenuationKind.Logarithmic };
        var scene = NodeSceneConverter.Convert(bell, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        Assert.Equal(AttenuationModel.Logarithmic, world.Read<AudioEmitter3D>(scene!.Spawn(world)["Bell"]).AttenuationModel);

        bell.AttenuationModel = AttenuationKind.Custom;
        bell.CustomAttenuationCurve = [1f, 0f];
        Assert.Null(NodeSceneConverter.Convert(bell, out problems));
        Assert.Contains("CustomAttenuationCurve", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void GroundWaterAndTreesConvert()
    {
        var root = new Node3D { Name = "Level" };
        root.AddChild(new Terrain3D { Name = "Ground", Data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16), Position = new Vector3(4, 0, 0), LodBias = 2f, MacroTextureResolution = 512 });
        var bed = new Curve3D();
        bed.AddPoint(Vector3.Zero);
        bed.AddPoint(new Vector3(10, 0, 0));
        root.AddChild(new River3D { Name = "Stream", Curve = bed, MaxSpeed = 3f, CarveId = "abc" });
        root.AddChild(new Ocean3D { Name = "Sea", Extent = 500f });
        root.AddChild(new SprayCards3D { Name = "Mist", Count = 3 });
        root.AddChild(new TreeScatter { Name = "Wood", Species = [new TreeSpecies { Preset = "Bush 2" }], PlacementData = [1f, 0f, 1f, 0.5f, 1.5f, 0f], Lod1Distance = 20f, ShadowMaxLod = 2 });
        root.AddChild(new Tree3D { Name = "Lone", Preset = "Bush 1", Seed = 4, Style = TreeStyle.LowPoly, CastShadows = false });
        root.AddChild(new LightProbeVolume
        {
            Name = "Probes",
            Size = new Vector3(8f, 4f, 8f),
            Bounces = 2,
            Layout = ProbeLayout.TerrainFollowing,
            LayerHeights = [1f, 3f],
            Terrain = "../Ground",
            BakeWhenStale = true,
            Energy = 0.5f,
            OcclusionTint = System.Drawing.Color.FromArgb(255, 0, 255, 0),
        });
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var ids = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        var ground = world.Read<MainframeEngine.Ecs.Terrain>(ids["Ground"]);
        Assert.Equal((32, 2f, 512), (ground.Data.Value!.SizeMeters, ground.LodBias, ground.MacroTextureResolution));
        Assert.Equal((3f, "abc"), (world.Read<River>(ids["Stream"]).MaxSpeed, world.Read<River>(ids["Stream"]).CarveId.ToString()));
        Assert.Equal((500f, 3), (world.Read<Ocean>(ids["Sea"]).Extent, world.Read<SprayCards>(ids["Mist"]).Count));
        var wood = world.Read<Forest>(ids["Wood"]);
        Assert.Equal((20f, 2, new TreePlacement(new Vector3(1, 0, 1), 0.5f, 1.5f, 0)), (wood.Lod1Distance, wood.ShadowMaxLod, wood.Trees.Value![0]));
        var lone = world.Read<TreeInstance>(ids["Lone"]);
        Assert.Equal(("Bush 1", 4, TreeStyle.LowPoly, false), (lone.Species.Value!.Preset, lone.Species.Value.Seeds[0], lone.Species.Value.Style, lone.CastsShadows));
        var bake = world.Read<LightProbeBake>(ids["Probes"]);
        Assert.Equal((new Vector3(8f, 4f, 8f), true, ids["Ground"]), (bake.Size, bake.WhenStale, bake.Terrain));
        Assert.Equal((2, ProbeLayout.TerrainFollowing), (bake.Settings.Value!.Bounces, bake.Settings.Value.Layout));
        Assert.Equal([1f, 3f], bake.Settings.Value.LayerHeights);
        Assert.Equal((0.5f, new Color(0f, 1f, 0f)), (world.Read<LightProbes>(ids["Probes"]).Energy, world.Read<LightProbes>(ids["Probes"]).OcclusionTint));
    }

    [Fact]
    public void GroundWaysAndAgentsConvert()
    {
        var root = new Node2D { Name = "Level" };
        var square = new NavigationPolygon();
        square.AddOutline([new(0, 0), new(100, 0), new(100, 100), new(0, 100)]);
        square.MakePolygonsFromOutlines();
        root.AddChild(new NavigationRegion2D { Name = "Hall", Position = new Vector2(5, 6), NavigationPolygon = square, NavigationLayers = 3, EnterCost = 2f, TravelCost = 4f, UseEdgeConnections = false });
        root.AddChild(new NavigationLink2D { Name = "Ferry", StartPosition = new Vector2(1, 2), EndPosition = new Vector2(3, 4), Bidirectional = false });
        root.AddChild(new NavigationGrid2D { Name = "Grid", Region = new Rect2I(0, 0, 9, 8), CellSize = new Vector2(16), Heuristic = GridHeuristic.Manhattan });
        root.AddChild(new NavigationObstacle2D { Name = "Pond", Radius = 7f, Vertices = [new(0, 0), new(10, 0), new(10, 10)] });
        var body = new CharacterBody2D { Name = "Chaser" };
        body.AddChild(new CollisionShape2D { Name = "Shape", Shape = new CircleShape2D() });
        body.AddChild(new NavigationAgent2D { Name = "Agent", PathDesiredDistance = 5f, PathMode = NavigationPathMode.Async, AvoidanceEnabled = true, Radius = 12f, MaxSpeed = 90f });
        root.AddChild(body);
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var ids = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        var area = world.Read<WalkableArea2D>(ids["Hall"]);
        Assert.Equal((3u, 2f, 4f, false, true, 1), (area.Layers, area.EnterCost, area.TravelCost, area.ConnectsEdges, area.Enabled, area.Mesh.Value!.PolygonCount));
        var link = world.Read<PathLink2D>(ids["Ferry"]);
        Assert.Equal((new Vector2(1, 2), new Vector2(3, 4), false), (link.Start, link.End, link.Bidirectional));
        var grid = world.Read<WalkableGrid2D>(ids["Grid"]);
        Assert.Equal((new Rect2I(0, 0, 9, 8), new Vector2(16), GridHeuristic.Manhattan), (grid.Cells.Value!.Region, grid.CellSize, grid.Heuristic));
        var pond = world.Read<AvoidanceObstacle2D>(ids["Pond"]);
        Assert.Equal((7f, 3), (pond.Radius, pond.Outline.Value!.GetOutline(0).Length));
        var agent = world.Read<PathAgent2D>(ids["Chaser"]);
        Assert.Equal((5f, false, 12f, 90f, true), (agent.PathDesiredDistance, agent.Active, world.Read<AvoidanceAgent2D>(ids["Chaser"]).Radius,
            world.Read<AvoidanceAgent2D>(ids["Chaser"]).MaxSpeed, world.Has<AvoidanceVelocity2D>(ids["Chaser"])));
    }

    [Fact]
    public void AGridThatReadsTilesGoesToTheirEntity()
    {
        var root = new Node2D { Name = "Level" };
        var grid = new NavigationGrid2D { Name = "Grid", Source = NavigationGridSource.TileMapLayer, TileMapLayerPath = "../Tiles", TilePhysicsLayer = 1, WeightDataLayer = "weight", NavigationLayers = 2 };
        root.AddChild(grid);
        root.AddChild(new TileMapLayer { Name = "Tiles", TileSet = Navigation.TileMapNavigationTests.MakeTileSet() });
        using var world = new World();
        var ids = NodeSceneConverter.Convert(root, out _)!.Spawn(world);
        var tiles = world.Read<WalkableTiles2D>(ids["Tiles"]);
        Assert.Equal((1, "solid", "weight", 2u), (tiles.PhysicsLayer, tiles.SolidData.Value, tiles.WeightData.Value, tiles.Layers));

        grid.TileMapLayerPath = "../Nowhere";
        Assert.Null(NodeSceneConverter.Convert(root, out var problems));
        Assert.Contains("Nowhere", Assert.Single(problems));
    }

    [Fact]
    public void ADayKeepsItsLightsAndTheAmbientLightOfTheEnvironment()
    {
        var root = new Node3D { Name = "Island" };
        var cycle = new DayNightCycle { Name = "Cycle", TimeOfDay = 18f, DayLengthSeconds = 60f };
        cycle.Sun.ShadowResolution = 512;
        root.AddChild(cycle);
        root.AddChild(new ReflectionProbe3D { Name = "Probe", UpdateMode = ReflectionProbeUpdateMode.SunStep });
        root.AddChild(new AudioListener3D { Name = "Ears", Current = true, Position = new Vector3(1, 2, 3) });
        root.AddChild(new WorldEnvironment { Name = "Environment", AmbientEnergy = 0.7f, Sky = new Sky { Mode = SkyEnvironmentType.Physical } });

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var island = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        var day = world.Read<DayCycle>(island["Cycle"]);
        Assert.Equal((18f, 60f, 0.7f, 0L), (day.TimeOfDay, day.DayLengthSeconds, day.DayAmbient, day.SunSteps));
        Assert.Equal(512, world.Read<DirectionalLightSource>(day.Sun).Shadow.Resolution);
        Assert.True(world.Read<ReflectionProbe>(island["Probe"]).FollowsSun);
        Assert.True(world.Read<AudioListener>(island["Ears"]).Enabled);
        Assert.Equal(new Vector3(1, 2, 3), world.Read<LocalTransform>(island["Ears"]).Translation);
    }

    [Fact]
    public void JointsKeepTheirBodiesWhereverTheyAreInTheScene()
    {
        var root = new Node3D { Name = "Bridge" };
        root.AddChild(new HingeJoint3D { Name = "Hinge", NodeB = "../Plank", UseLimit = true, LowerAngleDegrees = -90f, UpperAngleDegrees = 45f, BreakForce = 70f, ExcludeNodesFromCollision = false });
        root.AddChild(new Generic6DofJoint3D { Name = "Gimbal", NodeA = "../Plank", NodeB = "../Post", AngularYMode = JointAxisMode.Limited, AngularYUpperDegrees = 45f, LinearZSpringEnabled = true, LinearZSpringFrequency = 3f });
        foreach (var name in new[] { "Plank", "Post" })
        {
            var body = new RigidBody3D { Name = name };
            body.AddChild(new CollisionShape3D { Name = "Shape", Shape = new BoxShape3D() });
            root.AddChild(body);
        }

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var bridge = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        Assert.True(world.Has<BodyVelocity3D>(bridge["Plank"])); // which has it drawn between its steps
        var hinge = world.Read<BodyJoint3D>(bridge["Hinge"]);
        Assert.Equal((Entity.Null, bridge["Plank"], JointKind3D.Hinge, 70f, true), (hinge.A, hinge.B, hinge.Kind, hinge.BreakForce, hinge.BodiesCollide));
        Assert.Equal((JointAxisMode.Limited, 45f), (hinge.Axis.Mode, float.RadiansToDegrees(hinge.Axis.Upper)));
        Assert.False(world.Has<JointAxes3D>(bridge["Hinge"]));
        var axes = world.Read<JointAxes3D>(bridge["Gimbal"]);
        Assert.Equal((JointAxisMode.Locked, float.DegreesToRadians(45f), 3f), (axes.X.Mode, axes.TurnY.Upper, axes.Z.SpringFrequency));
        Assert.Equal((bridge["Plank"], bridge["Post"]), (world.Read<BodyJoint3D>(bridge["Gimbal"]).A, world.Read<BodyJoint3D>(bridge["Gimbal"]).B));

        root.GetNodeOrNull<Joint3D>("Hinge")!.NodeA = "../Plank/Shape";
        Assert.Null(NodeSceneConverter.Convert(root, out problems));
        Assert.Contains("NodeA", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void EveryJointInTwoDimensionsHasItsComponents()
    {
        var root = new Node2D { Name = "Cart" };
        var body = new RigidBody2D { Name = "Body" };
        body.AddChild(new CollisionShape2D { Name = "Shape", Shape = new RectangleShape2D() });
        root.AddChild(body);
        Joint2D[] joints =
        [
            new PinJoint2D { Name = "Pin", ConstraintHertz = 12f }, new DampedSpringJoint2D { Name = "Spring", Length = 90f }, new SliderJoint2D { Name = "Slider" },
            new GrooveJoint2D { Name = "Groove", Length = 60f, InitialOffset = 20f }, new WeldJoint2D { Name = "Weld" }, new WeldJoint2D { Name = "Soft", LinearHertz = 5f },
            new WheelJoint2D { Name = "Wheel", MotorEnabled = true, MotorTargetVelocity = 8f }, new MotorJoint2D { Name = "Pull", LinearOffset = new Vector2(3, 4) },
        ];
        foreach (var joint in joints)
        {
            joint.NodeB = "../Body";
            root.AddChild(joint);
        }

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var cart = EntityScene.Parse(scene!.ToJson()).Spawn(world);
        JointKind2D[] kinds = [JointKind2D.Pin, JointKind2D.Spring, JointKind2D.Slider, JointKind2D.Groove, JointKind2D.Weld, JointKind2D.Weld, JointKind2D.Wheel, JointKind2D.Pull];
        for (var i = 0; i < joints.Length; i++)
        {
            var joint = world.Read<BodyJoint2D>(cart[joints[i].Name]);
            Assert.Equal((kinds[i], cart["Body"], true), (joint.Kind, joint.B, joint.Enabled));
            Assert.Equal(joints[i].Name.ToString() is "Soft" or "Pull", world.Has<JointPull2D>(cart[joints[i].Name]));
        }

        Assert.True(world.Has<BodyVelocity2D>(cart["Body"]));
        Assert.Equal(12f, world.Read<BodyJoint2D>(cart["Pin"]).Stiffness);
        Assert.Equal(new Vector2(0, 20), world.Read<BodyJoint2D>(cart["Groove"]).AnchorB);
        Assert.Equal(8f, world.Read<BodyJoint2D>(cart["Wheel"]).Axis.MotorSpeed);
        Assert.Equal(new Vector2(3, 4), world.Read<JointPull2D>(cart["Pull"]).Offset);
        Assert.Equal(5f, world.Read<JointPull2D>(cart["Soft"]).Frequency);
    }

    [Fact]
    public void NodesBecomeEntitiesWithTheirComponents()
    {
        var scene = NodeSceneConverter.Convert(Room(), out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var entities = EntityScene.Parse(scene!.ToJson()).Spawn(world);

        Assert.Equal(new Vector3(10, 0, 0), world.Read<LocalTransform>(entities["Room"]).Translation);
        Assert.Equal(entities["Room"], world.Read<Parent>(entities["Table"]).Value);
        Assert.Equal((3f, 4f), (world.Read<OmniLightSource>(entities["Lamp"]).Energy, world.Read<OmniLightSource>(entities["Lamp"]).Range));
        Assert.Equal(entities["Table"], world.Read<Parent>(entities["Lamp"]).Value);

        // A body falls by itself: it stands where it was, attached to nothing, and holds its shape.
        var ball = entities["Ball"];
        Assert.False(world.Has<Parent>(ball));
        Assert.Equal(new Vector3(10, 5, 0), world.Read<LocalTransform>(ball).Translation);
        Assert.Equal((7f, 0.8f, BodyMode.Dynamic), (world.Read<Body3D>(ball).Mass, world.Read<Body3D>(ball).Bounce, world.Read<Body3D>(ball).Mode));
        Assert.Equal(new Vector3(0, 0.5f, 0), world.Read<Collider3D>(ball).Offset);
        Assert.True(entities.Find("Shape").IsNull);
        Assert.Equal(ball, world.Read<Parent>(entities["Look"]).Value);

        Assert.True(world.Read<MeshInstance>(entities["Look"]).Visible);
        Assert.False(world.Read<MeshInstance>(entities["Ghost"]).Visible);
        Assert.Equal((60f, 1), (world.Read<CameraView>(entities["Eye"]).Fov, world.Read<CameraView>(entities["Eye"]).Priority));
        Assert.Equal(0.25f, world.Resource<SceneEnvironment>().AmbientEnergy);
    }

    [Fact]
    public void SpritesThatLookAlikeShareTheirQuad()
    {
        var root = new Node3D { Name = "Root" };
        var texture = Texture2D.FromPixels(2, 1, new byte[8]);
        root.AddChild(new Sprite3D { Name = "A", Texture = texture, PixelSize = 0.5f });
        root.AddChild(new Sprite3D { Name = "B", Texture = texture, PixelSize = 0.5f, Billboard = BillboardMode.FixedY });
        root.AddChild(new Sprite3D { Name = "C", Texture = texture, PixelSize = 0.5f, FlipH = true });
        var scene = NodeSceneConverter.Convert(root, out var problems)!;
        Assert.Empty(problems);
        var world = new World();
        var entities = scene.Spawn(world);
        var (a, b, c) = (world.Read<MeshInstance>(entities["A"]), world.Read<MeshInstance>(entities["B"]), world.Read<MeshInstance>(entities["C"]));
        Assert.Equal(new Vector2(1f, 0.5f), Assert.IsType<QuadMesh>(a.Mesh.Value).Size);
        Assert.Equal((a.Mesh, a.Material), (b.Mesh, b.Material));
        Assert.NotEqual(a.Material, c.Material);
        Assert.Equal((new Vector2(-1f, 1f), Vector2.UnitX), (((StandardMaterial3D)c.Material.Value!).UvScale, ((StandardMaterial3D)c.Material.Value!).UvOffset)); // mirrored
        Assert.False(world.Has<FacesCamera>(entities["A"]));
        Assert.Equal(BillboardMode.FixedY, world.Read<FacesCamera>(entities["B"]).Mode);
    }

    [Fact]
    public void WhatHasNoComponentIsListed()
    {
        var root = new Node3D { Name = "Root" };
        root.AddChild(new RayCast3D { Name = "Sign" });
        root.AddChild(new MissingNode { Name = "Count", OriginalType = "CounterNode" });
        root.AddChild(new OmniLight3D { Name = "Off", Visible = false });
        root.AddChild(new MeshInstance3D { Name = "Wall", Mesh = new BoxMesh(), ProcessPriority = 3 });
        root.AddChild(new Timer { Name = "Fuse" });
        var body = new StaticBody3D { Name = "Body" };
        body.AddChild(new CollisionShape3D { Name = "A", Shape = new BoxShape3D() });
        body.AddToGroup("walls");
        root.AddChild(body);
        var flat = new StaticBody2D { Name = "Flat" };
        flat.AddChild(new CollisionShape2D { Name = "A", Shape = new CircleShape2D(), Disabled = true });
        root.AddChild(flat);

        Assert.Null(NodeSceneConverter.Convert(root, out var problems));
        string[] expected =
        [
            "Sign (RayCast3D): is no thing of its own",
            "Count (CounterNode): a type of the game",
            "Off (OmniLight3D): is hidden",
            "Wall (MeshInstance3D): ProcessPriority has no place",
            "Fuse (Timer): a timer without Autostart",
            "Body (StaticBody3D): is in the group 'walls'",
            "Flat/A (CollisionShape2D): is disabled",
        ];
        Assert.Equal(expected.Length, problems.Count);
        Assert.All(expected.Zip(problems), static pair => Assert.StartsWith(pair.First, pair.Second, StringComparison.Ordinal));
    }

    [Fact]
    public void ALabelKeepsItsStyleTextAndColour()
    {
        var node = new Label3D { Name = "Sign", Text = "Inn", FontSize = 48, Billboard = BillboardMode.Enabled, Modulate = System.Drawing.Color.FromArgb(255, 255, 0, 0), VisibilityRangeEnd = 40f };
        var scene = NodeSceneConverter.Convert(node, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var sign = EntityScene.Parse(scene!.ToJson(), "Sign").Spawn(world)["Sign"];
        var label = world.Read<TextLabel>(sign);
        Assert.Equal(("Inn", new Color(1f, 0f, 0f)), (label.Text.Value, label.Color));
        Assert.Equal((48, BillboardMode.Enabled), (label.Style.Value!.FontSize, label.Style.Value.Billboard));
        Assert.Equal(40f, world.Read<VisibilityRange>(sign).End);

        node.Shaded = true;
        NodeSceneConverter.Convert(node, out problems);
        Assert.StartsWith("Sign (Label3D): is lit", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AGameAddsItsOwnTypes()
    {
        NodeSceneConverter.Add<ConvertedNode>(static (to, node) => to.Entity(new EntitySceneTests.SceneHealth { Points = node.Lives }), nameof(ConvertedNode.Lives));
        var scene = NodeSceneConverter.Convert(new ConvertedNode { Name = "Hero", Lives = 3 }, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        Assert.Equal(3, world.Read<EntitySceneTests.SceneHealth>(scene!.Spawn(world)["Hero"]).Points);
    }

    private (int Code, string Output) Mfe(params string[] args)
    {
        var output = new StringWriter();
        var code = MfeCli.Run([.. args, "--project", _project], output, output);
        AssetDatabase.Current.Refresh(createMissingMeta: false);
        return (code, output.ToString());
    }

    [Fact]
    public void TheCommandConvertsAProjectOrNothing()
    {
        File.WriteAllText(Path.Combine(_project, ProjectSettings.FileName), """{ "format": 9, "name": "Old" }""");
        const string uid = "scn_0123456789ab";
        Write("Assets/room.mfscene", $$"""
            {
              "format": 2, "uid": "{{uid}}",
              "resources": { "Ball": { "type": "SphereShape3D", "props": { "Radius": 0.25 } } },
              "nodes": [
                { "name": "Room", "type": "Node3D", "props": { "Position": [10, 0, 0] } },
                { "name": "Ball", "parent": ".", "type": "RigidBody3D", "props": { "Mass": 7 } },
                { "name": "Shape", "parent": "Ball", "type": "CollisionShape3D", "props": { "Shape": { "res": "Ball" } } }
              ]
            }
            """);
        Write("Assets/house.mfscene", $$"""
            {
              "format": 2, "uid": "scn_1123456789ab",
              "nodes": [
                { "name": "House", "type": "Node3D" },
                { "name": "Room", "parent": ".", "instance": "{{uid}}", "path": "Assets/room.mfscene" }
              ]
            }
            """);
        Write("Assets/street.mfscene", """
            { "format": 2, "nodes": [ { "name": "Street", "type": "Node3D" }, { "name": "Sign", "parent": ".", "type": "RayCast3D" } ] }
            """);
        AssetDatabase.Current.Refresh(createMissingMeta: false);
        var room = File.ReadAllBytes(Path.Combine(_project, "Assets/room.mfscene"));

        var all = Mfe("scene", "upgrade");
        Assert.Equal(1, all.Code);
        Assert.Contains("Sign (RayCast3D)", all.Output, StringComparison.Ordinal);
        Assert.Contains("1 of 3 scenes cannot be converted yet. Nothing was written.", all.Output, StringComparison.Ordinal);
        Assert.Equal(room, File.ReadAllBytes(Path.Combine(_project, "Assets/room.mfscene")));

        // The room alone would leave the house with a part it cannot use.
        var one = Mfe("scene", "upgrade", "Assets/room.mfscene");
        Assert.Equal(1, one.Code);
        Assert.Contains("is part of Assets/house.mfscene", one.Output, StringComparison.Ordinal);

        Assert.Equal(0, Mfe("scene", "upgrade", "--check", "Assets/room.mfscene", "Assets/house.mfscene").Code);
        Assert.Equal(room, File.ReadAllBytes(Path.Combine(_project, "Assets/room.mfscene")));
        Assert.Equal(0, Mfe("scene", "upgrade", "Assets/room.mfscene", "Assets/house.mfscene").Code);
        ResourceLoader.ClearCache();
        Assert.Equal(uid, ResourceLoader.Load<EntityScene>("Assets/room.mfscene").Uid);
        using var world = new World();
        Assert.False(ResourceLoader.Load<EntityScene>("Assets/house.mfscene").Spawn(world).Find("Ball").IsNull);
        Assert.Equal(2, Mfe("scene", "upgrade", "Assets/room.mfscene").Code); // it is one already
        Assert.Equal(2, Mfe("scene", "downgrade").Code);
    }

    [Fact]
    public void ACharacterKeepsItsBones()
    {
        var root = new Node3D { Name = "Hero" };
        var skeleton = new Skeleton3D
        {
            Name = "Bones",
            BoneNames = ["Hip", "Hand"],
            BoneParents = [-1, 0],
            BoneRests = [new Transform3D(Basis.Identity, Vector3.UnitY), new Transform3D(Basis.Identity, Vector3.UnitX)],
        };
        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface
        {
            Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY],
            Normals = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ],
            UVs = [Vector2.Zero, Vector2.UnitX, Vector2.UnitY],
            Indices = [0, 1, 2],
            Joints = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
            Weights = [Vector4.UnitX, Vector4.UnitX, Vector4.UnitX],
        });
        var skin = new Skin();
        skin.AddNamedBind("Hand", Transform3D.Identity);
        root.AddChild(new MeshInstance3D { Name = "Body", Mesh = mesh, Skin = skin, Skeleton = "../Bones" }); // before its skeleton
        root.AddChild(skeleton);
        var slot = new BoneAttachment3D { Name = "Slot", BoneName = "Hand" };
        slot.AddChild(new OmniLight3D { Name = "Torch" });
        skeleton.AddChild(slot);

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var hero = scene!.Spawn(world);
        var body = world.Read<Skinned>(hero["Body"]);
        Assert.Equal(hero["Bones"], body.Skeleton);
        Assert.Equal(["Hand"], body.Skin.Value!.BindNames);
        world.PropagateTransforms();
        Assert.Equal(new Vector3(1f, 1f, 0f), world.Read<GlobalTransform>(hero["Torch"]).Translation);

        root.RemoveChild(skeleton);
        root.GetNodeOrNull<MeshInstance3D>("Body")!.Skeleton = "../Bones"; // gone: a mesh at its bind pose, as the node
        Assert.NotNull(NodeSceneConverter.Convert(root, out _));
    }

    [Fact]
    public void AnIkKeepsItsBonesAndItsTarget()
    {
        var root = new Node3D { Name = "Hero" };
        var skeleton = new Skeleton3D { Name = "Bones", BoneNames = ["Hip"], BoneParents = [-1], BoneRests = [Transform3D.Identity] };
        root.AddChild(skeleton);
        skeleton.AddChild(new TwoBoneIk3D { Name = "Leg", RootBone = "Hip", MiddleBone = "Knee", EndBone = "Foot", Target = "../../Step", Influence = 0.5f, UseTargetRotation = true });
        root.AddChild(new Node3D { Name = "Step" });
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var hero = scene!.Spawn(world);
        var leg = world.Read<BoneIk>(hero["Leg"]);
        Assert.Equal((hero["Bones"], hero["Step"], true, 0.5f, true), (leg.Skeleton, leg.Target, leg.Pole.IsNull, leg.Influence, leg.TurnsEnd));
        Assert.Equal(("Hip", "Knee", "Foot"), (leg.RootBone.Value, leg.MiddleBone.Value, leg.EndBone.Value));

        skeleton.GetNodeOrNull<TwoBoneIk3D>("Leg")!.Pole = "../../Nowhere";
        Assert.Null(NodeSceneConverter.Convert(root, out problems));
        Assert.Contains("Pole", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void ADocumentBecomesAPageOnItsLayer()
    {
        var root = new Node3D { Name = "Level" };
        var layer = new UiLayer { Name = "Ui", Layer = 10, ScaleMode = UiScaleMode.Pixels };
        root.AddChild(layer);
        layer.AddChild(new UiDocument { Name = "Hud", Source = "Assets/UI/hud.rml", AutoFocus = false });
        layer.AddChild(new UiDocument { Name = "Menu", Source = "Assets/UI/menu.rml", Modal = true, Visible = false });
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var level = scene!.Spawn(world);
        var hud = world.Read<UiPage>(level["Hud"]);
        var menu = world.Read<UiPage>(level["Menu"]);
        Assert.Equal(("Assets/UI/hud.rml", 10, true, false, false, UiScaleMode.Pixels), (hud.Source.Value, hud.Layer, hud.Visible, hud.Modal, hud.AutoFocus, hud.ScaleMode));
        Assert.Equal((10, false, true, true), (menu.Layer, menu.Visible, menu.Modal, menu.AutoFocus));

        root.AddChild(new UiDocument { Name = "Lost", Source = "Assets/UI/hud.rml" });
        Assert.Null(NodeSceneConverter.Convert(root, out problems));
        Assert.Contains("layer", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void MarkersAndTheirHostBecomeMarkersAndABoard()
    {
        var root = new Node3D { Name = "Level" };
        root.AddChild(new UiMarker3D { Name = "Gate", Kind = "waypoint", Text = "Gate", Subtext = "North", MaxDistance = 0f, WorldOffset = Vector3.Zero, Visible = false });
        var layer = new UiLayer { Name = "Ui", Layer = 3 };
        root.AddChild(layer);
        layer.AddChild(new UiMarkerHost { Name = "Markers", OcclusionRaysPerFrame = 4 });
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var level = EntityScene.Parse(scene!.ToJson(), "Level").Spawn(world);
        var gate = world.Read<UiMarker>(level["Gate"]);
        Assert.Equal(("Gate", "North", Vector3.Zero, false), (gate.Text.Value, gate.Subtext.Value, gate.Offset, gate.Visible));
        Assert.Equal(("waypoint", 0f), (gate.Style.Value!.Kind, gate.Style.Value.MaxDistance));
        Assert.Equal((3, new UiMarkerHost().Source), (world.Read<UiPage>(level["Markers"]).Layer, world.Read<UiPage>(level["Markers"]).Source.Value));
        Assert.Equal(4, world.Read<MarkerBoard>(level["Markers"]).OcclusionRaysPerFrame);
    }

    [Fact]
    public void APanelAndItsDocumentBecomeOneEntity()
    {
        var root = new Node3D { Name = "Level" };
        var panel = new UiPanel3D { Name = "Screen", Resolution = new Vector2I(640, 400), Brightness = 2f, ClickAction = "use", Position = new Vector3(0, 1, 0), CastShadows = false };
        panel.AddChild(new UiDocument { Name = "Ui", Source = "Assets/UI/terminal.rml" });
        root.AddChild(panel);
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var level = EntityScene.Parse(scene!.ToJson(), "Level").Spawn(world);
        var screen = level["Screen"];
        Assert.True(level.Find("Ui").IsNull);
        Assert.Equal("Assets/UI/terminal.rml", world.Read<UiPage>(screen).Source.Value);
        var settings = world.Read<UiPanel>(screen);
        Assert.Equal((new Vector2I(640, 400), 2f, "use"), (settings.Resolution, settings.Brightness, settings.ClickAction.Value));
        Assert.Equal((null, false), (world.Read<MeshInstance>(screen).Mesh.Value, world.Read<MeshInstance>(screen).CastsShadows));

        panel.AddChild(new UiDocument { Name = "Second", Source = "Assets/UI/terminal.rml" });
        NodeSceneConverter.Convert(root, out problems);
        Assert.StartsWith("Screen (UiPanel3D): a panel", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void AProceduralLocomotionBecomesAWalkerOfItsBody()
    {
        var root = new Node3D { Name = "Town" };
        foreach (var name in new[] { "Ann", "Bob", "Cat" })
        {
            var body = new CharacterBody3D { Name = name };
            body.AddChild(new ProceduralLocomotion3D { Name = "Legs", Skeleton = "../Skeleton", Style = "sneak", DriveBody = false, Mass = 50f, BlendTime = name == "Cat" ? 0.25f : 0.4f });
            var bones = SyntheticHumanoid.Build(RigFamily.Mixamo);
            var skeleton = new Skeleton3D { Name = "Skeleton", BoneNames = bones.BoneNames, BoneParents = bones.BoneParents, BoneRests = bones.BoneRests };
            body.AddChild(skeleton);
            root.AddChild(body);
        }

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var town = scene!.Spawn(world);
        var (ann, bob, cat) = (world.Read<Walker>(town["Ann"]), world.Read<Walker>(town["Bob"]), world.Read<Walker>(town["Cat"]));
        Assert.True(world.Has<MainframeEngine.Ecs.Skeleton>(ann.Skeleton));
        Assert.Equal(town["Ann"], world.Read<Parent>(ann.Skeleton).Value);
        Assert.Equal(("sneak", false, 50f, LocomotionParts.All), (ann.Style.Value, ann.Steers, ann.Mass, ann.Parts));
        Assert.Equal(0.4f, ann.Settings.Value!.BlendTime);
        Assert.Same(ann.Settings.Value, bob.Settings.Value); // shared
        Assert.Null(cat.Settings.Value); // the defaults

        foreach (var name in new[] { "Ann", "Bob" })
        {
            var simulator = new PhysicalBoneSimulator3D { Name = "Fall" };
            simulator.AddChild(new PhysicalBone3D { Name = "Hips", BoneName = "mixamorig:Hips" });
            root.GetNodeOrNull($"{name}/Skeleton")!.AddChild(simulator);
        }

        (root.GetNodeOrNull<ProceduralLocomotion3D>("Ann/Legs")!.Simulator, root.GetNodeOrNull<ProceduralLocomotion3D>("Ann/Legs")!.ReactionTime) = ("../Skeleton/Fall", 0.5f);
        scene = NodeSceneConverter.Convert(root, out problems);
        Assert.Empty(problems);
        using var after = new World();
        town = scene!.Spawn(after);
        (ann, bob) = (after.Read<Walker>(town["Ann"]), after.Read<Walker>(town["Bob"]));
        Assert.True(after.Has<Ragdoll>(ann.Skeleton) && after.Has<Ragdoll>(bob.Skeleton));
        Assert.Equal((true, 0.5f), (ann.UsesRagdoll, ann.ReactionTime));
        Assert.False(bob.UsesRagdoll); // the node knew nothing of it

        root.GetNodeOrNull<ProceduralLocomotion3D>("Ann/Legs")!.Simulator = "../Skeleton/Ragdoll";
        root.GetNodeOrNull<ProceduralLocomotion3D>("Bob/Legs")!.Skeleton = "../Bones";
        Assert.Null(NodeSceneConverter.Convert(root, out problems));
        Assert.Equal(2, problems.Count);
        Assert.Contains("Simulator", problems[0], StringComparison.Ordinal);
        Assert.Contains("'../Bones'", problems[1], StringComparison.Ordinal);
    }

    [Fact]
    public void ARobotOfNodesBecomesJointsOfItsWalker()
    {
        var root = new Node3D { Name = "Moth" };
        var parts = NodeTwins.Of(NodeRobot.Build());
        root.AddChild(parts);
        var legs = new ProceduralLocomotion3D { Name = "Legs", JointsRoot = $"../{parts.Name}", LegEndOffset = NodeRobot.LegEnd };
        root.AddChild(legs);
        foreach (var (bone, path) in NodeRobot.Map().ToDictionary())
            typeof(ProceduralLocomotion3D).GetProperty(bone.ToString())?.SetValue(legs, new NodePath($"../{parts.Name}/{path}"));
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var robot = scene!.Spawn(world);
        var walker = world.Read<Walker>(robot["Moth"]);
        Assert.Equal((robot[parts.Name], NodeRobot.LegEnd), (walker.Skeleton, walker.Settings.Value!.LegEnd));
        Assert.Equal(0f, walker.LookWeight); // nothing has given it a point to look at
        var bones = new List<HumanoidBone>();
        foreach (var chunk in world.Query<WalkerJoint>())
        {
            foreach (var joint in chunk.ReadColumn<WalkerJoint>())
            {
                Assert.Equal(robot["Moth"], joint.Walker);
                bones.Add(joint.Bone);
            }
        }

        Assert.Equal(NodeRobot.Map().ToDictionary().Keys.Order(), bones.Order());
    }

    [Fact]
    public void AnAnimationPlayerBecomesAnAnimatorWithItsTargets()
    {
        var root = new Node3D { Name = "Hero" };
        var player = new AnimationPlayer { Name = "Player", Autoplay = "open", SpeedScale = 2f, PlaybackDefaultBlendTime = 0.2f, RootMotionTrack = "Bones", CallbackModeProcess = AnimationCallbackMode.Physics };
        root.AddChild(player); // before what it moves
        var skeleton = new Skeleton3D { Name = "Bones", BoneNames = ["Hip"], BoneParents = [-1], BoneRests = [Transform3D.Identity] };
        root.AddChild(skeleton);
        root.AddChild(new Node3D { Name = "Lid" });
        var open = new MainframeEngine.Animation { Length = 1f };
        open.AddTrack(new Position3DTrack { Path = "Bones", Bone = "Hip", Times = [0, 1], Values = [Vector3.Zero, Vector3.UnitY] });
        open.AddTrack(new Position3DTrack { Path = "Lid", Times = [0, 1], Values = [Vector3.Zero, Vector3.UnitX] });
        var library = new AnimationLibrary();
        library.Add("open", open);
        var moves = new AnimationLibrary { ResourceName = "moves" };
        moves.Add("roll", new MainframeEngine.Animation { Length = 1f });
        player.Libraries = [library, moves];

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var hero = scene!.Spawn(world);
        var animator = world.Read<Animator>(hero["Hero"]);
        Assert.Equal(hero["Bones"], animator.Skeleton);
        Assert.Equal(("open", 2f, 0.2f, true, "Hip"), (animator.Clip.Value, animator.Speed, animator.Blend, animator.FixedStep, animator.RootBone.Value));
        Assert.Same(open, animator.Library.Value!.Get("open"));
        Assert.NotNull(animator.Library.Value.Get("moves/roll"));
        Assert.Equal(new AnimationTarget(hero["Hero"], "Lid"), world.Read<AnimationTarget>(hero["Lid"]));

        root.AddChild(new OmniLight3D { Name = "Lamp" });
        root.AddChild(new AudioPlayer3D { Name = "Bell" });
        root.AddChild(new AudioPlayer { Name = "Wind", Autoplay = true });
        open.AddTrack(new ValueTrack { Path = "Lamp", Property = "Energy" });
        open.AddTrack(new ValueTrack { Path = "Lid", Property = "RotationDegrees", Components = 3 });
        open.AddTrack(new AudioTrack { Path = "Bell" });
        open.AddTrack(new MethodTrack { Path = "Lid", Methods = ["Open"], Times = [0f] });
        scene = NodeSceneConverter.Convert(root, out problems);
        Assert.Empty(problems);
        hero = scene!.Spawn(world);
        Assert.Equal(new AnimationTarget(hero["Hero"], "Lamp"), world.Read<AnimationTarget>(hero["Lamp"]));
        Assert.Equal(new AnimationTarget(hero["Hero"], "Bell"), world.Read<AnimationTarget>(hero["Bell"]));
        Assert.True(world.Read<AudioEmitter>(hero["Wind"]).Playing); // it has no place, and needs none

        open.AddTrack(new ValueTrack { Path = "Lamp", Property = "CastsShadows" });
        open.AddTrack(new AudioTrack { Path = "Lid" });
        Assert.Null(NodeSceneConverter.Convert(root, out problems));
        Assert.Equal(2, problems.Count);
        Assert.Contains("CastsShadows", problems[0], StringComparison.Ordinal);
        Assert.Contains("no AudioEmitter", problems[1], StringComparison.Ordinal);
    }

    [Fact]
    public void SoundsOfAPauseMenuPlayOn()
    {
        var root = new Node3D { Name = "Level" };
        var click = new AudioPlayer { Name = "Click", ProcessMode = ProcessMode.Always };
        root.AddChild(click);
        root.AddChild(new AudioPlayer { Name = "Held", ProcessMode = ProcessMode.Pausable });
        root.AddChild(new AudioPlayer3D { Name = "Bell", ProcessMode = ProcessMode.Always });
        root.AddChild(new AudioPlayer3D { Name = "Wind" });
        root.AddChild(new AudioPlayer2D { Name = "Radio", ProcessMode = ProcessMode.Always });
        root.AddChild(new AdaptiveMusicPlayer { Name = "Music", ProcessMode = ProcessMode.Always });
        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.True(scene is not null, string.Join('\n', problems));
        using var world = new World();
        var level = scene.Spawn(world);
        Assert.True(world.Read<AudioEmitter>(level["Click"]).PlaysWhilePaused);
        Assert.False(world.Read<AudioEmitter>(level["Held"]).PlaysWhilePaused);
        Assert.True(world.Read<AudioEmitter3D>(level["Bell"]).PlaysWhilePaused);
        Assert.False(world.Read<AudioEmitter3D>(level["Wind"]).PlaysWhilePaused);
        Assert.True(world.Read<AudioEmitter2D>(level["Radio"]).PlaysWhilePaused);
        Assert.True(world.Read<MusicPlayer>(level["Music"]).PlaysWhilePaused);

        click.ProcessMode = ProcessMode.WhenPaused;
        Assert.Null(NodeSceneConverter.Convert(root, out problems));
        Assert.Contains(problems, p => p.Contains("ProcessMode.WhenPaused", StringComparison.Ordinal));
    }

    [Fact]
    public void WhatIsDrawnIn2DTakesWhatItHasFromTheNodesAboveIt()
    {
        var picture = Texture2D.FromPixels(8, 8, new byte[8 * 8 * 4]);
        var frames = new SpriteFrames();
        frames.AddAnimation("run").AddFrame(picture);
        var glow = new CanvasItemMaterial { BlendMode = CanvasBlendMode.Add };
        var root = new Node2D { Name = "Level", Modulate = new Vector4(0.5f, 1f, 1f, 1f), ZIndex = 3, TextureFilter = CanvasTextureFilter.Nearest, Material = glow };
        var crowd = new Node2D { Name = "Crowd", YSortEnabled = true };
        var hero = new AnimatedSprite2D { Name = "Hero", SpriteFrames = frames, Autoplay = "run", SpeedScale = 2f, UseParentMaterial = false, LightMask = 5 };
        hero.AddChild(new Sprite2D { Name = "Shadow", Texture = picture, ShowBehindParent = true, ZIndex = -1 });
        crowd.AddChild(hero);
        root.AddChild(crowd);
        root.AddChild(new Sprite2D { Name = "Sun", Texture = picture, UseParentMaterial = true, ZIndex = 1, ZAsRelative = false, SelfModulate = new Vector4(1f, 0.5f, 1f, 1f) });
        root.AddChild(new Camera2D { Name = "Eye", Zoom = new Vector2(3f), Current = true });
        var hud = new CanvasLayer { Name = "Hud", Layer = 4, Offset = new Vector2(10, 20), Visible = false };
        hud.AddChild(new Sprite2D { Name = "Icon", Texture = picture, Position = new Vector2(1, 2) });
        root.AddChild(hud);

        var scene = NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var level = scene!.Spawn(world);
        Assert.Equal(new SpriteAnimator(ResourceHandle.Of(frames), "run") { Speed = 2f }, world.Read<SpriteAnimator>(level["Hero"]));
        var (body, shadow) = (world.Read<DrawOrder>(level["Hero"]), world.Read<DrawOrder>(level["Shadow"]));
        Assert.Equal((3, DepthSort.ByY), (body.Z, body.Sort));
        Assert.Equal((2, DepthSort.WithParent, -1), (shadow.Z, shadow.Sort, shadow.Order));
        Assert.Equal(DepthSort.ByY, world.Read<DrawOrder>(level["Crowd"]).Sort);
        Assert.Equal((1, DepthSort.None), (world.Read<DrawOrder>(level["Sun"]).Z, world.Read<DrawOrder>(level["Sun"]).Sort));
        Assert.Equal(new Color(0.5f, 0.5f, 1f), world.Read<Sprite>(level["Sun"]).Color);
        Assert.Equal(new CanvasLook { Material = ResourceHandle.Of<Material>(glow), Filter = CanvasTextureFilter.Nearest }, world.Read<CanvasLook>(level["Sun"]));
        Assert.Equal(new CanvasLook { LightMask = 5, Filter = CanvasTextureFilter.Nearest }, world.Read<CanvasLook>(level["Hero"]));
        Assert.Equal((new Vector2(3f), 1), (world.Read<CameraView2D>(level["Eye"]).Zoom, world.Read<CameraView2D>(level["Eye"]).Priority));

        var icon = level["Icon"];
        Assert.Equal((4, 0), (world.Read<DrawOrder>(icon).Layer, world.Read<DrawOrder>(icon).Z));
        Assert.Equal((new Color(1f, 1f, 1f), false), (world.Read<Sprite>(icon).Color, world.Read<Sprite>(icon).Visible));
        Assert.Equal(new Vector2(10, 20), world.Read<LocalTransform2D>(world.Read<Parent>(icon).Value).Translation);

        root.AddChild(new CanvasModulate { Name = "Night", Color = new Vector4(0.5f, 0.5f, 1f, 1f) });
        root.AddChild(new CanvasEnvironment { Name = "Look", Contrast = 1.5f });
        root.AddChild(new Polygon2D { Name = "Hill", Polygon = [new(0, 0), new(9, 9), new(0, 9)], Visible = false });
        hud.Visible = true;
        hud.AddChild(new PointLight2D { Name = "Lamp", Texture = picture, Energy = 2f });
        hud.AddChild(new Label2D { Name = "Score", Text = "Score", Font = Font.FromData(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets/UI/fonts/LatoLatin-Regular.ttf"))), FontColor = Colors.Red });
        scene = NodeSceneConverter.Convert(root, out problems);
        Assert.Empty(problems);
        using var more = new World();
        level = scene!.Spawn(more);
        var look = more.Resource<SceneEnvironment>()!.Canvas!;
        Assert.Equal((new Color(0.5f, 0.5f, 1f), 1.5f), (look.Modulate, look.Contrast));
        Assert.True(more.Read<Drawing>(level["Hill"]) is { Visible: false, Picture.Value: PolygonDrawing { Polygon.Length: 3 } });
        Assert.Equal((2f, 4), (more.Read<CanvasLight>(level["Lamp"]).Energy, more.Read<CanvasLight>(level["Lamp"]).Layer));
        Assert.Equal((Colors.Red, 4), (more.Read<TextLabel>(level["Score"]).Color, more.Read<DrawOrder>(level["Score"]).Layer));

        crowd.ClipChildren = ClipChildrenMode.Only;
        scene = NodeSceneConverter.Convert(root, out problems);
        Assert.Empty(problems);
        using var cut = new World();
        Assert.True(cut.Read<SpriteGroup>(scene!.Spawn(cut)["Crowd"]).Clips);
    }
}

/// <summary>A game's node with a component to become.</summary>
public sealed class ConvertedNode : Node3D
{
    [Export] public int Lives { get; set; }
}
