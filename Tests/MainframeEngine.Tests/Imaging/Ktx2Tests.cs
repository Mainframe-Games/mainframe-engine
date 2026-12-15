using System.Buffers.Binary;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Imaging;

/// <summary>ADR 0301: the KTX2 subset (header, level index, levels level 0 first) and the block format sizes.</summary>
public sealed class Ktx2Tests
{
    // An image whose bytes say where they belong: every byte is its level index + 1.
    private static CompressedImage Image(Format format, int width, int height, int layers, int levels)
    {
        var total = 0L;
        for (var level = 0; level < levels; level++)
        {
            var (w, h) = MipChain.LevelSize(width, height, level);
            total += (long)FormatInfo.LevelBytes(format, (uint)w, (uint)h) * layers;
        }

        var data = new byte[total];
        var image = new CompressedImage(format, width, height, layers, levels, data);
        for (var level = 0; level < levels; level++)
            data.AsSpan((int)image.LevelOffset(level), image.Level(level).Length).Fill((byte)(level + 1));
        return image;
    }

    [Fact]
    public void ReadsFormatSizeLayersAndLevels()
    {
        var file = Ktx2.Write(Image(Format.BC7SrgbBlock, 2048, 2048, 1, 12));

        var image = Ktx2.Read(file, "albedo.ktx2");

        Assert.Equal(Format.BC7SrgbBlock, image.Format);
        Assert.Equal((2048, 2048, 1, 12), (image.Width, image.Height, image.Layers, image.Levels));
        Assert.Equal(16, image.Level(11).Length); // 1×1: one 16-byte block
        Assert.Equal(512 * 512 * 16, image.Level(0).Length);
        for (var level = 0; level < 12; level++)
            Assert.All(image.Level(level).ToArray(), b => Assert.Equal(level + 1, b));
    }

    [Fact]
    public void LevelsAreStoredSmallestFirstAndAligned()
    {
        var file = Ktx2.Write(Image(Format.BC4UnormBlock, 64, 32, 3, 7));

        var header = Ktx2.ReadHeader(file, "mask.ktx2");

        Assert.Equal((Format.BC4UnormBlock, 64, 32, 3), (header.Format, header.Width, header.Height, header.Layers));
        Assert.Equal(7, header.Levels.Length);
        for (var level = 1; level < header.Levels.Length; level++)
            Assert.True(header.Levels[level].Offset < header.Levels[level - 1].Offset, "smaller levels come first in the file");
        Assert.All(header.Levels, l => Assert.Equal(0, l.Offset % 8));
        Assert.Equal(3 * 8, header.Levels[^1].Length); // 3 layers of one 8-byte block
        var round = Ktx2.Read(file, "mask.ktx2");
        Assert.Equal(Image(Format.BC4UnormBlock, 64, 32, 3, 7).Data, round.Data);
    }

    [Theory]
    [InlineData(Format.BC1RgbaSrgbBlock)]
    [InlineData(Format.BC3UnormBlock)]
    [InlineData(Format.BC5UnormBlock)]
    [InlineData(Format.BC7UnormBlock)]
    [InlineData(Format.R8G8B8A8Srgb)]
    public void RoundTripsEveryFormat(Format format)
    {
        var source = Image(format, 30, 18, 2, MipChain.LevelCount(30, 18));

        var read = Ktx2.Read(Ktx2.Write(source), "x.ktx2");

        Assert.Equal(format, read.Format);
        Assert.Equal(source.Data, read.Data);
    }

    [Fact]
    public void SrgbTransferOnAUnormFormatReadsAsTheSrgbPair()
    {
        var file = Ktx2.Write(Image(Format.BC7SrgbBlock, 8, 8, 1, 1));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)Format.BC7UnormBlock); // descriptor still says sRGB

        Assert.Equal(Format.BC7SrgbBlock, Ktx2.Read(file, "x.ktx2").Format);
    }

    [Theory]
    [InlineData(44, 2u, "supercompression scheme 2")] // Zstandard
    [InlineData(36, 6u, "cube maps")]
    [InlineData(28, 4u, "3D images")]
    [InlineData(12, 143u, "vkFormat")] // BC6H_UFLOAT
    public void RejectsWhatItCannotUpload(int field, uint value, string reason)
    {
        var file = Ktx2.Write(Image(Format.BC7SrgbBlock, 16, 16, 1, 5));
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(field), value);

        var e = Assert.Throws<InvalidDataException>(() => Ktx2.Read(file, "bad.ktx2"));

        Assert.Contains("bad.ktx2", e.Message);
        Assert.Contains(reason, e.Message);
    }

    [Fact]
    public void RejectsAFileThatIsNotKtx2AndALevelOfTheWrongSize()
    {
        Assert.Contains("not a KTX2 file", Assert.Throws<InvalidDataException>(() => Ktx2.Read(new byte[100], "a.ktx2")).Message);

        var file = Ktx2.Write(Image(Format.BC7SrgbBlock, 16, 16, 1, 5));
        BinaryPrimitives.WriteUInt64LittleEndian(file.AsSpan(80 + 8), 17); // level 0's length
        Assert.Contains("level 0", Assert.Throws<InvalidDataException>(() => Ktx2.Read(file, "a.ktx2")).Message);
    }

    [Fact]
    public void BlockFormatSizesFollowWholeBlocks()
    {
        Assert.True(FormatInfo.IsCompressed(Format.BC7SrgbBlock));
        Assert.False(FormatInfo.IsCompressed(Format.R8G8B8A8Srgb));
        Assert.Equal(16ul, FormatInfo.LevelBytes(Format.BC7UnormBlock, 1, 1));
        Assert.Equal(8ul, FormatInfo.LevelBytes(Format.BC4UnormBlock, 2, 2));
        Assert.Equal(250ul * 150 * 16, FormatInfo.LevelBytes(Format.BC5UnormBlock, 1000, 600));
        Assert.Equal(1000ul * 600 * 4, FormatInfo.LevelBytes(Format.R8G8B8A8Unorm, 1000, 600));
        Assert.Equal(Format.BC7SrgbBlock, FormatInfo.InColorSpace(Format.BC7UnormBlock, TextureColorSpace.Srgb));
        Assert.Equal(Format.BC5UnormBlock, FormatInfo.InColorSpace(Format.BC5UnormBlock, TextureColorSpace.Srgb));
        Assert.Equal(Format.BC1RgbaUnormBlock, FormatInfo.InColorSpace(Format.BC1RgbaSrgbBlock, TextureColorSpace.Linear));
    }
}
