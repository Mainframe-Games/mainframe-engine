namespace MainframeEngine;

/// <summary>The order particles are drawn in (Godot's <c>DrawOrder</c>).</summary>
public enum ParticleDrawOrder
{
    /// <summary>By slot.</summary>
    Index,

    /// <summary>The oldest first, the youngest on top.</summary>
    Lifetime,

    /// <summary>The youngest first, the oldest on top.</summary>
    ReverseLifetime,

    /// <summary>Back to front from the camera (blended passes; opaque and additive ones need no order).</summary>
    ViewDepth,
}

/// <summary>Which parts of <see cref="SceneTree.EmitParticle"/>'s arguments replace the process material's (Godot's <c>EmitFlags</c>).</summary>
[Flags]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "They are flags.")]
public enum ParticleEmitFlags
{
    None = 0,
    Position = 1,
    RotationScale = 2,
    Velocity = 4,
    Color = 8,
}
