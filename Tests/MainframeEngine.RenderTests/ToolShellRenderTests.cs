using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>What a tool draws itself is in its document, at the size that it asks for (docs/tools/tool-shell.md, issue #386).</summary>
public class ToolShellRenderTests
{
    [Fact]
    public void ACanvasIsShownInADocumentAndFollowsItsSize()
    {
        var result = HostRunner.Run("tool-shell", Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "tool-shell"),
            "--capture", $"{ToolShellScene.CheckFrame},{ToolShellScene.GrownFrame}", "--frames", "30", "--size", "800x400", "--scale", "1", "--hidden");
        Gates.AssertValidationClean(result);

        foreach (var (frame, width, height) in new[] { (ToolShellScene.CheckFrame, 200, 100), (ToolShellScene.GrownFrame, 300, 200) })
        {
            var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);
            Assert.Equal((255, 0, 0), PixelAt(image, 1, height - 1));
            Assert.Equal((0, 255, 0), PixelAt(image, width - 21, height / 2));
            Assert.Equal((0, 0, 255), PixelAt(image, 60, height / 2));
            Assert.Equal((27, 29, 35), PixelAt(image, width - 10, height / 2)); // inside the outline
            Assert.NotEqual((27, 29, 35), PixelAt(image, width + 2, height / 2));
        }

        static (int, int, int) PixelAt(PngImage image, int x, int y)
        {
            var i = (((y + ToolShellScene.Top) * image.Width) + x + ToolShellScene.Left) * 4;
            return (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]);
        }
    }
}
