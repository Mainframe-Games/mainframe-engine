using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering;

/// <summary>The cloud field's C# mirror (<see cref="CloudField"/>, ADR 0297): noise, coverage, shadow.</summary>
public sealed class CloudFieldTests
{
    private static CloudFrameData Rows(float coverage, float density = 0.02f, float strength = 1f) => new(
        new Vector4(1500f, 1500f, coverage, density),
        new Vector4(0f, 0f, 1f / 4000f, strength),
        Vector4.Zero, Vector4.UnitY, Vector4.Zero, Vector4.UnitY);

    // The fraction of one period of the field with any cloud, and the thinnest density, at `coverage`.
    private static (float Covered, float Min) Survey(float coverage)
    {
        const int n = 256;
        var covered = 0;
        var min = 1f;
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var p = new Vector2((x + 0.5f) * CloudField.Period / n, (y + 0.5f) * CloudField.Period / n);
                var d = CloudField.Coverage(CloudField.Noise(p), coverage);
                if (d > 0f)
                    covered++;
                min = MathF.Min(min, d);
            }

        return (covered / (float)(n * n), min);
    }

    [Theory]
    [InlineData(0.25f)]
    [InlineData(0.5f)]
    [InlineData(0.75f)]
    public void CoveredFractionFollowsTheCoverage(float coverage)
    {
        var (covered, _) = Survey(coverage);
        TestContext.Current.SendDiagnosticMessage($"coverage {coverage}: covered {covered:F3}");
        Assert.InRange(covered, coverage - 0.12f, coverage + 0.12f);
    }

    [Fact]
    public void ZeroIsClearAndOneIsAClosedOvercast()
    {
        Assert.Equal(0f, Survey(0f).Covered);
        var (covered, min) = Survey(1f);
        Assert.Equal(1f, covered);
        Assert.True(min >= 0.4f, $"the thinnest overcast density is {min}");
    }

    [Fact]
    public void NoCriticalPointSitsOnAGrid()
    {
        // Issue #299: value noise on aligned lattices has zero slope at every vertex of every octave, so the field was flat
        // at each point of the scale grid, with straight contours through it (a wedge). The slope at the points of the
        // grid (and of the half grid) must be like the slope anywhere.
        static float Slope(Vector2 p)
        {
            const float e = 1e-3f;
            return new Vector2(CloudField.Noise(p + new Vector2(e, 0f)) - CloudField.Noise(p - new Vector2(e, 0f)),
                CloudField.Noise(p + new Vector2(0f, e)) - CloudField.Noise(p - new Vector2(0f, e))).Length() / (2f * e);
        }

        var random = new Random(299);
        var anywhere = 0f;
        for (var i = 0; i < 4096; i++)
            anywhere += Slope(new Vector2(random.NextSingle(), random.NextSingle()) * CloudField.Period);
        anywhere /= 4096;
        foreach (var spacing in new[] { 1f, 0.5f })
        {
            var onGrid = 0f;
            var count = 0;
            for (var y = 0f; y < CloudField.Period; y += spacing)
                for (var x = 0f; x < CloudField.Period; x += spacing, count++)
                    onGrid += Slope(new Vector2(x, y));
            onGrid /= count;
            Assert.True(onGrid > 0.5f * anywhere, $"the slope on the {spacing} grid is {onGrid / anywhere:F3} × the mean slope");
        }
    }

    [Fact]
    public void FieldTilesEveryPeriod()
    {
        for (var i = 0; i < 50; i++)
        {
            var p = new Vector2(i * 0.37f - 3f, i * 0.11f + 1f);
            Assert.Equal(CloudField.Noise(p), CloudField.Noise(p + new Vector2(CloudField.Period, 0f)), 4);
            Assert.Equal(CloudField.Noise(p), CloudField.Noise(p + new Vector2(0f, -CloudField.Period)), 4);
        }
    }

    [Fact]
    public void ShadowIsOneWithoutCloudsOrStrengthAndAboveTheLayer()
    {
        var sun = Vector3.Normalize(new Vector3(0.3f, 1f, 0.2f));
        Assert.Equal(1f, CloudField.Shadow(default, Vector3.Zero, sun));
        Assert.Equal(1f, CloudField.Shadow(Rows(1f, strength: 0f), Vector3.Zero, sun));
        Assert.Equal(1f, CloudField.Shadow(Rows(1f), new Vector3(0f, 3000f, 0f), sun)); // the layer's top
        Assert.True(CloudField.Shadow(Rows(1f), new Vector3(0f, 2250f, 0f), sun) > CloudField.Shadow(Rows(1f), Vector3.Zero, sun));
    }

    [Fact]
    public void OvercastShadowsTheGroundAndStaysFiniteForALowSun()
    {
        var rows = Rows(1f);
        var noon = CloudField.Shadow(rows, Vector3.Zero, Vector3.UnitY);
        Assert.True(noon < 0.01f, $"an overcast noon lets {noon} through");
        var low = CloudField.Shadow(rows, Vector3.Zero, Vector3.Normalize(new Vector3(1f, 0.001f, 0f)));
        Assert.True(float.IsFinite(low) && low is >= 0f and <= 1f);
        var thin = CloudField.Shadow(Rows(1f, density: 0.0001f), Vector3.Zero, Vector3.UnitY);
        Assert.True(thin > 0.8f, $"a thin overcast lets only {thin} through");
    }

    [Fact]
    public void WrappedOffsetKeepsTheField()
    {
        var offset = new Vector2(1e6f + 123.5f, -77_000f);
        var wrapped = CloudField.WrapOffset(offset, 4000f);
        Assert.InRange(wrapped.X, 0f, 32000f);
        Assert.InRange(wrapped.Y, 0f, 32000f);
        var a = CloudField.Noise((new Vector2(500f, 900f) - wrapped) / 4000f);
        var b = CloudField.Noise((new Vector2(500f, 900f) - offset) / 4000f);
        Assert.Equal(b, a, 2); // the unwrapped offset has lost precision, but the field is the same
    }
}

/// <summary>The <see cref="Sky"/> cloud settings and the frame data rows they pack into (ADR 0297).</summary>
public sealed class CloudSettingsTests
{
    [Fact]
    public void TheCloudQualitySettingRoundTrips()
    {
        Assert.Equal(CloudQuality.Volumetric, new ProjectSettings().Rendering.CloudQuality);
        Assert.DoesNotContain("cloudQuality", System.Text.Encoding.UTF8.GetString(new ProjectSettings().ToJson()), StringComparison.Ordinal);
        var settings = new ProjectSettings();
        settings.Rendering.CloudQuality = CloudQuality.Layer;
        Assert.Equal(CloudQuality.Layer, ProjectSettings.Parse(settings.ToJson(), "test.mfproj").Rendering.CloudQuality);
        Assert.Equal(CloudQuality.Layer, ProjectSettings.Parse(System.Text.Encoding.UTF8.GetBytes(
            """{ "format": 2, "rendering": { "cloudQuality": "layer" } }"""), "test.mfproj").Rendering.CloudQuality);
    }

    [Fact]
    public void TheVolumetricTierRunsOnlyForPhysicalCloudsAndTellsTheSky()
    {
        var env = new SceneEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Physical, CloudsEnabled = true } };
        Assert.True(env.VolumetricCloudSettings(CloudQuality.Volumetric).Active);
        Assert.Equal(6360_000f, env.VolumetricCloudSettings(CloudQuality.Volumetric).PlanetRadius, 1f);
        Assert.False(env.VolumetricCloudSettings(CloudQuality.Layer).Active);
        Assert.Equal(0f, env.GetFrameEnvironment(false).Clouds.Sun.W);
        Assert.Equal(1f, env.GetFrameEnvironment(false, volumetricClouds: true).Clouds.Sun.W);

        env.Sky.CloudsEnabled = false;
        Assert.False(env.VolumetricCloudSettings(CloudQuality.Volumetric).Active);
        env.Sky.CloudsEnabled = true;
        env.Sky.Mode = SkyEnvironmentType.Procedural;
        Assert.False(env.VolumetricCloudSettings(CloudQuality.Volumetric).Active);
        Assert.Equal(0f, env.GetFrameEnvironment(false, volumetricClouds: true).Clouds.Sun.W);
    }

    [Fact]
    public void TheBakedFieldFollowsTheNoise()
    {
        // The shaders read the noise baked over one period and blended between texel centres (CloudField.Sample).
        var max = 0f;
        for (var i = 0; i < 2000; i++)
        {
            var p = new Vector2(i * 0.0137f % 8f, i * 0.0291f % 8f);
            max = MathF.Max(max, MathF.Abs(CloudField.Sample(p) - CloudField.Noise(p)));
        }
        Assert.True(max < 0.02f, $"the baked field is {max:F4} off the noise");
        Assert.Equal(CloudField.Sample(new Vector2(1.3f, 2.7f)), CloudField.Sample(new Vector2(1.3f + 8f, 2.7f - 16f)), 4);
    }

    [Fact]
    public void DefaultsAreOffAndPackZero()
    {
        var sky = new Sky { Mode = SkyEnvironmentType.Physical };
        Assert.False(sky.CloudsEnabled);
        Assert.Equal(0.4f, sky.CloudCoverage);
        Assert.Equal(0.02f, sky.CloudDensity);
        Assert.Equal(1500f, sky.CloudBaseHeight);
        Assert.Equal(1500f, sky.CloudThickness);
        Assert.Equal(4000f, sky.CloudScale);
        Assert.Equal(10f, sky.CloudWindSpeed);
        Assert.Equal(1f, sky.CloudShadowStrength);
        var environment = new SceneEnvironment { Sky = sky };
        Assert.Equal(default, environment.CloudFrameData);
        Assert.Equal(default, environment.FrameEnvironment.Clouds);
        Assert.Equal(default, new SceneEnvironment().FrameEnvironment.Clouds);
    }

    [Fact]
    public void OnlyThePhysicalSkyPacksClouds()
    {
        var sky = new Sky { Mode = SkyEnvironmentType.Procedural, CloudsEnabled = true };
        var environment = new SceneEnvironment { Sky = sky };
        Assert.Equal(default, environment.CloudFrameData);
        sky.Mode = SkyEnvironmentType.Physical;
        var rows = environment.CloudFrameData;
        Assert.True(rows.Active);
        Assert.Equal(new Vector4(1500f, 1500f, 0.4f, 0.02f), rows.Layer);
        Assert.Equal(1f / 4000f, rows.Field.Z);
        Assert.Equal(1f, rows.Field.W);
        Assert.True(rows.Sun.X > 0f && rows.Sun.W == 0f); // the default sun is up
        sky.CloudCoverage = 0f;
        Assert.Equal(default, environment.CloudFrameData);
    }

    [Fact]
    public void FrameDataCarriesTheCloudRowsAfterTheTerrainRows()
    {
        Assert.Equal(1296, FrameData.Size); // + SSR's two rows after the clouds' (ADR 0299), then the reflection probes' (ADR 0307); voxel GI's two are before them (ADR 0448)
        Assert.Equal(FrameData.Size, Marshal.SizeOf<FrameData>());
        Assert.Equal(752, (int)Marshal.OffsetOf<FrameData>(nameof(FrameData.CloudLayer)));
        Assert.Equal(832, (int)Marshal.OffsetOf<FrameData>(nameof(FrameData.CloudMoonDirection)));
        var clouds = new CloudFrameData(new(1, 2, 3, 4), new(5, 6, 7, 8), new(9, 10, 11, 12), new(13, 14, 15, 16),
            new(17, 18, 19, 20), new(21, 22, 23, 24));
        var data = FrameData.From(Matrix4x4.Identity, Matrix4x4.CreatePerspectiveFieldOfView(1f, 1f, 0.1f, 100f), Vector3.Zero,
            new Silk.NET.Vulkan.Extent2D(4, 4), 0f, 1f, new FrameEnvironment(default, default, default, default, 0f, clouds));
        Assert.Equal(clouds.Layer, data.CloudLayer);
        Assert.Equal(clouds.Field, data.CloudField);
        Assert.Equal(clouds.Sun, data.CloudSun);
        Assert.Equal(clouds.SunDirection, data.CloudSunDirection);
        Assert.Equal(clouds.Moon, data.CloudMoon);
        Assert.Equal(clouds.MoonDirection, data.CloudMoonDirection);
    }

    [Fact]
    public void FrameSlangDeclaresTheSameRows()
    {
        var slang = File.ReadAllText(Path.Combine(TestAssets.TestPaths.RepositoryRoot(), "MainframeEngine/Assets/Shaders/include/frame.slang"));
        var at = slang.IndexOf("float4 terrainMacroHeight;", StringComparison.Ordinal);
        string[] rows = ["cloudLayer", "cloudField", "cloudSun", "cloudSunDirection", "cloudMoon", "cloudMoonDirection"];
        foreach (var row in rows)
        {
            var next = slang.IndexOf($"float4 {row};", at, StringComparison.Ordinal);
            Assert.True(next > at, $"frame.slang lacks {row} after the previous row");
            at = next;
        }
    }

    [Fact]
    public void ADayCycleLightsTheCloudsWithTheMoon()
    {
        var tree = new SceneTree();
        var world = tree.World;
        var sky = new Sky { Mode = SkyEnvironmentType.Physical, CloudsEnabled = true };
        var environment = new SceneEnvironment { Sky = sky };
        world.SetResource(environment);
        var sun = world.Spawn(LocalTransform.Identity, new DirectionalLightSource());
        var moon = world.Spawn(LocalTransform.Identity, new DirectionalLightSource());
        var cycle = world.Spawn(new DayCycle { Sun = sun, Moon = moon, TimeOfDay = 3f, MoonEnergy = 0.6f });
        tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
        Assert.True(sky.CloudMoonIlluminance.X > 0f, "the night moon lights no cloud");
        var rows = environment.CloudFrameData;
        Assert.Equal(new Vector4(Vector3.Normalize(sky.MoonDirection), 0f), rows.MoonDirection);
        Assert.Equal(Vector3.Zero, new Vector3(rows.Sun.X, rows.Sun.Y, rows.Sun.Z)); // the sun is down
        world.Get<DayCycle>(cycle).TimeOfDay = 12f;
        tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 2 });
        Assert.Equal(Vector3.Zero, sky.CloudMoonIlluminance);
        tree.Shutdown();
    }

    [Fact]
    public void CaptureKeyQuantizesTheDrift()
    {
        var rows = new SceneEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Physical, CloudsEnabled = true } }.CloudFrameData;
        rows = rows with { Sun = rows.Sun with { W = 1f } };
        var step = 4000f / 16f;
        var a = SkyRadiance.CaptureClouds(rows with { Field = rows.Field with { X = 10f } });
        var b = SkyRadiance.CaptureClouds(rows with { Field = rows.Field with { X = step - 1f } });
        var c = SkyRadiance.CaptureClouds(rows with { Field = rows.Field with { X = step + 1f } });
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(0f, a.Sun.W); // captures always draw the Layer tier
        Assert.Equal(default, SkyRadiance.CaptureClouds(default));
    }
}

/// <summary>The clouds' drift (<see cref="Sky.CloudOffset"/>, integrated by <see cref="SceneEnvironment"/>).</summary>
public sealed class CloudMotionTests
{
    [Fact]
    public void OffsetIntegratesTheWindAndPausesWithTheTree()
    {
        var tree = new SceneTree();
        var sky = new Sky { Mode = SkyEnvironmentType.Physical, CloudsEnabled = true, CloudWindSpeed = 20f };
        var environment = new SceneEnvironment { Sky = sky, WindDirection = new Vector3(1f, 0f, 0f) };
        tree.World.SetResource(environment);

        var frame = 0u;
        void Run(float seconds)
        {
            for (var i = 0; i < (int)MathF.Round(seconds * 60f); i++)
                tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = ++frame });
        }

        Run(10f);
        Assert.Equal(200f, sky.CloudOffset.X, 1);
        Assert.Equal(0f, sky.CloudOffset.Y, 4);

        tree.Paused = true;
        Run(5f);
        Assert.Equal(200f, sky.CloudOffset.X, 1);
        tree.Paused = false;

        // A speed change moves on from where the layer is: no jump.
        sky.CloudWindSpeed = 5f;
        tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = ++frame });
        Assert.Equal(200f + 5f / 60f, sky.CloudOffset.X, 2);

        // A vertical wind does not drift.
        var before = sky.CloudOffset;
        environment.WindDirection = Vector3.UnitY;
        Run(1f);
        Assert.Equal(before, sky.CloudOffset);
    }
}
