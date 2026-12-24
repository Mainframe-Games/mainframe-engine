namespace MainframeEngine;

/// <summary>How a <see cref="Ecs.ReferenceGrid"/> draws.</summary>
public enum GridStyle
{
    /// <summary>A fixed line list (<see cref="SceneGrid3d"/>): 1-pixel lines, <see cref="Ecs.ReferenceGrid.Size"/> each way.</summary>
    Lines,

    /// <summary>
    /// The editor grid: drawn per pixel on an endless plane at the entity's height, anti-aliased lines
    /// <see cref="Ecs.ReferenceGrid.LineScale"/> × 1–2.5 pixels wide, minor and major levels that follow the zoom.
    /// </summary>
    Analytic,
}
