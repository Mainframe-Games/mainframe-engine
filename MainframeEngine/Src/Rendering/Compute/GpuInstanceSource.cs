namespace MainframeEngine;

/// <summary>
/// Instances a compute pass writes on the GPU, drawn by a <see cref="MultiMesh"/> through <see cref="MultiMesh.GpuInstances"/>
/// instead of its transforms (docs/shaders/compute.md#gpu-instance-sources): the first <c>Counts[CountIndex]</c> entries of
/// <see cref="Instances"/>, with one indirect draw per surface, in the colour, depth prepass, object-id and shadow passes.
/// </summary>
/// <remarks>
/// Write the list and the count in a <see cref="ComputeStage.BeforeShadows"/> pass: the engine copies the count into its
/// draw arguments right after that stage. The count is the kernel's own (an append counter): reset it each frame before
/// appending, and keep it at most <c>Instances.Count</c>. Instances are in world space (the node's transform does not
/// apply), wherever the camera is, and carry the node's <see cref="GeometryInstance3D.ObjectId"/> for picking. The buffers belong to the caller.
/// </remarks>
public sealed class GpuInstanceSource
{
    /// <param name="instances">The list (created with <see cref="GpuBufferUsage.Vertex"/>).</param>
    /// <param name="counts">Holds the instance count at <paramref name="countIndex"/>.</param>
    /// <param name="countIndex">The element of <paramref name="counts"/> that is the count.</param>
    public GpuInstanceSource(GpuStorageBuffer<MeshInstanceData> instances, GpuStorageBuffer<uint> counts, int countIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(instances);
        ArgumentNullException.ThrowIfNull(counts);
        RequireVertex(instances, nameof(instances));
        ArgumentOutOfRangeException.ThrowIfNegative(countIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(countIndex, counts.Count);
        Instances = instances;
        Counts = counts;
        CountIndex = countIndex;
    }

    /// <summary>The instances the kernel writes.</summary>
    public GpuStorageBuffer<MeshInstanceData> Instances { get; }

    /// <summary>The buffer holding the instance count.</summary>
    public GpuStorageBuffer<uint> Counts { get; }

    /// <summary>The element of <see cref="Counts"/> that is the instance count.</summary>
    public int CountIndex { get; }

    /// <summary>
    /// World bounds of every instance it may draw: the CPU culls the whole source against the camera and shadow frustums
    /// with them (and picks nothing else from them). <see cref="Aabb.Empty"/> (the default) draws nothing.
    /// </summary>
    public Aabb Bounds { get; set; } = Aabb.Empty;

    /// <summary>The mesh level every surface draws at (0 = full detail; clamped to each surface's levels): one source per level.</summary>
    public int Lod
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>
    /// Last frame's instances at the same indices (created with <see cref="GpuBufferUsage.Vertex"/>), for the motion vectors
    /// TAA and the velocity view read; null (the default) gives the instances zero velocity.
    /// </summary>
    public GpuStorageBuffer<MeshInstanceData>? PreviousInstances
    {
        get;
        set
        {
            if (value is not null)
                RequireVertex(value, nameof(value));
            field = value;
        }
    }

    private static void RequireVertex(GpuStorageBuffer buffer, string name)
    {
        if (!buffer.Usage.HasFlag(GpuBufferUsage.Vertex))
            throw new ArgumentException("A GPU instance list is a vertex buffer: create it with GpuBufferUsage.Vertex.", name);
    }
}
