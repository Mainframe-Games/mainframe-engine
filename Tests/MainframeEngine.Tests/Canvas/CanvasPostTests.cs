using System.Numerics;

namespace MainframeEngine.Tests.Canvas;

/// <summary>The 2D canvas's post-processing (ADR 0185): its maths. What a frame has of it is in <c>CanvasDrawingTests</c>.</summary>
public sealed class CanvasPostTests
{
    [Fact]
    public void DefaultGradeIsTheIdentity()
    {
        var s = new CanvasPostSettings { Enabled = true };
        var c = new Vector3(0.7f, 0.2f, 0.4f);
        var g = CanvasPostMath.Grade(c, s);
        Assert.Equal(c.X, g.X, 5);
        Assert.Equal(c.Y, g.Y, 5);
        Assert.Equal(c.Z, g.Z, 5);
    }

    [Fact]
    public void ZeroSaturationIsGreyAndTintMultipliesByStrength()
    {
        var grey = CanvasPostMath.Grade(new Vector3(0.9f, 0.1f, 0.3f), new CanvasPostSettings { Saturation = 0f });
        Assert.Equal(grey.X, grey.Y, 5);
        Assert.Equal(grey.Y, grey.Z, 5);

        var tinted = CanvasPostMath.Grade(new Vector3(0.5f), new CanvasPostSettings { Tint = new Vector4(0f, 1f, 1f, 0.5f) });
        Assert.Equal(0.25f, tinted.X, 5);
        Assert.Equal(0.5f, tinted.Y, 5);
    }

    [Fact]
    public void TheVignetteIsClearInTheMiddleAndFullAtTheCorners()
    {
        var s = new CanvasPostSettings { VignetteStrength = 0.8f, VignetteRadius = 0.3f, VignetteSoftness = 0.3f };
        Assert.Equal(0f, CanvasPostMath.Vignette(new Vector2(0.5f), 16f / 9f, s));
        Assert.Equal(0.8f, CanvasPostMath.Vignette(Vector2.Zero, 16f / 9f, s), 5);
    }

    [Fact]
    public void TheBrightPassKeepsNothingBelowTheKneeAndTheExcessAboveTheThreshold()
    {
        Assert.Equal(0f, CanvasPostMath.BrightPass(new Vector3(0.2f), 0.8f, 0.5f));
        var weight = CanvasPostMath.BrightPass(new Vector3(1f), 0.5f, 0.5f);
        Assert.Equal(0.5f, weight, 4); // well above the knee: luma 1 − threshold 0.5, over luma 1
    }
}
