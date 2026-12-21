using System.Runtime.CompilerServices;

namespace MainframeEngine.Tests.Rendering;

/// <summary>
/// <see cref="GpuInstanceSource"/>'s checks without a GPU (docs/shaders/compute.md#gpu-instance-sources): the instance
/// lists are vertex buffers, the count index is inside the count buffer, the level is not negative; and
/// <see cref="MeshInstanceData"/> keeps the 84-byte layout kernels write.
/// </summary>
public sealed class GpuInstanceSourceTests
{
    private static GpuStorageBuffer<MeshInstanceData> List(GpuBufferUsage usage = GpuBufferUsage.Vertex) => new(10, usage);

    [Fact]
    public void ASourceOverAVertexListAndACountHasItsDefaults()
    {
        var source = new GpuInstanceSource(List(), new GpuStorageBuffer<uint>(3), countIndex: 2);

        Assert.Equal(2, source.CountIndex);
        Assert.Equal(0, source.Lod);
        Assert.True(source.Bounds.IsEmpty);
        Assert.Null(source.PreviousInstances);
    }

    [Fact]
    public void InstanceListsMustBeVertexBuffers()
    {
        Assert.Throws<ArgumentException>(() => new GpuInstanceSource(List(GpuBufferUsage.Storage), new GpuStorageBuffer<uint>(1)));
        var source = new GpuInstanceSource(List(), new GpuStorageBuffer<uint>(1));
        Assert.Throws<ArgumentException>(() => source.PreviousInstances = List(GpuBufferUsage.Indirect));
        source.PreviousInstances = List(GpuBufferUsage.Vertex | GpuBufferUsage.Indirect);
        Assert.NotNull(source.PreviousInstances);
    }

    [Fact]
    public void TheCountIndexIsInsideTheCountBuffer()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GpuInstanceSource(List(), new GpuStorageBuffer<uint>(3), 3));
        Assert.Throws<ArgumentOutOfRangeException>(() => new GpuInstanceSource(List(), new GpuStorageBuffer<uint>(3), -1));
    }

    [Fact]
    public void TheLevelIsNotNegative()
    {
        var source = new GpuInstanceSource(List(), new GpuStorageBuffer<uint>(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => source.Lod = -1);
        source.Lod = 2;
        Assert.Equal(2, source.Lod);
    }

    [Fact]
    public void MeshInstanceDataIsTwentyOneWords() =>
        Assert.Equal(MeshInstanceData.Size, Unsafe.SizeOf<MeshInstanceData>());
}
