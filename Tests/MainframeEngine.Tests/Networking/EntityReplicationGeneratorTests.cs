extern alias generators;

using System.Collections.Immutable;
using generators::MainframeEngine.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace MainframeEngine.Tests.Networking;

/// <summary>What the generator writes for <c>[Replicated]</c> components, and what it refuses. <see cref="EntityReplicationTests"/> runs the code.</summary>
public sealed class EntityReplicationGeneratorTests
{
    private static readonly ImmutableArray<MetadataReference> s_references =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(Resource).Assembly.Location),
    ];

    private static (string Generated, string[] Reported) Run(string components)
    {
        var cancel = TestContext.Current.CancellationToken;
        var source = $$"""
            using System.Numerics;
            using MainframeEngine;
            using MainframeEngine.Ecs;
            namespace Game;
            {{components}}
            """;
        var compilation = CSharpCompilation.Create("Game", [CSharpSyntaxTree.ParseText(source, cancellationToken: cancel)], s_references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));
        var driver = CSharpGeneratorDriver.Create(new ReplicatedComponentGenerator()).RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, cancel);
        Assert.Empty(output.GetDiagnostics(cancel).Where(static d => d.Severity == DiagnosticSeverity.Error));
        return (string.Concat(driver.GetRunResult().GeneratedTrees.Select(static tree => tree.ToString())), [.. diagnostics.Select(static d => d.Id)]);
    }

    [Theory]
    [InlineData("public struct A { [Replicated(Interpolate = true)] public Vector3 Way; [Replicated] public int Ammo { get; set; } public float Own; }")]
    [InlineData("[Replicated(Interpolate = true)] public struct A { public Vector3 Way; public int Ammo; private float _own; public readonly float Own => _own; }")]
    [InlineData("[Replicated] public struct A : ITag;")]
    [InlineData("public static class Rules { [Replicated] public struct A { public bool On; } }")]
    public void AComponentGetsACodec(string component)
    {
        var (generated, reported) = Run(component);
        Assert.Empty(reported);
        Assert.Contains("IReplicationCodec<global::Game.", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Own", generated, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("public struct A { [Replicated] public Entity Target; }")]
    [InlineData("[Replicated] public struct A { public Entity Target; public int Ammo; }")]
    [InlineData("[Replicated] public struct A { private int _own; public readonly int Get() => _own; }")]
    [InlineData("public struct A { [Replicated] public string Name; }")]
    [InlineData("[Replicated] public struct A<T> where T : unmanaged { public T Value; }")]
    [InlineData("public static class Rules { [Replicated] private struct A { public bool On; } }")]
    [InlineData("public class A : Resource { [Replicated] public int Ammo { get; set; } }")]
    public void WhatCannotBeSentIsReported(string component) => Assert.Contains("MFG007", Run(component).Reported);

    [Fact]
    public void MoreThan64FieldsAreReported() =>
        Assert.Equal(["MFG009"], Run($"[Replicated] public struct A {{ {string.Concat(Enumerable.Range(0, 65).Select(static i => $"public int F{i}; "))} }}").Reported);
}
