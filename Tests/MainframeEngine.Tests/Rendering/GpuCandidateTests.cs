using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Rendering;

public sealed class GpuCandidateTests
{
    private static readonly GpuCandidate s_software = new("llvmpipe (LLVM 20)", PhysicalDeviceType.Cpu, true);
    private static readonly GpuCandidate s_integrated = new("Intel(R) UHD Graphics 770", PhysicalDeviceType.IntegratedGpu, true);
    private static readonly GpuCandidate s_discrete = new("NVIDIA GeForce RTX 3070 Ti", PhysicalDeviceType.DiscreteGpu, true);

    [Fact]
    public void TheDiscreteOneIsUsedWhateverTheOrder()
    {
        Assert.Equal(2, GpuCandidate.Choose([s_software, s_integrated, s_discrete], null));
        Assert.Equal(0, GpuCandidate.Choose([s_discrete, s_integrated, s_software], null));
        Assert.Equal(1, GpuCandidate.Choose([s_software, s_integrated], ""));
        Assert.Equal(0, GpuCandidate.Choose([s_discrete, s_discrete], null));
    }

    [Fact]
    public void OneThatCannotRunTheEngineIsNeverUsed()
    {
        Assert.Equal(1, GpuCandidate.Choose([s_discrete with { IsSuitable = false }, s_integrated], "nvidia"));
        Assert.Equal(-1, GpuCandidate.Choose([s_discrete with { IsSuitable = false }], null));
        Assert.Equal(-1, GpuCandidate.Choose([], null));
    }

    [Fact]
    public void TheNamedOneComesFirst()
    {
        Assert.Equal(0, GpuCandidate.Choose([s_integrated, s_discrete], "intel"));
        Assert.Equal(1, GpuCandidate.Choose([s_integrated, s_discrete], "radeon"));
    }
}
