using System.Diagnostics;
using System.Text.Json;
using MainframeEngine.Cli;
using MainframeEngine.Cli.Upgrade;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Upgrade;

/// <summary><c>mfe upgrade</c> on a 1.x project (issue #425, docs/upgrade/2.0/files.md).</summary>
[Collection(nameof(SerialResources))]
public sealed class MfeUpgradeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mf-mfe-upgrade").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private int Run(params string[] args) => MfeCli.Run(["upgrade", "--project", _root, "--no-code", .. args], _output, _error);

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private bool Exists(string relative) => File.Exists(Path.Combine(_root, relative));

    private static string Fixture(string kind, string file) =>
        File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(), "Tests", "Assets", "Formats", kind, file));

    private Dictionary<string, string> Snapshot() => Directory
        .EnumerateFiles(_root, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(_root, file).Replace('\\', '/'), static file => Convert.ToHexString(File.ReadAllBytes(file)));

    // A project as an old engine left it: every kind at version 1, legacy file names, a player file.
    private void WriteOldProject()
    {
        Write("project.mfproj", Fixture("project", "v1.mfproj").Replace("Main.mfscene", "Main.mscene", StringComparison.Ordinal));
        Write("Assets/Scenes/Main.mscene", Fixture("scene", "v1.mfscene"));
        Write("Assets/Materials/Blue.mres", Fixture("resource", "v1.mfres"));
        Write("Assets/Models/crate.glb.meta", Fixture("meta", "v1.mfmeta"));
        Write("Assets/Scenes/Current.mfscene", Fixture("scene", "v2.mfscene"));
        Write("Game/Src/Player.cs", """Tree.ChangeSceneToFile("Assets/Scenes/Main.mscene"); var n = volume.probes.Length;""");
        Write("Game/obj/project.assets.json", """{ "x": "Main.mscene" }""");
        Write("Saves/settings.json", """{ "format": 1 }""");
    }

    [Fact]
    public void UpgradeBringsEveryFileToTheCurrentFormat()
    {
        WriteOldProject();
        Assert.Equal(0, Run());

        Assert.Equal(Fixture("scene", "v2.mfscene"), Read("Assets/Scenes/Main.mfscene"));
        Assert.Equal(Fixture("resource", "v2.mfres"), Read("Assets/Materials/Blue.mfres"));
        Assert.Equal(Fixture("meta", "v2.mfmeta"), Read("Assets/Models/crate.glb.mfmeta"));
        Assert.False(Exists("Assets/Scenes/Main.mscene"));
        Assert.False(Exists("Assets/Materials/Blue.mres"));
        Assert.False(Exists("Assets/Models/crate.glb.meta"));

        var project = ProjectSettingsFormat.Parse(File.ReadAllBytes(Path.Combine(_root, "project.mfproj")), "project.mfproj");
        Assert.Equal("Assets/Scenes/Main.mfscene", project.MainScene);
        Assert.False(project.PackKeyUnsaved); // the 5 → 6 step's key is in the file now
        Assert.Contains($"\"format\": {ProjectSettingsFormat.Current}", Read("project.mfproj"), StringComparison.Ordinal);

        // Paths in code follow; a member access that only looks like one, build output and the player's files do not.
        Assert.Equal("""Tree.ChangeSceneToFile("Assets/Scenes/Main.mfscene"); var n = volume.probes.Length;""", Read("Game/Src/Player.cs"));
        Assert.Equal("""{ "x": "Main.mscene" }""", Read("Game/obj/project.assets.json"));
        Assert.Equal("""{ "format": 1 }""", Read("Saves/settings.json"));

        // The scene loads, with the old defaults its types had.
        var scene = MainframeEngine.Upgrade.NodeScene.Parse(File.ReadAllBytes(Path.Combine(_root, "Assets/Scenes/Main.mfscene")));
        Assert.True(scene.GetNodeOrNull<MainframeEngine.Upgrade.OmniLight3D>("Lamp")!.CastsShadows);

        using var report = JsonDocument.Parse(Read(ProjectUpgrade.ReportFileName));
        Assert.True(report.RootElement.GetProperty("applied").GetBoolean());
        var files = report.RootElement.GetProperty("files").EnumerateArray().ToDictionary(static f => f.GetProperty("path").GetString()!);
        Assert.Equal(
            ["Assets/Materials/Blue.mfres", "Assets/Models/crate.glb.mfmeta", "Assets/Scenes/Main.mfscene", "Game/Src/Player.cs", "project.mfproj"],
            files.Keys.Order(StringComparer.Ordinal));
        var main = files["Assets/Scenes/Main.mfscene"];
        Assert.Equal("Assets/Scenes/Main.mscene", main.GetProperty("renamedFrom").GetString());
        Assert.Equal((1, 2), (main.GetProperty("from").GetInt32(), main.GetProperty("to").GetInt32()));
        Assert.Equal(["OmniLight3D", "StandardMaterial3D"], main.GetProperty("types").EnumerateArray().Select(static t => t.GetProperty("type").GetString()));
        Assert.True(files["project.mfproj"].GetProperty("pathsRewritten").GetBoolean());
    }

    [Fact]
    public void UpgradeIsIdempotent()
    {
        WriteOldProject();
        Assert.Equal(0, Run());
        var first = Snapshot();

        Assert.Equal(0, Run());
        Assert.Equal(first, Snapshot());
        Assert.Contains("Every file is in the format this engine writes.", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal(0, Run("--check"));
    }

    [Fact]
    public void UpgradeRefusesNewerFormats()
    {
        WriteOldProject();
        Write("Assets/Scenes/Future.mfscene", """{ "format": 99, "nodes": [ { "type": "Node3D", "name": "Later" } ] }""");
        var before = Snapshot();

        Assert.Equal(1, Run());
        Assert.Equal(before, Snapshot()); // nothing renamed, nothing rewritten, no report
        Assert.Contains("has scene format 99; this build reads up to 2", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("Nothing was written.", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, Run("--check"));
    }

    [Fact]
    public void CheckListsWhatIsOldAndWritesNothing()
    {
        WriteOldProject();
        var before = Snapshot();

        Assert.Equal(1, Run("--check"));
        Assert.Equal(before, Snapshot());
        var text = _output.ToString();
        Assert.Contains("Assets/Scenes/Main.mfscene: renamed from Main.mscene; scene format 1 → 2; OmniLight3D v1 → v2; StandardMaterial3D v1 → v2", text, StringComparison.Ordinal);
        Assert.Contains($"project.mfproj: project format 1 → {ProjectSettingsFormat.Current}; legacy file names in it updated", text, StringComparison.Ordinal);
        Assert.Contains("5 file(s) to upgrade. Run 'mfe upgrade' to rewrite them.", text, StringComparison.Ordinal);

        _output.GetStringBuilder().Clear();
        Assert.Equal(1, Run("--check", "--json"));
        using var report = JsonDocument.Parse(_output.ToString());
        Assert.False(report.RootElement.GetProperty("applied").GetBoolean());
        Assert.False(report.RootElement.GetProperty("upToDate").GetBoolean());
        Assert.Equal(5, report.RootElement.GetProperty("files").GetArrayLength());
    }

    [Fact]
    public void ALegacyFileWhoseNewNameIsTakenIsLeftAlone()
    {
        Write("project.mfproj", Fixture("project", $"v{ProjectSettingsFormat.Current}.mfproj"));
        Write("Assets/Scenes/Main.mscene", Fixture("scene", "v1.mfscene"));
        Write("Assets/Scenes/Main.mfscene", Fixture("scene", "v2.mfscene"));
        Write("Assets/UI/settings.layout.json", "{}"); // someone's own file, not a shader's layout

        Assert.Equal(0, Run());
        Assert.True(Exists("Assets/Scenes/Main.mscene"));
        Assert.True(Exists("Assets/UI/settings.layout.json"));
        Assert.Contains("Assets/Scenes/Main.mscene: left alone, its new name is already taken", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void ADirtyGitTreeIsRefusedUnlessForced()
    {
        WriteOldProject();
        if (!Git("init", "--quiet"))
            return; // no git on this machine: nothing to refuse
        var before = Snapshot();

        Assert.Equal(2, Run());
        Assert.Contains("has uncommitted changes", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(before.Keys.Where(static k => !k.StartsWith(".git/", StringComparison.Ordinal)).Order(), Snapshot().Keys.Where(static k => !k.StartsWith(".git/", StringComparison.Ordinal)).Order());
        Assert.False(Exists(ProjectUpgrade.ReportFileName));

        Assert.Equal(1, Run("--check")); // reading is always allowed
        Assert.Equal(0, Run("--force"));
        Assert.True(Exists("Assets/Scenes/Main.mfscene"));
    }

    [Fact]
    public void TheReadinessScanReadsTheCompilersLines()
    {
        var root = OperatingSystem.IsWindows() ? @"C:\game" : "/game";
        var file = Path.Combine(root, "Src", "Player.cs");
        var output = $"""
              Game -> {Path.Combine(root, "bin", "Game.dll")}
            {file}(12,5): warning MF2003: 'Player' overrides OnProcess: in 2.0 per-frame logic is a system [{Path.Combine(root, "Game.csproj")}]
            {file}(12,5): warning MF2003: 'Player' overrides OnProcess: in 2.0 per-frame logic is a system [{Path.Combine(root, "Game.csproj")}]
            {file}(4,21): warning MF2002: 'Player' derives from Node [{Path.Combine(root, "Game.csproj")}]
            {file}(30,9): warning CS0168: unused [{Path.Combine(root, "Game.csproj")}]
            """;
        var found = ReadinessScan.Parse(output, root);
        Assert.Equal(
            [new CodeDiagnostic("MF2002", "Src/Player.cs", 4, "'Player' derives from Node"),
             new CodeDiagnostic("MF2003", "Src/Player.cs", 12, "'Player' overrides OnProcess: in 2.0 per-frame logic is a system")],
            found);
    }

    private bool Git(params string[] args)
    {
        try
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = _root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in args)
                start.ArgumentList.Add(argument);
            using var git = Process.Start(start)!;
            git.WaitForExit();
            return git.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}
