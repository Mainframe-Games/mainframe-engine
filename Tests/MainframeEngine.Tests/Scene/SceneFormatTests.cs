using System.Text;
using System.Text.Json;
using MainframeEngine.Serialization;

namespace MainframeEngine.Tests.Scene;

/// <summary>
/// Scene file format 2: the text layout, stable resource keys and the flat node list (see
/// docs/assets/scene-serialization.md).
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class SceneFormatTests
{
    private static T Own<T>(Node root, Node parent, T child) where T : Node
    {
        parent.AddChild(child);
        child.Owner = root;
        return child;
    }

    private static string[] ResourceKeys(JsonElement file) =>
        file.TryGetProperty("resources", out var table) ? table.EnumerateObject().Select(p => p.Name).ToArray() : [];

    // ---------------------------------------------------------------------------------------------
    // Resource keys
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void Format1NumberedKeysAreReplacedOnSave()
    {
        const string json = """
            { "format": 1,
              "resources": { "1": { "type": "TestResource", "props": { "Value": 5, "Next": { "res": "2" } } },
                             "2": { "type": "TestResource", "props": { "Value": 6 } } },
              "root": { "type": "AllTypesNode", "name": "Old", "props": { "Data": { "res": "1" } } } }
            """;
        var root = PackedScene.Parse(Encoding.UTF8.GetBytes(json)).Instantiate<AllTypesNode>();
        Assert.Equal(6, root.Data!.Next!.Value);

        var file = SceneJson.Parse(SceneSaver.ToJson(root));
        root.Free();
        Assert.Equal(SceneFormat.Current, file.GetProperty("format").GetInt32());
        Assert.All(ResourceKeys(file), k => Assert.StartsWith("TestResource_", k, StringComparison.Ordinal));
        Assert.Equal("Old", SceneJson.Root(file).GetProperty("name").GetString());
    }

    // ---------------------------------------------------------------------------------------------
    // Node list
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public void NodesAreListedInTreeOrderWithTheirParentPaths()
    {
        var root = new Node3D { Name = "Level" };
        var a = Own(root, root, new Node3D { Name = "A" });
        Own(root, a, new PlainNode { Name = "B" });
        Own(root, root, new PlainNode { Name = "C" });
        a.AddChild(new PlainNode { Name = "Runtime" }); // not owned: not saved
        var file = SceneJson.Parse(SceneSaver.ToJson(root));
        root.Free();

        var nodes = file.GetProperty("nodes").EnumerateArray().ToArray();
        Assert.Equal(["Level", "A", "B", "C"], nodes.Select(n => n.GetProperty("name").GetString()));
        Assert.False(nodes[0].TryGetProperty("parent", out _));
        Assert.Equal([".", "A", "."], nodes.Skip(1).Select(n => n.GetProperty("parent").GetString()));
        Assert.False(file.TryGetProperty("root", out _));

        var copy = PackedScene.Parse(SceneFormat.FormatJson(Encoding.UTF8.GetBytes(file.GetRawText()))).Instantiate();
        Assert.Equal(["A", "C"], copy.Children.Select(c => c.Name));
        Assert.Same(copy, copy.GetNode("A/B").Owner);
        copy.Free();
    }

    [Theory]
    [InlineData("""[ { "name": "R", "type": "Node3D", "parent": "." } ]""", "the first node is the root")]
    [InlineData("""[ { "name": "R", "type": "Node3D" }, { "name": "A", "type": "Node3D" } ]""", "node 'A' has no \"parent\"")]
    [InlineData("""[ { "name": "R", "type": "Node3D" }, { "name": "A", "type": "Node3D", "parent": "Missing" } ]""", "parent 'Missing' of 'A'")]
    [InlineData("""[ { "name": "R", "type": "Node3D" }, { "name": "A", "type": "Node3D", "parent": "." }, { "name": "A", "type": "Node3D", "parent": "." } ]""", "two nodes are named 'A'")]
    [InlineData("""[ { "name": "R", "type": "Node3D" }, { "name": "A", "type": "Node3D", "parent": "." }, { "name": "X", "type": "Node3D", "parent": "A/Inner" } ]""", "parent 'A/Inner' of 'X'")]
    [InlineData("""[]""", "must be a non-empty array")]
    public void InvalidNodeListsAreReported(string nodes, string message)
    {
        var json = Encoding.UTF8.GetBytes($$"""{ "format": 2, "nodes": {{nodes}} }""");
        var e = Assert.Throws<InvalidDataException>(() => PackedScene.Parse(json));
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NewerFormatsAreRejected()
    {
        var e = Assert.Throws<InvalidDataException>(() => PackedScene.Parse("""{ "format": 4, "nodes": [] }"""u8.ToArray()));
        Assert.Contains("reads up to 2", e.Message, StringComparison.Ordinal);
    }
}
