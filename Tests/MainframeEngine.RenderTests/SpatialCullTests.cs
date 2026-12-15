using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// Issue #262: an opaque spatial shader with <c>[cull(Cull.Disabled)]</c> draws its back faces in the colour pass (with
/// and without the depth prepass), the object-ID pass (the scene's pick self-check) and the shadow casters, as
/// <see cref="StandardMaterial3D.DoubleSided"/> does; a single-sided control is culled in all of them.
/// </summary>
public class SpatialCullTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Theory]
    [InlineData("spatial-cull")]
    [InlineData("spatial-cull-taa")] // the depth prepass, then the colour pass's LESS_OR_EQUAL on its depth
    public void CullDisabledSpatialShadersDrawPickAndShadowTheirBackFaces(string scene)
    {
        var result = HostRunner.Run(scene, Output(scene), "--capture", $"{SpatialCullScene.Frame}", "--frames", "16", "--hidden");

        Gates.AssertValidationClean(result);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertMatchesGolden(result, SpatialCullScene.Frame);

        var image = Png.ReadRgba8(result.Captures.Single(c => c.Frame == SpatialCullScene.Frame).Path);
        var x = SpatialCullScene.QuadX;
        var (r0, g0, b0) = Average(image, x[0] - 0.03f, x[0] + 0.03f, 0.47f, 0.53f);
        var (r1, g1, b1) = Average(image, x[1] - 0.03f, x[1] + 0.03f, 0.47f, 0.53f);
        var (r2, g2, b2) = Average(image, x[2] - 0.03f, x[2] + 0.03f, 0.47f, 0.53f);
        var (r3, g3, b3) = Average(image, x[3] - 0.03f, x[3] + 0.03f, 0.47f, 0.53f);
        TestContext.Current.SendDiagnosticMessage($"{scene}: centres ({r0},{g0},{b0}) ({r1},{g1},{b1}) ({r2},{g2},{b2}) ({r3},{g3},{b3})");
        Assert.True(r0 > 150 && g0 < 120, $"the spatial override's back face is not drawn: ({r0},{g0},{b0})");
        Assert.True(r1 > 150 && g1 < 120, $"the spatial surface material's back face is not drawn: ({r1},{g1},{b1})");
        Assert.True(g2 > 150 && r2 < 120, $"the double-sided standard material's back face is not drawn: ({r2},{g2},{b2})");
        Assert.True(r3 < 80 && g3 < 80 && b3 > r3, $"the single-sided control is drawn: ({r3},{g3},{b3})");

        // Shadows fall on the wall down and to the right of each quad: there for the three two-sided quads, not for the
        // control. The wall is 8 m from the camera, the quads 6 m (6 / 8 of their offset from the centre); the sun shifts
        // each shadow 0.4 m right, 0.04 of the frame there.
        for (var i = 0; i < x.Length; i++)
        {
            var shadowX = 0.5f + (x[i] - 0.5f) * 0.75f + 0.04f;
            var (r, g, b) = Average(image, shadowX - 0.025f, shadowX + 0.025f, 0.62f, 0.68f);
            var (wr, wg, wb) = Average(image, x[i] - 0.03f, x[i] + 0.03f, 0.85f, 0.95f); // the lit wall below it
            var shadowed = r + g + b < (wr + wg + wb) / 2;
            Assert.True(shadowed == (i < 3), $"quad {i}: wall under its shadow ({r},{g},{b}), lit wall ({wr},{wg},{wb})");
        }
    }

    // The mean colour of a region given as fractions of the image's width and height.
    private static (int R, int G, int B) Average(PngImage image, float x0, float x1, float y0, float y1)
    {
        long r = 0, g = 0, b = 0, n = 0;
        for (var y = (int)(y0 * image.Height); y < (int)(y1 * image.Height); y++)
            for (var x = (int)(x0 * image.Width); x < (int)(x1 * image.Width); x++)
            {
                var i = (y * image.Width + x) * 4;
                r += image.Pixels[i];
                g += image.Pixels[i + 1];
                b += image.Pixels[i + 2];
                n++;
            }

        return ((int)(r / n), (int)(g / n), (int)(b / n));
    }
}
