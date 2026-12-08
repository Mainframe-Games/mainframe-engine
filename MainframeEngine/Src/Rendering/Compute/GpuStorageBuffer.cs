using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>What else a <see cref="GpuStorageBuffer{T}"/> is used as, besides a compute pass's storage buffer.</summary>
[Flags]
public enum GpuBufferUsage
{
    /// <summary>A storage buffer only (every storage buffer can also be copied from and to, for readback and uploads).</summary>
    Storage = 0,

    /// <summary>Also a vertex or instance buffer.</summary>
    Vertex = 1,

    /// <summary>Also indirect draw or dispatch arguments.</summary>
    Indirect = 2,
}

/// <summary>How a <see cref="ComputePass"/> uses a buffer; the engine derives the barriers from it (docs/design/compute.md).</summary>
public enum ComputeAccess : byte
{
    Read,
    ReadWrite,
}

/// <summary>A buffer bound to a <see cref="ComputePass"/> slot with its declared access.</summary>
public readonly record struct ComputeBinding(GpuStorageBuffer Buffer, ComputeAccess Access);

/// <summary>Receives a <see cref="GpuStorageBuffer{T}.ReadbackAsync"/>; <paramref name="data"/> is valid only during the call.</summary>
public delegate void ReadbackCallback<T>(ReadOnlySpan<T> data) where T : unmanaged;

/// <summary>
/// GPU memory for compute passes (docs/design/compute.md): device-local, from the engine's allocator, freed through the
/// deletion queue. The Vulkan buffer is created when a pass using it is added to the render server (or the frame after
/// it is bound); <see cref="GpuStorageBuffer{T}.SetData"/> before then is kept and uploaded at creation.
/// </summary>
public abstract class GpuStorageBuffer : IDisposable
{
    private byte[]? _pending;
    private ulong _pendingOffset;

    private protected GpuStorageBuffer(ulong size, GpuBufferUsage usage)
    {
        if (size == 0)
            throw new ArgumentOutOfRangeException(nameof(size), "A storage buffer holds at least one element.");
        Size = size;
        Usage = usage;
    }

    /// <summary>Size in bytes.</summary>
    public ulong Size { get; }

    public GpuBufferUsage Usage { get; }

    public bool IsDisposed { get; private set; }

    /// <summary>The Vulkan buffer once created (engine use: phase 2's instance sources, the skinner).</summary>
    internal GpuBuffer? Buffer { get; private set; }

    internal ComputeScheduler? Scheduler { get; private set; }

    // Barrier bookkeeping for the stage being recorded (ComputeScheduler): the stamp of the stage in which a pass last
    // wrote or read this buffer.
    internal ulong WrittenStamp;
    internal ulong ReadStamp;

    /// <summary>This buffer bound for reading.</summary>
    public ComputeBinding Read() => new(this, ComputeAccess.Read);

    /// <summary>This buffer bound for reading and writing.</summary>
    public ComputeBinding ReadWrite() => new(this, ComputeAccess.ReadWrite);

    /// <summary>Creates the Vulkan buffer on <paramref name="scheduler"/>'s device (once) and uploads data set before it.</summary>
    internal void Realize(ComputeScheduler scheduler)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (Buffer is not null)
            return;
        var flags = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
        if (Usage.HasFlag(GpuBufferUsage.Vertex))
            flags |= BufferUsageFlags.VertexBufferBit;
        if (Usage.HasFlag(GpuBufferUsage.Indirect))
            flags |= BufferUsageFlags.IndirectBufferBit;
        Scheduler = scheduler;
        Buffer = GpuBuffer.Create(scheduler.Context, Size, flags, GpuMemoryUsage.DeviceLocal);
        if (_pending is { } pending)
        {
            Buffer.Upload(pending, _pendingOffset);
            _pending = null;
        }
    }

    private protected void SetBytes(ReadOnlySpan<byte> data, ulong offset)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (offset + (ulong)data.Length > Size)
            throw new ArgumentOutOfRangeException(nameof(data), $"{data.Length} bytes at {offset} do not fit a {Size}-byte buffer.");
        if (Buffer is { } buffer)
        {
            buffer.Upload(data, offset);
            return;
        }

        // Before creation: keep one range (a whole-buffer fill is the usual case; later calls replace it).
        _pending = data.ToArray();
        _pendingOffset = offset;
    }

    /// <summary>Hands a completed readback's bytes to its callback (typed by the subclass).</summary>
    internal abstract void Deliver(ReadOnlySpan<byte> bytes, Delegate callback);

    /// <summary>Frees the buffer once frames in flight are done with it; pending readbacks are dropped.</summary>
    public void Dispose()
    {
        if (IsDisposed)
            return;
        IsDisposed = true;
        Buffer?.Dispose();
        Buffer = null;
        _pending = null;
        GC.SuppressFinalize(this);
    }
}

/// <summary>A <see cref="GpuStorageBuffer"/> of <see cref="Count"/> <typeparamref name="T"/> (std430 layout: match the kernel's struct).</summary>
public sealed class GpuStorageBuffer<T> : GpuStorageBuffer where T : unmanaged
{
    public GpuStorageBuffer(int count, GpuBufferUsage usage = GpuBufferUsage.Storage)
        : base(checked((ulong)count * (ulong)Unsafe.SizeOf<T>()), usage)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        Count = count;
    }

    /// <summary>Elements.</summary>
    public int Count { get; }

    /// <summary>Uploads <paramref name="data"/> at element <paramref name="start"/> (through the upload queue, before this frame's passes).</summary>
    public void SetData(ReadOnlySpan<T> data, int start = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        SetBytes(MemoryMarshal.AsBytes(data), (ulong)start * (ulong)Unsafe.SizeOf<T>());
    }

    /// <summary>
    /// Copies elements [<paramref name="start"/>, <paramref name="start"/> + <paramref name="count"/>) after this frame's
    /// compute passes and calls <paramref name="callback"/> on the main thread <see cref="IVulkanContext.MaxFramesInFlight"/>
    /// frames later, with a span valid only during the call. Not called if the buffer is disposed first. Allocates nothing
    /// once warm (a cached delegate).
    /// </summary>
    /// <exception cref="InvalidOperationException">The buffer is not yet bound to a pass the render server has added.</exception>
    public void ReadbackAsync(int start, int count, ReadbackCallback<T> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (start < 0 || count <= 0 || start + count > Count)
            throw new ArgumentOutOfRangeException(nameof(count), $"[{start}, {start + count}) is outside the buffer's {Count} elements.");
        if (Scheduler is not { } scheduler)
            throw new InvalidOperationException("Read back a buffer once a pass using it has been added to the render server.");
        var size = (ulong)Unsafe.SizeOf<T>();
        scheduler.QueueReadback(this, (ulong)start * size, (ulong)count * size, callback);
    }

    internal override void Deliver(ReadOnlySpan<byte> bytes, Delegate callback) =>
        ((ReadbackCallback<T>)callback)(MemoryMarshal.Cast<byte, T>(bytes));
}
