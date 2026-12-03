using System.Buffers;
using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// spike/crowd-1m: a <see cref="MultiMesh"/>'s GPU-written instances. <see cref="Instances"/> holds
/// <see cref="MeshInstanceData"/> (usage Vertex | Storage); <see cref="Args"/> holds a <c>VkDrawIndexedIndirectCommand</c>
/// at <see cref="ArgsOffset"/> (usage Indirect | Storage, host-visible): the compute pass writes its instanceCount, the
/// renderer writes the rest from the surface it draws. The owner keeps both alive and synchronises its writes with the
/// draws (compute → vertex input and draw indirect). One level of detail per multimesh: give each level its own mesh.
/// </summary>
internal sealed class MultiMeshGpuSource
{
    public required GpuBuffer Instances { get; init; }
    public required GpuBuffer Args { get; init; }
    public uint ArgsOffset { get; init; }

    /// <summary>World bounds of everything it may draw (CPU frustum and shadow culling).</summary>
    public Aabb Bounds { get; set; }
}

/// <summary>
/// The persistent instance buffer of one <see cref="MultiMeshInstance3D"/>: a device-local buffer of
/// <see cref="MeshInstanceData"/> in world space (instance transform × node transform, the node's object id), drawn
/// with the regular instanced pipelines. It holds every instance; the draw takes the first
/// <see cref="MultiMesh.DrawnInstanceCount"/>. Rebuilt only when the multimesh's content (mesh, count, transforms), the
/// node's transform or the mesh bounds change; a <see cref="MultiMesh.VisibleInstanceCount"/> change only updates
/// <see cref="Count"/> and the bounds (0 B), and a steady frame costs one comparison. A rebuild creates a new buffer and
/// retires the old one through the deletion queue, so frames in flight keep reading theirs.
/// </summary>
internal sealed class MultiMeshGpu
{
    private readonly IVulkanContext _ctx;
    private MultiMesh? _source;
    private int _version = -1;
    private int _contentVersion = -1;
    private int _uploaded;
    private Matrix4x4 _model;
    private Aabb _meshBounds = Aabb.Empty;
    private uint _objectId;

    public MultiMeshGpu(IVulkanContext ctx)
    {
        _ctx = ctx;
    }

    /// <summary>The instances (binding 1), or null when nothing is drawn.</summary>
    public GpuBuffer? Instances { get; private set; }

    /// <summary>Instances in <see cref="Instances"/>.</summary>
    public uint Count { get; private set; }

    /// <summary>The indirect arguments when the instances come from a <see cref="MultiMeshGpuSource"/>, else null.</summary>
    public GpuBuffer? Indirect { get; private set; }

    public uint IndirectOffset { get; private set; }

    /// <summary>World bounds of every drawn instance.</summary>
    public Aabb WorldBounds { get; private set; } = Aabb.Empty;

    /// <summary>Uploads the instances if anything they depend on changed. Returns false when there is nothing to draw.</summary>
    public bool Update(MultiMesh multimesh, in Matrix4x4 model, in Aabb meshBounds, uint objectId)
    {
        if (multimesh.GpuSource is { } gpu)
        {
            if (!ReferenceEquals(Instances, gpu.Instances))
            {
                Invalidate();
                Instances = gpu.Instances;
                Indirect = gpu.Args;
                IndirectOffset = gpu.ArgsOffset;
            }

            Count = 1; // the GPU decides; draws read the count from Indirect
            WorldBounds = gpu.Bounds;
            return true;
        }

        if (ReferenceEquals(multimesh, _source) && multimesh.ContentVersion == _contentVersion && model == _model &&
            meshBounds == _meshBounds && objectId == _objectId)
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

        _source = multimesh;
        _version = multimesh.Version;
        _contentVersion = multimesh.ContentVersion;
        _model = model;
        _meshBounds = meshBounds;
        _objectId = objectId;
        Release();

        var count = multimesh.InstanceCount;
        WorldBounds = multimesh.GetAabb().Transform(model);
        if (count == 0)
            return false;

        var transforms = multimesh.Transforms;
        var custom = multimesh.UseCustomData ? multimesh.CustomData : null;
        var data = ArrayPool<MeshInstanceData>.Shared.Rent(count);
        try
        {
            // INSTANCE_ID (the index) and INSTANCE_CUSTOM for spatial shaders (ADR 0205).
            for (var i = 0; i < count; i++)
                data[i] = new MeshInstanceData(transforms[i].ToMatrix4x4() * model, objectId,
                    custom is not null && i < custom.Length ? custom[i] : Vector4.Zero, (uint)i);
            Instances = GpuBuffer.CreateStatic<MeshInstanceData>(_ctx, data.AsSpan(0, count), BufferUsageFlags.VertexBufferBit);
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
        if (Indirect is null)
            Instances?.Dispose(); // a GPU source's buffers belong to its owner
        Instances = null;
        Indirect = null;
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
