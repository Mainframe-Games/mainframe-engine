using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0170: light probes. The <c>probes</c> scene (a roofed shed open towards the camera, a sunlit red wall, a box probe
/// volume baked at load) checks itself: the shed's floor is darker than open floor by the ratio the bake predicts, alike
/// without the volume, and the floor by the red wall is redder (bounce light); the sunlit frame matches its golden; the
/// occlusion tint colours the shade; the probes, SSAO's bent normals, the contact shadows and the volumetric fog's
/// probe-darkened ambient together allocate nothing per frame. Every run is validation-clean.
/// </summary>
public class LightProbeRenderTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static void AssertSelfChecks(HostResult result) =>
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));

    [Fact]
    public void TheShedIsDarkAndTheRedWallBleeds()
    {
        var result = HostRunner.Run("probes", Output("probes"), "--capture", "10", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void TheShedDarkensByTheBakedVisibility()
    {
        var result = HostRunner.Run("probes", Output("probes-sky"), "--capture", "10", "--count", "1", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void AnOcclusionTintColoursTheShade()
    {
        var result = HostRunner.Run("probes", Output("probes-tint"), "--capture", "10", "--count", "4", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void WithoutAVolumeTheShedShadesLikeOpenFloor()
    {
        var result = HostRunner.Run("probes", Output("probes-none"), "--capture", "10", "--count", "2", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void TheIndirectLightViewDropsTheSunAndKeepsTheBounce()
    {
        // G8e.1 (ADR 0275): the sunlit scene through RenderDebugView.IndirectLight shades like the no-sun run (the shed's
        // ratio matches the bake's prediction) and keeps the red wall's baked bounce.
        var result = HostRunner.Run("probes", Output("probes-indirect"), "--capture", "10", "--count", "5", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
        Gates.AssertMatchesGolden(result, 10, goldenFile: "probes-indirect_frame0010.png");
    }

    [Fact]
    public void ProbesWithSsaoContactShadowsAndFogAllocateNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("probes", Output("probes-alloc"), "--count", "3", "--jitter", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Probes with SSAO, contact shadows and volumetric fog allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void TheRelitBounceFollowsTheSunToFivePm()
    {
        // #261 (ADR 0300): settled at noon, stepped to 17:00, settled; the evening sun on the red wall's face reddens the
        // floor beside it (indirect-light view: the sun itself adds nothing). The relight's region uploads are validation-clean.
        var noon = Host.Scenes.ProbesScene.RelightNoonFrame;
        var evening = Host.Scenes.ProbesScene.RelightEveningFrame;
        var result = HostRunner.Run("probes", Output("probes-relight"), "--capture", $"{noon},{evening}", "--count", "6", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
        Gates.AssertMatchesGolden(result, evening); // probes_frame0120.png
    }

    [Fact]
    public void RelightingWithASteppingSunAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("probes", Output("probes-relight-alloc"), "--count", "7", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"The probe relight with the sun stepping every frame allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
    [Fact]
    public void ATowerPlacedAfterTheBakeDarkensTheFloorBesideIt()
    {
        // #311 (ADR 0310): the tower is invalidated at frame 11; by frame 200 its probes are re-baked, the floor beside it
        // darker than before and matching the re-baked probes. The re-bake's visibility uploads are validation-clean.
        var before = Host.Scenes.ProbesScene.RebakeBeforeFrame;
        var after = Host.Scenes.ProbesScene.RebakeAfterFrame;
        var result = HostRunner.Run("probes", Output("probes-rebake"), "--capture", $"{before},{after}", "--count", "8", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void ReBakingAfterATowerAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("probes", Output("probes-rebake-alloc"), "--count", "9", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"The probe re-bake allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result); // the re-bake ran through the window
    }

    // ADR 0448: the same shed lit by a VoxelGi, whose probes are worked out on the GPU.
    [Fact]
    public void VoxelGiLightsTheRedWallsFloorAndShadesTheShed()
    {
        var result = HostRunner.Run("probes", Output("probes-voxels"), "--capture", $"{Host.Scenes.ProbesScene.VoxelFrame}", "--count", "10", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
        Gates.AssertMatchesGolden(result, Host.Scenes.ProbesScene.VoxelFrame, goldenFile: "probes-voxels_frame0120.png");
    }

    [Fact]
    public void VoxelGiDarkensTheShedAsTheBakeDoes()
    {
        var result = HostRunner.Run("probes", Output("probes-voxels-sky"), "--capture", $"{Host.Scenes.ProbesScene.VoxelFrame}", "--count", "11", "--hidden");
        Gates.AssertValidationClean(result);
        AssertSelfChecks(result);
    }

    [Fact]
    public void VoxelGiAllocatesNothingPerFrame()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("probes", Output("probes-voxels-alloc"), "--count", "12", "--jitter", "--alloc", $"{warmup}:{measured}", "--hidden");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Voxel GI allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
