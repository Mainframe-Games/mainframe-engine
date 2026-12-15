using System.Diagnostics;
using System.Runtime.CompilerServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Texture streaming phase 3 (ADR 0302): the sources of a material's streamed layer arrays. The renderer reads only the
/// tail of each layer with the scene and the finer levels as they are requested, so every layer needs its full chain in
/// the array's format as a KTX2 file: the texture's own (a KTX2 source, an export's cooked file, or its texture-cache
/// entry, from level k when it is a square of <c>size × 2ᵏ</c>), else its pixels resampled and encoded once into the
/// texture cache. Heights are always encoded (cached the same way); layers without a texture are one repeated block.
/// </summary>
internal static partial class TerrainLayerPacker
{
    /// <summary>One layer of a streamed array: a KTX2 file whose level <c>l + Skip</c> is the array's level <c>l</c>, or a solid block.</summary>
    public sealed record StreamedLayer(string? Path, int Skip, byte[]? Solid);

    /// <summary>A streamed material's layers at <see cref="Size"/>²: <c>Maps[map][layer]</c>, maps in <see cref="StreamedFormats"/> order.</summary>
    public sealed record StreamedSources(int Size, StreamedLayer[][] Maps);

    /// <summary>The streamed arrays' formats: albedo, normal, ORM, height.</summary>
    public static readonly Format[] StreamedFormats = [AlbedoFormat, NormalFormat, OrmFormat, HeightFormat];

    /// <summary>Sampling of the albedo array (its sampler is the one the splat set binds) and of the others.</summary>
    public static TextureSampling AlbedoSampling => AlbedoSettings.ToSampling();

    public static TextureSampling DataSampling => DataSettings.ToSampling();

    private static readonly ConditionalWeakTable<TerrainSplatMaterial3D, PendingSources> PendingStreamed = [];

    private sealed record PendingSources(int Stamp, Task<StreamedSources?> Task);

    /// <summary>
    /// <see cref="PrepareStreamed"/> of <paramref name="material"/>'s layers at <paramref name="size"/>² on the thread
    /// pool, shared while its content stamp stays <paramref name="stamp"/>.
    /// </summary>
    public static Task<StreamedSources?> PrepareStreamedAsync(TerrainSplatMaterial3D material, int stamp, int size)
    {
        if (PendingStreamed.TryGetValue(material, out var pending) && pending.Stamp == stamp)
            return pending.Task;
        var layers = Snapshot(material);
        var task = Task.Run(() => PrepareStreamed(layers, size));
        PendingStreamed.AddOrUpdate(material, new PendingSources(stamp, task));
        return task;
    }

    /// <summary>
    /// The KTX2 source of every layer of the four arrays at <paramref name="size"/>², encoding into the texture cache what
    /// has no chain of its own yet. Null when one cannot stream (an encoded layer and no texture cache): the arrays are then
    /// packed whole. Needs the encoder.
    /// </summary>
    public static StreamedSources? PrepareStreamed(IReadOnlyList<TerrainLayer?> layers, int size)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(size);
        var started = Stopwatch.GetTimestamp();
        var count = Math.Max(layers.Count, 1);
        var maps = new StreamedLayer[StreamedFormats.Length][];
        for (var m = 0; m < maps.Length; m++)
            maps[m] = new StreamedLayer[count];
        for (var i = 0; i < count; i++)
        {
            var layer = i < layers.Count ? layers[i] : null;
            if (LayerSource(layer?.Albedo, TextureSlot.Albedo, AlbedoFormat, size, DefaultAlbedo) is not { } albedo ||
                LayerSource(layer?.Normal, TextureSlot.Normal, NormalFormat, size, DefaultNormal) is not { } normal ||
                LayerSource(layer?.Orm, TextureSlot.Data, OrmFormat, size, DefaultOrm) is not { } orm ||
                HeightSource(layer, size) is not { } height)
            {
                Log.Warning($"[Terrain] Layer {i} has no streamable source at {size}² (no texture cache): the arrays load whole at " +
                            $"{Math.Min(size, MaxWholeSize)}².");
                return null;
            }

            (maps[0][i], maps[1][i], maps[2][i], maps[3][i]) = (albedo, normal, orm, height);
        }

        Log.Info($"[Terrain] Prepared {count} streamed layers at {size}² in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
        return new StreamedSources(size, maps);
    }

    // As LayerLevels, but a file: the texture's own chain when it is a square of size × 2ᵏ, else a cached encode.
    private static StreamedLayer? LayerSource(Texture2D? texture, TextureSlot slot, Format format, int size, byte[] fill)
    {
        if (texture is null)
            return SolidLayer(fill, format);
        var levels = MipChain.LevelCount(size, size);
        try
        {
            if (texture.Width == texture.Height && texture.Width >= size && texture.Width % size == 0 && int.IsPow2(texture.Width / size)
                && OwnFile(texture, slot, format) is { } own)
            {
                var skip = int.Log2(texture.Width / size);
                if (Chain(own, format, texture.Width) >= skip + levels)
                    return new StreamedLayer(own, skip, null);
            }

            CompressedTextures.WarnOnce($"[Terrain] Layer texture {texture} ({texture.Width}×{texture.Height}) is not a {size}² × 2ᵏ square " +
                                        $"with its own {format} mips: it is resampled and encoded for the terrain.");
            if (TextureCache.Directory is not { } folder || TextureCache.Key(texture, format, slot, $"terrain{size}") is not { } key)
                return null;
            var path = Path.Combine(folder, key);
            if (Chain(path, format, size) != levels)
            {
                var (rgba, w, h) = texture.DecodePixelsReadOnly();
                TextureCache.Write(key, TextureCompression.Encode(Resample(rgba, w, h, size), size, size, format, mipmaps: true,
                    normalMap: slot == TextureSlot.Normal));
            }

            return Chain(path, format, size) == levels ? new StreamedLayer(path, 0, null) : null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException or ArgumentException)
        {
            Log.Error($"[Terrain] layer texture {texture} cannot be packed: {e.Message}");
            return SolidLayer(fill, format);
        }
    }

    // The file holding the texture's own chain (as OwnLevels): its KTX2, an export's cooked file, or its cache entry (encoded
    // now when missing). Null when there is none.
    private static string? OwnFile(Texture2D texture, TextureSlot slot, Format format)
    {
        if (texture.IsKtx2)
            return texture.SourceFilePath;
        if (texture.CookedPath(slot) is { } cooked)
            return cooked;
        if (!texture.ImportSettings.Mipmaps || TextureCache.Directory is not { } folder || TextureCache.Key(texture, format, slot) is not { } key)
            return null;
        var path = Path.Combine(folder, key);
        if (!ContentFiles.Exists(path))
            CompressedTextures.LoadOrEncode(texture, format, slot); // writes the entry
        return ContentFiles.Exists(path) ? path : null;
    }

    // Heights have no chain of their own (HeightLevels picks a channel): one cached encode per layer and size.
    private static StreamedLayer? HeightSource(TerrainLayer? layer, int size)
    {
        if ((layer?.Height ?? layer?.Albedo ?? layer?.Orm) is not { } source)
            return SolidLayer([DefaultHeight, 0, 0, 255], HeightFormat);
        if (TextureCache.Directory is not { } folder)
            return null;
        var variant = $"terrainheight{size}|{Id(layer!.Height)}|{Id(layer.Albedo)}|{Id(layer.Orm)}";
        if (TextureCache.Key(source, HeightFormat, TextureSlot.Data, variant) is not { } key)
            return null;
        var path = Path.Combine(folder, key);
        var levels = MipChain.LevelCount(size, size);
        if (Chain(path, HeightFormat, size) != levels)
            TextureCache.Write(key, HeightLevels(layer, size));
        return Chain(path, HeightFormat, size) == levels ? new StreamedLayer(path, 0, null) : null;

        static string Id(Texture2D? texture) => texture is null ? "-" : TextureCache.Key(texture, HeightFormat, TextureSlot.Data) ?? "?";
    }

    private static StreamedLayer SolidLayer(byte[] rgba, Format format) =>
        new(null, 0, TextureCompression.Encode(Fill(rgba, 4), 4, 4, format, mipmaps: false).Data);

    // Levels of a one-layer KTX2 at `path` that is `size`² in `format` (either colour space); 0 when it is missing or not that.
    private static int Chain(string path, Format format, int size)
    {
        if (ReadKtx2Header(path) is not { } header || header.Layers != 1 || header.Width != size || header.Height != size)
            return 0;
        var space = FormatInfo.IsSrgb(format) ? TextureColorSpace.Srgb : TextureColorSpace.Linear;
        return FormatInfo.InColorSpace(header.Format, space) == format ? header.Levels.Length : 0;
    }

    /// <summary>The KTX2 header of the content file at <paramref name="path"/>, or null when it is missing or not KTX2.</summary>
    internal static Ktx2.Header? ReadKtx2Header(string path)
    {
        if (!ContentFiles.Exists(path))
            return null;
        try
        {
            using var file = ContentFiles.OpenHandle(path);
            return ReadKtx2Header(file, path);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>The header of the KTX2 open in <paramref name="file"/> (throws <see cref="InvalidDataException"/> when it is not one).</summary>
    internal static Ktx2.Header ReadKtx2Header(ContentFileHandle file, string path)
    {
        var head = new byte[(int)Math.Min(ContentFiles.GetInfo(path).Length, 4096)];
        file.Read(0, head);
        return Ktx2.ReadHeader(head, path);
    }
}
