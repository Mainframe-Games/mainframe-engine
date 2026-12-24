using System.Numerics;
using MainframeEngine.Trees;

#pragma warning disable CS1591 // The properties are described where they went: at the components.

namespace MainframeEngine.Upgrade;

/// <summary>An <c>AudioListener3D</c> of a 1.x scene.</summary>
public sealed partial class AudioListener3D : Node3D
{
    [Export] public bool Current { get; set; }
}

/// <summary>The <c>AttenuationModel</c> of 1.x, which had a curve of the game's own.</summary>
public enum AttenuationKind
{
    Disabled,
    Inverse,
    InverseSquare,
    Logarithmic,
    Linear,
    Exponential,
    Custom,
}

/// <summary>An <c>AudioPlayer3D</c> of a 1.x scene.</summary>
public sealed partial class AudioPlayer3D : Node3D
{
    [Export] public AudioStream? Stream { get; set; }
    [Export] public string Bus { get; set; } = "Master";
    [Export] public float VolumeDb { get; set; }
    [Export] public float PitchScale { get; set; } = 1f;
    [Export] public bool Autoplay { get; set; }
    [Export] public bool Loop { get; set; }
    [Export] public int MaxPolyphony { get; set; } = 1;
    [Export] public int Priority { get; set; }
    [Export] public AttenuationKind AttenuationModel { get; set; } = AttenuationKind.Inverse;
    [Export] public float UnitSize { get; set; } = 10f;
    [Export] public float MaxDistance { get; set; }
    [Export] public float RolloffFactor { get; set; } = 1f;
    [Export] public float[]? CustomAttenuationCurve { get; set; }
    [Export] public float LowPassAtMaxDistance { get; set; }
    [Export] public float PanningStrength { get; set; } = 1f;
    [Export] public bool DopplerTracking { get; set; }
}

/// <summary>A <c>BoneAttachment3D</c> of a 1.x scene.</summary>
public sealed partial class BoneAttachment3D : Node3D
{
    [Export] public string BoneName { get; set; } = "";
}

/// <summary>A <c>Camera3D</c> of a 1.x scene.</summary>
public sealed partial class Camera3D : Node3D
{
    [Export] public bool Current { get; set; }
    [Export] public float Fov { get; set; } = 45f;
    [Export] public float Near { get; set; } = 0.1f;
    [Export] public float Far { get; set; } = 1000f;
    [Export] public CameraAttributesPractical? Attributes { get; set; }
    [Export] public ShadowQuality ShadowQualityLimit { get; set; } = ShadowQuality.High;
}

/// <summary>A <c>CollisionObject3D</c> of a 1.x scene.</summary>
public abstract partial class CollisionObject3D : Node3D
{
    [Export] public uint CollisionLayer { get; set; } = 1u;
    [Export] public uint CollisionMask { get; set; } = 1u;
    [Export] public bool PhysicsInterpolation { get; set; } = true;
}

/// <summary>A <c>CollisionShape3D</c> of a 1.x scene.</summary>
public sealed partial class CollisionShape3D : Node3D
{
    [Export] public Shape3D? Shape { get; set; }
    [Export] public bool Disabled { get; set; }
}

/// <summary>A <c>Decal</c> of a 1.x scene.</summary>
public sealed partial class Decal : Node3D
{
    [Export] public Vector3 Size { get; set; } = new Vector3(2f, 2f, 2f);
    [Export] public Texture2D? TextureAlbedo { get; set; }
    [Export] public Texture2D? TextureNormal { get; set; }
    [Export] public Texture2D? TextureOrm { get; set; }
    [Export] public Texture2D? TextureEmission { get; set; }
    [Export] public float EmissionEnergy { get; set; } = 1f;
    [Export] public System.Drawing.Color Modulate { get; set; } = System.Drawing.Color.FromArgb(255, 255, 255, 255);
    [Export] public float AlbedoMix { get; set; } = 1f;
    [Export] public float NormalFade { get; set; }
    [Export] public float UpperFade { get; set; } = 0.3f;
    [Export] public float LowerFade { get; set; } = 0.3f;
    [Export] public bool DistanceFadeEnabled { get; set; }
    [Export] public float DistanceFadeBegin { get; set; } = 40f;
    [Export] public float DistanceFadeLength { get; set; } = 10f;
}

/// <summary>A <c>Joint3D</c> of a 1.x scene.</summary>
public abstract partial class Joint3D : Node3D
{
    [Export] public NodePath NodeA { get; set; }
    [Export] public NodePath NodeB { get; set; }
    [Export] public bool ExcludeNodesFromCollision { get; set; } = true;
    [Export] public bool Enabled { get; set; } = true;
    [Export] public float BreakForce { get; set; }
    [Export] public float BreakTorque { get; set; }
}

/// <summary>A <c>Light3D</c> of a 1.x scene.</summary>
public abstract partial class Light3D : Node3D
{
    [Export] public Vector3 Color { get; set; } = new Vector3(1f, 1f, 1f);
    [Export] public float Energy { get; set; } = 1f;
    [Export] public bool CastsShadows { get; set; } = true;
    [Export] public int ShadowResolution { get; set; } = 2048;
    [Export] public float ShadowBias { get; set; } = 0.5f;
    [Export] public float ShadowNormalBias { get; set; } = 1.5f;
    [Export] public float ShadowOpacity { get; set; } = 1f;
}

/// <summary>A <c>LightProbeVolume</c> of a 1.x scene.</summary>
public sealed partial class LightProbeVolume : Node3D
{
    [Export] public Vector3 Size { get; set; } = new Vector3(32f, 16f, 32f);
    [Export] public ProbeLayout Layout { get; set; }
    [Export] public Vector3 ProbeSpacing { get; set; } = new Vector3(2f, 2f, 2f);
    [Export] public float[] LayerHeights { get; set; } = [0.3f, 1.2f, 2.5f, 4.5f, 7.5f, 12f, 18f, 27f];
    [Export] public NodePath Terrain { get; set; }
    [Export] public int RaysPerProbe { get; set; } = 256;
    [Export] public int Bounces { get; set; } = 3;
    [Export] public float Energy { get; set; } = 1f;
    [Export] public float SkyOcclusion { get; set; } = 1f;
    [Export] public System.Drawing.Color OcclusionTint { get; set; } = System.Drawing.Color.FromArgb(255, 255, 255, 255);
    [Export] public LightProbeData? Data { get; set; }
    [Export] public bool Relight { get; set; }
    [Export] public int RelightRays { get; set; } = 32;
    [Export] public int RelightProbesPerFrame { get; set; } = 1024;
    [Export] public NodePath DayNightCycle { get; set; }
    [Export] public bool BakeWhenStale { get; set; }
    [Export] public int RebakeProbesPerFrame { get; set; } = 64;
}

/// <summary>A <c>Marker3D</c> of a 1.x scene.</summary>
public sealed partial class Marker3D : Node3D
{
    [Export] public float GizmoExtents { get; set; } = 0.25f;
}

/// <summary>A <c>NavigationGrid3D</c> of a 1.x scene.</summary>
public sealed partial class NavigationGrid3D : Node3D
{
    [Export] public Rect2I Region { get; set; } = new Rect2I(0, 0, 32, 32);
    [Export] public Vector2 CellSize { get; set; } = new Vector2(1f, 1f);
    [Export] public GridDiagonalMode DiagonalMode { get; set; } = GridDiagonalMode.OnlyIfNoObstacles;
    [Export] public GridHeuristic Heuristic { get; set; } = GridHeuristic.Octile;
    [Export] public bool JumpingEnabled { get; set; }
    [Export] public uint NavigationLayers { get; set; } = 1u;
    [Export] public uint BakeCollisionMask { get; set; } = 1u;
    [Export] public float AgentRadius { get; set; }
    [Export] public float AgentHeight { get; set; } = 1.5f;
    [Export] public float AgentMaxClimb { get; set; } = 0.25f;
    [Export] public bool BakeOnReady { get; set; }
    [Export] public NavigationGridData? Data { get; set; }
}

/// <summary>A <c>NavigationRegion3D</c> of a 1.x scene.</summary>
public sealed partial class NavigationRegion3D : Node3D
{
    [Export] public NavigationMesh? NavigationMesh { get; set; }
    [Export] public bool Enabled { get; set; } = true;
    [Export] public uint NavigationLayers { get; set; } = 1u;
}

/// <summary>An <c>Ocean3D</c> of a 1.x scene.</summary>
public sealed partial class Ocean3D : Node3D
{
    [Export] public WaterMaterial3D? Material { get; set; }
    [Export] public float BaseSpacing { get; set; } = 0.25f;
    [Export] public int PatchQuads { get; set; } = 32;
    [Export] public float Extent { get; set; } = 20000f;
    [Export] public float FallbackDepth { get; set; } = 50f;
    [Export] public float LodBias { get; set; } = 1f;
}

/// <summary>A <c>Path3D</c> of a 1.x scene.</summary>
public sealed partial class Path3D : Node3D
{
    [Export] public Curve3D? Curve { get; set; }
    [Export] public System.Drawing.Color DebugColor { get; set; } = System.Drawing.Color.FromArgb(255, 97, 166, 250);
}

/// <summary>A <c>PathFollow3D</c> of a 1.x scene.</summary>
public sealed partial class PathFollow3D : Node3D
{
    [Export] public float Progress { get; set; }
    [Export] public float HOffset { get; set; }
    [Export] public float VOffset { get; set; }
    [Export] public PathRotationMode RotationMode { get; set; } = PathRotationMode.XYZ;
    [Export] public bool CubicInterp { get; set; } = true;
    [Export] public bool Loop { get; set; } = true;
    [Export] public bool TiltEnabled { get; set; } = true;
    [Export] public float Speed { get; set; }
    [Export] public bool PingPong { get; set; }
    [Export] public PathProcessCallback ProcessCallback { get; set; }
}

/// <summary>A <c>PhysicalBoneSimulator3D</c> of a 1.x scene.</summary>
public sealed partial class PhysicalBoneSimulator3D : Node3D
{
    [Export] public float Influence { get; set; } = 1f;
    [Export] public float DriveStrength { get; set; }
    [Export] public float DriveFrequency { get; set; } = 30f;
    [Export] public float DriveDampingRatio { get; set; } = 1f;
    [Export] public float DriveMaxTorque { get; set; } = 200f;
    [Export] public float HoldStrength { get; set; }
    [Export] public float HoldFrequency { get; set; } = 15f;
    [Export] public float HoldDampingRatio { get; set; } = 1f;
    [Export] public float HoldMaxForce { get; set; } = 2000f;
    [Export] public float HoldMaxTorque { get; set; } = 500f;
}

/// <summary>A <c>ProceduralLocomotion3D</c> of a 1.x scene.</summary>
public sealed partial class ProceduralLocomotion3D : Node3D
{
    [Export] public NodePath Body { get; set; }
    [Export] public NodePath Skeleton { get; set; }
    [Export] public string Style { get; set; } = "walk";
    [Export] public GaitStyle[] Styles { get; set; } = [];
    [Export] public bool AutoGait { get; set; } = true;
    [Export] public bool DriveBody { get; set; } = true;
    [Export] public bool Enabled { get; set; } = true;
    [Export] public float Weight { get; set; } = 1f;
    [Export] public LocomotionParts WriteMask { get; set; } = LocomotionParts.All;
    [Export] public float BlendTime { get; set; } = 0.25f;
    [Export] public Foot HurtLeg { get; set; } = Foot.Right;
    [Export] public float Mass { get; set; } = 70f;
    [Export] public NodePath Simulator { get; set; }
    [Export] public float ReactionTime { get; set; } = 1f;
    [Export] public NodePath JointsRoot { get; set; }
    [Export] public Vector3 LegEndOffset { get; set; }
    [Export] public NodePath Hips { get; set; }
    [Export] public NodePath Spine { get; set; }
    [Export] public NodePath Chest { get; set; }
    [Export] public NodePath Head { get; set; }
    [Export] public NodePath LeftUpperLeg { get; set; }
    [Export] public NodePath LeftLowerLeg { get; set; }
    [Export] public NodePath LeftFoot { get; set; }
    [Export] public NodePath RightUpperLeg { get; set; }
    [Export] public NodePath RightLowerLeg { get; set; }
    [Export] public NodePath RightFoot { get; set; }
    [Export] public NodePath LeftUpperArm { get; set; }
    [Export] public NodePath LeftLowerArm { get; set; }
    [Export] public NodePath RightUpperArm { get; set; }
    [Export] public NodePath RightLowerArm { get; set; }
    [Export] public float LookAtWeight { get; set; } = 1f;
    [Export] public bool UseJobs { get; set; } = true;
    [Export] public float FullDetailDistance { get; set; } = 25f;
    [Export] public float ReducedDetailDistance { get; set; } = 60f;
    [Export] public float FarDetailDistance { get; set; } = 150f;
    [Export] public MotionDatabase? Database { get; set; }
    [Export] public string MatchingStyle { get; set; } = "";
    [Export] public float SearchInterval { get; set; } = 0.1f;
    [Export] public float SwitchMargin { get; set; } = 0.1f;
    [Export] public bool MatchLegs { get; set; }
    [Export] public float MatchLegsStrength { get; set; } = 1f;
}

/// <summary>A <c>Ragdoll3D</c> of a 1.x scene.</summary>
public sealed partial class Ragdoll3D : Node3D
{
    [Export] public bool Simulating { get; set; }
    [Export] public bool ExcludePartCollisions { get; set; } = true;
    [Export] public float DriveStrength { get; set; }
    [Export] public float DriveFrequency { get; set; } = 30f;
    [Export] public float DriveDampingRatio { get; set; } = 1f;
    [Export] public float DriveMaxTorque { get; set; } = 200f;
    [Export] public float HoldStrength { get; set; }
    [Export] public NodePath HoldPart { get; set; }
    [Export] public float HoldFrequency { get; set; } = 15f;
    [Export] public float HoldDampingRatio { get; set; } = 1f;
    [Export] public float HoldMaxForce { get; set; } = 2000f;
    [Export] public float HoldMaxTorque { get; set; } = 500f;
}

/// <summary>A <c>RayCast3D</c> of a 1.x scene.</summary>
public sealed partial class RayCast3D : Node3D
{
    [Export] public bool Enabled { get; set; } = true;
    [Export] public Vector3 TargetPosition { get; set; } = new Vector3(0f, -1f, 0f);
    [Export] public uint CollisionMask { get; set; } = 1u;
    [Export] public bool ExcludeParent { get; set; } = true;
    [Export] public bool CollideWithBodies { get; set; } = true;
    [Export] public bool CollideWithAreas { get; set; }
    [Export] public bool HitFromInside { get; set; }
}

/// <summary>When a <c>ReflectionProbe3D</c> of a 1.x scene captured again.</summary>
public enum ReflectionProbeUpdateMode
{
    /// <summary>When it entered the tree.</summary>
    Once,

    /// <summary>Also when its day and night cycle stepped the sun.</summary>
    SunStep,
}

/// <summary>A <c>ReflectionProbe3D</c> of a 1.x scene.</summary>
public sealed partial class ReflectionProbe3D : Node3D
{
    [Export] public Vector3 Extents { get; set; } = new Vector3(10f, 10f, 10f);
    [Export] public bool BoxProjection { get; set; }
    [Export] public float BlendDistance { get; set; } = 1f;
    [Export] public float Intensity { get; set; } = 1f;
    [Export] public ReflectionProbeUpdateMode UpdateMode { get; set; }
    [Export] public NodePath DayNightCycle { get; set; }
}

/// <summary>A <c>River3D</c> of a 1.x scene.</summary>
public sealed partial class River3D : Node3D
{
    [Export] public Curve3D? Curve { get; set; }
    [Export] public Material? Material { get; set; }
    [Export] public float SectionLength { get; set; } = 1f;
    [Export] public int CrossSegments { get; set; } = 4;
    [Export] public float UvLength { get; set; } = 4f;
    [Export] public bool EnforceDownhill { get; set; } = true;
    [Export] public float MinSpeed { get; set; } = 0.3f;
    [Export] public float MaxSpeed { get; set; } = 4f;
    [Export] public float SpeedPerSqrtSlope { get; set; } = 6f;
    [Export] public float SlopeWindow { get; set; } = 6f;
    [Export] public float FallSlope { get; set; } = 0.7f;
    [Export] public float FallMinHeight { get; set; } = 1f;
    [Export] public Material? FallMaterial { get; set; }
    [Export] public bool Spray { get; set; } = true;
    [Export] public SprayMaterial3D? SprayMaterial { get; set; }
    [Export] public NodePath TerrainPath { get; set; }
    [Export] public float BankWidth { get; set; } = 2f;
    [Export] public float ShoreLift { get; set; } = 0.05f;
    [Export] public string CarveId { get; set; } = "";
}

/// <summary>A <c>Skeleton3D</c> of a 1.x scene.</summary>
public sealed partial class Skeleton3D : Node3D
{
    [Export] public string[] BoneNames { get; set; } = [];
    [Export] public int[] BoneParents { get; set; } = [];
    [Export] public Transform3D[] BoneRests { get; set; } = [];
}

/// <summary>A <c>Terrain3D</c> of a 1.x scene.</summary>
public sealed partial class Terrain3D : Node3D
{
    [Export] public TerrainData? Data { get; set; }
    [Export] public Material? Material { get; set; }
    [Export] public Material? WaterMaterial { get; set; }
    [Export] public bool MacroTextureEnabled { get; set; }
    [Export] public int MacroTextureResolution { get; set; } = 2048;
    [Export] public float LodBias { get; set; } = 1f;
}

/// <summary>A <c>TerrainFoliage3D</c> of a 1.x scene.</summary>
public sealed partial class TerrainFoliage3D : Node3D
{
}

/// <summary>A <c>Tree3D</c> of a 1.x scene.</summary>
public sealed partial class Tree3D : Node3D
{
    [Export] public TreeOptions? Options { get; set; }
    [Export] public string Preset { get; set; } = "";
    [Export] public int Seed { get; set; } = -1;
    [Export] public TreeStyle Style { get; set; }
    [Export] public TreeMesh? BakedMesh { get; set; }
    [Export] public Material? BarkMaterial { get; set; }
    [Export] public Material? LeafMaterial { get; set; }
    [Export] public bool CastShadows { get; set; } = true;
    [Export] public bool Collision { get; set; } = true;
    [Export] public float Lod1Distance { get; set; } = 30f;
    [Export] public float Lod2Distance { get; set; } = 75f;
    [Export] public float MaxDistance { get; set; }
}

/// <summary>A <c>TreeScatter</c> of a 1.x scene.</summary>
public sealed partial class TreeScatter : Node3D
{
    [Export] public TreeSpecies[] Species { get; set; } = [];
    [Export] public float[] PlacementData { get; set; } = [];
    [Export] public float ChunkSize { get; set; } = 32f;
    [Export] public float Lod1Distance { get; set; } = 30f;
    [Export] public float Lod2Distance { get; set; } = 75f;
    [Export] public float MaxDistance { get; set; }
    [Export] public float ImpostorDistance { get; set; }
    [Export] public float ImpostorShadowDensity { get; set; } = 1f;
    [Export] public int ImpostorFrames { get; set; } = 8;
    [Export] public int ImpostorResolution { get; set; } = 128;
    [Export] public TreeLodSelection LodSelection { get; set; }
    [Export] public float LodFadeMargin { get; set; } = 3f;
    [Export] public float InstanceValueJitter { get; set; }
    [Export] public float InstanceHueJitter { get; set; }
    [Export] public bool CastShadows { get; set; } = true;
    [Export] public int ShadowMaxLod { get; set; } = 1;
    [Export] public int ShadowCoarseLod { get; set; } = -1;
    [Export] public bool Collision { get; set; } = true;
    [Export] public uint CollisionLayer { get; set; } = 1u;
    [Export] public uint CollisionMask { get; set; } = 1u;
}

/// <summary>A <c>TwoBoneIk3D</c> of a 1.x scene.</summary>
public sealed partial class TwoBoneIk3D : Node3D
{
    [Export] public NodePath Target { get; set; }
    [Export] public NodePath Pole { get; set; }
    [Export] public float Influence { get; set; } = 1f;
    [Export] public bool UseTargetRotation { get; set; }
    [Export] public NodePath Root { get; set; }
    [Export] public NodePath Middle { get; set; }
    [Export] public NodePath End { get; set; }
    [Export] public string RootBone { get; set; } = "";
    [Export] public string MiddleBone { get; set; } = "";
    [Export] public string EndBone { get; set; } = "";
}

/// <summary>A <c>UiMarker3D</c> of a 1.x scene.</summary>
public sealed partial class UiMarker3D : Node3D
{
    [Export] public string Kind { get; set; } = "nameplate";
    [Export] public string Text { get; set; } = "";
    [Export] public string Subtext { get; set; } = "";
    [Export] public float Value { get; set; } = 1f;
    [Export] public string Icon { get; set; } = "";
    [Export] public Vector3 WorldOffset { get; set; } = new Vector3(0f, 2f, 0f);
    [Export] public Vector2 ScreenOffset { get; set; }
    [Export] public float MaxDistance { get; set; } = 50f;
    [Export] public float FadeDistance { get; set; } = 5f;
    [Export] public bool ScaleWithDistance { get; set; }
    [Export] public float ReferenceDistance { get; set; } = 10f;
    [Export] public float MinScale { get; set; } = 0.5f;
    [Export] public MarkerOffscreen Offscreen { get; set; }
    [Export] public float EdgeMargin { get; set; } = 32f;
    [Export] public MarkerOcclusion Occlusion { get; set; }
    [Export] public uint OcclusionMask { get; set; } = 4294967295u;
    [Export] public NodePath Host { get; set; }
    [Export] public NodePath TargetDocument { get; set; }
    [Export] public string TargetElementId { get; set; } = "";
}

/// <summary>A <c>VisualInstance3D</c> of a 1.x scene.</summary>
public abstract partial class VisualInstance3D : Node3D
{
    [Export] public bool CastShadows { get; set; }
    [Export] public int RenderPriority { get; set; }
}

/// <summary>An <c>Area3D</c> of a 1.x scene.</summary>
public sealed partial class Area3D : CollisionObject3D
{
    [Export] public bool Monitoring { get; set; } = true;
    [Export] public bool Monitorable { get; set; } = true;
}

/// <summary>A <c>ConeTwistJoint3D</c> of a 1.x scene.</summary>
public sealed partial class ConeTwistJoint3D : Joint3D
{
    [Export] public float SwingSpanDegrees { get; set; } = 45f;
    [Export] public float TwistSpanDegrees { get; set; } = 180f;
}

/// <summary>A <c>DirectionalLight3D</c> of a 1.x scene.</summary>
public sealed partial class DirectionalLight3D : Light3D
{
    [Export] public int ShadowCascades { get; set; } = 4;
    [Export] public float ShadowSplitLambda { get; set; } = 0.75f;
    [Export] public float ShadowMaxDistance { get; set; } = 100f;
    [Export] public float ShadowCascadeBlend { get; set; } = 0.1f;
    [Export] public ShadowCacheMode ShadowCacheMode { get; set; }
    [Export] public int ShadowCoarseCascades { get; set; }
    [Export] public float LightAngularDistance { get; set; }
    [Export] public bool ContactShadows { get; set; }
    [Export] public float ContactShadowLength { get; set; } = 0.5f;
    [Export] public bool FarShadowEnabled { get; set; }
    [Export] public float FarShadowDistance { get; set; }
}

/// <summary>A <c>DistanceJoint3D</c> of a 1.x scene.</summary>
public sealed partial class DistanceJoint3D : Joint3D
{
    [Export] public Vector3 AnchorB { get; set; } = new Vector3(0f, -1f, 0f);
    [Export] public float MinLength { get; set; }
    [Export] public float MaxLength { get; set; }
    [Export] public float SpringFrequency { get; set; }
    [Export] public float SpringDampingRatio { get; set; } = 0.5f;
    [Export] public float RestLength { get; set; }
}

/// <summary>How a rigid body of a 1.x scene moves.</summary>
public enum RigidBodyMode
{
    /// <summary>Simulated: gravity, forces, contacts.</summary>
    Dynamic,

    /// <summary>
    /// Moved by code (its node transform or <c>LinearVelocity</c>); pushes dynamic bodies but is not pushed back.
    /// Moving the node turns into a velocity for the step, so contacts respond properly.
    /// </summary>
    Kinematic,
}

/// <summary>What a frozen rigid body of a 1.x scene becomes (Godot's <c>FreezeMode</c>).</summary>
public enum FreezeMode
{
    /// <summary>Immovable, like a static body: dynamic bodies rest on it; moving it by code teleports it.</summary>
    Static,

    /// <summary>Moved by code (its node transform or <c>LinearVelocity</c>), pushing dynamic bodies without being pushed.</summary>
    Kinematic,
}

/// <summary>A <c>Generic6DofJoint3D</c> of a 1.x scene.</summary>
public sealed partial class Generic6DofJoint3D : Joint3D
{
    [Export] public JointAxisMode LinearXMode { get; set; } = JointAxisMode.Locked;
    [Export] public float LinearXLower { get; set; } = -1f;
    [Export] public float LinearXUpper { get; set; } = 1f;
    [Export] public bool LinearXMotorEnabled { get; set; }
    [Export] public float LinearXMotorTargetVelocity { get; set; }
    [Export] public float LinearXMotorMaxForce { get; set; } = 100f;
    [Export] public bool LinearXSpringEnabled { get; set; }
    [Export] public float LinearXSpringFrequency { get; set; } = 2f;
    [Export] public float LinearXSpringDampingRatio { get; set; } = 0.5f;
    [Export] public float LinearXSpringTarget { get; set; }
    [Export] public JointAxisMode LinearYMode { get; set; } = JointAxisMode.Locked;
    [Export] public float LinearYLower { get; set; } = -1f;
    [Export] public float LinearYUpper { get; set; } = 1f;
    [Export] public bool LinearYMotorEnabled { get; set; }
    [Export] public float LinearYMotorTargetVelocity { get; set; }
    [Export] public float LinearYMotorMaxForce { get; set; } = 100f;
    [Export] public bool LinearYSpringEnabled { get; set; }
    [Export] public float LinearYSpringFrequency { get; set; } = 2f;
    [Export] public float LinearYSpringDampingRatio { get; set; } = 0.5f;
    [Export] public float LinearYSpringTarget { get; set; }
    [Export] public JointAxisMode LinearZMode { get; set; } = JointAxisMode.Locked;
    [Export] public float LinearZLower { get; set; } = -1f;
    [Export] public float LinearZUpper { get; set; } = 1f;
    [Export] public bool LinearZMotorEnabled { get; set; }
    [Export] public float LinearZMotorTargetVelocity { get; set; }
    [Export] public float LinearZMotorMaxForce { get; set; } = 100f;
    [Export] public bool LinearZSpringEnabled { get; set; }
    [Export] public float LinearZSpringFrequency { get; set; } = 2f;
    [Export] public float LinearZSpringDampingRatio { get; set; } = 0.5f;
    [Export] public float LinearZSpringTarget { get; set; }
    [Export] public JointAxisMode AngularXMode { get; set; } = JointAxisMode.Locked;
    [Export] public float AngularXLowerDegrees { get; set; } = -45f;
    [Export] public float AngularXUpperDegrees { get; set; } = 45f;
    [Export] public bool AngularXMotorEnabled { get; set; }
    [Export] public float AngularXMotorTargetVelocity { get; set; }
    [Export] public float AngularXMotorMaxTorque { get; set; } = 100f;
    [Export] public bool AngularXSpringEnabled { get; set; }
    [Export] public float AngularXSpringFrequency { get; set; } = 2f;
    [Export] public float AngularXSpringDampingRatio { get; set; } = 0.5f;
    [Export] public float AngularXSpringTargetDegrees { get; set; }
    [Export] public JointAxisMode AngularYMode { get; set; } = JointAxisMode.Locked;
    [Export] public float AngularYLowerDegrees { get; set; } = -45f;
    [Export] public float AngularYUpperDegrees { get; set; } = 45f;
    [Export] public bool AngularYMotorEnabled { get; set; }
    [Export] public float AngularYMotorTargetVelocity { get; set; }
    [Export] public float AngularYMotorMaxTorque { get; set; } = 100f;
    [Export] public bool AngularYSpringEnabled { get; set; }
    [Export] public float AngularYSpringFrequency { get; set; } = 2f;
    [Export] public float AngularYSpringDampingRatio { get; set; } = 0.5f;
    [Export] public float AngularYSpringTargetDegrees { get; set; }
    [Export] public JointAxisMode AngularZMode { get; set; } = JointAxisMode.Locked;
    [Export] public float AngularZLowerDegrees { get; set; } = -45f;
    [Export] public float AngularZUpperDegrees { get; set; } = 45f;
    [Export] public bool AngularZMotorEnabled { get; set; }
    [Export] public float AngularZMotorTargetVelocity { get; set; }
    [Export] public float AngularZMotorMaxTorque { get; set; } = 100f;
    [Export] public bool AngularZSpringEnabled { get; set; }
    [Export] public float AngularZSpringFrequency { get; set; } = 2f;
    [Export] public float AngularZSpringDampingRatio { get; set; } = 0.5f;
    [Export] public float AngularZSpringTargetDegrees { get; set; }
}

/// <summary>A <c>GeometryInstance3D</c> of a 1.x scene.</summary>
public abstract partial class GeometryInstance3D : VisualInstance3D
{
    [Export] public Material? MaterialOverride { get; set; }
    [Export] public Material? MaterialOverlay { get; set; }
    [Export] public float LodBias { get; set; } = 1f;
    [Export] public float VisibilityRangeBegin { get; set; }
    [Export] public float VisibilityRangeEnd { get; set; }
    [Export] public float VisibilityRangeBeginMargin { get; set; }
    [Export] public float VisibilityRangeEndMargin { get; set; }
    [Export] public VisibilityRangeFadeMode VisibilityRangeFadeMode { get; set; }
    [Export] public ShadowCasterLod ShadowCasterLod { get; set; }
    [Export] public GIMode GIMode { get; set; } = GIMode.Static;
}

/// <summary>A <c>GpuParticles3D</c> of a 1.x scene.</summary>
public sealed partial class GpuParticles3D : VisualInstance3D
{
    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }
    [Export] public ParticleSimulationTarget SimulationTarget { get; set; }
    [Export] public Mesh? DrawPass1 { get; set; }
    [Export] public Material? MaterialOverride { get; set; }
    [Export] public ParticleDrawOrder DrawOrder { get; set; } = ParticleDrawOrder.ViewDepth;
    [Export] public int Amount { get; set; } = 8;
    [Export] public float AmountRatio { get; set; } = 1f;
    [Export] public float Lifetime { get; set; } = 1f;
    [Export] public bool OneShot { get; set; }
    [Export] public float Preprocess { get; set; }
    [Export] public float SpeedScale { get; set; } = 1f;
    [Export] public float Explosiveness { get; set; }
    [Export] public float Randomness { get; set; }
    [Export] public int FixedFps { get; set; } = 30;
    [Export] public bool Interpolate { get; set; } = true;
    [Export] public bool UseFixedSeed { get; set; }
    [Export] public uint Seed { get; set; }
    [Export] public bool LocalCoords { get; set; }
    [Export] public Aabb VisibilityAabb { get; set; } = new Aabb(new Vector3(-4f, -4f, -4f), new Vector3(4f, 4f, 4f));
    [Export] public bool Emitting { get; set; } = true;
}

/// <summary>A <c>Grid3D</c> of a 1.x scene.</summary>
public sealed partial class Grid3D : VisualInstance3D
{
    [Export] public int GridSize { get; set; } = 200;
    [Export] public GridStyle Style { get; set; }
}

/// <summary>A <c>HingeJoint3D</c> of a 1.x scene.</summary>
public sealed partial class HingeJoint3D : Joint3D
{
    [Export] public bool UseLimit { get; set; }
    [Export] public float LowerAngleDegrees { get; set; } = -90f;
    [Export] public float UpperAngleDegrees { get; set; } = 90f;
    [Export] public bool MotorEnabled { get; set; }
    [Export] public float MotorTargetVelocity { get; set; }
    [Export] public float MotorMaxTorque { get; set; } = 100f;
    [Export] public bool SpringEnabled { get; set; }
    [Export] public float SpringFrequency { get; set; } = 2f;
    [Export] public float SpringDampingRatio { get; set; } = 0.5f;
    [Export] public float SpringTargetAngleDegrees { get; set; }
}

/// <summary>An <c>OmniLight3D</c> of a 1.x scene.</summary>
public sealed partial class OmniLight3D : Light3D
{
    [Export] public float Range { get; set; } = 10f;
}

/// <summary>A <c>PhysicsBody3D</c> of a 1.x scene.</summary>
public abstract partial class PhysicsBody3D : CollisionObject3D
{
}

/// <summary>A <c>PinJoint3D</c> of a 1.x scene.</summary>
public sealed partial class PinJoint3D : Joint3D
{
}

/// <summary>A <c>SliderJoint3D</c> of a 1.x scene.</summary>
public sealed partial class SliderJoint3D : Joint3D
{
    [Export] public bool AllowTwist { get; set; }
    [Export] public bool UseLimit { get; set; }
    [Export] public float LowerDistance { get; set; } = -1f;
    [Export] public float UpperDistance { get; set; } = 1f;
    [Export] public bool MotorEnabled { get; set; }
    [Export] public float MotorTargetVelocity { get; set; }
    [Export] public float MotorMaxForce { get; set; } = 100f;
    [Export] public bool SpringEnabled { get; set; }
    [Export] public float SpringFrequency { get; set; } = 2f;
    [Export] public float SpringDampingRatio { get; set; } = 0.5f;
    [Export] public float SpringTargetPosition { get; set; }
}

/// <summary>A <c>SpineNode</c> of a 1.x scene.</summary>
public sealed partial class SpineNode : VisualInstance3D
{
    [Export] public string Folder { get; set; } = "";
    [Export] public string Animation { get; set; } = "";
    [Export] public float SpineScale { get; set; } = 0.02f;
    [Export] public float ZSpacing { get; set; } = 0.01f;
    [Export] public Spine.Physics UpdateType { get; set; }
    [Export] public float ShadowAlphaThreshold { get; set; } = 0.5f;
    [Export] public BillboardMode Billboard { get; set; }
}

/// <summary>A <c>SpotLight3D</c> of a 1.x scene.</summary>
public sealed partial class SpotLight3D : Light3D
{
    [Export] public float Range { get; set; } = 20f;
    [Export] public float InnerConeAngle { get; set; } = 15f;
    [Export] public float OuterConeAngle { get; set; } = 30f;
}

/// <summary>A <c>WeldJoint3D</c> of a 1.x scene.</summary>
public sealed partial class WeldJoint3D : Joint3D
{
}

/// <summary>A <c>CharacterBody3D</c> of a 1.x scene.</summary>
public sealed partial class CharacterBody3D : PhysicsBody3D
{
    [Export] public Vector3 Velocity { get; set; }
    [Export] public Vector3 UpDirection { get; set; } = new Vector3(0f, 1f, 0f);
    [Export] public float FloorMaxAngleDegrees { get; set; } = 45f;
    [Export] public float FloorSnapLength { get; set; } = 0.1f;
    [Export] public float MaxStepHeight { get; set; }
    [Export] public bool FloorStopOnSlope { get; set; } = true;
    [Export] public int MaxSlides { get; set; } = 4;
    [Export] public float SafeMargin { get; set; } = 0.01f;
    [Export] public PlatformOnLeave PlatformOnLeave { get; set; }
    [Export] public uint PlatformFloorLayers { get; set; } = 4294967295u;
}

/// <summary>A <c>Label3D</c> of a 1.x scene.</summary>
public sealed partial class Label3D : GeometryInstance3D
{
    [Export] public string Text { get; set; } = "";
    [Export] public Font? Font { get; set; }
    [Export] public int FontSize { get; set; } = 32;
    [Export] public float PixelSize { get; set; } = 0.005f;
    [Export] public System.Drawing.Color Modulate { get; set; } = System.Drawing.Color.FromArgb(255, 255, 255, 255);
    [Export] public int OutlineSize { get; set; } = 12;
    [Export] public System.Drawing.Color OutlineModulate { get; set; } = System.Drawing.Color.FromArgb(255, 0, 0, 0);
    [Export] public HorizontalAlignment HorizontalAlignment { get; set; } = HorizontalAlignment.Center;
    [Export] public VerticalAlignment VerticalAlignment { get; set; } = VerticalAlignment.Center;
    [Export] public float Width { get; set; } = 500f;
    [Export] public AutowrapMode Autowrap { get; set; }
    [Export] public float LineSpacing { get; set; }
    [Export] public bool Uppercase { get; set; }
    [Export] public bool FixedSize { get; set; }
    [Export] public SpriteAlphaCut AlphaCut { get; set; }
    [Export] public int TextRenderPriority { get; set; }
    [Export] public Vector2 Offset { get; set; }
    [Export] public BillboardMode Billboard { get; set; }
    [Export] public bool NoDepthTest { get; set; }
    [Export] public bool Shaded { get; set; }
    [Export] public bool DoubleSided { get; set; } = true;
    [Export] public int OutlineRenderPriority { get; set; } = -1;
    [Export] public bool IgnoreExposure { get; set; }
}

/// <summary>A <c>MeshInstance3D</c> of a 1.x scene.</summary>
public partial class MeshInstance3D : GeometryInstance3D
{
    [Export] public Mesh? Mesh { get; set; }
    [Export] public NodePath Skeleton { get; set; } = "..";
    [Export] public Skin? Skin { get; set; }
}

/// <summary>A <c>MultiMeshInstance3D</c> of a 1.x scene.</summary>
public partial class MultiMeshInstance3D : GeometryInstance3D
{
    [Export] public MultiMesh? Multimesh { get; set; }
}

/// <summary>A <c>RigidBody3D</c> of a 1.x scene.</summary>
public partial class RigidBody3D : PhysicsBody3D
{
    [Export] public RigidBodyMode Mode { get; set; }
    [Export] public bool Freeze { get; set; }
    [Export] public FreezeMode FreezeMode { get; set; }
    [Export] public float Mass { get; set; } = 1f;
    [Export] public float GravityScale { get; set; } = 1f;
    [Export] public float LinearDamp { get; set; } = 0.1f;
    [Export] public float AngularDamp { get; set; } = 0.3f;
    [Export] public bool Ccd { get; set; }
    [Export] public bool CanSleep { get; set; } = true;
    [Export] public bool ContactMonitor { get; set; }
    [Export] public AxisLock AxisLocks { get; set; }
    [Export] public PhysicsMaterial? PhysicsMaterial { get; set; }
    [Export] public Vector3 LinearVelocity { get; set; }
    [Export] public Vector3 AngularVelocity { get; set; }
}

/// <summary>A <c>SprayCards3D</c> of a 1.x scene.</summary>
public sealed partial class SprayCards3D : GeometryInstance3D
{
    [Export] public int Count { get; set; } = 8;
    [Export] public Vector3 Extents { get; set; } = new Vector3(1.5f, 0.4f, 1f);
    [Export] public float CardSize { get; set; } = 1.6f;
    [Export] public float Drift { get; set; } = 0.6f;
    [Export] public int Seed { get; set; } = 1;
    [Export] public SprayMaterial3D? Material { get; set; }
}

/// <summary>A <c>Sprite3D</c> of a 1.x scene.</summary>
public sealed partial class Sprite3D : GeometryInstance3D
{
    [Export] public Texture2D? Texture { get; set; }
    [Export] public float PixelSize { get; set; } = 0.01f;
    [Export] public System.Drawing.Color Modulate { get; set; } = System.Drawing.Color.FromArgb(255, 255, 255, 255);
    [Export] public bool Shaded { get; set; }
    [Export] public bool DoubleSided { get; set; } = true;
    [Export] public SpriteAlphaCut AlphaCut { get; set; }
    [Export] public Vector2 Offset { get; set; }
    [Export] public BillboardMode Billboard { get; set; }
    [Export] public bool FlipH { get; set; }
    [Export] public bool FlipV { get; set; }
}

/// <summary>A <c>StaticBody3D</c> of a 1.x scene.</summary>
public partial class StaticBody3D : PhysicsBody3D
{
    [Export] public PhysicsMaterial? PhysicsMaterial { get; set; }
}

/// <summary>Where the pointer of a <see cref="UiPanel3D"/> came from.</summary>
public enum PanelInputMode
{
    /// <summary>Nowhere.</summary>
    None,

    /// <summary>The mouse.</summary>
    Mouse,

    /// <summary>The middle of the screen.</summary>
    Crosshair,

    /// <summary>Code.</summary>
    Manual,
}

/// <summary>A <c>UiPanel3D</c> of a 1.x scene.</summary>
public sealed partial class UiPanel3D : GeometryInstance3D
{
    [Export] public Vector2I Resolution { get; set; } = new Vector2I(1024, 640);
    [Export] public float DpScale { get; set; } = 1f;
    [Export] public float PixelSize { get; set; } = 0.001f;
    [Export] public Mesh? Mesh { get; set; }
    [Export] public System.Drawing.Color Background { get; set; } = System.Drawing.Color.FromArgb(255, 20, 23, 28);
    [Export] public bool Transparent { get; set; }
    [Export] public bool Shaded { get; set; }
    [Export] public float Brightness { get; set; } = 1f;
    [Export] public bool IgnoreExposure { get; set; }
    [Export] public SubViewportUpdateMode UpdateMode { get; set; }
    [Export] public float MaxUpdateDistance { get; set; } = 30f;
    [Export] public PanelInputMode InputMode { get; set; } = PanelInputMode.Mouse;
    [Export] public float MaxInteractDistance { get; set; } = 4f;
    [Export] public bool RequireLineOfSight { get; set; } = true;
    [Export] public string ClickAction { get; set; } = "ui_accept";
}

/// <summary>An <c>AnimatableBody3D</c> of a 1.x scene.</summary>
public sealed partial class AnimatableBody3D : StaticBody3D
{
}

/// <summary>A <c>PhysicalBone3D</c> of a 1.x scene.</summary>
public sealed partial class PhysicalBone3D : RigidBody3D
{
    [Export] public string BoneName { get; set; } = "";
    [Export] public Transform3D BodyOffset { get; set; } = Transform3D.Identity;
    [Export] public PhysicalBoneJointType JointType { get; set; } = PhysicalBoneJointType.ConeTwist;
    [Export] public Transform3D JointOffset { get; set; } = Transform3D.Identity;
    [Export] public float SwingSpanDegrees { get; set; } = 45f;
    [Export] public float TwistSpanDegrees { get; set; } = 30f;
    [Export] public float LowerAngleDegrees { get; set; } = -90f;
    [Export] public float UpperAngleDegrees { get; set; } = 90f;
    [Export] public float LowerDistance { get; set; } = -0.1f;
    [Export] public float UpperDistance { get; set; } = 0.1f;
    [Export] public float DriveStrength { get; set; } = 1f;
    [Export] public float HoldStrength { get; set; }
}

/// <summary>
/// How a <see cref="GeometryInstance3D"/> crosses the ends of its visibility range (Godot's <c>VisibilityRangeFadeMode</c>).
/// </summary>
public enum VisibilityRangeFadeMode : byte
{
    /// <summary>Appears and disappears in one frame; the margins are ignored.</summary>
    Disabled,

    /// <summary>
    /// Dithers in and out over ±the margins around each end, in the scene, the depth prepass and the shadow maps (TAA
    /// turns the dither into a fade). <see cref="StandardMaterial3D"/> surfaces of single instances only: multimeshes,
    /// foliage (its own <see cref="FoliageMaterial3D.InstanceVisibility"/>), terrain, water, impostors and spatial shaders
    /// switch at the outer edges of the bands.
    /// </summary>
    Self,
}
