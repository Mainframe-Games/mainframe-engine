namespace MainframeEngine;

/// <summary>How a <see cref="Ecs.PathFollower3D"/> turns with its path (Godot's <c>RotationMode</c>).</summary>
public enum PathRotationMode : byte
{
    /// <summary>Position only; the rotation is left alone.</summary>
    None,

    /// <summary>Yaw only: <c>-Z</c> along the tangent projected on the XZ plane.</summary>
    Y,

    /// <summary>Yaw and pitch: <c>-Z</c> along the tangent, <c>+Y</c> toward world up, no roll.</summary>
    XY,

    /// <summary><see cref="XY"/> plus the curve's tilt as roll (when <see cref="Ecs.PathFollower3D.Tilt"/>).</summary>
    XYZ,

    /// <summary>
    /// The curve's baked rotation-minimising frame plus tilt: smooth through loops and vertical climbs. Needs
    /// <see cref="Curve3D.UpVectorEnabled"/>, else behaves as <see cref="XYZ"/>.
    /// </summary>
    Oriented,
}

/// <summary>Which callback advances a <see cref="PathFollow2D"/> with a <see cref="PathFollow2D.Speed"/>.</summary>
public enum PathProcessCallback : byte
{
    /// <summary><see cref="Node.OnProcess"/>, once per frame (visuals).</summary>
    Idle,

    /// <summary><see cref="Node.OnPhysicsProcess"/>, on the fixed tick (bodies under the follower).</summary>
    Physics,
}
