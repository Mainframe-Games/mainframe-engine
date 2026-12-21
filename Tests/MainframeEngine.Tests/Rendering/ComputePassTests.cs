using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.Tests.Rendering;

/// <summary>
/// <see cref="ComputePass"/>'s setup checks without a GPU (docs/shaders/compute.md): every kernel slot bound by name, no
/// unknown names, push data of the kernel's size and at most 128 bytes, and no <see cref="ComputeAccess.Read"/> binding on
/// a slot the kernel can write.
/// </summary>
public sealed class ComputePassTests
{
    [StructLayout(LayoutKind.Sequential)]
    private record struct Push(uint Count, uint Seed);

    [StructLayout(LayoutKind.Sequential, Size = 132)]
    private struct TooBig;

    private static ComputeShader Kernel() => new("double.comp.slang.spv",
        new ComputeShaderLayout([new ComputeBufferSlot("input", 0, ReadOnly: true), new ComputeBufferSlot("output", 1, ReadOnly: false)], 8, 64, 1, 1),
        "double.comp.slang");

    private static ComputePass Pass(ComputeAccess outputAccess = ComputeAccess.ReadWrite)
    {
        var pass = new ComputePass("double") { Kernel = Kernel() };
        pass.Bindings["input"] = new GpuStorageBuffer<uint>(16).Read();
        pass.Bindings["output"] = new ComputeBinding(new GpuStorageBuffer<uint>(16), outputAccess);
        pass.SetPushData(new Push(16, 1));
        return pass;
    }

    [Fact]
    public void APassSetUpAsTheKernelDeclaresHasNoProblems() => Assert.Empty(Pass().Problems());

    [Fact]
    public void ComputePassReadOnlyWriteIsReported()
    {
        var problem = Assert.Single(Pass(ComputeAccess.Read).Problems());
        Assert.Contains("'output' is bound Read", problem, StringComparison.Ordinal);

        // The other way round is fine: a read-only slot bound ReadWrite only costs a barrier.
        var pass = Pass();
        pass.Bindings["input"] = new GpuStorageBuffer<uint>(16).ReadWrite();
        Assert.Empty(pass.Problems());
    }

    [Fact]
    public void ComputePassRejectsUnknownBinding()
    {
        var pass = Pass();
        pass.Bindings["inptu"] = new GpuStorageBuffer<uint>(16).Read();
        Assert.Contains(pass.Problems(), p => p.Contains("'inptu' is not a buffer of double.comp.slang", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputePassReportsMissingBinding()
    {
        var pass = Pass();
        Assert.True(pass.Bindings.Remove("output"));
        Assert.Contains(pass.Problems(), p => p.Contains("'output' has no binding", StringComparison.Ordinal));
        Assert.Contains(new ComputePass("empty").Problems(), p => p.Contains("no kernel", StringComparison.Ordinal));
    }

    [Fact]
    public void ComputePassRejectsOversizedPushData()
    {
        var pass = Pass();
        Assert.Throws<ArgumentException>(() => pass.SetPushData(default(TooBig)));
        pass.SetPushData(1u); // 4 bytes, the kernel's block is 8
        Assert.Contains(pass.Problems(), p => p.Contains("push data is 4 bytes", StringComparison.Ordinal));
    }

    [Fact]
    public void ABindingToADisposedBufferIsReported()
    {
        var pass = Pass();
        pass.Bindings["input"].Buffer.Dispose();
        Assert.Contains(pass.Problems(), p => p.Contains("disposed buffer", StringComparison.Ordinal));
    }

    [Fact]
    public void ChangingBindingsBumpsTheirVersionAndDispatchArgumentsAreChecked()
    {
        var pass = Pass();
        var version = pass.Bindings.Version;
        pass.Bindings["output"] = new GpuStorageBuffer<uint>(32).ReadWrite();
        Assert.True(pass.Bindings.Version > version);

        Assert.Throws<ArgumentOutOfRangeException>(() => pass.Dispatch(0));
        Assert.Throws<ArgumentException>(() => pass.DispatchIndirect(new GpuStorageBuffer<uint>(3)));
        var args = new GpuStorageBuffer<uint>(3, GpuBufferUsage.Indirect);
        Assert.Throws<ArgumentOutOfRangeException>(() => pass.DispatchIndirect(args, 4));
        pass.DispatchIndirect(args);
        Assert.Same(args, pass.IndirectArgs);
        pass.Dispatch(2);
        Assert.Null(pass.IndirectArgs);
        Assert.Equal((2u, 1u, 1u), pass.Groups);
    }

    [Fact]
    public void ReadbackBeforeTheBufferIsCreatedIsRefused()
    {
        var buffer = new GpuStorageBuffer<uint>(4);
        Assert.Throws<InvalidOperationException>(() => buffer.ReadbackAsync(0, 4, _ => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.ReadbackAsync(2, 4, _ => { }));
    }

    [Fact]
    public void ResizeBeforeTheBufferIsCreatedChangesItsSize()
    {
        var buffer = new GpuStorageBuffer<Vector4>(4);
        buffer.SetData([Vector4.One, Vector4.One, Vector4.One, Vector4.One]);
        buffer.Resize(10);
        Assert.Equal(10, buffer.Count);
        Assert.Equal(160ul, buffer.Size);
        buffer.Resize(2); // the pending data past the end is cut, not refused
        Assert.Equal(32ul, buffer.Size);
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.Resize(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => buffer.SetData([Vector4.One, Vector4.One, Vector4.One]));
        buffer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => buffer.Resize(4));
    }

    [Fact]
    public void CopyToChecksItsRangesAndNeedsACreatedSource()
    {
        var source = new GpuStorageBuffer<uint>(8);
        var destination = new GpuStorageBuffer<uint>(4);
        Assert.Throws<ArgumentOutOfRangeException>(() => source.CopyTo(destination, 6, 0, 4)); // past the source
        Assert.Throws<ArgumentOutOfRangeException>(() => source.CopyTo(destination, 0, 2, 4)); // past the destination
        Assert.Throws<ArgumentOutOfRangeException>(() => source.CopyTo(destination, 0, 0, 0));
        Assert.Throws<ArgumentException>(() => source.CopyTo(source, 0, 2, 4)); // overlapping itself
        Assert.Throws<InvalidOperationException>(() => source.CopyTo(destination, 0, 0, 4));
        destination.Dispose();
        Assert.Throws<ObjectDisposedException>(() => source.CopyTo(destination, 0, 0, 4));
    }

    [Fact]
    public void IndirectArgumentsShrunkPastTheOffsetAreReported()
    {
        var pass = Pass();
        var args = new GpuStorageBuffer<uint>(6, GpuBufferUsage.Indirect);
        pass.DispatchIndirect(args, 12);
        Assert.Empty(pass.Problems());
        args.Resize(3);
        Assert.Contains("do not fit", Assert.Single(pass.Problems()), StringComparison.Ordinal);
    }
}
