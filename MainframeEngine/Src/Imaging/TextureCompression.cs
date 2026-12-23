using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// GPU block compression on the CPU (ADR 0301, docs/assets/texture-compression.md) through the <c>mfbcn</c> native library
/// (bc7enc_rdo's portable encoders and decoders): <see cref="Encode"/> builds a mip chain and encodes every level to BC1,
/// BC3, BC4, BC5 or BC7, split over block rows on the job workers (<see cref="Jobs"/>); <see cref="Decode"/> turns blocks
/// back into RGBA8 (the fallback for a device without the format, and <see cref="Texture2D.DecodePixels()"/> of a texture
/// with no source image). When the library is missing or incompatible, <see cref="IsAvailable"/> is false and textures stay
/// RGBA8 with a warning.
/// </summary>
public static unsafe partial class TextureCompression
{
    private const string Library = "mfbcn";
    private const uint AbiVersion = (1 << 16) | 0;
    private const uint Perceptual = 1u << 0;
    private const uint AlphaTest = 1u << 1;

    /// <summary>The encoder quality (0..4: BC7's uber level) every texture is encoded at.</summary>
    public const int Quality = 1;

    /// <summary>Bumped when encoding the same input gives different blocks (part of every cache key).</summary>
    public const int EncoderVersion = 1;

    // Block rows per job chunk: 8 rows (32 texels) keep chunks a few milliseconds long.
    private const int RowsPerChunk = 8;

    private static readonly Lock Gate = new();
    private static int _state; // 0 unknown, 1 available, -1 missing or incompatible
    private static string? _problem;
    private static int _encodeCount;

    /// <summary>Whether <c>mfbcn</c> loads on this platform and matches the engine's ABI.</summary>
    public static bool IsAvailable => !ForceUnavailable && EnsureLibrary();

    /// <summary>Why <see cref="IsAvailable"/> is false (null when it is true or was not checked yet).</summary>
    public static string? Problem => ForceUnavailable ? "mfbcn is disabled for this test" : EnsureLibrary() ? null : _problem;

    /// <summary>Images encoded since start (each mip chain counts once): tests check the cache and exports encode nothing.</summary>
    public static int EncodeCount => Volatile.Read(ref _encodeCount);

    /// <summary>Tests: behave as if <c>mfbcn</c> were missing.</summary>
    internal static bool ForceUnavailable { get; set; }

    /// <summary>
    /// Encodes <paramref name="rgba"/> (<paramref name="width"/> × <paramref name="height"/>, tightly packed RGBA8) to
    /// <paramref name="format"/> (BC1, BC3, BC4, BC5 or BC7; the sRGB variants average their mips in linear light). With
    /// <paramref name="mipmaps"/> the full chain is built on the CPU first (<see cref="MipChain.Build"/>; a
    /// <paramref name="coverageCutoff"/> above 0 keeps alpha-test coverage, <paramref name="normalMap"/> renormalises every
    /// level). Sizes that are not multiples of 4 keep their size; their edge blocks repeat the edge texels.
    /// </summary>
    /// <exception cref="InvalidOperationException">The native library is missing or incompatible.</exception>
    public static CompressedImage Encode(ReadOnlySpan<byte> rgba, int width, int height, Format format, bool mipmaps,
        bool normalMap = false, float coverageCutoff = 0f)
    {
        var chain = mipmaps
            ? MipChain.Build(rgba, width, height, FormatInfo.IsSrgb(format), coverageCutoff)
            : rgba.ToArray();
        if (mipmaps && normalMap)
            RenormalizeLevels(chain, width, height);
        var alphaTest = coverageCutoff > 0f && coverageCutoff < 1f;
        if (alphaTest)
            SeparateFromCutoff(chain, coverageCutoff);
        return EncodeChain(chain, width, height, 1, mipmaps ? MipChain.LevelCount(width, height) : 1, format, alphaTest);
    }

    /// <summary>
    /// <paramref name="texture"/>'s full chain in the format its <c>compression</c> setting resolves to for
    /// <paramref name="slot"/> (through the per-machine <see cref="TextureCache"/>), or null when it asks for none there.
    /// Exports cook with it (docs/export/game-export.md).
    /// </summary>
    /// <exception cref="InvalidOperationException">The native library is missing or incompatible.</exception>
    public static CompressedImage? EncodeForSlot(Texture2D texture, TextureSlot slot)
    {
        ArgumentNullException.ThrowIfNull(texture);
        return texture.ImportSettings.ResolveFormat(slot, out _) is { } format ? CompressedTextures.LoadOrEncode(texture, format, slot) : null;
    }

    /// <summary>
    /// Encodes a chain already built (<paramref name="levels"/> levels of <paramref name="layers"/> layers each, level 0
    /// first, RGBA8 as in <see cref="CompressedImage"/>) to <paramref name="format"/>. <paramref name="alphaTest"/> weighs
    /// alpha above colour (BC7), for cut-out textures.
    /// </summary>
    public static CompressedImage EncodeChain(byte[] chain, int width, int height, int layers, int levels, Format format, bool alphaTest = false)
    {
        ArgumentNullException.ThrowIfNull(chain);
        if (!FormatInfo.IsCompressed(format))
            throw new ArgumentException($"{format} is not a block format.", nameof(format));
        if (!IsAvailable)
            throw new InvalidOperationException($"Block compression needs the mfbcn native library: {Problem}");
        var source = new CompressedImage(FormatInfo.IsSrgb(format) ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm, width, height, layers, levels, chain);
        var sizes = new ulong[levels + 1];
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(width, height, level);
            sizes[level + 1] = sizes[level] + FormatInfo.LevelBytes(format, (uint)w, (uint)h) * (ulong)layers;
        }

        var blocks = new byte[sizes[levels]];
        var code = BcCode(format);
        var flags = (FormatInfo.IsSrgb(format) ? Perceptual : 0u) | (alphaTest ? AlphaTest : 0u); // colour weighs error perceptually, data per channel
        var failure = 0;
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(width, height, level);
            var rows = (h + 3) / 4;
            var chunksPerLayer = (rows + RowsPerChunk - 1) / RowsPerChunk;
            var layerBlocks = FormatInfo.LevelBytes(format, (uint)w, (uint)h);
            var lvl = level;
            Jobs.Run(chunksPerLayer * layers, chunk =>
            {
                var layer = chunk / chunksPerLayer;
                var first = chunk % chunksPerLayer * RowsPerChunk;
                var count = Math.Min(RowsPerChunk, rows - first);
                var src = source.Layer(lvl, layer);
                var dst = blocks.AsSpan((int)(sizes[lvl] + (ulong)layer * layerBlocks), (int)layerBlocks);
                fixed (byte* s = src)
                fixed (byte* d = dst)
                {
                    var result = NativeEncode(code, s, (uint)w, (uint)h, d, (nuint)dst.Length, (uint)first, (uint)count, Quality, flags);
                    if (result != 0)
                        Interlocked.CompareExchange(ref failure, result, 0);
                }
            });
            if (failure != 0)
                throw new InvalidOperationException($"mfbcn could not encode level {level} ({w}×{h}) to {format}: error {failure}.");
        }

        Interlocked.Increment(ref _encodeCount);
        return new CompressedImage(format, width, height, layers, levels, blocks);
    }

    /// <summary>
    /// Every level and layer of <paramref name="image"/> decoded to RGBA8 (in its colour space: an sRGB format decodes to
    /// <c>R8G8B8A8_SRGB</c>), as a GPU would sample it: BC4 as (r, 0, 0, 255), BC5 as (r, g, 0, 255). RGBA8 images come back
    /// as they are.
    /// </summary>
    /// <exception cref="InvalidOperationException">The native library is missing or incompatible.</exception>
    public static CompressedImage Decode(CompressedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (!image.IsCompressed)
            return image;
        if (!IsAvailable)
            throw new InvalidOperationException($"Decoding {image.Format} needs the mfbcn native library: {Problem}");
        var rgbaFormat = FormatInfo.IsSrgb(image.Format) ? Format.R8G8B8A8Srgb : Format.R8G8B8A8Unorm;
        var total = 0L;
        for (var level = 0; level < image.Levels; level++)
        {
            var (w, h) = MipChain.LevelSize(image.Width, image.Height, level);
            total += (long)w * h * 4 * image.Layers;
        }

        var data = new byte[total];
        var result = new CompressedImage(rgbaFormat, image.Width, image.Height, image.Layers, image.Levels, data);
        var code = BcCode(image.Format);
        var failure = 0;
        for (var level = 0; level < image.Levels; level++)
        {
            var (w, h) = MipChain.LevelSize(image.Width, image.Height, level);
            var rows = (h + 3) / 4;
            var chunksPerLayer = (rows + RowsPerChunk - 1) / RowsPerChunk;
            var lvl = level;
            Jobs.Run(chunksPerLayer * image.Layers, chunk =>
            {
                var layer = chunk / chunksPerLayer;
                var first = chunk % chunksPerLayer * RowsPerChunk;
                var count = Math.Min(RowsPerChunk, rows - first);
                var src = image.Layer(lvl, layer);
                var dst = data.AsSpan((int)(result.LevelOffset(lvl) + (ulong)layer * result.LayerBytes(lvl)), (int)result.LayerBytes(lvl));
                fixed (byte* s = src)
                fixed (byte* d = dst)
                {
                    var r = NativeDecode(code, s, (nuint)src.Length, (uint)w, (uint)h, d, (uint)first, (uint)count);
                    if (r != 0)
                        Interlocked.CompareExchange(ref failure, r, 0);
                }
            });
            if (failure != 0)
                throw new InvalidOperationException($"mfbcn could not decode level {level} of {image.Format}: error {failure}.");
        }

        return result;
    }

    /// <summary>Level 0, layer 0 of <paramref name="image"/> as tightly packed RGBA8.</summary>
    public static (byte[] Rgba, int Width, int Height) DecodeTopLevel(CompressedImage image)
    {
        var top = new CompressedImage(image.Format, image.Width, image.Height, 1, 1, image.Layer(0, 0).ToArray());
        return (Decode(top).Data, image.Width, image.Height);
    }

    // Normal maps: each level below the first is renormalised (x, y, z from r, g, b), so a BC5 normal's rebuilt z stays
    // right where averaging shortened the vectors.
    // Coverage mips put many alphas right at the cutoff, where a block's few units of alpha error flip texels across it
    // and coverage drifts by 15 % or more; moving alphas out of a narrow band around the cutoff (same side) keeps it.
    private const int CutoffMargin = 8;

    private static void SeparateFromCutoff(byte[] chain, float cutoff)
    {
        var threshold = cutoff * 255f;
        var above = (byte)Math.Min(255, (int)MathF.Ceiling(threshold) + CutoffMargin);
        var below = (byte)Math.Max(0, (int)MathF.Ceiling(threshold) - 1 - CutoffMargin);
        for (var i = 3; i < chain.Length; i += 4)
        {
            var alpha = chain[i];
            if (alpha >= threshold)
                chain[i] = Math.Max(alpha, above);
            else
                chain[i] = Math.Min(alpha, below);
        }
    }

    private static void RenormalizeLevels(byte[] chain, int width, int height)
    {
        var levels = MipChain.LevelCount(width, height);
        var offset = width * height * 4;
        for (var level = 1; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(width, height, level);
            var span = chain.AsSpan(offset, w * h * 4);
            for (var p = 0; p < span.Length; p += 4)
            {
                var x = span[p] / 127.5f - 1f;
                var y = span[p + 1] / 127.5f - 1f;
                var z = span[p + 2] / 127.5f - 1f;
                var length = MathF.Sqrt(x * x + y * y + z * z);
                if (length < 1e-4f)
                    continue;
                span[p] = ToByte(x / length);
                span[p + 1] = ToByte(y / length);
                span[p + 2] = ToByte(z / length);
            }

            offset += w * h * 4;
        }
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round((v + 1f) * 127.5f), 0, 255);

    private static uint BcCode(Format format) => format switch
    {
        Format.BC1RgbaUnormBlock or Format.BC1RgbaSrgbBlock or Format.BC1RgbUnormBlock or Format.BC1RgbSrgbBlock => 1,
        Format.BC3UnormBlock or Format.BC3SrgbBlock => 3,
        Format.BC4UnormBlock => 4,
        Format.BC5UnormBlock => 5,
        Format.BC7UnormBlock or Format.BC7SrgbBlock => 7,
        _ => throw new ArgumentException($"{format} is not a block format mfbcn knows.", nameof(format)),
    };

    private static bool EnsureLibrary()
    {
        if (_state != 0)
            return _state > 0;
        lock (Gate)
        {
            if (_state != 0)
                return _state > 0;
            if (!NativeLibrary.TryLoad(Library, typeof(TextureCompression).Assembly, null, out _))
            {
                _problem = $"{Library} is not shipped for {RuntimeInformation.RuntimeIdentifier}";
                _state = -1;
                return false;
            }

            var version = NativeAbiVersion();
            if (version >> 16 != AbiVersion >> 16)
            {
                _problem = $"{Library} ABI {version >> 16}.{version & 0xFFFF} does not match the engine's {AbiVersion >> 16}.{AbiVersion & 0xFFFF}";
                _state = -1;
                return false;
            }

            _state = 1;
            return true;
        }
    }

    [LibraryImport(Library, EntryPoint = "mfbcn_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint NativeAbiVersion();

    [LibraryImport(Library, EntryPoint = "mfbcn_encode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int NativeEncode(uint format, byte* rgba, uint width, uint height, byte* blocks, nuint blocksSize,
        uint firstBlockRow, uint blockRowCount, uint quality, uint flags);

    [LibraryImport(Library, EntryPoint = "mfbcn_decode")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int NativeDecode(uint format, byte* blocks, nuint blocksSize, uint width, uint height, byte* rgba,
        uint firstBlockRow, uint blockRowCount);
}
