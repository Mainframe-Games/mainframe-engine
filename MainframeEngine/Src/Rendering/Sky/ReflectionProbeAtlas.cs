using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>One reflection probe as the shaders see it (<see cref="ReflectionProbePacking"/>).</summary>
/// <param name="Min">The box's world minimum.</param>
/// <param name="Max">The box's world maximum.</param>
/// <param name="Position">Where the cube was captured from.</param>
/// <param name="BlendDistance">How far inside the box edge the probe fades out (m).</param>
/// <param name="Intensity">The captured light's multiplier.</param>
/// <param name="BoxProjection">Parallax-correct against the box.</param>
/// <param name="Cube">The probe's cube in the radiance array (1 or more; cube 0 is the sky).</param>
internal readonly record struct ReflectionProbeEntry(Vector3 Min, Vector3 Max, Vector3 Position, float BlendDistance,
    float Intensity, bool BoxProjection, int Cube)
{
    /// <summary>The box's volume (the smaller box wins where they overlap).</summary>
    public float Volume
    {
        get
        {
            var size = Vector3.Max(Max - Min, Vector3.Zero);
            return size.X * size.Y * size.Z;
        }
    }
}

/// <summary>Packs reflection probes into <see cref="FrameData"/>'s rows (ADR 0307). Allocation-free.</summary>
internal static class ReflectionProbePacking
{
    /// <summary>
    /// Sorts <paramref name="entries"/> by volume (smaller first; ties keep their order), writes the first
    /// <see cref="ShaderLimits.MaxReflectionProbes"/> into <paramref name="rows"/> and returns
    /// <see cref="FrameData.ReflectionProbeInfo"/>: x = the probes written, y = the mask of box-projected ones.
    /// </summary>
    public static Vector4 Pack(Span<ReflectionProbeEntry> entries, Span<Vector4> rows)
    {
        for (var i = 1; i < entries.Length; i++)
        {
            var entry = entries[i];
            var j = i - 1;
            for (; j >= 0 && entries[j].Volume > entry.Volume; j--)
                entries[j + 1] = entries[j];
            entries[j + 1] = entry;
        }

        var count = Math.Min(entries.Length, Math.Min(ShaderLimits.MaxReflectionProbes, rows.Length / ReflectionProbeRows.RowsPerProbe));
        var mask = 0u;
        for (var i = 0; i < count; i++)
        {
            var e = entries[i];
            rows[3 * i] = new Vector4(e.Min, e.Cube);
            rows[3 * i + 1] = new Vector4(e.Max, MathF.Max(e.BlendDistance, 0f));
            rows[3 * i + 2] = new Vector4(e.Position, MathF.Max(e.Intensity, 0f));
            if (e.BoxProjection)
                mask |= 1u << i;
        }

        return new Vector4(count, mask, 0f, 0f);
    }
}

/// <summary>
/// A world's reflection probe captures on the GPU (ADR 0307): one cube-array image bound at set 0 binding 2 in place of
/// the sky's radiance, cube 0 a copy of the sky's (<see cref="SkyRadiance"/>, after each of its bakes) and cubes
/// 1..<see cref="Capacity"/> the probes', all of the sky's size and <see cref="SkyRadiance.RadianceMips"/> GGX mips. A
/// capture draws one face a frame into <see cref="Target"/> (the render server, as it draws a sub-viewport), blitted with
/// x flipped into a capture cube (cube faces are left-handed; the camera stays mirror-free so the scene pipelines' culling
/// holds); after the sixth face the cube gets its mips and the sky's prefilter writes the probe's cube.
/// </summary>
/// <remarks>Allocation-free once created; created and resized by the render server.</remarks>
internal sealed unsafe class ReflectionProbeAtlas : IDisposable, IRenderResourceOwner
{
    /// <summary>The capture's near plane (m).</summary>
    public const float CaptureNear = 0.05f;

    /// <summary>The capture's far plane (m).</summary>
    public const float CaptureFar = 4000f;

    private readonly IVulkanContext _ctx;
    private readonly GpuImage _atlas;
    private readonly GpuImage _source;
    private readonly uint _sourceMips;
    private readonly RenderPass _renderPass;
    private readonly Framebuffer[] _faces; // probe cube c (1..Capacity): [((c − 1) · mips + mip) · 6 + face]
    private readonly DescriptorSetLayout _sourceLayout;
    private readonly DescriptorPool _pool;
    private readonly DescriptorSet _sourceSet;
    private readonly Sampler _sourceSampler;
    private readonly PipelineLayout _filterLayout;
    private readonly Pipeline _prefilter;
    private readonly ReflectionProbe3D?[] _slots;
    private readonly bool[] _captured;
    private readonly Vector3[] _capturedAt;
    private readonly ReflectionProbeEntry[] _entries = new ReflectionProbeEntry[ShaderLimits.MaxReflectionProbes];
    private readonly CubeFaceCamera _camera = new();
    private EnvironmentMaps? _maps;
    private SkyRadiance? _copiedSky;
    private int _copiedBakes = -1;
    private bool _cleared;
    private ulong _updatedFrame = ulong.MaxValue;
    private ulong _capturedFrame = ulong.MaxValue;
    private ReflectionProbe3D? _capturing;
    private Vector3 _capturePosition;
    private int _face;
    private bool _disposed;

    public ReflectionProbeAtlas(IVulkanContext ctx, World3D world, uint size, int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, ShaderLimits.MaxReflectionProbes);
        _ctx = ctx;
        World = world;
        Size = size;
        Capacity = capacity;
        _slots = new ReflectionProbe3D?[capacity];
        _captured = new bool[capacity];
        _capturedAt = new Vector3[capacity];
        const uint mips = SkyRadiance.RadianceMips;

        _atlas = SkyRadiance.CreateCube(ctx, size, mips,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit,
            ImageViewType.TypeCubeArray, (uint)(1 + capacity));
        _sourceMips = SkyRadiance.SupportsLinearBlit(ctx) ? GpuImageDesc.FullMipChain(size, size) : 1u;
        _source = SkyRadiance.CreateCube(ctx, size, _sourceMips,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit);
        Target = new RenderTarget(ctx, new RenderTargetDesc("reflection probe capture",
            [new RenderTargetAttachment(VulkanRenderer.SceneColorFormat, ImageLayout.TransferSrcOptimal, ImageUsageFlags.TransferSrcBit)],
            MeshRenderer.FindDepthFormat(ctx), SampleDepth: true), new Extent2D(size, size));

        _renderPass = SkyRadiance.CreateRenderPass(ctx);
        _faces = new Framebuffer[capacity * mips * 6];
        for (var cube = 1; cube <= capacity; cube++)
        {
            for (uint mip = 0; mip < mips; mip++)
            {
                for (uint face = 0; face < 6; face++)
                    _faces[FaceIndex(cube, mip, face)] = CreateFramebuffer((uint)(6 * cube) + face, mip, Math.Max(1u, size >> (int)mip));
            }
        }

        _sourceLayout = PipelineBuilder.CreateSetLayout(ctx,
            [new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }],
            "reflection probe source");
        _pool = PipelineBuilder.CreatePool(ctx, 1,
            [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 1 }], "reflection probe source");
        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = _sourceMips,
        };
        ctx.Vk.CreateSampler(ctx.Device, in samplerInfo, null, out _sourceSampler).Check("vkCreateSampler (reflection probe)");
        _sourceSet = PipelineBuilder.AllocateSet(ctx, _pool, _sourceLayout, "reflection probe source");
        PipelineBuilder.WriteImage(ctx, _sourceSet, 0, new DescriptorImageInfo
        {
            Sampler = _sourceSampler,
            ImageView = _source.View,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
        });
        _filterLayout = PipelineBuilder.CreateLayout(ctx, [_sourceLayout], (uint)sizeof(SkyRadiance.BakePush),
            ShaderStageFlags.FragmentBit, "reflection probe prefilter");
        _prefilter = PipelineBuilder.Create(ctx, new PipelineState(), _filterLayout, _renderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Sky/SkyPrefilter.vk.frag.spv", [], [], "reflection probe prefilter");
    }

    /// <summary>The world whose probes this holds.</summary>
    public World3D World { get; }

    /// <summary>Pixels across a face (the sky radiance's size, so cube 0 is a copy).</summary>
    public uint Size { get; }

    /// <summary>Probe cubes (cube 0, the sky, not counted): a power of two up to <see cref="ShaderLimits.MaxReflectionProbes"/>.</summary>
    public int Capacity { get; }

    /// <summary>The capture's HDR scene target (compatible with the scene pass, like a sub-viewport's).</summary>
    public RenderTarget Target { get; }

    /// <summary>The capture view's draw lists.</summary>
    public MeshViewDraws Draws { get; } = new();

    /// <summary>The capture view's scene copy for refracting water (ADR 0173), created the first time it draws some.</summary>
    public WaterSceneTextures? Water;

    /// <summary>Captured probes in <see cref="Rows"/> this frame.</summary>
    public int Count { get; private set; }

    /// <summary><see cref="FrameData.ReflectionProbeInfo"/> for this frame.</summary>
    public Vector4 Info { get; private set; }

    /// <summary><see cref="FrameData.ReflectionProbes"/> for this frame.</summary>
    public ReflectionProbeRows Rows;

    /// <summary>Bindings 2 (this atlas) and 3 (the sky's irradiance) for the world's views while <see cref="Count"/> &gt; 0.</summary>
    public EnvironmentMaps? Maps => _maps;

    /// <summary>The probe cubes a world with <paramref name="probes"/> probes needs.</summary>
    public static int CapacityFor(int probes) =>
        (int)Math.Min(System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(probes, 1, ShaderLimits.MaxReflectionProbes)),
            (uint)ShaderLimits.MaxReflectionProbes);

    /// <summary>
    /// The mirror-free view of capture face <paramref name="face"/> from <paramref name="position"/>: the sky capture's
    /// <see cref="SkyRadiance.FaceView"/> with its x axis flipped, so it is a rotation (the scene pipelines' culling holds)
    /// and the image is the cube face mirrored in x, which the blit into the cube undoes.
    /// </summary>
    public static Matrix4x4 CaptureView(int face, Vector3 position)
    {
        var rotation = SkyRadiance.FaceView(face);
        rotation.M11 = -rotation.M11;
        rotation.M21 = -rotation.M21;
        rotation.M31 = -rotation.M31;
        return Matrix4x4.CreateTranslation(-position) * rotation;
    }

    /// <summary>The capture's 90° projection (reversed depth, ADR 0288).</summary>
    public static Matrix4x4 CaptureProjection =>
        DepthConvention.Reverse(Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2f, 1f, CaptureNear, CaptureFar));

    /// <summary>
    /// Once a frame, before the world's views: frees the slots of probes that left, gives slots to new ones (and polls
    /// <see cref="ReflectionProbe3D.PollSunStep"/>), copies the sky's radiance into cube 0 after a bake, and packs the
    /// captured probes' rows. <paramref name="sky"/> and <paramref name="skyMaps"/> are the world's baked sky, or null.
    /// </summary>
    public void Update(CommandBuffer cb, FrameContext frame, SkyRadiance? sky, EnvironmentMaps? skyMaps)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_updatedFrame == _ctx.FrameNumber)
            return;
        _updatedFrame = _ctx.FrameNumber;
        if (!_cleared)
            Clear(cb);

        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] is { } held && !ReferenceEquals(held.Atlas, this))
                Free(i);
        }

        var probes = World.ReflectionProbeList;
        var used = Math.Min(probes.Count, ShaderLimits.MaxReflectionProbes);
        for (var i = 0; i < used; i++)
        {
            var probe = probes[i];
            probe.PollSunStep();
            if (ReferenceEquals(probe.Atlas, this))
                continue;
            var free = Array.IndexOf(_slots, null);
            if (free < 0)
                break;
            _slots[free] = probe;
            probe.Atlas = this;
            probe.AtlasSlot = free;
            probe.CapturePending = true;
        }

        if (sky is not null && skyMaps is not null && sky.Size == Size && (!ReferenceEquals(sky, _copiedSky) || sky.BakeCount != _copiedBakes))
        {
            CopySky(cb, sky);
            _copiedSky = sky;
            _copiedBakes = sky.BakeCount;
        }

        var irradiance = skyMaps?.Irradiance ?? frame.FallbackCubeView;
        if (_maps is null || _maps.Irradiance.Handle != irradiance.Handle)
            _maps = new EnvironmentMaps(_atlas.View, irradiance);

        var count = 0;
        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i] is not { } probe || !_captured[i] || !probe.IsVisibleInTree())
                continue;
            var extents = Vector3.Abs(probe.Extents);
            var center = probe.GlobalPosition;
            _entries[count++] = new ReflectionProbeEntry(center - extents, center + extents, _capturedAt[i], probe.BlendDistance,
                probe.Intensity, probe.BoxProjection, i + 1);
        }

        Info = ReflectionProbePacking.Pack(_entries.AsSpan(0, count), Rows.AsSpan());
        Count = count;
    }

    /// <summary>
    /// Starts this frame's capture face (at most one a frame): the next face of the probe being captured, else face 0 of
    /// the first probe with a capture pending. False when there is nothing to capture. Draw the world with
    /// <paramref name="camera"/> into <see cref="Target"/>, then call <see cref="EndFace"/>.
    /// </summary>
    public bool BeginFace(out ICamera camera)
    {
        camera = _camera;
        if (_disposed || _capturedFrame == _ctx.FrameNumber)
            return false;
        if (_capturing is null)
        {
            foreach (var probe in _slots)
            {
                if (probe is { CapturePending: true, IsInsideTree: true })
                {
                    _capturing = probe;
                    _capturePosition = probe.GlobalPosition;
                    _face = 0;
                    probe.CapturePending = false;
                    break;
                }
            }

            if (_capturing is null)
                return false;
        }

        _capturedFrame = _ctx.FrameNumber;
        var view = CaptureView(_face, _capturePosition);
        Matrix4x4.Invert(view, out var toWorld);
        _camera.Position = _capturePosition;
        _camera.Forward = -new Vector3(toWorld.M31, toWorld.M32, toWorld.M33);
        _camera.Up = new Vector3(toWorld.M21, toWorld.M22, toWorld.M23);
        _camera.ViewMatrix = view;
        _camera.ProjectionMatrix = CaptureProjection;
        return true;
    }

    /// <summary>
    /// Ends the face <see cref="BeginFace"/> started (after <see cref="Target"/>'s pass ended): blits it into the capture
    /// cube, and after the sixth face builds the cube's mips and prefilters it into the probe's cube.
    /// </summary>
    public void EndFace(CommandBuffer cb)
    {
        var vk = _ctx.Vk;
        var barrier = stackalloc ImageMemoryBarrier[2];
        barrier[0] = Barrier(_source, 0, 1, (uint)_face, 1, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            0, AccessFlags.TransferWriteBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit,
            0, 0, null, 0, null, 1, barrier);
        var size = (int)Size;
        var blit = new ImageBlit
        {
            SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, 0, 1),
            DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, 0, (uint)_face, 1),
        };
        blit.SrcOffsets[1] = new Offset3D(size, size, 1);
        blit.DstOffsets[0] = new Offset3D(size, 0, 0); // x flipped: the mirror-free camera's image is the face mirrored
        blit.DstOffsets[1] = new Offset3D(0, size, 1);
        vk.CmdBlitImage(cb, Target.GetColor(0).Handle, ImageLayout.TransferSrcOptimal, _source.Handle, ImageLayout.TransferDstOptimal,
            1, &blit, Filter.Nearest);

        if (++_face < 6)
            return;
        if (_capturing is { } probe && ReferenceEquals(probe.Atlas, this) && probe.AtlasSlot >= 0)
        {
            BuildSourceMips(cb);
            Prefilter(cb, probe.AtlasSlot + 1);
            _captured[probe.AtlasSlot] = true;
            _capturedAt[probe.AtlasSlot] = _capturePosition;
            probe.CaptureCount++;
        }

        _capturing = null;
        _face = 0;
    }

    private void Free(int slot)
    {
        if (ReferenceEquals(_capturing, _slots[slot]))
        {
            _capturing = null;
            _face = 0;
        }

        _slots[slot] = null;
        _captured[slot] = false;
    }

    // The whole atlas to black once, so every layer the binding covers is in SHADER_READ_ONLY_OPTIMAL.
    private void Clear(CommandBuffer cb)
    {
        _cleared = true;
        var vk = _ctx.Vk;
        var layers = _atlas.ArrayLayers;
        var barrier = Barrier(_atlas, 0, SkyRadiance.RadianceMips, 0, layers, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            0, AccessFlags.TransferWriteBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.TopOfPipeBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, &barrier);
        var black = new ClearColorValue(0f, 0f, 0f, 0f);
        var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, SkyRadiance.RadianceMips, 0, layers);
        vk.CmdClearColorImage(cb, _atlas.Handle, ImageLayout.TransferDstOptimal, &black, 1, &range);
        barrier = Barrier(_atlas, 0, SkyRadiance.RadianceMips, 0, layers, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, &barrier);
    }

    // Cube 0 = the sky's prefiltered radiance, every mip (rewritten in place once earlier frames finished sampling it).
    private void CopySky(CommandBuffer cb, SkyRadiance sky)
    {
        var vk = _ctx.Vk;
        const uint mips = SkyRadiance.RadianceMips;
        var radiance = sky.RadianceImage;
        var barriers = stackalloc ImageMemoryBarrier[2];
        barriers[0] = Barrier(_atlas, 0, mips, 0, 6, ImageLayout.Undefined, ImageLayout.TransferDstOptimal, 0, AccessFlags.TransferWriteBit);
        barriers[1] = Barrier(radiance, 0, mips, 0, 6, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.ColorAttachmentWriteBit | AccessFlags.ShaderReadBit, AccessFlags.TransferReadBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ColorAttachmentOutputBit,
            PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 2, barriers);
        var regions = stackalloc ImageCopy[(int)mips];
        for (uint mip = 0; mip < mips; mip++)
        {
            var extent = Math.Max(1u, Size >> (int)mip);
            regions[mip] = new ImageCopy
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip, 0, 6),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip, 0, 6),
                Extent = new Extent3D(extent, extent, 1),
            };
        }

        vk.CmdCopyImage(cb, radiance.Handle, ImageLayout.TransferSrcOptimal, _atlas.Handle, ImageLayout.TransferDstOptimal, mips, regions);
        barriers[0] = Barrier(_atlas, 0, mips, 0, 6, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
        barriers[1] = Barrier(radiance, 0, mips, 0, 6, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferReadBit, AccessFlags.ShaderReadBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 2, barriers);
    }

    // The capture cube's mip chain (filtered importance sampling reads coarser mips for wider lobes), then sampleable.
    private void BuildSourceMips(CommandBuffer cb)
    {
        var vk = _ctx.Vk;
        var barriers = stackalloc ImageMemoryBarrier[2];
        if (_sourceMips == 1)
        {
            barriers[0] = Barrier(_source, 0, 1, 0, 6, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
            vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, barriers);
            return;
        }

        barriers[0] = Barrier(_source, 0, 1, 0, 6, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit);
        barriers[1] = Barrier(_source, 1, _sourceMips - 1, 0, 6, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
            0, AccessFlags.TransferWriteBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit | PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.TransferBit,
            0, 0, null, 0, null, 2, barriers);
        for (uint mip = 1; mip < _sourceMips; mip++)
        {
            int from = (int)Math.Max(1u, Size >> (int)(mip - 1)), to = (int)Math.Max(1u, Size >> (int)mip);
            var blit = new ImageBlit
            {
                SrcSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip - 1, 0, 6),
                DstSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, mip, 0, 6),
            };
            blit.SrcOffsets[1] = new Offset3D(from, from, 1);
            blit.DstOffsets[1] = new Offset3D(to, to, 1);
            vk.CmdBlitImage(cb, _source.Handle, ImageLayout.TransferSrcOptimal, _source.Handle, ImageLayout.TransferDstOptimal,
                1, &blit, Filter.Linear);
            barriers[0] = Barrier(_source, mip, 1, 0, 6, ImageLayout.TransferDstOptimal, ImageLayout.TransferSrcOptimal,
                AccessFlags.TransferWriteBit, AccessFlags.TransferReadBit);
            vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit, PipelineStageFlags.TransferBit, 0, 0, null, 0, null, 1, barriers);
        }

        barriers[0] = Barrier(_source, 0, _sourceMips, 0, 6, ImageLayout.TransferSrcOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.TransferWriteBit, AccessFlags.ShaderReadBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.TransferBit, PipelineStageFlags.FragmentShaderBit, 0, 0, null, 0, null, 1, barriers);
    }

    // The sky's GGX prefilter, from the capture cube into probe cube `cube`, mip by mip.
    private void Prefilter(CommandBuffer cb, int cube)
    {
        var vk = _ctx.Vk;
        const uint mips = SkyRadiance.RadianceMips;
        var baseLayer = (uint)(6 * cube);
        var barrier = Barrier(_atlas, 0, mips, baseLayer, 6, ImageLayout.Undefined, ImageLayout.ColorAttachmentOptimal,
            0, AccessFlags.ColorAttachmentWriteBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.ColorAttachmentOutputBit,
            0, 0, null, 0, null, 1, &barrier);
        var set = _sourceSet;
        for (uint mip = 0; mip < mips; mip++)
        {
            var extent = new Extent2D(Math.Max(1u, Size >> (int)mip), Math.Max(1u, Size >> (int)mip));
            for (uint face = 0; face < 6; face++)
            {
                var info = new RenderPassBeginInfo
                {
                    SType = StructureType.RenderPassBeginInfo,
                    RenderPass = _renderPass,
                    Framebuffer = _faces[FaceIndex(cube, mip, face)],
                    RenderArea = new Rect2D { Extent = extent },
                };
                vk.CmdBeginRenderPass(cb, &info, SubpassContents.Inline);
                vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _prefilter);
                vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _filterLayout, 0, 1, &set, 0, null);
                PipelineBuilder.SetViewport(vk, cb, extent, flipY: false);
                var push = new SkyRadiance.BakePush
                {
                    Face = face,
                    Roughness = mip / (float)(mips - 1),
                    TargetSize = extent.Width,
                    SourceSize = Size,
                    SampleCount = SkyRadiance.PrefilterSamples,
                    SourceMaxMip = _sourceMips - 1,
                };
                vk.CmdPushConstants(cb, _filterLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(SkyRadiance.BakePush), &push);
                vk.CmdDraw(cb, 3, 1, 0, 0);
                vk.CmdEndRenderPass(cb);
            }
        }

        barrier = Barrier(_atlas, 0, mips, baseLayer, 6, ImageLayout.ColorAttachmentOptimal, ImageLayout.ShaderReadOnlyOptimal,
            AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit);
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.FragmentShaderBit,
            0, 0, null, 0, null, 1, &barrier);
    }

    private static int FaceIndex(int cube, uint mip, uint face) => (int)(((uint)(cube - 1) * SkyRadiance.RadianceMips + mip) * 6 + face);

    private static ImageMemoryBarrier Barrier(GpuImage image, uint baseMip, uint mips, uint baseLayer, uint layers,
        ImageLayout from, ImageLayout to, AccessFlags srcAccess, AccessFlags dstAccess) => new()
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = srcAccess,
            DstAccessMask = dstAccess,
            OldLayout = from,
            NewLayout = to,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = image.Handle,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, baseMip, mips, baseLayer, layers),
        };

    private Framebuffer CreateFramebuffer(uint layer, uint mip, uint size)
    {
        var view = _atlas.CreateView(ImageViewType.Type2D, layer, 1, mip, 1);
        var info = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _renderPass,
            AttachmentCount = 1,
            PAttachments = &view,
            Width = size,
            Height = size,
            Layers = 1,
        };
        _ctx.Vk.CreateFramebuffer(_ctx.Device, in info, null, out var framebuffer).Check("vkCreateFramebuffer (reflection probe)");
        return framebuffer;
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown() => Dispose();

    /// <summary>Releases everything through the deletion queue; the world's probes lose their slots.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (ReferenceEquals(World.ReflectionAtlas, this))
            World.ReflectionAtlas = null;
        foreach (var probe in _slots)
        {
            if (probe is not null && ReferenceEquals(probe.Atlas, this))
            {
                probe.Atlas = null;
                probe.AtlasSlot = -1;
            }
        }

        Draws.Clear();
        Water?.Dispose();
        Water = null;
        var deletions = _ctx.Deletions;
        deletions.Enqueue(GpuDeletion.Of(_prefilter));
        deletions.Enqueue(GpuDeletion.Of(_filterLayout));
        foreach (var fb in _faces)
            deletions.Enqueue(GpuDeletion.Of(fb));
        deletions.Enqueue(GpuDeletion.Of(_renderPass));
        deletions.Enqueue(GpuDeletion.Of(_pool));
        deletions.Enqueue(GpuDeletion.Of(_sourceLayout));
        deletions.Enqueue(GpuDeletion.Of(_sourceSampler));
        Target.Dispose();
        _source.Dispose();
        _atlas.Dispose();
    }

    // A capture face's camera (no allocation per frame: one per atlas, rewritten).
    private sealed class CubeFaceCamera : ICamera
    {
        public Vector3 Position { get; set; }
        public Vector3 Forward { get; set; }
        public Vector3 Up { get; set; }
        public Matrix4x4 ViewMatrix { get; set; }
        public Matrix4x4 ProjectionMatrix { get; set; }
    }
}
