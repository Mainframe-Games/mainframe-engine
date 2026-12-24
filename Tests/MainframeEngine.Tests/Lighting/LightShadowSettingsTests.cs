using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Lighting;

/// <summary>Per-light shadow settings: defaults, clamping, and what of a light's component is in a scene file.</summary>
public sealed class LightShadowSettingsTests
{
    [Fact]
    public void DefaultsDependOnTheLightType()
    {
        Assert.True(new DirectionalLight().CastsShadows);
        Assert.False(new SpotLight().CastsShadows); // #304: Godot's shadow_enabled default; a point light's is six passes
        Assert.False(new PointLight().CastsShadows);
        Assert.True(new DirectionalLightSource().Shadow.Casts);
        Assert.False(new SpotLightSource().Shadow.Casts);
        Assert.False(new OmniLightSource().Shadow.Casts);
        Assert.Equal(2048, new DirectionalLight().ShadowResolution);
        Assert.Equal(1024, new SpotLight().ShadowResolution);
        Assert.Equal(512, new PointLight().ShadowResolution);
        var sun = new DirectionalLight();
        Assert.Equal(4, sun.CascadeCount);
        Assert.Equal(0.75f, sun.CascadeSplitLambda);
        Assert.Equal(100f, sun.MaxShadowDistance);
        Assert.Equal(1f, sun.ShadowOpacity); // Godot's default: a full shadow
    }

    [Fact]
    public void ShadowOpacityIsClampedToTheUnitRange()
    {
        Assert.Equal(0f, new SpotLight { ShadowOpacity = -0.5f }.ShadowOpacity);
        Assert.Equal(1f, new PointLight { ShadowOpacity = 3f }.ShadowOpacity);
        Assert.Equal(0.45f, new DirectionalLight { ShadowOpacity = 0.45f }.ShadowOpacity);
    }

    [Fact]
    public void SettingsAreClamped()
    {
        var sun = new DirectionalLight { ShadowResolution = 10, CascadeCount = 9, CascadeSplitLambda = 2f, CascadeBlend = 1f, ShadowBias = -1f, ShadowNormalBias = 99f };
        Assert.Equal(Light.MinShadowResolution, sun.ShadowResolution);
        Assert.Equal(4, sun.CascadeCount);
        Assert.Equal(1f, sun.CascadeSplitLambda);
        Assert.Equal(0.5f, sun.CascadeBlend);
        Assert.Equal(0f, sun.ShadowBias);
        Assert.Equal(16f, sun.ShadowNormalBias);
        sun.ShadowResolution = 100_000;
        Assert.Equal(Light.MaxShadowResolution, sun.ShadowResolution);
    }

    [Theory]
    [InlineData(1000, 1024)]
    [InlineData(700, 512)]
    [InlineData(768, 1024)] // ties round up
    [InlineData(2048, 2048)]
    public void ResolutionRoundsToTheNearestPowerOfTwo(int requested, int expected)
    {
        Assert.Equal(expected, new SpotLight { ShadowResolution = requested }.ShadowResolutionPow2);
    }

    [Fact]
    public void ShadowSettingsRoundTripThroughScenes()
    {
        using var world = new World();
        // Staggered cascades, coarse cascades, soft and contact shadows and the far shadow are ADR 0167.
        var sun = new DirectionalLightSource
        {
            Shadow = new LightShadow { Casts = false, Resolution = 4096, Bias = 0.25f, NormalBias = 2f, Opacity = 0.45f },
            ShadowCascades = 3,
            ShadowSplitLambda = 0.5f,
            ShadowMaxDistance = 60f,
            ShadowCascadeBlend = 0.2f,
            ShadowCacheMode = ShadowCacheMode.Staggered,
            ShadowCoarseCascades = 2,
            LightAngularDistance = 0.5f,
            ContactShadows = true,
            ContactShadowLength = 0.4f,
            FarShadowEnabled = true,
            FarShadowDistance = 300f,
        };
        var spot = new SpotLightSource { Shadow = new LightShadow { Casts = true, Resolution = 256 } };
        var ids = new Dictionary<string, Entity>
        {
            ["sun"] = world.Spawn(LocalTransform.Identity, sun),
            ["spot"] = world.Spawn(LocalTransform.Identity, spot),
            ["impostor"] = world.Spawn(LocalTransform.Identity, new MeshInstance { ShadowCasterLod = ShadowCasterLod.Coarse }),
        };

        using var loaded = new World();
        var copy = EntityScene.Parse(EntityScene.FromWorld(world, ids).ToJson()).Spawn(loaded);
        Assert.Equal(sun, loaded.Read<DirectionalLightSource>(copy["sun"]));
        Assert.Equal(spot, loaded.Read<SpotLightSource>(copy["spot"]));
        Assert.Equal(ShadowCasterLod.Coarse, loaded.Read<MeshInstance>(copy["impostor"]).ShadowCasterLod);
    }
}
