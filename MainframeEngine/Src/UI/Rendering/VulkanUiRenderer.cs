using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.UI.Rml;
using Silk.NET.Vulkan;
using StbImageSharp;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace MainframeEngine;

/// <summary>How an engine texture (<c>engine://name</c>) is converted for the UI, which works in premultiplied sRGB.</summary>
[Flags]
public enum UiTextureConversion
{
    /// <summary>Sampled as stored: premultiplied, sRGB-encoded 8-bit values.</summary>
    None = 0,

    /// <summary>The sampler returns linear colour (an <c>_SRGB</c> or float format): encode to sRGB in the shader.</summary>
    EncodeSrgb = 1,

    /// <summary>The texture has straight alpha: premultiply in the shader.</summary>
    Premultiply = 2,

    /// <summary>Sample <c>.r</c> as grey with alpha 1 (depth maps); the view is sampled in the layout its source reports.</summary>
    DepthToGray = 4,

    /// <summary>Choose from the format: <see cref="EncodeSrgb"/> for sRGB and float formats, plus <see cref="Premultiply"/>.</summary>
    Auto = 1 << 8,
}

/// <summary>Per-frame counters of the UI renderer (no allocation to read).</summary>
public readonly record struct UiRenderStats(
    int Commands, int DrawCalls, int RenderPasses, int Geometry, int Textures, int GeometryChunks, int Layers);

/// <summary>
/// RmlUi's render interface on the engine's Vulkan device (docs/ui/game-ui.md). RmlUi's callbacks, issued by
/// <see cref="RmlContext.Render"/> in the UI server's frame step, are recorded into a CPU command list; the GPU work is
/// recorded later, inside <see cref="IVulkanContext.BeginOverlayPass"/>: the UI renders into an offscreen premultiplied
/// sRGB layer (with a stencil buffer for clip masks and further layers for filters), which is composited onto the
/// swapchain after tonemapping and below the dev overlay — so it looks exactly as authored, unaffected by exposure or ACES.
/// </summary>
/// <remarks>
/// <para>Supports RmlUi 6.3's full interface: compiled geometry (a retained, sub-allocated arena), textures (images via
/// the UI file interface, premultiplied on load; generated font atlases; <c>engine://</c> textures and render
/// targets), scissor, transforms, clip masks (stencil), layers with filters (opacity, blur, drop-shadow, colour
/// matrices, mask-image) and gradient shaders. The effects port RmlUi's GL3 backend.</para>
/// <para>Allocation-free per steady-state frame: commands are structs in grow-only arrays, callbacks dispatch through
/// function pointers. Releases are deferred until the frames that may use them have completed.</para>
/// </remarks>
public sealed unsafe partial class VulkanUiRenderer : RmlRenderInterface, IOverlayRenderer
{
    private readonly IVulkanContext _ctx;
    private readonly Func<string, Stream?> _openFile;
    private readonly UiGeometryArena _arena;
    private readonly byte[]? _textGamma;

    /// <param name="textGamma"><see cref="UiServerOptions.TextGamma"/>: 1 leaves glyph coverage as FreeType made it.</param>
    public VulkanUiRenderer(IVulkanContext ctx, Func<string, Stream?> openFile, float textGamma = 1f)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(openFile);
        _ctx = ctx;
        _openFile = openFile;
        _textGamma = TextGammaTable(textGamma);
        _arena = new UiGeometryArena(ctx);
        CreateResources();
        CreatePanelResources();
        ctx.AddOverlayRenderer(this, OverlayOrder.Ui);
        ctx.AddPreSceneRenderer(this); // G11.5: panel segments, before the scene passes
    }

    /// <summary>When false nothing is composited (the command list is still consumed).</summary>
    public bool Visible { get; set; } = true;

    /// <summary>Counters of the last replayed frame.</summary>
    public UiRenderStats Stats { get; private set; }

    // ── Recording state ──────────────────────────────────────────────────────────────────────────────────────

    private enum UiOp : byte
    {
        Geometry,
        Shader,
        ClipMask,
        PushLayer,
        PopLayer,
        Composite,
        SaveTexture,
        SaveMask,
    }

    private struct UiCommand
    {
        public UiOp Op;
        public bool Stencil;          // clip mask test active
        public bool ScissorEnabled;
        public byte StencilRef;
        public RmlClipMaskOperation ClipOp;
        public RmlBlendMode Blend;
        public int ScissorX, ScissorY, ScissorW, ScissorH;
        public int Transform;         // index into _transforms, -1 = identity
        public int Region;            // index into _regions, -1 = the whole target
        public Vector2 Translation;
        public VkBuffer Buffer;
        public uint FirstIndex;
        public int VertexOffset;
        public uint IndexCount;
        public DescriptorSet Set;
        public uint TextureFlags;
        public int A, B, C;           // op-specific: layers, filter range, shader / texture slot
    }

    private UiCommand[] _commands = new UiCommand[256];
    private int _commandCount;
    private Matrix4x4[] _transforms = new Matrix4x4[16];
    private int _transformCount;
    private int _currentTransform = -1;
    private PixelRect[] _regions = new PixelRect[4];
    private int _regionCount;
    private int _currentRegion = -1;
    private bool _scissorEnabled;
    private int _scissorX, _scissorY, _scissorW, _scissorH;
    private bool _clipMaskEnabled;
    private byte _stencilRef = 1;
    private int _layerTop;              // handle of the top layer (0 = base)
    private int _maxLayerDepth;         // layers needed by the recorded list
    private UiFilter[] _filterData = new UiFilter[16];      // filters of recorded composites, copied at record time
    private int _filterDataCount;
    private GradientUbo[] _gradientData = new GradientUbo[16]; // gradients of recorded shader draws
    private int _shaderDraws;
    private bool _listConsumed = true;
    private bool _listHasSavedTargets;

    /// <summary>
    /// Starts a new frame's command list; called by the UI server before rendering its contexts. If the previous list
    /// was never replayed (a skipped frame) and it produced saved layer textures, those textures have no content, so
    /// RmlUi is asked to regenerate its textures.
    /// </summary>
    public void BeginFrame()
    {
        RenderLane.Join();
        if ((!_listConsumed || !_panelsConsumed) && _listHasSavedTargets && RmlCore.IsInitialised)
        {
            Log.Debug("[UI] A frame with saved UI layers was skipped; regenerating UI textures.");
            RmlCore.ReleaseTextures(this);
        }

        ResetSegments();
        _commandCount = 0;
        _transformCount = 0;
        _regionCount = 0;
        _currentRegion = -1;
        _filterDataCount = 0;
        _shaderDraws = 0;
        _maxLayerDepth = 0;
        _listConsumed = false;
        _listHasSavedTargets = false;
        ResetState();
    }

    private void ResetState()
    {
        _currentTransform = -1;
        _scissorEnabled = false;
        _clipMaskEnabled = false;
        _stencilRef = 1;
        _layerTop = 0;
    }

    /// <summary>Frame number a release must wait for (the frame being recorded, or the next one between frames).</summary>
    private ulong ReleaseFrame => _ctx.Deletions.IsRecording ? _ctx.Deletions.CurrentFrame : _ctx.Deletions.CurrentFrame + 1;

    private ref UiCommand Add(UiOp op)
    {
        if (_commandCount == _commands.Length)
            Array.Resize(ref _commands, _commands.Length * 2);
        ref var c = ref _commands[_commandCount++];
        c = default;
        c.Op = op;
        c.Stencil = _clipMaskEnabled;
        c.StencilRef = _stencilRef;
        c.ScissorEnabled = _scissorEnabled;
        c.ScissorX = _scissorX;
        c.ScissorY = _scissorY;
        c.ScissorW = _scissorW;
        c.ScissorH = _scissorH;
        c.Transform = _currentTransform;
        c.Region = _currentRegion;
        return ref c;
    }

    /// <summary>
    /// The window rectangle the following draws go to (<see cref="UiScreen.Region"/>): RmlUi's coordinates are offset
    /// by its origin and every draw is clipped to it; null is the whole target. Set by the UI server per context.
    /// </summary>
    internal void SetRegion(System.Drawing.Rectangle? region)
    {
        if (region is not { } r)
        {
            _currentRegion = -1;
            return;
        }

        if (_regionCount == _regions.Length)
            Array.Resize(ref _regions, _regions.Length * 2);
        _regions[_regionCount] = new PixelRect(r.X, r.Y, r.X + Math.Max(0, r.Width), r.Y + Math.Max(0, r.Height));
        _currentRegion = _regionCount++;
    }

    // ── Geometry ─────────────────────────────────────────────────────────────────────────────────────────────

    private struct GeometrySlot
    {
        public uint Generation;
        public bool Live;
        public UiGeometryRange Range;
    }

    private GeometrySlot[] _geometry = new GeometrySlot[256];
    private int _geometryCount;      // slots ever used
    private readonly Stack<int> _freeGeometry = new(64);
    private int _liveGeometry;

    private static ulong MakeHandle(int index, uint generation) => ((ulong)generation << 32) | (uint)(index + 1);

    private static int HandleIndex(ulong handle) => (int)(uint)handle - 1;

    private static uint HandleGeneration(ulong handle) => (uint)(handle >> 32);

    protected override ulong CompileGeometry(ReadOnlySpan<RmlVertex> vertices, ReadOnlySpan<int> indices)
    {
        RenderLane.Join();
        var range = _arena.Allocate(vertices, indices);
        int index;
        if (_freeGeometry.Count > 0)
        {
            index = _freeGeometry.Pop();
        }
        else
        {
            if (_geometryCount == _geometry.Length)
                Array.Resize(ref _geometry, _geometry.Length * 2);
            index = _geometryCount++;
        }

        ref var slot = ref _geometry[index];
        slot.Generation++;
        slot.Live = true;
        slot.Range = range;
        _liveGeometry++;
        return MakeHandle(index, slot.Generation);
    }

    private ref GeometrySlot ResolveGeometry(ulong handle, out bool ok)
    {
        var index = HandleIndex(handle);
        if ((uint)index < (uint)_geometryCount)
        {
            ref var slot = ref _geometry[index];
            if (slot.Live && slot.Generation == HandleGeneration(handle))
            {
                ok = true;
                return ref slot;
            }
        }

        ok = false;
        return ref Unsafe.NullRef<GeometrySlot>();
    }

    protected override void ReleaseGeometry(ulong geometry)
    {
        RenderLane.Join();
        ref var slot = ref ResolveGeometry(geometry, out var ok);
        if (!ok)
            return;
        _arena.Release(slot.Range, ReleaseFrame);
        slot.Live = false;
        slot.Generation++;
        _liveGeometry--;
        _freeGeometry.Push(HandleIndex(geometry));
    }

    protected override void RenderGeometry(ulong geometry, Vector2 translation, ulong texture)
    {
        ref var slot = ref ResolveGeometry(geometry, out var ok);
        if (!ok)
            return;
        if (!ResolveTexture(texture, out var set, out var flags))
            return;

        ref var c = ref Add(UiOp.Geometry);
        SetGeometry(ref c, slot.Range, translation);
        c.Set = set;
        c.TextureFlags = flags;
    }

    private static void SetGeometry(ref UiCommand c, in UiGeometryRange range, Vector2 translation)
    {
        c.Buffer = range.Buffer;
        c.FirstIndex = range.FirstIndex;
        c.VertexOffset = range.VertexOffset;
        c.IndexCount = range.IndexCount;
        c.Translation = translation;
    }

    // ── Scissor, transform, clip mask ────────────────────────────────────────────────────────────────────────

    protected override void EnableScissorRegion(bool enable) => _scissorEnabled = enable;

    protected override void SetScissorRegion(int x, int y, int width, int height)
    {
        _scissorEnabled = true;
        _scissorX = x;
        _scissorY = y;
        _scissorW = Math.Max(0, width);
        _scissorH = Math.Max(0, height);
    }

    protected override void SetTransform(in Matrix4x4? transform)
    {
        if (transform is not { } m)
        {
            _currentTransform = -1;
            return;
        }

        if (_transformCount == _transforms.Length)
            Array.Resize(ref _transforms, _transforms.Length * 2);
        _transforms[_transformCount] = m;
        _currentTransform = _transformCount++;
    }

    protected override void EnableClipMask(bool enable) => _clipMaskEnabled = enable;

    protected override void RenderToClipMask(RmlClipMaskOperation operation, ulong geometry, Vector2 translation)
    {
        ref var slot = ref ResolveGeometry(geometry, out var ok);
        if (!ok)
            return;

        // Same stencil scheme as RmlUi's GL3 backend: Set clears to 0 and writes 1, SetInverse clears to 1 and writes 0,
        // Intersect increments; geometry is then drawn where stencil == the test value.
        var testValue = operation == RmlClipMaskOperation.Intersect ? (byte)Math.Min(255, _stencilRef + 1) : (byte)1;
        ref var c = ref Add(UiOp.ClipMask);
        SetGeometry(ref c, slot.Range, translation);
        c.ClipOp = operation;
        c.StencilRef = operation == RmlClipMaskOperation.SetInverse ? (byte)0 : (byte)1; // write value (REPLACE ops)
        _stencilRef = testValue;
    }

    // ── Layers and filters ───────────────────────────────────────────────────────────────────────────────────

    protected override ulong PushLayer()
    {
        ref var c = ref Add(UiOp.PushLayer);
        _layerTop++;
        c.A = _layerTop;
        _maxLayerDepth = Math.Max(_maxLayerDepth, _layerTop);
        return (ulong)_layerTop;
    }

    protected override void PopLayer()
    {
        if (_layerTop == 0)
            return;
        ref var c = ref Add(UiOp.PopLayer);
        _layerTop--;
        c.A = _layerTop;
    }

    protected override void CompositeLayers(ulong source, ulong destination, RmlBlendMode blendMode, ReadOnlySpan<ulong> filters)
    {
        ref var c = ref Add(UiOp.Composite);
        c.A = (int)source;
        c.B = (int)destination;
        c.Blend = blendMode;
        c.C = _filterDataCount;
        foreach (var handle in filters)
        {
            if (!TryGetFilter(handle, out var filter))
                continue;
            if (_filterDataCount == _filterData.Length)
                Array.Resize(ref _filterData, _filterData.Length * 2);
            _filterData[_filterDataCount++] = filter;
        }

        c.IndexCount = (uint)(_filterDataCount - c.C);
    }

    protected override ulong SaveLayerAsTexture()
    {
        if (!_scissorEnabled || _scissorW <= 0 || _scissorH <= 0)
            return 0;
        var handle = CreateSavedTexture(_scissorW, _scissorH);
        if (handle == 0)
            return 0;
        ref var c = ref Add(UiOp.SaveTexture);
        c.A = HandleIndex(handle);
        c.B = _layerTop;
        c.IndexCount = HandleGeneration(handle);
        _listHasSavedTargets = true;
        return handle;
    }

    protected override ulong SaveLayerAsMaskImage()
    {
        ref var c = ref Add(UiOp.SaveMask);
        c.B = _layerTop;
        _listHasSavedTargets = true;
        return CreateFilter(new UiFilter { Kind = UiFilterKind.MaskImage });
    }

    // ── Shaders ──────────────────────────────────────────────────────────────────────────────────────────────

    protected override void RenderShader(ulong shader, ulong geometry, Vector2 translation, ulong texture)
    {
        ref var slot = ref ResolveGeometry(geometry, out var ok);
        if (!ok)
            return;
        var shaderIndex = HandleIndex(shader);
        if ((uint)shaderIndex >= (uint)_shaderCount || !_shaders[shaderIndex].Live || _shaders[shaderIndex].Generation != HandleGeneration(shader))
            return;

        ref var c = ref Add(UiOp.Shader);
        SetGeometry(ref c, slot.Range, translation);
        if (_shaderDraws == _gradientData.Length)
            Array.Resize(ref _gradientData, _gradientData.Length * 2);
        _gradientData[_shaderDraws] = _shaders[shaderIndex].Gradient;
        c.C = _shaderDraws++;
    }

    // ── Images ───────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The URL scheme for engine textures and render targets (<see cref="RegisterTexture(string, GpuTexture, UiTextureConversion)"/>).</summary>
    public const string EngineScheme = "engine://";

    // ADR 0140: images decoded when their document loads, by the source RmlUi will request; and the sources RmlUi holds.
    private readonly Dictionary<string, (GpuTexture Texture, int Width, int Height)> _preloaded = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, string> _imageSources = [];
    private readonly HashSet<string> _loadedImages = new(StringComparer.Ordinal);

    /// <summary>Preloaded images RmlUi has not asked for yet.</summary>
    public int PendingPreloads => _preloaded.Count;

    /// <summary>Images RmlUi took from the preload (<see cref="PreloadTexture"/>) since start-up.</summary>
    public int ImagesFromPreload { get; private set; }

    /// <summary>Images decoded when RmlUi first asked for them (not preloaded) since start-up.</summary>
    public int ImagesDecodedOnDemand { get; private set; }

    protected override ulong LoadTexture(string source, out int width, out int height)
    {
        RenderLane.Join();
        width = height = 0;
        if (source.StartsWith(EngineScheme, StringComparison.Ordinal))
            return LoadEngineTexture(source[EngineScheme.Length..], out width, out height);

        if (_preloaded.Remove(source, out var preloaded))
        {
            (width, height) = (preloaded.Width, preloaded.Height);
            ImagesFromPreload++;
            return TrackImage(source, AddTexture(preloaded.Texture, width, height, 0));
        }

        if (CreateImageTexture(source, warn: true, out width, out height) is not { } texture)
            return 0;
        ImagesDecodedOnDemand++;
        return TrackImage(source, AddTexture(texture, width, height, 0));
    }

    public override bool PreloadTexture(string source)
    {
        RenderLane.Join();
        ArgumentNullException.ThrowIfNull(source);
        if (source.Length == 0 || source.StartsWith(EngineScheme, StringComparison.Ordinal) || _loadedImages.Contains(source) ||
            _preloaded.ContainsKey(source))
            return false;
        if (CreateImageTexture(source, warn: false, out var width, out var height) is not { } texture)
            return false;
        _preloaded[source] = (texture, width, height);
        return true;
    }

    protected internal override void OnReleasingTextures() => DropPreloads();

    private void DropPreloads()
    {
        RenderLane.Join();
        foreach (var (texture, _, _) in _preloaded.Values)
            texture.Dispose(); // deletion queue
        _preloaded.Clear();
    }

    private ulong TrackImage(string source, ulong handle)
    {
        if (handle != 0)
        {
            _imageSources[handle] = source;
            _loadedImages.Add(source);
        }

        return handle;
    }

    // Decodes an image file (premultiplied, with mips) into a texture; null when it is missing or cannot be decoded.
    private GpuTexture? CreateImageTexture(string source, bool warn, out int width, out int height)
    {
        width = height = 0;
        using var stream = _openFile(source);
        if (stream is null)
        {
            if (warn)
                Log.Warning($"[UI] Image '{source}' not found.");
            return null;
        }

        if (DecodeImage(stream, source) is not { } decoded)
            return null;

        var (data, w, h) = decoded;
        (width, height) = (w, h);
        Premultiply(data);
        return GpuTexture.Create2D(_ctx, (uint)width, (uint)height, data, TextureColorSpace.Linear,
            TextureSampling.LinearClamp, generateMips: true);
    }

    /// <summary>
    /// Decodes a UI image file to straight RGBA8: SVG through ThorVG at its own size with the texture import's edge fix
    /// (ADR 0112), anything else through StbImageSharp. Null (with a warning) when it cannot be decoded.
    /// </summary>
    internal static (byte[] Rgba, int Width, int Height)? DecodeImage(Stream stream, string source)
    {
        try
        {
            if (source.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var (rgba, width, height) = Svg.Rasterize(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
                ImageOps.FixAlphaEdges(rgba, width, height);
                return (rgba, width, height);
            }

            var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
            return (image.Data, image.Width, image.Height);
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            Log.Warning($"[UI] Image '{source}' could not be decoded: {e.Message}");
            return null;
        }
    }

    /// <summary>Premultiplies straight-alpha RGBA8 in place (in sRGB space, as browsers and RmlUi's backends do).</summary>
    internal static void Premultiply(Span<byte> rgba)
    {
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];
            if (a == 255)
                continue;
            rgba[i] = (byte)((rgba[i] * a + 127) / 255);
            rgba[i + 1] = (byte)((rgba[i + 1] * a + 127) / 255);
            rgba[i + 2] = (byte)((rgba[i + 2] * a + 127) / 255);
        }
    }

    /// <summary>
    /// The coverage curve of <see cref="UiServerOptions.TextGamma"/>: entry <c>c</c> is <c>255·(c/255)^(1/gamma)</c>.
    /// Null for 1, which changes nothing.
    /// </summary>
    internal static byte[]? TextGammaTable(float gamma)
    {
        if (gamma == 1f)
            return null;
        var table = new byte[256];
        for (var c = 0; c < table.Length; c++)
            table[c] = (byte)Math.Round(255 * Math.Pow(c / 255.0, 1 / gamma));
        return table;
    }

    /// <summary>
    /// Applies <paramref name="table"/> to the glyph pixels of a premultiplied RGBA8 atlas: RmlUi's glyphs are white
    /// coverage, so a glyph pixel is one whose colour equals its alpha. Colour glyphs (emoji) do not match and stay.
    /// </summary>
    internal static void ApplyTextGamma(Span<byte> rgba, ReadOnlySpan<byte> table)
    {
        for (var i = 0; i + 3 < rgba.Length; i += 4)
        {
            var a = rgba[i + 3];
            if (rgba[i] == a && rgba[i + 1] == a && rgba[i + 2] == a)
                rgba[i] = rgba[i + 1] = rgba[i + 2] = rgba[i + 3] = table[a];
        }
    }

    // RmlUi generates textures for glyph atlases (and their font effects); images arrive through LoadTexture.
    protected override ulong GenerateTexture(ReadOnlySpan<byte> rgba, int width, int height)
    {
        RenderLane.Join();
        if (_textGamma is null)
            return AddTexture(GpuTexture.Create2D(_ctx, (uint)width, (uint)height, rgba, TextureColorSpace.Linear, TextureSampling.LinearClamp), width, height, 0);
        var copy = ArrayPool<byte>.Shared.Rent(rgba.Length);
        try
        {
            var pixels = copy.AsSpan(0, rgba.Length);
            rgba.CopyTo(pixels);
            ApplyTextGamma(pixels, _textGamma);
            return AddTexture(GpuTexture.Create2D(_ctx, (uint)width, (uint)height, pixels, TextureColorSpace.Linear, TextureSampling.LinearClamp), width, height, 0);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(copy);
        }
    }

    protected override void ReleaseTexture(ulong texture)
    {
        RenderLane.Join();
        if (_imageSources.Remove(texture, out var source))
            _loadedImages.Remove(source);
        FreeTexture(texture);
    }
}
