using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// Issue #312 (ADR 0308): global shader parameters set with <see cref="RenderServer.SetGlobalShaderParameter(string, float)"/>
/// reach every spatial shader that declares them, in every pass: the colour pass (both quads turn red), the vertex stage
/// (both lift), the depth prepass (the TAA variant still meets the colour pass), the shadow casters (the shadows move up
/// the wall) and the object-ID pass (the scene's pick self-check); and a global set every frame allocates nothing.
/// </summary>
public class SpatialShaderGlobalsTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Theory]
    [InlineData("spatial-globals")]
    [InlineData("spatial-globals-taa")]
    public void GlobalsReachEveryPassOfEverySpatialShaderThatReadsThem(string scene)
    {
        var result = HostRunner.Run(scene, Output(scene), "--capture", $"{SpatialGlobalsScene.RestFrame},{SpatialGlobalsScene.Frame}",
            "--frames", "22", "--hidden");

        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        var rest = Png.ReadRgba8(result.Captures.Single(c => c.Frame == SpatialGlobalsScene.RestFrame).Path);
        var set = Png.ReadRgba8(result.Captures.Single(c => c.Frame == SpatialGlobalsScene.Frame).Path);
        const float Near = SpatialGlobalsScene.CameraDistance, Far = SpatialGlobalsScene.WallDistance, Lift = SpatialGlobalsScene.Lift;
        for (var i = 0; i < 2; i++)
        {
            var x = i == 0 ? -SpatialGlobalsScene.QuadX : SpatialGlobalsScene.QuadX;

            // At rest the defaults: white at the quad's centre, the wall above its top.
            var centre = Average(rest, x, 0f, Near);
            var above = Average(rest, x, SpatialGlobalsScene.Half + Lift / 2, Near);
            TestContext.Current.SendDiagnosticMessage($"{scene} quad {i} at rest: centre {centre}, above {above}");
            Assert.True(centre.R > 150 && centre.G > 150 && centre.B > 150, $"quad {i} at rest is not white: {centre}");
            Assert.True(above.R < 110, $"quad {i} at rest reaches above its top: {above}");

            // Set: red (the sRGB tint converted to linear, like a material colour) and lifted.
            var lifted = Average(set, x, Lift, Near);
            var below = Average(set, x, -0.3f, Near);
            TestContext.Current.SendDiagnosticMessage($"{scene} quad {i} set: lifted centre {lifted}, below {below}");
            Assert.True(lifted.R > 150 && lifted.G < 90 && lifted.B < 90, $"quad {i} is not red at its lifted centre: {lifted}");
            Assert.True(below.R < 110, $"quad {i} still covers its resting lower half: {below}");

            // Its shadow on the wall, 1.2 m right of it, moves up by the lift: the casters ran vertex() with the globals.
            var sx = x + SpatialGlobalsScene.QuadX;
            var newShadow = (Sum(Average(rest, sx, 0.05f, Far)), Sum(Average(set, sx, 0.05f, Far)));
            var oldShadow = (Sum(Average(rest, sx, -1.1f, Far)), Sum(Average(set, sx, -1.1f, Far)));
            TestContext.Current.SendDiagnosticMessage($"{scene} quad {i} shadow: new place {newShadow}, old place {oldShadow}");
            Assert.True(newShadow.Item2 < newShadow.Item1 * 0.7, $"quad {i}'s shadow did not move up: wall at its new place {newShadow}");
            Assert.True(oldShadow.Item2 > oldShadow.Item1 * 1.4, $"quad {i}'s shadow stayed down: wall at its old place {oldShadow}");
        }
    }

    [Fact]
    public void AGlobalSetEveryFrameAllocatesNothing()
    {
        const int warmup = 30, measured = 90;
        var result = HostRunner.Run("spatial-globals-alloc", Output("spatial-globals-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Frames setting a global allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    private static int Sum((int R, int G, int B) c) => c.R + c.G + c.B;

    // The mean colour of a small square around a world point at `distance` from the camera.
    private static (int R, int G, int B) Average(PngImage image, float x, float y, float distance)
    {
        var cx = SpatialGlobalsScene.ScreenX(x, distance, image.Width / (float)image.Height) * image.Width;
        var cy = SpatialGlobalsScene.ScreenY(y, distance) * image.Height;
        var half = Math.Max(2, image.Height / 80);
        long r = 0, g = 0, b = 0, n = 0;
        for (var py = (int)cy - half; py <= (int)cy + half; py++)
            for (var px = (int)cx - half; px <= (int)cx + half; px++)
            {
                var i = (py * image.Width + px) * 4;
                r += image.Pixels[i];
                g += image.Pixels[i + 1];
                b += image.Pixels[i + 2];
                n++;
            }

        return ((int)(r / n), (int)(g / n), (int)(b / n));
    }
}
