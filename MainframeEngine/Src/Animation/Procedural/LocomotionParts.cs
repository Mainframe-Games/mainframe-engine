namespace MainframeEngine;

/// <summary>The parts of a humanoid <see cref="ProceduralLocomotion3D"/> writes (<see cref="ProceduralLocomotion3D.WriteMask"/>).</summary>
[Flags]
public enum LocomotionParts : byte
{
    None = 0,

    /// <summary>Upper and lower legs, feet, toes.</summary>
    Legs = 1,

    /// <summary>The hips (rotation and position).</summary>
    Pelvis = 2,

    /// <summary>Spine, chest, upper chest.</summary>
    Spine = 4,

    /// <summary>Neck and head.</summary>
    Head = 8,

    /// <summary>Shoulders, arms, hands.</summary>
    Arms = 16,

    All = Legs | Pelvis | Spine | Head | Arms,
}

/// <summary>How much work a <see cref="ProceduralLocomotion3D"/> does a frame, by its distance to the camera (<see cref="ProceduralLocomotion3D.Detail"/>).</summary>
public enum LocomotionDetail : byte
{
    /// <summary>Every frame: ground probes while a foot flies, the planted feet's roll, the head held level.</summary>
    Full,

    /// <summary>Every frame; a landing is probed once, at lift-off, and the head is not held level.</summary>
    Reduced,

    /// <summary>Every second frame; the feet on flat ground at the body's floor (no probes), no foot roll.</summary>
    Far,

    /// <summary>The gait's clock and feet go on (flat ground); nothing is written. Resumes through the inertializer.</summary>
    Off,
}
