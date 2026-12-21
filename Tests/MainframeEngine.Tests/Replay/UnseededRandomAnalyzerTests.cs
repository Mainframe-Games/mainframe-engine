extern alias generators;

using System.Collections.Immutable;
using generators::MainframeEngine.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace MainframeEngine.Tests.Replay;

/// <summary>MF2001: random numbers that ignore the run's seed are reported; seeded ones are not.</summary>
public sealed class UnseededRandomAnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> Analyze(string body)
    {
        var source = $$"""
            using System;
            public static class Game
            {
                public static void Run()
                {
                    {{body}}
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "Game",
            [CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(static p => MetadataReference.CreateFromFile(p)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error));
        return await compilation
            .WithAnalyzers([new UnseededRandomAnalyzer()])
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("var n = Random.Shared.Next();", "Random.Shared")]
    [InlineData("var r = new Random();", "new Random()")]
    [InlineData("Random r = new();", "new Random()")]
    public async Task UnseededRandomIsAWarning(string body, string what)
    {
        var diagnostic = Assert.Single(await Analyze(body));
        Assert.Equal("MF2001", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Contains(what, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("var r = new Random(42); var n = r.Next();")]
    [InlineData("var g = Guid.NewGuid();")]
    public async Task SeededRandomIsNot(string body) => Assert.Empty(await Analyze(body));
}
