using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// A 2D image (or 2D array) with its mip levels, stored as the GPU takes it: a block-compressed format (BC1, BC3, BC4, BC5,
/// BC7) or 8-bit RGBA. <see cref="Data"/> holds every level, level 0 first; each level holds every layer, layer 0 first,
/// each layer <see cref="FormatInfo.LevelBytes"/> bytes (whole 4×4 blocks). The KTX2 reader (<see cref="Ktx2"/>), the
/// encoder and the texture cache all produce it; <see cref="GpuTexture.CreateFromLevels"/>
/// uploads it as stored (docs/design/texture-compression.md).
/// </summary>
public sealed class CompressedImage
{
    private readonly ulong[] _levelOffsets;

    /// <summary>An image over <paramref name="data"/> (not copied), which must hold exactly every level and layer.</summary>
    public CompressedImage(Format format, int width, int height, int layers, int levels, byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layers);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(levels);
        if (!FormatInfo.IsCompressed(format) && format is not (Format.R8G8B8A8Unorm or Format.R8G8B8A8Srgb))
            throw new ArgumentException($"{format} is not a block format or 8-bit RGBA.", nameof(format));
        if (levels > MipChain.LevelCount(width, height))
            throw new ArgumentException($"{levels} levels is more than a {width}×{height} image has.", nameof(levels));

        Format = format;
        Width = width;
        Height = height;
        Layers = layers;
        Levels = levels;
        _levelOffsets = new ulong[levels + 1];
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(width, height, level);
            _levelOffsets[level + 1] = _levelOffsets[level] + FormatInfo.LevelBytes(format, (uint)w, (uint)h) * (ulong)layers;
        }

        if ((ulong)data.LongLength != _levelOffsets[levels])
            throw new ArgumentException($"Expected {_levelOffsets[levels]} bytes for {levels} levels of {layers}×{width}×{height} {format}, got {data.LongLength}.",
                nameof(data));
        Data = data;
    }

    public Format Format { get; }
    public int Width { get; }
    public int Height { get; }
    public int Layers { get; }
    public int Levels { get; }

    /// <summary>Every level, level 0 first, each level's layers one after the other.</summary>
    public byte[] Data { get; }

    /// <summary>True for a block-compressed format.</summary>
    public bool IsCompressed => FormatInfo.IsCompressed(Format);

    /// <summary>Bytes on the GPU: <see cref="Data"/>'s length.</summary>
    public long ByteCount => Data.LongLength;

    /// <summary>Where <paramref name="level"/> starts in <see cref="Data"/>.</summary>
    public ulong LevelOffset(int level) => _levelOffsets[level];

    /// <summary>Every layer of <paramref name="level"/>.</summary>
    public ReadOnlySpan<byte> Level(int level) =>
        Data.AsSpan((int)_levelOffsets[level], (int)(_levelOffsets[level + 1] - _levelOffsets[level]));

    /// <summary>One layer of one level.</summary>
    public ReadOnlySpan<byte> Layer(int level, int layer)
    {
        var bytes = LayerBytes(level);
        return Data.AsSpan((int)(_levelOffsets[level] + (ulong)layer * bytes), (int)bytes);
    }

    /// <summary>Bytes of one layer of <paramref name="level"/>.</summary>
    public ulong LayerBytes(int level)
    {
        var (w, h) = MipChain.LevelSize(Width, Height, level);
        return FormatInfo.LevelBytes(Format, (uint)w, (uint)h);
    }

    /// <summary>The same bytes viewed in <paramref name="format"/> (an sRGB/UNORM pair of <see cref="Format"/>).</summary>
    public CompressedImage WithFormat(Format format) =>
        format == Format ? this : FormatInfo.BlockBytes(format) == FormatInfo.BlockBytes(Format) && FormatInfo.ToggleSrgb(format) == Format
            ? new CompressedImage(format, Width, Height, Layers, Levels, Data)
            : throw new ArgumentException($"{format} does not share {Format}'s layout.", nameof(format));
}
