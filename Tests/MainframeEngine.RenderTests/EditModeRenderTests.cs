using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;
using MainframeEngine.Testing;

namespace MainframeEngine.RenderTests;

/// <summary>Edit mode over a drawn scene (docs/tools/edit-mode.md, issues #411 and #413).</summary>
public class EditModeRenderTests
{
    [Fact]
    public void AClickSelectsTheMeshUnderTheMouse()
    {
        // Wide enough that the components on the right do not cover the box. The scene checks what is selected; here, that the box around it and the handles are drawn, and only while edit mode is open.
        var result = HostRunner.Run("edit-mode", Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "edit-mode"),
            "--capture", $"{EditModeScene.SelectedFrame},{EditModeScene.CheckFrame}", "--frames", "32", "--size", "1280x600", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        // Orange, thin enough to blend with the grey behind it; and the red arrow along X and the green one along Y.
        Func<byte, byte, byte, bool>[] colors = [static (r, g, b) => r > 180 && g is > 90 and < 190 && b < 80, static (r, g, b) => r > 150 && g < 90 && b < 90, static (r, g, b) => r < 130 && g > 150 && b < 110];
        foreach (var color in colors)
        {
            Assert.InRange(CountPixels(result, EditModeScene.SelectedFrame, color), 100, 20_000);
            Assert.Equal(0, CountPixels(result, EditModeScene.CheckFrame, color));
        }
    }

    // Right of the middle, where the box is that was clicked.
    private static int CountPixels(HostResult result, uint frame, Func<byte, byte, byte, bool> color)
    {
        var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);
        var count = 0;
        for (var y = image.Height / 4; y < image.Height * 3 / 4; y++)
        {
            for (var x = image.Width / 2; x < image.Width; x++)
            {
                var i = ((y * image.Width) + x) * 4;
                if (color(image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2]))
                    count++;
            }
        }

        return count;
    }
}
