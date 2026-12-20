using System.Text.Json;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Lighting;

/// <summary>Per-light shadow settings: defaults, clamping, and their exported node properties in scene files.</summary>
public sealed class LightShadowSettingsTests
{
    [Fact]
    public void DefaultsDependOnTheLightType()
    {
        Assert.True(new DirectionalLight().CastsShadows);
        Assert.False(new SpotLight().CastsShadows); // #304: Godot's shadow_enabled default; a point light's is six passes
        Assert.False(new PointLight().CastsShadows);
        Assert.True(new DirectionalLight3D().CastsShadows);
        Assert.False(new SpotLight3D().CastsShadows);
        Assert.False(new OmniLight3D().CastsShadows);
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
    public void ShadowPropertiesRoundTripThroughScenes()
    {
        var root = new Node3D { Name = "Root" };
        var sun = new DirectionalLight3D
        {
            Name = "Sun",
            CastsShadows = false,
            ShadowResolution = 4096,
            ShadowBias = 0.25f,
            ShadowNormalBias = 2f,
            ShadowCascades = 3,
            ShadowSplitLambda = 0.5f,
            ShadowMaxDistance = 60f,
            ShadowCascadeBlend = 0.2f,
            ShadowOpacity = 0.45f,
        };
        var spot = new SpotLight3D { Name = "Spot", ShadowResolution = 256 };
        var lamp = new OmniLight3D { Name = "Lamp" };
        foreach (var child in new Node[] { sun, spot, lamp })
        {
            root.AddChild(child);
            child.Owner = root;
        }

        var json = SceneSaver.ToJson(root);
        var copy = PackedScene.Parse(json).Instantiate();
        var sunCopy = (DirectionalLight3D)copy.GetChild(0);
        Assert.False(sunCopy.CastsShadows);
        Assert.Equal(4096, sunCopy.ShadowResolution);
        Assert.Equal(0.25f, sunCopy.ShadowBias);
        Assert.Equal(2f, sunCopy.ShadowNormalBias);
        Assert.Equal(3, sunCopy.ShadowCascades);
        Assert.Equal(0.5f, sunCopy.ShadowSplitLambda);
        Assert.Equal(60f, sunCopy.ShadowMaxDistance);
        Assert.Equal(0.45f, sunCopy.ShadowOpacity);
        Assert.Equal(0.2f, sunCopy.ShadowCascadeBlend);
        Assert.Equal(256, ((SpotLight3D)copy.GetChild(1)).ShadowResolution);

        // Defaults are not written: the G8e.2 settings (ADR 0167) stay out of the sun's entry, the point light saves no
        // shadow properties.
        var sunProps = SceneJson.Node(SceneJson.Parse(json), "Sun").GetProperty("props");
        foreach (var name in new[] { "ShadowCacheMode", "ShadowCoarseCascades", "LightAngularDistance", "ContactShadows", "ContactShadowLength", "FarShadowEnabled", "FarShadowDistance" })
            Assert.False(sunProps.TryGetProperty(name, out _), $"{name} was saved at its default");
        var lampEntry = SceneJson.Node(SceneJson.Parse(json), "Lamp");
        Assert.False(lampEntry.TryGetProperty("props", out _));

        copy.Free();
        root.Free();
    }

    [Theory]
    [InlineData("OmniLight3D", "", "", true)] // version 1, every property at its default (no "props")
    [InlineData("SpotLight3D", "", """, "props": { "Range": 5 }""", true)] // version 1, other props
    [InlineData("OmniLight3D", "", """, "props": { "CastsShadows": false }""", false)] // version 1, explicit
    [InlineData("SpotLight3D", """, "v": 2""", "", false)] // version 2: the new default
    [InlineData("OmniLight3D", """, "v": 2""", """, "props": { "CastsShadows": true }""", true)]
    public void VersionOneOmniAndSpotLightsKeepTheirShadows(string type, string version, string props, bool expected)
    {
        var json = $$"""{ "format": 1, "root": { "type": "{{type}}", "name": "Lamp"{{version}}{{props}} } }""";
        var light = PackedScene.Parse(System.Text.Encoding.UTF8.GetBytes(json)).Instantiate<Light3D>();
        try
        {
            Assert.Equal(expected, light.CastsShadows);
        }
        finally
        {
            light.Free();
        }
    }

    [Fact]
    public void ShadowQualitySettingsRoundTripThroughScenes()
    {
        // ADR 0167: staggered cascades, coarse cascades, PCSS, contact shadows and the far shadow on DirectionalLight3D, and
        // a geometry instance's caster LOD.
        var root = new Node3D { Name = "Root" };
        var sun = new DirectionalLight3D
        {
            Name = "Sun",
            ShadowCacheMode = ShadowCacheMode.Staggered,
            ShadowCoarseCascades = 2,
            LightAngularDistance = 0.5f,
            ContactShadows = true,
            ContactShadowLength = 0.4f,
            FarShadowEnabled = true,
            FarShadowDistance = 300f,
        };
        var mesh = new MeshInstance3D { Name = "Impostor", ShadowCasterLod = ShadowCasterLod.Coarse };
        foreach (var child in new Node[] { sun, mesh })
        {
            root.AddChild(child);
            child.Owner = root;
        }

        var copy = PackedScene.Parse(SceneSaver.ToJson(root)).Instantiate();
        var sunCopy = (DirectionalLight3D)copy.GetChild(0);
        Assert.Equal(ShadowCacheMode.Staggered, sunCopy.ShadowCacheMode);
        Assert.Equal(2, sunCopy.ShadowCoarseCascades);
        Assert.Equal(0.5f, sunCopy.LightAngularDistance);
        Assert.True(sunCopy.ContactShadows);
        Assert.Equal(0.4f, sunCopy.ContactShadowLength);
        Assert.True(sunCopy.FarShadowEnabled);
        Assert.Equal(300f, sunCopy.FarShadowDistance);
        Assert.Equal(ShadowCasterLod.Coarse, ((MeshInstance3D)copy.GetChild(1)).ShadowCasterLod);

        copy.Free();
        root.Free();
    }
}
