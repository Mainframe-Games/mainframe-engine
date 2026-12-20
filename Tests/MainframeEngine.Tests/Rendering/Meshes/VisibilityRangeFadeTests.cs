using System.Numerics;

namespace MainframeEngine.Tests.Rendering.Meshes;

/// <summary>#309: the dithered visibility-range fade (<see cref="VisibilityRangeFadeMode.Self"/>), its bands and keys (no GPU).</summary>
public sealed class VisibilityRangeFadeTests
{
    // A unit box centred at the origin: the distance is the camera's distance to the origin.
    private static readonly Aabb Box = new(new Vector3(-0.5f), new Vector3(0.5f));

    private static bool Keeps(Vector2 fade, float t) => t < fade.X && t >= fade.Y; // include/visibility_fade.slang

    [Theory]
    [InlineData(50f, 1f, 0f)] // inside the range: whole
    [InlineData(90f, 1f, 0f)] // the band's near edge
    [InlineData(100f, 1f, 0.5f)] // the end: half gone
    [InlineData(105f, 1f, 0.75f)]
    [InlineData(110f, 1f, 1f)] // the far edge: gone
    public void TheEndFadesOverACentredBand(float distance, float fadeIn, float fadeOut) =>
        Assert.Equal(new Vector2(fadeIn, fadeOut), GeometryInstance3D.VisibilityFade(distance, 0f, 100f, 0f, 10f));

    [Theory]
    [InlineData(5f, 0f)]
    [InlineData(10f, 0.5f)]
    [InlineData(15f, 1f)]
    [InlineData(40f, 1f)]
    public void TheBeginFadesInOverACentredBand(float distance, float fadeIn) =>
        Assert.Equal(new Vector2(fadeIn, 0f), GeometryInstance3D.VisibilityFade(distance, 10f, 0f, 5f, 0f));

    [Fact]
    public void ANodeAndItsStandInKeepComplementaryPixels()
    {
        // The shell ends at 100 m and the stand-in begins there, both with a 10 m margin: at any distance in the band each
        // dither threshold belongs to exactly one of them, so nothing doubles up and nothing is missing.
        for (var distance = 88f; distance <= 112f; distance += 0.5f)
        {
            var shell = GeometryInstance3D.VisibilityFade(distance, 0f, 100f, 0f, 10f);
            var standIn = GeometryInstance3D.VisibilityFade(distance, 100f, 0f, 10f, 0f);
            for (var t = 0.5f / 16f; t < 1f; t += 1f / 16f)
                Assert.True(Keeps(shell, t) ^ Keeps(standIn, t), $"{distance} m, t {t}");
        }
    }

    [Fact]
    public void SelfDrawsUntilTheFarEdgeOfTheBandAndDisabledIgnoresTheMargins()
    {
        var node = new MeshInstance3D { VisibilityRangeBegin = 20f, VisibilityRangeEnd = 100f, VisibilityRangeBeginMargin = 5f, VisibilityRangeEndMargin = 10f };
        Assert.False(node.IsInVisibilityRange(new Vector3(0f, 0f, 105f), Box)); // Disabled: the plain range
        Assert.False(node.IsInVisibilityRange(new Vector3(0f, 0f, 17f), Box));
        Assert.Equal(new Vector2(1f, 0f), node.GetVisibilityFade(new Vector3(0f, 0f, 100f), Box));

        node.VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self;
        Assert.True(node.IsInVisibilityRange(new Vector3(0f, 0f, 105f), Box));
        Assert.False(node.IsInVisibilityRange(new Vector3(0f, 0f, 110f), Box)); // gone from end + margin
        Assert.True(node.IsInVisibilityRange(new Vector3(0f, 0f, 15f), Box)); // drawn from begin − margin
        Assert.False(node.IsInVisibilityRange(new Vector3(0f, 0f, 14.9f), Box));
        Assert.Equal(new Vector2(1f, 0.5f), node.GetVisibilityFade(new Vector3(0f, 0f, 100f), Box));
        Assert.Equal(new Vector2(0.5f, 0f), node.GetVisibilityFade(new Vector3(0f, 0f, 20f), Box));
        Assert.Equal(new Vector2(1f, 0f), node.GetVisibilityFade(new Vector3(0f, 0f, 50f), Box));

        node.VisibilityRangeEndMargin = node.VisibilityRangeBeginMargin = 0f; // no band: no fade, the plain range
        Assert.Equal(new Vector2(1f, 0f), node.GetVisibilityFade(new Vector3(0f, 0f, 99f), Box));
        Assert.False(node.IsInVisibilityRange(new Vector3(0f, 0f, 100f), Box));
        node.Free();
    }

    [Fact]
    public void ABeginMarginWiderThanTheBeginOpensTheNearBound()
    {
        var node = new MeshInstance3D { VisibilityRangeBegin = 4f, VisibilityRangeBeginMargin = 6f, VisibilityRangeFadeMode = VisibilityRangeFadeMode.Self };
        Assert.True(node.IsInVisibilityRange(Vector3.Zero, Box));
        Assert.Equal(new Vector2(0.5f, 0f), node.GetVisibilityFade(new Vector3(0f, 0f, 4f), Box));
        node.Free();
    }

    [Fact]
    public void FadingCastersSortAfterTheOthersAndOnlyStandardShadersFade()
    {
        Assert.True(MeshRenderer.CasterKey(CullMode.Disabled, true, 0xFFFFF, 0xFFFFF, 4095, 7) < MeshRenderer.CasterKey(CullMode.Back, false, 0, 0, 0, 0, fades: true));
        Assert.True(PipelineKey.SupportsFade(ShaderSetId.MeshLit));
        Assert.True(PipelineKey.SupportsFade(ShaderSetId.MeshDepth));
        Assert.True(PipelineKey.SupportsFade(ShaderSetId.MeshOutline));
        Assert.False(PipelineKey.SupportsFade(ShaderSetId.MeshFoliage));
        Assert.False(PipelineKey.SupportsFade(ShaderSetId.MeshObjectId));
        Assert.False(PipelineKey.SupportsFade(ShaderSetId.MeshSpatial));
    }
}
