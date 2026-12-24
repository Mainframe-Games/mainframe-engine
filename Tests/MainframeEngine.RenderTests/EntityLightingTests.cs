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
    [InlineData("multi-light", 30)] // a sun, a spot light and a point light, with shadows
    [InlineData("clustered-lights", 8)] // 204 lights in the clusters, 200 of them moving
    [InlineData("decals", 6)]
    [InlineData("reflection-probe", 10)]
    [InlineData("probes", 10)]
    [InlineData("lit-shapes", 10)]
    [InlineData("viewport-material", 12)] // two views with worlds of their own (ADR 0399)
    [InlineData("materials", 6)] // blended surfaces, which are drawn one by one
    [InlineData("instances", 6)]
    [InlineData("outline", 6)] // next passes and overlays
    [InlineData("csm", 6)]
    [InlineData("lod", 6)]
    [InlineData("visibility-fade", 6)]
    [InlineData("grid-analytic", 4)]
    [InlineData("sprite-billboard", 10)] // which face the camera
    [InlineData("taa-ghost", 20)] // the motion of a box, which TAA follows
    [InlineData("sky-physical", 6)] // the environment as a resource, lit by the sun of an entity
    [InlineData("volumetric-fog", 10)]
    [InlineData("post-dof", 6)]
    [InlineData("skinned-crowd", 20)] // characters that a skeleton of an entity bends
    [InlineData("spine-shadow", 10, AlphaTestedShadow)]
    [InlineData("spine-shadow-omni", 10, AlphaTestedShadow)]
    [InlineData("spine-billboard", 10)] // one of them mirrored
    [InlineData("label3d-layout", 6)]
    [InlineData("label3d-exposure", 6)]
    [InlineData("multimesh", 3)]
    [InlineData("multimesh-motion", 20)]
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
    [InlineData("outline", 6)]
    [InlineData("csm", 6)]
    [InlineData("lod", 6)]
    [InlineData("visibility-fade", 6)]
    [InlineData("sky-physical", 6)]
    [InlineData("volumetric-fog", 10)]
    [InlineData("post-dof", 6)]
    [InlineData("label3d-exposure", 6)]
    [InlineData("multimesh", 3)]
    [InlineData("spine-shadow-spot", 10, AlphaTestedShadow)]
    [InlineData("ui-markers", 20)]
    public void AConvertedSceneLooksTheSame(string scene, int frame, int allowed = 0)
    {
        var nodes = Render(scene, frame, []);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "scene" });
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels <= allowed, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    /// <summary>The same in 2D, where the textures of the scenes are made in code, so without the file (ADR 0362).</summary>
    [Theory]
    [InlineData("sprite-order", 4, 480)]
    [InlineData("animated-sprite", 15, 480)]
    [InlineData("canvas-parts", 4, 480)] // polygons, labels, lights, tint and post-processing (ADR 0363), groups and Spine (ADR 0398)
    [InlineData("canvas-group", 4, 480)]
    [InlineData("polygon2d-skin", 4, 480)] // bones
    [InlineData("particles-2d", 30, 480)] // GPU emitters, in their own space and on the canvas (ADR 0365)
    [InlineData("tiles", 3, 480)] // tile maps, and sprites that stand on them (ADR 0364)
    [InlineData("sprite-order", 4, 700)] // the stretch, and the camera's view of another size
    public void AConvertedCanvasLooksTheSame(string scene, int frame, int width)
    {
        string[] size = ["--size", $"{width}x270"];
        var nodes = Render(scene, frame, [], size);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "converted" }, size);
        // The camera of the scene is turned, and the rotations of nodes and entities are multiplied in another order.
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 2);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    /// <summary>TAA follows the vertices of a character through its motion vectors, which come from the pose of the frame before.</summary>
    [Fact]
    public void CharactersMoveAsTheNodes()
    {
        string[] taa = ["--prepass", "--aa", "taa"];
        var nodes = Render("skinned-crowd", 24, [], taa);
        var entities = Render("skinned-crowd", 24, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" }, taa);
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels == 0, $"{result.DifferingPixels} pixels differ from the nodes'");
    }

    /// <summary>Copies that a compute pass places and counts, and the motion vectors of moved ones, which TAA follows. TAA grows the rounding of the camera's rotation to 15 pixels of the floor, the same in every scene.</summary>
    [Theory]
    [InlineData("multimesh-motion", 20, "--count", "1", "--prepass", "--aa", "taa")]
    [InlineData("gpu-instances", 20, "--count", "1", "--prepass", "--aa", "taa")]
    public void MultiMeshesMoveAsTheNodes(string scene, int frame, params string[] arguments)
    {
        var nodes = Render(scene, frame, [], arguments);
        var entities = Render(scene, frame, new Dictionary<string, string> { ["RENDER_ENTITIES"] = "1" }, arguments);
        var result = ImageComparison.Compare(nodes, entities, channelTolerance: 1);
        Assert.True(result.SizeMatches && result.DifferingPixels <= 20, $"{scene}: {result.DifferingPixels} pixels differ from the nodes'");
    }

    [Theory]
    [InlineData("lit-shapes", 60)]
    [InlineData("spine-billboard", 90)]
    [InlineData("multimesh", 60)]
    [InlineData("terrain", 240)] // the camera goes round it: levels change
    [InlineData("terrain-foliage", 240)]
    [InlineData("water", 240)]
    [InlineData("tree-forest", 60)]
    [InlineData("ocean-fly", 120)] // the camera moves on, and the grid with it
    [InlineData("skinned-crowd", 90, "--prepass", "--aa", "taa")]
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
