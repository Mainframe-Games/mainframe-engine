using System.Numerics;
using MainframeEngine.Ecs;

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
    public void ARangeWithMarginsDrawsUntilTheFarEdgeOfTheBand()
    {
        var range = new VisibilityRange(20f, 100f);
        Assert.False(Draws(range, 105f)); // without margins: the plain range
        Assert.False(Draws(range, 17f));
        Assert.False(range.Fades);
        Assert.Equal(new Vector2(1f, 0f), range.FadeAt(100f));

        range.BeginMargin = 5f;
        range.EndMargin = 10f;
        Assert.True(range.Fades);
        Assert.True(Draws(range, 105f));
        Assert.False(Draws(range, 110f)); // gone from end + margin
        Assert.True(Draws(range, 15f)); // drawn from begin − margin
        Assert.False(Draws(range, 14.9f));
        Assert.Equal(new Vector2(1f, 0.5f), range.FadeAt(100f));
        Assert.Equal(new Vector2(0.5f, 0f), range.FadeAt(20f));
        Assert.Equal(new Vector2(1f, 0f), range.FadeAt(50f));
        var row = range.ToRenderRange();
        Assert.Equal((25f, 90f), (row.WholeBegin, row.WholeEnd)); // in between nothing dithers
    }

    [Fact]
    public void ABeginMarginWiderThanTheBeginOpensTheNearBound()
    {
        var range = new VisibilityRange(4f, 0f) { BeginMargin = 6f };
        Assert.True(Draws(range, 0f));
        Assert.True(Draws(range, 1e6f));
        Assert.Equal(new Vector2(0.5f, 0f), range.FadeAt(4f));
    }

    // As the culling asks.
    private static bool Draws(in VisibilityRange range, float distance)
    {
        var row = range.ToRenderRange();
        return GeometryInstance3D.IsInVisibilityRange(distance, row.Begin, row.End);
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
