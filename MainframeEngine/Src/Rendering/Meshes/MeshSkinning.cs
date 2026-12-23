using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>
/// The compute pre-skinning source of one vertex (64 bytes, std430; <c>Skinning/Skin.vk.comp</c>): bind-pose position
/// and normal with the UV in their w components, four joint indices and their weights.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct SkinVertex(Vector3 position, Vector3 normal, Vector2 uv, int j0, int j1, int j2, int j3, Vector4 weights)
{
    public Vector4 PositionU = new(position, uv.X);
    public Vector4 NormalV = new(normal, uv.Y);
    public uint Joint0 = (uint)j0, Joint1 = (uint)j1, Joint2 = (uint)j2, Joint3 = (uint)j3;
    public Vector4 Weights = weights;

    public const int Size = 64;
}

/// <summary>
/// A skinned <see cref="GeometryInstance3D"/>'s GPU state (ADR 0207): one <see cref="MeshVertex"/> buffer per frame slot
/// that the skinning pass writes, the descriptor sets that point at them, and <see cref="View"/>, a per-instance
/// <see cref="MeshGpu"/> sharing the source mesh's indices and streams whose vertices are this frame's skinned buffer. Draw
/// lists, shadow casters and picking use <see cref="View"/> like any mesh, so every pipeline draws the pose unchanged.
/// </summary>
internal sealed class SkinnedMeshGpu
{
    private const int Slots = IVulkanContext.MaxFramesInFlight;

    public SkinnedMeshGpu(MeshGpu source, MeshGpu view)
    {
        Source = source;
        View = view;
    }

    public MeshGpu Source { get; }

    public MeshGpu View { get; }

    /// <summary>The source mesh generation <see cref="View"/> mirrors.</summary>
    public int SourceGeneration = -1;

    public readonly GpuBuffer?[] Outputs = new GpuBuffer?[Slots];
    public readonly DescriptorSet[] Sets = new DescriptorSet[Slots];

    // The buffers each slot's set was written for (rewritten when one is replaced).
    public readonly (ulong Source, ulong Palette, ulong Output)[] SetBuffers = new (ulong, ulong, ulong)[Slots];
    public DescriptorPool Pool;

    /// <summary>This frame's palette and bounds (set by the renderer while preparing).</summary>
    public SkinState? Pose;

    /// <summary>First float4 of this instance's palette in this frame's palette buffer.</summary>
    public uint PaletteBase;

    /// <summary>Frame stamp of the last queueing (once per frame).</summary>
    public ulong QueuedFrame;

    /// <summary>The buffer the last dispatch wrote and its frame number: last frame's pose for motion vectors (ADR 0163).</summary>
    public GpuBuffer? LastOutput;
    public ulong LastFrame;

    /// <summary>The <see cref="SkinState.Version"/> last written, and how many frames in a row; an entity's mesh is left alone after two.</summary>
    public int DoneVersion = -1;
    public int DoneFrames;

    /// <summary>Last frame's skinned vertices for this frame's prepass (this frame's when the instance was not skinned then).</summary>
    public GpuBuffer? Previous;
}

/// <summary>
/// The compute pre-skinning pass (ADR 0207): <see cref="MeshRenderer"/> queues the skinned instances it prepares; after
/// <c>BeginFrame</c> and before the shadow pass, <see cref="Dispatch"/> writes every queued instance's joint palette into a
/// host-visible ring keyed by <see cref="IVulkanContext.FrameSlot"/>, dispatches <c>Skinning/Skin.vk.comp</c> once per
/// instance into its frame-slot vertex buffer, and adds one barrier (compute write → vertex attribute read). The kernel's
/// Vulkan objects and the barriers are the public compute API's (<see cref="ComputeShader"/>, docs/shaders/compute.md);
/// the skinner records its many per-instance dispatches itself.
/// </summary>
/// <remarks>Render thread only. Steady-state frames allocate nothing.</remarks>
internal sealed unsafe class MeshSkinner : IDisposable
{
    private const int Slots = IVulkanContext.MaxFramesInFlight;
    private const uint GroupSize = 64;
    private const int PushSize = 16;

    private readonly IVulkanContext _ctx;
    private readonly ComputeShader _shader;
    private readonly ComputeKernel _kernel;
    private readonly GpuBuffer?[] _palettes = new GpuBuffer?[Slots];
    private SkinnedMeshGpu?[] _queue = new SkinnedMeshGpu?[16];
    private int _queueCount;
    private bool _disposed;

    public MeshSkinner(IVulkanContext ctx)
    {
        _ctx = ctx;
        // Built by build/Shaders.targets (no reflection file): the layout as Skin.vk.comp.slang declares it.
        _shader = new ComputeShader("Shaders/Skinning/Skin.vk.comp.spv", new ComputeShaderLayout(
            [new ComputeBufferSlot("sourceVertices", 0, ReadOnly: true), new ComputeBufferSlot("palette", 1, ReadOnly: true),
             new ComputeBufferSlot("skinnedVertices", 2, ReadOnly: false)], PushSize, (int)GroupSize, 1, 1), "skinning");
        _kernel = _shader.Kernel(ctx);
    }

    /// <summary>Instances skinned by the last <see cref="Dispatch"/> (diagnostics, tests).</summary>
    public int LastDispatchCount { get; private set; }

    /// <summary>Vertices skinned by the last <see cref="Dispatch"/>.</summary>
    public int LastVertexCount { get; private set; }

    /// <summary>Drops the queue (a new frame's preparation starts; a skipped frame never dispatched it).</summary>
    public void BeginPreparation()
    {
        Array.Clear(_queue, 0, _queueCount);
        _queueCount = 0;
    }

    /// <summary>Queues <paramref name="skin"/> for this frame's pass (once per frame).</summary>
    public void Queue(SkinnedMeshGpu skin, ulong frame)
    {
        if (skin.QueuedFrame == frame)
            return;
        skin.QueuedFrame = frame;
        if (_queueCount == _queue.Length)
            Array.Resize(ref _queue, _queue.Length * 2);
        _queue[_queueCount++] = skin;
    }

    /// <summary>The per-instance state for a skinned node drawing <paramref name="source"/>.</summary>
    public SkinnedMeshGpu Create(MeshGpu source, int viewId)
    {
        var view = MeshGpu.CreateSkinnedView(_ctx, source, viewId);
        var skin = new SkinnedMeshGpu(source, view);
        skin.Pool = _kernel.CreatePool(Slots);
        for (var s = 0; s < Slots; s++)
            skin.Sets[s] = _kernel.AllocateSet(skin.Pool);
        view.Skin = skin;
        return skin;
    }

    /// <summary>Releases an instance's buffers and sets (deferred until frames in flight finish).</summary>
    public void Release(SkinnedMeshGpu skin)
    {
        for (var s = 0; s < Slots; s++)
        {
            skin.Outputs[s]?.Dispose();
            skin.Outputs[s] = null;
        }

        skin.LastOutput = skin.Previous = null;
        _kernel.ReleasePool(skin.Pool);
        skin.Pool = default;
        skin.View.Skin = null;
        for (var i = 0; i < _queueCount; i++)
            if (ReferenceEquals(_queue[i], skin))
                _queue[i] = null;
    }

    /// <summary>
    /// Records the frame's skinning (no render pass active; after the upload queue's copies, before anything draws a
    /// skinned instance). Call once per started frame.
    /// </summary>
    public void Dispatch(CommandBuffer cb)
    {
        LastDispatchCount = 0;
        LastVertexCount = 0;
        if (_queueCount == 0 || !_ctx.FrameStarted)
            return;

        var slot = _ctx.FrameSlot;
        var frame = _ctx.FrameNumber;
        var joints = 0;
        for (var i = 0; i < _queueCount; i++)
            if (_queue[i] is { Pose: { } pose, Source.SkinSource: not null })
                joints += pose.JointCount;

        var palette = EnsurePalette(slot, joints * 3);
        var rows = MemoryMarshal.Cast<byte, Vector4>(palette.MappedSpan);
        var vk = _ctx.Vk;

        // WAR: last frame's prepass may still read the buffers this frame writes (as its previous pose).
        ComputeBarriers.Execution(_ctx, cb, PipelineStageFlags.VertexInputBit, PipelineStageFlags.ComputeShaderBit);
        _kernel.Bind(cb);
        var row = 0u;
        for (var i = 0; i < _queueCount; i++)
        {
            if (_queue[i] is not { Pose: { } pose, Source: { SkinSource: { } source } mesh } skin)
                continue;
            var vertexCount = mesh.VertexCount;
            if (vertexCount == 0)
                continue;

            skin.PaletteBase = row;
            var matrices = pose.Palette;
            for (var j = 0; j < pose.JointCount; j++)
            {
                // The column-vector rows: the C# row-vector matrix's columns.
                ref readonly var m = ref matrices[j];
                rows[(int)row++] = new Vector4(m.M11, m.M21, m.M31, m.M41);
                rows[(int)row++] = new Vector4(m.M12, m.M22, m.M32, m.M42);
                rows[(int)row++] = new Vector4(m.M13, m.M23, m.M33, m.M43);
            }

            var output = EnsureOutput(skin, slot, vertexCount);
            WriteSet(skin, slot, source, palette, output);
            _kernel.BindSet(cb, skin.Sets[slot]);
            _kernel.Push(cb, new SkinPush((uint)vertexCount, skin.PaletteBase, (uint)pose.JointCount));
            vk.CmdDispatch(cb, ((uint)vertexCount + GroupSize - 1) / GroupSize, 1, 1);

            skin.Previous = skin.LastFrame == frame - 1 && skin.LastOutput is { } last ? last : output;
            skin.DoneFrames = skin.DoneVersion == pose.Version ? skin.DoneFrames + 1 : 1;
            skin.DoneVersion = pose.Version;
            skin.LastOutput = output;
            skin.LastFrame = frame;
            skin.View.SetSkinnedVertices(output);
            LastDispatchCount++;
            LastVertexCount += vertexCount;
        }

        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
            PipelineStageFlags.VertexInputBit, AccessFlags.VertexAttributeReadBit);
        BeginPreparation();
    }

    // This slot's palette buffer, grown (doubled) when the frame needs more rows; the old one stays valid for frames in flight.
    private GpuBuffer EnsurePalette(int slot, int rows)
    {
        var current = _palettes[slot];
        var needed = (ulong)Math.Max(rows, 1) * 16;
        if (current is not null && current.Size >= needed)
            return current;
        current?.Dispose();
        var size = Math.Max(needed, Math.Max(current?.Size * 2 ?? 0, 64 * 3 * 16 * 4));
        return _palettes[slot] = GpuBuffer.Create(_ctx, size, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
    }

    private GpuBuffer EnsureOutput(SkinnedMeshGpu skin, int slot, int vertexCount)
    {
        var size = (ulong)vertexCount * MeshVertex.Size;
        if (skin.Outputs[slot] is { } output && output.Size == size)
            return output;
        skin.Outputs[slot]?.Dispose();
        return skin.Outputs[slot] = GpuBuffer.Create(_ctx, size, BufferUsageFlags.VertexBufferBit | BufferUsageFlags.StorageBufferBit,
            GpuMemoryUsage.DeviceLocal);
    }

    private void WriteSet(SkinnedMeshGpu skin, int slot, GpuBuffer source, GpuBuffer palette, GpuBuffer output)
    {
        var key = (source.Handle.Handle, palette.Handle.Handle, output.Handle.Handle);
        if (skin.SetBuffers[slot] == key)
            return;
        skin.SetBuffers[slot] = key;
        ReadOnlySpan<VkBuffer> buffers = [source.Handle, palette.Handle, output.Handle];
        _kernel.WriteSet(skin.Sets[slot], buffers);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct SkinPush(uint vertexCount, uint paletteBase, uint jointCount)
    {
        public readonly uint VertexCount = vertexCount;
        public readonly uint PaletteBase = paletteBase;
        public readonly uint JointCount = jointCount;
        public readonly uint Pad;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        for (var s = 0; s < Slots; s++)
        {
            _palettes[s]?.Dispose();
            _palettes[s] = null;
        }

        _shader.Dispose();
    }
}
