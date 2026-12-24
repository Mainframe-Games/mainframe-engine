using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;
using MainframeEngine.Testing;

namespace MainframeEngine.RenderTests;

/// <summary>Edit mode over a drawn scene (docs/tools/edit-mode.md, issue #411).</summary>
public class EditModeRenderTests
{
    [Fact]
    public void AClickSelectsTheMeshUnderTheMouse()
    {
        // Wide enough that the components on the right do not cover the box. The scene checks what is selected; here, that the box around it is drawn, and only while edit mode is open.
        var result = HostRunner.Run("edit-mode", Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "edit-mode"),
            "--capture", $"{EditModeScene.SelectedFrame},{EditModeScene.CheckFrame}", "--frames", "32", "--size", "1280x600", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Assert.InRange(BoxPixels(result, EditModeScene.SelectedFrame), 200, 20_000);
        Assert.Equal(0, BoxPixels(result, EditModeScene.CheckFrame));
    }

    // Orange pixels right of the middle: the lines of the selection box, thin enough to blend with the grey behind them.
    private static int BoxPixels(HostResult result, uint frame)
    {
        var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == frame).Path);
        var count = 0;
        for (var y = image.Height / 4; y < image.Height * 3 / 4; y++)
        {
            for (var x = image.Width / 2; x < image.Width; x++)
            {
                var i = ((y * image.Width) + x) * 4;
                if (image.Pixels[i] > 180 && image.Pixels[i + 1] is > 90 and < 190 && image.Pixels[i + 2] < 80)
                    count++;
            }
        }

        return count;
    }
}
