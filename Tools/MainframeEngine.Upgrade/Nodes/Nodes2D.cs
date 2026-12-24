using System.Numerics;

#pragma warning disable CS1591 // The properties are described where they went: at the components.

namespace MainframeEngine.Upgrade;

/// <summary>How an item's children are clipped to its own pixels (Godot's <c>CanvasItem.ClipChildrenMode</c>).</summary>
public enum ClipChildrenMode : byte
{
    Disabled,

    /// <summary>Children are drawn only where this item has alpha; the item itself is not drawn.</summary>
    Only,

    /// <summary>The item is drawn and its children are clipped to it.</summary>
    AndDraw,
}

/// <summary>When a <see cref="Camera2D"/> updates its scroll (Godot's <c>Camera2D.Camera2DProcessCallback</c>).</summary>
public enum Camera2DProcessCallback : byte
{
    Physics,
    Idle,
}

/// <summary>When a tile map layer draws its collision shapes (Godot's <c>TileMapLayer.DebugVisibilityMode</c>).</summary>
public enum DebugVisibilityMode : byte
{
    /// <summary>When physics debug drawing is on (and in the editor).</summary>
    Default,

    /// <summary>Never.</summary>
    ForceHide,

    /// <summary>Always, at run time too.</summary>
    ForceShow,
}

/// <summary>Which callback advances a <see cref="PathFollow2D"/> with a <see cref="PathFollow2D.Speed"/>.</summary>
public enum PathProcessCallback : byte
{
    /// <summary><see cref="Node.OnProcess"/>, once per frame (visuals).</summary>
    Idle,

    /// <summary><see cref="Node.OnPhysicsProcess"/>, on the fixed tick (bodies under the follower).</summary>
    Physics,
}

/// <summary>A <c>CanvasItem</c> of a 1.x scene.</summary>
public abstract partial class CanvasItem : Node
{
    [Export] public bool Visible { get; set; } = true;
    [Export] public Vector4 Modulate { get; set; } = new Vector4(1f, 1f, 1f, 1f);
    [Export] public Vector4 SelfModulate { get; set; } = new Vector4(1f, 1f, 1f, 1f);
    [Export] public int ZIndex { get; set; }
    [Export] public bool ZAsRelative { get; set; } = true;
    [Export] public bool YSortEnabled { get; set; }
    [Export] public bool ShowBehindParent { get; set; }
    [Export] public bool TopLevel { get; set; }
    [Export] public ClipChildrenMode ClipChildren { get; set; }
    [Export] public Material? Material { get; set; }
    [Export] public bool UseParentMaterial { get; set; }
    [Export] public uint LightMask { get; set; } = 1u;
    [Export] public uint VisibilityLayer { get; set; } = 1u;
    [Export] public CanvasTextureFilter TextureFilter { get; set; }
    [Export] public CanvasTextureRepeat TextureRepeat { get; set; }
}

/// <summary>An <c>AnimatedSprite2D</c> of a 1.x scene.</summary>
public sealed partial class AnimatedSprite2D : Node2D
{
    [Export] public SpriteFrames? SpriteFrames { get; set; }
    [Export] public string Animation { get; set; } = "default";
    [Export] public string Autoplay { get; set; } = "";
    [Export] public int Frame { get; set; }
    [Export] public float FrameProgress { get; set; }
    [Export] public float SpeedScale { get; set; } = 1f;
    [Export] public bool Centered { get; set; } = true;
    [Export] public Vector2 Offset { get; set; }
    [Export] public bool FlipH { get; set; }
    [Export] public bool FlipV { get; set; }
}

/// <summary>An <c>AudioPlayer2D</c> of a 1.x scene.</summary>
public sealed partial class AudioPlayer2D : Node2D
{
    [Export] public AudioStream? Stream { get; set; }
    [Export] public string Bus { get; set; } = "Master";
    [Export] public float VolumeDb { get; set; }
    [Export] public float PitchScale { get; set; } = 1f;
    [Export] public bool Autoplay { get; set; }
    [Export] public bool Loop { get; set; }
    [Export] public int MaxPolyphony { get; set; } = 1;
    [Export] public int Priority { get; set; }
    [Export] public float MaxDistance { get; set; } = 2000f;
    [Export] public float Attenuation { get; set; } = 1f;
    [Export] public float PanningStrength { get; set; } = 1f;
}

/// <summary>A <c>Bone2D</c> of a 1.x scene.</summary>
public sealed partial class Bone2D : Node2D
{
    [Export] public Transform2D Rest { get; set; } = Transform2D.Identity;
    [Export] public bool AutocalculateLengthAndAngle { get; set; } = true;
    [Export] public float Length { get; set; } = 16f;
    [Export] public float BoneAngle { get; set; }
}

/// <summary>A <c>Camera2D</c> of a 1.x scene.</summary>
public sealed partial class Camera2D : Node2D
{
    [Export] public bool Current { get; set; }
    [Export] public bool Enabled { get; set; } = true;
    [Export] public Camera2DAnchorMode AnchorMode { get; set; } = Camera2DAnchorMode.DragCenter;
    [Export] public bool IgnoreRotation { get; set; } = true;
    [Export] public Camera2DProcessCallback ProcessCallback { get; set; } = Camera2DProcessCallback.Idle;
    [Export] public Vector2 Zoom { get; set; } = new Vector2(1f, 1f);
    [Export] public Vector2 Offset { get; set; }
    [Export] public bool LimitEnabled { get; set; } = true;
    [Export] public float LimitLeft { get; set; } = -10000000f;
    [Export] public float LimitTop { get; set; } = -10000000f;
    [Export] public float LimitRight { get; set; } = 10000000f;
    [Export] public float LimitBottom { get; set; } = 10000000f;
    [Export] public bool LimitSmoothed { get; set; }
    [Export] public bool PositionSmoothingEnabled { get; set; }
    [Export] public float PositionSmoothingSpeed { get; set; } = 5f;
    [Export] public bool RotationSmoothingEnabled { get; set; }
    [Export] public float RotationSmoothingSpeed { get; set; } = 5f;
    [Export] public bool DragHorizontalEnabled { get; set; }
    [Export] public bool DragVerticalEnabled { get; set; }
    [Export] public float DragLeftMargin { get; set; } = 0.2f;
    [Export] public float DragTopMargin { get; set; } = 0.2f;
    [Export] public float DragRightMargin { get; set; } = 0.2f;
    [Export] public float DragBottomMargin { get; set; } = 0.2f;
    [Export] public float Distance { get; set; } = 500f;
}

/// <summary>A <c>CanvasGroup</c> of a 1.x scene.</summary>
public sealed partial class CanvasGroup : Node2D
{
    [Export] public float FitMargin { get; set; } = 10f;
    [Export] public float ClearMargin { get; set; } = 10f;
    [Export] public bool UseMipmaps { get; set; }
}

/// <summary>A <c>CanvasModulate</c> of a 1.x scene.</summary>
public sealed partial class CanvasModulate : Node2D
{
    [Export] public Vector4 Color { get; set; } = new Vector4(1f, 1f, 1f, 1f);
}

/// <summary>A <c>CollisionObject2D</c> of a 1.x scene.</summary>
public abstract partial class CollisionObject2D : Node2D
{
    [Export] public uint CollisionLayer { get; set; } = 1u;
    [Export] public uint CollisionMask { get; set; } = 1u;
    [Export] public bool PhysicsInterpolation { get; set; } = true;
}

/// <summary>A <c>CollisionShape2D</c> of a 1.x scene.</summary>
public sealed partial class CollisionShape2D : Node2D
{
    [Export] public Shape2D? Shape { get; set; }
    [Export] public bool Disabled { get; set; }
}

/// <summary>A <c>GpuParticles2D</c> of a 1.x scene.</summary>
public sealed partial class GpuParticles2D : Node2D
{
    [Export] public Texture2D? Texture { get; set; }
    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }
    [Export] public ParticleSimulationTarget SimulationTarget { get; set; }
    [Export] public int Amount { get; set; } = 8;
    [Export] public float Lifetime { get; set; } = 1f;
    [Export] public float AmountRatio { get; set; } = 1f;
    [Export] public float Preprocess { get; set; }
    [Export] public bool LocalCoords { get; set; }
    [Export] public bool OneShot { get; set; }
    [Export] public float Explosiveness { get; set; }
    [Export] public Rect2 VisibilityRect { get; set; } = new Rect2(new Vector2(-100f, -100f), new Vector2(200f, 200f));
    [Export] public bool Emitting { get; set; } = true;
}

/// <summary>A <c>Joint2D</c> of a 1.x scene.</summary>
public abstract partial class Joint2D : Node2D
{
    [Export] public NodePath NodeA { get; set; }
    [Export] public NodePath NodeB { get; set; }
    [Export] public bool Enabled { get; set; } = true;
    [Export] public bool DisableCollision { get; set; } = true;
    [Export] public float ConstraintHertz { get; set; } = 60f;
    [Export] public float ConstraintDampingRatio { get; set; } = 2f;
    [Export] public float BreakForce { get; set; }
    [Export] public float BreakTorque { get; set; }
}

/// <summary>A <c>Label2D</c> of a 1.x scene.</summary>
public sealed partial class Label2D : Node2D
{
    [Export] public string Text { get; set; } = "";
    [Export] public Font? Font { get; set; }
    [Export] public int FontSize { get; set; } = 16;
    [Export] public Color FontColor { get; set; } = new Color(1f, 1f, 1f, 1f);
    [Export] public int OutlineSize { get; set; }
    [Export] public Color OutlineColor { get; set; } = new Color(0f, 0f, 0f, 1f);
    [Export] public Color ShadowColor { get; set; } = new Color(1f, 1f, 1f, 0f);
    [Export] public Vector2 ShadowOffset { get; set; } = new Vector2(1f, 1f);
    [Export] public int ShadowOutlineSize { get; set; }
    [Export] public HorizontalAlignment HorizontalAlignment { get; set; }
    [Export] public VerticalAlignment VerticalAlignment { get; set; }
    [Export] public AutowrapMode Autowrap { get; set; }
    [Export] public float Width { get; set; }
    [Export] public float Height { get; set; }
    [Export] public float LineSpacing { get; set; } = 3f;
}

/// <summary>A <c>Marker2D</c> of a 1.x scene.</summary>
public sealed partial class Marker2D : Node2D
{
    [Export] public float GizmoExtents { get; set; } = 10f;
}

/// <summary>A <c>NavigationGrid2D</c> of a 1.x scene.</summary>
public sealed partial class NavigationGrid2D : Node2D
{
    [Export] public Rect2I Region { get; set; } = new Rect2I(0, 0, 32, 32);
    [Export] public Vector2 CellSize { get; set; } = new Vector2(32f, 32f);
    [Export] public GridDiagonalMode DiagonalMode { get; set; } = GridDiagonalMode.OnlyIfNoObstacles;
    [Export] public GridHeuristic Heuristic { get; set; } = GridHeuristic.Octile;
    [Export] public bool JumpingEnabled { get; set; }
    [Export] public uint NavigationLayers { get; set; } = 1u;
    [Export] public NavigationGridSource Source { get; set; } = NavigationGridSource.Physics;
    [Export] public uint BakeCollisionMask { get; set; } = 1u;
    [Export] public float AgentRadius { get; set; }
    [Export] public NodePath TileMapLayerPath { get; set; }
    [Export] public int TilePhysicsLayer { get; set; }
    [Export] public string SolidDataLayer { get; set; } = "solid";
    [Export] public string WeightDataLayer { get; set; } = "";
    [Export] public bool BakeOnReady { get; set; }
    [Export] public NavigationGridData? Data { get; set; }
}

/// <summary>A <c>NavigationLink2D</c> of a 1.x scene.</summary>
public sealed partial class NavigationLink2D : Node2D
{
    [Export] public bool Enabled { get; set; } = true;
    [Export] public bool Bidirectional { get; set; } = true;
    [Export] public uint NavigationLayers { get; set; } = 1u;
    [Export] public Vector2 StartPosition { get; set; }
    [Export] public Vector2 EndPosition { get; set; } = new Vector2(0f, 100f);
    [Export] public float EnterCost { get; set; }
    [Export] public float TravelCost { get; set; } = 1f;
}

/// <summary>A <c>NavigationObstacle2D</c> of a 1.x scene.</summary>
public sealed partial class NavigationObstacle2D : Node2D
{
    [Export] public float Radius { get; set; }
    [Export] public Vector2[] Vertices { get; set; } = [];
    [Export] public Vector2 Velocity { get; set; }
    [Export] public bool AvoidanceEnabled { get; set; } = true;
    [Export] public uint AvoidanceLayers { get; set; } = 1u;
    [Export] public bool AffectNavigationMesh { get; set; }
}

/// <summary>A <c>NavigationRegion2D</c> of a 1.x scene.</summary>
public sealed partial class NavigationRegion2D : Node2D
{
    [Export] public NavigationPolygon? NavigationPolygon { get; set; }
    [Export] public bool Enabled { get; set; } = true;
    [Export] public uint NavigationLayers { get; set; } = 1u;
    [Export] public float EnterCost { get; set; }
    [Export] public float TravelCost { get; set; } = 1f;
    [Export] public bool UseEdgeConnections { get; set; } = true;
}

/// <summary>A <c>Path2D</c> of a 1.x scene.</summary>
public sealed partial class Path2D : Node2D
{
    [Export] public Curve2D? Curve { get; set; }
    [Export] public System.Drawing.Color DebugColor { get; set; } = System.Drawing.Color.FromArgb(255, 97, 166, 250);
}

/// <summary>A <c>PathFollow2D</c> of a 1.x scene.</summary>
public sealed partial class PathFollow2D : Node2D
{
    [Export] public float Progress { get; set; }
    [Export] public float HOffset { get; set; }
    [Export] public float VOffset { get; set; }
    [Export] public bool Rotates { get; set; } = true;
    [Export] public bool CubicInterp { get; set; } = true;
    [Export] public bool Loop { get; set; } = true;
    [Export] public float Speed { get; set; }
    [Export] public bool PingPong { get; set; }
    [Export] public PathProcessCallback ProcessCallback { get; set; }
}

/// <summary>A <c>PointLight2D</c> of a 1.x scene.</summary>
public sealed partial class PointLight2D : Node2D
{
    [Export] public bool Enabled { get; set; } = true;
    [Export] public Texture2D? Texture { get; set; }
    [Export] public float TextureScale { get; set; } = 1f;
    [Export] public Vector2 Offset { get; set; }
    [Export] public Vector4 Color { get; set; } = new Vector4(1f, 1f, 1f, 1f);
    [Export] public float Energy { get; set; } = 1f;
    [Export] public Light2DBlendMode BlendMode { get; set; }
    [Export] public uint RangeItemCullMask { get; set; } = 1u;
    [Export] public int RangeZMin { get; set; } = -1024;
    [Export] public int RangeZMax { get; set; } = 1024;
    [Export] public bool ShadowEnabled { get; set; }
}

/// <summary>A <c>Polygon2D</c> of a 1.x scene.</summary>
public sealed partial class Polygon2D : Node2D
{
    [Export] public Vector2[] Polygon { get; set; } = [];
    [Export] public Vector2[] UV { get; set; } = [];
    [Export] public Color Color { get; set; } = new Color(1f, 1f, 1f, 1f);
    [Export] public Color[] VertexColors { get; set; } = [];
    [Export] public Vector2 Offset { get; set; }
    [Export] public Texture2D? Texture { get; set; }
    [Export] public Vector2 TextureOffset { get; set; }
    [Export] public Vector2 TextureScale { get; set; } = new Vector2(1f, 1f);
    [Export] public float TextureRotation { get; set; }
    [Export] public int[][] Polygons { get; set; } = [];
    [Export] public int InternalVertexCount { get; set; }
    [Export] public NodePath Skeleton { get; set; }
    [Export] public NodePath[] BonePaths { get; set; } = [];
    [Export] public float[][] BoneWeights { get; set; } = [];
}

/// <summary>A <c>RemoteTransform2D</c> of a 1.x scene.</summary>
public sealed partial class RemoteTransform2D : Node2D
{
    [Export] public NodePath RemotePath { get; set; }
    [Export] public bool UseGlobalCoordinates { get; set; } = true;
    [Export] public bool UpdatePosition { get; set; } = true;
    [Export] public bool UpdateRotation { get; set; } = true;
    [Export] public bool UpdateScale { get; set; } = true;
}

/// <summary>A <c>Skeleton2D</c> of a 1.x scene.</summary>
public sealed partial class Skeleton2D : Node2D
{
}

/// <summary>When a <see cref="SpineSprite"/> of a 1.x scene went on.</summary>
public enum SpineSpriteUpdateMode : byte
{
    Process,
    Physics,
    Manual,
}

/// <summary>A <c>SpineSprite</c> of a 1.x scene.</summary>
public sealed partial class SpineSprite : Node2D
{
    [Export] public SpineSkeletonDataResource? SkeletonDataRes { get; set; }
    [Export] public SpineSpriteUpdateMode UpdateMode { get; set; }
    [Export] public float TimeScale { get; set; } = 1f;
}

/// <summary>A <c>Sprite2D</c> of a 1.x scene.</summary>
public sealed partial class Sprite2D : Node2D
{
    [Export] public Texture2D? Texture { get; set; }
    [Export] public bool Centered { get; set; } = true;
    [Export] public Vector2 Offset { get; set; }
    [Export] public bool FlipH { get; set; }
    [Export] public bool FlipV { get; set; }
    [Export] public bool RegionEnabled { get; set; }
    [Export] public Rect2 RegionRect { get; set; }
    [Export] public bool RegionFilterClipEnabled { get; set; }
    [Export] public int Hframes { get; set; } = 1;
    [Export] public int Vframes { get; set; } = 1;
    [Export] public int Frame { get; set; }
}

/// <summary>An <c>Area2D</c> of a 1.x scene.</summary>
public sealed partial class Area2D : CollisionObject2D
{
    [Export] public bool Monitoring { get; set; } = true;
    [Export] public bool Monitorable { get; set; } = true;
}

/// <summary>A <c>DampedSpringJoint2D</c> of a 1.x scene.</summary>
public sealed partial class DampedSpringJoint2D : Joint2D
{
    [Export] public float Length { get; set; } = 50f;
    [Export] public float RestLength { get; set; }
    [Export] public float SpringHertz { get; set; } = 1f;
    [Export] public float SpringDampingRatio { get; set; } = 0.1f;
}

/// <summary>A <c>GrooveJoint2D</c> of a 1.x scene.</summary>
public sealed partial class GrooveJoint2D : Joint2D
{
    [Export] public float Length { get; set; } = 50f;
    [Export] public float InitialOffset { get; set; } = 25f;
}

/// <summary>A <c>MotorJoint2D</c> of a 1.x scene.</summary>
public sealed partial class MotorJoint2D : Joint2D
{
    [Export] public Vector2 LinearOffset { get; set; }
    [Export] public float AngularOffset { get; set; }
    [Export] public float LinearHertz { get; set; } = 4f;
    [Export] public float LinearDampingRatio { get; set; } = 1f;
    [Export] public float MaxSpringForce { get; set; } = 10000f;
    [Export] public float AngularHertz { get; set; } = 4f;
    [Export] public float AngularDampingRatio { get; set; } = 1f;
    [Export] public float MaxSpringTorque { get; set; } = 1000000f;
    [Export] public Vector2 LinearVelocity { get; set; }
    [Export] public float AngularVelocity { get; set; }
    [Export] public float MaxVelocityForce { get; set; }
    [Export] public float MaxVelocityTorque { get; set; }
}

/// <summary>A <c>PhysicsBody2D</c> of a 1.x scene.</summary>
public abstract partial class PhysicsBody2D : CollisionObject2D
{
}

/// <summary>A <c>PinJoint2D</c> of a 1.x scene.</summary>
public sealed partial class PinJoint2D : Joint2D
{
    [Export] public bool AngularLimitEnabled { get; set; }
    [Export] public float AngularLimitLower { get; set; }
    [Export] public float AngularLimitUpper { get; set; }
    [Export] public bool MotorEnabled { get; set; }
    [Export] public float MotorTargetVelocity { get; set; }
    [Export] public float MotorMaxTorque { get; set; } = 1000000f;
    [Export] public bool SpringEnabled { get; set; }
    [Export] public float SpringHertz { get; set; } = 2f;
    [Export] public float SpringDampingRatio { get; set; } = 0.5f;
    [Export] public float SpringTargetAngle { get; set; }
}

/// <summary>A <c>SliderJoint2D</c> of a 1.x scene.</summary>
public sealed partial class SliderJoint2D : Joint2D
{
    [Export] public bool UseLimit { get; set; }
    [Export] public float LowerTranslation { get; set; } = -50f;
    [Export] public float UpperTranslation { get; set; } = 50f;
    [Export] public bool MotorEnabled { get; set; }
    [Export] public float MotorTargetVelocity { get; set; }
    [Export] public float MotorMaxForce { get; set; } = 100000f;
    [Export] public bool SpringEnabled { get; set; }
    [Export] public float SpringHertz { get; set; } = 2f;
    [Export] public float SpringDampingRatio { get; set; } = 0.5f;
    [Export] public float SpringTargetTranslation { get; set; }
}

/// <summary>A <c>WeldJoint2D</c> of a 1.x scene.</summary>
public sealed partial class WeldJoint2D : Joint2D
{
    [Export] public float LinearHertz { get; set; }
    [Export] public float AngularHertz { get; set; }
    [Export] public float LinearDampingRatio { get; set; } = 1f;
    [Export] public float AngularDampingRatio { get; set; } = 1f;
}

/// <summary>A <c>WheelJoint2D</c> of a 1.x scene.</summary>
public sealed partial class WheelJoint2D : Joint2D
{
    [Export] public bool SpringEnabled { get; set; } = true;
    [Export] public float SpringHertz { get; set; } = 1f;
    [Export] public float SpringDampingRatio { get; set; } = 0.7f;
    [Export] public bool UseLimit { get; set; }
    [Export] public float LowerTranslation { get; set; } = -10f;
    [Export] public float UpperTranslation { get; set; } = 10f;
    [Export] public bool MotorEnabled { get; set; }
    [Export] public float MotorTargetVelocity { get; set; }
    [Export] public float MotorMaxTorque { get; set; } = 1000000f;
}

/// <summary>A <c>CharacterBody2D</c> of a 1.x scene.</summary>
public sealed partial class CharacterBody2D : PhysicsBody2D
{
    [Export] public CharacterMotionMode2D MotionMode { get; set; }
    [Export] public float WallMinSlideAngleDegrees { get; set; } = 15f;
    [Export] public Vector2 Velocity { get; set; }
    [Export] public Vector2 UpDirection { get; set; } = new Vector2(-0f, -1f);
    [Export] public float FloorMaxAngleDegrees { get; set; } = 45f;
    [Export] public float FloorSnapLength { get; set; } = 1f;
    [Export] public bool FloorStopOnSlope { get; set; } = true;
    [Export] public int MaxSlides { get; set; } = 4;
    [Export] public float SafeMargin { get; set; } = 1f;
    [Export] public PlatformOnLeave PlatformOnLeave { get; set; }
    [Export] public uint PlatformFloorLayers { get; set; } = 4294967295u;
}

/// <summary>A <c>RigidBody2D</c> of a 1.x scene.</summary>
public sealed partial class RigidBody2D : PhysicsBody2D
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
    [Export] public Vector2 LinearVelocity { get; set; }
    [Export] public float AngularVelocity { get; set; }
}

/// <summary>A <c>StaticBody2D</c> of a 1.x scene.</summary>
public partial class StaticBody2D : PhysicsBody2D
{
    [Export] public PhysicsMaterial? PhysicsMaterial { get; set; }
}

/// <summary>An <c>AnimatableBody2D</c> of a 1.x scene.</summary>
public sealed partial class AnimatableBody2D : StaticBody2D
{
}
