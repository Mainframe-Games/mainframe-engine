namespace MainframeEngine;

/// <summary>
/// How a physical sky's clouds (<see cref="Sky.CloudsEnabled"/>, ADR 0297) are drawn: <c>rendering.cloudQuality</c>,
/// <see cref="RenderServer.CloudQuality"/>. Both tiers share one cloud field, so coverage and shadows match; the lighting
/// capture always draws the Layer tier. Volumetric is 0, so a default value is Volumetric.
/// </summary>
public enum CloudQuality
{
    /// <summary>A quarter-resolution ray march through the layer with temporal reprojection, from the ground, inside it or above it.</summary>
    Volumetric,

    /// <summary>A 2D layer drawn by the sky shader: the cheap tier, drawn only from below the layer's middle.</summary>
    Layer,
}
