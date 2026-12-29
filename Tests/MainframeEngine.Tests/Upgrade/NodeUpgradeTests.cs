using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MainframeEngine.Cli;
using MainframeEngine.Cli.Upgrade;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Upgrade;

/// <summary>
/// <c>mfe upgrade --to 2.0</c> (issue #433, docs/upgrade/2.0/converting.md). That what it writes compiles is checked by build/upgrade-sample-smoke.sh, which builds the converted 1.x sample.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed partial class NodeUpgradeTests : IDisposable
{
    private const string Main = "Assets/Scenes/Main.mfscene";

    private readonly string _root = Directory.CreateTempSubdirectory("mf-node-upgrade").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // The folder is in no git repository.
    private int Run(params string[] args) => MfeCli.Run(["upgrade", "--project", _root, "--to", "2.0", "--force", .. args], _output, _error);

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private string Read(string relative) => File.ReadAllText(Path.Combine(_root, relative));

    private JsonNode Json(string relative) => JsonNode.Parse(Read(relative))!;

    private JsonObject Components(string id, string scene = Main) =>
        Json(scene)["entities"]!.AsArray().Single(entity => (string?)entity!["id"] == id)!["components"]!.AsObject();

    private JsonNode Work(string type) => Json(ProjectUpgrade.ReportFileName)["worklist"]!.AsArray().Single(item => (string?)item!["type"] == type)!;

    private Dictionary<string, string> Snapshot() => Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)
        .ToDictionary(file => Path.GetRelativePath(_root, file).Replace('\\', '/'), static file => Convert.ToHexString(File.ReadAllBytes(file)));

    private void WriteGame(string nodes, string code, string autoloads = "")
    {
        Write("project.mfproj", $$"""{ "format": 8, "name": "Old", "mainScene": "{{Main}}"{{autoloads}} }""");
        Write("Game/Game.csproj", """<Project Sdk="Microsoft.NET.Sdk" />""");
        Write("Game/Nodes.cs", "using MainframeEngine;\n\nnamespace Old;\n\n" + code);
        Write(Main, $$"""{ "format": 2, "uid": "scn_aaaaaaaaaaaa", "nodes": [ {{nodes}} ] }""");
    }

    private void CopySample()
    {
        var from = Path.Combine(TestPaths.RepositoryRoot(), "Examples", "UpgradeSample", "v1");
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(from, file);
            if (relative.Split(Path.DirectorySeparatorChar).Any(static part => part is "bin" or "obj" or "artifacts" or ".mainframe"))
                continue;
            var to = Path.Combine(_root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
    }

    [Fact]
    public void WithoutGitItNeedsForce()
    {
        WriteGame("""{ "id": "Root", "type": "Node" }""", "public class Door : Node { }");
        var before = Snapshot();

        Assert.Equal(2, MfeCli.Run(["upgrade", "--project", _root, "--to", "2.0"], _output, _error));
        Assert.Contains("not in a git repository", _error.ToString());
        Assert.Equal(before, Snapshot());
        Assert.Equal(0, Run());
        Assert.NotEqual(before, Snapshot());
    }

    [Fact]
    public void CodeInAnInactiveConditionIsKeptAndSaid()
    {
        WriteGame("""{ "id": "Root", "type": "Node" }""", """
            public class Player : Node
            {
                [Export] public float Speed { get; set; } = 3f;
            #if STEAM
                private int _achievements;
                private void Unlock() => _achievements++;
            #endif
                public override void OnReady() { }
            #if DEBUG
                private void Cheat() { }
            #else
                private void Ship() { }
            #endif
            }

            public class Plain : Node
            {
                public override void OnReady()
                {
            #if STEAM
                    Greet();
            #endif
                }
            }
            """);
        Assert.Equal(0, Run());

        var code = Read("Game/Nodes.cs");
        Assert.Contains("// #if STEAM\n//     private int _achievements;\n//     private void Unlock() => _achievements++;\n// #endif", code);
        Assert.Contains("//     private void Cheat() { }\n// #else\n//     private void Ship() { }", code);
        Assert.Contains("Greet();", code);
        Assert.Contains("#if", Work("Player")["notes"]!.ToJsonString());
        Assert.DoesNotContain("#if", Work("Plain")["notes"]?.ToJsonString() ?? ""); // it is in the system's comment
    }

    [Fact]
    public void OrdinaryCommentsAndCodeInAccessorsAreKept()
    {
        WriteGame("""{ "id": "Root", "type": "Node" }""", """
            public class Player : Node
            {
                // Tuned with the designers.
                [Export] public float Speed { get; set; } = 3f; // metres a second

                private float _health;

                [Export]
                public float Health
                {
                    get => _health;
                    set { _health = value; Redraw(); }
                }

                // Runs before the level.
                public override void OnReady() { }

                /* Not nice,
                   but it works. */
                private void Redraw() { }

                // To do: swim.
            }
            """);
        Write("Game/Player.More.cs", "// The licence of the file.\nusing MainframeEngine;\n\nnamespace Old;\n\n// Above the other part.\npublic partial class Other : Node { }\n");
        Write("Game/Other.cs", "using MainframeEngine;\n\nnamespace Old;\n\npublic partial class Other { }\n");
        Assert.Equal(0, Run());

        var code = Read("Game/Nodes.cs");
        Assert.Contains("    // Tuned with the designers.\n    public float Speed = 3f; // metres a second", code);
        Assert.Contains("set { _health = value; Redraw(); }", code);
        Assert.Contains("// Runs before the level.", code);
        Assert.Contains("// /* Not nice,\n// but it works. */", code);
        Assert.Contains("// // To do: swim.", code);
        Assert.Contains("Health does more", Work("Player")["notes"]!.ToJsonString());
        Assert.Contains("// Above the other part.", Read("Game/Player.More.cs"));
    }

    [Fact]
    public void TheSampleBecomesEntitiesAndComponents()
    {
        CopySample();
        Assert.Equal(0, Run());

        Assert.Equal(3, (int)Json(Main)["format"]!);
        var player = Components("Player");
        Assert.True(player.ContainsKey("Player"));
        Assert.True(player.ContainsKey("Character2D")); // what its base class was
        Assert.Equal("[-300,100]", player["LocalTransform2D"]!["Translation"]!.ToJsonString());
        var spawner = Components("Enemies")["EnemySpawner"]!["EnemyScene"]!["res"]!.ToString();
        Assert.Equal("Assets/Scenes/Enemy.mfscene", (string?)Json(Main)["resources"]![spawner]!["path"]);
        var picture = Components("Backdrop")["Drawing"]!["Picture"]!["res"]!.ToString();
        Assert.Equal("""{"type":"Box","props":{"Size":[960,540],"Color":[0.06,0.08,0.14,1]}}""", Json(Main)["resources"]![picture]!.ToJsonString());
        Assert.False((bool)Components("Hud")["UiPage"]!["AutoFocus"]!); // from the constructor of Hud

        var code = Read("UpgradeSample/Src/Player.cs");
        Assert.Contains("public struct Player()", code, StringComparison.Ordinal);
        Assert.Contains("public float Speed = 220f;", code, StringComparison.Ordinal);
        Assert.Contains("public readonly record struct PlayerHurt(Entity Source, int Value);", code, StringComparison.Ordinal);
        Assert.Contains("    [System(Schedule.FixedUpdate)]\n    private static void OnPhysicsProcess(ref Player self, Res<ScheduleTime> time)", code, StringComparison.Ordinal);
        Assert.Contains("        //     MoveAndSlide();", code, StringComparison.Ordinal);
        Assert.StartsWith("using System.Numerics;\nusing MainframeEngine;\n\nnamespace UpgradeSample;\n\n/// <summary>A filled", Read("UpgradeSample/Src/Box.cs"), StringComparison.Ordinal);
        Assert.Contains("class Box : CanvasDrawing", Read("UpgradeSample/Src/Box.cs"), StringComparison.Ordinal);

        var setup = Read("UpgradeSample/UpgradedGame.cs");
        Assert.Contains("PlayerSystems.AddSystems(game.Schedules);", setup, StringComparison.Ordinal);
        Assert.Contains("Countdowns.AddSystems(game.Schedules);", setup, StringComparison.Ordinal);
        Assert.Contains("game.World.Spawn(new SaveGame()); // the autoload SaveGame", setup, StringComparison.Ordinal);
        Assert.False(Json("project.mfproj").AsObject().ContainsKey("autoloads"));
        var program = Read("UpgradeSample.Desktop/Program.cs");
        Assert.Contains("#if MAINFRAME_1X", program, StringComparison.Ordinal); // it calls SceneBuilder, which builds nodes
        Assert.Contains("return GameHost.Run(args, UpgradeSample.UpgradedGame.Setup, typeof(UpgradeSample.UpgradedGame).Assembly);", program, StringComparison.Ordinal);

        Assert.Equal(["Hurt"], Work("Player")["signals"]!.AsArray().Select(static it => (string?)it));
        Assert.Equal(["\"Hurtbox\""], Work("Player")["paths"]!.AsArray().Select(static it => (string?)it));
        Assert.Contains("MF2003", Work("Player")["guide"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheMapHasTheEntityOfEachNode()
    {
        CopySample();
        Assert.Equal(0, Run());

        var map = NodeUpgrade.ReadMap(Path.Combine(_root, NodeUpgrade.MapFileName))[Main];
        Assert.Equal("Main", map["."]);
        Assert.Equal("Hurtbox", map["Player/Hurtbox"]);
        Assert.Null(map["Player/Shape"]); // a part of the collider of its body
        var ids = Json(Main)["entities"]!.AsArray().Select(static entity => (string?)entity!["id"]).ToHashSet();
        Assert.All(map.Values.Where(static id => id is not null), id => Assert.Contains(id, ids));
    }

    [Fact]
    public void ASecondRunChangesNothingAndCheckWritesNothing()
    {
        CopySample();
        var before = Snapshot();
        Assert.Equal(1, Run("--check"));
        Assert.Equal(before, Snapshot());

        Assert.Equal(0, Run());
        var first = Snapshot();
        Assert.Equal(0, Run());
        Assert.Equal(first, Snapshot());
        Assert.Equal(0, Run("--check"));
    }

    [Fact]
    public void AValueOfASceneGoesIntoTheComponentAndPathsAndGroupsBecomeEntitiesAndTags()
    {
        WriteGame(
            """
            { "type": "Node3D", "name": "Level" },
            { "type": "Guard", "name": "Guard", "parent": ".", "groups": ["bad guys"], "props": { "Position": [1, 2, 3], "Speed": 5, "Mood": "Angry", "Post": "../Post", "Lost": "../Nowhere", "Friends": ["a"] } },
            { "type": "Marker3D", "name": "Post", "parent": "." }
            """,
            """
            public enum Mood { Calm, Angry }

            public partial class Walker : Node3D
            {
                [Export] public float Speed { get; set; } = 2f;
            }

            public partial class Guard : Walker
            {
                [Export] public Mood Mood { get; set; }
                [Export] public NodePath Post { get; set; }
                [Export] public NodePath Lost { get; set; }
                [Export] public string[] Friends { get; set; } = [];
            }
            """);
        Assert.Equal(0, Run());

        var guard = Components("Guard"); // the engine has a component Walker
        Assert.Equal("""{"Speed":5}""", guard["GameWalker"]!.ToJsonString());
        Assert.Equal("""{"Mood":"Angry","Post":"Post"}""", guard["Guard"]!.ToJsonString());
        Assert.True(guard.ContainsKey("BadGuysGroup"));
        Assert.Contains("public struct BadGuysGroup : ITag;", Read("Game/UpgradedGame.cs"), StringComparison.Ordinal);
        var code = Read("Game/Nodes.cs");
        Assert.Contains("public struct Guard : IEntityReferences", code, StringComparison.Ordinal);
        Assert.Contains("visitor.Visit(ref Post);", code, StringComparison.Ordinal);
        var notes = Json(ProjectUpgrade.ReportFileName)["scenes"]![0]!["notes"]!.AsArray().Select(static it => (string?)it).ToArray();
        Assert.Contains(notes, static note => note!.Contains("'../Nowhere'", StringComparison.Ordinal));
        Assert.Contains(notes, static note => note!.Contains("""Friends cannot be in a component; the scene had ["a"]""", StringComparison.Ordinal));
    }

    [Fact]
    public void ANodeWithoutComponentsKeepsItsPlaceAndIsNoted()
    {
        WriteGame(
            """
            { "type": "Node3D", "name": "Level" },
            { "type": "Doll", "name": "Doll", "parent": ".", "props": { "Position": [1, 2, 3], "Height": 2 } }
            """,
            "public partial class Doll : Ragdoll3D\n{\n    [Export] public float Height { get; set; } = 1f;\n}\n");
        Assert.Equal(0, Run());

        Assert.Equal("""{"Doll":{"Height":2},"LocalTransform":{"Translation":[1,2,3]}}""", Components("Doll").ToJsonString());
        Assert.Contains("Doll (Doll): there are no components for this type", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void WithAProblemInASceneNothingIsWritten()
    {
        WriteGame("""{ "type": "FromALibrary", "name": "Level" }""", "public partial class Hero : Node3D { }\n");
        var scene = Read(Main);
        var code = Read("Game/Nodes.cs");
        Assert.Equal(1, Run());

        Assert.Contains("FromALibrary", _error.ToString(), StringComparison.Ordinal);
        Assert.Equal(scene, Read(Main));
        Assert.Equal(code, Read("Game/Nodes.cs"));
        Assert.False(File.Exists(Path.Combine(_root, NodeUpgrade.MapFileName)));
    }

    [Fact]
    public void CodeThatUsesNodesIsSwitchedOffWithWhatCallsIt()
    {
        WriteGame(
            """{ "type": "Node3D", "name": "Level" }""",
            """
            public partial class Hero : Node3D { }

            public static class Finding
            {
                public static Hero? HeroIn(this Node root) => root.GetNodeOrNull<Hero>("Hero");
            }

            public static class Uses
            {
                public static bool Has(dynamic level) => level.HeroIn() is not null;
            }

            public static class Stays
            {
                public static int Roll() => Random.Shared.Next(6);
            }
            """);
        Write("Game/Imports.cs", "using static Old.Finding;\n\nnamespace Old;\n\npublic static class Imports\n{\n    public static object? Run(dynamic level) => HeroIn(level);\n}\n");
        Assert.Equal(0, Run());

        var code = Read("Game/Nodes.cs");
        Assert.Equal(2, WhatIsOff().Count(code)); // Finding, and Uses with its extension method
        Assert.Contains("public static int Roll() => GameRandom.Next(6);", code, StringComparison.Ordinal);
        var imports = Read("Game/Imports.cs");
        Assert.DoesNotContain("using static", imports, StringComparison.Ordinal);
        Assert.Single(WhatIsOff().Matches(imports));
    }

    [Fact]
    public void AMemberStaysInTheComponentOnlyWithWhatItNeeds()
    {
        WriteGame(
            """{ "type": "Hero", "name": "Hero" }""",
            """
            public partial class Hero : Node3D
            {
                private const int Most = 3;
                private static readonly int[] s_levels = [1, Most];
                private static readonly System.Collections.Generic.List<Slot> s_slots = [];
                private static readonly (int, int) s_soil = (10, 0);

                /// <summary>For derived classes.</summary>
                protected const int Wait = 1800;

                [Export] public int Level { get; set; } = s_levels[0];

                private sealed class Slot;
            }
            """);
        Assert.Equal(0, Run());

        var parts = Read("Game/Nodes.cs").Split("// 1.x:");
        Assert.Contains("s_levels", parts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("s_slots", parts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("s_soil", parts[0], StringComparison.Ordinal); // nothing reads it now: CS0414
        Assert.Contains("s_soil = (10, 0)", parts[^1], StringComparison.Ordinal);
        Assert.Contains("    /// <summary>For derived classes.</summary>\n    internal const int Wait = 1800;", parts[0], StringComparison.Ordinal); // CS0666
    }

    [Fact]
    public void ADocumentThatCodePutsOnALayerIsAPageOnLayerZeroAndIsNoted()
    {
        WriteGame("""{ "type": "PauseMenu", "name": "PauseMenu", "props": { "Source": "Assets/UI/pause.rml" } }""", "public partial class PauseMenu : UiDocument;");
        Assert.Equal(0, Run());

        Assert.Equal("Assets/UI/pause.rml", (string?)Components("PauseMenu")["UiPage"]!["Source"]);
        Assert.Contains("is on no layer in this scene", Json(ProjectUpgrade.ReportFileName)["scenes"]![0]!["notes"]!.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheListOfWhatIsGoneIsThatOfTheApiBaselineAndNothingThatTheEngineHas()
    {
        // The breaks of 2.0 are out of the baseline's file since the release; a type that goes in 2.x is in it, and a 1.x game does not have it either.
        var suppressions = File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(), "MainframeEngine", "CompatibilitySuppressions.xml"));
        var removed = RemovedType().Matches(suppressions).Select(static match => match.Groups[1].Value.Split('.', '+')[^1].Split('`')[0]).ToHashSet(StringComparer.Ordinal);
        var here = typeof(Engine).Assembly.GetExportedTypes().Select(static type => type.Name.Split('`')[0]).ToHashSet(StringComparer.Ordinal);
        removed.ExceptWith(here);

        Assert.Empty(GameCode.GoneTypes.Intersect(here));
        Assert.Empty(removed.Except(GameCode.GoneTypes)); // add them to Tools/MainframeEngine.Cli/Upgrade/GoneTypes.txt
    }

    [Fact]
    public void ABaselineThatNamesNodesIsComparedWithTheirEntities()
    {
        const string header = """{"format":1,"scene":"Assets/Scenes/Main.mfscene","device":"x"}""";
        var map = new Dictionary<string, string?> { ["Pile/Crate"] = "Crate", ["Crate"] = "Crate2" };
        Write("a/watch.jsonl", header + "\n" + """{"tick":0,"values":{"Pile/Crate":{"position":[1,2]},"Crate":{"position":[5,5]}}}""");
        Write("b/watch.jsonl", header + "\n" + """{"tick":0,"values":{"Crate":{"position":[1,2]},"Crate2":{"position":[5,5]}}}""");

        Assert.Null(Baseline.Compare(Path.Combine(_root, "a"), Path.Combine(_root, "b"), map).Failure);
        Assert.Null(Baseline.Compare(Path.Combine(_root, "b"), Path.Combine(_root, "b"), map).Failure); // recorded on 2.0
        Assert.NotNull(Baseline.Compare(Path.Combine(_root, "a"), Path.Combine(_root, "b")).Failure);
    }

    [GeneratedRegex("#if MAINFRAME_1X\n")]
    private static partial Regex WhatIsOff();

    [GeneratedRegex(@"<DiagnosticId>CP0001</DiagnosticId>\s*<Target>T:([^<]+)</Target>")]
    private static partial Regex RemovedType();
}
