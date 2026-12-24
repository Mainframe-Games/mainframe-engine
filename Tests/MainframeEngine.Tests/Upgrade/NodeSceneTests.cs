using System.Numerics;
using System.Text;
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
