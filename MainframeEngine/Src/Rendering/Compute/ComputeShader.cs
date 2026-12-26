namespace MainframeEngine;

/// <summary>
/// A compute kernel built ahead by mf-shaders (docs/shaders/compute.md): <c>x.comp.slang</c> with its
/// <c>x.comp.slang.spv</c> and <see cref="ComputeShaderLayout"/>. One kernel can back many <see cref="ComputePass"/>es; its
/// pipeline is created when the first pass using it is added to the render server, not mid-frame. Dispose it after its
/// passes are removed (the GPU objects go through the deletion queue).
/// </summary>
public sealed class ComputeShader : IDisposable
{
    private ComputeKernel? _kernel;

    /// <summary>Loads the kernel at <paramref name="path"/> (a content path such as <c>Assets/Shaders/Crowd/sim.comp.slang</c>).</summary>
    /// <exception cref="FileNotFoundException">The kernel has no layout file: it was never built with mf-shaders.</exception>
    /// <exception cref="FormatException">The layout file does not read.</exception>
    public ComputeShader(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var fullPath = ContentPaths.Resolve(path);
        Name = Path.GetFileName(fullPath);
        var layoutPath = fullPath + FileExtensions.ShaderLayout;
        if (!ContentFiles.Exists(layoutPath))
            throw new FileNotFoundException(
                $"Compute kernel '{path}' has no layout file (x.comp.slang.mflayout.json): build it with mf-shaders (needs slangc).", layoutPath);
        Layout = ComputeShaderLayout.Read(ContentFiles.ReadAllText(layoutPath), Name);
        SpvPath = fullPath + ComputeShaderBuild.SpvSuffix;
        if (ContentFiles.Exists(fullPath) && !ComputeShaderBuild.IsUpToDate(fullPath, ContentFiles.ReadAllText(fullPath), Layout))
            Log.Warning($"[Compute] '{path}': the SPIR-V is missing or older than the kernel; rebuild it with mf-shaders (needs slangc).");
    }

    /// <summary>An engine kernel built by build/Shaders.targets, whose layout the engine states (no reflection file).</summary>
    internal ComputeShader(string spvPath, ComputeShaderLayout layout, string name)
    {
        SpvPath = spvPath;
        Layout = layout;
        Name = name;
    }

    /// <summary>The kernel's file name (diagnostics).</summary>
    public string Name { get; }

    /// <summary>The kernel's storage buffers, written textures, push size and thread-group size.</summary>
    public ComputeShaderLayout Layout { get; }

    internal string SpvPath { get; }

    /// <summary>The kernel also reads an image, at the binding after its buffers (engine kernels only).</summary>
    internal bool ReadsImage { get; init; }

    /// <summary>True once <see cref="Dispose"/> ran.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary>The kernel's set layout, pipeline layout and pipeline on <paramref name="ctx"/> (created on first use; load time).</summary>
    internal ComputeKernel Kernel(IVulkanContext ctx)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (_kernel is null)
        {
            _kernel = new ComputeKernel(ctx, this);
            _kernel.CreatePipeline();
        }

        return _kernel;
    }

    public void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;
        _kernel?.Dispose();
        _kernel = null;
    }
}
