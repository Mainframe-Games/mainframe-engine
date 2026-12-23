using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#371: lights, decals and probes of entities give the picture of the nodes they were made from (<c>RENDER_ENTITIES=1</c>).</summary>
public class EntityLightingTests
{
    [Theory]
    [InlineData("multi-light", 30)] // a sun, a spot light and a point light, with shadows
    [InlineData("clustered-lights", 8)] // 204 lights in the clusters, 200 of them moving
    [InlineData("decals", 6)]
    [InlineData("reflection-probe", 10)]
    [InlineData("probes", 10)]
    public void EntitiesLookLikeTheNodes(string scene, int frame)
    {
        var nodes = Render(scene, frame, []);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" });

        // The rotation goes through a quaternion, which moves some values by a step.
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    private static PngImage Render(string scene, int frame, Dictionary<string, string> environment)
    {
        var output = Path.Combine(RenderTestEnvironment.ArtifactsDirectory, environment.Count == 0 ? "entity-lighting-nodes" : "entity-lighting", scene);
        var result = HostRunner.RunWithEnvironment(environment, scene, output, "--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden");
        Gates.AssertValidationClean(result);
        return Png.ReadRgba8(result.Captures.Single().Path);
    }
}
