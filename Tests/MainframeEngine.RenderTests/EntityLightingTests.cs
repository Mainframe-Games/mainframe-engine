using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#371, #374: meshes, lights, decals and probes of entities give the picture of the nodes they were made from (<c>RENDER_ENTITIES=1</c>).</summary>
public class EntityLightingTests
{
    [Theory]
    [InlineData("multi-light", 30)] // a sun, a spot light and a point light, with shadows
    [InlineData("clustered-lights", 8)] // 204 lights in the clusters, 200 of them moving
    [InlineData("decals", 6)]
    [InlineData("reflection-probe", 10)]
    [InlineData("probes", 10)]
    [InlineData("lit-shapes", 10)]
    [InlineData("materials", 6)] // blended surfaces, which are drawn one by one
    [InlineData("instances", 6)]
    [InlineData("outline", 6)] // next passes and overlays
    [InlineData("csm", 6)]
    [InlineData("lod", 6)]
    [InlineData("visibility-fade", 6)]
    [InlineData("taa-ghost", 20)] // the motion of a box, which TAA follows
    [InlineData("sky-physical", 6)] // the environment as a resource, lit by the sun of an entity
    [InlineData("volumetric-fog", 10)]
    [InlineData("post-dof", 6)]
    public void EntitiesLookLikeTheNodes(string scene, int frame)
    {
        var nodes = Render(scene, frame, []);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" });

        // The rotation goes through a quaternion, which moves some values by a step.
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    /// <summary>The same, through the converter of <c>mfe scene upgrade</c> and a scene file. Scenes with textures made in code are left out: no file can hold those.</summary>
    [Theory]
    [InlineData("reflection-probe", 10)]
    [InlineData("outline", 6)]
    [InlineData("csm", 6)]
    [InlineData("lod", 6)]
    [InlineData("visibility-fade", 6)]
    [InlineData("sky-physical", 6)]
    [InlineData("volumetric-fog", 10)]
    [InlineData("post-dof", 6)]
    public void AConvertedSceneLooksTheSame(string scene, int frame)
    {
        var nodes = Render(scene, frame, []);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "scene" });
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    [Fact]
    public void MovingMeshesAllocateNothingPerFrame()
    {
        const int warmup = 60, measured = 120;
        var output = Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "entity-lighting", "lit-shapes-alloc");
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" }, "lit-shapes", output, "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertValidationClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    private static PngImage Render(string scene, int frame, Dictionary<string, string> environment)
    {
        var output = Path.Combine(RenderTestEnvironment.ArtifactsDirectory, environment.Count == 0 ? "entity-lighting-nodes" : "entity-lighting", scene);
        var result = HostRunner.RunWithEnvironment(environment, scene, output, "--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden");
        Gates.AssertValidationClean(result);
        return Png.ReadRgba8(result.Captures.Single().Path);
    }
}
