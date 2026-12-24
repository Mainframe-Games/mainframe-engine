using System.Globalization;
using System.Text.Json;
using StbImageSharp;

namespace MainframeEngine;

/// <summary>How a texture's 8-bit values are interpreted when it is imported.</summary>
public enum TextureImportColorSpace : byte
{
    /// <summary>By usage: sRGB for colour slots (albedo, emission), linear for data slots (normal maps).</summary>
    Auto,

    /// <summary>Always sRGB-encoded colour (<c>R8G8B8A8_SRGB</c>).</summary>
    Srgb,

    /// <summary>Always linear data (<c>R8G8B8A8_UNORM</c>).</summary>
    Linear,
}

/// <summary>Texture minification/magnification filter.</summary>
public enum TextureFilter : byte
{
    Linear,
    Nearest,
}

/// <summary>Texture addressing outside 0..1.</summary>
public enum TextureWrap : byte
{
    Repeat,
    Clamp,
    Mirror,
}

/// <summary>
/// GPU block compression of an imported image (<c>"compression"</c> in its <c>.mfmeta</c>, ADR 0301,
/// docs/assets/texture-compression.md): the format a texture is encoded to, per the slot it is used in
/// (<see cref="TextureSlot"/>; <see cref="TextureImportSettings.ResolveFormat"/>).
/// </summary>
public enum TextureCompressionMode : byte
{
    /// <summary>8-bit RGBA, mips blitted on the GPU (the default).</summary>
    None,

    /// <summary>By slot: albedo/emission BC7 (sRGB), normal maps BC5, data (ORM, masks) BC7 (UNORM); canvas and UI stay RGBA8.</summary>
    Auto,

    /// <summary>BC7 in every 3D slot (sRGB or UNORM by colour space).</summary>
    Bc7,

    /// <summary>BC5 (red and green) for normal and data slots; colour slots stay RGBA8 with a warning.</summary>
    Bc5,

    /// <summary>BC4 (red) for data slots; other slots stay RGBA8 with a warning.</summary>
    Bc4,
}

/// <summary>What a texture is used for where it is uploaded: picks its colour space and, with compression, its format.</summary>
public enum TextureSlot : byte
{
    /// <summary>Colour: albedo, emission (sRGB under <see cref="TextureImportColorSpace.Auto"/>).</summary>
    Albedo,

    /// <summary>A tangent-space normal map (linear; BC5 under <see cref="TextureCompressionMode.Auto"/>).</summary>
    Normal,

    /// <summary>Data: ORM, masks, noise (linear).</summary>
    Data,

    /// <summary>2D canvas items and UI: always RGBA8.</summary>
    Canvas,
}

/// <summary>
/// Import settings of an image file, stored in its <c>.mfmeta</c> sidecar (<c>"importer": "texture"</c>):
/// <code>{ "colorSpace": "auto", "mipmaps": true, "filter": "linear", "wrap": "repeat", "anisotropy": 8, "compression": "none" }</code>
/// Missing keys take the defaults; unknown values are reported and ignored.
/// </summary>
public sealed record TextureImportSettings
{
    public const string ImporterName = "texture";

    public static TextureImportSettings Default { get; } = new();

    public TextureImportColorSpace ColorSpace { get; init; } = TextureImportColorSpace.Auto;

    /// <summary>Generate a full mip chain on the GPU (blits) when uploading.</summary>
    public bool Mipmaps { get; init; } = true;

    public TextureFilter Filter { get; init; } = TextureFilter.Linear;

    public TextureWrap Wrap { get; init; } = TextureWrap.Repeat;

    /// <summary>Maximum anisotropic filtering (1 = off); clamped to the device limit.</summary>
    public int Anisotropy { get; init; } = 8;

    /// <summary>SVG only: rasterisation scale (Godot's <c>svg/scale</c>).</summary>
    public float SvgScale { get; init; } = 1f;

    /// <summary>
    /// Godot's <c>process/fix_alpha_border</c>: nearly transparent pixels take the colour of their nearest opaque neighbour
    /// (<see cref="ImageOps.FixAlphaEdges"/>), so filtering does not bleed dark edges.
    /// </summary>
    public bool FixAlphaBorder { get; init; }

    /// <summary>
    /// Coverage-preserving alpha mips (ADR 0172, Castaño 2010): the mip chain is built on the CPU and each level's alpha is
    /// scaled so the share of texels passing an alpha test at <see cref="AlphaCoverageCutoff"/> matches the full-size
    /// image's (<see cref="MipChain"/>), so cut-out leaves keep their density in the distance. Needs <see cref="Mipmaps"/>.
    /// </summary>
    public bool PreserveAlphaCoverage { get; init; }

    /// <summary>The alpha-test cutoff (0..1) whose coverage <see cref="PreserveAlphaCoverage"/> keeps: the material's.</summary>
    public float AlphaCoverageCutoff { get; init; } = 0.5f;

    /// <summary>
    /// GPU block compression (ADR 0301): <see cref="TextureCompressionMode.None"/> by default. The encoded mip chains are
    /// cached per machine (<see cref="TextureCache"/>) and cooked into exports.
    /// </summary>
    public TextureCompressionMode Compression { get; init; } = TextureCompressionMode.None;

    /// <summary>
    /// Texture streaming (ADR 0302): with <c>rendering.textureStreaming</c> on, a KTX2 (or cooked, or cached) texture with
    /// stored mips streams its levels. <c>"streaming": false</c> keeps this one whole (a sign the game zooms to).
    /// </summary>
    public bool Streaming { get; init; } = true;

    /// <summary>Reads the settings of <paramref name="meta"/> (defaults when null or absent).</summary>
    public static TextureImportSettings FromMeta(AssetMeta? meta, string? where = null)
    {
        var settings = Default;
        if (meta?.Settings is not { } values)
            return settings;

        foreach (var (key, value) in values)
        {
            try
            {
                settings = key switch
                {
                    "colorSpace" => settings with { ColorSpace = ParseEnum<TextureImportColorSpace>(value) },
                    "mipmaps" => settings with { Mipmaps = value.GetBoolean() },
                    "filter" => settings with { Filter = ParseEnum<TextureFilter>(value) },
                    "wrap" => settings with { Wrap = ParseEnum<TextureWrap>(value) },
                    "anisotropy" => settings with { Anisotropy = Math.Clamp(value.GetInt32(), 1, 16) },
                    "svgScale" => settings with { SvgScale = Math.Clamp(value.GetSingle(), 0.001f, 1000f) },
                    "fixAlphaBorder" => settings with { FixAlphaBorder = value.GetBoolean() },
                    "preserveAlphaCoverage" => settings with { PreserveAlphaCoverage = value.GetBoolean() },
                    "alphaCoverageCutoff" => settings with { AlphaCoverageCutoff = Math.Clamp(value.GetSingle(), 0.01f, 0.99f) },
                    "compression" => settings with { Compression = ParseEnum<TextureCompressionMode>(value) },
                    "streaming" => settings with { Streaming = value.GetBoolean() },
                    _ => Unknown(settings, key, where),
                };
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException)
            {
                Log.Warning($"[Import] {where ?? "texture"}: invalid setting '{key}' ({value}): {e.Message}; using the default.");
            }
        }

        return settings;
    }

    /// <summary>The settings as a <c>.mfmeta</c> "settings" object.</summary>
    public Dictionary<string, JsonElement> ToMetaSettings()
    {
        var settings = AllMetaSettings();
        if (!Streaming)
            settings["streaming"] = JsonSerializer.SerializeToElement(false, AssetJsonContext.Default.Boolean);
        return settings;
    }

    private Dictionary<string, JsonElement> AllMetaSettings() => new(StringComparer.Ordinal)
    {
        ["colorSpace"] = JsonSerializer.SerializeToElement(Lower(ColorSpace), AssetJsonContext.Default.String),
        ["mipmaps"] = JsonSerializer.SerializeToElement(Mipmaps, AssetJsonContext.Default.Boolean),
        ["filter"] = JsonSerializer.SerializeToElement(Lower(Filter), AssetJsonContext.Default.String),
        ["wrap"] = JsonSerializer.SerializeToElement(Lower(Wrap), AssetJsonContext.Default.String),
        ["anisotropy"] = JsonSerializer.SerializeToElement(Anisotropy, AssetJsonContext.Default.Int32),
        ["svgScale"] = JsonSerializer.SerializeToElement(SvgScale, AssetJsonContext.Default.Single),
        ["fixAlphaBorder"] = JsonSerializer.SerializeToElement(FixAlphaBorder, AssetJsonContext.Default.Boolean),
        ["preserveAlphaCoverage"] = JsonSerializer.SerializeToElement(PreserveAlphaCoverage, AssetJsonContext.Default.Boolean),
        ["alphaCoverageCutoff"] = JsonSerializer.SerializeToElement(AlphaCoverageCutoff, AssetJsonContext.Default.Single),
        ["compression"] = JsonSerializer.SerializeToElement(Lower(Compression), AssetJsonContext.Default.String),
    };

    /// <summary>The colour space for a usage: <paramref name="colorUsage"/> is true for albedo/emission slots.</summary>
    public TextureColorSpace ResolveColorSpace(bool colorUsage) => ColorSpace switch
    {
        TextureImportColorSpace.Srgb => TextureColorSpace.Srgb,
        TextureImportColorSpace.Linear => TextureColorSpace.Linear,
        _ => colorUsage ? TextureColorSpace.Srgb : TextureColorSpace.Linear,
    };

    /// <summary>The colour space for <paramref name="slot"/>: albedo is colour, everything else data.</summary>
    public TextureColorSpace ResolveColorSpace(TextureSlot slot) => ResolveColorSpace(colorUsage: slot is TextureSlot.Albedo or TextureSlot.Canvas);

    /// <summary>
    /// The block format <see cref="Compression"/> asks for in <paramref name="slot"/>, viewed in the slot's colour space,
    /// or null for RGBA8. <paramref name="problem"/> says why a requested format does not fit the slot (BC5 or BC4 for
    /// colour), in which case the result is null.
    /// </summary>
    public Silk.NET.Vulkan.Format? ResolveFormat(TextureSlot slot, out string? problem)
    {
        problem = null;
        if (Compression == TextureCompressionMode.None || slot == TextureSlot.Canvas)
            return null;
        var srgb = ResolveColorSpace(slot) == TextureColorSpace.Srgb;
        var bc7 = srgb ? Silk.NET.Vulkan.Format.BC7SrgbBlock : Silk.NET.Vulkan.Format.BC7UnormBlock;
        switch (Compression)
        {
            case TextureCompressionMode.Auto:
                return slot == TextureSlot.Normal ? Silk.NET.Vulkan.Format.BC5UnormBlock : bc7;
            case TextureCompressionMode.Bc7:
                return bc7;
            case TextureCompressionMode.Bc5 when slot != TextureSlot.Albedo:
                return Silk.NET.Vulkan.Format.BC5UnormBlock;
            case TextureCompressionMode.Bc4 when slot == TextureSlot.Data:
                return Silk.NET.Vulkan.Format.BC4UnormBlock;
            default:
                problem = $"compression '{Lower(Compression)}' does not hold a {Lower(slot)} texture";
                return null;
        }
    }

    /// <summary>Sampler parameters for these settings.</summary>
    public TextureSampling ToSampling() => new(
        Filter == TextureFilter.Nearest ? Silk.NET.Vulkan.Filter.Nearest : Silk.NET.Vulkan.Filter.Linear,
        Wrap switch
        {
            TextureWrap.Clamp => Silk.NET.Vulkan.SamplerAddressMode.ClampToEdge,
            TextureWrap.Mirror => Silk.NET.Vulkan.SamplerAddressMode.MirroredRepeat,
            _ => Silk.NET.Vulkan.SamplerAddressMode.Repeat,
        })
    {
        MaxAnisotropy = Anisotropy,
    };

    private static TextureImportSettings Unknown(TextureImportSettings settings, string key, string? where)
    {
        Log.Warning($"[Import] {where ?? "texture"}: unknown setting '{key}'; ignored.");
        return settings;
    }

    internal static T ParseEnum<T>(JsonElement value) where T : struct, Enum =>
        Enum.TryParse<T>(value.GetString(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new FormatException($"expected one of {string.Join(", ", Enum.GetNames<T>()).ToLowerInvariant()}");

    private static string Lower<T>(T value) where T : struct, Enum => value.ToString().ToLowerInvariant();
}

/// <summary>
/// A 2D image used by materials and sprites (Godot's <c>Texture2D</c>). Image files (PNG, JPEG, TGA, BMP) load
/// through <see cref="ResourceLoader"/> with the import settings of their <c>.mfmeta</c> sidecar; scenes reference
/// them by UID like any external resource. Pixels are decoded on the CPU when first needed (StbImageSharp) and
/// uploaded by the render server — once per colour space a usage asks for (sRGB albedo, UNORM normal map) — with
/// GPU-generated mipmaps.
/// </summary>
/// <remarks>
/// Textures created in code (<see cref="FromPixels"/>, <see cref="FromEncoded"/>) are not saved with scenes; only
/// file-backed (external) textures persist, as references.
/// </remarks>
[EditorIcon("photo")]
public class Texture2D : Resource
{
    private string? _filePath;     // absolute path of an image file
    private byte[]? _encoded;      // PNG/JPEG/... bytes (embedded model textures)
    private byte[]? _pixels;       // decoded RGBA8 (code-created textures keep theirs)
    private int _width, _height;
    private bool _sizeKnown;
    private TextureImportSettings _settings = TextureImportSettings.Default;
    private int _version = 1;
    private SubViewport? _viewport; // a sub-viewport's colour target (Godot's ViewportTexture)
    private object? _clipGroup;  // a clip-children group's target (the canvas server's)
    private System.Numerics.Vector2 _clipSize;
    private Func<GpuImage?>? _gpuSource; // an engine-owned GPU image (a UiPanel3D's), borrowed by 3D materials
    private Ktx2.Header? _ktx2;          // a KTX2 file's header (read with the size)

    /// <summary>The import settings (colour space, mipmaps, sampler). Changing them re-uploads the texture.</summary>
    public TextureImportSettings ImportSettings
    {
        get => _settings;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value == _settings) return;
            _settings = value;
            Touch();
        }
    }

    /// <summary>Changes whenever the pixels or settings change.</summary>
    public int Version => _version;

    /// <summary>Width in pixels (reads the image header on first use).</summary>
    /// <summary>(<see cref="Width"/>, <see cref="Height"/>) in pixels.</summary>
    public System.Numerics.Vector2 Size => new(Width, Height);

    public int Width
    {
        get
        {
            EnsureSize();
            return _width;
        }
    }

    /// <summary>Height in pixels (reads the image header on first use).</summary>
    public int Height
    {
        get
        {
            EnsureSize();
            return _height;
        }
    }

    /// <summary>The absolute path of the image file behind the texture (null for code-created, encoded or viewport textures).</summary>
    internal string? SourceFilePath => _filePath;

    /// <summary>True for a texture backed by a <c>.ktx2</c> file: its levels upload as stored (ADR 0301).</summary>
    public bool IsKtx2 => Ktx2.IsKtx2Path(_filePath);

    /// <summary>A KTX2 texture's stored format, sRGB or UNORM as the file says (null for other textures).</summary>
    internal Silk.NET.Vulkan.Format? Ktx2Format
    {
        get
        {
            EnsureSize();
            return _ktx2?.Format;
        }
    }

    /// <summary>Levels a KTX2 texture's file stores (0 for other textures).</summary>
    internal int Ktx2Levels
    {
        get
        {
            EnsureSize();
            return _ktx2?.Levels.Length ?? 0;
        }
    }

    /// <summary>
    /// The name of the KTX2 file an export cooks <paramref name="sourcePath"/> into for <paramref name="slot"/>
    /// (<c>rock.png</c> → <c>rock.png.albedo.ktx2</c>; ADR 0301).
    /// </summary>
    public static string CookedFileName(string sourcePath, TextureSlot slot) =>
        $"{sourcePath}.{slot.ToString().ToLowerInvariant()}{Ktx2.Extension}";

    /// <summary>The cooked KTX2 file of this texture for <paramref name="slot"/> when the content has one, else null.</summary>
    internal string? CookedPath(TextureSlot slot)
    {
        if (_filePath is null || IsKtx2 || slot == TextureSlot.Canvas)
            return null;
        var path = CookedFileName(_filePath, slot);
        return ContentFiles.Exists(path) ? path : null;
    }

    /// <summary>
    /// True when <paramref name="sourcePath"/> is gone but an export cooked it (<see cref="CookedFileName"/>): it still loads
    /// as a texture. Loaders that check a file exists ask this too.
    /// </summary>
    public static bool IsCookedSource(string sourcePath) =>
        !ContentFiles.Exists(sourcePath) && !Ktx2.IsKtx2Path(sourcePath) && (ContentFiles.Exists(CookedFileName(sourcePath, TextureSlot.Albedo))
            || ContentFiles.Exists(CookedFileName(sourcePath, TextureSlot.Normal)) || ContentFiles.Exists(CookedFileName(sourcePath, TextureSlot.Data)));

    /// <summary>Any cooked file of this texture (albedo, normal, data in that order), or null.</summary>
    internal string? AnyCookedPath() => CookedPath(TextureSlot.Albedo) ?? CookedPath(TextureSlot.Normal) ?? CookedPath(TextureSlot.Data);

    // The source image is gone (an export cooked it): sizes and CPU pixels come from a cooked file.
    private string? CookedOnly => _filePath is not null && !IsKtx2 && !IsSvg && !ContentFiles.Exists(_filePath) ? AnyCookedPath() : null;

    /// <summary>Reads a KTX2 texture's levels from its file (<see cref="Ktx2"/>).</summary>
    internal CompressedImage ReadKtx2() =>
        IsKtx2 ? Ktx2.Read(_filePath!) : throw new InvalidOperationException($"{this} is not a KTX2 file.");

    /// <summary>A code-created texture's pixels (<see cref="FromPixels"/>; not generated ones), or null.</summary>
    internal (byte[] Rgba, int Width, int Height)? CodePixels => _pixels is { } pixels && GetType() == typeof(Texture2D) ? (pixels, _width, _height) : null;

    /// <summary>A texture backed by an image file (path resolved by <see cref="AssetDatabase.Current"/>).</summary>
    public static Texture2D FromFile(string path, TextureImportSettings? settings = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var fullPath = AssetDatabase.Current.ToAbsolutePath(path);
        if (!ContentFiles.Exists(fullPath) && !ContentFiles.Exists(CookedFileName(fullPath, TextureSlot.Albedo)) &&
            !ContentFiles.Exists(CookedFileName(fullPath, TextureSlot.Normal)) && !ContentFiles.Exists(CookedFileName(fullPath, TextureSlot.Data)))
            throw new FileNotFoundException($"Image not found: '{path}'.", fullPath);
        var texture = new Texture2D { _filePath = fullPath, _settings = settings ?? TextureImportSettings.Default };
        ImagePrefetch.OnTextureCreated(texture); // ADR 0183: during an async scene load, decode ahead on a worker
        return texture;
    }

    /// <summary>A texture from encoded image bytes (PNG, JPEG, ...), e.g. embedded in a model file.</summary>
    public static Texture2D FromEncoded(byte[] encoded, TextureImportSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(encoded);
        return new Texture2D { _encoded = encoded, _settings = settings ?? TextureImportSettings.Default };
    }

    /// <summary>
    /// A sub-viewport's rendered colour as a texture (Godot's <c>ViewportTexture</c>, <see cref="SubViewport.GetTexture"/>):
    /// canvas items sample the target the canvas server drew this frame, 3D materials the view's image (ADR 0216: a 3D
    /// view's current frame, a 2D view's previous one); its size follows the sub-viewport. It has no CPU pixels.
    /// </summary>
    public static Texture2D FromViewport(SubViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        return new Texture2D { _viewport = viewport, ResourceName = viewport.Name };
    }

    /// <summary>The sub-viewport this texture shows (<see cref="FromViewport"/>), or null.</summary>
    public SubViewport? Viewport => _viewport;

    /// <summary>The clip-children owner whose group target this texture shows (internal to the canvas server), or null.</summary>
    internal object? ClipGroup => _clipGroup;

    /// <summary>
    /// A texture over an engine-owned GPU image (G11.5: a <see cref="UiPanel3D"/>'s): 3D materials sample whatever image
    /// <paramref name="source"/> returns each frame (null: nothing yet), through an sRGB view for colour slots, with the
    /// image's mips; the image must be <c>R8G8B8A8_UNORM</c> created <c>MUTABLE_FORMAT</c>, sampled in
    /// <c>SHADER_READ_ONLY_OPTIMAL</c>. It has no CPU pixels; <see cref="SetGpuSourceSize"/> keeps its size current.
    /// </summary>
    internal static Texture2D FromGpuSource(Func<GpuImage?> source, int width, int height, string name)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new Texture2D
        {
            _gpuSource = source,
            _width = Math.Max(1, width),
            _height = Math.Max(1, height),
            _sizeKnown = true,
            _settings = TextureImportSettings.Default with { Wrap = TextureWrap.Clamp }, // no bleed across the edges
            ResourceName = name,
        };
    }

    /// <summary>The GPU image source of a <see cref="FromGpuSource"/> texture, or null.</summary>
    internal Func<GpuImage?>? GpuSource => _gpuSource;

    /// <summary>A viewport, clip-group or GPU-sourced texture: there are no CPU pixels to decode, pack or bake.</summary>
    internal bool IsGpuOnly => _viewport is not null || _clipGroup is not null || _gpuSource is not null;

    /// <summary>The size a <see cref="FromGpuSource"/> texture reports (its source image's, set by its owner).</summary>
    internal void SetGpuSourceSize(int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
    }

    /// <summary>The texture of <paramref name="owner"/>'s clip-children group target, sized like the canvas target.</summary>
    internal static Texture2D ForClipGroup(CanvasItem owner, System.Numerics.Vector2 size)
    {
        var texture = owner.ClipGroupTexture ??= ForGroup(owner, owner.Name);
        texture._clipSize = size;
        return texture;
    }

    /// <summary>The texture of the target of a <see cref="CanvasPass.Group"/>.</summary>
    internal static Texture2D ForGroup(object group, string name) => new() { _clipGroup = group, ResourceName = name };

    /// <summary>The size of the target, which is the canvas's.</summary>
    internal void SetGroupSize(System.Numerics.Vector2 size) => _clipSize = size;

    /// <summary>A texture from tightly packed RGBA8 pixels (copied).</summary>
    public static Texture2D FromPixels(int width, int height, ReadOnlySpan<byte> rgba, TextureImportSettings? settings = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (rgba.Length != width * height * 4)
            throw new ArgumentException($"Expected {width * height * 4} bytes of RGBA8 pixels, got {rgba.Length}.", nameof(rgba));
        var texture = new Texture2D
        {
            _pixels = rgba.ToArray(),
            _width = width,
            _height = height,
            _sizeKnown = true,
            _settings = settings ?? TextureImportSettings.Default,
        };
        ImagePrefetch.OnTextureCreated(texture); // ADR 0183: during an async scene load, build coverage mips ahead
        return texture;
    }

    /// <summary>Re-reads a file-backed texture (after the file changed on disk); users re-upload it.</summary>
    /// <summary>
    /// A texture from <paramref name="bitmap"/>'s pixels (copied). Defaults to a data texture: no colour conversion, no
    /// mipmaps, clamped (code-made maps and masks); pass <paramref name="settings"/> for anything else.
    /// </summary>
    public static Texture2D FromBitmap(Bitmap bitmap, TextureImportSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        return FromPixels(bitmap.Width, bitmap.Height, bitmap.Data, settings ?? DataTexture);
    }

    /// <summary>Replaces this code-created texture's pixels with <paramref name="bitmap"/>'s (same size).</summary>
    public void SetPixels(Bitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        SetPixels(bitmap.Data);
    }

    private static readonly TextureImportSettings DataTexture = new() { ColorSpace = TextureImportColorSpace.Linear, Mipmaps = false, Wrap = TextureWrap.Clamp };

    /// <summary>
    /// Replaces the pixels of a code-created texture (Godot's <c>ImageTexture.update</c>): same size, RGBA8. Renderers
    /// re-upload it on the next frame (the <see cref="Version"/> changes).
    /// </summary>
    public void SetPixels(ReadOnlySpan<byte> rgba)
    {
        if (_pixels is null)
            throw new InvalidOperationException("Only textures created with FromPixels can be updated.");
        if (rgba.Length != _pixels.Length)
            throw new ArgumentException($"Expected {_pixels.Length} bytes of RGBA8 pixels ({_width}×{_height}), got {rgba.Length}.", nameof(rgba));
        rgba.CopyTo(_pixels);
        Touch();
    }

    public void Reload()
    {
        if (_filePath is null)
            return;
        _sizeKnown = false;
        _ktx2 = null;
        Touch();
    }

    /// <summary>
    /// Decodes the RGBA8 pixels. File-backed and encoded textures decode on every call (the CPU copy is not
    /// kept once uploaded); code-created ones return their pixels.
    /// </summary>
    public (byte[] Rgba, int Width, int Height) DecodePixels() => DecodePixels(shared: false);

    /// <summary>
    /// <see cref="DecodePixels()"/> for callers that only read the pixels (GPU uploads, resampling): an image an
    /// asynchronous scene load already decoded (<see cref="ImagePrefetch"/>, ADR 0183) comes back without a copy.
    /// </summary>
    internal (byte[] Rgba, int Width, int Height) DecodePixelsReadOnly() => DecodePixels(shared: true);

    private (byte[] Rgba, int Width, int Height) DecodePixels(bool shared)
    {
        Generate();
        if (IsGpuOnly)
            throw new InvalidOperationException("A viewport or GPU-sourced texture has no CPU pixels (it is a GPU image).");
        if (_pixels is not null)
            return (_pixels, _width, _height);

        if (_encoded is null && _filePath is not null && !IsSvg && ImagePrefetch.TryGet(_filePath, _settings.FixAlphaBorder, out var prefetched))
        {
            (_width, _height, _sizeKnown) = (prefetched.Width, prefetched.Height, true);
            return (shared ? prefetched.Rgba : (byte[])prefetched.Rgba.Clone(), _width, _height);
        }

        byte[] data;
        if (IsKtx2 || CookedOnly is not null)
        {
            // ADR 0301: no source image: the stored blocks decode on the CPU (lossy, said once).
            var image = IsKtx2 ? ReadKtx2() : Ktx2.Read(CookedOnly!);
            CompressedTextures.WarnOnce($"[Texture] {this} has no source image: its CPU pixels are decoded from {image.Format} blocks (lossy).",
                $"lossy:{_filePath}");
            (data, _width, _height) = TextureCompression.DecodeTopLevel(image);
            _sizeKnown = true;
            return (data, _width, _height);
        }

        var bytes = _encoded ?? ContentFiles.ReadAllBytes(_filePath ?? throw new InvalidOperationException("The texture has no source."));
        if (IsSvg)
        {
            (data, _width, _height) = Svg.Rasterize(bytes, _settings.SvgScale);
            if (_settings.FixAlphaBorder)
                ImageOps.FixAlphaEdges(data, _width, _height);
        }
        else
        {
            (data, _width, _height) = DecodeImage(bytes, _settings.FixAlphaBorder, ResourcePath ?? _filePath);
        }

        _sizeKnown = true;
        return (data, _width, _height);
    }

    /// <summary>Decodes an image file (PNG, JPEG, TGA, BMP) to RGBA8 as a file-backed texture does. Thread-safe.</summary>
    internal static (byte[] Rgba, int Width, int Height) DecodeImageFile(string fullPath, bool fixAlphaBorder) =>
        DecodeImage(ContentFiles.ReadAllBytes(fullPath), fixAlphaBorder, fullPath);

    private static (byte[] Rgba, int Width, int Height) DecodeImage(byte[] bytes, bool fixAlphaBorder, string? name)
    {
        var image = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha)
                    ?? throw new InvalidDataException($"Could not decode '{name ?? "embedded image"}'.");
        if (fixAlphaBorder)
            ImageOps.FixAlphaEdges(image.Data, image.Width, image.Height);
        return (image.Data, image.Width, image.Height);
    }

    // SVG sources are rasterised by mfsvg (ADR 0112); everything else is decoded by StbImageSharp.
    private bool IsSvg => _filePath is not null && _filePath.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ||
                          _encoded is { Length: > 4 } e && LooksLikeSvg(e);

    private static bool LooksLikeSvg(byte[] bytes)
    {
        var head = System.Text.Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 256));
        return head.Contains("<svg", StringComparison.Ordinal);
    }

    private void EnsureSize()
    {
        Generate();
        if (_clipGroup is not null)
        {
            _width = Math.Max(1, (int)_clipSize.X);
            _height = Math.Max(1, (int)_clipSize.Y);
            return;
        }

        if (_viewport is not null)
        {
            _width = Math.Max(1, _viewport.Width);
            _height = Math.Max(1, _viewport.Height);
            return;
        }

        if (_sizeKnown)
            return;
        try
        {
            ImageInfo? info;
            if (IsKtx2 || CookedOnly is not null)
            {
                var header = ReadKtx2Header(CookedOnly ?? _filePath!);
                if (IsKtx2)
                    _ktx2 = header;
                (_width, _height) = (header.Width, header.Height);
                info = null;
            }
            else if (IsSvg)
            {
                (_width, _height) = Svg.PixelSize(_encoded ?? ContentFiles.ReadAllBytes(_filePath!), _settings.SvgScale);
                info = null;
            }
            else if (_encoded is not null)
            {
                using var stream = new MemoryStream(_encoded, writable: false);
                info = ImageInfo.FromStream(stream);
            }
            else if (_filePath is not null)
            {
                using var stream = ContentFiles.OpenRead(_filePath);
                info = ImageInfo.FromStream(stream);
            }
            else
            {
                info = null;
            }

            if (info is { } i)
            {
                _width = i.Width;
                _height = i.Height;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            Log.Warning($"[Texture] Cannot read the size of '{ResourcePath ?? _filePath}': {e.Message}");
        }

        _sizeKnown = true;
    }

    // A KTX2 header and level index: the first bytes suffice (80-byte header, 24 bytes per level, then the descriptor).
    private static Ktx2.Header ReadKtx2Header(string path)
    {
        using var stream = ContentFiles.OpenRead(path);
        var head = new byte[4096];
        var read = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return Ktx2.ReadHeader(head.AsSpan(0, read), path);
    }

    /// <summary>Generated textures (<see cref="GradientTexture2D"/>) build their pixels here, before size or pixels are read.</summary>
    private protected virtual void Generate()
    {
    }

    /// <summary>Sets a generated texture's pixels (RGBA8, tightly packed); the caller has already marked the change.</summary>
    private protected void SetGenerated(byte[] rgba, int width, int height)
    {
        _pixels = rgba;
        _width = width;
        _height = height;
        _sizeKnown = true;
    }

    /// <summary>Bumps <see cref="Version"/> so renderers re-upload (a generated texture's settings changed).</summary>
    private protected void MarkChanged() => Touch();

    private void Touch()
    {
        _version++;
        EmitChanged();
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"Texture2D ({ResourcePath ?? (_filePath is not null ? Path.GetFileName(_filePath) : "memory")})");
}
