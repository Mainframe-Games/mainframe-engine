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

/// <summary>How a <see cref="ComputePass"/> uses a buffer or texture; the engine derives the barriers from it (docs/shaders/compute.md).</summary>
public enum ComputeAccess : byte
{
    Read,
    ReadWrite,
}

/// <summary>
/// A buffer or a <see cref="ComputeTexture"/> bound to a <see cref="ComputePass"/> slot with its declared access: exactly one
/// of <see cref="Buffer"/> and <see cref="Texture"/> is set.
/// </summary>
public readonly record struct ComputeBinding(GpuStorageBuffer? Buffer, ComputeAccess Access)
{
    /// <summary>The texture bound (<see cref="ComputeTexture.ReadWrite"/>), or null for a buffer.</summary>
    public ComputeTexture? Texture { get; init; }

    internal bool IsDisposed => Buffer?.IsDisposed ?? Texture?.IsDisposed ?? false;
}

/// <summary>Receives a <see cref="GpuStorageBuffer{T}.ReadbackAsync"/>; <paramref name="data"/> is valid only during the call.</summary>
public delegate void ReadbackCallback<T>(ReadOnlySpan<T> data) where T : unmanaged;

/// <summary>
/// GPU memory for compute passes (docs/shaders/compute.md): device-local, from the engine's allocator, freed through the
/// deletion queue. The Vulkan buffer is created when a pass using it is added to the render server (or the frame after
/// it is bound); <see cref="GpuStorageBuffer{T}.SetData"/> before then is kept and uploaded at creation.
/// <see cref="GpuStorageBuffer{T}.Resize"/> replaces the Vulkan buffer, keeping its contents on the GPU; the passes and
/// instance sources that hold this object use the new one from the next frame.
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
    public ulong Size { get; private set; }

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
        Scheduler = scheduler;
        Buffer = Create(scheduler.Context, Size);
        if (_pending is { } pending)
        {
            Buffer.Upload(pending, _pendingOffset);
            _pending = null;
        }
    }

    private GpuBuffer Create(IVulkanContext ctx, ulong size)
    {
        var flags = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit;
        if (Usage.HasFlag(GpuBufferUsage.Vertex))
            flags |= BufferUsageFlags.VertexBufferBit;
        if (Usage.HasFlag(GpuBufferUsage.Indirect))
            flags |= BufferUsageFlags.IndirectBufferBit;
        return GpuBuffer.Create(ctx, size, flags, GpuMemoryUsage.DeviceLocal);
    }

    private protected void ResizeBytes(ulong size)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (size == Size)
            return;
        if (Buffer is { } old)
        {
            // The old buffer is released now but referenced by the copy the next frame records: the deletion queue holds
            // it for that frame too (DeletionQueue), and a call while a frame records submits the copy at once.
            var ctx = Scheduler!.Context;
            var buffer = Create(ctx, size);
            ctx.Uploads.CopyBuffer(old.Handle, 0, buffer.Handle, 0, Math.Min(Size, size));
            Buffer = buffer;
            old.Dispose();
            ctx.Uploads.FlushIfRecording();
        }
        else if (_pending is { } pending && _pendingOffset + (ulong)pending.Length > size)
        {
            _pending = _pendingOffset >= size ? null : pending[..(int)(size - _pendingOffset)];
        }

        Size = size;
    }

    private protected void CopyBytes(GpuStorageBuffer destination, ulong sourceOffset, ulong destinationOffset, ulong length)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ObjectDisposedException.ThrowIf(destination.IsDisposed, destination);
        if (ReferenceEquals(destination, this) && sourceOffset < destinationOffset + length && destinationOffset < sourceOffset + length)
            throw new ArgumentException("A copy within one buffer cannot overlap itself.", nameof(destination));
        if (Scheduler is not { } scheduler)
            throw new InvalidOperationException("Copy from a buffer once a pass using it has been added to the render server.");
        destination.Realize(scheduler);
        if (!ReferenceEquals(destination.Scheduler, scheduler))
            throw new InvalidOperationException("The destination buffer belongs to another render server.");
        scheduler.Context.Uploads.CopyBuffer(Buffer!.Handle, sourceOffset, destination.Buffer!.Handle, destinationOffset, length);
        scheduler.Context.Uploads.FlushIfRecording();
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
    public int Count { get; private set; }

    /// <summary>
    /// Makes the buffer <paramref name="count"/> elements long, keeping the first min(<see cref="Count"/>,
    /// <paramref name="count"/>) on the GPU: a new Vulkan buffer, a GPU copy recorded at the start of the next frame
    /// (before its compute passes, in call order with <see cref="SetData"/>), the old buffer freed once frames in flight are
    /// done with it. Passes and <see cref="GpuInstanceSource"/>s holding this object use the new buffer from the next
    /// frame; elements past the old count are undefined until written. Readbacks queued past a shrunk end are dropped.
    /// Call it from game logic, not while a frame records (the copy would then run before that frame's passes).
    /// </summary>
    public void Resize(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ResizeBytes(checked((ulong)count * (ulong)Unsafe.SizeOf<T>()));
        Count = count;
    }

    /// <summary>
    /// Copies elements [<paramref name="sourceStart"/>, <paramref name="sourceStart"/> + <paramref name="count"/>) into
    /// <paramref name="destination"/> at <paramref name="destinationStart"/> on the GPU, at the start of the next frame
    /// (before its compute passes, in call order with <see cref="SetData"/> and <see cref="Resize"/>): for example last
    /// frame's instances into <see cref="GpuInstanceSource.PreviousInstances"/> before the pass writes this frame's.
    /// Allocates nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">This buffer is not yet bound to a pass the render server has added.</exception>
    public void CopyTo(GpuStorageBuffer<T> destination, int sourceStart, int destinationStart, int count)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (sourceStart < 0 || count <= 0 || (long)sourceStart + count > Count)
            throw new ArgumentOutOfRangeException(nameof(count), $"[{sourceStart}, {(long)sourceStart + count}) is outside the source's {Count} elements.");
        if (destinationStart < 0 || (long)destinationStart + count > destination.Count)
            throw new ArgumentOutOfRangeException(nameof(destinationStart),
                $"[{destinationStart}, {(long)destinationStart + count}) is outside the destination's {destination.Count} elements.");
        var size = (ulong)Unsafe.SizeOf<T>();
        CopyBytes(destination, (ulong)sourceStart * size, (ulong)destinationStart * size, (ulong)count * size);
    }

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
