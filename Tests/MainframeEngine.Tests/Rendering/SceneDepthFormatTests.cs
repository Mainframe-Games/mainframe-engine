using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Rendering;

/// <summary>ADR 0285: the scene depth falls back to what the Android baseline (ABP 2022) guarantees.</summary>
public sealed class SceneDepthFormatTests
{
    private const FormatFeatureFlags Depth = FormatFeatureFlags.DepthStencilAttachmentBit | FormatFeatureFlags.SampledImageBit;

    private static Func<Format, FormatFeatureFlags> Device(params Format[] depthFormats) =>
        format => depthFormats.Contains(format) ? Depth : FormatFeatureFlags.SampledImageBit;

    [Fact]
    public void PrefersD32() =>
        Assert.Equal(Format.D32Sfloat, VulkanRenderer.ChooseSceneDepthFormat(Device(Format.D16Unorm, Format.D32Sfloat)));

    [Fact]
    public void TheAndroidBaselineGetsD16() =>
        Assert.Equal(Format.D16Unorm, VulkanRenderer.ChooseSceneDepthFormat(Device(Format.D16Unorm)));

    [Fact]
    public void CoreVulkansX8D24BeatsD16() =>
        Assert.Equal(Format.X8D24UnormPack32, VulkanRenderer.ChooseSceneDepthFormat(Device(Format.X8D24UnormPack32, Format.D16Unorm)));

    [Fact]
    public void AnAttachmentThatCannotBeSampledIsSkipped()
    {
        var device = (Format f) => f == Format.D32Sfloat ? FormatFeatureFlags.DepthStencilAttachmentBit : f == Format.D16Unorm ? Depth : 0;
        Assert.Equal(Format.D16Unorm, VulkanRenderer.ChooseSceneDepthFormat(device));
    }

    [Fact]
    public void NoDepthFormatThrows() =>
        Assert.Throws<VulkanException>(() => VulkanRenderer.ChooseSceneDepthFormat(Device()));
}
