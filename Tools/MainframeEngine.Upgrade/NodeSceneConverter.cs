using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.Upgrade;

/// <summary>
/// Turns a scene of nodes into a scene of entities (<c>mfe scene upgrade</c>, docs/assets/entity-scenes.md#from-nodes). Every node type has an entry
/// that says what its entity gets; whatever has no place in a component is a problem with the node's path, never left out in silence.
/// A game adds its own node types with <see cref="Add{TNode}"/>.
/// </summary>
public static class NodeSceneConverter
{
    private sealed record Entry(string[] Carried, Action<NodeConversion, Node> Convert);

    private static readonly Dictionary<Type, Entry> s_entries = [];
    private static readonly string[] s_place = ["Position", "RotationDegrees", "Scale", "SkewDegrees", "Visible"];
    private static readonly string[] s_canvas = // which what is drawn takes from the nodes above it
        ["Modulate", "SelfModulate", "ZIndex", "ZAsRelative", "YSortEnabled", "ShowBehindParent", "Material", "UseParentMaterial", "LightMask", "TextureFilter", "TextureRepeat", "ClipChildren"];
    private static readonly string[] s_range = ["VisibilityRangeBegin", "VisibilityRangeEnd", "VisibilityRangeBeginMargin", "VisibilityRangeEndMargin", "VisibilityRangeFadeMode"];
    private static readonly string[] s_light = ["Color", "Energy", "CastsShadows", "ShadowResolution", "ShadowBias", "ShadowNormalBias", "ShadowOpacity"];
    private static readonly string[] s_layers = ["CollisionLayer", "CollisionMask"];
    private static readonly string[] s_body = [.. s_layers, "PhysicsMaterial"];
    private static readonly string[] s_rigid = [.. s_body, "Freeze", "FreezeMode", "Mass", "GravityScale", "LinearDamp", "AngularDamp", "Ccd", "CanSleep", "ContactMonitor", "AxisLocks", "LinearVelocity", "AngularVelocity"];
    private static readonly string[] s_character =
        [.. s_layers, "Velocity", "UpDirection", "FloorMaxAngleDegrees", "FloorSnapLength", "FloorStopOnSlope", "MaxSlides", "SafeMargin", "PlatformOnLeave", "PlatformFloorLayers"];
    private static readonly string[] s_sound = ["Stream", "Bus", "VolumeDb", "PitchScale", "Autoplay", "Loop", "Priority", "MaxDistance", "PanningStrength", "ProcessMode"];

    private static readonly string[] s_document = ["Source", "Visible", "Modal", "AutoFocus"];

    static NodeSceneConverter()
    {
        Add<Node>(static (_, _) => { });
        Add<Node3D>(static (_, _) => { });
        Add<Node2D>(static (_, _) => { });
        Add<Marker3D>(static (_, _) => { }, "GizmoExtents"); // a name and a place
        Add<Marker2D>(static (_, _) => { }, "GizmoExtents");
        Add<Grid3D>(static (to, node) => to.Entity(ReferenceGrid.From(node) with { Visible = to.Visible }), "GridSize", "Style");
        Add<MeshInstance3D>(
            static (to, node) =>
            {
                if (node.Mesh is null)
                    return;
                to.Entity(MeshInstance.From(node) with { Visible = to.Visible });
                if (node.VisibilityRangeBegin > 0f || node.VisibilityRangeEnd > 0f)
                    to.Entity(VisibilityRange.From(node));
                if (node.Bones is { } skeleton)
                    to.Skinned(skeleton, Handle(node.Skin));
            },
            ["Skeleton", "Skin", "Mesh", "MaterialOverride", "MaterialOverlay", "LodBias", "ShadowCasterLod", "CastShadows", "GIMode", .. s_range]);
        Add<Sprite3D>(
            static (to, node) =>
            {
                if (node.Texture is null)
                    return;
                to.Sprite(node);
                if (node.Billboard != BillboardMode.Disabled)
                    to.Entity(new FacesCamera(node.Billboard));
                if (node.VisibilityRangeBegin > 0f || node.VisibilityRangeEnd > 0f)
                    to.Entity(VisibilityRange.From(node));
            },
            ["Texture", "PixelSize", "Modulate", "Shaded", "DoubleSided", "AlphaCut", "Offset", "Billboard", "FlipH", "FlipV",
                "MaterialOverride", "MaterialOverlay", "LodBias", "ShadowCasterLod", "CastShadows", "GIMode", .. s_range]);
        Add<Terrain3D>(
            static (to, node) =>
            {
                if (node.Data is not null)
                    to.Entity(Terrain.From(node) with { Visible = to.Visible });
            },
            "Data", "Material", "WaterMaterial", "LodBias", "MacroTextureEnabled", "MacroTextureResolution");
        Add<River3D>(
            static (to, node) =>
            {
                if (node.Curve is not null)
                    to.Entity(River.From(node) with { Visible = to.Visible });
            },
            "Curve", "Material", "FallMaterial", "SprayMaterial", "CarveId", "SectionLength", "CrossSegments", "UvLength", "EnforceDownhill", "MinSpeed", "MaxSpeed", "SpeedPerSqrtSlope",
            "SlopeWindow", "FallSlope", "FallMinHeight", "Spray", "BankWidth", "ShoreLift", "TerrainPath");
        Add<Ocean3D>(
            static (to, node) => to.Entity(Ocean.From(node) with { Visible = to.Visible }), "Material", "BaseSpacing", "PatchQuads", "Extent", "FallbackDepth", "LodBias");
        Add<SprayCards3D>(
            static (to, node) => to.Entity(SprayCards.From(node) with { Visible = to.Visible }), "Material", "Extents", "Count", "CardSize", "Drift", "Seed");
        Add<Tree3D>(
            static (to, node) => to.Entity(TreeInstance.From(node) with { Visible = to.Visible }), "Options", "Preset", "Seed", "Style", "BakedMesh", "BarkMaterial", "LeafMaterial",
            "CastShadows", "Collision", "Lod1Distance", "Lod2Distance", "MaxDistance");
        Add<TreeScatter>(
            static (to, node) => to.Entity(Forest.From(node) with { Visible = to.Visible }), "Species", "PlacementData", "ChunkSize", "Lod1Distance", "Lod2Distance", "MaxDistance",
            "ImpostorDistance", "ImpostorShadowDensity", "ImpostorFrames", "ImpostorResolution", "LodSelection", "LodFadeMargin", "InstanceValueJitter", "InstanceHueJitter",
            "CastShadows", "ShadowMaxLod", "ShadowCoarseLod", "Collision", "CollisionLayer", "CollisionMask");
        Add<MultiMeshInstance3D>(
            static (to, node) =>
            {
                if (node.Multimesh is null)
                    return;
                to.Entity(MultiMeshInstance.From(node) with { Visible = to.Visible });
                if (node.VisibilityRangeBegin > 0f || node.VisibilityRangeEnd > 0f)
                    to.Entity(VisibilityRange.From(node));
            },
            ["Multimesh", "MaterialOverride", "MaterialOverlay", "LodBias", "ShadowCasterLod", "CastShadows", "GIMode", .. s_range]);
        Add<Skeleton3D>(static (to, node) => to.Entity(new Skeleton(ResourceHandle.Of(Rig.From(node)))), "BoneNames", "BoneParents", "BoneRests");
        Add<AnimationPlayer>(
            static (to, node) => to.Animator(node),
            "Libraries", "RootNode", "Autoplay", "CallbackModeProcess", "PlaybackDefaultBlendTime", "CallbackModeMethod", "SpeedScale", "RootMotionTrack", "RootMotionBone", "RootMotionVertical");
        Add<TwoBoneIk3D>(static (to, node) => to.Ik(node), "Target", "Pole", "Influence", "UseTargetRotation", "RootBone", "MiddleBone", "EndBone");
        Add<ProceduralLocomotion3D>(
            static (to, node) => to.Walk(node),
            "Body", "Skeleton", "Style", "Styles", "AutoGait", "DriveBody", "Enabled", "Weight", "WriteMask", "BlendTime", "HurtLeg", "Mass", "Simulator", "ReactionTime",
            "JointsRoot", "LegEndOffset", "Hips", "Spine", "Chest", "Head", "LeftUpperLeg", "LeftLowerLeg", "LeftFoot", "RightUpperLeg", "RightLowerLeg", "RightFoot",
            "LeftUpperArm", "LeftLowerArm", "RightUpperArm", "RightLowerArm", "LookAtWeight", "UseJobs", "FullDetailDistance", "ReducedDetailDistance", "FarDetailDistance",
            "Database", "MatchingStyle", "SearchInterval", "SwitchMargin", "MatchLegs", "MatchLegsStrength");
        Add<BoneAttachment3D>(static (to, node) => to.Entity(new BoneAttachment(node.BoneName)), "BoneName");
        Add<UiLayer>(static (_, _) => { }, "Layer", "Visible", "ScaleMode", "ReferenceResolution"); // which its documents take
        Add<UiDocument>(static (to, node) => ToPage(to, node), s_document);
        Add<UiPanel3D>(
            static (to, node) =>
            {
                if (node.Children is not [UiDocument document])
                {
                    to.Problem("a panel of an entity has one document; make it the only child");
                    return;
                }

                if (node.InputMode == PanelInputMode.Manual)
                    to.Problem("has a pointer that code moves (InputMode Manual), which panels of entities do not");
                to.Entity(UiPanel.From(node));
                to.Entity(new UiPage(document.Source) { Visible = document.Visible, AutoFocus = document.AutoFocus });
                if (node.Mesh is not null || node.MaterialOverride is not null || !node.CastShadows || !to.Visible)
                    to.Entity(new MeshInstance(Handle(node.Mesh), Handle(node.MaterialOverride)) { CastsShadows = node.CastShadows, Visible = to.Visible });
                if (node.VisibilityRangeBegin > 0f || node.VisibilityRangeEnd > 0f)
                    to.Entity(VisibilityRange.From(node));
            },
            [
                "Resolution", "DpScale", "PixelSize", "Mesh", "Background", "Transparent", "Shaded", "Brightness", "IgnoreExposure", "UpdateMode", "MaxUpdateDistance", "InputMode",
                "MaxInteractDistance", "RequireLineOfSight", "ClickAction", "MaterialOverride", "CastShadows", .. s_range,
            ]);
        Add<UiMarkerHost>(
            static (to, node) =>
            {
                if (!node.Camera.IsEmpty)
                    to.Problem("has a Camera of its own; markers of entities are seen by the camera of the view");
                if (!ToPage(to, node))
                    return;
                to.Entity(new MarkerBoard
                {
                    SortByDistance = node.SortByDistance,
                    OcclusionRaysPerFrame = node.OcclusionRaysPerFrame,
                    OcclusionFadeSeconds = node.OcclusionFadeSeconds,
                    ContentRefreshSeconds = node.ContentRefreshSeconds,
                });
            },
            [.. s_document, "Camera", "SortByDistance", "OcclusionRaysPerFrame", "OcclusionFadeSeconds", "ContentRefreshSeconds"]);
        Add<UiMarker3D>(
            static (to, node) =>
            {
                if (!node.TargetDocument.IsEmpty && node.TargetElementId.Length > 0)
                    to.Problem("moves an element (TargetElementId), which markers of entities do not");
                to.Entity(new UiMarker(node.Text, ResourceHandle.Of(MarkerStyle.From(node))) { Subtext = node.Subtext, Icon = node.Icon, Value = node.Value, Offset = node.WorldOffset, Visible = to.Visible });
            },
            "Kind", "Text", "Subtext", "Value", "Icon", "WorldOffset", "ScreenOffset", "MaxDistance", "FadeDistance", "ScaleWithDistance", "ReferenceDistance", "MinScale", "Offscreen", "EdgeMargin",
            "Occlusion", "OcclusionMask", "Host", "TargetDocument", "TargetElementId");
        Add<Camera3D>(
            static (to, node) => to.Entity(CameraView.From(node) with { Priority = node.Current ? 1 : 0 }),
            "Current", "Fov", "Near", "Far", "Attributes", "ShadowQualityLimit");
        Add<WorldEnvironment>(static (to, node) => to.Environment(node.Settings), "*");
        Add<OmniLight3D>(static (to, node) => to.Shown(OmniLightSource.From(node)), [.. s_light, "Range"]);
        Add<SpotLight3D>(static (to, node) => to.Shown(SpotLightSource.From(node)), [.. s_light, "Range", "InnerConeAngle", "OuterConeAngle"]);
        Add<DirectionalLight3D>(
            static (to, node) => to.Shown(DirectionalLightSource.From(node)),
            [
                .. s_light, "ShadowCascades", "ShadowSplitLambda", "ShadowMaxDistance", "ShadowCascadeBlend", "ShadowCacheMode", "ShadowCoarseCascades", "LightAngularDistance",
                "ContactShadows", "ContactShadowLength", "FarShadowEnabled", "FarShadowDistance",
            ]);
        Add<ReflectionProbe3D>(static (to, node) => to.Shown(ReflectionProbe.From(node)), "Extents", "BoxProjection", "BlendDistance", "Intensity", "UpdateMode",
            "DayNightCycle");
        Add<LightProbeVolume>(
            static (to, node) => to.Probes(node),
            "Size", "Layout", "ProbeSpacing", "LayerHeights", "Terrain", "RaysPerProbe", "Bounces", "Energy", "SkyOcclusion", "OcclusionTint", "Data", "Relight", "RelightRays",
            "RelightProbesPerFrame", "DayNightCycle", "BakeWhenStale", "RebakeProbesPerFrame");
        Add<DayNightCycle>(
            static (to, node) => to.Day(node),
            "TimeOfDay", "DayLengthSeconds", "Latitude", "DayOfYear", "NorthDegrees", "SunStepDegrees", "SunIlluminance", "MoonEnergy", "MoonColor", "NightAmbientFloor");
        Add<Decal>(
            static (to, node) =>
            {
                var tint = node.Modulate;
                to.Shown(new DecalProjector(ResourceHandle.Of(DecalSettings.From(node)))
                {
                    Size = node.Size,
                    Modulate = new Color(tint.R / 255f, tint.G / 255f, tint.B / 255f, tint.A / 255f),
                });
            },
            "Size", "TextureAlbedo", "TextureNormal", "TextureOrm", "TextureEmission", "EmissionEnergy", "Modulate", "AlbedoMix", "NormalFade", "UpperFade", "LowerFade", "DistanceFadeEnabled",
            "DistanceFadeBegin", "DistanceFadeLength");
        Add<Label3D>(
            static (to, node) =>
            {
                if (node.Shaded)
                    to.Problem("is lit (Shaded), which text of an entity is not");
                if (node.AlphaCut == SpriteAlphaCut.Discard && node.CastShadows)
                    to.Problem("casts shadows (AlphaCut, CastShadows), which text of an entity does not");
                var color = node.Modulate;
                to.Entity(new TextLabel(node.Text, ResourceHandle.Of(LabelStyle.From(node))) { Color = new Color(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f), Visible = to.Visible });
                if (node.VisibilityRangeBegin > 0f || node.VisibilityRangeEnd > 0f)
                    to.Entity(VisibilityRange.From(node));
            },
            [
                "Text", "Font", "FontSize", "PixelSize", "Modulate", "OutlineSize", "OutlineModulate", "HorizontalAlignment", "VerticalAlignment", "Width", "Autowrap", "LineSpacing", "Uppercase",
                "FixedSize", "AlphaCut", "TextRenderPriority", "Offset", "Billboard", "NoDepthTest", "Shaded", "DoubleSided", "OutlineRenderPriority", "IgnoreExposure", "CastShadows", .. s_range,
            ]);
        Add<SpineNode>(
            static (to, node) =>
            {
                var clip = node.Animation;
                if (clip.Length == 0) // a node plays the first one
                {
                    clip = node.Folder.Length == 0 ? "" : SpineExport.Load(node.Folder).Data?.Animations.Items.FirstOrDefault()?.Name ?? "";
                    if (clip.Length == 0)
                        to.Problem("has no Animation, and its first one is not known");
                }

                to.Entity(new SpineFigure(ResourceHandle.Of(SpineModel.From(node)), clip) { Visible = to.Visible });
            },
            "Folder", "Animation", "SpineScale", "ZSpacing", "UpdateType", "ShadowAlphaThreshold", "Billboard", "CastShadows");
        Add<SpineSprite>(
            static (to, node) =>
            {
                if (node.SkeletonDataRes is null)
                    return;
                if (node.UpdateMode != SpineSpriteUpdateMode.Process)
                    to.Problem("goes on with the physics or by code (UpdateMode), which a SpineFigure does not; let it go on each frame, or set its Paused and Seek");
                to.Drawn(new SpineFigure(ResourceHandle.Of(SpineModel.From(node))) { Speed = node.TimeScale, Color = to.Modulate, Visible = to.Visible });
            },
            "SkeletonDataRes", "UpdateMode", "TimeScale");
        Add<GpuParticles3D>(
            static (to, node) => to.Shown(new ParticleEmitter3D(ResourceHandle.Of(ParticleEffect3D.From(node)))
            {
                Emitting = node.Emitting,
                SpeedScale = node.SpeedScale,
                AmountRatio = node.AmountRatio,
                Seed = node.UseFixedSeed ? node.Seed : 0u,
            }),
            "ProcessMaterial", "SimulationTarget", "DrawPass1", "MaterialOverride", "DrawOrder", "Amount", "AmountRatio", "Lifetime", "OneShot", "Preprocess", "SpeedScale", "Explosiveness", "Randomness",
            "FixedFps", "Interpolate", "UseFixedSeed", "Seed", "LocalCoords", "VisibilityAabb", "Emitting");
        Add<AudioPlayer>(
            static (to, node) => to.Entity(new AudioEmitter(Handle(node.Stream))
            {
                Bus = node.Bus,
                Playing = node.Autoplay,
                Loop = node.Loop,
                VolumeDb = node.VolumeDb,
                PitchScale = node.PitchScale,
                Priority = node.Priority,
                PlaysWhilePaused = PlaysWhilePaused(to, node),
            }),
            "Stream", "Bus", "VolumeDb", "PitchScale", "Autoplay", "Loop", "Priority", "ProcessMode");
        Add<AudioPlayer3D>(
            static (to, node) =>
            {
                if (node.AttenuationModel == AttenuationKind.Custom)
                    to.Problem("fades by a curve of its own (CustomAttenuationCurve), which sounds of entities do not; choose another AttenuationModel");
                to.Entity(new AudioEmitter3D(Handle(node.Stream))
                {
                    Bus = node.Bus,
                    Playing = node.Autoplay,
                    Loop = node.Loop,
                    VolumeDb = node.VolumeDb,
                    PitchScale = node.PitchScale,
                    Priority = node.Priority,
                    AttenuationModel = node.AttenuationModel switch
                    {
                        AttenuationKind.Disabled => AttenuationModel.Disabled,
                        AttenuationKind.Inverse => AttenuationModel.Inverse,
                        AttenuationKind.InverseSquare => AttenuationModel.InverseSquare,
                        AttenuationKind.Logarithmic => AttenuationModel.Logarithmic,
                        AttenuationKind.Exponential => AttenuationModel.Exponential,
                        _ => AttenuationModel.Linear,
                    },
                    UnitSize = node.UnitSize,
                    MaxDistance = node.MaxDistance,
                    RolloffFactor = node.RolloffFactor,
                    LowPassAtMaxDistance = node.LowPassAtMaxDistance,
                    PanningStrength = node.PanningStrength,
                    DopplerTracking = node.DopplerTracking,
                    PlaysWhilePaused = PlaysWhilePaused(to, node),
                });
            },
            [.. s_sound, "AttenuationModel", "CustomAttenuationCurve", "UnitSize", "RolloffFactor", "LowPassAtMaxDistance", "DopplerTracking"]);
        Add<AudioPlayer2D>(
            static (to, node) => to.Entity(new AudioEmitter2D(Handle(node.Stream))
            {
                Bus = node.Bus,
                Playing = node.Autoplay,
                Loop = node.Loop,
                VolumeDb = node.VolumeDb,
                PitchScale = node.PitchScale,
                Priority = node.Priority,
                MaxDistance = node.MaxDistance,
                Attenuation = node.Attenuation,
                PanningStrength = node.PanningStrength,
                PlaysWhilePaused = PlaysWhilePaused(to, node),
            }),
            [.. s_sound, "Attenuation"]);
        Add<AudioListener3D>(static (to, node) => to.Entity(new AudioListener { Enabled = node.Current }), "Current");
        Add<AdaptiveMusicPlayer>(
            static (to, node) => to.Entity(new MusicPlayer(Handle(node.Music))
            {
                Bus = node.Bus,
                VolumeDb = node.VolumeDb,
                Playing = node.Autoplay,
                StartSection = node.StartSection,
                ScheduleAhead = node.ScheduleAhead,
                PlaysWhilePaused = PlaysWhilePaused(to, node),
            }),
            "Music", "Bus", "VolumeDb", "Autoplay", "StartSection", "ScheduleAhead", "ProcessMode");
        Add<CanvasLayer>(static (_, _) => { }, "Layer", "Visible", "Offset", "RotationDegrees", "Scale"); // which what is on it takes
        Add<Sprite2D>(
            static (to, node) => to.Drawn(Sprite.From(node) with { Color = to.Modulate, Visible = to.Visible }),
            "Texture", "Centered", "Offset", "FlipH", "FlipV", "RegionEnabled", "RegionRect", "RegionFilterClipEnabled", "Hframes", "Vframes", "Frame");
        Add<CanvasGroup>(static (to, node) => to.Drawn(new SpriteGroup { Color = to.Modulate, Margin = node.FitMargin, Visible = to.Visible }), "FitMargin", "ClearMargin");
        Add<AnimatedSprite2D>(
            static (to, node) =>
            {
                to.Drawn(new Sprite { Offset = node.Offset, Centered = node.Centered, FlipH = node.FlipH, FlipV = node.FlipV, Color = to.Modulate, Visible = to.Visible });
                to.Entity(new SpriteAnimator(Handle(node.SpriteFrames), node.Autoplay.Length > 0 ? node.Autoplay : node.Animation)
                {
                    Speed = node.SpeedScale,
                    Paused = node.Autoplay.Length == 0,
                    Frame = node.Frame,
                    Progress = node.FrameProgress,
                });
            },
            "SpriteFrames", "Animation", "Autoplay", "Frame", "FrameProgress", "SpeedScale", "Centered", "Offset", "FlipH", "FlipV");
        Add<Label2D>(
            static (to, node) =>
            {
                // Without a font a node draws nothing.
                var visible = to.Visible && node.Font is not null;
                var color = (Vector4)node.FontColor * (Vector4)to.Modulate;
                if (color.W != to.Modulate.A || (Vector4)to.Modulate is not { X: 1f, Y: 1f, Z: 1f } && (node.OutlineSize > 0 || node.ShadowColor.A > 0f))
                    to.Problem("has a colour that its outline and its shadow do not share (FontColor's alpha, Modulate); give them the colours they are to have");
                to.Drawn(new TextLabel(node.Text, ResourceHandle.Of(LabelStyle.From(node))) { Color = Sprite.Mix(color), Visible = visible });
            },
            "Text", "Font", "FontSize", "FontColor", "OutlineSize", "OutlineColor", "ShadowColor", "ShadowOffset", "ShadowOutlineSize", "HorizontalAlignment", "VerticalAlignment", "Autowrap", "Width",
            "Height", "LineSpacing");
        Add<Polygon2D>(
            static (to, node) =>
            {
                var polygon = PolygonDrawing.From(node);
                if (!node.Skeleton.IsEmpty && node is { BonePaths.Length: > 0, BoneWeights.Length: > 0 })
                {
                    if (node.GetNodeOrNull(node.Skeleton) is Skeleton2D skeleton)
                    {
                        polygon.BoneWeights = WeightsOf(node, skeleton);
                        to.Bent(skeleton);
                    }
                    else
                    {
                        to.Problem($"its skeleton '{node.Skeleton}' is not in the scene");
                    }
                }

                to.Drawn(new Drawing(ResourceHandle.Of<CanvasDrawing>(polygon)) { Color = to.Modulate, Visible = to.Visible });
            },
            "Skeleton", "BonePaths", "BoneWeights", "Polygon", "UV", "Color", "VertexColors", "Offset", "Texture", "TextureOffset", "TextureScale", "TextureRotation", "Polygons", "InternalVertexCount");
        Add<Skeleton2D>(static (_, _) => { });
        Add<Bone2D>(
            static (to, node) =>
            {
                Node? above = node.Parent;
                while (above is Bone2D)
                    above = above.Parent;
                if (above is Skeleton2D skeleton)
                    to.Entity(new CanvasBone(to.EntityOf(skeleton), skeleton.Bones.IndexOf(node), node.SkeletonRest));
                else
                    to.Problem("is under no skeleton");
            },
            "Rest", "AutocalculateLengthAndAngle", "Length", "BoneAngle");
        Add<TileMapLayer>(
            static (to, node) => to.Drawn(new TileLayer(ResourceHandle.Of(TileMap.From(node))) { Color = to.Modulate, Visible = node.Enabled && to.Visible, Collides = node.Enabled && node.CollisionEnabled }),
            "Enabled", "TileSet", "YSortOrigin", "XDrawOrderReversed", "RenderingQuadrantSize", "CollisionEnabled", "CollisionVisibilityMode", "TileMapData");
        Add<GpuParticles2D>(
            static (to, node) => to.Drawn(new ParticleEmitter2D(ResourceHandle.Of(ParticleEffect2D.From(node)))
            {
                Color = to.Modulate,
                Visible = to.Visible,
                Emitting = node.Emitting,
                AmountRatio = node.AmountRatio,
                Seed = ParticleEffect2D.SeedOf(node.Amount),
            }),
            "Texture", "ProcessMaterial", "SimulationTarget", "Amount", "Lifetime", "AmountRatio", "Preprocess", "LocalCoords", "OneShot", "Explosiveness", "VisibilityRect", "Emitting");
        Add<PointLight2D>(
            static (to, node) => to.Entity(CanvasLight.From(node) with { Layer = to.Layer, Enabled = node.Enabled && to.Visible }),
            "Enabled", "Texture", "TextureScale", "Offset", "Color", "Energy", "BlendMode", "RangeItemCullMask", "RangeZMin", "RangeZMax", "ShadowEnabled");
        Add<CanvasModulate>(
            static (to, node) =>
            {
                if (to.Layer != 0)
                    to.Problem("tints another layer than 0, which a CanvasProfile does not");
                if (to.Visible)
                    to.Canvas().Modulate = Sprite.Mix(node.Color);
            },
            "Color");
        Add<CanvasEnvironment>(static (to, node) => to.Canvas(CanvasProfile.From(node)), "*");
        Add<Camera2D>(
            static (to, node) => to.Entity(CameraView2D.From(node) with { Priority = node.Current ? 1 : 0, Enabled = node.Enabled || node.Current }),
            "Current", "Enabled", "AnchorMode", "IgnoreRotation", "ProcessCallback", "Zoom", "Offset", "LimitEnabled", "LimitLeft", "LimitTop", "LimitRight", "LimitBottom", "LimitSmoothed",
            "PositionSmoothingEnabled", "PositionSmoothingSpeed", "RotationSmoothingEnabled", "RotationSmoothingSpeed", "DragHorizontalEnabled", "DragVerticalEnabled", "DragLeftMargin",
            "DragTopMargin", "DragRightMargin", "DragBottomMargin", "Distance");
        Add<Timer>(
            static (to, node) =>
            {
                if (!node.Autostart)
                    to.Problem("a timer without Autostart is started by code; add a Countdown there");
                to.Entity(new Countdown { WaitTime = ComponentsOfNodes.AsWritten(node.WaitTime), OneShot = node.OneShot });
            },
            "WaitTime", "OneShot", "Autostart");
        AddPhysics3D();
        AddPhysics2D();
        AddJoints();
        AddNavigation();
        Add<Path3D>(static (_, _) => { }, "Curve", "DebugColor");
        Add<Path2D>(static (_, _) => { }, "Curve", "DebugColor");
        Add<PathFollow3D>(
            static (to, node) => to.Entity(new PathFollower3D(Handle((node.Parent as Path3D)?.Curve), node.Speed)
            {
                Progress = node.Progress,
                Offset = new Vector2(node.HOffset, node.VOffset),
                RotationMode = node.RotationMode,
                Loop = node.Loop,
                PingPong = node.PingPong,
                Cubic = node.CubicInterp,
                Tilt = node.TiltEnabled,
                FixedStep = node.ProcessCallback == PathProcessCallback.Physics,
            }),
            "Progress", "HOffset", "VOffset", "RotationMode", "CubicInterp", "Loop", "TiltEnabled", "Speed", "PingPong", "ProcessCallback");
        Add<PathFollow2D>(
            static (to, node) => to.Entity(new PathFollower2D(Handle((node.Parent as Path2D)?.Curve), node.Speed)
            {
                Progress = node.Progress,
                Offset = new Vector2(node.HOffset, node.VOffset),
                Rotates = node.Rotates,
                Loop = node.Loop,
                PingPong = node.PingPong,
                Cubic = node.CubicInterp,
                FixedStep = node.ProcessCallback == PathProcessCallback.Physics,
            }),
            "Progress", "HOffset", "VOffset", "Rotates", "CubicInterp", "Loop", "Speed", "PingPong", "ProcessCallback");
    }

    // By the numbers of the skeleton's bones, not by the polygon's own list.
    private static float[][] WeightsOf(Polygon2D node, Skeleton2D skeleton)
    {
        var bones = skeleton.Bones;
        var weights = new float[bones.Count][];
        Array.Fill(weights, []);
        for (var i = 0; i < Math.Min(node.BonePaths.Length, node.BoneWeights.Length); i++)
        {
            if (skeleton.GetNodeOrNull(node.BonePaths[i]) is Bone2D bone && bones.IndexOf(bone) is >= 0 and var index)
                weights[index] = node.BoneWeights[i];
        }

        return weights;
    }

    // Only sounds have a mode of their own; that of a node above them is reported there, because it says something about all that is below.
    private static bool PlaysWhilePaused(NodeConversion to, Node node)
    {
        if (node.ProcessMode is ProcessMode.WhenPaused or ProcessMode.Disabled)
            to.Problem($"has ProcessMode.{node.ProcessMode}, which sounds of entities do not; have a system set Paused");
        return node.ProcessMode == ProcessMode.Always;
    }

    // A document becomes a page on the layer it is on.
    private static bool ToPage(NodeConversion to, UiDocument node)
    {
        Node? above = node.Parent;
        while (above is not (null or UiLayer or UiPanel3D))
            above = above.Parent;
        if (above is UiPanel3D) // has taken it, or has been reported
            return false;
        var layer = above as UiLayer;
        // A game's view may be a scene of its own, which code puts under a layer.
        if (layer is null && !to.Note("is on no layer in this scene; its page is on layer 0: set Layer to that of the UiLayer the code put it under"))
        {
            to.Problem("is on no layer");
            return false;
        }

        layer ??= new UiLayer { Layer = 0 };
        to.Entity(new UiPage(node.Source)
        {
            Layer = layer.Layer,
            Visible = layer.Visible && node.Visible,
            Modal = node.Modal,
            AutoFocus = node.AutoFocus,
            ScaleMode = layer.ScaleMode,
            ReferenceResolution = layer.ReferenceResolution,
        });
        return true;
    }

    /// <summary>Says how nodes of a type become entities, and has <see cref="NodeScene"/> make them where a scene names that type. A type without an entry is a problem, also when it derives from one that has it.</summary>
    /// <typeparam name="TNode">The node type.</typeparam>
    /// <param name="convert">Adds the components. The entity has its place already.</param>
    /// <param name="carried">The properties this takes care of; another one that is not at its default is a problem.</param>
    public static void Add<TNode>(Action<NodeConversion, TNode> convert, params string[] carried)
        where TNode : Node
    {
        ArgumentNullException.ThrowIfNull(convert);
        NodeTypes.Add(typeof(TNode)); // one of a game is then found in scenes
        s_entries[typeof(TNode)] = new Entry(carried, (to, node) => convert(to, (TNode)node));
    }

    /// <summary>Converts the nodes from <paramref name="root"/> down. They are not in a tree, and stay as they are.</summary>
    /// <param name="root">The root of the scene.</param>
    /// <param name="problems">Gets what could not be converted: node path, type and why.</param>
    /// <returns>The scene; null when there are problems.</returns>
    public static EntityScene? Convert(Node root, out IReadOnlyList<string> problems) => Convert(root, out problems, out _);

    /// <param name="root">The root of the scene.</param>
    /// <param name="problems">What could not be converted.</param>
    /// <param name="numbers">The nodes that have an entity, and its number in the prefab.</param>
    internal static EntityScene? Convert(Node root, out IReadOnlyList<string> problems, out Dictionary<Node, int> numbers) => Convert(root, null, out problems, out numbers);

    /// <param name="root">The root of the scene.</param>
    /// <param name="game">Gets what the file has to say beside the scene; null for a scene without nodes of a game, where a group or a signal is a problem.</param>
    /// <param name="problems">What could not be converted.</param>
    /// <param name="numbers">The nodes that have an entity, and its number in the prefab.</param>
    internal static EntityScene? Convert(Node root, GameSceneParts? game, out IReadOnlyList<string> problems, out Dictionary<Node, int> numbers)
    {
        ArgumentNullException.ThrowIfNull(root);
        using var world = new World();
        var work = new Work(world, root) { Game = game };
        work.Convert(root, default, true);
        work.Skin();
        work.Animate();
        work.Reach();
        work.Walk();
        work.FollowTiles();
        work.Join();
        work.Day();
        work.Probes();
        problems = work.Problems;
        numbers = [];
        if (work.Problems.Count > 0)
            return null;
        if (work.Canvas is not null)
            (work.Environment ??= new SceneEnvironment()).Canvas = work.Canvas;
        var scene = EntityScene.FromWorld(world, work.Ids, work.Environment, work.Instances, out var numbered);
        numbers = work.Entities.ToDictionary(static pair => pair.Key, pair => numbered[pair.Value]);
        game?.Name(root, work.Entities, work.Ids);
        return scene;
    }

    private static ResourceHandle<T> Handle<T>(T? resource)
        where T : Resource => resource is null ? default : ResourceHandle.Of(resource);

    private static void AddPhysics3D()
    {
        Add<StaticBody3D>(static (to, node) => to.Body(node, Body(node, BodyMode.Static, node.PhysicsMaterial)), s_body);
        Add<AnimatableBody3D>(static (to, node) => to.Body(node, Body(node, BodyMode.Kinematic, node.PhysicsMaterial)), s_body);
        Add<RigidBody3D>(
            static (to, node) =>
            {
                var mode = !node.Freeze ? BodyMode.Dynamic : node.FreezeMode == FreezeMode.Static ? BodyMode.Static : BodyMode.Kinematic;
                to.Body(node, Rigid(node, mode));
                if (mode != BodyMode.Static) // with which it is drawn between its steps, as the node was
                    to.Entity(new BodyVelocity3D(node.LinearVelocity, node.AngularVelocity));
            },
            s_rigid);
        Add<PhysicalBoneSimulator3D>(
            static (to, node) =>
            {
                if (node.Skeleton is null)
                {
                    to.Problem("is not under a skeleton");
                    return;
                }

                to.Entity(new Ragdoll
                {
                    Influence = node.Influence,
                    DriveStrength = node.DriveStrength,
                    DriveFrequency = node.DriveFrequency,
                    DriveDamping = node.DriveDampingRatio,
                    DriveMaxTorque = node.DriveMaxTorque,
                    HoldStrength = node.HoldStrength,
                    HoldFrequency = node.HoldFrequency,
                    HoldDamping = node.HoldDampingRatio,
                    HoldMaxForce = node.HoldMaxForce,
                    HoldMaxTorque = node.HoldMaxTorque,
                });
            },
            "Influence", "DriveStrength", "DriveFrequency", "DriveDampingRatio", "DriveMaxTorque", "HoldStrength", "HoldFrequency", "HoldDampingRatio", "HoldMaxForce", "HoldMaxTorque");
        Add<PhysicalBone3D>(
            static (to, node) =>
            {
                if (node.Simulator?.Skeleton is not { } skeleton || to.EntityOf(skeleton) is not { IsNull: false } bones)
                {
                    to.Problem("is not under the simulator of a skeleton");
                    return;
                }

                to.Body(node, Rigid(node, BodyMode.Kinematic));
                to.Entity(new BodyVelocity3D());
                var (body, joint) = (PlaceOf(node.BodyOffset), PlaceOf(node.JointOffset));
                if (Vector3.DistanceSquared(body.Scale, Vector3.One) > 1e-6f || Vector3.DistanceSquared(joint.Scale, Vector3.One) > 1e-6f)
                    to.Problem("has a scale in its BodyOffset or JointOffset; give the shape itself its size");
                var slides = node.JointType == PhysicalBoneJointType.Slider;
                to.Entity(new RagdollBone(bones, node.BoneName)
                {
                    Offset = body.Translation,
                    Rotation = body.Rotation,
                    Joint = node.JointType,
                    JointOffset = joint.Translation,
                    JointRotation = joint.Rotation,
                    Swing = float.DegreesToRadians(node.SwingSpanDegrees),
                    Twist = float.DegreesToRadians(node.TwistSpanDegrees),
                    Lower = slides ? node.LowerDistance : node.JointType == PhysicalBoneJointType.Hinge ? float.DegreesToRadians(node.LowerAngleDegrees) : 0f,
                    Upper = slides ? node.UpperDistance : node.JointType == PhysicalBoneJointType.Hinge ? float.DegreesToRadians(node.UpperAngleDegrees) : 0f,
                    DriveStrength = node.DriveStrength,
                    HoldStrength = node.HoldStrength,
                });
            },
            [
                .. s_rigid, "BoneName", "BodyOffset", "JointType", "JointOffset", "SwingSpanDegrees", "TwistSpanDegrees", "LowerAngleDegrees", "UpperAngleDegrees", "LowerDistance", "UpperDistance",
                "DriveStrength", "HoldStrength",
            ]);
        Add<CharacterBody3D>(
            static (to, node) =>
            {
                to.Body(node, Body(node, BodyMode.Kinematic, null));
                to.Entity(new BodyVelocity3D(node.Velocity));
                to.Entity(new Character3D
                {
                    Up = node.UpDirection,
                    FloorMaxAngle = float.DegreesToRadians(node.FloorMaxAngleDegrees),
                    FloorSnapLength = node.FloorSnapLength,
                    MaxStepHeight = node.MaxStepHeight,
                    FloorStopOnSlope = node.FloorStopOnSlope,
                    MaxSlides = node.MaxSlides,
                    SafeMargin = node.SafeMargin,
                    PlatformOnLeave = node.PlatformOnLeave,
                    PlatformFloorLayers = node.PlatformFloorLayers,
                });
            },
            [.. s_character, "MaxStepHeight"]);
        Add<Area3D>(
            static (to, node) =>
            {
                to.Entity(new Trigger3D(node.CollisionMask));
                to.Collider(node);
            },
            "CollisionMask", "Monitorable");
        Add<CollisionShape3D>(static (to, node) => to.Problem("a shape belongs directly under a body or an area"), "*");

        static Body3D Rigid(RigidBody3D node, BodyMode mode) => Body(node, mode, node.PhysicsMaterial) with
        {
            Mass = node.Mass,
            GravityScale = node.GravityScale,
            LinearDamping = node.LinearDamp,
            AngularDamping = node.AngularDamp,
            Continuous = node.Ccd,
            CanSleep = node.CanSleep,
            ReportsContacts = node.ContactMonitor,
            LockedAxes = node.AxisLocks,
        };

        static Body3D Body(PhysicsBody3D node, BodyMode mode, PhysicsMaterial? material) => new(mode)
        {
            Layer = node.CollisionLayer,
            Mask = node.CollisionMask,
            Friction = material?.Friction ?? PhysicsMaterial.DefaultFriction,
            Bounce = material?.Bounce ?? 0f,
        };
    }

    private static void AddJoints()
    {
        AddIn3D<PinJoint3D>();
        AddIn3D<HingeJoint3D>();
        AddIn3D<SliderJoint3D>();
        AddIn3D<ConeTwistJoint3D>();
        AddIn3D<DistanceJoint3D>();
        AddIn3D<WeldJoint3D>();
        AddIn3D<Generic6DofJoint3D>();
        AddIn2D<PinJoint2D>();
        AddIn2D<DampedSpringJoint2D>();
        AddIn2D<SliderJoint2D>();
        AddIn2D<GrooveJoint2D>();
        AddIn2D<WeldJoint2D>();
        AddIn2D<WheelJoint2D>();
        AddIn2D<MotorJoint2D>();

        // From takes every property of these.
        static void AddIn3D<T>()
            where T : Joint3D => Add<T>(static (to, node) => to.Join(node), OwnOf(typeof(T), typeof(Node3D)));

        static void AddIn2D<T>()
            where T : Joint2D => Add<T>(static (to, node) => to.Join(node), OwnOf(typeof(T), typeof(Node2D)));

        static string[] OwnOf(Type type, Type @base) =>
            [.. NodeTypes.Get(type).Properties.Select(static property => property.Name).Except(NodeTypes.Get(@base).Properties.Select(static property => property.Name))];
    }

    private static void AddPhysics2D()
    {
        Add<StaticBody2D>(static (to, node) => to.Body(node, Body(node, BodyMode.Static, node.PhysicsMaterial)), s_body);
        Add<AnimatableBody2D>(static (to, node) => to.Body(node, Body(node, BodyMode.Kinematic, node.PhysicsMaterial)), s_body);
        Add<RigidBody2D>(
            static (to, node) =>
            {
                var mode = !node.Freeze ? BodyMode.Dynamic : node.FreezeMode == FreezeMode.Static ? BodyMode.Static : BodyMode.Kinematic;
                to.Body(node, Body(node, mode, node.PhysicsMaterial) with
                {
                    Mass = node.Mass,
                    GravityScale = node.GravityScale,
                    LinearDamping = node.LinearDamp,
                    AngularDamping = node.AngularDamp,
                    Continuous = node.Ccd,
                    CanSleep = node.CanSleep,
                    ReportsContacts = node.ContactMonitor,
                    LockedAxes = node.AxisLocks,
                });
                if (mode != BodyMode.Static)
                    to.Entity(new BodyVelocity2D(node.LinearVelocity, node.AngularVelocity));
            },
            s_rigid);
        Add<CharacterBody2D>(
            static (to, node) =>
            {
                to.Body(node, Body(node, BodyMode.Kinematic, null));
                to.Entity(new BodyVelocity2D(node.Velocity));
                to.Entity(new Character2D
                {
                    Up = node.UpDirection,
                    FloorMaxAngle = float.DegreesToRadians(node.FloorMaxAngleDegrees),
                    FloorSnapLength = node.FloorSnapLength,
                    FloorStopOnSlope = node.FloorStopOnSlope,
                    MaxSlides = node.MaxSlides,
                    SafeMargin = node.SafeMargin,
                    PlatformOnLeave = node.PlatformOnLeave,
                    PlatformFloorLayers = node.PlatformFloorLayers,
                    MotionMode = node.MotionMode,
                    WallMinSlideAngle = float.DegreesToRadians(node.WallMinSlideAngleDegrees),
                });
            },
            [.. s_character, "MotionMode", "WallMinSlideAngleDegrees"]);
        Add<Area2D>(
            static (to, node) =>
            {
                to.Entity(new Trigger2D(node.CollisionMask));
                to.Collider(node);
            },
            "CollisionMask", "Monitorable");
        Add<CollisionShape2D>(static (to, node) => to.Problem("a shape belongs directly under a body or an area"), "*");

        static Body2D Body(PhysicsBody2D node, BodyMode mode, PhysicsMaterial? material) => new(mode)
        {
            Layer = node.CollisionLayer,
            Mask = node.CollisionMask,
            Friction = material?.Friction ?? PhysicsMaterial.DefaultFriction,
            Bounce = material?.Bounce ?? 0f,
        };
    }

    private static void AddNavigation()
    {
        Add<NavigationRegion2D>(
            static (to, node) => to.Entity(new WalkableArea2D(Handle(node.NavigationPolygon))
            {
                Enabled = node.Enabled,
                Layers = node.NavigationLayers,
                EnterCost = node.EnterCost,
                TravelCost = node.TravelCost,
                ConnectsEdges = node.UseEdgeConnections,
            }),
            "NavigationPolygon", "Enabled", "NavigationLayers", "EnterCost", "TravelCost", "UseEdgeConnections");
        Add<NavigationRegion3D>(
            static (to, node) => to.Entity(new WalkableArea3D(Handle(node.NavigationMesh)) { Enabled = node.Enabled, Layers = node.NavigationLayers }),
            "NavigationMesh", "Enabled", "NavigationLayers");
        Add<NavigationLink2D>(
            static (to, node) => to.Entity(new PathLink2D(node.StartPosition, node.EndPosition)
            {
                Enabled = node.Enabled,
                Bidirectional = node.Bidirectional,
                Layers = node.NavigationLayers,
                EnterCost = node.EnterCost,
                TravelCost = node.TravelCost,
            }),
            "Enabled", "Bidirectional", "NavigationLayers", "StartPosition", "EndPosition", "EnterCost", "TravelCost");
        Add<NavigationGrid2D>(
            static (to, node) =>
            {
                if (node.Source == NavigationGridSource.TileMapLayer)
                {
                    to.FollowTiles(node);
                    return;
                }

                to.Entity(new WalkableGrid2D(ResourceHandle.Of(CellsOf(to, node.Data, node.Region, node.BakeOnReady)), node.CellSize)
                {
                    DiagonalMode = node.DiagonalMode,
                    Heuristic = node.Heuristic,
                    Jumping = node.JumpingEnabled,
                    Layers = node.NavigationLayers,
                });
                Bake(to, node.BakeCollisionMask, node.AgentRadius);
            },
            "Region", "CellSize", "DiagonalMode", "Heuristic", "JumpingEnabled", "NavigationLayers", "Data", "Source", "BakeOnReady", "BakeCollisionMask", "AgentRadius",
            "TileMapLayerPath", "TilePhysicsLayer", "SolidDataLayer", "WeightDataLayer");
        Add<NavigationGrid3D>(
            static (to, node) =>
            {
                to.Entity(new WalkableGrid3D(ResourceHandle.Of(CellsOf(to, node.Data, node.Region, node.BakeOnReady)), node.CellSize)
                {
                    DiagonalMode = node.DiagonalMode,
                    Heuristic = node.Heuristic,
                    Jumping = node.JumpingEnabled,
                    Layers = node.NavigationLayers,
                });
                Bake(to, node.BakeCollisionMask, node.AgentRadius, node.AgentHeight, node.AgentMaxClimb);
            },
            "Region", "CellSize", "DiagonalMode", "Heuristic", "JumpingEnabled", "NavigationLayers", "Data", "BakeOnReady", "BakeCollisionMask", "AgentRadius", "AgentHeight",
            "AgentMaxClimb");
        Add<NavigationAgent2D>(
            static (to, node) =>
            {
                to.Entity(new PathAgent2D(node.TargetPosition)
                {
                    Active = node.TargetPosition != Vector2.Zero, // a node stands until it is told where to go
                    PathDesiredDistance = node.PathDesiredDistance,
                    TargetDesiredDistance = node.TargetDesiredDistance,
                    PathMaxDistance = node.PathMaxDistance,
                    TargetRepathDistance = node.TargetRepathDistance,
                    Layers = node.NavigationLayers,
                    Postprocessing = node.PathPostprocessing,
                });
                if (!node.AvoidanceEnabled)
                    return;
                to.Entity(new AvoidanceAgent2D(node.Radius, node.MaxSpeed)
                {
                    NeighborDistance = node.NeighborDistance,
                    MaxNeighbors = node.MaxNeighbors,
                    TimeHorizonAgents = node.TimeHorizonAgents,
                    TimeHorizonObstacles = node.TimeHorizonObstacles,
                    Priority = node.AvoidancePriority,
                    Layers = node.AvoidanceLayers,
                    Mask = node.AvoidanceMask,
                });
                to.Entity(default(AvoidanceVelocity2D));
            },
            "TargetPosition", "PathDesiredDistance", "TargetDesiredDistance", "PathMaxDistance", "TargetRepathDistance", "NavigationLayers", "PathPostprocessing", "PathMode", "DebugEnabled", "AvoidanceEnabled",
            "Radius", "MaxSpeed", "NeighborDistance", "MaxNeighbors", "TimeHorizonAgents", "TimeHorizonObstacles", "AvoidancePriority", "AvoidanceLayers", "AvoidanceMask");
        Add<NavigationAgent3D>(
            static (to, node) => to.Entity(new PathAgent3D(node.TargetPosition)
            {
                Active = node.TargetPosition != Vector3.Zero,
                PathDesiredDistance = node.PathDesiredDistance,
                TargetDesiredDistance = node.TargetDesiredDistance,
                PathMaxDistance = node.PathMaxDistance,
                TargetRepathDistance = node.TargetRepathDistance,
                HeightOffset = node.PathHeightOffset,
                Layers = node.NavigationLayers,
                Postprocessing = node.PathPostprocessing,
            }),
            "TargetPosition", "PathDesiredDistance", "TargetDesiredDistance", "PathMaxDistance", "TargetRepathDistance", "PathHeightOffset", "NavigationLayers", "PathPostprocessing", "DebugEnabled");
        Add<NavigationObstacle2D>(
            static (to, node) =>
            {
                if (!node.AvoidanceEnabled && !node.AffectNavigationMesh)
                    return;
                to.Entity(new AvoidanceObstacle2D(node.Radius)
                {
                    Velocity = node.Velocity,
                    Layers = node.AvoidanceEnabled ? node.AvoidanceLayers : 0u, // for the bake alone
                    Outline = node.Vertices.Length >= 2 ? ResourceHandle.Of(new NavigationPolygon { Outlines = [node.Vertices] }) : default,
                    CutsGround = node.AffectNavigationMesh,
                });
            },
            "Radius", "Vertices", "Velocity", "AvoidanceEnabled", "AvoidanceLayers", "AffectNavigationMesh");

        // Only a grid that another bake would come out different for says how.
        static void Bake(NodeConversion to, uint mask, float radius, float height = 1.5f, float climb = 0.25f)
        {
            if (mask != CollisionLayers.Default || radius != 0f || height != 1.5f || climb != 0.25f)
                to.Entity(new GridBake { Mask = mask, AgentRadius = radius, AgentHeight = height, AgentMaxClimb = climb });
        }

        // A grid without data is open ground.
        static NavigationGridData CellsOf(NodeConversion to, NavigationGridData? data, Rect2I region, bool bakes)
        {
            if (bakes)
                to.Problem("bakes when it is ready (BakeOnReady), which grids of entities do not; bake it into its Data, or call GroundBaker.Bake when the level is there");
            if (data is not null && data.Region != region)
                to.Problem("has Data of another Region; bake it again");
            return data ?? new NavigationGridData { Region = region };
        }
    }

    /// <summary>One scene on its way.</summary>
    internal sealed class Work(World world, Node root)
    {
        private readonly HashSet<Node> _done = [];
        private readonly Dictionary<Node, Entity> _entities = [];
        private readonly Dictionary<AnimationPlayer, ResourceHandle<AnimationLibrary>> _libraries = []; // of players in models, which have them already
        private readonly List<(TwoBoneIk3D Node, Entity Entity)> _iks = [];
        private readonly List<(AnimationPlayer Player, Entity Entity)> _players = [];
        private readonly List<ProceduralLocomotion3D> _walkers = [];
        private readonly List<NavigationGrid2D> _tileGrids = [];
        private readonly List<(Node Node, Entity Entity)> _joints = [];
        private readonly List<(DayNightCycle Node, Entity Entity)> _days = [];
        private readonly List<(LightProbeVolume Node, Entity Entity)> _probes = [];
        private readonly List<WalkerSettings> _walkerSettings = []; // in use, each once
        private readonly List<(Node Mesh, Entity Entity, Skeleton3D Skeleton, ResourceHandle<Skin> Skin)> _skinned = [];
        private readonly List<(Node Polygon, Entity Entity, Skeleton2D Skeleton)> _bent = [];

        public World World => world;

        /// <summary>What the nodes of a game have beside the engine's components; null when only the engine's nodes are converted.</summary>
        public GameSceneParts? Game { get; init; }

        public List<string> Problems { get; } = [];

        /// <summary>The quads and materials of sprites, which those that look alike share.</summary>
        public Dictionary<object, MeshInstance> Sprites { get; } = [];

        public Dictionary<string, Entity> Ids { get; } = new(StringComparer.Ordinal);

        public SceneEnvironment? Environment { get; set; }

        public CanvasProfile? Canvas { get; set; }

        /// <summary>The nodes that have an entity.</summary>
        public Dictionary<Node, Entity> Entities => _entities;

        /// <summary>The models in the scene.</summary>
        public List<(EntityScene Scene, string? Id, Entity[] Entities)> Instances { get; } = [];

        public void Problem(Node node, string text)
        {
            Problems.Add(Say(node, text));
        }

        public bool Note(Node node, string text)
        {
            Game?.Note(Say(node, text));
            return Game is not null;
        }

        private string Say(Node node, string text)
        {
            var type = node is MissingNode missing ? missing.OriginalType : node.GameType?.Name ?? node.GetType().Name;
            return $"{(node == root ? node.Name : root.GetPathTo(node).Path)} ({type}): {text}";
        }

        public void Take(Node node) => _done.Add(node);

        private Dictionary<Node, int>? _drawn; // the place of every node in the order they are drawn

        private int DrawnAt(Node node)
        {
            if (_drawn is null)
            {
                _drawn = [];
                Number(root);
            }

            return _drawn[node];

            void Number(Node node)
            {
                foreach (var child in node.Children)
                {
                    if (child is CanvasItem { ShowBehindParent: true })
                        Number(child);
                }

                _drawn!.Add(node, _drawn.Count);
                foreach (var child in node.Children)
                {
                    if (child is not CanvasItem { ShowBehindParent: true })
                        Number(child);
                }
            }
        }

        /// <summary>Where a node is among what is drawn. Entities do not take it from the ones above them, except as parts of one that is sorted by its height.</summary>
        public DrawOrder OrderOf(CanvasItem node)
        {
            var order = new DrawOrder { Order = DrawnAt(node) };
            for (var item = node; item is not null; item = item.CanvasParent)
            {
                order.Z += item.ZIndex;
                if (!item.ZAsRelative)
                    break;
            }

            order.Z = Math.Clamp(order.Z, -4096, 4096);
            for (var above = node.Parent; above is not null and not SubViewport; above = above.Parent)
            {
                if (above is not CanvasLayer layer)
                    continue;
                order.Layer = layer.Layer;
                break;
            }

            for (var item = node; item is not null; item = item.CanvasParent)
            {
                if (!item.YSortEnabled && item.CanvasParent is not { YSortEnabled: true })
                    continue;
                if (item != node)
                {
                    order.Sort = DepthSort.WithParent;
                    order.Order -= DrawnAt(item);
                    break;
                }

                order.Sort = DepthSort.ByY;
                var top = item;
                while (top.CanvasParent is { YSortEnabled: true } above)
                    top = above;
                order.Order = DrawnAt(top);
                break;
            }

            return order;
        }

        /// <summary>The colour of a node and all above it.</summary>
        public static Color ModulateOf(CanvasItem node)
        {
            var color = node.SelfModulate;
            for (var item = node; item is not null; item = item.CanvasParent)
                color *= item.Modulate;
            return Sprite.Mix(color);
        }

        /// <summary>The material, filter and lights of a node, with what it takes from those above it.</summary>
        public static CanvasLook LookOf(CanvasItem node)
        {
            var look = new CanvasLook { LightMask = node.LightMask };
            var owner = node;
            while (owner is { UseParentMaterial: true, CanvasParent: { } above })
                owner = above;
            if (owner.Material is { } material)
                look.Material = ResourceHandle.Of(material);
            for (var item = node; item is not null; item = item.CanvasParent)
            {
                if (look.Filter == CanvasTextureFilter.ParentNode)
                    look.Filter = item.TextureFilter;
                if (look.Repeat == CanvasTextureRepeat.ParentNode)
                    look.Repeat = item.TextureRepeat;
            }

            return look;
        }

        public void Bent(Node polygon, Entity entity, Skeleton2D skeleton) => _bent.Add((polygon, entity, skeleton));

        public void Skinned(Node mesh, Entity entity, Skeleton3D skeleton, ResourceHandle<Skin> skin) => _skinned.Add((mesh, entity, skeleton, skin));

        public void Animator(AnimationPlayer player, Entity entity)
        {
            _players.Add((player, entity));
            Give(entity, new Animator()); // so that another player does not take this entity
        }

        public void Ik(TwoBoneIk3D node, Entity entity) => _iks.Add((node, entity));

        /// <summary>Gives IK its goals, which may come after it in the scene.</summary>
        public void Reach()
        {
            foreach (var (node, entity) in _iks)
            {
                if (node.Parent is not Skeleton3D skeleton || !_entities.TryGetValue(skeleton, out var bones))
                {
                    Problem(node, "is not under a skeleton; an IK of entities turns bones");
                    continue;
                }

                Give(entity, new BoneIk(bones, node.RootBone, node.MiddleBone, node.EndBone)
                {
                    Target = EntityAt(node, node.Target, "Target"),
                    Pole = node.Pole.IsEmpty ? default : EntityAt(node, node.Pole, "Pole"),
                    Influence = node.Influence,
                    TurnsEnd = node.UseTargetRotation,
                });
            }
        }

        public void Walk(ProceduralLocomotion3D node) => _walkers.Add(node);

        /// <summary>Remembers a grid that reads a tile map, which may come later in the scene.</summary>
        public void FollowTiles(NavigationGrid2D node) => _tileGrids.Add(node);

        /// <summary>Gives the bodies their walkers, whose skeletons may come after them in the scene.</summary>
        public void Walk()
        {
            foreach (var node in _walkers)
            {
                if ((node.Body.IsEmpty ? node.Parent : node.GetNodeOrNull(node.Body)) is not Node3D body || !_entities.TryGetValue(body, out var entity))
                {
                    if (node.Parent is not MissingNode) // which has been reported
                        Problem(node, "has no body that is an entity");
                    continue;
                }

                if (world.Has<Walker>(entity))
                {
                    Problem(node, $"'{body.Name}' has another walker; an entity has one");
                    continue;
                }

                if (SkeletonOf(node, entity) is not { } skeleton)
                    continue;
                if (!node.Simulator.IsEmpty && ((node.GetNodeOrNull(node.Simulator) as PhysicalBoneSimulator3D)?.Skeleton is not { } falls || !_entities.TryGetValue(falls, out var bones) || bones != skeleton))
                    Problem(node, $"its Simulator '{node.Simulator}' is no simulator of its skeleton");
                _entities.TryAdd(node, entity); // what a game looks for
                world.Add(entity, new Walker(skeleton == entity ? default : skeleton) // no LookWeight: only code gives a node a point to look at
                {
                    Settings = SettingsOf(node),
                    Style = node.Style,
                    Enabled = node.Enabled,
                    Steers = node.DriveBody,
                    Weight = node.Weight,
                    Parts = node.WriteMask,
                    HurtLeg = node.HurtLeg,
                    Mass = node.Mass,
                    UsesRagdoll = !node.Simulator.IsEmpty || !world.Has<Ragdoll>(skeleton),
                    ReactionTime = node.ReactionTime,
                });
            }
        }

        // The skeleton, or the root of the joints, which are marked.
        private Entity? SkeletonOf(ProceduralLocomotion3D node, Entity walker)
        {
            if (!node.Skeleton.IsEmpty)
            {
                if (node.GetNodeOrNull(node.Skeleton) is Skeleton3D skeleton && _entities.TryGetValue(skeleton, out var bones))
                    return bones;
                Problem(node, $"its Skeleton '{node.Skeleton}' is no skeleton");
                return null;
            }

            if (node.JointsRoot.IsEmpty || node.GetNodeOrNull(node.JointsRoot) is not Node3D root || !_entities.TryGetValue(root, out var under))
            {
                Problem(node, $"has no Skeleton, and its JointsRoot '{node.JointsRoot}' is no entity");
                return null;
            }

            if (node.JointMap(root, out var problem) is not { } map)
            {
                Problem(node, problem!);
                return null;
            }

            foreach (var (bone, path) in map.ToDictionary())
            {
                if (root.GetNodeOrNull(path) is not { } joint || !_entities.TryGetValue(joint, out var entity))
                    Problem(node, $"its {bone} '{path}' is no entity");
                else if (world.Has<WalkerJoint>(entity))
                    Problem(joint, "is a joint of two walkers, or two joints of one; an entity is one");
                else
                    world.Add(entity, new WalkerJoint(walker, bone));
            }

            return under;
        }

        // Null for the defaults, and one for all the walkers that have the same.
        private ResourceHandle<WalkerSettings> SettingsOf(ProceduralLocomotion3D node)
        {
            var settings = new WalkerSettings
            {
                Styles = node.Styles,
                AutoGait = node.AutoGait,
                BlendTime = node.BlendTime,
                FullDetailDistance = node.FullDetailDistance,
                ReducedDetailDistance = node.ReducedDetailDistance,
                FarDetailDistance = node.FarDetailDistance,
                Database = node.Database,
                MatchingStyle = node.MatchingStyle,
                SearchInterval = node.SearchInterval,
                SwitchMargin = node.SwitchMargin,
                MatchLegs = node.MatchLegs,
                MatchLegsStrength = node.MatchLegsStrength,
                LegEnd = node.LegEndOffset,
            };
            var info = TypeRegistry.GetRequired(typeof(WalkerSettings));
            if (Same(info.DefaultInstance!))
                return default;
            foreach (var other in _walkerSettings)
            {
                if (Same(other))
                    return ResourceHandle.Of(other);
            }

            _walkerSettings.Add(settings);
            return ResourceHandle.Of(settings);

            bool Same(object other) => info.Properties.All(property => property.ValueEquals(settings, other));
        }

        private Entity EntityAt(Node node, NodePath path, string property)
        {
            if (!path.IsEmpty && node.GetNodeOrNull(path) is { } at && _entities.TryGetValue(at, out var entity) && world.Has<LocalTransform>(entity))
                return entity;
            Problem(node, $"its {property} '{path}' is no entity with a place");
            return default;
        }

        private void Give<T>(Entity entity, T component)
            where T : unmanaged
        {
            if (world.Has<T>(entity))
                world.Set(entity, component);
            else
                world.Add(entity, component);
        }

        public void Day(DayNightCycle node, Entity entity) => _days.Add((node, entity));

        /// <summary>Gives the days their lights, which come after them, and the ambient light of an environment that may.</summary>
        public void Day()
        {
            foreach (var (node, entity) in _days)
            {
                var day = DayCycle.From(node) with { Sun = _entities.GetValueOrDefault(node.Sun), Moon = _entities.GetValueOrDefault(node.Moon) };
                if (Environment is { } environment)
                    day.DayAmbient = environment.AmbientEnergy;
                Give(entity, day);
            }
        }

        public void Probes(LightProbeVolume node, Entity entity) => _probes.Add((node, entity));

        /// <summary>Gives the bakes of light probes the terrain they follow, which may come after them.</summary>
        public void Probes()
        {
            foreach (var (node, entity) in _probes)
            {
                var ground = node.Terrain.IsEmpty ? null : node.GetNodeOrNull(node.Terrain);
                Give(entity, LightProbeBake.From(node) with { Terrain = ground is null ? default : _entities.GetValueOrDefault(ground) });
            }
        }

        /// <summary>Remembers a joint, whose bodies may come later in the scene.</summary>
        public void Join(Node node, Entity entity) => _joints.Add((node, entity));

        /// <summary>Gives the joints their bodies.</summary>
        public void Join()
        {
            foreach (var (node, entity) in _joints)
            {
                if (node is Joint3D joint)
                {
                    Give(entity, BodyJoint3D.From(joint) with { A = BodyAt<Body3D>(joint.NodeA, "NodeA"), B = BodyAt<Body3D>(joint.NodeB, "NodeB") });
                    if (joint is Generic6DofJoint3D axes)
                        Give(entity, JointAxes3D.From(axes));
                }
                else if (node is Joint2D flat)
                {
                    Give(entity, BodyJoint2D.From(flat) with { A = BodyAt<Body2D>(flat.NodeA, "NodeA"), B = BodyAt<Body2D>(flat.NodeB, "NodeB") });
                    if (flat is MotorJoint2D motor)
                        Give(entity, JointPull2D.From(motor));
                    else if (flat is WeldJoint2D weld && (weld.LinearHertz > 0f || weld.AngularHertz > 0f))
                        Give(entity, JointPull2D.From(weld));
                }

                Entity BodyAt<T>(NodePath path, string property)
                    where T : unmanaged
                {
                    if (path.IsEmpty)
                        return default; // the world
                    var at = node.GetNodeOrNull(path);
                    if (at is not null && _entities.TryGetValue(at, out var body) && world.Has<T>(body))
                        return body;
                    if (at is not MissingNode) // which has been reported
                        Problem(node, $"its {property} '{path}' is no entity with a body");
                    return default;
                }
            }
        }

        /// <summary>Has the grids that read a tile map be on the entity of the map.</summary>
        public void FollowTiles()
        {
            foreach (var grid in _tileGrids)
            {
                if (grid.GetNodeOrNull(grid.TileMapLayerPath) is not TileMapLayer layer || !_entities.TryGetValue(layer, out var entity) || !world.Has<TileLayer>(entity))
                {
                    Problem(grid, $"its TileMapLayerPath '{grid.TileMapLayerPath}' is no tile map of the scene");
                    continue;
                }

                if (world.Has<WalkableTiles2D>(entity))
                {
                    Problem(grid, $"another grid reads '{layer.Name}' already, and an entity can have one");
                    continue;
                }

                world.Add(entity, new WalkableTiles2D
                {
                    PhysicsLayer = grid.TilePhysicsLayer,
                    SolidData = StringName.Of(grid.SolidDataLayer),
                    WeightData = StringName.Of(grid.WeightDataLayer),
                    DiagonalMode = grid.DiagonalMode,
                    Heuristic = grid.Heuristic,
                    Jumping = grid.JumpingEnabled,
                    Layers = grid.NavigationLayers,
                });
            }
        }

        /// <summary>Gives the players their animators, and what their clips move a part in them.</summary>
        public void Animate()
        {
            foreach (var (player, entity) in _players)
            {
                var skeleton = SkeletonOf(player, entity);
                var root = player.GetNodeOrNull(player.RootNode);
                var bone = player.RootMotionBone;
                var bones = skeleton is null ? default : _entities.GetValueOrDefault(skeleton);
                var moves = !player.RootMotionTrack.IsEmpty;
                if (moves && (root?.GetNodeOrNull(player.RootMotionTrack) is not Skeleton3D rooted || (skeleton is not null && rooted != skeleton)))
                    Problem(player, $"its RootMotionTrack '{player.RootMotionTrack}' is not the skeleton its clips move");
                if (moves && bone.Length == 0 && skeleton is not null)
                    bone = skeleton.BoneNames.Zip(skeleton.BoneParents).FirstOrDefault(static bone => bone.Second < 0).First ?? "";
                if (player.CallbackModeProcess == AnimationCallbackMode.Manual)
                    Problem(player, "is advanced by code; have a system set the Animator's Speed or Seek it");
                Give(entity, new Animator(_libraries.TryGetValue(player, out var library) ? library : ResourceHandle.Of(AnimationLibrary.Combine(player.Libraries)), player.Autoplay)
                {
                    Blend = player.PlaybackDefaultBlendTime,
                    Speed = player.SpeedScale,
                    FixedStep = player.CallbackModeProcess == AnimationCallbackMode.Physics,
                    Skeleton = bones == entity ? default : bones,
                    RootBone = moves ? bone : default(StringName),
                    RootVertical = player.RootMotionVertical,
                });
            }
        }

        // The skeleton that the clips move; other nodes they move become targets.
        private Skeleton3D? SkeletonOf(AnimationPlayer player, Entity entity)
        {
            Skeleton3D? skeleton = null;
            var root = player.GetNodeOrNull(player.RootNode);
            var said = new HashSet<(string, Type)>();
            foreach (var clip in player.Libraries.Where(static library => library is not null).SelectMany(static library => library.Animations))
            {
                foreach (var track in clip?.Tracks ?? [])
                {
                    if (track is null or EventTrack || !track.Enabled)
                        continue;
                    var property = track switch { ValueTrack v => v.Property, BezierTrack b => b.Property, _ => "" };
                    if (!said.Add(($"{track.Path.Path}:{property}", track.GetType())))
                        continue;
                    var bone = track switch { Position3DTrack p => p.Bone, Rotation3DTrack r => r.Bone, Scale3DTrack s => s.Bone, _ => null };
                    if (root?.GetNodeOrNull(track.Path.Path) is not { } moved)
                    {
                        continue; // the player leaves these out too
                    }
                    else if (bone is { Length: > 0 })
                    {
                        if (moved is not Skeleton3D bones)
                            continue;
                        if (skeleton is not null && skeleton != bones)
                            Problem(player, $"its clips move the skeletons '{skeleton.Name}' and '{bones.Name}'; an animator moves one");
                        skeleton = bones;
                    }
                    else if (!_entities.TryGetValue(moved, out var target) || (bone is not null && !world.Has<LocalTransform>(target)))
                    {
                        if (track is not MethodTrack) // which are events, with or without a target
                            Problem(player, $"its clips move '{track.Path}', which is no entity with a place");
                    }
                    else if (track is ValueTrack or BezierTrack && Game is not null && moved.GameType?.Find(property) is { Kind: GameExportKind.Value })
                    {
                        if (!world.Has<AnimationTarget>(target)) // the field is the game's: it is there when the game runs
                            world.Add(target, new AnimationTarget(entity, track.Path.Path));
                    }
                    else if (track is ValueTrack or BezierTrack && EntityValue.Find(world, target, property, [], out var why) is null)
                    {
                        Problem(player, $"its clips set '{property}' of '{track.Path}': {why}");
                    }
                    else if (track is AudioTrack && !world.Has<AudioEmitter3D>(target) && !world.Has<AudioEmitter2D>(target) && !world.Has<AudioEmitter>(target))
                    {
                        Problem(player, $"its clips play sounds on '{track.Path}', which has no AudioEmitter");
                    }
                    else if (!world.Has<AnimationTarget>(target))
                    {
                        world.Add(target, new AnimationTarget(entity, track.Path.Path));
                    }
                    else if (world.Read<AnimationTarget>(target) is var other && (other.Animator != entity || other.Path.Value != track.Path.Path))
                    {
                        Problem(moved, "is moved by two animation players, or by two paths of one; an entity is the target of one");
                    }
                }
            }

            return skeleton;
        }

        // Some nodes are not things but work, which a system does.
        private static string AdviceFor(Node node) => node switch
        {
            SubViewport => "is no thing of its own; spawn what is in it into the World of an OffscreenView, and give an entity a RendersTo with that",
            RayCast3D => "is no thing of its own; a system casts the ray, with ResMut<PhysicsDirectSpaceState3D>",
            RemoteTransform2D => "is no thing of its own; put what follows under it with a Parent, or a CanvasBone on it",
            InputRebinder => "is no thing of its own; a system asks for the key, with ResMut<InputRebinding>",
            _ => "there are no components for this type",
        };

        /// <summary>Has the meshes follow their skeletons, which may come after them in the scene.</summary>
        public void Skin()
        {
            foreach (var (polygon, entity, skeleton) in _bent)
            {
                if (_entities.TryGetValue(skeleton, out var bones))
                    Give(entity, new CanvasSkin(bones));
                else
                    Problem(polygon, $"its skeleton '{skeleton.Name}' is not in the scene");
            }

            foreach (var (mesh, entity, skeleton, skin) in _skinned)
            {
                if (_entities.TryGetValue(skeleton, out var bones))
                    Give(entity, new Skinned(bones, skin));
                else
                    Problem(mesh, $"its skeleton '{skeleton.Name}' is not in the scene");
            }
        }

        public void Convert(Node node, Entity parent, bool visible)
        {
            if (_done.Contains(node))
            {
                if (Game is not null && (node.GameType is not null || node.Groups.Count > 0) && node.Parent is { } body && _entities.TryGetValue(body, out var its))
                {
                    _entities[node] = its; // a shape is a part of its body
                    CheckWiring(node);
                    Game.Add(node);
                }

                return;
            }

            visible &= node switch { Node3D spatial => spatial.Visible, CanvasItem item => item.Visible, CanvasLayer layer => layer.Visible, _ => true };
            CheckWiring(node);

            Entity entity = default;
            var isKnown = s_entries.TryGetValue(node.GetType(), out var entry);
            if (Game is not null && !isKnown && node is not MissingNode)
            {
                // The rest of the scene does not wait for it: its place is kept, for what the game makes of it and for what is under it.
                Game.Note(Say(node, $"{AdviceFor(node)}; its entity has {(node is Node3D or Node2D ? "only its place" : "nothing of it")}"));
                var place = node is Node3D ? typeof(Node3D) : node is Node2D ? typeof(Node2D) : typeof(Node);
                isKnown = s_entries.TryGetValue(place, out entry);
            }

            if (!isKnown || entry is null || node is MissingNode)
            {
                Problem(node, node is MissingNode ? "a type of the game; write its component, and add it to the entity" : AdviceFor(node));
            }
            else if (node != root && node.SceneFilePath is { Length: > 0 } file && !FileExtensions.Matches(file, SceneFormat.SceneExtension))
            {
                Model(node, file, parent, visible);
                return;
            }
            else
            {
                if (s_entries.ContainsKey(node.GetType()))
                    CheckProperties(node, entry.Carried);
                entity = Spawn(node, ref parent);
                var conversion = new NodeConversion(this, node, entity, visible);
                entry.Convert(conversion, node);
                if (Game is not null && (node.GameType is not null || node.Groups.Count > 0))
                {
                    if (entity.IsNull)
                        Name(node, entity = world.Spawn()); // for its component or its group
                    if (node.GameType is { Draws: true })
                        conversion.Drawn(new Drawing { Visible = visible, Color = conversion.Modulate });
                    Game.Add(node);
                }

                if (node is Node2D { ClipChildren: not ClipChildrenMode.Disabled } and not CanvasGroup && !entity.IsNull)
                    world.Add(entity, new SpriteGroup(clips: true));
                if (node is Node2D flat && !entity.IsNull && !world.Has<DrawOrder>(entity) && OrderOf(flat) is { Sort: not DepthSort.None } order)
                    world.Add(entity, order); // for what is drawn under it to be sorted with
            }

            // As with nodes, what is under one without a place does not move with what is above it.
            foreach (var child in node.Children)
                Convert(child, node is Node3D or Node2D or CanvasLayer ? entity : default, visible);
        }

        // A model stands in the scene as itself, with what the scene changed on it.
        private void Model(Node node, string file, Entity parent, bool visible)
        {
            EntityScene model;
            try
            {
                model = ResourceLoader.Load<EntityScene>(file); // kept, as the entities are
            }
            catch (Exception e) when (e is IOException or InvalidDataException or NotSupportedException or InvalidCastException)
            {
                Problem(node, e.Message);
                return;
            }

            if (!model.Prefab.HasRoot)
            {
                Problem(node, $"the model '{file}' has more than one entity without a parent, so it cannot be part of a scene");
                return;
            }

            var entities = new Entity[model.Prefab.Count];
            world.Spawn(model.Prefab, entities);
            var top = entities[model.Prefab.Root];
            if (!Has<LocalTransform>(parent))
                parent = default;
            var place = node is Node3D spatial ? PlaceOf(parent.IsNull ? InScene(spatial) : spatial.Transform) : new LocalTransform(Vector3.Zero);
            Give(top, place);
            if (!parent.IsNull)
                Attach(top, parent);
            var id = Name(node, top);
            foreach (var (inner, number) in model.Ids)
                Ids[$"{id}/{inner}"] = entities[number];
            Instances.Add((model, id, entities));
            var made = new Dictionary<Node, ModelPart>();
            var template = ModelNodes.Make(model.Model!, made);
            Follow(node, template, visible, true, isRoot: true);

            void Follow(Node node, Node original, bool visible, bool wasVisible, bool isRoot = false)
            {
                CheckWiring(node);
                var entity = made.TryGetValue(original, out var part) ? entities[model.ModelNumbers[part]] : default;
                if (!entity.IsNull)
                    _entities[node] = entity;
                if (node is Node3D changed && original is Node3D from)
                {
                    if (!isRoot && !entity.IsNull && changed.Transform != from.Transform)
                        world.Set(entity, PlaceOf(changed.Transform));
                    visible &= changed.Visible;
                    wasVisible &= from.Visible;
                }

                if ((visible != wasVisible && node is not Skeleton3D) || Differs(node, original)) // bones are not seen either way
                {
                    if (entity.IsNull || !s_entries.TryGetValue(node.GetType(), out var entry))
                    {
                        Problem(node, "was changed in the scene, and has no entity of its own in the model");
                    }
                    else
                    {
                        CheckProperties(node, entry.Carried);
                        if (node is AnimationPlayer player && original is AnimationPlayer before && player.Libraries.SequenceEqual(before.Libraries))
                            _libraries[player] = world.Read<Animator>(entity).Library;
                        entry.Convert(new NodeConversion(this, node, entity, visible), node);
                    }
                }

                var left = original.Children.ToDictionary(static child => child.Name, StringComparer.Ordinal);
                foreach (var child in node.Children)
                {
                    if (left.Remove(child.Name, out var twin) && twin.GetType() == child.GetType())
                        Follow(child, twin, visible, wasVisible);
                    else
                        Convert(child, node is Node3D or Node2D ? entity : default, visible); // added in the scene
                }

                foreach (var gone in left.Keys)
                    Problem(node, $"'{gone}' was taken out of the model; hide it instead");
            }
        }

        private static bool Differs(Node node, Node original)
        {
            foreach (var property in NodeTypes.Of(node).Properties)
            {
                if (!s_place.Contains(property.Name) && !property.ValueEquals(node, original))
                    return true;
            }

            return false;
        }

        private string Name(Node node, Entity entity)
        {
            var id = node.Name;
            if (id.Length == 0 || Ids.ContainsKey(id))
                id = root.GetPathTo(node).Path;
            Ids[id] = entity;
            _entities[node] = entity;
            return id;
        }

        private void Attach(Entity entity, Entity parent)
        {
            world.Add(entity, new Parent(parent));
            EntitySceneReader.AddGlobalTransform(world, parent);
            EntitySceneReader.AddGlobalTransform(world, entity);
        }

        private Entity Spawn(Node node, ref Entity parent)
        {
            Entity entity;
            switch (node)
            {
                case PhysicalBoneSimulator3D when !parent.IsNull && world.Has<Skeleton>(parent):
                    _entities[node] = parent;
                    return parent;
                case Node3D spatial:
                    if (spatial is RigidBody3D or CharacterBody3D || !Has<LocalTransform>(parent))
                        parent = default; // an attached body goes where its parent goes, and does not fall
                    entity = world.Spawn(PlaceOf(parent.IsNull ? InScene(spatial) : spatial.Transform));
                    break;
                case Node2D flat:
                    if (flat is RigidBody2D or CharacterBody2D || !Has<LocalTransform2D>(parent))
                        parent = default;
                    var place = parent.IsNull ? InScene(flat) : flat.Transform;
                    entity = world.Spawn(new LocalTransform2D(place.Origin, place.Rotation, place.Scale, place.Skew));
                    break;
                case CanvasLayer layer when layer.Transform != Transform2D.Identity:
                    entity = world.Spawn(new LocalTransform2D(layer.Offset, layer.Rotation, layer.Scale));
                    parent = default;
                    break;
                case AnimationPlayer when !parent.IsNull && !world.Has<Animator>(parent):
                    _entities[node] = parent; // what its clips are of, which is what a game looks for
                    return parent;
                case NavigationAgent2D when Has<LocalTransform2D>(parent) && !world.Has<PathAgent2D>(parent):
                case NavigationAgent3D when Has<LocalTransform>(parent) && !world.Has<PathAgent3D>(parent):
                    _entities[node] = parent; // which it finds the way for
                    return parent;
                case UiDocument { Parent: UiPanel3D { Children.Count: 1 } }:
                    _entities[node] = parent; // which has its page
                    return parent;
                case Timer or AnimationPlayer or AudioPlayer or UiDocument or AdaptiveMusicPlayer or DayNightCycle:
                    entity = world.Spawn();
                    parent = default;
                    break;
                default:
                    return default;
            }

            if (!parent.IsNull)
                Attach(entity, parent);
            Name(node, entity);
            return entity;
        }

        private bool Has<T>(Entity entity)
            where T : unmanaged => !entity.IsNull && world.Has<T>(entity);

        private static Transform3D InScene(Node3D node)
        {
            var place = node.Transform;
            for (var above = node.Parent as Node3D; above is not null; above = above.Parent as Node3D)
                place = above.Transform * place;
            return place;
        }

        private static Transform2D InScene(Node2D node)
        {
            var place = node.Transform;
            for (var above = node.Parent as Node2D; above is not null; above = above.Parent as Node2D)
                place = above.Transform * place;
            return place;
        }

        private void CheckWiring(Node node)
        {
            foreach (var (signal, method) in node.Connections)
            {
                if (Game is not null)
                    Game.Note(Say(node, $"its signal {signal} calls {method}; read the event in a system"));
                else
                    Problem(node, $"its signal {signal} calls {method}; read the event in a system");
            }

            if (Game is not null)
                return; // which gives the entity a tag for each group
            foreach (var group in node.Groups)
                Problem(node, $"is in the group '{group}'; give its entity a tag component");
        }

        public void CheckProperties(Node node, string[] carried)
        {
            if (carried is ["*"] || NodeTypes.Of(node) is not { DefaultInstance: { } fresh } info)
                return;
            foreach (var property in info.Properties)
            {
                if (carried.Contains(property.Name) || s_place.Contains(property.Name) || (node is CanvasItem && s_canvas.Contains(property.Name)) || property.ValueEquals(node, fresh))
                    continue;
                if (Game is not null && property.Name is nameof(Node.ProcessPriority) or nameof(Node.ProcessMode))
                    Game?.Note(Say(node, $"sets {property.Name}; say it with the order and the schedule of its systems"));
                else
                    Problem(node, $"{property.Name} has no place in a component");
            }
        }
    }

    internal static LocalTransform PlaceOf(in Transform3D transform)
    {
        transform.Decompose(out var position, out var rotation, out var scale);
        return new LocalTransform(position, rotation, scale);
    }
}

/// <summary>A node becoming an entity: what <see cref="NodeSceneConverter.Add{TNode}"/> gives a conversion to work with.</summary>
public readonly struct NodeConversion
{
    private readonly NodeSceneConverter.Work _work;
    private readonly Node _node;
    private readonly Entity _entity;

    internal NodeConversion(NodeSceneConverter.Work work, Node node, Entity entity, bool visible)
    {
        _work = work;
        _node = node;
        _entity = entity;
        Visible = visible;
    }

    /// <summary>Whether the node and all above it are visible.</summary>
    public bool Visible { get; }

    /// <summary>Gives the entity a component. Its type needs <see cref="ComponentAttribute"/>.</summary>
    public void Entity<T>(T component)
        where T : unmanaged
    {
        if (_entity.IsNull)
            Problem($"has no place in the world to hold {typeof(T).Name}; derive it from Node3D or Node2D first");
        else if (_work.World.Has<T>(_entity))
            _work.World.Set(_entity, component);
        else
            _work.World.Add(_entity, component);
    }

    /// <summary>The layer of a <see cref="CanvasItem"/>.</summary>
    internal int Layer => _node is CanvasItem item ? _work.OrderOf(item).Layer : 0;

    /// <summary>What the scene says of its canvas.</summary>
    internal CanvasProfile Canvas() => _work.Canvas ??= new CanvasProfile();

    internal void Canvas(CanvasProfile profile)
    {
        profile.Modulate = _work.Canvas?.Modulate ?? profile.Modulate;
        _work.Canvas = profile;
    }

    /// <summary>The colour of a <see cref="CanvasItem"/> and all above it, which entities do not take from each other.</summary>
    public Color Modulate => _node is CanvasItem item ? NodeSceneConverter.Work.ModulateOf(item) : new Color(1f, 1f, 1f);

    /// <summary>Gives the entity of a <see cref="CanvasItem"/> what is drawn, with its <see cref="DrawOrder"/> and, where it has something to say, its <see cref="CanvasLook"/>.</summary>
    public void Drawn<T>(T component)
        where T : unmanaged
    {
        if (_node is not CanvasItem item)
        {
            Problem($"is not on a canvas, where {typeof(T).Name} is");
            return;
        }

        Entity(component);
        Entity(_work.OrderOf(item));
        var look = NodeSceneConverter.Work.LookOf(item);
        if (look.Material != default || look.LightMask != 1 || look.Filter != default || look.Repeat != default)
            Entity(look);
    }

    /// <summary>Says what cannot be converted. The scene is then not written.</summary>
    public void Problem(string text) => _work.Problem(_node, text);

    /// <summary>Says what is left to do by hand in the report of a game's conversion.</summary>
    /// <returns>Whether a game is converted. Without one there is no report.</returns>
    internal bool Note(string text) => _work.Note(_node, text);

    /// <summary>The entity of a node above this one; null without.</summary>
    internal Entity EntityOf(Node node) => _work.Entities.GetValueOrDefault(node);

    /// <summary>The drawing bends with the bones of a skeleton.</summary>
    internal void Bent(Skeleton2D skeleton) => _work.Bent(_node, _entity, skeleton);

    internal void Skinned(Skeleton3D skeleton, ResourceHandle<Skin> skin) => _work.Skinned(_node, _entity, skeleton, skin);

    internal void Ik(TwoBoneIk3D node) => _work.Ik(node, _entity);

    internal void Walk(ProceduralLocomotion3D node) => _work.Walk(node);

    internal void FollowTiles(NavigationGrid2D node) => _work.FollowTiles(node);

    internal void Sprite(Sprite3D node)
    {
        var look = (node.Texture, node.PixelSize, node.Modulate, node.Shaded, node.DoubleSided, node.AlphaCut, node.Offset, node.FlipH, node.FlipV, node.MaterialOverride);
        var sprite = MeshInstance.From(node) with { Visible = Visible };
        if (_work.Sprites.TryGetValue(look, out var same))
            (sprite.Mesh, sprite.Material) = (same.Mesh, same.Material);
        else
            _work.Sprites.Add(look, sprite);
        Entity(sprite);
    }

    internal void Day(DayNightCycle node) => _work.Day(node, _entity);

    internal void Probes(LightProbeVolume node)
    {
        Shown(LightProbes.From(node));
        if (!node.DayNightCycle.IsEmpty && node.Cycle is null)
            Problem($"follows '{node.DayNightCycle}', which is no DayNightCycle");
        _work.Probes(node, _entity);
    }

    internal void Join(Node joint) => _work.Join(joint, _entity);

    internal void Animator(AnimationPlayer player) => _work.Animator(player, _entity);

    /// <summary>A component that has no way to be hidden.</summary>
    internal void Shown<T>(T component)
        where T : unmanaged
    {
        if (!Visible)
            Problem($"is hidden, which {typeof(T).Name} cannot be; take the node out, or show it and hide it from a system");
        Entity(component);
    }

    internal void Environment(SceneEnvironment environment)
    {
        if (_work.Environment is not null)
            Problem("a scene has one environment");
        _work.Environment = environment;
    }

    internal void Body<T>(Node body, T component)
        where T : unmanaged
    {
        Entity(component);
        Collider(body);
    }

    /// <summary>The shape nodes under a body, as the entity's collider.</summary>
    internal void Collider(Node body)
    {
        var parts = body.Children.OfType<CollisionShape3D>().Where(static it => it is { Disabled: false, Shape: not null }).ToArray();
        if (parts.Length == 1 && NodeSceneConverter.PlaceOf(parts[0].Transform) is var place && Vector3.DistanceSquared(place.Scale, Vector3.One) <= 1e-6f)
            Entity(new Collider3D(parts[0].Shape!, place.Translation, place.Rotation));
        else if (parts.Length > 0)
            Entity(new Collider3D(new CompoundShape3D(Array.ConvertAll(parts, static it => it.Shape!), Array.ConvertAll(parts, static it => it.Transform))));
        var flat = body.Children.OfType<CollisionShape2D>().Where(static it => it is { Disabled: false, Shape: not null }).ToArray();
        if (flat.Length == 1 && Vector2.DistanceSquared(flat[0].Transform.Scale, Vector2.One) <= 1e-6f)
            Entity(new Collider2D(flat[0].Shape!, flat[0].Transform.Origin, flat[0].Transform.Rotation));
        else if (flat.Length > 0)
            Entity(new Collider2D(new CompoundShape2D(Array.ConvertAll(flat, static it => it.Shape!), Array.ConvertAll(flat, static it => it.Transform))));

        foreach (var child in body.Children)
        {
            switch (child)
            {
                case CollisionShape3D { Disabled: false, Shape: not null } or CollisionShape2D { Disabled: false, Shape: not null }:
                    break;
                case CollisionShape3D or CollisionShape2D:
                    _work.Problem(child, "is disabled or has no shape; take it out");
                    break;
                default:
                    continue;
            }

            _work.Take(child);
            if (child.Children.Count > 0)
                _work.Problem(child, "has nodes under it; put them under the body");
        }
    }
}
