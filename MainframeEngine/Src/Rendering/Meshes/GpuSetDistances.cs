using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>How near the instances of a set are that a view shows, which is what texture requests need (ADR 0302).</summary>
/// <param name="Set">The set. It may have been released since.</param>
/// <param name="Distance">The nearest one's distance, as <see cref="TextureMipRequest.LookaheadDistance"/> has it.</param>
/// <param name="ScaledDistance">The least distance over scale, or 1 over scale in an orthographic view: where a texel covers the most pixels.</param>
internal readonly record struct GpuSetDistance(RenderSet Set, float Distance, float ScaledDistance);

/// <summary>
/// Reads back how near the instances of each set are that a <see cref="GpuCull"/> sees, a few frames later
/// (docs/rendering/gpu-scene.md#texture-streaming).
/// </summary>
/// <param name="ctx">The renderer.</param>
/// <remarks>Render thread only. Allocation-free once its arrays and buffers have grown.</remarks>
internal sealed unsafe class GpuSetDistances(IVulkanContext ctx) : IDisposable
{
    private const int Slots = IVulkanContext.MaxFramesInFlight;

    /// <summary>What was measured this many frames ago tells nothing about the view any more.</summary>
    private const ulong Expires = Slots + 2;

    // SceneCull.vk.comp's: the bits of two floats, all set when no instance was seen.
    [StructLayout(LayoutKind.Sequential)]
    private readonly struct Measured
    {
        public readonly uint Distance, ScaledDistance;
    }

    private struct Asked
    {
        public RenderSet[] Sets;
        public int Count;
        public ulong Frame;
        public GpuBuffer? Readback;
    }

    private RenderSet[] _asked = new RenderSet[16];
    private int _askedCount;
    private readonly Asked[] _slots = new Asked[Slots];
    private GpuSetDistance[] _latest = new GpuSetDistance[16];
    private int _latestCount;
    private ulong _latestFrame;
    private int _places;

    /// <summary>Where the kernel writes, by the set's place. Valid from <see cref="Begin"/> on.</summary>
    public GpuBuffer? Buffer { get; private set; }

    /// <summary>The newest answers: for the sets a view of a few frames ago showed instances of.</summary>
    public ReadOnlySpan<GpuSetDistance> Latest => ctx.FrameNumber - _latestFrame <= Expires ? _latest.AsSpan(0, _latestCount) : default;

    /// <summary>Forgets what was asked for the next recording.</summary>
    public void Clear() => _askedCount = 0;

    /// <summary>Asks for a set of the view that is recorded next.</summary>
    public void Ask(RenderSet set)
    {
        if (_askedCount == _asked.Length)
            Array.Resize(ref _asked, _asked.Length * 2);
        _asked[_askedCount++] = set;
    }

    /// <summary>
    /// Takes the answers of the frame that used this slot last, which is done, and makes the buffer large enough for <paramref name="places"/> sets.
    /// </summary>
    public void Begin(int places)
    {
        Take(ref _slots[ctx.FrameSlot]);
        _places = places;
        var size = (ulong)places * (ulong)sizeof(Measured);
        if (Buffer is null || Buffer.Size < size)
        {
            Buffer?.Dispose();
            Buffer = GpuBuffer.Create(ctx, Math.Max(size + size / 2, 256),
                BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferSrcBit | BufferUsageFlags.TransferDstBit, GpuMemoryUsage.DeviceLocal);
        }
    }

    /// <summary>Empties the buffer. A barrier from transfers to compute has to follow.</summary>
    public void Fill(CommandBuffer cb) => ctx.Vk.CmdFillBuffer(cb, Buffer!.Handle, 0, (ulong)_places * (ulong)sizeof(Measured), uint.MaxValue);

    /// <summary>Copies the answers back. The kernel's writes are visible to transfers.</summary>
    public void End(CommandBuffer cb)
    {
        ref var slot = ref _slots[ctx.FrameSlot];
        if (slot.Readback is null || slot.Readback.Size < Buffer!.Size)
        {
            slot.Readback?.Dispose();
            slot.Readback = GpuBuffer.Create(ctx, Buffer!.Size, BufferUsageFlags.TransferDstBit, GpuMemoryUsage.Readback);
        }

        var region = new BufferCopy { Size = (ulong)_places * (ulong)sizeof(Measured) };
        ctx.Vk.CmdCopyBuffer(cb, Buffer.Handle, slot.Readback.Handle, 1, &region);
        ComputeBarriers.Memory(ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
        (slot.Sets, _asked) = (_asked, slot.Sets ?? new RenderSet[_asked.Length]);
        slot.Count = _askedCount;
        slot.Frame = ctx.FrameNumber;
        _askedCount = 0;
    }

    private void Take(ref Asked slot)
    {
        if (slot.Count == 0)
            return;
        if (_latest.Length < slot.Count)
            Array.Resize(ref _latest, slot.Sets.Length);
        var measured = (Measured*)slot.Readback!.MappedPointer;
        _latestCount = 0;
        _latestFrame = slot.Frame;
        foreach (var set in slot.Sets.AsSpan(0, slot.Count))
        {
            var at = measured[set.Slot];
            if (at.Distance != uint.MaxValue)
                _latest[_latestCount++] = new GpuSetDistance(set, BitConverter.UInt32BitsToSingle(at.Distance), BitConverter.UInt32BitsToSingle(at.ScaledDistance));
        }

        Array.Clear(slot.Sets, 0, slot.Count);
        slot.Count = 0;
    }

    public void Dispose()
    {
        Buffer?.Dispose();
        foreach (ref var slot in _slots.AsSpan())
            slot.Readback?.Dispose();
    }
}
