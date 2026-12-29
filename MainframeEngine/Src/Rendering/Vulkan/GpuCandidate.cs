using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>A GPU of the machine, as far as choosing one goes.</summary>
/// <param name="Name">What the driver calls it.</param>
/// <param name="Type">Discrete, integrated, …</param>
/// <param name="IsSuitable">Whether it can draw to the window and has what the renderer needs.</param>
internal readonly record struct GpuCandidate(string Name, PhysicalDeviceType Type, bool IsSuitable)
{
    /// <summary>
    /// The index of the one to use, -1 when none is suitable: one whose name contains <paramref name="wanted"/>, else a discrete GPU before an integrated,
    /// a virtual and a software one. Among equals the driver's order decides.
    /// </summary>
    public static int Choose(ReadOnlySpan<GpuCandidate> candidates, string? wanted)
    {
        var (best, bestRank) = (-1, -1);
        for (var i = 0; i < candidates.Length; i++)
        {
            ref readonly var it = ref candidates[i];
            if (!it.IsSuitable)
                continue;
            var rank = it.Type switch
            {
                PhysicalDeviceType.DiscreteGpu => 4,
                PhysicalDeviceType.IntegratedGpu => 3,
                PhysicalDeviceType.VirtualGpu => 2,
                PhysicalDeviceType.Cpu => 1,
                _ => 0,
            };
            if (!string.IsNullOrWhiteSpace(wanted) && it.Name.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase))
                rank += 10;
            if (rank > bestRank)
                (best, bestRank) = (i, rank);
        }

        return best;
    }
}
