extern alias generators;

using System.Collections.Immutable;
using generators::MainframeEngine.Generators;
using MainframeEngine.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace MainframeEngine.Tests.Ecs;

/// <summary>MFG015 and MFG016 (issue #360): lambdas that capture in a system, and tags with data.</summary>
public sealed class EcsAnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> Analyze(string body)
    {
        var source = $$"""
            using System;
            using MainframeEngine.Ecs;
            public struct Position { public float X; }
            public static class Helper { public static void Each(Func<float, float> f) { } }
            {{body}}
            """;
        var compilation = CSharpCompilation.Create(
            "EcsAnalyzerTests.Game",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Append(typeof(World).Assembly.Location).Distinct().Select(static p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error));
        return await compilation
            .WithAnalyzers([new EcsAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

    private static string System(string statements) =>
        $"public static partial class S {{ const float Scale = 2f; static float s_total; [System] static void Run(Span<Position> positions, Commands commands) {{ {statements} }} }}";

    [Theory]
    [InlineData("var k = 2f; Helper.Each(x => x * k);", "'k'")]
    [InlineData("Helper.Each(x => { commands.Clear(); return x; });", "'commands'")]
    [InlineData("for (var i = 0; i < 3; i++) { var j = i; Helper.Each(x => { Func<float> inner = () => x + j; return inner(); }); }", "'j'")]
    public async Task ACapturingLambdaInASystemIsAnError(string statements, string captured)
    {
        var diagnostics = await Analyze(System(statements));
        Assert.NotEmpty(diagnostics);
        Assert.All(diagnostics, static d => Assert.Equal("MFG015", d.Id));
        Assert.Contains(captured, diagnostics[0].GetMessage(global::System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Helper.Each(static x => x * 2f);")]
    [InlineData("Helper.Each(x => { var y = x * Scale; s_total += y; return y; });")]
    [InlineData("const float K = 3f; Helper.Each(x => x * K);")]
    public async Task ALambdaThatCapturesNothingIsFine(string statements) => Assert.Empty(await Analyze(System(statements)));

    [Fact]
    public async Task HandWrittenSystemsAreCheckedAndOtherCodeIsNot()
    {
        var diagnostics = await Analyze("""
            public sealed class Hand : EcsSystem
            {
                private float _k;
                public override string Name => "hand";
                public override Schedule Schedule => Schedule.Update;
                protected override void Describe(SystemAccess access) { var n = 1f; Helper.Each(x => x + n); }
                protected override void Execute(ChunkView chunk) => Helper.Each(x => x * _k);
            }
            """);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("MFG015", diagnostic.Id);
        Assert.Contains("'this'", diagnostic.GetMessage(global::System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public struct Frozen : ITag { public int Frames; }", "Frames")]
    [InlineData("public struct Frozen : ITag { public int Frames { get; set; } }", "Frames")]
    public async Task ATagWithDataIsAnError(string body, string field)
    {
        var diagnostic = Assert.Single(await Analyze(body));
        Assert.Equal("MFG016", diagnostic.Id);
        Assert.Contains($"'{field}'", diagnostic.GetMessage(global::System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyTagIsFine() => Assert.Empty(await Analyze("public struct Frozen : ITag { public const int Max = 3; public static int Count; }"));
}
