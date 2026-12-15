namespace MainframeEngine;

/// <summary>
/// Screen-space reflections of refracting water (ADR 0173, ADR 0299; <c>rendering.waterSsr</c>,
/// <see cref="RenderServer.WaterSsr"/>): <see cref="Off"/> reflects only the sky; <see cref="Low"/> traces the scene copy's
/// depth chain hierarchically within 32 iterations, <see cref="High"/> within 64, to the screen edge or
/// <see cref="RenderServer.WaterSsrMaxDistance"/>. (Before ADR 0299 they marched 16 + 4 steps up to 40 m and 28 + 6 up to 60 m.)
/// </summary>
public enum WaterSsrQuality
{
    Off,
    Low,
    High,
}
