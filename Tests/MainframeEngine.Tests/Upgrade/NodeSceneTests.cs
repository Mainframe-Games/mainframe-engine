using System.Numerics;
using System.Text;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Upgrade;

using MainframeEngine.Upgrade;

/// <summary>Scenes of 1.x read as data, without the engine's nodes (ADR 0403).</summary>
[Collection(nameof(SerialResources))]
public sealed class NodeSceneTests : IDisposable
{
    private readonly string _project = Directory.CreateTempSubdirectory("mf-node-scenes").FullName;
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public NodeSceneTests()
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

    private static Node Parse(string json) => NodeScene.Parse(Encoding.UTF8.GetBytes(json));

    private void Write(string name, string json) => File.WriteAllText(Path.Combine(_project, AssetDatabase.ContentFolder, name), json);

    [Theory]
    [InlineData("v1.mfscene")]
    [InlineData("v2.mfscene")]
    public void BothFormatsGiveTheSameNodes(string file)
    {
        var level = NodeScene.Parse(File.ReadAllBytes(Path.Combine(TestPaths.RepositoryRoot(), "Tests", "Assets", "Formats", "scene", file)));
        Assert.Equal("Level", level.Name);
        var crate = Assert.IsType<MeshInstance3D>(level.Children[0]);
        Assert.IsType<BoxMesh>(crate.Mesh);
        Assert.Equal(System.Drawing.Color.FromArgb(255, 255, 0, 0), Assert.IsType<StandardMaterial3D>(crate.MaterialOverride).AlbedoColor);
        Assert.Equal(["crates"], crate.Groups);
        Assert.Equal(Vector3.UnitY, level.GetNodeOrNull<Node3D>("Crate/Marker")!.Position);

        // The first version of a light had shadows without saying so.
        var lamp = level.GetNodeOrNull<OmniLight3D>("Lamp")!;
        Assert.Equal((8f, true), (lamp.Range, lamp.CastsShadows));
        Assert.False(new OmniLight3D().CastsShadows);
    }

    [Fact]
    public void ASceneWithinASceneHasWhatTheOuterOneSaysOfIt()
    {
        Write("hut.mfscene", """
            {
              "format": 2, "uid": "scn_aaaaaaaaaaaa",
              "nodes": [
                { "name": "Hut", "type": "Node3D" },
                { "name": "Lamp", "parent": ".", "type": "OmniLight3D", "v": 2, "props": { "Range": 8, "Energy": 2 } }
              ]
            }
            """);
        Write("town.mfscene", """
            {
              "format": 2, "uid": "scn_bbbbbbbbbbbb",
              "nodes": [
                { "name": "Town", "type": "Node3D" },
                { "name": "Mill", "parent": ".", "instance": "scn_aaaaaaaaaaaa", "path": "Assets/hut.mfscene", "props": { "Position": [1, 2, 3] }, "overrides": { "Lamp": { "Energy": 5 } } },
                { "name": "Sign", "parent": "Mill/Lamp", "type": "Door", "props": { "Code": 4 } }
              ],
              "connections": [ { "from": "Mill/Lamp", "signal": "TreeEntered", "to": ".", "method": "OnLit" } ]
            }
            """);
        AssetDatabase.Current.Refresh(createMissingMeta: false);

        var town = NodeScene.Load("Assets/town.mfscene", out var uid);
        Assert.Equal(("scn_bbbbbbbbbbbb", "Assets/town.mfscene"), (uid, town.SceneFilePath));
        var mill = town.GetNodeOrNull<Node3D>("Mill")!;
        Assert.Equal((new Vector3(1, 2, 3), "Assets/hut.mfscene"), (mill.Position, mill.SceneFilePath));
        var lamp = mill.GetNodeOrNull<OmniLight3D>("Lamp")!;
        Assert.Equal((8f, 5f), (lamp.Range, lamp.Energy));
        Assert.Equal([("TreeEntered", "OnLit")], lamp.Connections);
        var sign = Assert.IsType<MissingNode>(Assert.Single(lamp.Children));
        Assert.Equal(("Door", 4), (sign.OriginalType, sign.RawProperties.GetProperty("Code").GetInt32()));
        Assert.Equal("Lamp/Sign", mill.GetPathTo(sign));
        Assert.Equal("../..", sign.GetPathTo(mill));
        Assert.Same(town, sign.GetNodeOrNull("../../.."));

        Assert.Null(NodeSceneConverter.Convert(town, out var problems));
        Assert.Equal(2, problems.Count);
        Assert.StartsWith("Mill/Lamp (OmniLight3D):", problems[0], StringComparison.Ordinal);
        Assert.StartsWith("Mill/Lamp/Sign (Door): a type of the game", problems[1], StringComparison.Ordinal);
    }

    // A scene written before ADR 0169: post-processing on the environment itself, with a LUT reference and the lens.
    [Fact]
    public void AnOldEnvironmentsPostProcessingMovesIntoAProfile()
    {
        var root = Parse("""
            {
              "format": 2,
              "resources": {
                "CubeLut_a": { "type": "Texture3D", "props": { } },
                "Lens": { "type": "CameraAttributesPractical", "props": { "VignetteIntensity": 0.2, "FilmGrainIntensity": 0.015 } }
              },
              "nodes": [
                { "name": "forest", "type": "Node3D" },
                {
                  "name": "Environment", "parent": ".", "type": "WorldEnvironment",
                  "props": {
                    "AmbientEnergy": 1.6, "FogEnabled": true, "Tonemapper": "Agx", "GlowEnabled": true, "GlowHdrThreshold": 4, "GlowQuality": "High",
                    "AdjustmentEnabled": true, "AdjustmentColorCorrection": { "res": "CubeLut_a" }, "CameraAttributes": { "res": "Lens" },
                    "AutoExposureScale": 0.16, "LightShaftsIntensity": 2.3, "SsaoRadius": 0.8
                  }
                }
              ]
            }
            """);
        var environment = NodeSceneConverter.Convert(root, out var problems)!.Environment!;
        Assert.Empty(problems);
        Assert.Equal((1.6f, true), (environment.AmbientEnergy, environment.FogEnabled)); // these stay where they were
        var profile = environment.PostProcess!;
        Assert.False(profile.IsExternal);
        Assert.Equal((Tonemapper.Agx, true, 4f, GlowQuality.High), (profile.Tonemapper, profile.GlowEnabled, profile.GlowHdrThreshold, profile.GlowQuality));
        Assert.True(profile.AdjustmentEnabled);
        Assert.NotNull(profile.AdjustmentColorCorrection); // the reference resolves against the scene's table
        Assert.Equal((0.16f, 2.3f, 0.8f), (profile.AutoExposureScale, profile.LightShaftsIntensity, profile.SsaoRadius));
        Assert.Equal(0.2f, environment.PostProcessSettings.VignetteIntensity);

        var plain = Parse("""{ "format": 2, "nodes": [ { "name": "Root", "type": "Node3D" }, { "name": "E", "parent": ".", "type": "WorldEnvironment", "props": { "FogEnabled": true } } ] }""");
        Assert.Null(NodeSceneConverter.Convert(plain, out _)!.Environment!.PostProcess);
    }

    [Fact]
    public void TheShapesBeforeMeshesAreMeshes()
    {
        var root = Parse("""
            { "format": 1, "root": { "type": "Node3D", "name": "Old", "children": [
              { "type": "Box3d", "name": "Box", "props": { "Position": [1, 2, 3], "Color": [1, 0, 0, 1], "CastShadows": false } },
              { "type": "Quad", "name": "Floor", "props": { "RotationDegrees": [90, 0, 0], "Scale": [10, 10, 1] } } ] } }
            """);
        using var world = new World();
        var entities = NodeSceneConverter.Convert(root, out _)!.Spawn(world);

        var box = world.Read<MeshInstance>(entities["Box"]);
        Assert.IsType<BoxMesh>(box.Mesh.Value);
        Assert.False(box.CastsShadows);
        Assert.Equal(new Vector3(1, 2, 3), world.Read<LocalTransform>(entities["Box"]).Translation);
        Assert.Equal(System.Drawing.Color.Red.ToArgb(), ((StandardMaterial3D)box.Material.Value!).AlbedoColor.ToArgb());

        // The old quad faced -Z: turned by 90 degrees about X it faces up.
        var floor = world.Read<MeshInstance>(entities["Floor"]);
        Assert.Equal(CullMode.Disabled, ((StandardMaterial3D)floor.Material.Value!).CullMode);
        var normal = Vector3.Transform(floor.Mesh.Value!.GetSurface(0).Normals[0], world.Read<LocalTransform>(entities["Floor"]).Rotation);
        Assert.True(normal.Y > 0.999f, $"floor normal {normal}");
    }

    [Fact]
    public void ASceneThatHoldsItselfIsRefused()
    {
        Write("loop.mfscene", """{ "format": 2, "nodes": [ { "name": "A", "type": "Node" }, { "name": "B", "parent": ".", "path": "Assets/loop.mfscene", "instance": "Assets/loop.mfscene" } ] }""");
        Assert.Contains("instances itself", Assert.Throws<InvalidDataException>(() => NodeScene.Load("Assets/loop.mfscene")).Message, StringComparison.Ordinal);
        Assert.Throws<InvalidDataException>(() => NodeScene.Load("Assets/loop.mfscene")); // and the same the second time
    }

    [Fact]
    public void NamesAreUniqueNextToEachOther()
    {
        var root = Parse("""{ "format": 2, "nodes": [ { "name": "A", "type": "Node" }, { "name": "B", "parent": ".", "type": "Node2D", "props": { "UniqueNameInOwner": true } } ] }""");
        root.AddChild(new Node2D { Name = "B" });
        Assert.Equal("B2", root.Children[1].Name);
        Assert.Same(root.Children[0], root.Children[1].GetNodeOrNull("%B"));
        root.RemoveChild(root.Children[0]);
        Assert.Null(root.Children[0].GetNodeOrNull("%B"));
        Assert.Throws<InvalidOperationException>(() => root.AddChild(root.Children[0]));
    }
}
