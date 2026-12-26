namespace MainframeEngine.Tests.Rendering;

/// <summary>
/// Compute kernels built ahead by mf-shaders (docs/shaders/compute.md): the layout from slangc's reflection (storage
/// buffers, read-only flags, push size, thread-group size), what a kernel may not bind, and (with slangc; skipped
/// without it) the build, its lock and the stale check when an imported module changes.
/// </summary>
public sealed class ComputeShaderBuildTests
{
    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Rendering", "Fixtures", name));

    [Fact]
    public void ComputeShaderLayoutReadsReflection()
    {
        var layout = ComputeShaderLayout.FromReflection(Fixture("double_kernel.reflection.json"), "double_kernel.comp.slang");

        Assert.Equal([new ComputeBufferSlot("input", 0, ReadOnly: true), new ComputeBufferSlot("output", 1, ReadOnly: false)], layout.Buffers);
        Assert.Equal(8, layout.PushSize);
        Assert.Equal((64, 1, 1), (layout.GroupSizeX, layout.GroupSizeY, layout.GroupSizeZ));

        var again = ComputeShaderLayout.Read(layout.Write(), "double_kernel.comp.slang");
        Assert.True(layout.SameAs(again));
        Assert.Equal(layout.Write(), again.Write());
    }

    private static string WithTexture(string json, string shape, string format)
    {
        var texture = json.Replace("\"baseShape\": \"structuredBuffer\",\n        \"access\"", $"\"baseShape\": \"{shape}\",\n        \"access\"", StringComparison.Ordinal)
            .Replace("\"name\": \"output\",", $"\"name\": \"output\",{format}", StringComparison.Ordinal);
        Assert.NotEqual(json, texture);
        return texture;
    }

    [Fact]
    public void AWrittenTextureIsInTheLayout()
    {
        var json = WithTexture(Fixture("double_kernel.reflection.json"), "texture2D", "\"format\": \"rgba16f\",");
        var layout = ComputeShaderLayout.FromReflection(json, "k");
        Assert.Equal(["input"], layout.Buffers.Select(b => b.Name));
        Assert.Equal([new ComputeTextureSlot("output", 1, ComputeTextureFormat.Rgba16Float)], layout.Textures);

        var written = layout.Write();
        Assert.Contains("\"format\": 2", written, StringComparison.Ordinal);
        Assert.True(layout.SameAs(ComputeShaderLayout.Read(written, "k")));
        Assert.False(layout.SameAs(layout with { Textures = [] }));
        Assert.Contains("\"format\": 1", (layout with { Textures = [] }).Write(), StringComparison.Ordinal); // files of kernels without textures stay as they are
    }

    [Theory]
    [InlineData("texture2D", "", "declares no format")]
    [InlineData("texture2D", "\"format\": \"rgba8\",", "the format rgba8")]
    [InlineData("texture3D", "\"format\": \"rgba16f\",", "'output' is not a storage buffer or a RWTexture2D")]
    public void ATextureTheEngineCannotBindIsRejected(string shape, string format, string expected)
    {
        var json = WithTexture(Fixture("double_kernel.reflection.json"), shape, format);
        Assert.Contains(expected, Assert.Throws<FormatException>(() => ComputeShaderLayout.FromReflection(json, "k")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AKernelBindingAnotherSetIsRejected()
    {
        var json = Fixture("double_kernel.reflection.json");

        var set1 = json.Replace("\"kind\": \"descriptorTableSlot\",\n        \"index\": 1", "\"kind\": \"descriptorTableSlot\",\n        \"index\": 1,\n        \"space\": 1", StringComparison.Ordinal);
        Assert.NotEqual(json, set1);
        Assert.Contains("set 1", Assert.Throws<FormatException>(() => ComputeShaderLayout.FromReflection(set1, "k")).Message);
    }

    [Fact]
    public void ComputeShaderLockDetectsStale()
    {
        var slangc = SlangcOrSkip();
        var dir = Directory.CreateTempSubdirectory("mf-computebuild-");
        try
        {
            const string Helper = "uint twice(uint v) { return v * 2; }\n";
            File.WriteAllText(Path.Combine(dir.FullName, "helper.slang"), Helper);
            var kernel = Path.Combine(dir.FullName, "double.comp.slang");
            File.WriteAllText(kernel, "import helper;\n" + Fixture("double_kernel.comp.slang").Replace("input[id.x] * 2", "twice(input[id.x])", StringComparison.Ordinal));

            Assert.True(ComputeShaderBuild.Build(kernel, IncludeDirectory, slangc));
            Assert.True(File.Exists(kernel + ComputeShaderBuild.SpvSuffix));
            Assert.True(ComputeShaderBuild.IsUpToDate(kernel, IncludeDirectory));
            Assert.False(ComputeShaderBuild.Build(kernel, IncludeDirectory, slangc)); // up to date
            Assert.Contains(File.ReadAllLines(kernel + SurfaceShaderBuild.LockExtension), l => l.StartsWith("helper.slang ", StringComparison.Ordinal));
            var layout = ComputeShaderLayout.Read(File.ReadAllText(kernel + FileExtensions.ShaderLayout), "double.comp.slang");
            Assert.Equal(["input", "output"], layout.Buffers.Select(b => b.Name));

            // The imported module changes: the check sees it and a build brings it current.
            File.WriteAllText(Path.Combine(dir.FullName, "helper.slang"), Helper.Replace("* 2", "+ v", StringComparison.Ordinal));
            Assert.False(ComputeShaderBuild.IsUpToDate(kernel, IncludeDirectory));
            Assert.True(ComputeShaderBuild.Build(kernel, IncludeDirectory, slangc));
            Assert.True(ComputeShaderBuild.IsUpToDate(kernel, IncludeDirectory));

            // The kernel itself changes.
            File.AppendAllText(kernel, "\n// edited\n");
            Assert.False(ComputeShaderBuild.IsUpToDate(kernel, IncludeDirectory));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void AKernelTheEngineCannotBindFailsToBuildAndWritesNothing()
    {
        var slangc = SlangcOrSkip();
        var dir = Directory.CreateTempSubdirectory("mf-computebuild-");
        try
        {
            var kernel = Path.Combine(dir.FullName, "tex.comp.slang");
            File.WriteAllText(kernel, """
                RWTexture2D<float> target;
                [shader("compute")]
                [numthreads(8, 8, 1)]
                void main(uint3 id : SV_DispatchThreadID) { target[id.xy] = 1.0; }
                """);

            Assert.Throws<FormatException>(() => ComputeShaderBuild.Build(kernel, IncludeDirectory, slangc));
            Assert.Equal(["tex.comp.slang"], dir.GetFiles().Select(f => f.Name));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    private static string IncludeDirectory => Path.Combine(FindRepoRoot(), "MainframeEngine", "Assets", "Shaders", "include");

    private static string SlangcOrSkip() =>
        SurfaceShaderBuild.FindSlangc() ?? throw Xunit.Sdk.SkipException.ForSkip("slangc is not on PATH or in $VULKAN_SDK/bin");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MainframeEngine.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
