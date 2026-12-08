using System.Numerics;

namespace MainframeEngine.Tests.Lighting;

/// <summary>Sun and moon directions: world Y up, north = -Z, east = +X at <c>northDegrees</c> 0.</summary>
public sealed class SolarPositionTests
{
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    [Fact]
    public void EquinoxNoonAtEquatorIsOverhead()
    {
        Assert.True(SolarPosition.SunDirection(12f, 0f, 80, 0f).Y > 0.999f);
    }

    [Fact]
    public void SunRisesInTheEastAndSetsInTheWest()
    {
        Assert.True(SolarPosition.SunDirection(6f, 45f, 172, 0f).X > 0f);
        Assert.True(SolarPosition.SunDirection(18f, 45f, 172, 0f).X < 0f);
    }

    [Fact]
    public void MidnightSunIsBelowHorizon()
    {
        Assert.True(SolarPosition.SunDirection(0f, 45f, 172, 0f).Y < 0f);
    }

    [Fact]
    public void PolarDayKeepsSunUp()
    {
        for (var h = 0; h < 24; h++)
        {
            var d = SolarPosition.SunDirection(h, 80f, 172, 0f);
            Assert.True(Finite(d));
            Assert.True(d.Y > 0f, $"hour {h}");
        }
    }

    [Fact]
    public void PolarNightKeepsSunDown()
    {
        for (var h = 0; h < 24; h++)
        {
            var d = SolarPosition.SunDirection(h, 80f, 355, 0f);
            Assert.True(Finite(d));
            Assert.True(d.Y < 0f, $"hour {h}");
        }
    }

    [Fact]
    public void MoonIsOppositeHourAngle()
    {
        for (var h = -3f; h < 30f; h += 1.7f)
        {
            var moon = SolarPosition.MoonDirection(h, 45f, 100, 30f);
            Assert.True((moon - SolarPosition.SunDirection(h + 12f, 45f, 100, 30f)).Length() < 1e-5f);
            Assert.Equal(1f, moon.Length(), 1e-5f);
        }
    }

    [Fact]
    public void NorthDegreesRotatesAboutY()
    {
        var a = SolarPosition.SunDirection(6f, 45f, 172, 0f);
        var b = SolarPosition.SunDirection(6f, 45f, 172, 90f);
        var expected = Vector3.Transform(a, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
        Assert.True((b - expected).Length() < 1e-5f);
        Assert.Equal(a.Y, b.Y, 1e-5f);
    }

    [Fact]
    public void OutOfRangeInputsStayFiniteAndNormalized()
    {
        foreach (var (h, lat, day) in new[] { (-5f, 90f, -10), (30f, -90f, 400), (1000f, 0f, 365) })
        {
            var d = SolarPosition.SunDirection(h, lat, day, -45f);
            Assert.True(Finite(d));
            Assert.Equal(1f, d.Length(), 1e-4f);
        }
    }

    [Fact]
    public void NoonSunIsSouthOfNorthernObserver()
    {
        Assert.True(SolarPosition.SunDirection(12f, 40f, 172, 0f).Z > 0f); // north is -Z
    }
}
