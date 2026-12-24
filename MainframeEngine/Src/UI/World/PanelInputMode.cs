namespace MainframeEngine;

/// <summary>Where a <see cref="Ecs.UiPanel"/>'s pointer comes from.</summary>
public enum PanelInputMode
{
    /// <summary>No pointer input (a display).</summary>
    None,

    /// <summary>The mouse cursor's ray from the viewport's camera (not while the mouse is raw or captured).</summary>
    Mouse,

    /// <summary>
    /// The screen-centre ray, also while the mouse is raw (first-person games): <see cref="Ecs.UiPanel.ClickAction"/>
    /// presses and releases the left button.
    /// </summary>
    Crosshair,
}
