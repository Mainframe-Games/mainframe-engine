using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// One sampler for each way to sample, shared by all textures and alive as long as the device. A device has room for about 4,000 samplers
/// (<c>maxSamplerAllocationCount</c>), which one for each texture of a large game goes past; there are a few dozen ways to sample.
/// </summary>
internal sealed unsafe class SamplerCache(IVulkanContext ctx) : IDisposable
{
    private readonly Dictionary<(TextureSampling Sampling, uint MipLevels), Sampler> _samplers = [];
    private readonly Lock _lock = new();

    public int Count => _samplers.Count;

    /// <summary>The sampler for textures of <paramref name="mipLevels"/> levels. Nobody but the cache destroys it.</summary>
    public Sampler Get(TextureSampling sampling, uint mipLevels)
    {
        lock (_lock)
        {
            if (!_samplers.TryGetValue((sampling, mipLevels), out var sampler))
            {
                sampler = GpuTexture.CreateSampler(ctx, sampling, mipLevels);
                _samplers.Add((sampling, mipLevels), sampler);
            }

            return sampler;
        }
    }

    public void Dispose()
    {
        foreach (var sampler in _samplers.Values)
            ctx.Vk.DestroySampler(ctx.Device, sampler, null);
        _samplers.Clear();
    }
}
