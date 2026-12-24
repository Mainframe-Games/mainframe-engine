extern alias generators;

using System.Collections.Immutable;
using generators::MainframeEngine.Generators;
using MainframeEngine.Cli.Upgrade;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace MainframeEngine.Tests.Upgrade;

/// <summary>The MF2002–MF2007 readiness rules (issue #426): info-level, one per node pattern 2.0 replaces.</summary>
public sealed class UpgradeReadinessAnalyzerTests
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(static p => !Path.GetFileName(p).StartsWith("MainframeEngine", StringComparison.Ordinal))
            .Select(static p => MetadataReference.CreateFromFile(p)),
    ];

    private const string Game = """
        using System;
        using MainframeEngine;

        namespace Game;

        public class Player : Node3D
        {
            [Signal] public event Action? Died;

            public event Action? Plain;

            protected override void OnReady()
            {
                AddToGroup("players");
                var hud = GetNode<Node>("../Hud");
                if (Tree!.HasGroup("enemies") && hud.HasNode("Bar"))
                    Died?.Invoke();
                Plain?.Invoke();
            }

            protected override void OnProcess(in GameTime gameTime) { }

            protected override void OnPhysicsProcess(float delta) { }

            public Node Spawn(PackedScene scene) => scene.Instantiate<Node3D>();
        }

        public class Boss : Player
        {
            protected override void OnProcess(in GameTime gameTime) { }
        }

        public class Stats
        {
            public void OnProcess() { }
        }
        """;

    // What the analyzer looks for in the 1.x engine that the game is built with.
    private const string Engine = """
        namespace MainframeEngine;

        public sealed class SignalAttribute : System.Attribute;

        public struct GameTime;

        public class SceneTree
        {
            public bool HasGroup(string group) => false;
        }

        public class Node
        {
            public SceneTree? Tree => null;

            public void AddToGroup(string group) { }

            public T GetNode<T>(string path) where T : Node, new() => new T();

            public bool HasNode(string path) => false;

            protected virtual void OnReady() { }

            protected virtual void OnProcess(in GameTime gameTime) { }

            protected virtual void OnPhysicsProcess(float delta) { }
        }

        public class Node3D : Node;

        public class PackedScene
        {
            public T Instantiate<T>() where T : Node, new() => new T();
        }
        """;

    private static ImmutableArray<Diagnostic> Analyze(string source, string assemblyName = "Game", ReportDiagnostic general = ReportDiagnostic.Default)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [
                CSharpSyntaxTree.ParseText(source, path: "Game.cs", cancellationToken: TestContext.Current.CancellationToken),
                CSharpSyntaxTree.ParseText(Engine, path: "Engine.cs", cancellationToken: TestContext.Current.CancellationToken),
            ],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, generalDiagnosticOption: general));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error));
        return compilation
            .WithAnalyzers([new UpgradeReadinessAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)
            .GetAwaiter().GetResult();
    }

    private static string[] Messages(ImmutableArray<Diagnostic> diagnostics, string id) =>
        [.. diagnostics.Where(d => d.Id == id && d.Location.SourceTree?.FilePath == "Game.cs").OrderBy(static d => d.Location.SourceSpan.Start).Select(static d => d.GetMessage(System.Globalization.CultureInfo.InvariantCulture))];

    [Fact]
    public void NodeSubclassesAreFlagged() => Assert.Equal(
        ["'Player' derives from Node3D: in 2.0 a node type becomes components with systems",
         "'Boss' derives from Player: in 2.0 a node type becomes components with systems"],
        Messages(Analyze(Game), "MF2002"));

    [Fact]
    public void ProcessOverridesAreFlagged() => Assert.Equal(
        ["'Player.OnProcess' is per-node frame logic: in 2.0 it becomes a system",
         "'Player.OnPhysicsProcess' is per-node frame logic: in 2.0 it becomes a system",
         "'Boss.OnProcess' is per-node frame logic: in 2.0 it becomes a system"],
        Messages(Analyze(Game), "MF2003")); // not Stats.OnProcess, which is no node's

    [Fact]
    public void NodePathLookupsAreFlagged() => Assert.Equal(
        ["'GetNode' finds a node by path: in 2.0 an entity is found by a query or held as a reference",
         "'HasNode' finds a node by path: in 2.0 an entity is found by a query or held as a reference"],
        Messages(Analyze(Game), "MF2004"));

    [Fact]
    public void SignalsAreFlagged() => Assert.Equal(
        ["[Signal] event 'Died': in 2.0 a signal becomes an event that systems read"],
        Messages(Analyze(Game), "MF2005")); // not the plain C# event

    [Fact]
    public void GroupsAreFlagged() => Assert.Equal(
        ["'AddToGroup' uses a node group: in 2.0 a group becomes a tag component and a query",
         "'HasGroup' uses a node group: in 2.0 a group becomes a tag component and a query"],
        Messages(Analyze(Game), "MF2006"));

    [Fact]
    public void InstantiateIsFlagged() => Assert.Equal(
        ["'PackedScene.Instantiate' builds a node tree: in 2.0 a prefab is spawned through commands"],
        Messages(Analyze(Game), "MF2007"));

    [Fact]
    public void EveryRuleIsInfoWithAGuideAnchorAndNeverFailsABuild()
    {
        var rules = new UpgradeReadinessAnalyzer().SupportedDiagnostics;
        Assert.Equal(ReadinessScan.InfoIds, rules.Select(static r => r.Id)); // the ids `mfe upgrade --check` raises to read them
        var guide = File.ReadAllText(Path.Combine(TestAssets.TestPaths.RepositoryRoot(), "docs", "upgrade", "2.0", "patterns.md"));
        Assert.All(rules, rule =>
        {
            Assert.Equal(DiagnosticSeverity.Info, rule.DefaultSeverity);
            Assert.EndsWith($"docs/upgrade/2.0/patterns.md#{rule.Id}", rule.HelpLinkUri, StringComparison.Ordinal);
            Assert.Contains($"<a id=\"{rule.Id}\"></a>", guide, StringComparison.Ordinal);
        });

        // Warnings as errors (the template's setting) leaves info diagnostics as they are.
        var strict = Analyze(Game, general: ReportDiagnostic.Error);
        Assert.NotEmpty(strict);
        Assert.All(strict, static d => Assert.Equal(DiagnosticSeverity.Info, d.Severity));
    }

    [Fact]
    public void TheEngineItselfIsNotAnalysed() => Assert.Empty(Analyze(Game, assemblyName: "MainframeEngine"));
}
