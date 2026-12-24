using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>What the <see cref="Walker"/>s of a kind share (docs/animation/entities.md#walking). A change counts from the next step on.</summary>
[EditorIcon("walk", Family = EditorIconFamily.Resource)]
public sealed class WalkerSettings : Resource
{
    /// <summary>Styles to walk in besides the built-in four; one with the name of a built-in one replaces it.</summary>
    [Export]
    public GaitStyle[] Styles { get; set; } = [];

    /// <summary>Outside the speeds of its style, a walker takes a faster or slower one.</summary>
    [Export]
    public bool AutoGait { get; set; } = true;

    /// <summary>Seconds a start, a stop, another style or parts taken over take to blend.</summary>
    [Export(Range = "0.05,1,0.01")]
    public float BlendTime { get; set; } = 0.25f;

    /// <summary>Within this many metres of the camera, a walker has <see cref="LocomotionDetail.Full"/> detail.</summary>
    [ExportGroup("Crowds")]
    [Export(Range = "0,1000,0.5")]
    public float FullDetailDistance { get; set; } = 25f;

    /// <summary>Within this many, at least <see cref="LocomotionDetail.Reduced"/>.</summary>
    [Export(Range = "0,1000,0.5")]
    public float ReducedDetailDistance { get; set; } = 60f;

    /// <summary>Within this many, at least <see cref="LocomotionDetail.Far"/>; beyond, <see cref="LocomotionDetail.Off"/>.</summary>
    [Export(Range = "0,10000,1")]
    public float FarDetailDistance { get; set; } = 150f;

    /// <summary>
    /// Recorded motion to play while they walk (<c>mfe anim motiondb build</c>): in a style that it has clips for, those of its frames that fit the way and the feet best
    /// give the pelvis and the upper body, and the feet step in their time. Standing, staggering, falling and limping stay the gait's. Null has the gait alone.
    /// </summary>
    [ExportGroup("Motion matching")]
    [Export]
    public MotionDatabase? Database { get; set; }

    /// <summary>The tag of the clips to play; empty for the style's name.</summary>
    [Export]
    public string MatchingStyle { get; set; } = string.Empty;

    /// <summary>Seconds between searches.</summary>
    [Export(Range = "0.03,1,0.01")]
    public float SearchInterval { get; set; } = 0.1f;

    /// <summary>How much better a frame has to be than going on, to change to it.</summary>
    [Export(Range = "0,5,0.01")]
    public float SwitchMargin { get; set; } = 0.1f;

    /// <summary>
    /// The motion moves the legs too: steps as uneven as those of the clip, feet that swing as its ankles do, a pelvis as low. Planted feet still hold, land on the real ground,
    /// and stride as the body goes. Use a database that was built on the character's own model.
    /// </summary>
    [Export]
    public bool MatchLegs { get; set; }

    /// <summary>
    /// How much of the way the motion's legs move <see cref="MatchLegs"/> takes over, from 0 to 3: 1 as in the clip, more exaggerates it. A strike moves at most a quarter of a
    /// cycle, a landing at most 18 % of the leg, and the pelvis drops at most 4 % of it.
    /// </summary>
    [Export(Range = "0,3,0.05")]
    public float MatchLegsStrength { get; set; } = 1f;

    /// <summary>Where a leg of <see cref="WalkerJoint"/>s without a foot ends, in its lower leg; zero is as far below the knee as that is below the hip. Read when a walker starts.</summary>
    [ExportGroup("Joints")]
    [Export]
    public Vector3 LegEnd { get; set; }

    /// <summary>Which bone is which, when their names and places do not tell. Read when a walker starts.</summary>
    public HumanoidMap? Map { get; set; }
}
