using Silk.NET.Vulkan;
using StbImageSharp;

namespace MainframeEngine;

/// <summary>How a texture's 8-bit values are interpreted (see docs/rendering/color-pipeline.md).</summary>
public enum TextureColorSpace : byte
{
    /// <summary>Colour authored in sRGB (albedo, sky, sprites, UI art): <c>R8G8B8A8_SRGB</c>, decoded to linear on sampling.</summary>
    Srgb,

    /// <summary>Data (normals, masks, coverage, lookup tables): <c>R8G8B8A8_UNORM</c>, sampled as stored.</summary>
    Linear,
}

/// <summary>Sampler parameters for a <see cref="GpuTexture"/>.</summary>
public readonly record struct TextureSampling(Filter Filter, SamplerAddressMode AddressMode)
{
    /// <summary>Anisotropic filtering level (1 = off); clamped to <see cref="IVulkanContext.MaxSamplerAnisotropy"/>.</summary>
    public float MaxAnisotropy { get; init; } = 1f;

    public static TextureSampling LinearClamp => new(Filter.Linear, SamplerAddressMode.ClampToEdge);
    public static TextureSampling LinearRepeat => new(Filter.Linear, SamplerAddressMode.Repeat);
    public static TextureSampling NearestClamp => new(Filter.Nearest, SamplerAddressMode.ClampToEdge);
}

/// <summary>
/// A sampled RGBA8 texture (2D or cube): a <see cref="GpuImage"/>, its sampler, and the upload of its pixels
/// through the <see cref="UploadQueue"/> (optionally with a generated mip chain). Ready to bind as a combined
/// image sampler in <c>SHADER_READ_ONLY_OPTIMAL</c>.
/// </summary>
public sealed unsafe class GpuTexture : IDisposable
{
    private readonly IVulkanContext _ctx;
    private readonly bool _borrowed;
    private bool _disposed;

    private GpuTexture(IVulkanContext ctx, GpuImage image, Sampler sampler, TextureColorSpace colorSpace, ImageView view = default,
        bool borrowed = false)
    {
        _ctx = ctx;
        Image = image;
        Sampler = sampler;
        ColorSpace = colorSpace;
        _view = view;
        _borrowed = borrowed;
    }

    public GpuImage Image { get; }
    public Sampler Sampler { get; }
    public TextureColorSpace ColorSpace { get; }
    // A borrowed texture's own view; otherwise the image's default view, read each time (streamed images are replaced).
    private readonly ImageView _view;

    public ImageView View => _view.Handle != 0 ? _view : Image.View;
    public uint Width => Image.Width;
    public uint Height => Image.Height;

    /// <summary>Combined image sampler descriptor info.</summary>
    public DescriptorImageInfo Descriptor => new()
    {
        Sampler = Sampler,
        ImageView = View,
        ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
    };

    /// <summary>
    /// A texture over someone else's image (a sub-viewport's colour target, ADR 0216): <paramref name="view"/> of
    /// <paramref name="image"/> with <paramref name="sampler"/>, both owned by the caller; <see cref="Dispose"/> releases
    /// nothing. The image must be in <c>SHADER_READ_ONLY_OPTIMAL</c> whenever a draw samples it.
    /// </summary>
    internal static GpuTexture Borrow(IVulkanContext ctx, GpuImage image, ImageView view, Sampler sampler, TextureColorSpace colorSpace) =>
        new(ctx, image, sampler, colorSpace, view, borrowed: true);

    /// <summary>The 8-bit RGBA format for a colour space.</summary>
    public static Format FormatFor(TextureColorSpace colorSpace) =>
        colorSpace == TextureColorSpace.Srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm;

    /// <summary>A 2D texture from tightly packed RGBA8 pixels.</summary>
    public static GpuTexture Create2D(IVulkanContext ctx, uint width, uint height, ReadOnlySpan<byte> rgba,
        TextureColorSpace colorSpace, TextureSampling sampling, bool generateMips = false) =>
        Create(ctx, width, height, 1, rgba, colorSpace, sampling, generateMips, ImageViewType.Type2D, ImageCreateFlags.None);

    /// <summary>
    /// A 2D texture from a full mip chain built on the CPU (<see cref="MipChain.Build"/>: level 0 first, every level tightly
    /// packed RGBA8): uploaded as is, no GPU blits (coverage-preserving alpha mips, ADR 0172).
    /// </summary>
    public static GpuTexture Create2DFromMips(IVulkanContext ctx, uint width, uint height, ReadOnlySpan<byte> chain,
        TextureColorSpace colorSpace, TextureSampling sampling)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var mips = (uint)MipChain.LevelCount((int)width, (int)height);
        var image = GpuImage.Create(ctx, new GpuImageDesc(width, height, FormatFor(colorSpace), ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit)
        {
            MipLevels = mips,
        });
        Sampler sampler;
        try
        {
            ctx.Uploads.UploadImageMips(image, chain);
            ctx.Uploads.FlushIfRecording();
            sampler = CreateSampler(ctx, sampling, mips);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return new GpuTexture(ctx, image, sampler, colorSpace);
    }

    /// <summary>
    /// A 2D texture, or a 2D array (<c>2D_ARRAY</c> view) when <paramref name="arrayView"/> is set or the image has several
    /// layers, from levels stored as the GPU takes them (<see cref="CompressedImage"/>: a block format or RGBA8, every mip
    /// level given; docs/assets/texture-compression.md). The image takes <paramref name="levels"/>' format viewed in
    /// <paramref name="colorSpace"/> (<see cref="FormatInfo.InColorSpace"/>: BC7 and BC1/BC3 have sRGB and UNORM variants,
    /// BC4 and BC5 are UNORM only). Uploaded as stored: no blits. The caller checks the device samples the format
    /// (<see cref="IVulkanContext.SupportsSampledFormat"/>).
    /// </summary>
    public static GpuTexture CreateFromLevels(IVulkanContext ctx, CompressedImage levels, TextureColorSpace colorSpace,
        TextureSampling sampling, bool arrayView = false) => CreateFromLevels(ctx, levels, colorSpace, sampling, arrayView, 0);

    /// <summary>
    /// <see cref="CreateFromLevels(IVulkanContext, CompressedImage, TextureColorSpace, TextureSampling, bool)"/> with a
    /// sampler for <paramref name="samplerLevels"/> levels (a streamed texture's full chain, ADR 0302: its sampler never
    /// changes as its images do; 0: the image's levels).
    /// </summary>
    internal static GpuTexture CreateFromLevels(IVulkanContext ctx, CompressedImage levels, TextureColorSpace colorSpace,
        TextureSampling sampling, bool arrayView, int samplerLevels)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(levels);
        var format = FormatInfo.InColorSpace(levels.Format, colorSpace);
        var image = GpuImage.Create(ctx, new GpuImageDesc((uint)levels.Width, (uint)levels.Height, format,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | (samplerLevels > 0 ? ImageUsageFlags.TransferSrcBit : 0))
        {
            ArrayLayers = (uint)levels.Layers,
            MipLevels = (uint)levels.Levels,
            ViewType = arrayView || levels.Layers > 1 ? ImageViewType.Type2DArray : ImageViewType.Type2D,
        });
        Sampler sampler;
        try
        {
            ctx.Uploads.UploadImageLevels(image, levels);
            ctx.Uploads.FlushIfRecording();
            sampler = CreateSampler(ctx, sampling, (uint)Math.Max(levels.Levels, samplerLevels));
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return new GpuTexture(ctx, image, sampler, colorSpace);
    }

    /// <summary>
    /// A 2D array texture (<c>2D_ARRAY</c> view) from <paramref name="layers"/> tightly packed RGBA8 images, one after the
    /// other; mips are generated for every layer.
    /// </summary>
    public static GpuTexture Create2DArray(IVulkanContext ctx, uint width, uint height, uint layers, ReadOnlySpan<byte> rgba,
        TextureColorSpace colorSpace, TextureSampling sampling, bool generateMips = false) =>
        Create(ctx, width, height, layers, rgba, colorSpace, sampling, generateMips, ImageViewType.Type2DArray, ImageCreateFlags.None);

    /// <summary>A cube texture from six tightly packed RGBA8 faces in Vulkan order (+X, -X, +Y, -Y, +Z, -Z).</summary>
    public static GpuTexture CreateCube(IVulkanContext ctx, uint faceSize, ReadOnlySpan<byte> sixFacesRgba,
        TextureColorSpace colorSpace, TextureSampling sampling) =>
        Create(ctx, faceSize, faceSize, 6, sixFacesRgba, colorSpace, sampling, false, ImageViewType.TypeCube,
            ImageCreateFlags.CreateCubeCompatibleBit);

    /// <summary>
    /// A 3D texture (<c>3D</c> view, no mips) from tightly packed texels of <paramref name="format"/> (an uncompressed
    /// colour format: <c>R8G8B8A8_UNORM</c>, <c>R16G16B16A16_SFLOAT</c>, ...), row after row, slice after slice: colour
    /// lookup tables, light probes. Sampled as stored (<see cref="TextureColorSpace.Linear"/>).
    /// </summary>
    public static GpuTexture Create3D(IVulkanContext ctx, uint width, uint height, uint depth, Format format, ReadOnlySpan<byte> texels,
        TextureSampling sampling) => Create3D(ctx, width, height, depth, format, texels, sampling, written: false);

    /// <summary>As the public one; <paramref name="written"/>: kernels may write it, as a storage image.</summary>
    internal static GpuTexture Create3D(IVulkanContext ctx, uint width, uint height, uint depth, Format format, ReadOnlySpan<byte> texels,
        TextureSampling sampling, bool written)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | (written ? ImageUsageFlags.StorageBit : 0);
        var image = GpuImage.Create(ctx, new GpuImageDesc(width, height, format, usage)
        {
            Depth = depth,
            ViewType = ImageViewType.Type3D,
        });
        Sampler sampler;
        try
        {
            ctx.Uploads.UploadImage(image, texels);
            ctx.Uploads.FlushIfRecording();
            sampler = CreateSampler(ctx, sampling, 1);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return new GpuTexture(ctx, image, sampler, TextureColorSpace.Linear);
    }

    /// <summary>
    /// A 2D texture (no mips) from tightly packed texels of <paramref name="format"/> (an uncompressed colour format, e.g.
    /// <c>R16G16B16A16_SFLOAT</c> for an HDR panorama), sampled as stored (<see cref="TextureColorSpace.Linear"/>).
    /// </summary>
    public static GpuTexture Create2DTexels(IVulkanContext ctx, uint width, uint height, Format format, ReadOnlySpan<byte> texels,
        TextureSampling sampling)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var image = GpuImage.Create(ctx, new GpuImageDesc(width, height, format, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit));
        Sampler sampler;
        try
        {
            ctx.Uploads.UploadImage(image, texels);
            ctx.Uploads.FlushIfRecording();
            sampler = CreateSampler(ctx, sampling, 1);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return new GpuTexture(ctx, image, sampler, TextureColorSpace.Linear);
    }

    /// <summary>Decodes an image file (PNG, JPEG, TGA, BMP; path via <see cref="ContentPaths.Resolve(string)"/>) into a 2D texture.</summary>
    public static GpuTexture Load(IVulkanContext ctx, string path, TextureColorSpace colorSpace, TextureSampling sampling,
        bool generateMips = false)
    {
        var image = ImageResult.FromMemory(ContentFiles.ReadAllBytes(ContentPaths.Resolve(path)), ColorComponents.RedGreenBlueAlpha)
                    ?? throw new InvalidDataException($"Could not decode '{path}'.");
        return Create2D(ctx, (uint)image.Width, (uint)image.Height, image.Data, colorSpace, sampling, generateMips);
    }

    private static GpuTexture Create(IVulkanContext ctx, uint width, uint height, uint layers, ReadOnlySpan<byte> rgba,
        TextureColorSpace colorSpace, TextureSampling sampling, bool generateMips, ImageViewType viewType, ImageCreateFlags flags)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var format = FormatFor(colorSpace);
        var mips = generateMips && SupportsLinearBlit(ctx, format) ? GpuImageDesc.FullMipChain(width, height) : 1u;
        var usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit;
        if (mips > 1)
            usage |= ImageUsageFlags.TransferSrcBit;

        var image = GpuImage.Create(ctx, new GpuImageDesc(width, height, format, usage)
        {
            ArrayLayers = layers,
            MipLevels = mips,
            Flags = flags,
            ViewType = viewType,
        });

        Sampler sampler;
        try
        {
            ctx.Uploads.UploadImage(image, rgba);
            ctx.Uploads.FlushIfRecording();
            sampler = CreateSampler(ctx, sampling, mips);
        }
        catch
        {
            image.Dispose();
            throw;
        }

        return new GpuTexture(ctx, image, sampler, colorSpace);
    }

    private static bool SupportsLinearBlit(IVulkanContext ctx, Format format)
    {
        ctx.Vk.GetPhysicalDeviceFormatProperties(ctx.PhysicalDevice, format, out var props);
        const FormatFeatureFlags needed = FormatFeatureFlags.BlitSrcBit | FormatFeatureFlags.BlitDstBit |
                                          FormatFeatureFlags.SampledImageFilterLinearBit;
        return (props.OptimalTilingFeatures & needed) == needed;
    }

    internal static Sampler CreateSampler(IVulkanContext ctx, TextureSampling sampling, uint mipLevels)
    {
        // Anisotropy needs the samplerAnisotropy feature (enabled by the renderer when the device has it).
        var anisotropy = Math.Min(sampling.MaxAnisotropy, ctx.MaxSamplerAnisotropy);
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = sampling.Filter,
            MinFilter = sampling.Filter,
            MipmapMode = sampling.Filter == Filter.Linear ? SamplerMipmapMode.Linear : SamplerMipmapMode.Nearest,
            AddressModeU = sampling.AddressMode,
            AddressModeV = sampling.AddressMode,
            AddressModeW = sampling.AddressMode,
            MinLod = 0,
            MaxLod = mipLevels,
            AnisotropyEnable = anisotropy > 1f && sampling.Filter == Filter.Linear,
            MaxAnisotropy = Math.Max(1f, anisotropy),
        };
        ctx.Vk.CreateSampler(ctx.Device, in info, null, out var sampler).Check("vkCreateSampler (texture)");
        return sampler;
    }

    /// <summary>
    /// Replaces the pixels of a one-level 2D texture in place (tightly packed, the image's size and format): the image, its
    /// view, its sampler and every descriptor set holding them stay valid. The copy is recorded at the start of the next
    /// frame, after earlier frames' reads of the image (<see cref="UploadQueue"/>'s barrier), so a frame in flight never
    /// sees half an update; nothing is created, so a per-frame update allocates nothing.
    /// </summary>
    public void Update2D(ReadOnlySpan<byte> pixels)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_borrowed)
            throw new InvalidOperationException("A borrowed texture's image belongs to someone else.");
        if (Image.MipLevels != 1 || Image.ArrayLayers != 1 || Image.Depth != 1)
            throw new InvalidOperationException("Only one-level 2D textures update in place.");
        _ctx.Uploads.UploadImage(Image, pixels);
        _ctx.Uploads.FlushIfRecording();
    }

    /// <summary>Destroys the texture once no frame in flight can use it.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_borrowed)
            return;
        _ctx.Deletions.Enqueue(GpuDeletion.Of(Sampler));
        Image.Dispose();
    }
}
