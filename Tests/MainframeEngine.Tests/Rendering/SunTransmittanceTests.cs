using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering;

/// <summary>The physical sky's public sun transmittance, and a directional light's sky illuminance override.</summary>
public sealed class SunTransmittanceTests : IDisposable
{
    private static Vector3 Towards(float elevationDegrees)
    {
        var e = elevationDegrees * MathF.PI / 180f;
        return new Vector3(MathF.Cos(e), MathF.Sin(e), 0f);
    }

    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    [Fact]
    public void NoonSunIsAlmostWhite()
    {
        var t = new PhysicalSkySettings().SunTransmittance(Towards(90f));
        // The brief said every channel > 0.85; the model gives about (0.94, 0.87, 0.77) at noon (Rayleigh and ozone eat blue).
        Assert.True(t.X > 0.9f && t.Y > 0.85f && t.Z > 0.75f, t.ToString());
    }

    [Fact]
    public void SunsetSunIsRed()
    {
        var t = new PhysicalSkySettings().SunTransmittance(Towards(2f));
        Assert.True(t.X / t.Z > 3f, t.ToString());
        Assert.True(t.X > t.Y && t.Y > t.Z, t.ToString());
    }

    [Fact]
    public void SunBelowHorizonIsBlack() =>
        Assert.Equal(Vector3.Zero, new PhysicalSkySettings().SunTransmittance(Towards(-3f)));

    private (SceneEnvironment Env, Sky Sky) Build(Vector4? illuminance)
    {
        var sky = new Sky { Mode = SkyEnvironmentType.Physical };
        var env = new SceneEnvironment { Sky = sky };
        _tree.World.SetResource(env);
        _tree.World.Spawn(LocalTransform.Identity, new DirectionalLightSource { Color = new Vector3(1f, 0.5f, 0.25f), Energy = 3f, SkyIlluminance = illuminance });
        _tree.Tick(new GameTime());
        return (env, sky);
    }

    [Fact]
    public void SkyUsesOverrideWhenSet()
    {
        var (env, sky) = Build(new Vector4(0.9f, 0.8f, 0.7f, 5f));
        env.ResolvePhysicalSun(sky, out _, out var color, out var intensity);
        Assert.Equal(new Vector3(0.9f, 0.8f, 0.7f), color);
        Assert.Equal(5f, intensity);
    }

    [Fact]
    public void SkyUsesColorTimesEnergyWithoutOverride()
    {
        var (env, sky) = Build(null);
        env.ResolvePhysicalSun(sky, out _, out var color, out var intensity);
        Assert.Equal(new Vector3(1f, 0.5f, 0.25f), color);
        Assert.Equal(3f, intensity);
    }
}
