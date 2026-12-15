using System.Buffers.Binary;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The KTX2 subset the engine reads and writes (Khronos KTX 2.0; docs/design/texture-compression.md#ktx2-reader):
/// <list type="bullet">
/// <item><c>vkFormat</c> BC1 (RGB and RGBA), BC3, BC4, BC5, BC7 (UNORM and SRGB) or <c>R8G8B8A8_UNORM</c>/<c>_SRGB</c>;</item>
/// <item>2D images and 2D arrays: no cube maps (<c>faceCount</c> 1), no 3D (<c>pixelDepth</c> 0);</item>
/// <item><c>supercompressionScheme</c> 0 only: no Zstandard, no BasisLZ;</item>
/// <item>any level count (0 reads as 1).</item>
/// </list>
/// Anything else is an <see cref="InvalidDataException"/> naming the file and the reason. Levels come back level 0 first
/// (the full size), whatever their order in the file; each level holds every layer, layer 0 first
/// (<see cref="CompressedImage"/>). The data format descriptor is read only for its transfer function: an sRGB transfer
/// on a UNORM <c>vkFormat</c> that has an sRGB pair reads as that pair. Writing produces level index, a basic data format
/// descriptor and no key/value data, with levels stored smallest first as the specification recommends.
/// </summary>
public static class Ktx2
{
    private static ReadOnlySpan<byte> Identifier => [0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A];

    private const int HeaderBytes = 80;   // identifier, nine uint32 fields, the index (4 × uint32 + 2 × uint64)
    private const int LevelEntryBytes = 24;
    private const byte TransferLinear = 1, TransferSrgb = 2;

    /// <summary>The file extension (<c>.ktx2</c>).</summary>
    public const string Extension = ".ktx2";

    /// <summary>
    /// What a KTX2 file holds and where each level's bytes are, from its header and level index only (no image data read):
    /// for readers that load levels one at a time (texture streaming).
    /// </summary>
    /// <param name="Format">The image's format, sRGB or UNORM as the file says.</param>
    /// <param name="Levels">Per level, level 0 first: the byte range in the file (every layer of that level).</param>
    public sealed record Header(Format Format, int Width, int Height, int Layers, (long Offset, long Length)[] Levels);

    /// <summary>True when <paramref name="path"/> ends in <c>.ktx2</c>.</summary>
    public static bool IsKtx2Path(string? path) => path is not null && path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a KTX2 file through <see cref="ContentFiles"/> (resolve <paramref name="path"/> first).</summary>
    public static CompressedImage Read(string path) => Read(ContentFiles.ReadAllBytes(path), path);

    /// <summary>Reads a whole KTX2 file's bytes; <paramref name="name"/> names it in errors.</summary>
    public static CompressedImage Read(ReadOnlySpan<byte> file, string name)
    {
        var header = ReadHeader(file, name);
        var (format, width, height, layers, levels) = (header.Format, header.Width, header.Height, header.Layers, header.Levels.Length);
        ulong total = 0;
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(width, height, level);
            var expected = FormatInfo.LevelBytes(format, (uint)w, (uint)h) * (ulong)layers;
            var (offset, length) = header.Levels[level];
            if ((ulong)length != expected)
                throw Bad(name, $"level {level} is {length} bytes; {layers} layer(s) of {w}×{h} {format} take {expected}");
            if (offset < 0 || offset + length > file.Length)
                throw Bad(name, $"level {level} lies outside the file");
            total += expected;
        }

        var data = new byte[total];
        var at = 0;
        foreach (var (offset, length) in header.Levels)
        {
            file.Slice((int)offset, (int)length).CopyTo(data.AsSpan(at));
            at += (int)length;
        }

        return new CompressedImage(format, width, height, layers, levels, data);
    }

    /// <summary>Reads the header and level index of a KTX2 file from its first bytes (at least the level index).</summary>
    public static Header ReadHeader(ReadOnlySpan<byte> file, string name)
    {
        if (file.Length < HeaderBytes || !file[..Identifier.Length].SequenceEqual(Identifier))
            throw Bad(name, "not a KTX2 file");
        var vkFormat = (Format)U32(file, 12);
        var width = U32(file, 20);
        var height = U32(file, 24);
        var depth = U32(file, 28);
        var layers = Math.Max(1u, U32(file, 32));
        var faces = U32(file, 36);
        var levelCount = Math.Max(1u, U32(file, 40));
        var supercompression = U32(file, 44);
        var dfdOffset = U32(file, 48);
        var dfdLength = U32(file, 52);

        if (supercompression != 0)
            throw Bad(name, $"supercompression scheme {supercompression} is not supported (only none)");
        if (faces != 1)
            throw Bad(name, faces == 6 ? "cube maps are not supported" : $"faceCount {faces} is not supported");
        if (depth != 0)
            throw Bad(name, "3D images are not supported");
        if (width == 0 || height == 0 || width > 65536 || height > 65536)
            throw Bad(name, $"size {width}×{height} is not a 2D image the engine loads");
        if (!IsSupported(vkFormat))
            throw Bad(name, $"vkFormat {vkFormat} ({(int)vkFormat}) is not supported (BC1, BC3, BC4, BC5, BC7 or R8G8B8A8)");
        if (levelCount > MipChain.LevelCount((int)width, (int)height))
            throw Bad(name, $"{levelCount} levels is more than a {width}×{height} image has");
        if (file.Length < HeaderBytes + levelCount * LevelEntryBytes)
            throw Bad(name, "the level index is cut short");

        // The data format descriptor's transfer function: basic block at dfdOffset + 4, transfer at block byte 10.
        if (dfdLength >= 4 + 24 && dfdOffset + dfdLength <= file.Length)
        {
            var transfer = file[(int)dfdOffset + 4 + 10];
            if (transfer == TransferSrgb && !FormatInfo.IsSrgb(vkFormat) && FormatInfo.IsSrgb(FormatInfo.ToggleSrgb(vkFormat)))
                vkFormat = FormatInfo.ToggleSrgb(vkFormat);
        }

        var levels = new (long, long)[levelCount];
        for (var level = 0; level < levelCount; level++)
        {
            var entry = HeaderBytes + level * LevelEntryBytes;
            var offset = BinaryPrimitives.ReadUInt64LittleEndian(file[entry..]);
            var length = BinaryPrimitives.ReadUInt64LittleEndian(file[(entry + 8)..]);
            if (offset > long.MaxValue || length > int.MaxValue)
                throw Bad(name, $"level {level} is too large");
            levels[level] = ((long)offset, (long)length);
        }

        return new Header(vkFormat, (int)width, (int)height, (int)layers, levels);
    }

    /// <summary>The formats <see cref="Read(ReadOnlySpan{byte}, string)"/> accepts.</summary>
    public static bool IsSupported(Format format) =>
        FormatInfo.IsCompressed(format) || format is Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb;

    /// <summary>Writes <paramref name="image"/> as a KTX2 file.</summary>
    public static byte[] Write(CompressedImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var dfd = DataFormatDescriptor(image.Format);
        var levels = image.Levels;
        var dfdOffset = HeaderBytes + levels * LevelEntryBytes;
        var padding = (ulong)(image.IsCompressed ? FormatInfo.BlockBytes(image.Format) : 4); // lcm(texel block size, 4)

        // Smallest level first, each aligned to the mip padding.
        var offsets = new ulong[levels];
        var end = (ulong)(dfdOffset + dfd.Length);
        for (var level = levels - 1; level >= 0; level--)
        {
            end = (end + padding - 1) / padding * padding;
            offsets[level] = end;
            end += (ulong)image.Level(level).Length;
        }

        var file = new byte[end];
        Identifier.CopyTo(file);
        var span = file.AsSpan();
        W32(span, 12, (uint)image.Format);
        W32(span, 16, 1); // typeSize: 1 for block formats and 8-bit RGBA
        W32(span, 20, (uint)image.Width);
        W32(span, 24, (uint)image.Height);
        W32(span, 28, 0);
        W32(span, 32, image.Layers > 1 ? (uint)image.Layers : 0u);
        W32(span, 36, 1);
        W32(span, 40, (uint)levels);
        W32(span, 44, 0);
        W32(span, 48, (uint)dfdOffset);
        W32(span, 52, (uint)dfd.Length);
        // kvd and sgd offsets/lengths stay 0.
        for (var level = 0; level < levels; level++)
        {
            var entry = HeaderBytes + level * LevelEntryBytes;
            var length = (ulong)image.Level(level).Length;
            BinaryPrimitives.WriteUInt64LittleEndian(span[entry..], offsets[level]);
            BinaryPrimitives.WriteUInt64LittleEndian(span[(entry + 8)..], length);
            BinaryPrimitives.WriteUInt64LittleEndian(span[(entry + 16)..], length);
            image.Level(level).CopyTo(span[(int)offsets[level]..]);
        }

        dfd.CopyTo(span[dfdOffset..]);
        return file;
    }

    // The KDFS basic descriptor block for the formats Write takes (Khronos Data Format Specification 1.3, §5).
    private static byte[] DataFormatDescriptor(Format format)
    {
        // (channel id, bit offset, bit length, upper) per sample.
        (byte Channel, ushort Offset, byte Length, uint Upper)[] samples;
        byte model;
        byte blockBytes;
        switch (format)
        {
            case Format.BC1RgbaUnormBlock or Format.BC1RgbaSrgbBlock or Format.BC1RgbUnormBlock or Format.BC1RgbSrgbBlock:
                (model, blockBytes, samples) = (128, 8, [(0, 0, 64, uint.MaxValue)]);
                break;
            case Format.BC3UnormBlock or Format.BC3SrgbBlock:
                (model, blockBytes, samples) = (130, 16, [(15, 0, 64, uint.MaxValue), (0, 64, 64, uint.MaxValue)]);
                break;
            case Format.BC4UnormBlock:
                (model, blockBytes, samples) = (131, 8, [(0, 0, 64, uint.MaxValue)]);
                break;
            case Format.BC5UnormBlock:
                (model, blockBytes, samples) = (132, 16, [(0, 0, 64, uint.MaxValue), (1, 64, 64, uint.MaxValue)]);
                break;
            case Format.BC7UnormBlock or Format.BC7SrgbBlock:
                (model, blockBytes, samples) = (136, 16, [(0, 0, 128, uint.MaxValue)]);
                break;
            default: // R8G8B8A8
                (model, blockBytes, samples) = (1, 4, [(0, 0, 8, 255), (1, 8, 8, 255), (2, 16, 8, 255), (15, 24, 8, 255)]);
                break;
        }

        var srgb = FormatInfo.IsSrgb(format);
        var blockSize = 24 + 16 * samples.Length;
        var dfd = new byte[4 + blockSize];
        var s = dfd.AsSpan();
        W32(s, 0, (uint)dfd.Length);
        W32(s, 4, 0); // vendor 0 (Khronos), descriptor type 0 (basic)
        BinaryPrimitives.WriteUInt16LittleEndian(s[8..], 2); // version 1.3
        BinaryPrimitives.WriteUInt16LittleEndian(s[10..], (ushort)blockSize);
        s[12] = model;
        s[13] = 1; // BT.709 primaries
        s[14] = srgb ? TransferSrgb : TransferLinear;
        s[15] = 0; // straight alpha
        var compressed = model != 1;
        s[16] = s[17] = (byte)(compressed ? 3 : 0); // texel block dimensions minus one
        s[20] = blockBytes;                         // bytesPlane0
        for (var i = 0; i < samples.Length; i++)
        {
            var o = 28 + i * 16;
            var (channel, offset, length, upper) = samples[i];
            BinaryPrimitives.WriteUInt16LittleEndian(s[o..], offset);
            s[o + 2] = (byte)(length - 1);
            // An sRGB alpha channel is stored linearly (KHR_DF_SAMPLE_DATATYPE_LINEAR).
            s[o + 3] = (byte)(channel | (srgb && channel == 15 ? 0x10 : 0));
            W32(s, o + 12, upper);
        }

        return dfd;
    }

    private static uint U32(ReadOnlySpan<byte> s, int at) => BinaryPrimitives.ReadUInt32LittleEndian(s[at..]);
    private static void W32(Span<byte> s, int at, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(s[at..], v);

    private static InvalidDataException Bad(string name, string reason) => new($"KTX2 '{name}': {reason}.");
}
