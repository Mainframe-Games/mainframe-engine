using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#371, #374: meshes, lights, decals and probes of entities give the picture of the nodes they were made from (<c>RENDER_ENTITIES=1</c>).</summary>
public class EntityLightingTests
{
    // The light turns by a rounding step through its quaternion, and a shadow that is cut out by an alpha test then has a pixel more or less at its edge.
    private const int AlphaTestedShadow = 12;

    // The same rounding of the sun moves single glints on the water.
    private const int Glitter = 60;

    [Theory]
    [InlineData("reflection-probe", 10)]
    [InlineData("probes", 10)]
    [InlineData("viewport-material", 12)] // two views with worlds of their own (ADR 0399)
    [InlineData("terrain", 10)] // levels of detail (ADR 0394)
    [InlineData("terrain-faceted", 10)]
    [InlineData("terrain-splat", 10)]
    [InlineData("terrain-splat-layers", 5)]
    [InlineData("water", 30, Glitter)] // a carved stream (ADR 0395)
    [InlineData("water-fall", 30)] // its fall and spray
    [InlineData("ocean", 30, Glitter)]
    [InlineData("tree-realistic", 30, AlphaTestedShadow)] // single trees in the wind (ADR 0396)
    [InlineData("tree-lowpoly", 30)]
    [InlineData("tree-forest", 30, AlphaTestedShadow)] // a level for each chunk
    [InlineData("tree-forest-g8e", 30, AlphaTestedShadow)] // a level for each tree, and impostors
    [InlineData("tree-shadow-handoff", 30, AlphaTestedShadow)]
    [InlineData("terrain-foliage", 30)] // grass that sways, thins and ends
    public void EntitiesLookLikeTheNodes(string scene, int frame, int allowed = 0)
    {
        var nodes = Render(scene, frame, []);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" });

        // The rotation goes through a quaternion, which moves some values by a step.
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels <= allowed, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    /// <summary>The same, through the converter of <c>mfe scene upgrade</c> and a scene file. Scenes with textures made in code are left out: no file can hold those.</summary>
    [Theory]
    [InlineData("reflection-probe", 10)]
    public void AConvertedSceneLooksTheSame(string scene, int frame, int allowed = 0)
    {
        var nodes = Render(scene, frame, []);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "scene" });
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels <= allowed, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    /// <summary>The same in 2D, where the textures of the scenes are made in code, so without the file (ADR 0362).</summary>
    [Theory]
    [InlineData("particles-2d", 30, 480)] // GPU emitters, in their own space and on the canvas (ADR 0365)
    [InlineData("tiles", 3, 480)] // tile maps, and sprites that stand on them (ADR 0364)
    public void AConvertedCanvasLooksTheSame(string scene, int frame, int width)
    {
        string[] size = ["--size", $"{width}x270"];
        var nodes = Render(scene, frame, [], size);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "converted" }, size);
        // The camera of the scene is turned, and the rotations of nodes and entities are multiplied in another order.
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 2);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    [Theory]
    [InlineData("terrain", 240)] // the camera goes round it: levels change
    [InlineData("terrain-foliage", 240)]
    [InlineData("water", 240)]
    [InlineData("tree-forest", 60)]
    [InlineData("ocean-fly", 120)] // the camera moves on, and the grid with it
    public void MovingMeshesAllocateNothingPerFrame(string scene, int warmup, params string[] arguments)
    {
        const int measured = 120;
        var output = Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "entity-lighting", $"{scene}-alloc");
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" }, scene, output, ["--alloc", $"{warmup}:{measured}", "--hidden", .. arguments]);
        Gates.AssertValidationClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    private static PngImage Render(string scene, int frame, Dictionary<string, string> environment, params string[] arguments)
    {
        var output = Path.Combine(RenderTestEnvironment.ArtifactsDirectory, environment.Count == 0 ? "entity-lighting-nodes" : "entity-lighting", scene + string.Concat(arguments));
        var result = HostRunner.RunWithEnvironment(environment, scene, output, ["--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden", .. arguments]);
        Gates.AssertValidationClean(result);
        return Png.ReadRgba8(result.Captures.Single().Path);
    }
}
