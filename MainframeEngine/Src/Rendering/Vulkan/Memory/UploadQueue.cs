using Silk.NET.Vulkan;
using VkBufferHandle = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>
/// Batched CPU→GPU uploads. Data is copied into a persistently mapped staging ring when enqueued; the copies,
/// layout transitions and mip generation are recorded at the start of the next frame's command buffer
/// (before the shadow pass) with one barrier batch to the consumer stages. Nothing waits on the queue: the
/// staging space is reclaimed when that frame's fence signals.
/// </summary>
/// <remarks>
/// <para>Resources created at load time or in <c>OnUpdate</c> are ready for the same frame's
/// draws. Creating one while a frame is being recorded (inside the shadow or main pass callbacks) cannot
/// join that command buffer; the GPU wrappers then call <see cref="FlushIfRecording"/>, which submits the
/// pending work in a one-shot command buffer and waits on its fence (never <c>vkQueueWaitIdle</c>).</para>
/// <para>Uploads larger than half the ring use a temporary staging buffer, released through the
/// <see cref="DeletionQueue"/>. Render thread only.</para>
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
    Justification = "It is a queue of pending GPU uploads; the name is the established graphics term.")]
public sealed unsafe class UploadQueue : IDisposable
{
    /// <summary>Default staging ring size.</summary>
    public const ulong DefaultRingSize = 32ul << 20;

    private enum OpKind : byte { CopyBuffer, CopyImage, Transition, ClearDepth, CopyDevice, StreamBegin, StreamRows, StreamFinish }

    private struct Op
    {
        public OpKind Kind;
        public VkBufferHandle Src;
        public ulong SrcOffset;
        public ulong Size;
        public VkBufferHandle DstBuffer;
        public ulong DstOffset;
        public Image Image;
        public Format Format;
        public ImageAspectFlags Aspect;
        public uint Width, Height, Layers, Mips, Depth;
        public ImageLayout OldLayout, NewLayout;
        public PipelineStageFlags DstStage;
        public AccessFlags DstAccess;

        /// <summary>A CopyImage whose staging data holds every mip level (each level's layers in turn), copied as is (no blits).</summary>
        public bool ProvidedMips;

        /// <summary>A CopyImage into a region of an image already in <see cref="OldLayout"/> (its other texels kept).</summary>
        public bool Region;

        public int OffsetX, OffsetY, OffsetZ;

        /// <summary>StreamBegin: the image whose levels are copied, its first copied level and the new image's.</summary>
        public Image SrcImage;
        public uint SrcBase, DstBase, DstMips;

        /// <summary>StreamRows: the level and layer written.</summary>
        public uint Level, Layer;
    }

    private readonly Vk _vk;
    private readonly Device _device;
    private readonly IVulkanContext _ctx;
    private readonly GpuAllocator _allocator;
    private readonly DeletionQueue _deletions;
    private readonly StagingRing _ring;
    private readonly VkBufferHandle _ringBuffer;
    private readonly GpuAllocation _ringMemory;
    private readonly List<Op> _ops = new(32);
    private readonly List<ImageMemoryBarrier> _barriers = new(32);
    private readonly List<(VkBufferHandle Buffer, GpuAllocation Memory)> _tempStaging = [];
    private Fence _oneShotFence;
    private bool _disposed;

    internal UploadQueue(IVulkanContext ctx, GpuAllocator allocator, DeletionQueue deletions, ulong ringSize = DefaultRingSize)
    {
        _ctx = ctx;
        _vk = ctx.Vk;
        _device = ctx.Device;
        _allocator = allocator;
        _deletions = deletions;
        _ring = new StagingRing(ringSize);
        (_ringBuffer, _ringMemory) = CreateStaging(ringSize);
    }

    /// <summary>Operations waiting to be recorded.</summary>
    public int PendingCount => _ops.Count;

    /// <summary>Staging ring capacity and the bytes held by uploads whose frames have not finished.</summary>
    public ulong RingCapacity => _ring.Capacity;
    public ulong RingUsedBytes => _ring.UsedBytes;

    /// <summary>Bytes uploaded since startup (diagnostics).</summary>
    public ulong TotalUploadedBytes { get; private set; }

    // ── Enqueue ─────────────────────────────────────────────────────────────────

    /// <summary>Copies <paramref name="data"/> into <paramref name="dst"/> at <paramref name="dstOffset"/> (needs TRANSFER_DST usage).</summary>
    public void UploadBuffer(VkBufferHandle dst, ulong dstOffset, ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (data.IsEmpty) return;
        var (src, srcOffset) = Stage(data, 16);
        _ops.Add(new Op { Kind = OpKind.CopyBuffer, Src = src, SrcOffset = srcOffset, Size = (ulong)data.Length, DstBuffer = dst, DstOffset = dstOffset });
    }

    /// <summary>
    /// Copies <paramref name="size"/> bytes between two device buffers (TRANSFER_SRC and TRANSFER_DST usage), in call order
    /// with the other buffer operations: earlier compute and transfer writes (last frame's passes, earlier uploads) are
    /// visible to it, and its writes to every later reader and writer. <c>GpuStorageBuffer.Resize</c> and <c>CopyTo</c>.
    /// </summary>
    public void CopyBuffer(VkBufferHandle src, ulong srcOffset, VkBufferHandle dst, ulong dstOffset, ulong size)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (size == 0) return;
        _ops.Add(new Op { Kind = OpKind.CopyDevice, Src = src, SrcOffset = srcOffset, Size = size, DstBuffer = dst, DstOffset = dstOffset });
    }

    /// <summary>
    /// Uploads tightly packed pixels for mip 0 of every layer of <paramref name="image"/> (layer after layer),
    /// generates the other mips by blitting when <see cref="GpuImage.MipLevels"/> &gt; 1, and leaves the
    /// image in <c>SHADER_READ_ONLY_OPTIMAL</c> for fragment and vertex shaders.
    /// </summary>
    public void UploadImage(GpuImage image, ReadOnlySpan<byte> pixels)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var expected = (ulong)image.Width * image.Height * image.Depth * image.ArrayLayers * FormatInfo.BytesPerPixel(image.Format);
        if ((ulong)pixels.Length != expected)
            throw new ArgumentException($"Expected {expected} bytes of pixels for {image.Width}x{image.Height}x{image.Depth * image.ArrayLayers} {image.Format}, got {pixels.Length}.", nameof(pixels));
        if (image.Depth > 1 && image.MipLevels > 1)
            throw new NotSupportedException("Mip chains of 3D images are not generated.");

        var (src, srcOffset) = Stage(pixels, 16);
        _ops.Add(new Op
        {
            Kind = OpKind.CopyImage,
            Src = src,
            SrcOffset = srcOffset,
            Size = (ulong)pixels.Length,
            Image = image.Handle,
            Aspect = ImageAspectFlags.ColorBit,
            Width = image.Width,
            Height = image.Height,
            Depth = image.Depth,
            Layers = image.ArrayLayers,
            Mips = image.MipLevels,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            DstStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.VertexShaderBit,
            DstAccess = AccessFlags.ShaderReadBit,
        });
    }

    /// <summary>
    /// Copies tightly packed <paramref name="texels"/> into the region at (<paramref name="x"/>, <paramref name="y"/>,
    /// <paramref name="z"/>) of <paramref name="width"/> × <paramref name="height"/> × <paramref name="depth"/> texels of
    /// mip 0, layer 0 of a one-mip <paramref name="image"/> that shaders read (<c>SHADER_READ_ONLY_OPTIMAL</c>, kept: the
    /// rest of the image stays as it was). The probe relight's slices (#261). At most one region per image per frame.
    /// </summary>
    public void UploadImageRegion(GpuImage image, int x, int y, int z, uint width, uint height, uint depth, ReadOnlySpan<byte> texels)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var expected = (ulong)width * height * depth * FormatInfo.BytesPerPixel(image.Format);
        if ((ulong)texels.Length != expected)
            throw new ArgumentException($"Expected {expected} bytes for a {width}x{height}x{depth} region of {image.Format}, got {texels.Length}.", nameof(texels));
        if (image.MipLevels != 1 || image.ArrayLayers != 1)
            throw new NotSupportedException("Region uploads go to one-mip, one-layer images.");
        if (x < 0 || y < 0 || z < 0 || x + width > image.Width || y + height > image.Height || z + depth > Math.Max(image.Depth, 1u))
            throw new ArgumentOutOfRangeException(nameof(texels), $"The region ({x}, {y}, {z}) + {width}x{height}x{depth} is outside the image.");
        if (texels.IsEmpty)
            return;

        var (src, srcOffset) = Stage(texels, 16);
        _ops.Add(new Op
        {
            Kind = OpKind.CopyImage,
            Src = src,
            SrcOffset = srcOffset,
            Size = (ulong)texels.Length,
            Image = image.Handle,
            Aspect = ImageAspectFlags.ColorBit,
            Width = width,
            Height = height,
            Depth = depth,
            Layers = 1,
            Mips = 1,
            Region = true,
            OffsetX = x,
            OffsetY = y,
            OffsetZ = z,
            OldLayout = ImageLayout.ShaderReadOnlyOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            DstStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.VertexShaderBit,
            DstAccess = AccessFlags.ShaderReadBit,
        });
    }

    /// <summary>
    /// Uploads a full mip chain built on the CPU (<see cref="MipChain.Build"/>: RGBA8 level 0 first, every level tightly
    /// packed) into a one-layer, 8-bit RGBA <paramref name="image"/> with <see cref="MipChain.LevelCount"/> levels, and
    /// leaves it in <c>SHADER_READ_ONLY_OPTIMAL</c>; no blits (ADR 0172's coverage-preserving alpha mips).
    /// </summary>
    public void UploadImageMips(GpuImage image, ReadOnlySpan<byte> chain)
    {
        ArgumentNullException.ThrowIfNull(image);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (image.ArrayLayers != 1 || image.Depth > 1 || FormatInfo.BytesPerPixel(image.Format) != 4)
            throw new NotSupportedException("Provided mip chains need a one-layer 2D RGBA8 image.");
        if (image.MipLevels != MipChain.LevelCount((int)image.Width, (int)image.Height))
            throw new ArgumentException("The image needs a full mip chain.", nameof(image));
        var expected = MipChain.ChainBytes((int)image.Width, (int)image.Height);
        if (chain.Length != expected)
            throw new ArgumentException($"Expected {expected} bytes of mip chain for {image.Width}x{image.Height}, got {chain.Length}.", nameof(chain));

        var (src, srcOffset) = Stage(chain, 16);
        _ops.Add(new Op
        {
            Kind = OpKind.CopyImage,
            Src = src,
            SrcOffset = srcOffset,
            Size = (ulong)chain.Length,
            Image = image.Handle,
            Format = image.Format,
            Aspect = ImageAspectFlags.ColorBit,
            Width = image.Width,
            Height = image.Height,
            Depth = 1,
            Layers = 1,
            Mips = image.MipLevels,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            DstStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.VertexShaderBit,
            DstAccess = AccessFlags.ShaderReadBit,
            ProvidedMips = true,
        });
    }

    /// <summary>
    /// Uploads every level and layer of <paramref name="levels"/> (<see cref="CompressedImage"/>: level 0 first, each level's
    /// layers one after the other, block formats as whole 4×4 blocks) into <paramref name="image"/>, copied as stored, and
    /// leaves it in <c>SHADER_READ_ONLY_OPTIMAL</c>; no blits. The image must match its format's block size, size, layers
    /// and levels.
    /// </summary>
    public void UploadImageLevels(GpuImage image, CompressedImage levels)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(levels);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (image.Width != levels.Width || image.Height != levels.Height || image.ArrayLayers != levels.Layers ||
            image.MipLevels != levels.Levels || image.Depth > 1 ||
            FormatInfo.LevelBytes(image.Format, 4, 4) != FormatInfo.LevelBytes(levels.Format, 4, 4))
            throw new ArgumentException($"A {levels.Layers}×{levels.Width}×{levels.Height} {levels.Format} image with {levels.Levels} levels does not fit " +
                                        $"{image.ArrayLayers}×{image.Width}×{image.Height} {image.Format} with {image.MipLevels}.", nameof(levels));

        var (src, srcOffset) = Stage(levels.Data, 16);
        _ops.Add(new Op
        {
            Kind = OpKind.CopyImage,
            Src = src,
            SrcOffset = srcOffset,
            Size = (ulong)levels.ByteCount,
            Image = image.Handle,
            Format = image.Format,
            Aspect = ImageAspectFlags.ColorBit,
            Width = image.Width,
            Height = image.Height,
            Depth = 1,
            Layers = image.ArrayLayers,
            Mips = image.MipLevels,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            DstStage = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.VertexShaderBit,
            DstAccess = AccessFlags.ShaderReadBit,
            ProvidedMips = true,
        });
    }

    // ── Texture streaming (ADR 0302) ─────────────────────────────────────────────

    /// <summary>
    /// Starts a streamed texture's next image <paramref name="dst"/> (fresh from <see cref="GpuImage.CreateParts"/>, every
    /// layer, <paramref name="dstMips"/> levels): copies <paramref name="count"/> levels of every layer of
    /// <paramref name="src"/> (sampled, <c>SHADER_READ_ONLY_OPTIMAL</c>; it stays so) from level <paramref name="srcBase"/>
    /// into <paramref name="dst"/> from level <paramref name="dstBase"/>, and leaves <paramref name="dst"/> in
    /// <c>TRANSFER_DST_OPTIMAL</c> for <see cref="UploadStreamedRows"/> until <see cref="FinishStreamedImage"/>.
    /// <paramref name="width"/> × <paramref name="height"/> is <paramref name="src"/>'s level 0.
    /// Enqueues nothing managed: 0 B.
    /// </summary>
    internal void BeginStreamedImage(Image src, Image dst, Format format, uint width, uint height, uint layers, uint srcBase, uint dstBase,
        uint count, uint dstMips)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ops.Add(new Op
        {
            Kind = OpKind.StreamBegin,
            SrcImage = src,
            Image = dst,
            Format = format,
            Aspect = ImageAspectFlags.ColorBit,
            Width = width,
            Height = height,
            Layers = layers,
            Mips = count,
            SrcBase = srcBase,
            DstBase = dstBase,
            DstMips = dstMips,
        });
    }

    /// <summary>
    /// Copies <paramref name="rows"/> texel rows from <paramref name="y"/> of <paramref name="level"/>, layer
    /// <paramref name="layer"/> of a streamed image started with <see cref="BeginStreamedImage"/>, tightly packed (whole
    /// blocks) at <paramref name="offset"/> of the caller's <paramref name="src"/> buffer, which must stay untouched until
    /// the frame that records it has finished. <paramref name="width"/> is the level's width.
    /// </summary>
    internal void UploadStreamedRows(VkBufferHandle src, ulong offset, Image dst, uint level, uint layer, uint width, uint y, uint rows)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ops.Add(new Op
        {
            Kind = OpKind.StreamRows,
            Src = src,
            SrcOffset = offset,
            Image = dst,
            Aspect = ImageAspectFlags.ColorBit,
            Width = width,
            Height = rows,
            OffsetY = (int)y,
            Level = level,
            Layer = layer,
        });
    }

    /// <summary>Leaves a streamed image's <paramref name="mips"/> levels of <paramref name="layers"/> layers ready to sample.</summary>
    internal void FinishStreamedImage(Image dst, uint mips, uint layers)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ops.Add(new Op
        {
            Kind = OpKind.StreamFinish,
            Image = dst,
            Aspect = ImageAspectFlags.ColorBit,
            Layers = layers,
            DstMips = mips,
        });
    }

    /// <summary>Transitions every layer and mip of an image without uploading (initial layouts for render targets, shadow maps).</summary>
    public void TransitionImage(Image image, ImageAspectFlags aspect, uint layers, uint mips, ImageLayout oldLayout,
        ImageLayout newLayout, PipelineStageFlags dstStage, AccessFlags dstAccess)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ops.Add(new Op
        {
            Kind = OpKind.Transition,
            Image = image,
            Aspect = aspect,
            Layers = layers,
            Mips = mips,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            DstStage = dstStage,
            DstAccess = dstAccess,
        });
    }

    /// <summary>Clears a depth image to <c>1.0</c> and leaves it in <c>DEPTH_STENCIL_READ_ONLY_OPTIMAL</c> for fragment shaders.</summary>
    public void ClearDepthToFar(Image image, ImageAspectFlags barrierAspect, uint layers)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _ops.Add(new Op
        {
            Kind = OpKind.ClearDepth,
            Image = image,
            Aspect = barrierAspect,
            Layers = layers,
            Mips = 1,
            NewLayout = ImageLayout.DepthStencilReadOnlyOptimal,
            DstStage = PipelineStageFlags.FragmentShaderBit,
            DstAccess = AccessFlags.ShaderReadBit,
        });
    }

    private (VkBufferHandle Buffer, ulong Offset) Stage(ReadOnlySpan<byte> data, ulong alignment)
    {
        var size = (ulong)data.Length;
        TotalUploadedBytes += size;
        var frame = _deletions.CurrentFrame + 1; // recorded at the start of the next frame
        if (size <= _ring.Capacity / 2 && _ring.TryAllocate(size, alignment, frame, out var offset))
        {
            data.CopyTo(new Span<byte>((void*)(_ringMemory.MappedPointer + (nint)offset), data.Length));
            return (_ringBuffer, offset);
        }

        var (buffer, memory) = CreateStaging(size);
        data.CopyTo(new Span<byte>((void*)memory.MappedPointer, data.Length));
        _tempStaging.Add((buffer, memory));
        return (buffer, 0);
    }

    private (VkBufferHandle, GpuAllocation) CreateStaging(ulong size)
    {
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
        };
        _vk.CreateBuffer(_device, in info, null, out var buffer).Check("vkCreateBuffer (staging)");
        _vk.GetBufferMemoryRequirements(_device, buffer, out var req);
        var memory = _allocator.Allocate(req, GpuMemoryUsage.Staging, GpuResourceKind.Linear);
        _vk.BindBufferMemory(_device, buffer, memory.Memory, memory.Offset).Check("vkBindBufferMemory (staging)");
        return (buffer, memory);
    }

    // ── Record / submit ─────────────────────────────────────────────────────────

    /// <summary>Renderer: frame <paramref name="completedFrame"/> has finished; its staging space is free again.</summary>
    internal void Release(ulong completedFrame) => _ring.Release(completedFrame);

    /// <summary>
    /// Records every pending operation into <paramref name="cb"/> (no render pass active). Called by the renderer
    /// right after the frame's command buffer begins.
    /// </summary>
    internal void Record(CommandBuffer cb)
    {
        if (_ops.Count == 0)
            return;

        var ops = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_ops);

        // 1. Images that receive data or a clear: UNDEFINED → TRANSFER_DST, one batched barrier.
        foreach (ref readonly var op in ops)
        {
            if (op.Kind is OpKind.CopyImage or OpKind.ClearDepth)
                AddBarrier(op.Image, op.Aspect, 0, op.Mips, op.Layers, op.Region ? op.OldLayout : ImageLayout.Undefined,
                    ImageLayout.TransferDstOptimal, AccessFlags.None, AccessFlags.TransferWriteBit);
            else if (op.Kind == OpKind.StreamBegin)
            {
                AddBarrier(op.SrcImage, op.Aspect, op.SrcBase, op.Mips, op.Layers, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
                    AccessFlags.None, AccessFlags.TransferReadBit);
                AddBarrier(op.Image, op.Aspect, 0, op.DstMips, op.Layers, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                    AccessFlags.None, AccessFlags.TransferWriteBit);
            }
        }

        // Source: every stage that reads uploaded resources, so earlier frames' reads of a resource that is being
        // re-uploaded (GpuBuffer.Upload on an existing buffer, a replaced image) finish before it is overwritten.
        const PipelineStageFlags consumers = PipelineStageFlags.VertexInputBit | PipelineStageFlags.VertexShaderBit |
                                             PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.TransferBit |
                                             PipelineStageFlags.ComputeShaderBit;
        var anyBufferCopy = false;
        foreach (ref readonly var op in ops)
            anyBufferCopy |= op.Kind == OpKind.CopyBuffer;
        if (_barriers.Count > 0)
            FlushBarriers(cb, consumers, PipelineStageFlags.TransferBit);
        else if (anyBufferCopy)
            _vk.CmdPipelineBarrier(cb, consumers, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 0, null); // execution dependency (WAR)

        // 2. Copies and clears.
        var buffersWritten = false;
        foreach (ref readonly var op in ops)
        {
            switch (op.Kind)
            {
                case OpKind.CopyBuffer:
                    {
                        var region = new BufferCopy { SrcOffset = op.SrcOffset, DstOffset = op.DstOffset, Size = op.Size };
                        _vk.CmdCopyBuffer(cb, op.Src, op.DstBuffer, 1, &region);
                        buffersWritten = true;
                        break;
                    }
                case OpKind.CopyDevice:
                    {
                        var region = new BufferCopy { SrcOffset = op.SrcOffset, DstOffset = op.DstOffset, Size = op.Size };
                        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.AllCommandsBit, AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit,
                            PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
                        _vk.CmdCopyBuffer(cb, op.Src, op.DstBuffer, 1, &region);
                        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.AllCommandsBit,
                            ComputeBarriers.ConsumerReads | AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit);
                        break;
                    }
                case OpKind.CopyImage when op.ProvidedMips:
                    {
                        var offset = op.SrcOffset;
                        for (uint level = 0; level < op.Mips; level++)
                        {
                            var (w, h) = MipChain.LevelSize((int)op.Width, (int)op.Height, (int)level);
                            // Block formats: the extent is the level's texels (it reaches the edge), the data whole blocks.
                            var region = new BufferImageCopy
                            {
                                BufferOffset = offset,
                                ImageSubresource = new ImageSubresourceLayers(op.Aspect, level, 0, op.Layers),
                                ImageExtent = new Extent3D((uint)w, (uint)h, 1),
                            };
                            _vk.CmdCopyBufferToImage(cb, op.Src, op.Image, ImageLayout.TransferDstOptimal, 1, &region);
                            offset += FormatInfo.LevelBytes(op.Format, (uint)w, (uint)h) * op.Layers;
                        }

                        break;
                    }
                case OpKind.CopyImage when op.Region:
                    {
                        var region = new BufferImageCopy
                        {
                            BufferOffset = op.SrcOffset,
                            ImageSubresource = new ImageSubresourceLayers(op.Aspect, 0, 0, 1),
                            ImageOffset = new Offset3D(op.OffsetX, op.OffsetY, op.OffsetZ),
                            ImageExtent = new Extent3D(op.Width, op.Height, Math.Max(op.Depth, 1u)),
                        };
                        _vk.CmdCopyBufferToImage(cb, op.Src, op.Image, ImageLayout.TransferDstOptimal, 1, &region);
                        break;
                    }
                case OpKind.CopyImage:
                    {
                        var layerBytes = op.Size / op.Layers;
                        for (uint layer = 0; layer < op.Layers; layer++)
                        {
                            var region = new BufferImageCopy
                            {
                                BufferOffset = op.SrcOffset + layer * layerBytes,
                                ImageSubresource = new ImageSubresourceLayers(op.Aspect, 0, layer, 1),
                                ImageExtent = new Extent3D(op.Width, op.Height, Math.Max(op.Depth, 1u)), // 3D: one layer, every slice
                            };
                            _vk.CmdCopyBufferToImage(cb, op.Src, op.Image, ImageLayout.TransferDstOptimal, 1, &region);
                        }

                        break;
                    }
                case OpKind.StreamBegin:
                    {
                        for (uint i = 0; i < op.Mips; i++)
                        {
                            var (w, h) = MipChain.LevelSize((int)op.Width, (int)op.Height, (int)(op.SrcBase + i));
                            var copy = new ImageCopy
                            {
                                SrcSubresource = new ImageSubresourceLayers(op.Aspect, op.SrcBase + i, 0, op.Layers),
                                DstSubresource = new ImageSubresourceLayers(op.Aspect, op.DstBase + i, 0, op.Layers),
                                Extent = new Extent3D((uint)w, (uint)h, 1),
                            };
                            _vk.CmdCopyImage(cb, op.SrcImage, ImageLayout.TransferSrcOptimal, op.Image, ImageLayout.TransferDstOptimal, 1, &copy);
                        }

                        break;
                    }
                case OpKind.StreamRows:
                    {
                        var region = new BufferImageCopy
                        {
                            BufferOffset = op.SrcOffset,
                            ImageSubresource = new ImageSubresourceLayers(op.Aspect, op.Level, op.Layer, 1),
                            ImageOffset = new Offset3D(0, op.OffsetY, 0),
                            ImageExtent = new Extent3D(op.Width, op.Height, 1),
                        };
                        _vk.CmdCopyBufferToImage(cb, op.Src, op.Image, ImageLayout.TransferDstOptimal, 1, &region);
                        break;
                    }
                case OpKind.ClearDepth:
                    {
                        var clear = new ClearDepthStencilValue { Depth = 1f };
                        var range = new ImageSubresourceRange(ImageAspectFlags.DepthBit, 0, 1, 0, op.Layers);
                        _vk.CmdClearDepthStencilImage(cb, op.Image, ImageLayout.TransferDstOptimal, &clear, 1, &range);
                        break;
                    }
            }
        }

        // 3. Mip chains (each level blitted from the previous one), then final layouts in one batch.
        foreach (ref readonly var op in ops)
        {
            if (op.Kind == OpKind.CopyImage && op.Mips > 1 && !op.ProvidedMips)
                GenerateMips(cb, op);
        }

        var finalStages = PipelineStageFlags.None;
        var transitionsOnly = PipelineStageFlags.None;
        foreach (ref readonly var op in ops)
        {
            if (op.Kind is OpKind.CopyImage or OpKind.ClearDepth)
            {
                // Mipped images: every level but the last is already final (GenerateMips); provided chains: all levels.
                var blitted = op.Mips > 1 && !op.ProvidedMips;
                var baseMip = blitted ? op.Mips - 1 : 0;
                var count = blitted ? 1 : op.Mips;
                AddBarrier(op.Image, op.Aspect, baseMip, count, op.Layers, ImageLayout.TransferDstOptimal, op.NewLayout,
                    AccessFlags.TransferWriteBit, op.DstAccess);
                finalStages |= op.DstStage;
            }
            else if (op.Kind == OpKind.StreamBegin)
            {
                AddBarrier(op.SrcImage, op.Aspect, op.SrcBase, op.Mips, op.Layers, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
                    AccessFlags.None, AccessFlags.ShaderReadBit);
                finalStages |= PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.VertexShaderBit;
            }
            else if (op.Kind == OpKind.StreamFinish)
            {
                AddBarrier(op.Image, op.Aspect, 0, op.DstMips, op.Layers, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                    AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
                finalStages |= PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.VertexShaderBit;
            }
        }

        FlushBarriers(cb, PipelineStageFlags.TransferBit, finalStages);

        foreach (ref readonly var op in ops)
        {
            if (op.Kind == OpKind.Transition)
            {
                AddBarrier(op.Image, op.Aspect, 0, op.Mips, op.Layers, op.OldLayout, op.NewLayout, AccessFlags.None, op.DstAccess);
                transitionsOnly |= op.DstStage;
            }
        }

        FlushBarriers(cb, PipelineStageFlags.TopOfPipeBit, transitionsOnly);

        // 4. Buffer data: one barrier for every consumer.
        if (buffersWritten)
        {
            var barrier = new MemoryBarrier
            {
                SType = StructureType.MemoryBarrier,
                SrcAccessMask = AccessFlags.TransferWriteBit,
                DstAccessMask = AccessFlags.VertexAttributeReadBit | AccessFlags.IndexReadBit |
                                AccessFlags.UniformReadBit | AccessFlags.ShaderReadBit,
            };
            _vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit,
                PipelineStageFlags.VertexInputBit | PipelineStageFlags.VertexShaderBit | PipelineStageFlags.FragmentShaderBit |
                PipelineStageFlags.ComputeShaderBit, // the skinning pass reads its source vertices (ADR 0207)
                0, 1, &barrier, 0, null, 0, null);
        }

        _ops.Clear();

        // Temporary staging buffers are referenced by this command buffer: free them after this frame.
        foreach (var (buffer, memory) in _tempStaging)
            _deletions.Enqueue(GpuDeletion.Of(buffer, memory));
        _tempStaging.Clear();
    }

    private void DeviceCopyBarrier(CommandBuffer cb, PipelineStageFlags src, AccessFlags srcAccess, PipelineStageFlags dst, AccessFlags dstAccess)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = srcAccess, DstAccessMask = dstAccess };
        _vk.CmdPipelineBarrier(cb, src, dst, 0, 1, &barrier, 0, null, 0, null);
    }

    private void GenerateMips(CommandBuffer cb, in Op op)
    {
        int w = (int)op.Width, h = (int)op.Height;
        for (uint level = 1; level < op.Mips; level++)
        {
            // Previous level: TRANSFER_DST → TRANSFER_SRC.
            ImageBarrier(cb, op.Image, op.Aspect, level - 1, 1, op.Layers, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit);

            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(op.Aspect, level - 1, 0, op.Layers),
                DstSubresource = new ImageSubresourceLayers(op.Aspect, level, 0, op.Layers),
            };
            blit.SrcOffsets[1] = new Offset3D(w, h, 1);
            blit.DstOffsets[1] = new Offset3D(nw, nh, 1);
            _vk.CmdBlitImage(cb, op.Image, ImageLayout.TransferSrcOptimal, op.Image, ImageLayout.TransferDstOptimal, 1, &blit, Filter.Linear);

            // Previous level is final.
            ImageBarrier(cb, op.Image, op.Aspect, level - 1, 1, op.Layers, ImageLayout.TransferSrcOptimal, op.NewLayout,
                AccessFlags.TransferReadBit, op.DstAccess, PipelineStageFlags.TransferBit, op.DstStage);
            w = nw;
            h = nh;
        }
    }

    private void ImageBarrier(CommandBuffer cb, Image image, ImageAspectFlags aspect, uint baseMip, uint mips, uint layers,
        ImageLayout oldLayout, ImageLayout newLayout, AccessFlags srcAccess, AccessFlags dstAccess,
        PipelineStageFlags srcStage, PipelineStageFlags dstStage)
    {
        AddBarrier(image, aspect, baseMip, mips, layers, oldLayout, newLayout, srcAccess, dstAccess);
        FlushBarriers(cb, srcStage, dstStage);
    }

    private void AddBarrier(Image image, ImageAspectFlags aspect, uint baseMip, uint mips, uint layers,
        ImageLayout oldLayout, ImageLayout newLayout, AccessFlags srcAccess, AccessFlags dstAccess)
    {
        _barriers.Add(new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = oldLayout,
            NewLayout = newLayout,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image,
            SubresourceRange = new ImageSubresourceRange(aspect, baseMip, mips, 0, layers),
        });
    }

    private void FlushBarriers(CommandBuffer cb, PipelineStageFlags srcStage, PipelineStageFlags dstStage)
    {
        if (_barriers.Count == 0)
            return;
        var barriers = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_barriers);
        fixed (ImageMemoryBarrier* p = barriers)
            _vk.CmdPipelineBarrier(cb, srcStage, dstStage, 0, 0, null, 0, null, (uint)barriers.Length, p);
        _barriers.Clear();
    }

    /// <summary>
    /// Records and submits everything pending in a one-shot command buffer and waits on its fence. For work
    /// that must be complete before the next frame is recorded; normal uploads just wait for
    /// <see cref="Record"/>.
    /// </summary>
    public void SubmitAndWait()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_ops.Count == 0)
            return;

        var allocInfo = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = _ctx.CommandPool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        _vk.AllocateCommandBuffers(_device, in allocInfo, out var cb).Check("vkAllocateCommandBuffers (upload)");
        try
        {
            var begin = new CommandBufferBeginInfo { SType = StructureType.CommandBufferBeginInfo, Flags = CommandBufferUsageFlags.OneTimeSubmitBit };
            _vk.BeginCommandBuffer(cb, in begin).Check("vkBeginCommandBuffer (upload)");
            Record(cb);
            _vk.EndCommandBuffer(cb).Check("vkEndCommandBuffer (upload)");

            if (_oneShotFence.Handle == 0)
            {
                var fenceInfo = new FenceCreateInfo { SType = StructureType.FenceCreateInfo };
                _vk.CreateFence(_device, in fenceInfo, null, out _oneShotFence).Check("vkCreateFence (upload)");
            }

            var submit = new SubmitInfo { SType = StructureType.SubmitInfo, CommandBufferCount = 1, PCommandBuffers = &cb };
            _vk.QueueSubmit(_ctx.GraphicsQueue, 1, in submit, _oneShotFence).Check("vkQueueSubmit (upload)");
            _vk.WaitForFences(_device, 1, in _oneShotFence, true, ulong.MaxValue).Check("vkWaitForFences (upload)");
            _vk.ResetFences(_device, 1, in _oneShotFence).Check("vkResetFences (upload)");
        }
        finally
        {
            _vk.FreeCommandBuffers(_device, _ctx.CommandPool, 1, &cb);
        }
    }

    /// <summary>
    /// Submits pending work now when a frame is being recorded (its command buffer has already taken this
    /// frame's uploads), so a resource created mid-frame is usable in the same frame.
    /// </summary>
    public void FlushIfRecording()
    {
        if (_ctx.FrameStarted && _ops.Count > 0)
            SubmitAndWait();
    }

    /// <summary>Releases the staging ring and fence. The device must be idle.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _ops.Clear();
        foreach (var (buffer, memory) in _tempStaging)
        {
            _vk.DestroyBuffer(_device, buffer, null);
            _allocator.Free(memory);
        }

        _tempStaging.Clear();
        _vk.DestroyBuffer(_device, _ringBuffer, null);
        _allocator.Free(_ringMemory);
        if (_oneShotFence.Handle != 0)
            _vk.DestroyFence(_device, _oneShotFence, null);
    }
}
