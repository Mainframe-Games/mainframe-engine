using System.Diagnostics;
using System.Runtime.CompilerServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Packs a <see cref="TerrainSplatMaterial3D"/>'s layers into the texture arrays its shader samples (ADR 0156), one layer
/// per <see cref="TerrainLayer"/>, every image at <see cref="TerrainSplatMaterial3D.LayerTextureSize"/>². CPU only:
/// unit-testable without a device.
/// </summary>
/// <remarks>
/// RGBA8 (<see cref="Pack(IReadOnlyList{TerrainLayer?}, int)"/>): albedo (sRGB, height in alpha), normal and ORM (linear),
/// every image resampled (box filter down, wrapping bilinear up, so tiling stays seamless), mips generated on the GPU; the
/// shader reads the height through a view of the albedo's alpha. Block-compressed (ADR 0301,
/// <see cref="PackCompressed"/>), when every layer texture asks for compression: albedo BC7 sRGB, normal BC5, ORM BC7
/// UNORM and a fourth BC4 height array, built from each texture's own encoded chain (a square texture of
/// <c>size × 2ᵏ</c> gives its levels k and down, block for block; other sizes are resampled and encoded, with a
/// warning). It runs on the thread pool (<see cref="PackAsync"/>).
/// </remarks>
internal static partial class TerrainLayerPacker
{
    /// <summary>
    /// The packed arrays (every one <c>size × size × max(layers, 1)</c>). <see cref="Height"/> is null for RGBA8 arrays,
    /// whose albedo alpha holds the height.
    /// </summary>
    public readonly record struct Packed(Texture2DArray Albedo, Texture2DArray Normal, Texture2DArray Orm, Texture2DArray? Height = null);

    /// <summary>The formats of block-compressed arrays.</summary>
    public const Format AlbedoFormat = Format.BC7SrgbBlock, NormalFormat = Format.BC5UnormBlock, OrmFormat = Format.BC7UnormBlock,
        HeightFormat = Format.BC4UnormBlock;

    private static readonly ConditionalWeakTable<TerrainSplatMaterial3D, PendingPack> Pending = [];

    private sealed record PendingPack(int Stamp, Task<Packed> Task);

    /// <summary>Albedo of a layer without one: white (the tint colours it).</summary>
    public static readonly byte[] DefaultAlbedo = [255, 255, 255, 255];

    /// <summary>Normal of a layer without one: flat.</summary>
    public static readonly byte[] DefaultNormal = [128, 128, 255, 255];

    /// <summary>ORM of a layer without one: occlusion 1, roughness 0.9, metallic 0.</summary>
    public static readonly byte[] DefaultOrm = [255, 230, 0, 255];

    /// <summary>Height of a layer with no height source.</summary>
    public const byte DefaultHeight = 128;

    private static readonly TextureImportSettings AlbedoSettings = new() { ColorSpace = TextureImportColorSpace.Srgb, Mipmaps = true, Wrap = TextureWrap.Repeat };
    private static readonly TextureImportSettings DataSettings = new() { ColorSpace = TextureImportColorSpace.Linear, Mipmaps = true, Wrap = TextureWrap.Repeat };

    /// <summary>
    /// While a scene load warms up (<see cref="ImagePrefetch.Defer"/>): true when a layer texture of
    /// <paramref name="material"/> is still decoding on the pool (each undecoded one is queued now), or its compressed
    /// arrays are still packing there (started now), so the chunk waits.
    /// </summary>
    public static bool Defer(TerrainSplatMaterial3D material, IVulkanContext? ctx = null, int streamedSize = 0)
    {
        if (ImagePrefetch.AcceptingLate && UsesCompression(material, ctx))
            return streamedSize > 0
                ? !PrepareStreamedAsync(material, ContentStamp(material), streamedSize).IsCompleted
                : !PackAsync(material, ContentStamp(material)).IsCompleted;
        var deferred = false;
        for (var i = 0; i < material.LayerCount; i++)
        {
            if (material.Layers[i] is not { } layer)
                continue;
            deferred |= layer.Albedo is { } albedo && ImagePrefetch.Defer(albedo);
            deferred |= layer.Normal is { } normal && ImagePrefetch.Defer(normal);
            deferred |= layer.Orm is { } orm && ImagePrefetch.Defer(orm);
            deferred |= layer.Height is { } height && ImagePrefetch.Defer(height);
        }

        return deferred;
    }

    /// <summary>
    /// Whether <paramref name="material"/>'s arrays are block-compressed: it has layer textures, every one asks for
    /// compression (<see cref="TextureImportSettings.Compression"/> not none), the encoder is available and
    /// <paramref name="ctx"/> (when given) samples the four formats. A material that mixes compressed and uncompressed
    /// textures stays RGBA8, with a warning.
    /// </summary>
    public static bool UsesCompression(TerrainSplatMaterial3D material, IVulkanContext? ctx)
    {
        int asking = 0, plain = 0;
        for (var i = 0; i < material.LayerCount; i++)
        {
            if (material.Layers[i] is not { } layer)
                continue;
            Count(layer.Albedo, ref asking, ref plain);
            Count(layer.Normal, ref asking, ref plain);
            Count(layer.Orm, ref asking, ref plain);
            Count(layer.Height, ref asking, ref plain);
        }

        if (asking == 0)
            return false;
        if (plain > 0)
        {
            CompressedTextures.WarnOnce($"[Terrain] {material}: {asking} layer textures ask for compression and {plain} do not; " +
                                        "its arrays stay RGBA8 (one format per array).", $"terrain-mixed:{RuntimeHelpers.GetHashCode(material)}");
            return false;
        }

        if (!TextureCompression.IsAvailable)
        {
            CompressedTextures.WarnOnce($"[Terrain] Block compression is unavailable ({TextureCompression.Problem}): terrain arrays stay RGBA8.", "terrain-encoder");
            return false;
        }

        if (ctx is not null && !(ctx.SupportsSampledFormat(AlbedoFormat) && ctx.SupportsSampledFormat(NormalFormat)
                                  && ctx.SupportsSampledFormat(OrmFormat) && ctx.SupportsSampledFormat(HeightFormat)))
        {
            CompressedTextures.WarnOnce("[Terrain] The device cannot sample BC7, BC5 and BC4: terrain arrays stay RGBA8.", "terrain-device");
            return false;
        }

        return true;

        static void Count(Texture2D? texture, ref int asking, ref int plain)
        {
            if (texture is null)
                return;
            if (texture.IsKtx2 || texture.ImportSettings.Compression != TextureCompressionMode.None)
                asking++;
            else
                plain++;
        }
    }

    /// <summary>
    /// <see cref="PackCompressed"/> of <paramref name="material"/>'s layers on the thread pool, shared while its content
    /// stamp stays <paramref name="stamp"/> (a scene load starts it early; the renderer takes the result).
    /// </summary>
    public static Task<Packed> PackAsync(TerrainSplatMaterial3D material, int stamp)
    {
        if (Pending.TryGetValue(material, out var pending) && pending.Stamp == stamp)
            return pending.Task;
        var layers = Snapshot(material);
        var size = WholeSize(material);
        var task = Task.Run(() => PackCompressed(layers, size));
        Pending.AddOrUpdate(material, new PendingPack(stamp, task));
        return task;
    }

    /// <summary>Forgets <paramref name="material"/>'s finished pack (the renderer took it).</summary>
    public static void Taken(TerrainSplatMaterial3D material)
    {
        Pending.Remove(material);
        PendingStreamed.Remove(material);
    }

    /// <summary>The largest layer size packed whole: larger <see cref="TerrainSplatMaterial3D.LayerTextureSize"/>s need streaming.</summary>
    public const int MaxWholeSize = 4096;

    /// <summary><paramref name="material"/>'s layer size when its arrays are packed whole (at most <see cref="MaxWholeSize"/>).</summary>
    public static int WholeSize(TerrainSplatMaterial3D material) => Math.Min(material.LayerTextureSize, MaxWholeSize);

    private static TerrainLayer?[] Snapshot(TerrainSplatMaterial3D material)
    {
        var layers = new TerrainLayer?[material.LayerCount];
        for (var i = 0; i < layers.Length; i++)
            layers[i] = material.Layers[i];
        return layers;
    }

    /// <summary>Packs <paramref name="material"/>'s first <see cref="TerrainSplatMaterial3D.LayerCount"/> layers as RGBA8.</summary>
    public static Packed Pack(TerrainSplatMaterial3D material)
    {
        return Pack(Snapshot(material), WholeSize(material));
    }

    /// <summary>
    /// Block-compressed arrays of <paramref name="layers"/> at <paramref name="size"/>² with full mip chains: albedo
    /// <see cref="AlbedoFormat"/>, normal <see cref="NormalFormat"/>, ORM <see cref="OrmFormat"/> and height
    /// <see cref="HeightFormat"/> (the height's red, else the albedo's alpha, else the ORM's occlusion, else
    /// <see cref="DefaultHeight"/>). Needs the encoder.
    /// </summary>
    public static Packed PackCompressed(IReadOnlyList<TerrainLayer?> layers, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var started = Stopwatch.GetTimestamp();
        var count = Math.Max(layers.Count, 1);
        var albedo = new CompressedImage[count];
        var normal = new CompressedImage[count];
        var orm = new CompressedImage[count];
        var height = new CompressedImage[count];
        for (var i = 0; i < count; i++)
        {
            var layer = i < layers.Count ? layers[i] : null;
            albedo[i] = LayerLevels(layer?.Albedo, TextureSlot.Albedo, AlbedoFormat, size, DefaultAlbedo);
            normal[i] = LayerLevels(layer?.Normal, TextureSlot.Normal, NormalFormat, size, DefaultNormal);
            orm[i] = LayerLevels(layer?.Orm, TextureSlot.Data, OrmFormat, size, DefaultOrm);
            height[i] = HeightLevels(layer, size);
        }

        var packed = new Packed(
            new Texture2DArray(Stack(albedo), AlbedoSettings),
            new Texture2DArray(Stack(normal), DataSettings),
            new Texture2DArray(Stack(orm), DataSettings),
            new Texture2DArray(Stack(height), DataSettings));
        Log.Info($"[Terrain] Packed {count} compressed layers at {size}² in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
        return packed;
    }

    // One layer's full chain in `format`: the texture's own encoded levels when it is square and size × 2ᵏ (levels k and
    // down, no resampling), else its pixels resampled and encoded (cached per size), else a solid block repeated.
    private static CompressedImage LayerLevels(Texture2D? texture, TextureSlot slot, Format format, int size, byte[] fill)
    {
        var levels = MipChain.LevelCount(size, size);
        if (texture is null)
            return Solid(fill, format, size);
        try
        {
            if (texture.Width == texture.Height && texture.Width >= size && texture.Width % size == 0
                && int.IsPow2(texture.Width / size) && OwnLevels(texture, slot, format) is { } own)
            {
                var skip = int.Log2(texture.Width / size);
                if (own.Levels >= skip + levels)
                    return Slice(own, skip, levels);
            }

            CompressedTextures.WarnOnce($"[Terrain] Layer texture {texture} ({texture.Width}×{texture.Height}) is not a {size}² × 2ᵏ square " +
                                        $"with its own {format} mips: it is resampled and encoded for the terrain.");
            var key = TextureCache.Key(texture, format, slot, $"terrain{size}");
            if (key is not null && TextureCache.TryRead(key, format, size, size, levels) is { } cached)
                return cached;
            var (rgba, w, h) = texture.DecodePixelsReadOnly();
            var encoded = TextureCompression.Encode(Resample(rgba, w, h, size), size, size, format, mipmaps: true, normalMap: slot == TextureSlot.Normal);
            if (key is not null)
                TextureCache.Write(key, encoded);
            return encoded;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
        {
            Log.Error($"[Terrain] layer texture {texture} cannot be packed: {e.Message}");
            return Solid(fill, format, size);
        }
    }

    // The texture's stored or encoded chain when it is in `format` (KTX2 as stored, an export's cooked file, the cache).
    private static CompressedImage? OwnLevels(Texture2D texture, TextureSlot slot, Format format)
    {
        CompressedImage own;
        if (texture.IsKtx2)
            own = texture.ReadKtx2();
        else if (texture.CookedPath(slot) is { } cooked)
            own = Ktx2.Read(cooked);
        else if (texture.ImportSettings.Mipmaps)
            own = CompressedTextures.LoadOrEncode(texture, format, slot);
        else
            return null;
        return FormatInfo.InColorSpace(own.Format, FormatInfo.IsSrgb(format) ? TextureColorSpace.Srgb : TextureColorSpace.Linear) == format
            ? own.WithFormat(format)
            : null;
    }

    private static CompressedImage HeightLevels(TerrainLayer? layer, int size)
    {
        byte[] heights;
        if (Load(layer?.Height, size) is { } height)
            heights = height;
        else if (Load(layer?.Albedo, size) is { } albedo && !IsOpaque(albedo))
            heights = Channel(albedo, 3);
        else if (Load(layer?.Orm, size) is { } orm)
            heights = orm;
        else
            return Solid([DefaultHeight, 0, 0, 255], HeightFormat, size);
        return TextureCompression.Encode(heights, size, size, HeightFormat, mipmaps: true);

        static byte[] Channel(byte[] rgba, int channel)
        {
            for (var p = 0; p < rgba.Length; p += 4)
                rgba[p] = rgba[p + channel];
            return rgba;
        }
    }

    // A full chain of one colour: one encoded 4 × 4 block, repeated over every level.
    private static CompressedImage Solid(byte[] rgba, Format format, int size)
    {
        var block = TextureCompression.Encode(Fill(rgba, 4), 4, 4, format, mipmaps: false).Data;
        var levels = MipChain.LevelCount(size, size);
        var total = 0L;
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(size, size, level);
            total += (long)FormatInfo.LevelBytes(format, (uint)w, (uint)h);
        }

        var data = new byte[total];
        for (var offset = 0; offset < data.Length; offset += block.Length)
            block.CopyTo(data, offset);
        return new CompressedImage(format, size, size, 1, levels, data);
    }

    // Levels [first, first + count) of a one-layer chain.
    private static CompressedImage Slice(CompressedImage image, int first, int count)
    {
        if (first == 0 && count == image.Levels)
            return image;
        var start = image.LevelOffset(first);
        var end = first + count < image.Levels ? image.LevelOffset(first + count) : (ulong)image.Data.Length;
        var (w, h) = MipChain.LevelSize(image.Width, image.Height, first);
        return new CompressedImage(image.Format, w, h, 1, count, image.Data.AsSpan((int)start, (int)(end - start)).ToArray());
    }

    // One-layer chains of the same format, size and level count as one array (level-major, layers within each level).
    private static CompressedImage Stack(CompressedImage[] layers)
    {
        var first = layers[0];
        var data = new byte[layers.Sum(l => (long)l.Data.Length)];
        var offset = 0;
        for (var level = 0; level < first.Levels; level++)
            foreach (var layer in layers)
            {
                var bytes = layer.Level(level);
                bytes.CopyTo(data.AsSpan(offset));
                offset += bytes.Length;
            }

        return new CompressedImage(first.Format, first.Width, first.Height, layers.Length, first.Levels, data);
    }

    /// <summary>Packs <paramref name="layers"/> (null entries and an empty list pack as default layers) at <paramref name="size"/>².</summary>
    public static Packed Pack(IReadOnlyList<TerrainLayer?> layers, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var count = Math.Max(layers.Count, 1);
        var albedo = new byte[count][];
        var normal = new byte[count][];
        var orm = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            var layer = i < layers.Count ? layers[i] : null;
            normal[i] = Load(layer?.Normal, size) ?? Fill(DefaultNormal, size);
            var ormPixels = Load(layer?.Orm, size);
            orm[i] = ormPixels ?? Fill(DefaultOrm, size);
            albedo[i] = PackAlbedo(Load(layer?.Albedo, size), Load(layer?.Height, size), ormPixels, size);
        }

        return new Packed(
            Texture2DArray.FromImages(size, size, albedo, AlbedoSettings),
            Texture2DArray.FromImages(size, size, normal, DataSettings),
            Texture2DArray.FromImages(size, size, orm, DataSettings));
    }

    /// <summary>
    /// The albedo layer with the height in alpha: <paramref name="height"/>'s red when given; else the albedo's alpha
    /// when it has one (a texel below 255); else the ORM's occlusion; else <see cref="DefaultHeight"/>.
    /// </summary>
    internal static byte[] PackAlbedo(byte[]? albedo, byte[]? height, byte[]? orm, int size)
    {
        var pixels = albedo ?? Fill(DefaultAlbedo, size);
        if (height is not null)
            CopyChannel(height, 0, pixels);
        else if (albedo is null || IsOpaque(albedo))
        {
            if (orm is not null)
                CopyChannel(orm, 0, pixels);
            else
                for (var p = 3; p < pixels.Length; p += 4)
                    pixels[p] = DefaultHeight;
        }

        return pixels;
    }

    /// <summary>
    /// An identity of the packed content: the size, and every layer's textures (reference and version). Layer settings
    /// that do not change pixels (tiling, tint, contrast) do not change it. Allocation-free.
    /// </summary>
    public static int ContentStamp(TerrainSplatMaterial3D material)
    {
        var hash = new HashCode();
        hash.Add(material.LayerTextureSize);
        var count = material.LayerCount;
        hash.Add(count);
        var layers = material.Layers;
        for (var i = 0; i < count; i++)
        {
            var layer = layers[i];
            AddTexture(ref hash, layer?.Albedo);
            AddTexture(ref hash, layer?.Normal);
            AddTexture(ref hash, layer?.Orm);
            AddTexture(ref hash, layer?.Height);
        }

        return hash.ToHashCode();
    }

    private static void AddTexture(ref HashCode hash, Texture2D? texture)
    {
        hash.Add(texture is null ? 0 : RuntimeHelpers.GetHashCode(texture));
        hash.Add(texture?.Version ?? 0);
    }

    // Decoded and resampled to size², or null when absent or undecodable (logged).
    private static byte[]? Load(Texture2D? texture, int size)
    {
        if (texture is null)
            return null;
        try
        {
            var (rgba, width, height) = texture.DecodePixelsReadOnly();
            return Resample(rgba, width, height, size);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException)
        {
            Log.Error($"[Terrain] layer texture {texture} cannot be packed: {e.Message}");
            return null;
        }
    }

    private static byte[] Fill(ReadOnlySpan<byte> rgba, int size)
    {
        var pixels = new byte[size * size * 4];
        for (var p = 0; p < pixels.Length; p += 4)
            rgba.CopyTo(pixels.AsSpan(p, 4));
        return pixels;
    }

    private static bool IsOpaque(byte[] rgba)
    {
        for (var p = 3; p < rgba.Length; p += 4)
            if (rgba[p] != 255)
                return false;
        return true;
    }

    private static void CopyChannel(byte[] source, int channel, byte[] destinationAlpha)
    {
        for (var p = 0; p < destinationAlpha.Length; p += 4)
            destinationAlpha[p + 3] = source[p + channel];
    }

    /// <summary>
    /// <paramref name="rgba"/> (<paramref name="width"/> × <paramref name="height"/>) resampled to
    /// <paramref name="size"/>²: a copy when the size matches, a box average when both sides shrink, else wrapping bilinear.
    /// </summary>
    internal static byte[] Resample(byte[] rgba, int width, int height, int size)
    {
        if (width == size && height == size)
            return (byte[])rgba.Clone();
        var result = new byte[size * size * 4];
        if (width >= size && height >= size)
        {
            for (var y = 0; y < size; y++)
            {
                var y0 = (int)((long)y * height / size);
                var y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * height / size));
                for (var x = 0; x < size; x++)
                {
                    var x0 = (int)((long)x * width / size);
                    var x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * width / size));
                    int r = 0, g = 0, b = 0, a = 0;
                    for (var sy = y0; sy < y1; sy++)
                        for (var sx = x0; sx < x1; sx++)
                        {
                            var s = (sy * width + sx) * 4;
                            r += rgba[s];
                            g += rgba[s + 1];
                            b += rgba[s + 2];
                            a += rgba[s + 3];
                        }

                    var n = (x1 - x0) * (y1 - y0);
                    var d = (y * size + x) * 4;
                    result[d] = (byte)((r + n / 2) / n);
                    result[d + 1] = (byte)((g + n / 2) / n);
                    result[d + 2] = (byte)((b + n / 2) / n);
                    result[d + 3] = (byte)((a + n / 2) / n);
                }
            }

            return result;
        }

        for (var y = 0; y < size; y++)
        {
            // Texel centres map to texel centres; neighbours wrap (the layers tile).
            var fy = (y + 0.5f) * height / size - 0.5f;
            var iy = (int)MathF.Floor(fy);
            var ty = fy - iy;
            var ya = Wrap(iy, height);
            var yb = Wrap(iy + 1, height);
            for (var x = 0; x < size; x++)
            {
                var fx = (x + 0.5f) * width / size - 0.5f;
                var ix = (int)MathF.Floor(fx);
                var tx = fx - ix;
                var xa = Wrap(ix, width);
                var xb = Wrap(ix + 1, width);
                var d = (y * size + x) * 4;
                for (var c = 0; c < 4; c++)
                {
                    var top = rgba[(ya * width + xa) * 4 + c] * (1f - tx) + rgba[(ya * width + xb) * 4 + c] * tx;
                    var bottom = rgba[(yb * width + xa) * 4 + c] * (1f - tx) + rgba[(yb * width + xb) * 4 + c] * tx;
                    result[d + c] = (byte)Math.Clamp(MathF.Round(top * (1f - ty) + bottom * ty), 0f, 255f);
                }
            }
        }

        return result;
    }

    private static int Wrap(int i, int n) => ((i % n) + n) % n;
}
