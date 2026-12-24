using System.Numerics;

#pragma warning disable CS1591 // The properties are described where they went: at the components.

namespace MainframeEngine.Upgrade;

/// <summary>A <c>Node</c> of a 1.x scene.</summary>
public partial class Node
{
    [Export] public bool UniqueNameInOwner { get; set; }
    [Export] public AutoTranslateMode AutoTranslateMode { get; set; }
    [Export] public ProcessMode ProcessMode { get; set; }
    [Export] public int ProcessPriority { get; set; }
}

/// <summary>Whether the text of a node goes through the translations.</summary>
public enum AutoTranslateMode
{
    Inherit,
    Always,
    Disabled,
}

/// <summary>When a node runs relative to a pause.</summary>
public enum ProcessMode
{
    Inherit,
    Pausable,
    WhenPaused,
    Always,
    Disabled,
}

/// <summary>An <c>AdaptiveMusicPlayer</c> of a 1.x scene.</summary>
public sealed partial class AdaptiveMusicPlayer : Node
{
    [Export] public AdaptiveMusic? Music { get; set; }
    [Export] public string Bus { get; set; } = "Music";
    [Export] public float VolumeDb { get; set; }
    [Export] public bool Autoplay { get; set; }
    [Export] public string StartSection { get; set; } = "";
    [Export] public float ScheduleAhead { get; set; } = 0.1f;
}

/// <summary>When an <see cref="AnimationPlayer"/> advances (Godot's <c>callback_mode_process</c>).</summary>
public enum AnimationCallbackMode : byte
{
    /// <summary>In <c>OnPhysicsProcess</c>, on the fixed step (animated physics bodies).</summary>
    Physics,

    /// <summary>In <c>OnProcess</c>, every frame.</summary>
    Idle,

    /// <summary>Only through <c>Advance</c>.</summary>
    Manual,
}

/// <summary>When an <see cref="AnimationPlayer"/> calls <see cref="MethodTrack"/> keys (Godot's <c>callback_mode_method</c>).</summary>
public enum AnimationMethodCallMode : byte
{
    /// <summary>After all of the player's tracks are applied this update (in key order).</summary>
    Deferred,

    /// <summary>As playback passes the key, before this update's values are applied.</summary>
    Immediate,
}

/// <summary>A crossfade time for one pair of animations (<see cref="AnimationPlayer.BlendTimes"/>).</summary>
public sealed partial class AnimationBlendTime : Resource
{
    [Export]
    public string From { get; set; } = "";

    [Export]
    public string To { get; set; } = "";

    /// <summary>Seconds.</summary>
    [Export(Range = "0,10,0.01")]
    public float Seconds { get; set; }
}

/// <summary>An <c>AnimationPlayer</c> of a 1.x scene.</summary>
public sealed partial class AnimationPlayer : Node
{
    [Export] public List<AnimationLibrary> Libraries { get; set; } = [];
    [Export] public NodePath RootNode { get; set; } = "..";
    [Export] public string Autoplay { get; set; } = "";
    [Export] public AnimationCallbackMode CallbackModeProcess { get; set; } = AnimationCallbackMode.Idle;
    [Export] public float PlaybackDefaultBlendTime { get; set; }
    [Export] public List<AnimationBlendTime> BlendTimes { get; set; } = [];
    [Export] public AnimationMethodCallMode CallbackModeMethod { get; set; }
    [Export] public float SpeedScale { get; set; } = 1f;
    [Export] public NodePath RootMotionTrack { get; set; }
    [Export] public string RootMotionBone { get; set; } = "";
    [Export] public bool RootMotionVertical { get; set; }
    [Export] public bool Active { get; set; } = true;
}

/// <summary>An <c>AudioPlayer</c> of a 1.x scene.</summary>
public sealed partial class AudioPlayer : Node
{
    [Export] public AudioStream? Stream { get; set; }
    [Export] public string Bus { get; set; } = "Master";
    [Export] public float VolumeDb { get; set; }
    [Export] public float PitchScale { get; set; } = 1f;
    [Export] public bool Autoplay { get; set; }
    [Export] public bool Loop { get; set; }
    [Export] public int MaxPolyphony { get; set; } = 1;
    [Export] public int Priority { get; set; }
}

/// <summary>A <c>CanvasEnvironment</c> of a 1.x scene.</summary>
public sealed partial class CanvasEnvironment : Node
{
    [Export] public bool Enabled { get; set; } = true;
    [Export] public int MaxLayer { get; set; }
    [Export] public float GlowIntensity { get; set; }
    [Export] public float GlowThreshold { get; set; } = 0.8f;
    [Export] public float GlowSoftKnee { get; set; } = 0.5f;
    [Export] public float GlowSpread { get; set; } = 0.7f;
    [Export] public float Brightness { get; set; } = 1f;
    [Export] public float Contrast { get; set; } = 1f;
    [Export] public float Saturation { get; set; } = 1f;
    [Export] public Vector3 Lift { get; set; }
    [Export] public Vector3 Gamma { get; set; } = new Vector3(1f, 1f, 1f);
    [Export] public Vector3 Gain { get; set; } = new Vector3(1f, 1f, 1f);
    [Export] public Vector4 Tint { get; set; } = new Vector4(1f, 1f, 1f, 0f);
    [Export] public float VignetteStrength { get; set; }
    [Export] public float VignetteRadius { get; set; } = 0.45f;
    [Export] public float VignetteSoftness { get; set; } = 0.45f;
    [Export] public Vector3 VignetteColor { get; set; }
    [Export] public float GrainAmount { get; set; }
    [Export] public float GrainSize { get; set; } = 1.5f;
    [Export] public float ChromaticAberration { get; set; }
}

/// <summary>A <c>CanvasLayer</c> of a 1.x scene.</summary>
public sealed partial class CanvasLayer : Node
{
    [Export] public int Layer { get; set; } = 1;
    [Export] public bool Visible { get; set; } = true;
    [Export] public Vector2 Offset { get; set; }
    [Export] public float RotationDegrees { get; set; }
    [Export] public Vector2 Scale { get; set; } = new Vector2(1f, 1f);
    [Export] public bool FollowViewportEnabled { get; set; }
}

/// <summary>A <c>DayNightCycle</c> of a 1.x scene.</summary>
public sealed partial class DayNightCycle : Node
{
    [Export] public float TimeOfDay { get; set; } = 12f;
    [Export] public float DayLengthSeconds { get; set; }
    [Export] public float Latitude { get; set; } = 40f;
    [Export] public int DayOfYear { get; set; } = 172;
    [Export] public float NorthDegrees { get; set; }
    [Export] public float SunStepDegrees { get; set; } = 0.25f;
    [Export] public float SunIlluminance { get; set; } = 1.2f;
    [Export] public float MoonEnergy { get; set; } = 0.25f;
    [Export] public Vector3 MoonColor { get; set; } = new Vector3(0.55f, 0.65f, 1f);
    [Export] public float NightAmbientFloor { get; set; } = 0.6f;
}

/// <summary>An <c>InputRebinder</c> of a 1.x scene.</summary>
public sealed partial class InputRebinder : Node
{
    [Export] public float TimeoutSeconds { get; set; } = 5f;
}

/// <summary>A <c>MissingNode</c> of a 1.x scene.</summary>
public sealed partial class MissingNode : Node
{
}

/// <summary>A <c>MultiplayerSpawner</c> of a 1.x scene.</summary>
public sealed partial class MultiplayerSpawner : Node
{
    [Export] public NodePath SpawnPath { get; set; }
}

/// <summary>A <c>MultiplayerSynchronizer</c> of a 1.x scene.</summary>
public sealed partial class MultiplayerSynchronizer : Node
{
    [Export] public NodePath RootPath { get; set; } = "..";
    [Export] public float ReplicationInterval { get; set; }
}

/// <summary>The <c>NavigationPathMode</c> of 1.x: whether an agent waited for its path.</summary>
public enum NavigationPathMode : byte
{
    ProjectDefault,
    Immediate,
    Async,
}

/// <summary>A <c>NavigationAgent2D</c> of a 1.x scene.</summary>
public sealed partial class NavigationAgent2D : Node
{
    [Export] public Vector2 TargetPosition { get; set; }
    [Export] public float PathDesiredDistance { get; set; } = 20f;
    [Export] public float TargetDesiredDistance { get; set; } = 10f;
    [Export] public float PathMaxDistance { get; set; } = 100f;
    [Export] public float TargetRepathDistance { get; set; }
    [Export] public uint NavigationLayers { get; set; } = 1u;
    [Export] public NavigationPathPostprocessing PathPostprocessing { get; set; }
    [Export] public NavigationPathMode PathMode { get; set; }
    [Export] public bool DebugEnabled { get; set; }
    [Export] public bool AvoidanceEnabled { get; set; }
    [Export] public float Radius { get; set; } = 10f;
    [Export] public float NeighborDistance { get; set; } = 500f;
    [Export] public int MaxNeighbors { get; set; } = 10;
    [Export] public float TimeHorizonAgents { get; set; } = 1f;
    [Export] public float TimeHorizonObstacles { get; set; } = 0.5f;
    [Export] public float MaxSpeed { get; set; } = 100f;
    [Export] public uint AvoidanceLayers { get; set; } = 1u;
    [Export] public uint AvoidanceMask { get; set; } = 1u;
    [Export] public float AvoidancePriority { get; set; } = 1f;
}

/// <summary>A <c>NavigationAgent3D</c> of a 1.x scene.</summary>
public sealed partial class NavigationAgent3D : Node
{
    [Export] public Vector3 TargetPosition { get; set; }
    [Export] public float PathDesiredDistance { get; set; } = 1f;
    [Export] public float TargetDesiredDistance { get; set; } = 1f;
    [Export] public float PathMaxDistance { get; set; } = 5f;
    [Export] public float TargetRepathDistance { get; set; }
    [Export] public float PathHeightOffset { get; set; }
    [Export] public uint NavigationLayers { get; set; } = 1u;
    [Export] public NavigationPathPostprocessing PathPostprocessing { get; set; }
    [Export] public bool DebugEnabled { get; set; }
}

/// <summary>A <c>NetworkNode</c> of a 1.x scene.</summary>
public sealed partial class NetworkNode : Node
{
}

/// <summary>When a <c>Timer</c> of a 1.x scene counted down.</summary>
public enum TimerProcessCallback
{
    /// <summary>Every frame.</summary>
    Idle,

    /// <summary>Every fixed physics step.</summary>
    Physics,
}

/// <summary>A <c>Timer</c> of a 1.x scene.</summary>
public sealed partial class Timer : Node
{
    [Export] public float WaitTime { get; set; } = 1f;
    [Export] public bool OneShot { get; set; }
    [Export] public bool Autostart { get; set; }
    [Export] public TimerProcessCallback ProcessCallback { get; set; }
}

/// <summary>A <c>UiDocument</c> of a 1.x scene.</summary>
public partial class UiDocument : Node
{
    [Export] public string Source { get; set; } = "";
    [Export] public bool Visible { get; set; } = true;
    [Export] public bool Modal { get; set; }
    [Export] public bool AutoFocus { get; set; } = true;
}

/// <summary>A <c>UiLayer</c> of a 1.x scene.</summary>
public sealed partial class UiLayer : Node
{
    [Export] public int Layer { get; set; }
    [Export] public bool Visible { get; set; } = true;
    [Export] public UiScaleMode ScaleMode { get; set; }
    [Export] public Vector2 ReferenceResolution { get; set; } = new Vector2(1920f, 1080f);
}

/// <summary>A <c>WorldEnvironment</c> of a 1.x scene.</summary>
public sealed partial class WorldEnvironment : Node
{
    [Export] public Sky? Sky { get; set; }
    [Export] public Vector3 AmbientColor { get; set; } = new Vector3(0.22f, 0.22f, 0.25f);
    [Export] public AmbientSource AmbientSource { get; set; }
    [Export] public float AmbientEnergy { get; set; } = 1f;
    [Export] public ReflectedLightSource ReflectedLightSource { get; set; }
    [Export] public PostProcessProfile? PostProcess { get; set; }
    [Export] public CameraAttributesPractical? CameraAttributes { get; set; }
    [Export] public Vector3 WindDirection { get; set; } = new Vector3(1f, 0f, 0.3f);
    [Export] public float WindStrength { get; set; }
    [Export] public float WindFrequency { get; set; } = 0.5f;
    [Export] public float WindTurbulence { get; set; } = 0.4f;
    [Export] public float WindGusts { get; set; }
    [Export] public bool FogEnabled { get; set; }
    [Export] public Vector3 FogLightColor { get; set; } = new Vector3(0.52f, 0.6f, 0.68f);
    [Export] public float FogDensity { get; set; } = 0.01f;
    [Export] public float FogHeight { get; set; }
    [Export] public float FogHeightDensity { get; set; }
    [Export] public float FogSunScatter { get; set; }
    [Export] public float FogAerialPerspective { get; set; }
    [Export] public bool VolumetricFogEnabled { get; set; }
    [Export] public float VolumetricFogDensity { get; set; } = 0.05f;
    [Export] public Vector3 VolumetricFogAlbedo { get; set; } = new Vector3(1f, 1f, 1f);
    [Export] public Vector3 VolumetricFogEmission { get; set; }
    [Export] public float VolumetricFogEmissionEnergy { get; set; } = 1f;
    [Export] public float VolumetricFogAnisotropy { get; set; } = 0.2f;
    [Export] public float VolumetricFogLength { get; set; } = 64f;
    [Export] public bool VolumetricFogStartHeightEnabled { get; set; }
    [Export] public float VolumetricFogStartHeight { get; set; } = 100f;
    [Export] public float VolumetricFogDetailSpread { get; set; } = 2f;
    [Export] public float VolumetricFogAmbientInject { get; set; }
    [Export] public float VolumetricFogAnalyticLight { get; set; }
    [Export] public float VolumetricFogSkyAffect { get; set; } = 1f;
    [Export] public bool VolumetricFogTemporalReprojectionEnabled { get; set; } = true;
    [Export] public float VolumetricFogTemporalReprojectionAmount { get; set; } = 0.9f;
    [Export] public float VolumetricFogNoiseScale { get; set; } = 8f;
    [Export] public float VolumetricFogNoiseStrength { get; set; }
}

/// <summary>A <c>SubViewport</c> of a 1.x scene.</summary>
public sealed partial class SubViewport : Node
{
    [Export] public int Width { get; set; } = 512;
    [Export] public int Height { get; set; } = 512;
    [Export] public System.Drawing.Color ClearColor { get; set; } = System.Drawing.Color.FromArgb(255, 46, 46, 51);
    [Export] public SubViewportUpdateMode UpdateMode { get; set; }
    [Export] public bool Disable3D { get; set; }
    [Export] public bool TransparentBg { get; set; }
    [Export] public bool Shadows { get; set; }
    [Export] public bool ObjectIds { get; set; }
    [Export] public bool PostProcessing { get; set; }
    [Export] public AntiAliasing AntiAliasing { get; set; }
    [Export] public float TaaSharpness { get; set; } = 0.25f;
}

/// <summary>A <c>UiMarkerHost</c> of a 1.x scene.</summary>
public sealed partial class UiMarkerHost : UiDocument
{
    [Export] public NodePath Camera { get; set; }
    [Export] public bool SortByDistance { get; set; } = true;
    [Export] public int OcclusionRaysPerFrame { get; set; } = 16;
    [Export] public float OcclusionFadeSeconds { get; set; } = 0.15f;
    [Export] public float ContentRefreshSeconds { get; set; } = 0.1f;
}
