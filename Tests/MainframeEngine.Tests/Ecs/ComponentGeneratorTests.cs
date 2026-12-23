extern alias generators;

using System.Collections.Immutable;
using generators::MainframeEngine.Generators;
using MainframeEngine.Ecs;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MainframeEngine.Tests.Ecs;

/// <summary>What the generator says about <c>[Component]</c> structs it cannot save (MFG017). What it emits runs in <see cref="EntitySceneTests"/>.</summary>
public sealed class ComponentGeneratorTests
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(World).Assembly.Location),
    ];

    private static (Compilation Output, ImmutableArray<Diagnostic> Diagnostics) Run(string body)
    {
        var compilation = CSharpCompilation.Create(
            "ComponentGeneratorTests.Game",
            [CSharpSyntaxTree.ParseText("using System;\nusing System.Numerics;\nusing MainframeEngine;\nusing MainframeEngine.Ecs;\nnamespace Game;\n" + body, cancellationToken: TestContext.Current.CancellationToken)],
            References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        CSharpGeneratorDriver.Create(new ComponentGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        return (output, diagnostics);
    }

    [Fact]
    public void EveryKindOfFieldCompiles()
    {
        var (output, diagnostics) = Run("""
            public enum Mood { Calm, Angry }
            public struct Range { public float Low; public float High; }

            [Component]
            public struct Everything : IEntityReferences
            {
                public bool @bool;
                public byte Small;
                public ulong Big;
                public double Exact;
                public Mood Mood;
                public Mood? Before;
                public Vector3 Place;
                public MainframeEngine.Color Color;
                public Range Range;
                public Range? Other;
                public Entity Friend;
                public AudioBusName Bus;
                public ResourceHandle<Mesh> Mesh;
                public const int Constant = 1;
                public static int Shared;
                internal IntPtr Hidden;

                public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Friend);
            }

            [Component] public struct Tag : ITag;
            """);
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static d => d.Severity == DiagnosticSeverity.Error));
        var source = output.SyntaxTrees.Last().ToString();
        Assert.Contains("\"High\"", source);
        Assert.DoesNotContain("Hidden", source);
        Assert.DoesNotContain("Shared", source);
    }

    [Theory]
    [InlineData("[Component] public struct A { public string Name; }", "must be an unmanaged struct")]
    [InlineData("[Component] public readonly struct A { public readonly int X; }", "not readonly")]
    [InlineData("[Component] public struct A<T> where T : unmanaged { public T X; }", "not generic")]
    [InlineData("public class Outer { [Component] private struct A { public int X; } }", "public or internal")]
    [InlineData("[Component] public struct A { public IntPtr Pointer; }", "field 'Pointer'")]
    [InlineData("[Component] public struct A { public Entity Other; }", "IEntityReferences")]
    [InlineData("[Component] public struct A { public int X; } public class Outer { [Component] public struct A { public int X; } }", "shares its name")]
    public void WhatCannotBeSavedIsReported(string body, string expected)
    {
        var diagnostic = Assert.Single(Run(body).Diagnostics);
        Assert.Equal("MFG017", diagnostic.Id);
        Assert.Contains(expected, diagnostic.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
    }
}
