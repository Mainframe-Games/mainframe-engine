using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Rendering;

public class ApiVersionTests
{
    [Fact]
    public void AsksForVulkan14WithoutValidation() =>
        Assert.Equal((uint)Vk.MakeVersion(1, 4), VulkanRenderer.ApiVersionToRequest(null));

    [Theory]
    [InlineData(3, 275, 3)] // Ubuntu 24.04: the loader warns when the application asks for more than the layer knows
    [InlineData(4, 341, 4)]
    [InlineData(5, 1, 4)]
    public void NeverAsksForMoreThanTheValidationLayerKnows(uint layerMinor, uint layerPatch, uint expectedMinor) =>
        Assert.Equal((uint)Vk.MakeVersion(1, expectedMinor),
            VulkanRenderer.ApiVersionToRequest(Vk.MakeVersion(1, layerMinor, layerPatch)));
}
