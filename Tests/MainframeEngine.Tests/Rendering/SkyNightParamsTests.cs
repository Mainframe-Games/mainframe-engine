using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Tests.Nodes;

namespace MainframeEngine.Tests.Rendering;

/// <summary>The physical sky's night terms (night glow, stars, moon disc) in <c>SkyParams</c>.</summary>
public sealed class SkyNightParamsTests
{
    private static SkyPhysical Physical() => new(new SpineNodeTests.HeadlessRenderer());

    [Fact]
    public void SkyParamsIs128Bytes() => Assert.Equal(128, Unsafe.SizeOf<SkyEnvironment.SkyParams>());

    [Fact]
    public void NightTermsZeroByDefault()
    {
        using var sky = Physical();
        var p = sky.CaptureParams;
        Assert.Equal(Vector4.Zero, p.Night);
        Assert.Equal(0f, p.Moon.W);
        Assert.Equal(0f, p.GroundColor.W);
        var resource = new Sky();
        Assert.Equal(0f, resource.NightSkyEnergy);
        Assert.Equal(0f, resource.StarsEnergy);
    }

    [Fact]
    public void NightFactorScalesGlowAndStars()
    {
        using var sky = Physical();
        sky.NightSkyEnergy = 2f;
        sky.StarsEnergy = 3f;
        sky.NightFactor = 1f;
        var full = sky.CaptureParams.Night;
        sky.NightFactor = 0.5f;
        var half = sky.CaptureParams.Night;
        Assert.True(full.X > 0f && full.Y > 0f && full.Z > 0f);
        Assert.Equal(3f, full.W, 5);
        Assert.Equal(full * 0.5f, half);
    }

    [Fact]
    public void StarsRotationPacksIntoSpareFields()
    {
        using var sky = Physical();
        var q = Quaternion.Normalize(new Quaternion(0.1f, -0.2f, 0.3f, 0.9f));
        sky.StarsRotation = q;
        var p = sky.CaptureParams;
        Assert.Equal(q, new Quaternion(p.SkyColor.W, p.HorizonColor.W, p.SunDirection.W, p.Sun.Y));
    }

    [Fact]
    public void MoonPacksWhenItHasColour()
    {
        using var sky = Physical();
        sky.MoonDirection = Vector3.Normalize(new Vector3(0.2f, 0.7f, -0.3f));
        sky.MoonColor = new Vector3(0.55f, 0.65f, 1f);
        sky.MoonAngularRadius = 1.2f;
        var p = sky.CaptureParams;
        Assert.Equal(1f, p.GroundColor.W);
        Assert.Equal(ColorSpace.SrgbToLinear(sky.MoonColor), new Vector3(p.GroundColor.X, p.GroundColor.Y, p.GroundColor.Z));
        Assert.Equal(sky.MoonDirection, new Vector3(p.Moon.X, p.Moon.Y, p.Moon.Z));
        Assert.Equal(MathF.Cos(float.DegreesToRadians(1.2f)), p.Moon.W, 6);
    }
}
