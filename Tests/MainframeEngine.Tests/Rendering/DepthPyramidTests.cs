using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Rendering;

public class DepthPyramidTests
{
    [Theory]
    [InlineData(1920u, 1080u)]
    [InlineData(333u, 777u)]
    [InlineData(1u, 1u)]
    public void EveryPixelIsUnderATexelOfEveryLevel(uint width, uint height)
    {
        var starts = new DepthPyramidStarts();
        var texels = DepthPyramid.PlaceLevels(new Extent2D(width, height), ref starts);

        for (var level = 0; level < DepthPyramid.Levels; level++)
        {
            // The texel of the last pixel, as SceneCull.vk.comp finds it, is the level's last.
            var shift = level + 2;
            var perRow = (width + (1u << shift) - 1) >> shift;
            var last = starts[level] + ((height - 1) >> shift) * perRow + ((width - 1) >> shift);
            Assert.Equal((level + 1 < DepthPyramid.Levels ? starts[level + 1] : texels) - 1, last);
        }
    }
}
