using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>The texel format of a <see cref="ComputeTexture"/>; the kernel declares the same one (<c>[[vk::image_format("rgba16f")]]</c>).</summary>
public enum ComputeTextureFormat : byte
{
    /// <summary>Four half floats, <c>rgba16f</c>: written by kernels and filtered by shaders on every Vulkan device.</summary>
    Rgba16Float,
}

/// <summary>
/// A texture compute passes write and materials sample (docs/shaders/compute.md#textures): bind it to a kernel's
/// <c>RWTexture2D&lt;float4&gt;</c> with <see cref="ReadWrite"/> and give <see cref="Texture"/> to a
/// <see cref="ShaderMaterial"/> parameter. Its image is created, cleared to zero, when a pass using it is added to the render
/// server. A pass in <see cref="ComputeStage.BeforeShadows"/> writes what every draw of the same frame samples; the engine
/// places the barriers and layout changes. It has one mip level and holds linear data.
/// </summary>
public sealed class ComputeTexture : IDisposable
{
    public ComputeTexture(int width, int height, ComputeTextureFormat format = ComputeTextureFormat.Rgba16Float)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!Enum.IsDefined(format))
            throw new ArgumentOutOfRangeException(nameof(format));
        Width = width;
        Height = height;
        Format = format;
        Texture = Texture2D.FromGpuSource(() => Image, width, height, "compute texture");
    }

    public int Width { get; }

    public int Height { get; }

    public ComputeTextureFormat Format { get; }

    /// <summary>
    /// The texture 3D materials sample: clamped and linearly filtered unless its <see cref="Texture2D.ImportSettings"/> or the
    /// shader's attributes say otherwise. Until a pass using this is added, and once it is disposed, it samples as an unset
    /// parameter does. It has no CPU pixels.
    /// </summary>
    public Texture2D Texture { get; }

    public bool IsDisposed { get; private set; }

    internal GpuImage? Image { get; private set; }

    // Barrier bookkeeping (ComputeScheduler): the stamp of the stage that last wrote this, and whether its image is in the
    // layout kernels write (GENERAL) or the one shaders sample.
    internal ulong WrittenStamp;
    internal bool Writable;

    /// <summary>This texture bound for writing (a kernel may read what it holds too).</summary>
    public ComputeBinding ReadWrite() => new(null, ComputeAccess.ReadWrite) { Texture = this };

    /// <summary>Creates the image once; true when it is new and has to be cleared before anything samples it.</summary>
    internal bool Realize(IVulkanContext ctx)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Image is not null)
            return false;
        Image = GpuImage.Create(ctx, new GpuImageDesc((uint)Width, (uint)Height, VulkanFormat(Format),
            ImageUsageFlags.StorageBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit));
        return true;
    }

    internal static Format VulkanFormat(ComputeTextureFormat format) => format switch
    {
        ComputeTextureFormat.Rgba16Float => Silk.NET.Vulkan.Format.R16G16B16A16Sfloat,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>Frees the image once frames in flight are done with it.</summary>
    public void Dispose()
    {
        if (IsDisposed)
            return;
        RenderLane.Join();
        IsDisposed = true;
        Image?.Dispose();
        Image = null;
    }
}
