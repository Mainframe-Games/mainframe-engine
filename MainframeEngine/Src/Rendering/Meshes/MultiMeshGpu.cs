using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The persistent instance buffer of one <see cref="Ecs.MultiMeshInstance"/>: a device-local buffer of
/// <see cref="MeshInstanceData"/> in world space (instance transform × the entity's, its object id), drawn
/// with the regular instanced pipelines. It holds every instance; the draw takes the first
/// <see cref="MultiMesh.DrawnInstanceCount"/>. Rebuilt only when the multimesh's content (mesh, count, transforms), the
/// entity's transform or the mesh bounds change; a <see cref="MultiMesh.VisibleInstanceCount"/> change only updates
/// <see cref="Count"/> and the bounds (0 B), and a steady frame costs one comparison. A rebuild with the instance count
/// unchanged rewrites the buffer through the upload queue (0 B: the copy is recorded after earlier frames' reads);
/// otherwise it creates a new buffer and retires the old one through the deletion queue.
/// With a <see cref="MultiMesh.GpuInstances"/> source it draws the source's buffers instead, with one indirect command
/// per surface that it owns (<see cref="Indirect"/>; docs/shaders/compute.md#gpu-instance-sources).
/// With <see cref="MultiMesh.KeepPreviousTransforms"/> a rebuild in consecutive frames writes the other buffer of a pair
/// and keeps last frame's as <see cref="PreviousInstances"/>, so moving instances write their own motion (Unreal's
/// per-instance previous transforms).
/// </summary>
internal sealed unsafe class MultiMeshGpu
{
    /// <summary>Bytes of one <c>VkDrawIndexedIndirectCommand</c>.</summary>
    public const int ArgsStride = 20;

    private IVulkanContext _ctx = null!; // from Attach on
    private GpuBuffer? _first = GpuBuffer.Reserve(); // the object of the first instance buffer, made with this one: the first draw allocates nothing
    private MultiMesh? _source;
    private int _version = -1;
    private int _contentVersion = -1;
    private int _uploaded;
    private Vector3 _origin; // the instances are relative to it
    private Matrix4x4 _model;
    private Aabb _meshBounds = Aabb.Empty;
    private uint _objectId;
    private GpuBuffer? _spare; // KeepPreviousTransforms: the pair's other buffer, last frame's instances after a move
    private ulong _frame; // the last frame Update ran in

    // A GPU instance source: its buffers as of the last update (still valid this frame if the caller disposes them),
    // the mesh and level its commands draw, and the commands' index ranges as last written.
    private GpuInstanceSource? _gpu;
    private GpuBuffer? _counts;
    private uint _countIndex;
    private MeshGpu? _mesh;
    private int _lod;
    private uint[] _written = [];
    private bool _argsWritten;

    // The source's lists relative to the render origin, while there is one (RecordRelative): what the draws bind then.
    private readonly GpuBuffer?[] _relative = new GpuBuffer?[2]; // the instances, last frame's instances
    private readonly GpuBuffer?[] _lists = new GpuBuffer?[2]; // what each is a copy of
    private DescriptorPool _relativePool;
    private readonly DescriptorSet[] _relativeSets = new DescriptorSet[2 * IVulkanContext.MaxFramesInFlight];
    private ComputeKernel? _relativeKernel;

    /// <summary>Says which device it is for, before anything else: it may have been made on a thread that loads.</summary>
    public void Attach(IVulkanContext ctx) => _ctx = ctx;

    /// <summary>The instances (binding 1), or null when nothing is drawn.</summary>
    public GpuBuffer? Instances { get; private set; }

    /// <summary>Instances in <see cref="Instances"/>.</summary>
    public uint Count { get; private set; }

    /// <summary>World bounds of every drawn instance.</summary>
    public Aabb WorldBounds { get; private set; } = Aabb.Empty;

    /// <summary>A GPU source's indirect commands (one per surface, <see cref="ArgsStride"/> apart), else null.</summary>
    public GpuBuffer? Indirect { get; private set; }

    /// <summary>
    /// Last frame's instances (binding 3): a GPU source's, or a CPU multimesh's when it moved this frame with
    /// <see cref="MultiMesh.KeepPreviousTransforms"/>; else null (the instances themselves: zero velocity).
    /// </summary>
    public GpuBuffer? PreviousInstances { get; private set; }

    /// <summary>The frame in which the renderer last listed it for <see cref="MeshRenderer.RecordIndirectArgs"/>.</summary>
    public ulong ListedFrame;

    /// <summary>The level a GPU source draws <paramref name="surface"/> at.</summary>
    public int LodOf(int surface) => Math.Min(_lod, _mesh!.Lods[surface].Length);

    /// <summary>
    /// Takes a GPU source's buffers (created on <paramref name="compute"/>'s device if no pass has yet) and sizes the
    /// commands for <paramref name="mesh"/>. Returns false when there is nothing to draw: a disposed buffer, empty bounds, a count index past the counts.
    /// </summary>
    /// <remarks>With an <paramref name="origin"/> the draws bind copies relative to it, which <see cref="RecordRelative"/> fills.</remarks>
    public bool UpdateGpu(GpuInstanceSource source, MeshGpu mesh, ComputeScheduler compute, Vector3 origin = default)
    {
        if (_gpu is null)
            Invalidate(); // the transforms' own buffer goes
        _gpu = source;
        if (source.Instances.IsDisposed || source.Counts.IsDisposed || source.PreviousInstances is { IsDisposed: true } ||
            source.Bounds.IsEmpty || source.CountIndex >= source.Counts.Count) // the counts shrunk (Resize) past the index
            return false;
        source.Instances.Realize(compute);
        source.Counts.Realize(compute);
        source.PreviousInstances?.Realize(compute);
        Instances = source.Instances.Buffer;
        PreviousInstances = source.PreviousInstances?.Buffer;
        _origin = origin;
        if (origin != Vector3.Zero)
        {
            Instances = Relative(0, Instances);
            PreviousInstances = Relative(1, PreviousInstances);
        }
        else if (_relative[0] is not null)
            ReleaseRelative();

        _counts = source.Counts.Buffer;
        _countIndex = (uint)source.CountIndex;
        _mesh = mesh;
        _lod = source.Lod;
        Count = 0; // the GPU's: draws read it from the commands
        WorldBounds = source.Bounds;
        var size = (ulong)mesh.Surfaces.Length * ArgsStride;
        if (Indirect is null || Indirect.Size != size)
        {
            Indirect?.Dispose();
            Indirect = GpuBuffer.Create(_ctx, size, BufferUsageFlags.IndirectBufferBit | BufferUsageFlags.TransferDstBit,
                GpuMemoryUsage.DeviceLocal);
            _written = new uint[mesh.Surfaces.Length * 5];
            _argsWritten = false;
        }

        return mesh.Surfaces.Length > 0;
    }

    // The copy of `list` the draws bind, as large as the list.
    private GpuBuffer? Relative(int which, GpuBuffer? list)
    {
        _lists[which] = list;
        if (list is not null && _relative[which]?.Size == list.Size)
            return _relative[which];
        _relative[which]?.Dispose();
        return _relative[which] = list is null
            ? null
            : GpuBuffer.Create(_ctx, list.Size, BufferUsageFlags.StorageBufferBit | BufferUsageFlags.VertexBufferBit, GpuMemoryUsage.DeviceLocal);
    }

    private void ReleaseRelative()
    {
        for (var i = 0; i < _relative.Length; i++)
        {
            _relative[i]?.Dispose();
            _relative[i] = _lists[i] = null;
        }

        if (_relativeKernel is not null)
            _relativeKernel.ReleasePool(_relativePool);
        _relativeKernel = null;
        _relativePool = default;
    }

    /// <summary>Whether <see cref="RecordRelative"/> has something to copy this frame.</summary>
    public bool IsRelative => _relative[0] is not null;

    /// <summary>
    /// Copies the lists the game's passes wrote, in the world's coordinates, to the ones the draws bind, relative to the render
    /// origin (docs/rendering/render-origin.md). <paramref name="kernel"/> (Mesh/InstancesRelative.vk.comp) is bound; compute work
    /// around it is ordered by the caller.
    /// </summary>
    public void RecordRelative(ComputeKernel kernel, CommandBuffer cb)
    {
        if (_relativeKernel is null)
        {
            _relativeKernel = kernel;
            _relativePool = kernel.CreatePool(_relativeSets.Length);
            for (var i = 0; i < _relativeSets.Length; i++)
                _relativeSets[i] = kernel.AllocateSet(_relativePool);
        }

        for (var which = 0; which < _relative.Length; which++)
        {
            if (_relative[which] is not { } relative || _lists[which] is not { } list)
                continue;
            var set = _relativeSets[_ctx.FrameSlot * 2 + which]; // no frame in flight reads this slot's
            kernel.WriteSet(set, [list.Handle, _counts!.Handle, relative.Handle]); // the game may have resized any of them
            var capacity = (uint)(list.Size / MeshInstanceData.Size);
            kernel.BindSet(cb, set);
            kernel.Push(cb, new RelativePush(new Vector4(_origin, 0f), capacity, _countIndex));
            var groups = (capacity + 63) / 64;
            _ctx.Vk.CmdDispatch(cb, Math.Min(groups, RelativeRow), (groups + RelativeRow - 1) / RelativeRow, 1);
        }
    }

    private const uint RelativeRow = 32768; // InstancesRelative.vk.comp's kGroupsPerRow

    /// <summary>The push block of Mesh/InstancesRelative.vk.comp.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public readonly struct RelativePush(Vector4 origin, uint capacity, uint countIndex)
    {
        public readonly Vector4 Origin = origin;
        public readonly uint Capacity = capacity;
        public readonly uint CountIndex = countIndex;
        public readonly ulong Pad;
    }

    /// <summary>
    /// Writes the commands' index ranges when they changed since last written (<c>vkCmdUpdateBuffer</c>, instance count 0;
    /// no render pass active, transfer writes ordered after earlier reads). Returns true when it wrote.
    /// </summary>
    public bool WriteArgs(IVulkanContext ctx, CommandBuffer cb)
    {
        var mesh = _mesh!;
        var surfaces = mesh.Surfaces;
        Span<uint> args = stackalloc uint[surfaces.Length * 5];
        for (var s = 0; s < surfaces.Length; s++)
        {
            var range = mesh.Range(s, LodOf(s));
            args[s * 5] = surfaces[s].IndexCount == 0 ? 0 : range.IndexCount;
            args[s * 5 + 2] = range.FirstIndex;
            args[s * 5 + 3] = (uint)range.VertexOffset;
        }

        if (_argsWritten && args.SequenceEqual(_written))
            return false;
        fixed (uint* p = args)
            ctx.Vk.CmdUpdateBuffer(cb, Indirect!.Handle, 0, (ulong)args.Length * 4, p);
        args.CopyTo(_written);
        _argsWritten = true;
        return true;
    }

    /// <summary>Copies the source's instance count into every command (after <see cref="WriteArgs"/> and a transfer barrier).</summary>
    public void CopyCount(IVulkanContext ctx, CommandBuffer cb)
    {
        var region = new BufferCopy { SrcOffset = _countIndex * 4ul, Size = 4 };
        for (var s = 0; s < _mesh!.Surfaces.Length; s++)
        {
            region.DstOffset = (ulong)s * ArgsStride + 4;
            ctx.Vk.CmdCopyBuffer(cb, _counts!.Handle, Indirect!.Handle, 1, &region);
        }
    }

    /// <summary>
    /// Uploads the instances if anything they depend on changed, in <paramref name="frame"/> (the frame being prepared).
    /// Returns false when there is nothing to draw.
    /// </summary>
    public bool Update(MultiMesh multimesh, in Matrix4x4 model, in Aabb meshBounds, uint objectId, ulong frame, Vector3 origin = default)
    {
        if (_gpu is not null)
            Invalidate(); // back from a GPU source: rebuild from the transforms
        // Last frame's instances are this frame's previous ones only if they were drawn in the frame just before: a
        // multimesh that was not updated for a while (hidden, or a skipped frame) moves without a trail (a teleport).
        var consecutive = _frame + 1 == frame;
        if (_frame != frame)
        {
            _frame = frame;
            PreviousInstances = null; // still, unless this frame moves it
        }

        if (ReferenceEquals(multimesh, _source) && multimesh.ContentVersion == _contentVersion && model == _model &&
            meshBounds == _meshBounds && objectId == _objectId && origin == _origin)
        {
            if (multimesh.Version != _version)
            {
                // Only the drawn count or the custom bounds moved: the buffer already holds every instance.
                _version = multimesh.Version;
                Count = (uint)Math.Min(multimesh.DrawnInstanceCount, _uploaded);
                WorldBounds = multimesh.GetAabb().Transform(model);
            }

            return Instances is not null && Count > 0;
        }

        // The same multimesh with as many instances: rewrite the buffer in place through the upload queue (0 B), which
        // records the copy after earlier frames' reads of it.
        var count = multimesh.InstanceCount;
        var reuse = Instances is not null && ReferenceEquals(multimesh, _source) && count == _uploaded;
        var keep = reuse && consecutive && multimesh.KeepPreviousTransforms && origin == _origin; // last frame's are relative to its origin
        _source = multimesh;
        _version = multimesh.Version;
        _contentVersion = multimesh.ContentVersion;
        _model = model;
        _origin = origin;
        _meshBounds = meshBounds;
        _objectId = objectId;
        if (!reuse)
            Release();

        WorldBounds = multimesh.GetAabb().Transform(model);
        if (count == 0)
            return false;

        var transforms = multimesh.Transforms;
        var custom = multimesh.UseCustomData ? multimesh.CustomData : null;
        var data = ArrayPool<MeshInstanceData>.Shared.Rent(count);
        try
        {
            var relative = RenderOrigin.Model(model, origin);

            // INSTANCE_ID (the index) and INSTANCE_CUSTOM for spatial shaders (ADR 0205).
            for (var i = 0; i < count; i++)
                data[i] = new MeshInstanceData(transforms[i].ToMatrix4x4() * relative, objectId,
                    custom is not null && i < custom.Length ? custom[i] : Vector4.Zero, (uint)i);
            if (keep)
            {
                // The buffer drawn last frame becomes the previous one; the pair's other one takes this frame's (the
                // upload queue records the copy after earlier frames' reads of it).
                (Instances, _spare) = (_spare, Instances);
                PreviousInstances = _spare;
                if (Instances is null)
                    Instances = GpuBuffer.CreateStatic<MeshInstanceData>(_ctx, data.AsSpan(0, count), BufferUsageFlags.VertexBufferBit);
                else
                    Instances.Upload(MemoryMarshal.AsBytes(data.AsSpan(0, count)));
            }
            else if (reuse)
                Instances!.Upload(MemoryMarshal.AsBytes(data.AsSpan(0, count)));
            else
            {
                var buffer = _first ?? GpuBuffer.Reserve();
                _first = null;
                Instances = buffer.MakeStatic<MeshInstanceData>(_ctx, data.AsSpan(0, count), BufferUsageFlags.VertexBufferBit);
            }
        }
        finally
        {
            ArrayPool<MeshInstanceData>.Shared.Return(data);
        }

        _uploaded = count;
        Count = (uint)multimesh.DrawnInstanceCount;
        return Count > 0;
    }

    /// <summary>Releases the buffer (deferred until frames in flight finish); the next <see cref="Update"/> rebuilds it.</summary>
    public void Release()
    {
        if (_gpu is null)
            Instances?.Dispose(); // a GPU source's buffers belong to its owner
        Instances = null;
        ReleaseRelative();
        _spare?.Dispose();
        _spare = null;
        Indirect?.Dispose();
        Indirect = null;
        PreviousInstances = null;
        _counts = null;
        _gpu = null;
        _mesh = null;
        Count = 0;
        _uploaded = 0;
    }

    /// <summary>Forgets the source so the next <see cref="Update"/> rebuilds.</summary>
    public void Invalidate()
    {
        Release();
        _source = null;
        _version = -1;
        _contentVersion = -1;
    }
}
