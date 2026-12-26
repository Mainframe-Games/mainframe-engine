using Silk.NET.Vulkan;
using VkBufferHandle = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>
/// The render server's compute passes (docs/shaders/compute.md): per <see cref="ComputeStage"/>, the passes in the order
/// added, their descriptor sets per frame slot, the barriers their declared access needs, and the readback ring.
/// Main (render) thread only; steady-state frames allocate nothing.
/// </summary>
internal sealed unsafe class ComputeScheduler : IDisposable
{
    private const int Slots = IVulkanContext.MaxFramesInFlight;

    private readonly List<Entry>[] _stages = [[], []];
    private ulong _stamp;

    // Textures whose new image nothing has cleared yet, and those the stage being recorded has made writable.
    private readonly List<ComputeTexture> _uncleared = [];
    private readonly List<ComputeTexture> _writable = [];

    // Readback: requests queued this frame, then per frame slot those whose copy went into that slot's staging buffer.
    private Readback[] _queued = new Readback[8];
    private int _queuedCount;
    private readonly Readback[][] _inFlight = [new Readback[8], new Readback[8]];
    private readonly int[] _inFlightCount = new int[Slots];
    private readonly GpuBuffer?[] _staging = new GpuBuffer?[Slots];
    private bool _disposed;

    public ComputeScheduler(IVulkanContext ctx) => Context = ctx;

    public IVulkanContext Context { get; }

    /// <summary>Passes added to <paramref name="stage"/> (tests, diagnostics).</summary>
    public int Count(ComputeStage stage) => _stages[(int)stage].Count;

    /// <summary>Whether a readback is asked for or on its way: its callback is the game's, so the frame that delivers it is recorded on the main thread.</summary>
    public bool HasReadbacks => _queuedCount > 0 || _inFlightCount[0] > 0 || _inFlightCount[1] > 0;

    /// <summary>Dispatches recorded by the last frame, both stages (tests, diagnostics).</summary>
    public int LastDispatchCount { get; private set; }

    public void Add(ComputePass pass, ComputeStage stage)
    {
        ArgumentNullException.ThrowIfNull(pass);
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var list in _stages)
            foreach (var e in list)
                if (ReferenceEquals(e.Pass, pass))
                    throw new InvalidOperationException($"Compute pass '{pass.Name}' is already added.");
        var problems = pass.Problems();
        if (problems.Count > 0)
            throw new InvalidOperationException(string.Join("\n", problems));
        var entry = new Entry(pass);
        Refresh(entry);
        _stages[(int)stage].Add(entry);
    }

    public bool Remove(ComputePass pass)
    {
        foreach (var list in _stages)
            for (var i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i].Pass, pass))
                {
                    Release(list[i]);
                    list.RemoveAt(i);
                    return true;
                }

        return false;
    }

    /// <summary>
    /// Before the frame: picks up changed bindings and kernels (new buffers are created, so their uploads join this frame)
    /// and buffers disposed while bound. A pass whose setup has problems is skipped, with an error logged when it becomes
    /// invalid or changes while invalid; it is checked again every frame (any fix, push data included, takes effect).
    /// </summary>
    public void Prepare()
    {
        foreach (var list in _stages)
            foreach (var entry in list)
            {
                var pass = entry.Pass;
                var changed = entry.Version != pass.Bindings.Version || !ReferenceEquals(entry.SeenKernel, pass.Kernel);
                if (!changed && entry.Valid && !HasUnusableBuffer(entry))
                    continue;
                entry.Version = pass.Bindings.Version;
                entry.SeenKernel = pass.Kernel;
                var problems = pass.Problems();
                if (problems.Count > 0)
                {
                    if (entry.Valid || changed)
                        Log.Error($"[Compute] skipping '{pass.Name}': {string.Join(" ", problems)}");
                    entry.Valid = false;
                    continue;
                }

                Refresh(entry);
            }
    }

    private static bool HasUnusableBuffer(Entry entry)
    {
        foreach (var binding in entry.Bound)
            if (binding.IsDisposed)
                return true;
        foreach (var texture in entry.Textures)
            if (texture.IsDisposed)
                return true;
        // Disposed, or shrunk (Resize) below the dispatch's arguments.
        return entry.Pass.IndirectArgs is { } args && (args.IsDisposed || entry.Pass.IndirectOffset + 12 > args.Size);
    }

    // Resolves the pass's bindings into the kernel's slot order, creates its buffers and (for a new kernel) its sets.
    private void Refresh(Entry entry)
    {
        var shader = entry.Pass.Kernel!;
        var kernel = shader.Kernel(Context);
        entry.SeenKernel = shader;
        if (!ReferenceEquals(entry.Kernel, shader) || entry.Pool.Handle == 0)
        {
            entry.Compiled?.ReleasePool(entry.Pool);
            entry.Kernel = shader;
            entry.Compiled = kernel;
            entry.Pool = kernel.CreatePool(Slots);
            for (var s = 0; s < Slots; s++)
            {
                entry.Sets[s] = kernel.AllocateSet(entry.Pool);
                entry.SetBuffers[s] = new VkBufferHandle[shader.Layout.Buffers.Count];
                entry.SetViews[s] = new ImageView[shader.Layout.Textures.Count];
            }

            entry.Bound = new ComputeBinding[shader.Layout.Buffers.Count];
            entry.Handles = new VkBufferHandle[shader.Layout.Buffers.Count];
            entry.Textures = new ComputeTexture[shader.Layout.Textures.Count];
        }

        var slots = shader.Layout.Buffers;
        for (var i = 0; i < slots.Count; i++)
        {
            var binding = entry.Pass.Bindings[slots[i].Name];
            binding.Buffer!.Realize(this);
            entry.Bound[i] = binding;
        }

        for (var i = 0; i < entry.Textures.Length; i++)
        {
            var texture = entry.Pass.Bindings[shader.Layout.Textures[i].Name].Texture!;
            if (texture.Realize(Context))
                _uncleared.Add(texture);
            entry.Textures[i] = texture;
        }

        entry.Pass.IndirectArgs?.Realize(this);
        entry.Version = entry.Pass.Bindings.Version;
        entry.Valid = true;
    }

    /// <summary>Records <paramref name="stage"/>'s passes (no render pass active; the frame started).</summary>
    public void Record(ComputeStage stage, CommandBuffer cb)
    {
        if (stage == ComputeStage.BeforeShadows)
            LastDispatchCount = 0;
        if (_uncleared.Count > 0)
            ClearTextures(cb);
        var list = _stages[(int)stage];
        if (list.Count == 0)
            return;
        var stamp = ++_stamp;
        var vk = Context.Vk;
        var slot = Context.FrameSlot;
        var started = false;
        var wrote = false;
        foreach (var entry in list)
        {
            var pass = entry.Pass;
            if (!entry.Valid || !pass.Enabled || entry.Compiled is not { } kernel)
                continue;
            if (HasUnusableBuffer(entry))
            {
                entry.Valid = false; // disposed or shrunk since Prepare: skipped, and reported by the next Prepare
                continue;
            }

            if (pass.IndirectArgs is { Buffer: null })
                pass.IndirectArgs.Realize(this); // set after the last Prepare: created now, its uploads join the next frame
            if (!started)
            {
                ComputeBarriers.BeforeCompute(Context, cb);
                started = true;
            }

            // Hazards against earlier passes of this stage, from the declared access.
            bool readAfterWrite = false, writeAfterRead = false;
            for (var i = 0; i < entry.Bound.Length; i++)
            {
                var (buffer, access) = entry.Bound[i];
                readAfterWrite |= buffer!.WrittenStamp == stamp;
                writeAfterRead |= access == ComputeAccess.ReadWrite && buffer.ReadStamp == stamp;
            }

            foreach (var texture in entry.Textures)
                readAfterWrite |= texture.WrittenStamp == stamp;

            var indirect = pass.IndirectArgs;
            if (indirect is not null && indirect.WrittenStamp == stamp)
                ComputeBarriers.Memory(Context, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
                    PipelineStageFlags.DrawIndirectBit | PipelineStageFlags.ComputeShaderBit,
                    AccessFlags.IndirectCommandReadBit | AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
            else if (readAfterWrite)
                ComputeBarriers.ComputeToCompute(Context, cb);
            else if (writeAfterRead)
                ComputeBarriers.Execution(Context, cb, PipelineStageFlags.ComputeShaderBit, PipelineStageFlags.ComputeShaderBit);

            for (var i = 0; i < entry.Bound.Length; i++)
            {
                var (buffer, access) = entry.Bound[i];
                entry.Handles[i] = buffer!.Buffer!.Handle;
                if (access == ComputeAccess.ReadWrite)
                {
                    buffer.WrittenStamp = stamp;
                    wrote = true;
                }
                else
                {
                    buffer.ReadStamp = stamp;
                }
            }

            foreach (var texture in entry.Textures)
            {
                texture.WrittenStamp = stamp;
                wrote = true;
                if (texture.Writable)
                    continue;
                // Waits for whatever sampled it before: last frame's draws, this frame's earlier passes.
                ComputeBarriers.Layout(Context, cb, texture.Image!, ImageLayout.ShaderReadOnlyOptimal, ImageLayout.General,
                    PipelineStageFlags.AllCommandsBit, AccessFlags.ShaderWriteBit,
                    PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderReadBit | AccessFlags.ShaderWriteBit);
                texture.Writable = true;
                _writable.Add(texture);
            }

            if (indirect is not null)
                indirect.ReadStamp = stamp;

            using var zone = Context.GpuProfiler.Zone(cb, pass.Marker);
            var set = entry.Sets[slot];
            if (!SameHandles(entry.Handles, entry.SetBuffers[slot]))
            {
                kernel.WriteSet(set, entry.Handles);
                entry.Handles.CopyTo(entry.SetBuffers[slot], 0);
            }

            var views = entry.SetViews[slot];
            var viewsChanged = false;
            for (var i = 0; i < views.Length; i++)
            {
                var view = entry.Textures[i].Image!.View;
                viewsChanged |= views[i].Handle != view.Handle;
                views[i] = view;
            }

            if (viewsChanged)
                kernel.WriteTextures(set, views);

            kernel.Bind(cb);
            if (entry.Bound.Length > 0 || entry.Textures.Length > 0)
                kernel.BindSet(cb, set);
            if (kernel.PushSize > 0)
                fixed (byte* p = pass.PushData)
                    kernel.Push(cb, p, kernel.PushSize);
            if (indirect is not null)
                vk.CmdDispatchIndirect(cb, indirect.Buffer!.Handle, pass.IndirectOffset);
            else
                vk.CmdDispatch(cb, pass.Groups.X, pass.Groups.Y, pass.Groups.Z);
            LastDispatchCount++;
        }

        if (wrote)
            ComputeBarriers.AfterCompute(Context, cb);
        foreach (var texture in _writable)
        {
            texture.Writable = false;
            ComputeBarriers.Layout(Context, cb, texture.Image!, ImageLayout.General, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit, PipelineStageFlags.AllCommandsBit, AccessFlags.ShaderReadBit);
        }

        _writable.Clear();
    }

    // New images hold nothing: zero them, so a material that samples one before any pass ran reads defined values.
    private void ClearTextures(CommandBuffer cb)
    {
        foreach (var texture in _uncleared)
        {
            if (texture.Image is not { } image)
                continue; // disposed since
            ComputeBarriers.Layout(Context, cb, image, ImageLayout.Undefined, ImageLayout.TransferDstOptimal,
                PipelineStageFlags.TopOfPipeBit, 0, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit);
            var zero = default(ClearColorValue);
            var range = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, image.MipLevels, 0, image.ArrayLayers);
            Context.Vk.CmdClearColorImage(cb, image.Handle, ImageLayout.TransferDstOptimal, &zero, 1, &range);
            ComputeBarriers.Layout(Context, cb, image, ImageLayout.TransferDstOptimal, ImageLayout.ShaderReadOnlyOptimal,
                PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.AllCommandsBit, AccessFlags.ShaderReadBit);
        }

        _uncleared.Clear();
    }

    public void QueueReadback(GpuStorageBuffer buffer, ulong offset, ulong length, Delegate callback)
    {
        RenderLane.Join();
        if (_queuedCount == _queued.Length)
            Array.Resize(ref _queued, _queued.Length * 2);
        _queued[_queuedCount++] = new Readback(buffer, offset, length, 0, callback);
    }

    /// <summary>
    /// After the frame's last compute stage: copies every queued readback into this frame slot's staging buffer. Their
    /// callbacks run when the slot comes round again (<see cref="DeliverReadbacks"/>).
    /// </summary>
    public void RecordReadbacks(CommandBuffer cb)
    {
        if (_queuedCount == 0)
            return;
        var slot = Context.FrameSlot;
        ulong total = 0;
        for (var i = 0; i < _queuedCount; i++)
        {
            _queued[i].StagingOffset = total;
            total += (_queued[i].Length + 15) & ~15ul;
        }

        var staging = _staging[slot];
        if (staging is null || staging.Size < total)
        {
            staging?.Dispose();
            var size = Math.Max(total, Math.Max(staging?.Size * 2 ?? 0, 4096));
            staging = _staging[slot] = GpuBuffer.Create(Context, size, BufferUsageFlags.TransferDstBit, GpuMemoryUsage.Readback);
        }

        // A compute write not yet made visible to copies (a stage with no writing pass this frame needs none).
        ComputeBarriers.Memory(Context, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
            PipelineStageFlags.TransferBit, AccessFlags.TransferReadBit);
        ref var inFlight = ref _inFlight[slot];
        var count = _inFlightCount[slot];
        for (var i = 0; i < _queuedCount; i++)
        {
            var r = _queued[i];
            _queued[i] = default;
            if (r.Buffer.IsDisposed || r.Buffer.Buffer is not { } source || r.Offset + r.Length > r.Buffer.Size)
                continue; // disposed, or shrunk past the range since the request
            var region = new BufferCopy { SrcOffset = r.Offset, DstOffset = r.StagingOffset, Size = r.Length };
            Context.Vk.CmdCopyBuffer(cb, source.Handle, staging.Handle, 1, &region);
            if (count == inFlight.Length)
                Array.Resize(ref inFlight, inFlight.Length * 2);
            inFlight[count++] = r;
        }

        _inFlightCount[slot] = count;
        _queuedCount = 0;
        ComputeBarriers.Memory(Context, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit,
            PipelineStageFlags.HostBit, AccessFlags.HostReadBit);
    }

    /// <summary>
    /// Once this frame slot's fence is waited (the frame started): calls back the readbacks copied
    /// <see cref="IVulkanContext.MaxFramesInFlight"/> frames ago, skipping disposed buffers.
    /// </summary>
    public void DeliverReadbacks()
    {
        var slot = Context.FrameSlot;
        var count = _inFlightCount[slot];
        if (count == 0)
            return;
        _inFlightCount[slot] = 0;
        var list = _inFlight[slot];
        var staging = _staging[slot]!;
        for (var i = 0; i < count; i++)
        {
            var r = list[i];
            list[i] = default;
            if (!r.Buffer.IsDisposed)
                r.Buffer.Deliver(staging.MappedSpan.Slice((int)r.StagingOffset, (int)r.Length), r.Callback);
        }
    }

    private static bool SameHandles(VkBufferHandle[] a, VkBufferHandle[] b)
    {
        for (var i = 0; i < a.Length; i++)
            if (a[i].Handle != b[i].Handle)
                return false;
        return true;
    }

    private static void Release(Entry entry)
    {
        entry.Compiled?.ReleasePool(entry.Pool);
        entry.Pool = default;
        entry.Valid = false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var list in _stages)
        {
            foreach (var entry in list)
                Release(entry);
            list.Clear();
        }

        for (var s = 0; s < Slots; s++)
        {
            _staging[s]?.Dispose();
            _staging[s] = null;
        }
    }

    private sealed class Entry(ComputePass pass)
    {
        public readonly ComputePass Pass = pass;
        public ComputeShader? Kernel; // the kernel the sets were made for
        public ComputeShader? SeenKernel; // the pass's kernel when last checked
        public ComputeKernel? Compiled;
        public DescriptorPool Pool;
        public readonly DescriptorSet[] Sets = new DescriptorSet[Slots];
        public readonly VkBufferHandle[][] SetBuffers = new VkBufferHandle[Slots][];
        public ComputeBinding[] Bound = [];
        public VkBufferHandle[] Handles = [];
        public ComputeTexture[] Textures = [];
        public readonly ImageView[][] SetViews = new ImageView[Slots][];
        public int Version = -1;
        public bool Valid;
    }

    private record struct Readback(GpuStorageBuffer Buffer, ulong Offset, ulong Length, ulong StagingOffset, Delegate Callback);
}
