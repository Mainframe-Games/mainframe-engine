using System.Text;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Rendering;

/// <summary>ADR 0169: the post-processing profile resource, and the environment's reference to it.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class PostProcessProfileTests
{
    [Fact]
    public void ANewProfileIsTheEngineDefault()
    {
        var profile = new PostProcessProfile();
        Assert.Equal(PostProcessSettings.Default, profile.Settings);
        Assert.Equal(PostProcessSettings.Default, new SceneEnvironment().PostProcessSettings);
        Assert.Equal(PostProcessSettings.Default, new SceneEnvironment { PostProcess = profile }.PostProcessSettings);
    }

    [Fact]
    public void TheStructIsBuiltFromTheProfileAndTheLens()
    {
        var lut = CubeLut.FromFunction(2, static c => c, "id").ToTexture3D();
        var profile = new PostProcessProfile
        {
            Tonemapper = Tonemapper.Agx,
            TonemapExposure = 1.3f,
            AutoExposureEnabled = true,
            AutoExposureSpeed = 2f,
            GlowEnabled = true,
            GlowQuality = GlowQuality.High,
            GlowLevel5 = 0.25f,
            LightShaftsEnabled = true,
            LightShaftsSamples = 24,
            SsaoEnabled = true,
            SsaoRadius = 0.6f,
            AdjustmentEnabled = true,
            AdjustmentColorCorrection = lut,
            AdjustmentColorCorrectionStrength = 0.5f,
        };
        var expected = PostProcessSettings.Default with
        {
            Tonemapper = Tonemapper.Agx,
            TonemapExposure = 1.3f,
            AutoExposureEnabled = true,
            AutoExposureSpeed = 2f,
            GlowEnabled = true,
            GlowQuality = GlowQuality.High,
            GlowLevel5 = 0.25f,
            LightShaftsEnabled = true,
            LightShaftsSamples = 24,
            SsaoEnabled = true,
            SsaoRadius = 0.6f,
            AdjustmentEnabled = true,
            AdjustmentColorCorrection = lut,
            AdjustmentColorCorrectionStrength = 0.5f,
        };
        Assert.Equal(expected, profile.Settings);

        var lens = new CameraAttributesPractical { VignetteIntensity = 0.2f, DofBlurFarEnabled = true };
        var environment = new SceneEnvironment { PostProcess = profile, CameraAttributes = lens };
        Assert.Equal(lens.ApplyTo(expected), environment.PostProcessSettings);
        Assert.Equal(0.2f, environment.PostProcessSettings.VignetteIntensity);

        // FromSettings keeps everything but the lens.
        var copy = PostProcessProfile.FromSettings(environment.PostProcessSettings);
        Assert.Equal(expected, copy.Settings);
    }

    [Fact]
    public void EveryExportedMemberIsMovedFromAnOldEnvironment()
    {
        // The migration of 1.x scenes moves exactly the profile's properties (ResourceName is the base Resource's).
        var info = TypeRegistry.Get(typeof(PostProcessProfile))!;
        var exported = info.Properties.Select(p => p.Name).Where(n => n != nameof(Resource.ResourceName)).Order(StringComparer.Ordinal);
        Assert.Equal(exported, PostProcessProfile.MovedPropertyNames.Order(StringComparer.Ordinal));
        Assert.Equal(PostProcessProfile.MovedPropertyNames.Length, PostProcessProfile.MovedPropertyNames.Distinct().Count());
        foreach (var group in info.Properties.Where(p => p.Name != nameof(Resource.ResourceName)).Select(p => p.Group).Distinct())
            Assert.Contains(group, (string?[])["Tonemap", "Auto Exposure", "Glow", "Light Shafts", "SSAO", "SSGI", "SSR", "Adjustments"]);
    }

    [Fact]
    public void TheGlowMapIsGodotsGlowMapAndStrength()
    {
        // G8e.4 (ADR 0277): no map by default, Godot's 0.8 strength; both reach the settings the tonemap reads.
        var profile = new PostProcessProfile();
        Assert.Null(profile.GlowMap);
        Assert.Equal(0.8f, profile.GlowMapStrength);
        var map = Texture2D.FromPixels(1, 1, [10, 20, 30, 255]);
        profile.GlowMap = map;
        profile.GlowMapStrength = 0.5f;
        Assert.Same(map, profile.Settings.GlowMap);
        Assert.Equal(0.5f, profile.Settings.GlowMapStrength);
    }

    [Fact]
    public void ChangingAValueRaisesChangedOnce()
    {
        var profile = new PostProcessProfile();
        var environment = new SceneEnvironment { PostProcess = profile };
        var changes = 0;
        profile.Changed += () => changes++;
        profile.SsaoEnabled = true;
        Assert.Equal(1, changes);
        Assert.True(environment.PostProcessSettings.SsaoEnabled); // applies at once: the next frame reads it
        profile.SsaoEnabled = true; // unchanged: no event
        Assert.Equal(1, changes);
        profile.GlowIntensity = 0.5f;
        Assert.Equal(2, changes);
        Assert.Equal(0.5f, environment.PostProcessSettings.GlowIntensity);
    }

    [Fact]
    public void AnInlineProfileRoundTripsThroughAScene()
    {
        var environment = new SceneEnvironment
        {
            PostProcess = new PostProcessProfile { Tonemapper = Tonemapper.Filmic, GlowEnabled = true, SsaoEnabled = true, SsaoPower = 1.1f },
        };

        var json = SavedEnvironment.ToJson(environment);
        Assert.Contains("\"type\": \"PostProcessProfile\"", json, StringComparison.Ordinal);
        var copy = SavedEnvironment.Parse(json);
        Assert.Equal(environment.PostProcessSettings, copy.PostProcessSettings);
        Assert.Equal(1.1f, copy.PostProcess!.SsaoPower);
    }

    [Fact]
    public void SsrSettingsRoundTrip()
    {
        // ADR 0299: saved only when they differ from the defaults, read back exactly, and the tonemap ignores them.
        Assert.False(PostProcessSettings.Default.SsrEnabled);
        Assert.Equal(0.4f, PostProcessSettings.Default.SsrRoughnessCutoff);
        Assert.Equal(0f, PostProcessSettings.Default.SsrMaxDistance);

        var environment = new SceneEnvironment { PostProcess = new PostProcessProfile() };
        var json = SavedEnvironment.ToJson(environment);
        Assert.DoesNotContain("Ssr", json, StringComparison.Ordinal);

        environment.PostProcess.SsrEnabled = true;
        environment.PostProcess.SsrRoughnessCutoff = 0.3f;
        environment.PostProcess.SsrMaxDistance = 120f;
        json = SavedEnvironment.ToJson(environment);
        var copy = SavedEnvironment.Parse(json);
        Assert.Equal(environment.PostProcessSettings, copy.PostProcessSettings);
        Assert.True(copy.PostProcess!.SsrEnabled);
        Assert.Equal(0.3f, copy.PostProcess.SsrRoughnessCutoff);
        Assert.Equal(120f, copy.PostProcess.SsrMaxDistance);
        Assert.False(new PostEffectSettings(copy.PostProcessSettings, AntiAliasing.None, RenderDebugView.None).PostTonemap);
    }

    [Fact]
    public void ScreenSpaceGiSettingsRoundTrip()
    {
        // ADR 0444: saved only when they differ from the defaults, and read back exactly.
        var environment = new SceneEnvironment { PostProcess = new PostProcessProfile() };
        Assert.DoesNotContain("Ssgi", SavedEnvironment.ToJson(environment), StringComparison.Ordinal);

        environment.PostProcess.SsgiEnabled = true;
        environment.PostProcess.SsgiIntensity = 1.5f;
        environment.PostProcess.SsgiRadius = 6f;
        environment.PostProcess.SsgiThickness = 0.2f;
        var copy = SavedEnvironment.Parse(SavedEnvironment.ToJson(environment));
        Assert.Equal(environment.PostProcessSettings, copy.PostProcessSettings);
        Assert.Equal(6f, copy.PostProcess!.SsgiRadius);
    }

    [Fact]
    public void AProfileFileRoundTripsAndScenesReferenceIt()
    {
        var project = Path.Combine(Path.GetTempPath(), "mf-post-" + Guid.NewGuid().ToString("N"));
        var previous = AssetDatabase.Current;
        Directory.CreateDirectory(Path.Combine(project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(project);
        ResourceLoader.ClearCache();
        try
        {
            var profile = new PostProcessProfile
            {
                AutoExposureEnabled = true,
                AutoExposureScale = 0.2f,
                LightShaftsEnabled = true,
                GlowHdrThreshold = 3f,
                // ADR 0177
                AutoExposureMode = AutoExposureMode.Histogram,
                AutoExposureMetering = AutoExposureMetering.Uniform,
                AutoExposureHighPercent = 95f,
                AutoExposureHighlightProtection = true,
                AutoExposureHighlightWhite = 0.8f,
            };
            var uid = ResourceSaver.Save(profile, "Assets/PostProcess/look.mfres");
            var environment = new SceneEnvironment { PostProcess = profile };
            var json = SavedEnvironment.ToJson(environment);
            Assert.Contains(uid, json, StringComparison.Ordinal);
            Assert.DoesNotContain("AutoExposureScale", json, StringComparison.Ordinal); // in the file, not the scene

            ResourceLoader.ClearCache();
            var loaded = ResourceLoader.Load<PostProcessProfile>(uid);
            Assert.Equal(profile.Settings, loaded.Settings);
            var copy = SavedEnvironment.Parse(json);
            Assert.Same(loaded, copy.PostProcess); // one shared, cached profile
            loaded.Release();
        }
        finally
        {
            ResourceLoader.ClearCache();
            AssetDatabase.Current = previous;
            Directory.Delete(project, recursive: true);
        }
    }
}
