using System.Security.Cryptography;
using System.Text;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The per-machine cache of block-compressed textures (ADR 0301, docs/assets/texture-compression.md#cache-and-exports):
/// next to the pipeline cache (<c>~/Library/Caches/MainframeEngine/textures</c> on macOS; <see cref="DirectoryVariable"/>
/// overrides it, "off" disables it), shaped like the tree bakes' cache. An entry is a KTX2 file named by the SHA-256 of
/// the source's identity (path, size and last write, or its bytes), the import settings, the format, the slot and the
/// encoder's ABI, quality and version, so the second load of a texture reads its blocks instead of encoding them. A
/// missing or corrupt entry is a miss; a failed write only logs. It is not content: it is read and written with
/// <see cref="File"/>.
/// </summary>
public static class TextureCache
{
    public const string DirectoryVariable = "MAINFRAME_TEXTURE_CACHE_DIR";

    private static readonly Lock Gate = new();
    private static string? _override;
    private static bool _overridden;
    private static readonly Lazy<string?> Folder = new(ResolveFolder);

    /// <summary>The cache folder, or null when disabled.</summary>
    public static string? Directory
    {
        get
        {
            lock (Gate)
                if (_overridden)
                    return _override;
            return Folder.Value;
        }
    }

    /// <summary>Tests: use <paramref name="folder"/> (null disables the cache) until <see cref="ResetDirectory"/>.</summary>
    internal static void SetDirectory(string? folder)
    {
        lock (Gate)
            (_override, _overridden) = (folder, true);
    }

    internal static void ResetDirectory()
    {
        lock (Gate)
            (_override, _overridden) = (null, false);
    }

    private static string? ResolveFolder()
    {
        var variable = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (variable is not null)
            return variable.Length == 0 || variable.Equals("off", StringComparison.OrdinalIgnoreCase) ? null : Path.GetFullPath(variable);
        var root = PipelineCache.ResolveDirectory(Environment.GetEnvironmentVariable(PipelineCache.DirectoryVariable));
        return root is null ? null : Path.Combine(root, "textures");
    }

    /// <summary>
    /// The entry name for <paramref name="texture"/> encoded to <paramref name="format"/> for <paramref name="slot"/>, or null
    /// when the texture has no identity to key on (no file and no pixels). <paramref name="variant"/> names a derived
    /// image (a terrain layer resampled to its array's size).
    /// </summary>
    public static string? Key(Texture2D texture, Format format, TextureSlot slot, string? variant = null)
    {
        ArgumentNullException.ThrowIfNull(texture);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(string text) => hash.AppendData(Encoding.UTF8.GetBytes(text));
        Add($"texture|{TextureCompression.EncoderVersion}|{TextureCompression.Quality}|{format}|{slot}|{variant}|{texture.ImportSettings}|");
        if (texture.SourceFilePath is { } path && File.Exists(path)) // disk-io: the cache keys on the file on disk
        {
            var info = new FileInfo(path);
            Add($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|");
        }
        else if (texture.SourceFilePath is { } content && ContentFiles.Exists(content))
        {
            hash.AppendData(ContentFiles.ReadAllBytes(content)); // a packed source: key on its bytes
        }
        else
        {
            return null;
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset()) + Ktx2.Extension;
    }

    /// <summary>Entry <paramref name="name"/> when it exists and holds <paramref name="format"/> at the expected size, else null.</summary>
    public static CompressedImage? TryRead(string name, Format format, int width, int height, int levels)
    {
        if (Directory is not { } folder)
            return null;
        var path = Path.Combine(folder, name);
        try
        {
            if (!File.Exists(path))
                return null;
            var image = Ktx2.Read(File.ReadAllBytes(path), path);
            return image.Format == format && image.Width == width && image.Height == height && image.Levels == levels && image.Layers == 1
                ? image
                : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            Log.Warning($"[Texture] Ignoring the texture cache entry '{path}': {e.Message}");
            return null;
        }
    }

    /// <summary>Writes entry <paramref name="name"/> (atomically: a temporary file, then a rename).</summary>
    public static void Write(string name, CompressedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (Directory is not { } folder)
            return;
        var path = Path.Combine(folder, name);
        var temporary = path + $".{Environment.ProcessId}.{Environment.CurrentManagedThreadId}.tmp";
        try
        {
            System.IO.Directory.CreateDirectory(folder);
            File.WriteAllBytes(temporary, Ktx2.Write(image));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Texture] Cannot write the texture cache entry '{path}': {e.Message}");
            try
            {
                File.Delete(temporary);
            }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
