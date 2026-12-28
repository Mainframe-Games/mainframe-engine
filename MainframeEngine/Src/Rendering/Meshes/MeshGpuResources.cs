using System.Buffers;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Index range of one surface inside a <see cref="MeshGpu"/>'s shared buffers; <paramref name="HasStreams"/> when the
/// surface has its own colours or custom0 (it draws with <see cref="VertexLayoutId.MeshInstancedExt"/>).
/// </summary>
internal readonly record struct SurfaceRange(uint FirstIndex, uint IndexCount, int VertexOffset, bool HasStreams = false);

/// <summary>
/// One coarser level of a surface (G6.4, <see cref="MeshLod"/>) inside a <see cref="MeshGpu"/>: its index range (after
/// every surface's), the vertex offset of the vertices it indexes (the surface's, or its own geometry's) and its error.
/// </summary>
internal readonly record struct LodRange(SurfaceRange Range, float Error);

/// <summary>
/// A <see cref="Mesh"/> on the GPU: every surface's vertices in one device-local vertex buffer and indices in one
/// index buffer (uploaded through the upload queue), plus each surface's range. Shared by every instance of the
/// mesh (reference-counted by the looks using it); re-uploaded when <see cref="Mesh.Version"/> changes.
/// </summary>
internal sealed class MeshGpu
{
    private readonly IVulkanContext _ctx;
    private int _uploadedVersion;

    // A skinned instance's view of a shared mesh (ADR 0207): its own vertices, the source's indices and streams.
    private MeshGpu? _source;

    public MeshGpu(IVulkanContext ctx, Mesh mesh, int id)
    {
        _ctx = ctx;
        Mesh = mesh;
        Id = id;
    }

    public Mesh Mesh { get; }

    /// <summary>Dense id for draw sort keys.</summary>
    public int Id { get; }

    /// <summary>Its place in the renderer's table of meshes, reused after its release.</summary>
    public int Slot { get; init; }

    public int RefCount { get; set; }

    /// <summary>Frame of the last <see cref="Update"/> (meshes are checked once per frame).</summary>
    public ulong PreparedFrame { get; set; }

    /// <summary>Result of the last <see cref="Update"/>: there is geometry to draw.</summary>
    public bool HasGeometry { get; set; }

    public GpuBuffer? Vertices { get; private set; }
    public GpuBuffer? Indices { get; private set; }

    /// <summary>
    /// The compute pre-skinning source (<see cref="SkinVertex"/> per vertex, a storage buffer; ADR 0207): uploaded with the
    /// mesh when a surface is skinned, else null.
    /// </summary>
    public GpuBuffer? SkinSource { get; private set; }

    /// <summary>True when a surface has skinning weights (<see cref="SkinSource"/> exists).</summary>
    public bool IsSkinned => SkinSource is not null;

    /// <summary>Vertices of every surface.</summary>
    public int VertexCount => _vertexCount;

    /// <summary>For a skinned instance's view: its skinning state (the view's vertices are its frame's output).</summary>
    public SkinnedMeshGpu? Skin { get; set; }

    /// <summary>
    /// The second vertex stream (<see cref="MeshVertexExt"/>, binding 2) covering every vertex of the mesh: uploaded
    /// when a surface has colours or custom0, or on demand (<see cref="EnsureStreams"/>) for a material that reads it.
    /// </summary>
    public GpuBuffer? Streams { get; private set; }

    /// <summary>
    /// The wind stream (<see cref="MeshVertexWind"/>, binding 4; ADR 0172) covering every vertex: uploaded with
    /// <see cref="Streams"/> (zeros for surfaces without custom1/custom2: the simple wind).
    /// </summary>
    public GpuBuffer? WindStreams { get; private set; }

    private int _vertexCount;
    public SurfaceRange[] Surfaces { get; private set; } = [];

    /// <summary>Per surface: its coarser levels (G6.4; level <c>l</c> ≥ 1 is <c>Lods[s][l - 1]</c>), empty without LODs.</summary>
    public LodRange[][] Lods { get; private set; } = [];

    /// <summary>The largest level count of any surface (1 without LODs).</summary>
    public int MaxLevels { get; private set; } = 1;

    /// <summary>The index range of surface <paramref name="surface"/> at level <paramref name="lod"/> (0 = the surface).</summary>
    public SurfaceRange Range(int surface, int lod) =>
        lod == 0 ? Surfaces[surface] : Lods[surface][lod - 1].Range;
    public Aabb Bounds { get; private set; } = Aabb.Empty;

    /// <summary>
    /// Per surface: metres per UV unit in model space (<see cref="TextureMipRequest.MetresPerUv"/>; ADR 0302), the UV
    /// density texture requests use; 0 for a surface without UVs. Skinned meshes use the bind pose.
    /// </summary>
    public float[] MetresPerUv { get; private set; } = [];

    /// <summary>Bumped on every re-upload (looks refresh their per-surface materials).</summary>
    public int Generation { get; private set; }

    /// <summary>
    /// A per-instance view of <paramref name="source"/> for a skinned instance: drawn with the instance's skinned vertices
    /// (<see cref="SetSkinnedVertices"/>; the bind pose until the first dispatch) and the source's indices and streams.
    /// </summary>
    public static MeshGpu CreateSkinnedView(IVulkanContext ctx, MeshGpu source, int id)
    {
        var view = new MeshGpu(ctx, source.Mesh, id) { _source = source };
        view.SyncFromSource();
        return view;
    }

    /// <summary>A view takes the source's current buffers and ranges (after the source re-uploaded).</summary>
    public void SyncFromSource()
    {
        if (_source is not { } source)
            return;
        Vertices = source.Vertices;
        Indices = source.Indices;
        Streams = source.Streams;
        WindStreams = source.WindStreams;
        Surfaces = source.Surfaces;
        Lods = source.Lods;
        MaxLevels = source.MaxLevels;
        Bounds = source.Bounds;
        MetresPerUv = source.MetresPerUv;
        _vertexCount = source._vertexCount;
        Generation = source.Generation;
        HasGeometry = source.HasGeometry;
    }

    /// <summary>A view draws <paramref name="vertices"/> (this frame's skinned output) from now on.</summary>
    public void SetSkinnedVertices(GpuBuffer vertices) => Vertices = vertices;

    /// <summary>Uploads the mesh if it changed since the last upload. Returns false when it has nothing to draw.</summary>
    public bool Update()
    {
        if (_source is not null)
            return Vertices is not null; // a view never uploads: its source does
        var version = Mesh.Version;
        if (version == _uploadedVersion)
            return Vertices is not null;
        _uploadedVersion = version;
        Generation++;
        Release();
        try
        {
            Upload();
        }
        catch (InvalidDataException e)
        {
            Log.Error($"[Mesh] '{Mesh.ResourcePath ?? Mesh.ResourceName}' cannot be drawn: {e.Message}");
            Release();
            Surfaces = new SurfaceRange[Mesh.SurfaceCount];
            Lods = new LodRange[Mesh.SurfaceCount][];
            Array.Fill(Lods, []);
            MaxLevels = 1;
            MetresPerUv = new float[Mesh.SurfaceCount];
        }

        return Vertices is not null;
    }

    /// <summary>
    /// The buffer layout of <paramref name="mesh"/> (validating every surface): each surface's vertices and indices in
    /// order, then every surface's coarser levels (G6.4), a level with its own geometry appending its vertices too.
    /// Returns the largest level count of any surface.
    /// </summary>
    /// <param name="room">Arrays to fill, when they fit.</param>
    internal static int Layout(Mesh mesh, out SurfaceRange[] ranges, out LodRange[][] lods, out int vertexCount, out int indexCount, Room? room = null)
    {
        var surfaceCount = mesh.SurfaceCount;
        if (room?.Ranges.Length != surfaceCount)
            room = null;
        ranges = room?.Ranges ?? new SurfaceRange[surfaceCount];
        lods = room?.Lods ?? new LodRange[surfaceCount][];
        vertexCount = 0;
        indexCount = 0;
        for (var s = 0; s < surfaceCount; s++)
        {
            var surface = mesh.GetSurface(s);
            surface.Validate();
            ranges[s] = new SurfaceRange((uint)indexCount, (uint)surface.IndexCount, vertexCount, surface.HasVertexStreams);
            vertexCount += surface.VertexCount;
            indexCount += surface.IndexCount;
        }

        var maxLevels = 1;
        for (var s = 0; s < surfaceCount; s++)
        {
            var surfaceLods = mesh.GetSurface(s).Lods;
            var levels = lods[s]?.Length == surfaceLods.Length ? lods[s] : surfaceLods.Length == 0 ? [] : new LodRange[surfaceLods.Length];
            for (var l = 0; l < surfaceLods.Length; l++)
            {
                var lod = surfaceLods[l];
                var vertexOffset = ranges[s].VertexOffset;
                if (lod.Geometry is { } geometry)
                {
                    vertexOffset = vertexCount;
                    vertexCount += geometry.VertexCount;
                }

                // Drawn with the surface's pipeline: own geometry's streams are its own or the defaults.
                levels[l] = new LodRange(new SurfaceRange((uint)indexCount, (uint)lod.IndexCount, vertexOffset, ranges[s].HasStreams), lod.Error);
                indexCount += lod.IndexCount;
            }

            lods[s] = levels;
            maxLevels = Math.Max(maxLevels, levels.Length + 1);
        }

        return maxLevels;
    }

    /// <summary>The objects of an upload, made before it.</summary>
    internal sealed class Room
    {
        public readonly SurfaceRange[] Ranges;
        public readonly LodRange[][] Lods;
        public readonly float[] MetresPerUv;
        private readonly GpuBuffer?[] _buffers = [GpuBuffer.Reserve(), GpuBuffer.Reserve(), GpuBuffer.Reserve(), GpuBuffer.Reserve()]; // vertices, indices and the two streams

        public Room(Mesh mesh)
        {
            var surfaces = mesh.SurfaceCount;
            Ranges = new SurfaceRange[surfaces];
            Lods = new LodRange[surfaces][];
            MetresPerUv = new float[surfaces];
            for (var s = 0; s < surfaces; s++)
                Lods[s] = mesh.GetSurface(s).Lods.Length is > 0 and var levels ? new LodRange[levels] : [];
        }

        public GpuBuffer? TakeBuffer()
        {
            foreach (ref var buffer in _buffers.AsSpan())
            {
                if (buffer is not { } taken)
                    continue;
                buffer = null;
                return taken;
            }

            return null;
        }
    }

    private Room? _room;

    /// <summary>Makes the objects that the first upload needs, so that the frame with it allocates nothing. The GPU gets nothing.</summary>
    public void Reserve()
    {
        if (_source is null && _uploadedVersion != Mesh.Version && Vertices is null)
            _room ??= new Room(Mesh);
    }

    private GpuBuffer MakeBuffer<T>(ReadOnlySpan<T> data, BufferUsageFlags usage) where T : unmanaged =>
        (_room?.TakeBuffer() ?? GpuBuffer.Reserve()).MakeStatic(_ctx, data, usage);

    private void Upload()
    {
        var surfaceCount = Mesh.SurfaceCount;
        var room = Generation == 1 ? _room : null; // views may still have its arrays later
        var maxLevels = Layout(Mesh, out var ranges, out var lods, out var vertexCount, out var indexCount, room);
        var streams = false;
        foreach (var range in ranges)
            streams |= range.HasStreams;

        Surfaces = ranges;
        Lods = lods;
        MaxLevels = maxLevels;
        Bounds = Mesh.Bounds;
        var metresPerUv = room?.MetresPerUv.Length == surfaceCount ? room.MetresPerUv : new float[surfaceCount];
        for (var s = 0; s < surfaceCount; s++)
            metresPerUv[s] = TextureMipRequest.MetresPerUv(Mesh.GetSurface(s));
        MetresPerUv = metresPerUv;
        _vertexCount = vertexCount;
        if (vertexCount == 0 || indexCount == 0)
            return;

        var vertices = ArrayPool<MeshVertex>.Shared.Rent(vertexCount);
        var indices = ArrayPool<uint>.Shared.Rent(indexCount);
        try
        {
            for (var s = 0; s < surfaceCount; s++)
            {
                var surface = Mesh.GetSurface(s);
                var range = ranges[s];
                surface.WriteVertices(vertices.AsSpan(range.VertexOffset, surface.VertexCount));
                CopyIndices(surface.Indices, indices.AsSpan((int)range.FirstIndex, surface.IndexCount));
                for (var l = 0; l < surface.Lods.Length; l++)
                {
                    var lod = surface.Lods[l];
                    var lodRange = lods[s][l].Range;
                    if (lod.Geometry is { } geometry)
                        geometry.WriteVertices(vertices.AsSpan(lodRange.VertexOffset, geometry.VertexCount));
                    CopyIndices(lod.Geometry?.Indices ?? lod.Indices, indices.AsSpan((int)lodRange.FirstIndex, (int)lodRange.IndexCount));
                }
            }

            Vertices = MakeBuffer<MeshVertex>(vertices.AsSpan(0, vertexCount), BufferUsageFlags.VertexBufferBit);
            Indices = MakeBuffer<uint>(indices.AsSpan(0, indexCount), BufferUsageFlags.IndexBufferBit);
        }
        finally
        {
            ArrayPool<MeshVertex>.Shared.Return(vertices);
            ArrayPool<uint>.Shared.Return(indices);
        }

        if (streams)
            UploadStreams();

        var skinned = false;
        for (var s = 0; s < surfaceCount; s++)
            skinned |= Mesh.GetSurface(s).IsSkinned;
        if (skinned)
            UploadSkinSource();
    }

    private static void CopyIndices(int[] source, Span<uint> destination)
    {
        for (var i = 0; i < source.Length; i++)
            destination[i] = (uint)source[i];
    }

    private delegate void BlockWriter<T>(MeshSurface surface, Span<T> into);

    // Writes every block of the mesh's vertices: each surface's, then the LODs with their own geometry (upload time only).
    private void WriteBlocks<T>(Span<T> data, BlockWriter<T> write)
    {
        for (var s = 0; s < Surfaces.Length; s++)
        {
            var surface = Mesh.GetSurface(s);
            write(surface, data.Slice(Surfaces[s].VertexOffset, surface.VertexCount));
            var levels = Lods[s];
            for (var l = 0; l < levels.Length; l++)
                if (surface.Lods[l].Geometry is { } geometry)
                    write(geometry, data.Slice(levels[l].Range.VertexOffset, geometry.VertexCount));
        }
    }

    private void UploadSkinSource()
    {
        var data = ArrayPool<SkinVertex>.Shared.Rent(_vertexCount);
        try
        {
            WriteBlocks<SkinVertex>(data, static (surface, into) => surface.WriteSkinVertices(into));

            SkinSource = GpuBuffer.CreateStatic<SkinVertex>(_ctx, data.AsSpan(0, _vertexCount), BufferUsageFlags.StorageBufferBit);
        }
        finally
        {
            ArrayPool<SkinVertex>.Shared.Return(data);
        }
    }

    /// <summary>
    /// Makes sure <see cref="Streams"/> exists (defaults for surfaces without streams), for materials that always read
    /// it (<see cref="FoliageMaterial3D"/>). Uploads once per mesh version.
    /// </summary>
    public void EnsureStreams()
    {
        if (_source is { } source)
        {
            source.EnsureStreams();
            Streams = source.Streams;
            WindStreams = source.WindStreams;
            return;
        }

        if (Streams is null && Vertices is not null)
            UploadStreams();
    }

    private void UploadStreams()
    {
        var data = ArrayPool<MeshVertexExt>.Shared.Rent(_vertexCount);
        try
        {
            WriteBlocks<MeshVertexExt>(data, static (surface, into) => surface.WriteVertexStreams(into));

            Streams = MakeBuffer<MeshVertexExt>(data.AsSpan(0, _vertexCount), BufferUsageFlags.VertexBufferBit);
        }
        finally
        {
            ArrayPool<MeshVertexExt>.Shared.Return(data);
        }

        var wind = ArrayPool<MeshVertexWind>.Shared.Rent(_vertexCount);
        try
        {
            WriteBlocks<MeshVertexWind>(wind, static (surface, into) => surface.WriteWindStreams(into));

            WindStreams = MakeBuffer<MeshVertexWind>(wind.AsSpan(0, _vertexCount), BufferUsageFlags.VertexBufferBit);
        }
        finally
        {
            ArrayPool<MeshVertexWind>.Shared.Return(wind);
        }
    }

    /// <summary>Releases the buffers (deferred until frames in flight finish). A view only drops its references.</summary>
    public void Release()
    {
        if (_source is not null)
        {
            Vertices = Indices = Streams = WindStreams = null;
            return;
        }

        SkinSource?.Dispose();
        SkinSource = null;
        Vertices?.Dispose();
        Indices?.Dispose();
        Streams?.Dispose();
        WindStreams?.Dispose();
        Vertices = null;
        Indices = null;
        Streams = null;
        WindStreams = null;
    }
}

/// <summary>
/// A <see cref="Texture2D"/> uploaded in one colour space; shared by the materials using it. A viewport texture
/// (<see cref="Texture2D.FromViewport"/>, ADR 0216) uploads nothing: <see cref="Gpu"/> borrows the sub-viewport's colour
/// image, through an sRGB view for colour slots, and follows it across resizes; a GPU-sourced texture
/// (<see cref="Texture2D.FromGpuSource"/>, G11.5: a <see cref="Ecs.UiPanel"/>'s) borrows its source's image the same way.
/// </summary>
internal sealed class TextureGpu
{
    private readonly IVulkanContext _ctx;
    private int _uploadedVersion;
    private int _uploadedWidth, _uploadedHeight;
    private TextureSampling _uploadedSampling;
    private GpuImage? _borrowedImage;  // the sub-viewport's or GPU source's image Gpu borrows
    private Sampler _borrowedSampler;  // owned: the texture's sampling (import settings) over the image's mips
    private uint _samplerMips;

    public TextureGpu(IVulkanContext ctx, Texture2D texture, TextureColorSpace colorSpace, TextureSlot? slot = null, TextureStreamer? streamer = null)
    {
        _ctx = ctx;
        Texture = texture;
        ColorSpace = colorSpace;
        Slot = slot ?? (colorSpace == TextureColorSpace.Srgb ? TextureSlot.Albedo : TextureSlot.Data);
        Streamer = streamer;
    }

    /// <summary>The mesh renderer's streamer (ADR 0302): with streaming on, KTX2 textures upload their tail and stream.</summary>
    public TextureStreamer? Streamer { get; }

    /// <summary>The streamed entry while this texture streams (null: resident whole).</summary>
    public StreamedEntry? Streamed { get; private set; }

    /// <summary>The full chain's size and levels (a streamed texture's image may hold fewer).</summary>
    public int FullWidth, FullHeight, FullLevels;

    /// <summary>The streamer swapped the image (materials rewrite their sets).</summary>
    public void BumpGeneration() => Generation++;

    public Texture2D Texture { get; }
    public TextureColorSpace ColorSpace { get; }

    /// <summary>The slot the texture is uploaded for: with block compression it picks the format (ADR 0301).</summary>
    public TextureSlot Slot { get; }
    public int RefCount { get; set; }
    public GpuTexture? Gpu { get; private set; }

    /// <summary>Bumped on every re-upload (materials rewrite their descriptor sets).</summary>
    public int Generation { get; private set; }

    /// <summary>
    /// The finest mip level a drawn surface asked for in <see cref="RequestFrame"/> (ADR 0302: the minimum over the
    /// frame's uses), while the renderer tracks requests.
    /// </summary>
    public int RequestedLevel;

    /// <summary>The frame of <see cref="RequestedLevel"/> (0: never requested).</summary>
    public ulong RequestFrame;

    /// <summary>The name the dev overlay's Textures panel shows (the file name), made once.</summary>
    public string DisplayName => field ??= Texture.ResourcePath is { Length: > 0 } path ? Path.GetFileName(path)
        : Texture.ResourceName.Length > 0 ? Texture.ResourceName : "(texture)";

    /// <summary>Takes <paramref name="level"/> as this frame's request when it is finer than the frame's others.</summary>
    public void Request(ulong frame, int level)
    {
        if (RequestFrame != frame || level < RequestedLevel)
            RequestedLevel = level;
        RequestFrame = frame;
    }

    /// <summary>
    /// Uploads the texture if it changed (a viewport texture: rebinds when the view's image changed). Returns false when
    /// it could not be decoded (a viewport texture: the view has not drawn yet).
    /// </summary>
    public bool Update()
    {
        if (Texture.Viewport is { } viewport)
            return UpdateBorrowed(ViewportImage(viewport));
        if (Texture.GpuSource is { } source)
            return UpdateBorrowed(source());
        var version = Texture.Version;
        if (version == _uploadedVersion)
            return Gpu is not null;
        if (ImagePrefetch.Defer(Texture))
            return Gpu is not null; // a scene warming up decodes it on the pool: upload on a later frame (the fallback meanwhile)
        if (CompressedTextures.EncodeFormat(Texture, Slot, _ctx) is { } encode && ImagePrefetch.DeferEncode(Texture, Slot, encode))
            return Gpu is not null; // ADR 0301: and encodes it there too
        _uploadedVersion = version;
        // A code-created, one-level texture whose size and sampling hold (a painted terrain map, G8a): its pixels go into
        // the same image (GpuTexture.Update2D), so descriptor sets stay valid and a per-frame edit allocates nothing.
        if (Gpu is not null && Texture.CodePixels is { } code && !Texture.ImportSettings.Mipmaps &&
            code.Width == _uploadedWidth && code.Height == _uploadedHeight && Texture.ImportSettings.ToSampling() == _uploadedSampling)
        {
            Gpu.Update2D(code.Rgba);
            return true;
        }

        Generation++;
        StopStreaming();
        Gpu?.Dispose();
        Gpu = null;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var settings = Texture.ImportSettings;
            if (Streamer is { Enabled: true } && TryStream(settings))
                return true;
            if (CompressedTextures.Levels(Texture, Slot, ColorSpace, _ctx) is { } levels)
            {
                // ADR 0301: KTX2 files and block-compressed textures upload their levels as stored.
                Gpu = UploadLevels(levels, settings);
                (_uploadedWidth, _uploadedHeight, _uploadedSampling) = (levels.Width, levels.Height, settings.ToSampling());
                Whole();
                return Gpu is not null;
            }

            // ADR 0183: an asynchronous scene load decoded the file and built the coverage mips on worker threads.
            var (rgba, width, height) = Texture.DecodePixelsReadOnly();
            var srgb = ColorSpace == TextureColorSpace.Srgb;
            Gpu = settings is { Mipmaps: true, PreserveAlphaCoverage: true }
                ? GpuTexture.Create2DFromMips(_ctx, (uint)width, (uint)height,
                    ImagePrefetch.TryGetMips(Texture, srgb, out var chain) ? chain : MipChain.Build(rgba, width, height, srgb, settings.AlphaCoverageCutoff),
                    ColorSpace, settings.ToSampling())
                : GpuTexture.Create2D(_ctx, (uint)width, (uint)height, rgba, ColorSpace, settings.ToSampling(), settings.Mipmaps);
            (_uploadedWidth, _uploadedHeight, _uploadedSampling) = (width, height, settings.ToSampling());
            Whole();
            var took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (took.TotalMilliseconds > 10)
                Log.Debug($"[Texture] The frame waited {took.TotalMilliseconds:F0} ms for {DisplayName} ({width} × {height}).");
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException)
        {
            Log.Error($"[Texture] {Texture} cannot be uploaded: {e.Message}");
        }

        return Gpu is not null;
    }

    /// <summary>Sets <see cref="FullWidth"/>, <see cref="FullHeight"/> and <see cref="FullLevels"/> from a whole upload.</summary>
    private void Whole()
    {
        if (Gpu is { } gpu && Streamed is null)
            (FullWidth, FullHeight, FullLevels) = ((int)gpu.Width, (int)gpu.Height, (int)gpu.Image.MipLevels);
    }

    /// <summary>
    /// ADR 0302: the KTX2 file this texture streams from (its own file, an export's cooked file, or the per-machine
    /// cache entry of its encode), or null when it does not stream: no mipmaps, <c>"streaming": false</c>, a GPU-only or
    /// code texture.
    /// </summary>
    private string? StreamSource(TextureImportSettings settings)
    {
        if (Texture.IsGpuOnly || Texture.SourceFilePath is not { } path || !settings.Mipmaps || !settings.Streaming || Slot == TextureSlot.Canvas)
            return null;
        if (Texture.IsKtx2)
            return path;
        if (Texture.CookedPath(Slot) is { } cooked)
            return cooked;
        if (CompressedTextures.EncodeFormat(Texture, Slot, _ctx) is { } format && TextureCache.Directory is { } folder &&
            TextureCache.Key(Texture, format, Slot) is { } key && ContentFiles.Exists(Path.Combine(folder, key)))
            return Path.Combine(folder, key);
        return null;
    }

    // Uploads only the tail (levels of 256 px or less) of a streamable KTX2 source and registers it with the streamer.
    private bool TryStream(TextureImportSettings settings)
    {
        if (StreamSource(settings) is not { } path)
            return false;
        ContentFileHandle? file = null;
        try
        {
            file = ContentFiles.OpenHandle(path);
            var length = ContentFiles.GetInfo(path).Length;
            var head = new byte[(int)Math.Min(length, 4096)];
            file.Read(0, head);
            var header = Ktx2.ReadHeader(head, path);
            var (width, height, levels) = (header.Width, header.Height, header.Levels.Length);
            var tail = TextureMipRequest.TailLevel(width, height);
            var format = FormatInfo.InColorSpace(header.Format, ColorSpace);
            if (header.Layers != 1 || tail == 0 || levels != MipChain.LevelCount(width, height) ||
                (FormatInfo.IsCompressed(format) && !_ctx.SupportsSampledFormat(format)))
            {
                file.Dispose();
                return false;
            }

            var (tailWidth, tailHeight) = MipChain.LevelSize(width, height, tail);
            long bytes = 0;
            for (var level = tail; level < levels; level++)
            {
                var (w, h) = MipChain.LevelSize(width, height, level);
                if ((ulong)header.Levels[level].Length != FormatInfo.LevelBytes(format, (uint)w, (uint)h))
                    throw new InvalidDataException($"KTX2 '{path}': level {level} is {header.Levels[level].Length} bytes");
                bytes += header.Levels[level].Length;
            }

            var data = new byte[bytes];
            long at = 0;
            for (var level = tail; level < levels; level++)
            {
                var (offset, size) = header.Levels[level];
                file.Read(offset, data.AsSpan((int)at, (int)size));
                at += size;
            }

            Gpu = GpuTexture.CreateFromLevels(_ctx, new CompressedImage(format, tailWidth, tailHeight, 1, levels - tail, data), ColorSpace,
                settings.ToSampling(), arrayView: false, samplerLevels: levels);
            (_uploadedWidth, _uploadedHeight, _uploadedSampling) = (tailWidth, tailHeight, settings.ToSampling());
            (FullWidth, FullHeight, FullLevels) = (width, height, levels);
            var source = new StreamedLayerSource { File = file, FileLevels = header.Levels, OwnsFile = true };
            Streamed = new StreamedEntry
            {
                Images = [new StreamedImage { Texture = Gpu, Format = format, Width = width, Height = height, Layers = 1, ViewType = ImageViewType.Type2D, Sources = [source] }],
                Texture = this,
                Name = DisplayName,
                Levels = levels,
                TailLevel = tail,
                Resident = tail,
                Requested = -1,
            };
            Streamer!.Register(Streamed);
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            file?.Dispose();
            Gpu?.Dispose();
            Gpu = null;
            Log.Warning($"[Texture] {Texture} cannot stream from '{path}' ({e.Message}); it loads whole.");
            return false;
        }
    }

    private void StopStreaming()
    {
        if (Streamed is { } entry)
            Streamer?.Unregister(entry);
        Streamed = null;
    }

    // Levels stored as the GPU takes them (ADR 0301; CompressedTextures decoded any the device cannot sample).
    private GpuTexture UploadLevels(CompressedImage levels, TextureImportSettings settings)
    {
        var full = MipChain.LevelCount(levels.Width, levels.Height);
        if (settings.Mipmaps && levels.Levels < full)
            Log.Warning($"[Texture] {Texture} stores {levels.Levels} of {full} mip levels; block formats cannot generate mips, so only the stored ones are used.");
        return GpuTexture.CreateFromLevels(_ctx, levels, ColorSpace, settings.ToSampling());
    }

    // Checked every frame the material is prepared: allocation-free unless the image changed (first draw, resize). The
    // viewport and GPU-source paths (ADR 0216, G11.5) both borrow the image: nothing is uploaded or owned but the sampler.
    private bool UpdateBorrowed(GpuImage? image)
    {
        var version = Texture.Version;
        if (ReferenceEquals(image, _borrowedImage) && version == _uploadedVersion)
            return Gpu is not null;
        var mips = image?.MipLevels ?? 1u;
        if ((version != _uploadedVersion || mips != _samplerMips) && _borrowedSampler.Handle != 0)
        {
            _ctx.Deletions.Enqueue(GpuDeletion.Of(_borrowedSampler)); // new import settings or mip count: a new sampler
            _borrowedSampler = default;
        }

        _uploadedVersion = version;
        _borrowedImage = image;
        Generation++; // materials rewrite their sets; the old ones are freed after the frames in flight
        Gpu = null;   // borrowed: nothing to dispose
        if (image is null)
            return false;
        if (_borrowedSampler.Handle == 0)
        {
            _borrowedSampler = GpuTexture.CreateSampler(_ctx, Texture.ImportSettings.ToSampling(), mips);
            _samplerMips = mips;
        }

        // The 8-bit images hold sRGB-encoded values in UNORM images: colour slots decode them through an sRGB view. A
        // float image (a ComputeTexture's) holds linear data, whatever the slot.
        var view = image.Format == Format.R16G16B16A16Sfloat
            ? image.View
            : image.ViewAs(ColorSpace == TextureColorSpace.Srgb ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm);
        Gpu = GpuTexture.Borrow(_ctx, image, view, _borrowedSampler, ColorSpace);
        return true;
    }

    // The image a material shows this frame: a 3D view's last finished LDR image (drawn before the scene pass, so this
    // frame's), a 2D view's canvas target (drawn after it: the previous frame's). Null before the view's first frame.
    private static GpuImage? ViewportImage(SubViewport viewport) =>
        viewport.Disable3D
            ? viewport.CanvasRenderer?.SampleSubViewport(viewport)
            : viewport.Targets?.Presented;

    public void Release()
    {
        StopStreaming();
        Gpu?.Dispose();
        Gpu = null;
        _borrowedImage = null;
        if (_borrowedSampler.Handle != 0)
            _ctx.Deletions.Enqueue(GpuDeletion.Of(_borrowedSampler));
        _borrowedSampler = default;
    }
}

/// <summary>std140 parameters of <c>include/material.slang</c> (192 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct MaterialParams
{
    public Vector4 Albedo;
    public Vector4 Emission;
    public Vector4 UvTransform;
    public Vector4 Params;
    public uint TextureFlags;

    /// <summary><c>flags.y</c>: <see cref="ShadingBlinnPhong"/>, <see cref="ShadingUnshaded"/> or <see cref="ShadingPbr"/>.</summary>
    public uint Shading;
    public uint DoubleSided;

    /// <summary><see cref="OutlineMaterial3D.Width"/> as float bits (<c>flags.w</c>; read by the outline vertex shader).</summary>
    public uint OutlineWidth;

    /// <summary>
    /// x = metallic, y = roughness, z = ambient occlusion (<see cref="ShadingMode.Pbr"/>); w = the dithered cutout's edge
    /// scale (1 for <see cref="FoliageMaterial3D.AlphaDither"/>, 2 × <see cref="FoliageMaterial3D.AlphaAntialiasingEdge"/>
    /// for alpha to coverage, 0 for every other material).
    /// </summary>
    public Vector4 Pbr;

    /// <summary>The foliage block (<c>include/foliage.slang</c>, <c>include/impostor.slang</c>; ADR 0172); zero for other materials.</summary>
    public Vector4 Foliage0;
    public Vector4 Foliage1;
    public Vector4 Foliage2;
    public Vector4 Foliage3;

    /// <summary>
    /// Per-instance colour variation (ADR 0175, <see cref="InstanceVariation"/>): x = value jitter, y = hue jitter
    /// (<see cref="FoliageMaterial3D.InstanceValueJitter"/>, <see cref="FoliageMaterial3D.InstanceHueJitter"/>); zero: off.
    /// zw: the fine shadow passes' per-instance range (ADR 0179, <see cref="ShadowRange"/>), 0 where it follows the
    /// visibility range.
    /// </summary>
    public Vector4 Variation;

    /// <summary>
    /// <see cref="StandardMaterial3D.TerrainBlend"/> (ADR 0175): x = strength, y = height (m); zero for other materials.
    /// </summary>
    public Vector4 TerrainBlend;

    public const int Size = 192;
    public const uint HasAlbedo = 1, HasNormal = 2, HasEmission = 4, HasOrm = 8;
    public const uint ShadingBlinnPhong = 0, ShadingUnshaded = 1, ShadingPbr = 2;

    /// <summary>Packs a material (colours converted from sRGB to linear).</summary>
    public static MaterialParams From(StandardMaterial3D m, uint textureFlags) => new()
    {
        Albedo = Linear(m.AlbedoColor),
        Emission = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.EmissionColor)) * m.EmissionEnergy, 0f),
        UvTransform = new Vector4(m.UvScale, m.UvOffset.X, m.UvOffset.Y),
        Params = new Vector4(m.Specular, MathF.Max(m.Shininess, 1f), m.AlphaCutoff, m.NormalScale),
        TextureFlags = textureFlags,
        Shading = m.ShadingMode switch
        {
            ShadingMode.Unshaded => ShadingUnshaded,
            ShadingMode.Pbr => ShadingPbr,
            _ => ShadingBlinnPhong,
        },
        DoubleSided = m.DoubleSided ? 1u : 0u,
        Pbr = new Vector4(Math.Clamp(m.Metallic, 0f, 1f), Math.Clamp(m.Roughness, 0f, 1f), Math.Clamp(m.AmbientOcclusion, 0f, 1f), 0f),
        TerrainBlend = m.TerrainBlend > 0f ? new Vector4(Math.Clamp(m.TerrainBlend, 0f, 1f), MathF.Max(m.TerrainBlendHeight, 0.01f), 0f, 0f) : Vector4.Zero,
    };

    /// <summary>
    /// Packs a <see cref="TerrainMaterial3D"/> (<c>Terrain/TerrainFaceted.vk.frag</c>): albedo = the linear tint colour with
    /// the tint strength in alpha; emission = stripe width, stripe angle (radians), tint channel (−1 off), band start; the
    /// Blinn-Phong matte (0.05, 8) in params; roughness in pbr.y.
    /// </summary>
    public static MaterialParams From(TerrainMaterial3D m, uint textureFlags) => new()
    {
        Albedo = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.TintColor)), m.TintStrength),
        Emission = new Vector4(m.StripeWidth, m.StripeAngleDegrees * (MathF.PI / 180f), m.TintChannel, m.BandStart),
        UvTransform = new Vector4(1f, 1f, 0f, 0f),
        Params = new Vector4(0.05f, 8f, 0f, 1f),
        TextureFlags = textureFlags,
        Shading = m.ShadingMode switch
        {
            ShadingMode.Unshaded => ShadingUnshaded,
            ShadingMode.Pbr => ShadingPbr,
            _ => ShadingBlinnPhong,
        },
        Pbr = new Vector4(0f, m.Roughness, 1f, 0f),
    };

    /// <summary>Packs an outline: unshaded colour, no textures, the width in pixels.</summary>
    public static MaterialParams From(OutlineMaterial3D m) => new()
    {
        Albedo = Linear(m.Color),
        UvTransform = new Vector4(1f, 1f, 0f, 0f),
        Params = new Vector4(0f, 1f, 0f, 1f),
        Shading = ShadingUnshaded,
        OutlineWidth = BitConverter.SingleToUInt32Bits(m.Width),
    };

    /// <summary>
    /// Packs a <see cref="FoliageMaterial3D"/> into the same block (<c>include/foliage.slang</c> reads it): the emission
    /// slot holds translucency, wind strength scale, branch bend and trunk sway; the cutoff is 0 unless the material cuts
    /// out (the foliage casters always run the alpha test); <c>flags.z</c> is the back-face mode + 1 (1 flip, 2 keep, 3
    /// cull); <c>pbr.w</c> is the dithered cutout's edge scale (<see cref="FoliageMaterial3D.AlphaDither"/>,
    /// <see cref="FoliageMaterial3D.AlphaAntialiasingMode"/>, <c>include/alpha_dither.slang</c>); the foliage block holds the
    /// translucency colour and scatter, the per-instance visibility range, moss and detail normals (ADR 0172).
    /// </summary>
    public static MaterialParams From(FoliageMaterial3D m, uint textureFlags)
    {
        var (specular, shininess) = FoliageMaterial3D.BlinnFromRoughness(m.Roughness);
        var dither = !m.AlphaCutout ? 0f
            : m.AlphaAntialiasingMode == AlphaAntialiasing.AlphaToCoverage ? 2f * Math.Clamp(m.AlphaAntialiasingEdge, 0.05f, 1f)
            : m.AlphaDither ? 1f : 0f;
        return new MaterialParams
        {
            Albedo = Linear(m.AlbedoColor),
            Emission = new Vector4(Math.Clamp(m.Translucency, 0f, 1f), m.WindStrength, m.WindBranchBend, m.WindTrunkSway),
            UvTransform = new Vector4(1f, 1f, 0f, 0f),
            Params = new Vector4(specular, shininess, m.AlphaCutout ? m.AlphaCutoff : 0f, m.NormalScale),
            TextureFlags = textureFlags,
            Shading = m.ShadingMode switch
            {
                ShadingMode.Unshaded => ShadingUnshaded,
                ShadingMode.Pbr => ShadingPbr,
                _ => ShadingBlinnPhong,
            },
            DoubleSided = (uint)m.BackFace + 1u,
            Pbr = new Vector4(0f, Math.Clamp(m.Roughness, 0f, 1f), 1f, dither),
            Foliage0 = Prefix(MathF.Max(m.TranslucencyScatter, 0.01f), ColorSpace.SrgbToLinear(Rgb(m.TranslucencyColor))),
            Foliage1 = m.InstanceVisibility
                ? new Vector4(MathF.Max(m.InstanceVisibilityBegin, 0f), MathF.Max(m.InstanceVisibilityEnd, 0f), MathF.Max(m.InstanceVisibilityMargin, 0f), 1f + MathF.Max(m.InstanceHeight, 0f))
                : Vector4.Zero,
            Foliage2 = new Vector4(Math.Clamp(m.MossCoverage, 0f, 1f), MathF.Max(m.DetailScale, 0f), MathF.Max(m.DetailStrength, 0f),
                1f / MathF.Max(m.MossPatchSize, 0.01f)),
            Foliage3 = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.MossColor)), Math.Clamp(m.ShadowDensity, 0f, 1f)),
            Variation = WithShadowRange(InstanceVariation.Pack(m.InstanceValueJitter, m.InstanceHueJitter), m.InstanceShadowBegin, m.InstanceShadowEnd),
        };
    }

    /// <summary>
    /// Packs an <see cref="ImpostorMaterial3D"/> (<c>include/impostor.slang</c>): albedo tint, translucency (emission.x),
    /// the cutoff, leaf roughness (pbr.y) and dither edge (pbr.w), back faces kept; the foliage block holds the
    /// translucency colour and scatter, the per-instance visibility range, the views' centre and radius, and the frame
    /// count, hemi flag and bark roughness.
    /// </summary>
    public static MaterialParams From(ImpostorMaterial3D m, uint textureFlags) => new()
    {
        Albedo = Linear(m.AlbedoColor),
        Emission = new Vector4(Math.Clamp(m.Translucency, 0f, 1f), Math.Clamp(m.ShadowDensity, 0f, 1f), 0f, 0f),
        UvTransform = new Vector4(1f, 1f, 0f, 0f),
        Params = new Vector4(0f, 1f, m.AlphaCutoff, 1f),
        TextureFlags = textureFlags,
        Shading = ShadingPbr,
        DoubleSided = (uint)FoliageBackFace.Keep + 1u,
        Pbr = new Vector4(0f, Math.Clamp(m.LeafRoughness, 0f, 1f), 1f,
            m.AlphaAntialiasingMode == AlphaAntialiasing.AlphaToCoverage ? 2f * Math.Clamp(m.AlphaAntialiasingEdge, 0.05f, 1f) : 0f),
        Foliage0 = Prefix(MathF.Max(m.TranslucencyScatter, 0.01f), ColorSpace.SrgbToLinear(Rgb(m.TranslucencyColor))),
        Foliage1 = m.InstanceVisibility
            ? new Vector4(MathF.Max(m.InstanceVisibilityBegin, 0f), MathF.Max(m.InstanceVisibilityEnd, 0f), MathF.Max(m.InstanceVisibilityMargin, 0f), 1f + MathF.Max(m.InstanceHeight, 0f))
            : Vector4.Zero,
        Foliage2 = new Vector4(m.Center, MathF.Max(m.Radius, 1e-3f)),
        Foliage3 = new Vector4(Math.Clamp(m.Frames, 2, 32), m.Hemi ? 1f : 0f, Math.Clamp(m.BarkRoughness, 0f, 1f), m.DitherViews ? 1f : 0f),
        Variation = WithShadowRange(InstanceVariation.Pack(m.InstanceValueJitter, m.InstanceHueJitter), m.InstanceShadowBegin, m.InstanceShadowEnd),
    };

    /// <summary>
    /// One end of the fine shadow passes' per-instance range as <c>variation.z</c> / <c>.w</c> carry it (ADR 0179;
    /// <c>casterInstanceVisible</c> in <c>include/foliage_caster.slang</c>): the distance + 1, or 0 when it follows the
    /// visibility range (a negative <paramref name="distance"/>).
    /// </summary>
    public static float ShadowRange(float distance) => distance < 0f ? 0f : distance + 1f;

    private static Vector4 WithShadowRange(Vector4 variation, float begin, float end) =>
        new(variation.X, variation.Y, ShadowRange(begin), ShadowRange(end));

    /// <summary>
    /// Packs a <see cref="WaterMaterial3D"/> into the same block (<c>include/water.slang</c> reads it): albedo = scatter
    /// colour (linear) and strength, emission = absorption and reflection strength, uvTransform = 1 / near and far normal
    /// scale, normal strength, roughness; params = flow cycle, flow scale, shore foam distance, foam strength; pbr =
    /// 1 / foam scale, soft edge distance, wind drift. The open-ocean values (ADR 0298, <c>include/ocean_waves.slang</c>) fill
    /// the foliage block: foliage0 = wave height, wave length, choppiness, spread (radians); foliage1 = wind response,
    /// macro variation, anti-tiling, wave displacement; foliage2 = surf depth, surf period (a whole divisor of the
    /// shader clock's hour, 0 = the longest wave's), surf bands, 1 without the ribbon-edge foam. pbr.w and foliage3 are
    /// free. The albedo slot holds the foam texture, the normal slot the normal map.
    /// </summary>
    public static MaterialParams From(WaterMaterial3D m, uint textureFlags) => new()
    {
        Albedo = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.ScatterColor)), MathF.Max(m.ScatterStrength, 0f)),
        Emission = new Vector4(Vector3.Max(m.Absorption, Vector3.Zero), MathF.Max(m.ReflectionStrength, 0f)),
        UvTransform = new Vector4(1f / MathF.Max(m.NormalScaleNear, 1e-3f), 1f / MathF.Max(m.NormalScaleFar, 1e-3f),
            MathF.Max(m.NormalStrength, 0f), Math.Clamp(m.Roughness, 0f, 1f)),
        Params = new Vector4(MathF.Max(m.FlowCycle, 0.05f), m.FlowScale, MathF.Max(m.ShoreFoamDistance, 0f), MathF.Max(m.FoamStrength, 0f)),
        TextureFlags = textureFlags,
        Shading = ShadingPbr,
        Pbr = new Vector4(1f / MathF.Max(m.FoamScale, 1e-3f), MathF.Max(m.SoftEdgeDistance, 0f), m.WindDrift, 0f),
        Foliage0 = new Vector4(MathF.Max(m.WaveHeight, 0f), MathF.Max(m.WaveLength, 0.01f), Math.Clamp(m.WaveChoppiness, 0f, 1f),
            Math.Clamp(m.WaveSpread, 0f, 360f) * (MathF.PI / 180f)),
        Foliage1 = new Vector4(Math.Clamp(m.WindResponse, 0f, 1f), Math.Clamp(m.MacroVariation, 0f, 1f), m.AntiTiling ? 1f : 0f,
            m.WaveDisplacement ? 1f : 0f),
        Foliage2 = new Vector4(MathF.Max(m.SurfFoamDepth, 0f), OceanWaves.ClockPeriodDivisor(m.SurfPeriod), MathF.Max(m.SurfBands, 0f),
            m.RibbonEdgeFoam ? 0f : 1f),
    };

    /// <summary>
    /// Packs a <see cref="WaterfallMaterial3D"/> (<c>Water/Waterfall.vk.frag</c>, ADR 0173): albedo = foam colour (linear)
    /// and opacity, emission = water colour (linear) and aeration, uvTransform = streak scale, streak length, flow scale,
    /// roughness. The albedo slot holds the streak texture, the normal slot the built-in ripple normals.
    /// </summary>
    public static MaterialParams From(WaterfallMaterial3D m, uint textureFlags) => new()
    {
        Albedo = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.FoamColor)), Math.Clamp(m.Opacity, 0f, 1f)),
        Emission = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.WaterColor)), MathF.Max(m.Aeration, 0f)),
        UvTransform = new Vector4(MathF.Max(m.StreakScale, 0.01f), MathF.Max(m.StreakLength, 0.01f), MathF.Max(m.FlowScale, 0f),
            Math.Clamp(m.Roughness, 0f, 1f)),
        Params = new Vector4(0f, 1f, 0f, 1f),
        TextureFlags = textureFlags,
        Shading = ShadingPbr,
        DoubleSided = 1,
    };

    /// <summary>
    /// Packs a <see cref="SprayMaterial3D"/> (<c>Water/Spray.vk.*</c>, ADR 0173): albedo = colour (linear) and opacity,
    /// uvTransform = cycle (s), rise (m), growth, soft distance (m). The albedo slot holds the noise texture.
    /// </summary>
    public static MaterialParams From(SprayMaterial3D m, uint textureFlags) => new()
    {
        Albedo = new Vector4(ColorSpace.SrgbToLinear(Rgb(m.Color)), Math.Clamp(m.Opacity, 0f, 1f)),
        UvTransform = new Vector4(MathF.Max(m.Cycle, 0.05f), MathF.Max(m.Rise, 0f), MathF.Max(m.Growth, 1f), MathF.Max(m.SoftDistance, 0f)),
        Params = new Vector4(0f, 1f, 0f, 1f),
        TextureFlags = textureFlags,
        Shading = ShadingPbr,
        DoubleSided = 1,
    };

    private static Vector3 Rgb(System.Drawing.Color c) => new Vector3(c.R, c.G, c.B) / 255f;

    /// <summary>(x, v.X, v.Y, v.Z).</summary>
    internal static Vector4 Prefix(float x, Vector3 v) => new(x, v.X, v.Y, v.Z);

    private static Vector4 Linear(System.Drawing.Color c) => new(ColorSpace.SrgbToLinear(Rgb(c)), c.A / 255f);
}

/// <summary>
/// A <see cref="Material"/> on the GPU: its parameter UBO (device-local, updated through the upload queue) and
/// descriptor set 2 (parameters, sampler, albedo/normal/emission/ORM images). Cached pipeline entries make the
/// steady-state draw-list build hash-free. Shared by every surface drawn with the material.
/// </summary>
internal sealed class MaterialGpu
{
    public MaterialGpu(Material material, int id)
    {
        Material = material;
        Id = id;
    }

    public Material Material { get; }

    /// <summary>The terrain whose weight maps a splat material binds (ADR 0296: one entry per terrain); null otherwise.</summary>
    public TerrainData? Terrain { get; init; }

    public int Id { get; }
    public int RefCount { get; set; }

    public GpuBuffer? Params { get; set; }
    public DescriptorSet Set { get; set; }
    public DescriptorPool SetPool { get; set; }
    public TextureGpu? Albedo;
    public TextureGpu? Normal;
    public TextureGpu? Emission;
    public TextureGpu? Orm;
    public int AlbedoGeneration { get; set; }
    public int NormalGeneration { get; set; }
    public int EmissionGeneration { get; set; }
    public int OrmGeneration { get; set; }

    /// <summary>Material version the GPU copy reflects (0 = never uploaded).</summary>
    public int UploadedVersion { get; set; }

    /// <summary>Frame number of the last <see cref="MeshRenderer"/> refresh (once per frame).</summary>
    public ulong PreparedFrame { get; set; }

    public MaterialRenderState State { get; set; }
    public int RenderPriority { get; set; }

    /// <summary>
    /// The shaders of the colour pass: <see cref="ShaderSetId.MeshOutline"/> for outlines,
    /// <see cref="ShaderSetId.MeshFoliage"/> for foliage, <see cref="ShaderSetId.MeshWater"/> for water,
    /// <see cref="ShaderSetId.MeshTerrainSplat"/> for terrain splat materials, else lit.
    /// </summary>
    public ShaderSetId ColorShaders { get; set; }

    /// <summary>A <see cref="TerrainSplatMaterial3D"/>'s set and textures for <see cref="Terrain"/> (its colour pass binds them, not <see cref="Set"/>).</summary>
    public TerrainSplatGpu? Splat;

    /// <summary>
    /// A spatial <see cref="ShaderMaterial"/>'s uniforms, textures and set (ADR 0205): every pass of it binds this set, with
    /// its shader's pipeline layout (set 2; set 1 in the casters), not <see cref="Set"/>.
    /// </summary>
    public SpatialMaterialGpu? Spatial;

    /// <summary>The user shader of the material's pipelines (<see cref="PipelineKey.UserShader"/>), 0 for built-in materials.</summary>
    public int UserShader => ColorShaders == ShaderSetId.MeshSpatial ? Spatial?.Shader.Id ?? 0 : 0;

    /// <summary>
    /// A <see cref="WaterMaterial3D"/> with <see cref="WaterMaterial3D.RefractionEnabled"/> (ADR 0173): views that draw it
    /// split their scene pass for a scene copy, and draw it with <see cref="ShaderSetId.MeshWaterScene"/>.
    /// </summary>
    public bool RefractsScene;

    /// <summary>
    /// A <see cref="WaterMaterial3D"/> (#486): its colour draw writes no depth, so blended things under the surface that
    /// draw after it (particles, labels, nearer blended meshes) still show; its depth is written once every blended draw
    /// of the view is done (<see cref="MeshRenderer.DrawDepthAfterBlended"/>), for what reads the scene depth afterwards.
    /// </summary>
    public bool DepthAfterBlended;

    /// <summary>The material's vertex shaders read the second vertex stream whatever the surface (foliage, water).</summary>
    /// <summary>
    /// The surfaces take decals (G6.5): opaque or cutout <see cref="StandardMaterial3D"/>s and terrain splats, whose
    /// shaders read the instance's decal mask.
    /// </summary>
    public bool ReceivesDecals => !State.IsTransparent && ColorShaders is ShaderSetId.MeshLit or ShaderSetId.MeshTerrainSplat or ShaderSetId.MeshTerrainFaceted;

    public bool NeedsStreams => ColorShaders is ShaderSetId.MeshFoliage or ShaderSetId.MeshWater or ShaderSetId.MeshWaterfall or ShaderSetId.MeshSpray
        or ShaderSetId.MeshSpatial;

    /// <summary>Shadow casters run the foliage wind (<see cref="FoliageMaterial3D"/>).</summary>
    public bool FoliageCaster => ColorShaders == ShaderSetId.MeshFoliage;

    /// <summary>Shadow casters are impostor quads facing the light (<see cref="ImpostorMaterial3D"/>, ADR 0172).</summary>
    public bool ImpostorCaster => ColorShaders == ShaderSetId.MeshImpostor;

    /// <summary>Shadow casters run the spatial shader's vertex() and alpha scissor (ADR 0205).</summary>
    public bool SpatialCaster => ColorShaders == ShaderSetId.MeshSpatial;

    // [shader set][extra pass × mirrored × vertex streams × prepassed] → pipeline; reset when the state changes. A material meets a few of the shader sets, and there
    // may be tens of thousands of materials: the rest has no room.
    private readonly PipelineEntry[]?[] _pipelines = new PipelineEntry[]?[ShaderSetCount];

    public const int ShaderSetCount = 20;

    /// <summary>The pipeline for a kind of draw, empty until it is made.</summary>
    public ref PipelineEntry Pipeline(ShaderSetId shaders, bool extraPass, bool mirrored, bool streams = false, bool prepassed = false) =>
        ref (_pipelines[(int)shaders] ??= TakeTable())[(extraPass ? 8 : 0) + (mirrored ? 4 : 0) + (streams ? 2 : 0) + (prepassed ? 1 : 0)];

    // What Reserve has made and nothing has needed yet.
    private PipelineEntry[]? _colorTable, _depthTable;
    private GpuBuffer? _buffer;

    /// <summary>Makes the objects that the first colour and depth draws with the material need, so that the frame with them allocates nothing. The GPU gets nothing.</summary>
    public void Reserve()
    {
        if (Params is not null)
            return;
        _colorTable ??= new PipelineEntry[16];
        _depthTable ??= new PipelineEntry[16];
        _buffer ??= GpuBuffer.Reserve();
    }

    /// <summary>The object for <see cref="Params"/>.</summary>
    public GpuBuffer TakeBuffer()
    {
        var buffer = _buffer ?? GpuBuffer.Reserve();
        _buffer = null;
        return buffer;
    }

    private PipelineEntry[] TakeTable()
    {
        var table = _colorTable ?? _depthTable ?? new PipelineEntry[16];
        if (_colorTable is not null)
            _colorTable = null;
        else
            _depthTable = null;
        return table;
    }

    /// <summary>
    /// The depth prepass draws this material's opaque and cutout surfaces (ADR 0163): lit, unshaded, foliage and terrain
    /// splat materials. Outlines (an inverted hull) and water draw only in the scene pass.
    /// </summary>
    public bool Prepassable => !State.IsTransparent &&
                               (ColorShaders is ShaderSetId.MeshLit or ShaderSetId.MeshFoliage or ShaderSetId.MeshTerrainSplat or ShaderSetId.MeshTerrainFaceted or ShaderSetId.MeshImpostor ||
                                ColorShaders == ShaderSetId.MeshSpatial && State.DepthWrite); // depth_draw_never: not prepassed

    /// <summary>
    /// Glass (a blended <see cref="StandardMaterial3D"/> with <see cref="StandardMaterial3D.OutputDepthAndVelocity"/>): its
    /// depth and motion vectors are drawn with the prepass shaders before TAA (#293).
    /// </summary>
    public bool TranslucentPrepassable => State.OutputsDepthAndVelocity && ColorShaders == ShaderSetId.MeshLit;

    /// <summary>
    /// Water, whose depth and motion vectors are drawn like glass's when an upscaler takes the frame: it has no mask to be
    /// told of water with. TAA reads the mask in the scene's alpha instead (ADR 0166).
    /// </summary>
    public bool WaterPrepassable => ColorShaders == ShaderSetId.MeshWater;

    /// <summary>The prepass shader set of a <see cref="Prepassable"/> material.</summary>
    public ShaderSetId DepthShaders => ColorShaders switch
    {
        ShaderSetId.MeshFoliage => ShaderSetId.MeshDepthFoliage,
        ShaderSetId.MeshImpostor => ShaderSetId.MeshDepthImpostor,
        ShaderSetId.MeshSpatial => ShaderSetId.MeshDepthSpatial,
        ShaderSetId.MeshWater => ShaderSetId.MeshDepthWater,
        _ => ShaderSetId.MeshDepth,
    };

    /// <summary>The object-ID shader set: a spatial shader's own (displaced, cut out), else the shared one.</summary>
    public ShaderSetId IdShaders => ColorShaders == ShaderSetId.MeshSpatial ? ShaderSetId.MeshObjectIdSpatial : ShaderSetId.MeshObjectId;

    public void ResetPipelines() => Array.Clear(_pipelines);
}

/// <summary>An extra draw of one surface of an instance: a next pass of its material, or the overlay chain.</summary>
internal readonly record struct MeshExtraPass(int Surface, MaterialGpu Material);
