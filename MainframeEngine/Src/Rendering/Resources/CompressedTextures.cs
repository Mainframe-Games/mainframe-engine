using System.Diagnostics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Where a texture's block-compressed levels come from when it is uploaded for a slot (ADR 0301,
/// docs/design/texture-compression.md): a KTX2 file as stored, an export's cooked file for the slot, the per-machine
/// <see cref="TextureCache"/>, an encode a scene load already ran on a worker (<see cref="ImagePrefetch"/>), or an encode
/// now. Null means "upload RGBA8 as before": no compression asked for, the slot cannot hold the format, the encoder is
/// missing, or the device cannot sample the format and the source pixels are at hand.
/// </summary>
internal static class CompressedTextures
{
    private static readonly HashSet<string> Warned = [];

    /// <summary>
    /// The format a file texture is encoded to for <paramref name="slot"/> now (null: no encode: not asked for, a KTX2
    /// file, a cooked file exists, no encoder, or the device lacks the format). Warns once per texture and reason.
    /// </summary>
    public static Format? EncodeFormat(Texture2D texture, TextureSlot slot, IVulkanContext? ctx)
    {
        if (texture.IsKtx2 || texture.SourceFilePath is null || texture.IsGpuOnly)
            return null;
        var format = texture.ImportSettings.ResolveFormat(slot, out var problem);
        if (problem is not null)
            WarnOnce($"[Texture] {texture}: {problem}; it stays RGBA8.");
        if (format is not { } f || texture.AnyCookedPath() is not null) // an export: its cooked files, or a re-encode (Levels)
            return null;
        if (!TextureCompression.IsAvailable)
        {
            WarnOnce($"[Texture] {texture} asks for {f} but block compression is unavailable ({TextureCompression.Problem}); it stays RGBA8.");
            return null;
        }

        if (ctx is not null && !ctx.SupportsSampledFormat(f))
        {
            WarnOnce($"[Texture] The device cannot sample {f}: textures asking for it stay RGBA8.", $"format:{f}");
            return null;
        }

        return f;
    }

    /// <summary>
    /// The levels to upload <paramref name="texture"/> with for <paramref name="slot"/> in <paramref name="colorSpace"/>,
    /// or null for the RGBA8 path. Levels in a format <paramref name="ctx"/> cannot sample come back decoded to RGBA8.
    /// </summary>
    public static CompressedImage? Levels(Texture2D texture, TextureSlot slot, TextureColorSpace colorSpace, IVulkanContext? ctx)
    {
        CompressedImage? levels;
        if (texture.IsKtx2)
            levels = texture.ReadKtx2();
        else if (texture.CookedPath(slot) is { } cooked)
            levels = Ktx2.Read(cooked);
        else if (EncodeFormat(texture, slot, ctx) is { } format)
            levels = ImagePrefetch.TryGetEncoded(texture, format, out var ready) ? ready : LoadOrEncode(texture, format, slot);
        else if (texture.SourceFilePath is { } && !ContentFiles.Exists(texture.SourceFilePath) && texture.AnyCookedPath() is { } other)
            levels = Reencode(texture, slot, other);
        else
            return null;

        if (levels is null)
            return null;
        levels = levels.WithFormat(FormatInfo.InColorSpace(levels.Format, colorSpace));
        if (ctx is null || !levels.IsCompressed || ctx.SupportsSampledFormat(levels.Format))
            return levels;
        if (!TextureCompression.IsAvailable)
            throw new InvalidDataException($"the device cannot sample {levels.Format} and no decoder is available ({TextureCompression.Problem})");
        WarnOnce($"[Texture] The device cannot sample {levels.Format}: such textures are decoded to RGBA8 on the CPU.", $"decode:{levels.Format}");
        return TextureCompression.Decode(levels);
    }

    /// <summary>
    /// The cache entry for <paramref name="texture"/> in <paramref name="format"/>, else an encode of its decoded pixels
    /// (written to the cache). Thread-safe: scene loads call it on workers.
    /// </summary>
    public static CompressedImage LoadOrEncode(Texture2D texture, Format format, TextureSlot slot)
    {
        var settings = texture.ImportSettings;
        var key = TextureCache.Key(texture, format, slot);
        var (width, height) = (texture.Width, texture.Height);
        var levels = settings.Mipmaps ? MipChain.LevelCount(width, height) : 1;
        if (key is not null && TextureCache.TryRead(key, format, width, height, levels) is { } cached)
            return cached;

        var started = Stopwatch.GetTimestamp();
        var (rgba, w, h) = texture.DecodePixelsReadOnly();
        var encoded = TextureCompression.Encode(rgba, w, h, format, settings.Mipmaps, slot == TextureSlot.Normal,
            settings is { Mipmaps: true, PreserveAlphaCoverage: true } ? settings.AlphaCoverageCutoff : 0f);
        Log.Info($"[Texture] Encoded {texture} to {format} ({w}×{h}, {encoded.Levels} levels) in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
        if (key is not null)
            TextureCache.Write(key, encoded);
        return encoded;
    }

    // An export without the slot's cooked file: decode another cooked slot, encode again, and say so (phase 4).
    private static CompressedImage? Reencode(Texture2D texture, TextureSlot slot, string other)
    {
        var format = texture.ImportSettings.ResolveFormat(slot, out _);
        WarnOnce($"[Texture] {texture} has no cooked file for the {slot.ToString().ToLowerInvariant()} slot: it is decoded from '{Path.GetFileName(other)}' " +
                 "and encoded again. Export the project again to cook it.");
        if (format is not { } f || !TextureCompression.IsAvailable)
            return null;
        var (rgba, w, h) = TextureCompression.DecodeTopLevel(Ktx2.Read(other));
        var settings = texture.ImportSettings;
        return TextureCompression.Encode(rgba, w, h, f, settings.Mipmaps, slot == TextureSlot.Normal);
    }

    /// <summary>Logs <paramref name="message"/> once per run (per <paramref name="key"/> when given).</summary>
    public static void WarnOnce(string message, string? key = null)
    {
        lock (Warned)
            if (!Warned.Add(key ?? message))
                return;
        Log.Warning(message);
    }
}
