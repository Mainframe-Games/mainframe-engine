namespace MainframeEngine;

/// <summary>What a <see cref="Ecs.UiMarker"/> does when its point is off the screen or behind the camera.</summary>
public enum MarkerOffscreen : byte
{
    /// <summary>Hidden.</summary>
    Hide,

    /// <summary>Kept on the screen's margin along the line from the centre (waypoints); the row's <c>angle</c> points at it.</summary>
    ClampToEdge,
}

/// <summary>How a <see cref="Ecs.UiMarker"/> is hidden by the world.</summary>
public enum MarkerOcclusion : byte
{
    /// <summary>Never hidden by geometry.</summary>
    None,

    /// <summary>Hidden (with a fade) while a physics ray from the camera hits a body before the point.</summary>
    Physics,
}
