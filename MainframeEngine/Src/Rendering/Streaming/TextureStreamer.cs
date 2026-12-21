using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>Where one layer of a streamed image reads its levels: a KTX2 file (from a level offset), or one repeated block.</summary>
internal sealed class StreamedLayerSource
{
    /// <summary>The open file; null for a solid layer.</summary>
    public ContentFileHandle? File;

    /// <summary>The file's level byte ranges, level 0 first (each holds every layer of the file).</summary>
    public (long Offset, long Length)[] FileLevels = [];

    /// <summary>The file's level for image level l is l + <see cref="Skip"/> (a layer source larger than the array).</summary>
    public int Skip;

    /// <summary>The layer within the file's levels.</summary>
    public int FileLayer;

    /// <summary>A solid layer: one block (or texel) of the image's format, repeated.</summary>
    public byte[]? Solid;

    /// <summary>Owns <see cref="File"/> (several layers may share one file and one handle).</summary>
    public bool OwnsFile;
}

/// <summary>One image of a streamed entry: a <see cref="GpuTexture"/> whose <see cref="GpuImage"/> shell is replaced on every swap.</summary>
internal sealed class StreamedImage
{
    public GpuTexture Texture = null!;
    public Format Format;
    public int Width, Height, Layers;
    public ImageViewType ViewType;
    public StreamedLayerSource[] Sources = [];

    // The next image while a swap is under way.
    public Image NextImage;
    public GpuAllocation NextAllocation;
    public ImageView NextView;
    public GpuImageDesc NextDesc;

    /// <summary>Bytes of every layer of level <paramref name="level"/> (of the full chain).</summary>
    public ulong LevelBytes(int level)
    {
        var (w, h) = MipChain.LevelSize(Width, Height, level);
        return FormatInfo.LevelBytes(Format, (uint)w, (uint)h) * (ulong)Layers;
    }
}

/// <summary>
/// A streamed texture or a terrain's layer arrays (streamed as one, ADR 0302 phase 3): its images, its owner and the state
/// of a swap under way. <see cref="StreamedResidency.Resident"/> is every image's top level.
/// </summary>
internal sealed class StreamedEntry : StreamedResidency
{
    public StreamedImage[] Images = [];

    /// <summary>The owner: a material texture, or a splat material's arrays.</summary>
    public TextureGpu? Texture;
    public TerrainSplatArrays? Terrain;

    public string Name = "";

    /// <summary>No swap starts before this frame (the entry registered or swapped this frame: its image is not final yet).</summary>
    public ulong ReadyFrame;

    /// <summary>Unregistered: reads under way are dropped when they complete.</summary>
    public bool Freed;

    /// <summary>A read failed: the entry stays where it is.</summary>
    public bool Broken;

    // A gain's read cursor (image, layer, block row of the new level) and the reads not uploaded yet.
    public int CursorImage, CursorLayer;
    public uint CursorRow;
    public bool CursorDone;
    public int ReadsInFlight;
}

/// <summary>The figures of texture streaming (<see cref="RenderServer.TextureStreamingStats"/>, ADR 0302).</summary>
/// <param name="BudgetBytes">The budget (<see cref="RenderServer.TextureBudgetMB"/>).</param>
/// <param name="ResidentBytes">Streamed plus unstreamed bytes resident now.</param>
/// <param name="StreamedBytes">Resident bytes of streamed textures and terrain arrays.</param>
/// <param name="UnstreamedBytes">Textures resident whole (PNG sources, code textures, streaming off for them).</param>
/// <param name="InFlightBytes">Images being built by swaps under way.</param>
/// <param name="PendingReads">Level reads scheduled or waiting for their upload.</param>
/// <param name="BudgetBias">Levels every request is made coarser by to fit the budget.</param>
/// <param name="OverBudget">The wanted levels do not fit.</param>
/// <param name="StreamedTextures">Streamed entries (a terrain's arrays count as one).</param>
public readonly record struct TextureStreamingStats(ulong BudgetBytes, ulong ResidentBytes, ulong StreamedBytes, ulong UnstreamedBytes,
    ulong InFlightBytes, int PendingReads, int BudgetBias, bool OverBudget, int StreamedTextures);

/// <summary>
/// Texture streaming phase 2 (ADR 0302, docs/rendering/texture-streaming.md): keeps every streamed entry's resident levels
/// where <see cref="TextureResidencyPlanner"/> says. Once a frame, after the views are prepared (<see cref="Update"/>):
/// lands last frame's level reads (uploads from the staging buffer), plans, starts swaps (a new image with the kept
/// levels copied from the old one on the GPU; a drop lands at once), and schedules this frame's reads on
/// <see cref="Jobs"/> straight into the persistently mapped staging buffer (≤ 4 MiB a read, 16 MiB a frame). A swap
/// replaces the image inside the entry's <see cref="GpuImage"/> shell and bumps the owner's generation, so material sets
/// rewrite; nothing managed is allocated.
/// </summary>
internal sealed unsafe class TextureStreamer : IDisposable
{
    /// <summary>The staging buffer the reads land in.</summary>
    public const ulong StagingBytes = 64ul << 20;

    /// <summary>The largest single read (a job chunk).</summary>
    public const ulong ReadBytes = 4ul << 20;

    /// <summary>Read bytes started per frame.</summary>
    public const ulong ReadBytesPerFrame = TextureResidencyPlanner.UploadBytesPerFrame;

    private const int MaxReadsPerFrame = (int)(ReadBytesPerFrame / (64ul << 10)) + 8;

    private readonly IVulkanContext _ctx;
    private readonly List<StreamedEntry> _entries = new(64);
    private readonly TextureResidencyPlanner _planner = new();
    private readonly Queue<(ulong Frame, ulong Bytes)> _pendingFree = new(32);
    private readonly ReadJob _job;
    private readonly ReadRequest[] _reads = new ReadRequest[MaxReadsPerFrame];
    private StagingRing? _ring;
    private GpuBuffer? _staging;
    private int _readCount;
    private JobHandle _readHandle;
    private ulong _pendingFreeBytes;
    private bool _disposed;

    private struct ReadRequest
    {
        public StreamedEntry Entry;
        public StreamedLayerSource Source;
        public long FileOffset;
        public ulong Staging;
        public uint Bytes;
        public int Image, Layer;
        public uint Width, Y, Rows;
        public bool Failed;
    }

    public TextureStreamer(IVulkanContext ctx)
    {
        _ctx = ctx;
        _job = new ReadJob(this);
    }

    /// <summary>Whether new textures stream (and every entry follows its requests under the budget); off: entries fill in.</summary>
    public bool Enabled { get; set; }

    /// <summary>The budget in bytes.</summary>
    public ulong BudgetBytes { get; set; } = 1024ul << 20;

    /// <summary>The last frame's figures.</summary>
    public TextureStreamingStats Stats { get; private set; }

    /// <summary>The streamed entries (tests, the Textures panel).</summary>
    public IReadOnlyList<StreamedEntry> Entries => _entries;

    /// <summary>The planner (tests).</summary>
    internal TextureResidencyPlanner Planner => _planner;

    /// <summary>Starts streaming <paramref name="entry"/> (its images hold levels <see cref="StreamedResidency.Resident"/> and coarser).</summary>
    public void Register(StreamedEntry entry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var frame = _ctx.FrameStarted ? _ctx.FrameNumber : _ctx.FrameNumber + 1; // the frame being prepared
        entry.Freed = false;
        entry.InFlight = false;
        entry.Target = entry.Resident;
        entry.ReadyFrame = frame + 1;
        entry.BytesFrom = new ulong[entry.Levels + 1];
        for (var l = entry.Levels - 1; l >= 0; l--)
        {
            ulong bytes = 0;
            foreach (var image in entry.Images)
                bytes += image.LevelBytes(l);
            entry.BytesFrom[l] = entry.BytesFrom[l + 1] + bytes;
        }

        _entries.Add(entry);
    }

    /// <summary>Stops streaming <paramref name="entry"/>: its swap under way is dropped and its files closed; its images stay its owner's.</summary>
    public void Unregister(StreamedEntry entry)
    {
        if (entry.Freed)
            return;
        entry.Freed = true;
        _entries.Remove(entry);
        if (entry.ReadsInFlight > 0)
            _readHandle.Complete(); // the workers may be reading its files; LandReads skips the freed entry's pieces
        if (entry.InFlight)
            DropNextImages(entry);
        entry.InFlight = false;
        foreach (var image in entry.Images)
            foreach (var source in image.Sources)
                if (source.OwnsFile)
                    source.File?.Dispose();
    }

    /// <summary>
    /// One frame of streaming (end of <c>PrepareFrame</c>, before the frame records): lands reads, plans against
    /// <paramref name="unstreamedBytes"/>, starts swaps, schedules reads. <paramref name="frame"/> is the plain frame count.
    /// </summary>
    public void Update(ulong frame, ulong unstreamedBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        LandReads(frame);
        var deletions = _ctx.Deletions;
        _ring?.Release(deletions.CompletedFrame);
        while (_pendingFree.TryPeek(out var freed) && freed.Frame <= deletions.CompletedFrame)
        {
            _pendingFree.Dequeue();
            _pendingFreeBytes -= freed.Bytes;
        }

        ulong inFlight = 0, streamed = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            TakeRequest(e, frame);
            if (e.InFlight)
                inFlight += e.ImageBytes(e.Target);
            streamed += e.ImageBytes(e.Resident);
        }

        // Unready entries (registered or swapped this frame) count as in flight for the planner: their image is not final.
        for (var i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (!e.InFlight && (e.ReadyFrame > frame || e.Broken))
            {
                e.InFlight = true;
                e.Target = e.Resident;
            }
        }

        _planner.Plan(_entries, frame, Enabled ? BudgetBytes : ulong.MaxValue / 4, unstreamedBytes, inFlight, _pendingFreeBytes);

        for (var i = 0; i < _entries.Count; i++)
        {
            var e = _entries[i];
            if (e.InFlight && e.Target == e.Resident && !HasNextImage(e))
            {
                e.InFlight = false; // only held back for the plan
                continue;
            }

            if (e.InFlight)
                continue;
            if (e.Target > e.Resident)
                Drop(e, frame);
            else if (e.Target < e.Resident)
                StartGain(e);
        }

        ScheduleReads(frame);
        inFlight = 0;
        streamed = 0;
        foreach (var e in _entries)
        {
            if (e.InFlight)
                inFlight += e.ImageBytes(e.Target);
            streamed += e.ImageBytes(e.Resident);
        }

        Stats = new TextureStreamingStats(BudgetBytes, streamed + unstreamedBytes, streamed, unstreamedBytes, inFlight, PendingReads(),
            _planner.BudgetBias, Enabled && _planner.OverBudget, _entries.Count);
    }

    // This frame's request of an entry: its texture's, or the finest recent layer request of its terrain arrays.
    private void TakeRequest(StreamedEntry e, ulong frame)
    {
        if (!Enabled)
        {
            (e.Requested, e.RequestFrame) = (0, frame); // streaming off: every entry fills in, one level a swap
            return;
        }

        if (e.Texture is { } texture)
        {
            (e.Requested, e.RequestFrame) = texture.RequestFrame == 0 ? (-1, 0ul) : (texture.RequestedLevel, texture.RequestFrame >> 16);
            return;
        }

        if (e.Terrain is not { } arrays)
            return;
        var finest = -1;
        ulong latest = 0;
        for (var layer = 0; layer < arrays.LayerRequestFrames.Length; layer++)
        {
            var at = arrays.LayerRequestFrames[layer] >> 16;
            if (at == 0 || frame - at > TextureResidencyPlanner.EvictAfterFrames)
                continue;
            if (finest < 0 || arrays.LayerRequests[layer] < finest)
                finest = arrays.LayerRequests[layer];
            latest = Math.Max(latest, at);
        }

        (e.Requested, e.RequestFrame) = (finest, latest);
    }

    private static bool HasNextImage(StreamedEntry e) => e.Images.Length > 0 && e.Images[0].NextImage.Handle != 0;

    // A drop: every image gets a new one without its finest level, copied on the GPU, and lands now.
    private void Drop(StreamedEntry e, ulong frame)
    {
        var uploads = _ctx.Uploads;
        foreach (var image in e.Images)
        {
            CreateNext(image, e.Target, e.Levels);
            var old = image.Texture.Image;
            uploads.BeginStreamedImage(old.Handle, image.NextImage, image.Format, old.Width, old.Height, old.ArrayLayers, 1, 0,
                old.MipLevels - 1, image.NextDesc.MipLevels);
            uploads.FinishStreamedImage(image.NextImage, image.NextDesc.MipLevels, image.NextDesc.ArrayLayers);
        }

        Commit(e, frame);
    }

    // A gain: every image gets a new one with one more level; the kept levels are copied now, the new one is read in pieces.
    private void StartGain(StreamedEntry e)
    {
        var uploads = _ctx.Uploads;
        foreach (var image in e.Images)
        {
            CreateNext(image, e.Target, e.Levels);
            var old = image.Texture.Image;
            uploads.BeginStreamedImage(old.Handle, image.NextImage, image.Format, old.Width, old.Height, old.ArrayLayers, 0, 1,
                old.MipLevels, image.NextDesc.MipLevels);
        }

        e.InFlight = true;
        (e.CursorImage, e.CursorLayer, e.CursorRow, e.CursorDone, e.ReadsInFlight) = (0, 0, 0, false, 0);
    }

    private void CreateNext(StreamedImage image, int top, int levels)
    {
        var (w, h) = MipChain.LevelSize(image.Width, image.Height, top);
        image.NextDesc = new GpuImageDesc((uint)w, (uint)h, image.Format,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit | ImageUsageFlags.TransferSrcBit)
        {
            ArrayLayers = (uint)image.Layers,
            MipLevels = (uint)(levels - top),
            ViewType = image.ViewType,
        };
        (image.NextImage, image.NextAllocation, image.NextView) = GpuImage.CreateParts(_ctx, image.NextDesc);
    }

    // The new images replace the old ones (which wait for the frames in flight); the owner's materials rewrite their sets.
    private void Commit(StreamedEntry e, ulong frame)
    {
        ulong old = e.ImageBytes(e.Resident);
        foreach (var image in e.Images)
        {
            image.Texture.Image.Replace(image.NextDesc, image.NextImage, image.NextAllocation, image.NextView);
            (image.NextImage, image.NextAllocation, image.NextView) = (default, default, default);
        }

        _pendingFree.Enqueue((_ctx.Deletions.CurrentFrame + 1, old));
        _pendingFreeBytes += old;
        e.Resident = e.Target;
        e.InFlight = false;
        e.ReadyFrame = frame + 1;
        if (e.Texture is { } texture)
            texture.BumpGeneration();
        else if (e.Terrain is { } arrays)
            arrays.BumpGenerations();
    }

    private void DropNextImages(StreamedEntry e)
    {
        foreach (var image in e.Images)
        {
            if (image.NextImage.Handle == 0)
                continue;
            GpuImage.DestroyParts(_ctx, image.NextImage, image.NextAllocation, image.NextView);
            (image.NextImage, image.NextAllocation, image.NextView) = (default, default, default);
        }
    }

    // ── Reads ────────────────────────────────────────────────────────────────────

    private void ScheduleReads(ulong frame)
    {
        _readCount = 0;
        ulong started = 0;
        var tag = _ctx.Deletions.CurrentFrame + 2; // read now, uploaded by the next frame's commands
        foreach (var e in _entries)
        {
            if (!e.InFlight || e.CursorDone || e.Broken)
                continue;
            while (!e.CursorDone && started < ReadBytesPerFrame && _readCount < _reads.Length)
            {
                var image = e.Images[e.CursorImage];
                var level = e.Target;
                var (w, h) = MipChain.LevelSize(image.Width, image.Height, level);
                var compressed = FormatInfo.IsCompressed(image.Format);
                var unit = compressed ? 4u : 1u;
                var rowBytes = FormatInfo.LevelBytes(image.Format, (uint)w, unit);
                var units = ((uint)h + unit - 1) / unit;
                var count = (uint)Math.Clamp(ReadBytes / rowBytes, 1, units - e.CursorRow);
                var bytes = count * rowBytes;
                _ring ??= new StagingRing(StagingBytes);
                _staging ??= GpuBuffer.Create(_ctx, StagingBytes, BufferUsageFlags.TransferSrcBit, GpuMemoryUsage.Staging);
                if (!_ring.TryAllocate(bytes, 16, tag, out var offset))
                    goto done;
                var source = image.Sources[e.CursorLayer];
                var layerBytes = FormatInfo.LevelBytes(image.Format, (uint)w, (uint)h);
                var fileOffset = source.File is null ? 0
                    : source.FileLevels[level + source.Skip].Offset + (long)((ulong)source.FileLayer * layerBytes) + (long)(e.CursorRow * rowBytes);
                var y = e.CursorRow * unit;
                _reads[_readCount++] = new ReadRequest
                {
                    Entry = e,
                    Source = source,
                    FileOffset = fileOffset,
                    Staging = offset,
                    Bytes = (uint)bytes,
                    Image = e.CursorImage,
                    Layer = e.CursorLayer,
                    Width = (uint)w,
                    Y = y,
                    Rows = Math.Min(count * unit, (uint)h - y),
                };
                e.ReadsInFlight++;
                started += bytes;
                e.CursorRow += count;
                if (e.CursorRow < units)
                    continue;
                e.CursorRow = 0;
                if (++e.CursorLayer < image.Layers)
                    continue;
                e.CursorLayer = 0;
                if (++e.CursorImage == e.Images.Length)
                    e.CursorDone = true;
            }
        }

    done:
        if (_readCount > 0)
            _readHandle = Jobs.Schedule(_readCount, _job, default, StreamingMarkers.Read);
    }

    // Last frame's reads: upload each piece from the staging buffer; a gain whose pieces are all in lands.
    private void LandReads(ulong frame)
    {
        if (_readCount == 0)
            return;
        _readHandle.Complete();
        var uploads = _ctx.Uploads;
        for (var i = 0; i < _readCount; i++)
        {
            ref var read = ref _reads[i];
            var e = read.Entry;
            read.Entry = null!;
            read.Source = null!;
            if (e.Freed)
                continue;
            e.ReadsInFlight--;
            if (read.Failed)
            {
                if (!e.Broken)
                    Log.Error($"[Texture] Streaming {e.Name} failed to read a level: it stays at {e.Resident}.");
                e.Broken = true;
                continue;
            }

            if (e.Broken)
                continue;
            var image = e.Images[read.Image];
            uploads.UploadStreamedRows(_staging!.Handle, read.Staging, image.NextImage, 0, (uint)read.Layer, read.Width, read.Y, read.Rows);
        }

        _readCount = 0;
        foreach (var e in _entries)
        {
            if (e.Broken && e.InFlight && e.ReadsInFlight == 0 && HasNextImage(e))
            {
                DropNextImages(e);
                e.Target = e.Resident;
                continue;
            }

            if (!e.InFlight || !e.CursorDone || e.ReadsInFlight > 0 || !HasNextImage(e))
                continue;
            foreach (var image in e.Images)
                uploads.FinishStreamedImage(image.NextImage, image.NextDesc.MipLevels, image.NextDesc.ArrayLayers);
            Commit(e, frame);
        }
    }

    private int PendingReads()
    {
        var pending = _readCount;
        foreach (var e in _entries)
            if (e.InFlight && !e.CursorDone)
                pending++;
        return pending;
    }

    private void ExecuteRead(int index)
    {
        ref var read = ref _reads[index];
        var span = new Span<byte>((void*)(_staging!.MappedPointer + (nint)read.Staging), (int)read.Bytes);
        try
        {
            if (read.Source.Solid is { } block)
            {
                for (var at = 0; at < span.Length; at += block.Length)
                    block.CopyTo(span[at..]);
            }
            else
            {
                read.Source.File!.Read(read.FileOffset, span);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or UnauthorizedAccessException)
        {
            read.Failed = true;
        }
    }

    private sealed class ReadJob(TextureStreamer streamer) : IJobChunk
    {
        public void Execute(int chunk, int thread) => streamer.ExecuteRead(chunk);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _readHandle.Complete();
        _readCount = 0;
        foreach (var e in _entries.ToArray())
            Unregister(e);
        _staging?.Dispose();
        _staging = null;
        _disposed = true;
    }
}

/// <summary>Profiler markers of texture streaming.</summary>
internal static class StreamingMarkers
{
    public static readonly ProfilerMarker Read = new("Texture streaming: read", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
}
