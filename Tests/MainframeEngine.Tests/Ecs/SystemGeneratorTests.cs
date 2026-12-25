extern alias generators;

using System.Collections.Immutable;
using generators::MainframeEngine.Generators;
using MainframeEngine.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MainframeEngine.Tests.Ecs;

/// <summary>
/// The <c>[System]</c> half of <c>MainframeEngine.Generators</c> (issue #358): what it emits compiles, and methods it
/// cannot turn into a system are reported with what to change. What the emitted systems do is in
/// <see cref="SchedulesTests"/>, which runs them.
/// </summary>
public sealed class SystemGeneratorTests
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(World).Assembly.Location),
    ];

    private const string Header = """
        using System;
        using MainframeEngine.Ecs;

        namespace Game;

        public struct Position { public float X; }
        public struct Velocity { public float X; }
        public struct Name { public string Text; }
        public struct Frozen : ITag;
        public struct Clock { public float Delta; }

        """;

    private static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics, GeneratorDriverRunResult Result) Run(string body)
    {
        var compilation = CSharpCompilation.Create(
            "SystemGeneratorTests.Game",
            [CSharpSyntaxTree.ParseText(Header + body, path: "Game.cs", cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new SystemGenerator());
        driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        return (output, diagnostics, driver.GetRunResult());
    }

    [Fact]
    public void EmittedSystemsCompile()
    {
        var (output, diagnostics, result) = Run("""
            public static partial class Movement
            {
                [System(Schedule.FixedUpdate)]
                [Without(typeof(Frozen))]
                static void Integrate(ref Position position, in Velocity velocity, Res<Clock> clock) => position.X += velocity.X * clock.Value.Delta;

                [System, After(typeof(Movement), nameof(Integrate)), Changed(typeof(Position))]
                static void Wrap(Span<Position> positions, ReadOnlySpan<Entity> entities, ResMut<Clock> clock, Commands commands) { }

                [System(Schedule.Extract), With(typeof(Frozen))]
                static void Thaw(Entity entity, Commands commands) => commands.Remove<Frozen>(entity);

                [System(Schedule.PostUpdate)]
                static void Tick(ResMut<Clock> clock) => clock.Value.Delta = 1f;

                [System]
                static void Chase(ref Velocity velocity, in Position position, Lookup<Position> positions, LookupMut<Clock> clocks) { }

                [System]
                static void Build(World world, EventReader<Velocity> events, Commands commands) { }
            }

            public partial struct Other
            {
                [System]
                public static void Stop(ref Velocity velocity) => velocity.X = 0f;
            }
            """);

        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var source = string.Concat(result.GeneratedTrees.Select(t => t.GetText(TestContext.Current.CancellationToken).ToString()));
        Assert.Equal(2, result.GeneratedTrees.Length);
        Assert.Contains("public override string Name => \"Game.Movement.Integrate\";", source, StringComparison.Ordinal);
        Assert.Contains("access.Write<global::Game.Position>();", source, StringComparison.Ordinal);
        Assert.Contains("access.Read<global::Game.Velocity>();", source, StringComparison.Ordinal);
        Assert.Contains("access.ReadResource<global::Game.Clock>();", source, StringComparison.Ordinal);
        Assert.Contains("access.LooksUp<global::Game.Position>();", source, StringComparison.Ordinal);
        Assert.Contains("access.LooksUpToWrite<global::Game.Clock>();", source, StringComparison.Ordinal);
        Assert.Contains("access.HasNot<global::Game.Frozen>();", source, StringComparison.Ordinal);
        Assert.Contains("access.RunsAfter(\"Game.Movement.Integrate\");", source, StringComparison.Ordinal);
        Assert.Contains("if (!(chunk.HasChanged<global::Game.Position>(LastRunTick)))", source, StringComparison.Ordinal);
        Assert.Contains("schedules.Add(new ThawSystem());", source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public static class S { [System] static void Run(ref Position p) { } }", "MFG013", "partial")]
    [InlineData("public static partial class S { [System] void Run(ref Position p) { } }", "MFG013", "static")]
    [InlineData("public static partial class S { [System] static int Run(ref Position p) => 0; }", "MFG013", "returns void")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p, Span<Velocity> v) { } }", "MFG013", "one kind")]
    [InlineData("public static partial class S { [System] static void Run(ref Position a, in Position b) { } }", "MFG013", "twice")]
    [InlineData("public static partial class S { [System] static void Run(EventReader<Position> r, EventWriter<Position> w) { } }", "MFG013", "same events twice")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p, Lookup<Position> l) { } }", "MFG013", "only as LookupMut")]
    [InlineData("public static partial class S { [System] static void Run(in Position p, LookupMut<Position> l) { } }", "MFG013", "only as LookupMut")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p, Lookup<Frozen> l) { } }", "MFG014", "[With(typeof(Frozen))]")]
    [InlineData("public static partial class S { [System] static void Run(Entity e) { } }", "MFG013", "[With(typeof(...))]")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p) { } [System] static void Run(ref Velocity v) { } }", "MFG013", "rename one")]
    [InlineData("public static partial class S { [System] static void Run(ref Name n) { } }", "MFG014", "its field 'Text' is a string")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p, in Frozen f) { } }", "MFG014", "[With(typeof(Frozen))]")]
    [InlineData("public static partial class S { [System] static void Run(Position p) { } }", "MFG014", "ref T")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p, World world) { } }", "MFG013", "takes the World")]
    [InlineData("public static partial class S { [System] static void Run(World world, Lookup<Position> l) { } }", "MFG013", "takes the World")]
    [InlineData("public static partial class S { [System] static void Run(ref Position p, string s) { } }", "MFG014", "cannot take")]
    [InlineData("public static partial class S { [System] static void Run(out Position p) { p = default; } }", "MFG014", "out parameter")]
    public void MethodsThatCannotBeSystemsAreReported(string body, string id, string says)
    {
        var (_, diagnostics, _) = Run(body);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(id, diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains(says, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.Equal("Game.cs", diagnostic.Location.GetLineSpan().Path);
    }
}
