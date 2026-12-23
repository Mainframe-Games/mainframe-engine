using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// What the <see cref="SpineRenderer"/>s of one Spine export have in common on the GPU: the atlas pages and the pipeline that draws with them. A <see cref="SpineNode"/> has
/// one of its own, the <see cref="Ecs.SpineFigure"/>s of a folder share one. Without Vulkan it is empty.
/// </summary>
internal sealed class SpineAtlasTextures : IDisposable
{
    private readonly IVulkanContext? _context;
    private readonly bool _premultiplied;
    private GpuTexture[] _textures = [];
    private DescriptorSetLayout _texLayout;
    private DescriptorPool _descPool;
    private bool _disposed;

    /// <param name="renderer">The renderer.</param>
    /// <param name="pages">The decoded pages, which this takes: afterwards the loader has their sizes only.</param>
    /// <param name="premultiplied">Whether their colours are multiplied by the alpha.</param>
    /// <param name="shadows">The shadow maps; null for no shadows.</param>
    public SpineAtlasTextures(IRenderer renderer, SpineTextureLoader pages, bool premultiplied, ShadowSystem? shadows)
    {
        ArgumentNullException.ThrowIfNull(pages);
        _premultiplied = premultiplied;
        Shadows = shadows;
        if (renderer is IVulkanContext context)
        {
            _context = context;
            Create(context, shadows, pages.VkImageData);
            shadows?.EnsureSpineCasters();
        }

        // The pixels live on the GPU now (or are not needed); keep only the dimensions.
        pages.ReleasePixelData();
    }

    public ShadowSystem? Shadows { get; }

    /// <summary>The set of each page, for every frame slot.</summary>
    public DescriptorSet[] Sets { get; private set; } = [];

    public PipelineLayout PipelineLayout { get; private set; }

    public Pipeline Pipeline { get; private set; }

    public IShadowDescriptors? ShadowDescriptors { get; private set; }

    /// <summary>
    /// The atlas page set: one combined image sampler at binding 0, fragment stage. The colour pass binds it at set 2 and
    /// the shadow casters (<see cref="ShadowSystem.EnsureSpineCasters"/>) at set 1; both layouts come from here, so they
    /// are identically defined and a page's set works with either.
    /// </summary>
    internal static DescriptorSetLayout CreateTextureSetLayout(IVulkanContext ctx) => PipelineBuilder.CreateSetLayout(ctx,
        [new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }],
        "Spine texture");

    private unsafe void Create(IVulkanContext ctx, ShadowSystem? shadowSystem, List<(byte[] Pixels, int Width, int Height)> imageData)
    {
        var texCount = imageData.Count;
        ShadowDescriptors = ShadowFallback.Resolve(shadowSystem, ctx);

        // --- Textures (uploaded by the upload queue at the start of the next frame) ---
        // Straight-alpha atlases are sRGB images (decoded by the sampler). Premultiplied atlases were multiplied in
        // sRGB space, so they are stored UNORM and the shader un-premultiplies, decodes and re-premultiplies.
        var colorSpace = _premultiplied ? TextureColorSpace.Linear : TextureColorSpace.Srgb;
        _textures = new GpuTexture[texCount];
        for (int t = 0; t < texCount; t++)
        {
            var (pixels, width, height) = imageData[t];
            _textures[t] = GpuTexture.Create2D(ctx, (uint)width, (uint)height, pixels, colorSpace, TextureSampling.LinearClamp);
        }

        // --- Set 2: one combined image sampler per atlas page (set 1 of the shadow casters) ---
        _texLayout = CreateTextureSetLayout(ctx);
        _descPool = PipelineBuilder.CreatePool(ctx, (uint)Math.Max(1, texCount),
            [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = (uint)texCount }], "Spine textures");
        Sets = new DescriptorSet[texCount];
        for (int t = 0; t < texCount; t++)
        {
            Sets[t] = PipelineBuilder.AllocateSet(ctx, _descPool, _texLayout, "Spine texture");
            PipelineBuilder.WriteImage(ctx, Sets[t], 0, _textures[t].Descriptor);
        }

        // Set 0 = frame, set 1 = shadows (real or fallback), set 2 = texture: the same indices whether or not a
        // ShadowSystem exists, matching SpineLit.vk.frag.
        PipelineLayout = ctx.Frame.CreatePipelineLayout(ShadowDescriptors, [_texLayout], "Spine");

        // Vertex layout: Position(vec3,0) + UV(vec2,12) + Color(vec4,20) + ShadowAlphaThreshold(float,36) = stride 40
        ReadOnlySpan<VertexInputBindingDescription> bindings =
            [new VertexInputBindingDescription { Binding = 0, Stride = SpineRenderer.VertexStride, InputRate = VertexInputRate.Vertex }];
        ReadOnlySpan<VertexInputAttributeDescription> attributes =
        [
            new() { Location = 0, Binding = 0, Format = Silk.NET.Vulkan.Format.R32G32B32Sfloat, Offset = 0 },
            new() { Location = 1, Binding = 0, Format = Silk.NET.Vulkan.Format.R32G32Sfloat, Offset = 12 },
            new() { Location = 2, Binding = 0, Format = Silk.NET.Vulkan.Format.R32G32B32A32Sfloat, Offset = 20 },
        ];

        // The fragment shader outputs premultiplied colour for both atlas kinds (constant 0 = atlas is PMA).
        var premultiplied = _premultiplied ? 1u : 0u;
        var entry = new SpecializationMapEntry { ConstantID = 0, Offset = 0, Size = sizeof(uint) };
        var specialization = new SpecializationInfo { MapEntryCount = 1, PMapEntries = &entry, DataSize = sizeof(uint), PData = &premultiplied };

        var state = new PipelineState { DepthTest = true, DepthWrite = true, Blend = BlendMode.Premultiplied };
        Pipeline = PipelineBuilder.Create(ctx, state, PipelineLayout, ctx.RenderPass,
            "Shaders/Spine/SpineLit.vk.vert.spv", "Shaders/Spine/SpineLit.vk.frag.spv", bindings, attributes, "Spine",
            &specialization);
    }

    /// <summary>Releases every GPU object through the deletion queue (safe while frames are in flight).</summary>
    public void Dispose()
    {
        if (_context is null || _disposed)
            return;
        _disposed = true;
        foreach (var texture in _textures)
            texture.Dispose();
        var deletions = _context.Deletions;
        deletions.Enqueue(GpuDeletion.Of(Pipeline));
        deletions.Enqueue(GpuDeletion.Of(PipelineLayout));
        deletions.Enqueue(GpuDeletion.Of(_descPool));
        deletions.Enqueue(GpuDeletion.Of(_texLayout));
    }
}
