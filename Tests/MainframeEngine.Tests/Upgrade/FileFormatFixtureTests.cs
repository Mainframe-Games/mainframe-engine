using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;
using MainframeEngine.Upgrade;

namespace MainframeEngine.Tests.Upgrade;

/// <summary>
/// The <see cref="FileFormats"/> table against <c>Tests/Assets/Formats/&lt;kind&gt;/v&lt;n&gt;</c> (issue #425): a fixture of
/// every version of every kind a tool upgrades, a step for every past version, and old fixtures that upgrade to what the
/// engine's loaders read. Bumping a version without adding the fixture and the step fails here.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class FileFormatFixtureTests
{
    public static TheoryData<string> ToolKinds => [.. FileFormats.All.Where(static f => f.ToolUpgrades).Select(static f => f.Name)];

    private static FileFormat Kind(string name) => FileFormats.All.Single(f => f.Name == name);

    private static string FixturePath(FileFormat format, int version)
    {
        var extension = format.Suffix.StartsWith('.') ? format.Suffix : Path.GetExtension(format.Suffix);
        return Path.Combine(TestPaths.RepositoryRoot(), "Tests", "Assets", "Formats", format.Name, $"v{version}{extension}");
    }

    private static JsonObject Read(string path) =>
        (JsonObject)JsonNode.Parse(File.ReadAllText(path), documentOptions: SceneFormat.ReadOptions)!;

    private static byte[] Upgraded(FileFormat format, int version)
    {
        var path = FixturePath(format, version);
        var root = Read(path);
        Assert.Equal(version < format.Current, FileFormats.Upgrade(format, root, path));
        if (format.HasTypeVersions)
            FileFormats.UpgradeTypes(root, static name => TypeRegistry.Get(name) ?? NodeTypes.Get(name), log: null);
        return FileFormats.Write(format, root);
    }

    [Theory]
    [MemberData(nameof(ToolKinds))]
    public void EveryVersionHasAFixtureAndEveryPastVersionAStep(string kind)
    {
        var format = Kind(kind);
        for (var version = 1; version <= format.Current; version++)
        {
            var path = FixturePath(format, version);
            Assert.True(File.Exists(path), $"{format.Name} format {version} has no fixture: add {Path.GetRelativePath(TestPaths.RepositoryRoot(), path)} (a file as that version wrote it).");
            var root = Read(path);
            if (version > 1 || format.VersionWhenMissing != 1)
                Assert.True(root.ContainsKey(format.VersionKey), $"{path} must state its \"{format.VersionKey}\".");
            Assert.Equal(version, FileFormats.ReadVersion(format, root, path));
        }

        Assert.Equal(Enumerable.Range(1, format.Current - 1), format.Steps.Select(static s => s.FromVersion).Order());
        Assert.All(format.Steps, step =>
        {
            Assert.Equal(format.Name, step.Kind);
            Assert.Equal(step.FromVersion + 1, step.ToVersion);
        });
    }

    [Theory]
    [MemberData(nameof(ToolKinds))]
    public void EveryPastVersionUpgradesToTheCurrentFixture(string kind)
    {
        var format = Kind(kind);
        var current = WithoutPackKey(File.ReadAllText(FixturePath(format, format.Current)));
        Assert.Equal(current, WithoutPackKey(Encoding.UTF8.GetString(Upgraded(format, format.Current)))); // the engine's layout, untouched
        for (var version = 1; version < format.Current; version++)
            Assert.Equal(current, WithoutPackKey(Encoding.UTF8.GetString(Upgraded(format, version))));
    }

    [Fact]
    public void PlayerFilesHaveNoToolSteps()
    {
        foreach (var format in FileFormats.All.Where(static f => !f.ToolUpgrades))
            Assert.Empty(format.Steps);
        Assert.Equal(["settings", "save"], FileFormats.All.Where(static f => !f.ToolUpgrades).Select(static f => f.Name));
    }

    [Fact]
    public void KindsAreFoundByFileName()
    {
        Assert.Same(FileFormats.Project, FileFormats.ForPath("/game/project.mfproj"));
        Assert.Same(FileFormats.Scene, FileFormats.ForPath("Assets/Scenes/Main.mfscene"));
        Assert.Same(FileFormats.Resource, FileFormats.ForPath("Assets/Stats.mfres"));
        Assert.Same(FileFormats.Meta, FileFormats.ForPath("Assets/logo.png.mfmeta"));
        Assert.Same(FileFormats.Save, FileFormats.ForPath("slot1.mfsave"));
        Assert.Null(FileFormats.ForPath("Assets/data.json"));
    }

    [Theory]
    [MemberData(nameof(ToolKinds))]
    public void ANewerFileIsRefused(string kind)
    {
        var format = Kind(kind);
        var root = Read(FixturePath(format, format.Current));
        var newer = format == FileFormats.Scene ? EntityScene.Format + 1 : format.Current + 1; // 3 is a scene of entities
        root[format.VersionKey] = newer;
        var before = root.ToJsonString();
        var error = Assert.Throws<InvalidDataException>(() => FileFormats.Upgrade(format, root, "newer"));
        Assert.Contains($"{newer}", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, root.ToJsonString());
    }

    // The loaders keep their own read paths for old files; these hold them equal to the table's steps.

    [Fact]
    public void AnUpgradedProjectReadsAsTheOldOneDid()
    {
        var format = FileFormats.Project;
        for (var version = 1; version < format.Current; version++)
        {
            var old = ProjectSettingsFormat.Parse(File.ReadAllBytes(FixturePath(format, version)), "old");
            var upgraded = ProjectSettingsFormat.Parse(Upgraded(format, version), "upgraded");
            old.PackKey = upgraded.PackKey = null; // generated per read until the file has one
            Assert.Equal(Encoding.UTF8.GetString(ProjectSettingsFormat.Write(old)), Encoding.UTF8.GetString(ProjectSettingsFormat.Write(upgraded)));
        }
    }

    [Fact]
    public void AnUpgradedSceneLoadsAsTheOldOneDid()
    {
        var format = FileFormats.Scene;
        for (var version = 1; version < format.Current; version++)
            AssertSame(NodeScene.Parse(File.ReadAllBytes(FixturePath(format, version))), NodeScene.Parse(Upgraded(format, version)));
    }

    [Fact]
    public void AnUpgradedModelSidecarImportsAsTheOldOneDid()
    {
        var format = FileFormats.Meta;
        var old = JsonSerializer.Deserialize(File.ReadAllBytes(FixturePath(format, 1)), AssetJsonContext.Default.AssetMeta)!;
        var upgraded = JsonSerializer.Deserialize(Upgraded(format, 1), AssetJsonContext.Default.AssetMeta)!;
        Assert.Null(old.Format);
        Assert.Equal(AssetMeta.CurrentFormat, upgraded.Format);
        Assert.Equal(ModelShading.BlinnPhong, ModelImportSettings.FromMeta(old).Shading);
        Assert.Equal(ModelImportSettings.FromMeta(old), ModelImportSettings.FromMeta(upgraded));
    }

    [Fact]
    public void ASidecarOfAnotherImporterOnlyGetsItsFormat()
    {
        var root = (JsonObject)JsonNode.Parse("""{ "uid": "tex_f0f0a1000004", "importer": "texture", "settings": { "filter": "nearest" } }""")!;
        Assert.True(FileFormats.Upgrade(FileFormats.Meta, root, "x.png.mfmeta"));
        Assert.Equal("""{"format":2,"uid":"tex_f0f0a1000004","importer":"texture","settings":{"filter":"nearest"}}""", root.ToJsonString());
    }

    [Fact]
    public void AChildInsideAnInstanceKeepsItsPlace()
    {
        var root = (JsonObject)JsonNode.Parse("""
            { "format": 1, "root": { "type": "Node3D", "name": "Level", "children": [
                { "instance": "scn_f0f0a1000005", "name": "Player", "children": [
                    { "type": "Node3D", "name": "Hat", "parent": "Body/Head" },
                    { "type": "Node3D", "name": "Shadow" } ] } ] } }
            """)!;
        Assert.True(FileFormats.Upgrade(FileFormats.Scene, root, "x.mfscene"));
        var nodes = root["nodes"]!.AsArray();
        Assert.Equal(["Level", "Player", "Hat", "Shadow"], nodes.Select(static n => n!["name"]!.GetValue<string>()));
        Assert.Equal([null, ".", "Player/Body/Head", "Player"], nodes.Select(static n => n!["parent"]?.GetValue<string>()));
    }

    [Fact]
    public void EveryTypeVersionHasAMigration()
    {
        TypeRegistry.EnsureRegistered(typeof(Node).Assembly);
        foreach (var info in TypeRegistry.All.Where(static i => i.Version > 1))
        {
            Assert.True(
                Enumerable.Range(1, info.Version - 1).SequenceEqual(info.Migrations.Select(static m => m.FromVersion)),
                $"{info.Name} is version {info.Version}: it needs a [SerializedMigration] from every earlier version.");
        }
    }

    private static void AssertSame(MainframeEngine.Upgrade.Node expected, MainframeEngine.Upgrade.Node actual)
    {
        Assert.Equal((expected.Name, expected.GetType()), (actual.Name, actual.GetType()));
        Assert.Equal(expected.Groups, actual.Groups);
        Assert.All(NodeTypes.Of(expected).Properties, property => Assert.True(property.ValueEquals(expected, actual), $"{expected.Name}.{property.Name}"));
        Assert.Equal(expected.Children.Count, actual.Children.Count);
        for (var i = 0; i < expected.Children.Count; i++)
            AssertSame(expected.Children[i], actual.Children[i]);
    }

    private static string WithoutPackKey(string json) =>
        System.Text.RegularExpressions.Regex.Replace(json, "\"packKey\": \"[^\"]+\"", "\"packKey\": \"-\"");
}
