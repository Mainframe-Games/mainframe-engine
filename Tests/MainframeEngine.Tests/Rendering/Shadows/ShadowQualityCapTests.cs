using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Rendering;

/// <summary>
/// Issue #303: a light setting the shadow quality caps is logged once, and a camera's
/// <see cref="CameraView.ShadowQualityLimit"/> lowers its view's quality (no GPU).
/// </summary>
public sealed class ShadowQualityCapTests
{
    private static PerspectiveCamera Camera() => new()
    {
        Position = new Vector3(0, 3, 8),
        Forward = Vector3.Normalize(new Vector3(0, -0.3f, -1f)),
        AspectRatio = 16f / 9f,
        FieldOfView = 60f,
        Near = 0.1f,
        Far = 500f,
    };

    private static ShadowPlanner Planner(ShadowQuality quality)
    {
        var settings = ShadowQualitySettings.For(quality);
        return new ShadowPlanner
        {
            MaxAtlasSize = settings.MaxAtlasSize,
            Filter = settings.Filter,
            FilterRadius = settings.FilterRadius,
            CascadeLimit = settings.CascadeLimit,
            ResolutionLimit = settings.ResolutionLimit,
            ContactShadows = settings.ContactShadows,
        };
    }

    private static LightEnvironment Lights(params Light[] lights)
    {
        var environment = new LightEnvironment();
        foreach (var light in lights)
            environment.AddLight(light);
        return environment;
    }

    private static DirectionalLight Sun() => new()
    {
        Direction = Vector3.Normalize(new Vector3(-0.4f, -1f, -0.6f)),
        CascadeCount = 4,
        AngularDistance = 2f,
        ContactShadows = true,
        ShadowResolution = 4096,
    };

    [Fact]
    public void MediumCapsTheIssuesSunAndHighCapsNothing()
    {
        var sun = Sun();
        Planner(ShadowQuality.High).Plan(Lights(sun), Camera(), Aabb.Empty);
        Assert.Equal(ShadowCaps.None, sun.LoggedShadowCaps);

        Planner(ShadowQuality.Medium).Plan(Lights(sun), Camera(), Aabb.Empty);
        Assert.Equal(ShadowCaps.Resolution | ShadowCaps.Cascades | ShadowCaps.SoftShadows | ShadowCaps.ContactShadows,
            sun.LoggedShadowCaps);
    }

    [Fact]
    public void ACapIsLoggedOncePerLight()
    {
        var sun = new DirectionalLight { Direction = -Vector3.UnitY, AngularDistance = 2f };
        var planner = Planner(ShadowQuality.Medium);
        planner.Plan(Lights(sun), Camera(), Aabb.Empty);
        Assert.Equal(ShadowCaps.Cascades | ShadowCaps.SoftShadows, sun.LoggedShadowCaps);

        // A later frame with a further cap adds only it; the logged set never shrinks.
        planner.ResolutionLimit = 1024;
        planner.Plan(Lights(sun), Camera(), Aabb.Empty);
        Assert.Equal(ShadowCaps.Cascades | ShadowCaps.SoftShadows | ShadowCaps.Resolution, sun.LoggedShadowCaps);
    }

    [Fact]
    public void SpotAndPointResolutionsAreCheckedToo()
    {
        var spot = new SpotLight { Position = new Vector3(0, 5, 0), Direction = -Vector3.UnitY, Range = 12f, ShadowResolution = 2048, CastsShadows = true };
        var point = new PointLight { Position = new Vector3(3, 2, 0), Range = 8f, ShadowResolution = 2048, CastsShadows = true };
        var small = new PointLight { Position = new Vector3(-3, 2, 0), Range = 8f, ShadowResolution = 512, CastsShadows = true };
        Planner(ShadowQuality.Low).Plan(Lights(spot, point, small), Camera(), Aabb.Empty);

        Assert.Equal(ShadowCaps.Resolution, spot.LoggedShadowCaps);
        Assert.Equal(ShadowCaps.Resolution, point.LoggedShadowCaps);
        Assert.Equal(ShadowCaps.None, small.LoggedShadowCaps);
    }

    [Fact]
    public void TheLogLineNamesEverySettingAndItsLimit()
    {
        var planner = Planner(ShadowQuality.Medium);
        var text = planner.DescribeCaps(Sun(), ShadowCaps.Resolution | ShadowCaps.Cascades | ShadowCaps.SoftShadows | ShadowCaps.ContactShadows);

        Assert.Contains("ShadowResolution 4096 is limited to 2048", text);
        Assert.Contains("CascadeCount 4 is limited to 3", text);
        Assert.Contains("AngularDistance 2 needs the Pcss filter", text);
        Assert.Contains("ContactShadows", text);
    }

    [Theory]
    [InlineData(ShadowQuality.High, ShadowQuality.High, ShadowQuality.High)]
    [InlineData(ShadowQuality.High, ShadowQuality.Medium, ShadowQuality.Medium)]
    [InlineData(ShadowQuality.Medium, ShadowQuality.Low, ShadowQuality.Low)]
    [InlineData(ShadowQuality.Low, ShadowQuality.High, ShadowQuality.Low)] // the player's choice stays the ceiling
    [InlineData(ShadowQuality.Medium, ShadowQuality.High, ShadowQuality.Medium)]
    public void ACameraOnlyLowersItsViewsQuality(ShadowQuality project, ShadowQuality limit, ShadowQuality expected)
    {
        var camera = Shown(limit);
        Assert.Equal(expected, RenderServer.ViewShadowQuality(project, camera));
        Assert.Equal(project, RenderServer.ViewShadowQuality(project, null));
    }

    [Fact]
    public void ACameraCannotTurnShadowsOff()
    {
        Assert.Equal(ShadowQuality.High, new CameraView().ShadowQualityLimit);
        Assert.Equal(ShadowQuality.Low, Shown(ShadowQuality.Off).ShadowQualityLimit);
    }

    private static EntityCamera Shown(ShadowQuality limit)
    {
        var tree = new SceneTree();
        var camera = new EntityCamera(tree.Root, tree.World);
        camera.Show(new CameraView { ShadowQualityLimit = limit }, Matrix4x4.Identity);
        return camera;
    }
}
