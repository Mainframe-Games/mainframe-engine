using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Upgrade;

/// <summary>What a node becomes: the component, or the settings behind it, with the values of its properties.</summary>
internal static class ComponentsOfNodes
{
    /// <summary>The double that reads as <paramref name="value"/> does: 0.1 and not 0.10000000149011612.</summary>
    internal static double AsWritten(float value) => double.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    extension(CameraView)
    {
        /// <summary>The settings of a node.</summary>
        /// <param name="node">The node.</param>
        public static CameraView From(Camera3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new CameraView
            {
                Fov = node.Fov,
                Near = node.Near,
                Far = node.Far,
                ShadowQualityLimit = node.ShadowQualityLimit,
                Attributes = node.Attributes is { } attributes ? ResourceHandle.Of(attributes) : default,
            };
        }
    }

    extension(CanvasLight)
    {
        /// <summary>The settings of a node.</summary>
        /// <param name="node">The node.</param>
        public static CanvasLight From(PointLight2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new CanvasLight(node.Texture is { } texture ? ResourceHandle.Of(texture) : default)
            {
                Color = Sprite.Mix(node.Color),
                Energy = node.Energy,
                Scale = node.TextureScale,
                Offset = node.Offset,
                BlendMode = node.BlendMode,
                LightMask = node.RangeItemCullMask,
                ZMin = node.RangeZMin,
                ZMax = node.RangeZMax,
                Enabled = node.Enabled && node.Visible,
            };
        }
    }

    extension(CanvasProfile)
    {
        /// <summary>The settings of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static CanvasProfile From(CanvasEnvironment node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new CanvasProfile
            {
                Enabled = node.Enabled,
                MaxLayer = node.MaxLayer,
                GlowIntensity = node.GlowIntensity,
                GlowThreshold = node.GlowThreshold,
                GlowSoftKnee = node.GlowSoftKnee,
                GlowSpread = node.GlowSpread,
                Brightness = node.Brightness,
                Contrast = node.Contrast,
                Saturation = node.Saturation,
                Lift = node.Lift,
                Gamma = node.Gamma,
                Gain = node.Gain,
                Tint = node.Tint,
                VignetteStrength = node.VignetteStrength,
                VignetteRadius = node.VignetteRadius,
                VignetteSoftness = node.VignetteSoftness,
                VignetteColor = node.VignetteColor,
                GrainAmount = node.GrainAmount,
                GrainSize = node.GrainSize,
                ChromaticAberration = node.ChromaticAberration,
            };
        }
    }

    extension(DayCycle)
    {
        /// <summary>The settings of <paramref name="node"/>, without lights. Its <see cref="DayAmbient"/> is that of the environment.</summary>
        /// <param name="node">The node.</param>
        public static DayCycle From(DayNightCycle node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new DayCycle
            {
                TimeOfDay = DayCycle.Wrap(AsWritten(node.TimeOfDay)),
                DayLengthSeconds = AsWritten(node.DayLengthSeconds),
                Latitude = node.Latitude,
                DayOfYear = node.DayOfYear,
                NorthDegrees = node.NorthDegrees,
                SunStepDegrees = node.SunStepDegrees,
                SunIlluminance = node.SunIlluminance,
                MoonEnergy = node.MoonEnergy,
                MoonColor = node.MoonColor,
                NightAmbientFloor = node.NightAmbientFloor,
            };
        }
    }

    extension(DecalSettings)
    {
        /// <summary>The settings of <paramref name="node"/>, with the same textures. Its size and its colour belong to the entity.</summary>
        /// <param name="node">The node.</param>
        public static DecalSettings From(Decal node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new DecalSettings
            {
                TextureAlbedo = node.TextureAlbedo,
                TextureNormal = node.TextureNormal,
                TextureOrm = node.TextureOrm,
                TextureEmission = node.TextureEmission,
                EmissionEnergy = node.EmissionEnergy,
                AlbedoMix = node.AlbedoMix,
                NormalFade = node.NormalFade,
                UpperFade = node.UpperFade,
                LowerFade = node.LowerFade,
                DistanceFadeEnabled = node.DistanceFadeEnabled,
                DistanceFadeBegin = node.DistanceFadeBegin,
                DistanceFadeLength = node.DistanceFadeLength,
            };
        }
    }

    extension(DirectionalLightSource)
    {
        /// <summary>The settings of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static DirectionalLightSource From(DirectionalLight3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new DirectionalLightSource
            {
                Color = node.Color,
                Energy = node.Energy,
                Shadow = LightShadow.From(node),
                ShadowCascades = node.ShadowCascades,
                ShadowSplitLambda = node.ShadowSplitLambda,
                ShadowMaxDistance = node.ShadowMaxDistance,
                ShadowCascadeBlend = node.ShadowCascadeBlend,
                ShadowCacheMode = node.ShadowCacheMode,
                ShadowCoarseCascades = node.ShadowCoarseCascades,
                LightAngularDistance = node.LightAngularDistance,
                ContactShadows = node.ContactShadows,
                ContactShadowLength = node.ContactShadowLength,
                FarShadowEnabled = node.FarShadowEnabled,
                FarShadowDistance = node.FarShadowDistance,
            };
        }
    }

    extension(Forest)
    {
        /// <summary>The forest of <paramref name="node"/>, with the same species.</summary>
        /// <param name="node">The node.</param>
        public static Forest From(TreeScatter node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new Forest(ResourceHandle.Of(new TreePlacements { Species = node.Species, Data = node.PlacementData }))
            {
                ChunkSize = node.ChunkSize,
                Lod1Distance = node.Lod1Distance,
                Lod2Distance = node.Lod2Distance,
                MaxDistance = node.MaxDistance,
                ImpostorDistance = node.ImpostorDistance,
                ImpostorShadowDensity = node.ImpostorShadowDensity,
                ImpostorFrames = node.ImpostorFrames,
                ImpostorResolution = node.ImpostorResolution,
                LodSelection = node.LodSelection,
                LodFadeMargin = node.LodFadeMargin,
                ValueJitter = node.InstanceValueJitter,
                HueJitter = node.InstanceHueJitter,
                ShadowMaxLod = node.ShadowMaxLod,
                ShadowCoarseLod = node.ShadowCoarseLod,
                CollisionLayer = node.CollisionLayer,
                CollisionMask = node.CollisionMask,
                Collision = node.Collision,
                CastsShadows = node.CastShadows,
                Visible = node.Visible,
            };
        }
    }

    extension(LabelStyle)
    {
        /// <summary>The style of <paramref name="node"/>. Its text and its colour belong to the entity.</summary>
        /// <param name="node">The node.</param>
        public static LabelStyle From(Label3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var outline = node.OutlineModulate;
            return new LabelStyle
            {
                Font = node.Font,
                FontSize = node.FontSize,
                PixelSize = node.PixelSize,
                Uppercase = node.Uppercase,
                OutlineSize = node.OutlineSize,
                OutlineColor = new Color(outline.R / 255f, outline.G / 255f, outline.B / 255f, outline.A / 255f),
                HorizontalAlignment = node.HorizontalAlignment,
                VerticalAlignment = node.VerticalAlignment,
                Width = node.Width,
                Autowrap = node.Autowrap,
                LineSpacing = node.LineSpacing,
                Offset = node.Offset,
                Billboard = node.Billboard,
                FixedSize = node.FixedSize,
                NoDepthTest = node.NoDepthTest,
                AlphaCut = node.AlphaCut,
                DoubleSided = node.DoubleSided,
                TextRenderPriority = node.TextRenderPriority,
                OutlineRenderPriority = node.OutlineRenderPriority,
                IgnoreExposure = node.IgnoreExposure,
            };
        }

        /// <summary>
        /// The style of <paramref name="node"/> for an entity where the node is. The box that the node aligns its text in becomes part of the <see cref="Offset"/>, for the text it has now.
        /// </summary>
        /// <param name="node">The node.</param>
        public static LabelStyle From(Label2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var size = node.Size;
            return new LabelStyle
            {
                Font = node.Font,
                FontSize = node.FontSize,
                OutlineSize = node.OutlineSize,
                OutlineColor = node.OutlineColor,
                ShadowColor = node.ShadowColor,
                ShadowOffset = node.ShadowOffset,
                ShadowOutlineSize = node.ShadowOutlineSize,
                HorizontalAlignment = node.HorizontalAlignment,
                VerticalAlignment = node.VerticalAlignment,
                Width = node.Width,
                Autowrap = node.Autowrap,
                LineSpacing = node.LineSpacing,
                Offset = new Vector2(
                    node.HorizontalAlignment switch { HorizontalAlignment.Center => MathF.Floor(size.X / 2f), HorizontalAlignment.Right => size.X, _ => 0f },
                    node.VerticalAlignment switch { VerticalAlignment.Center => MathF.Floor(size.Y / 2f), VerticalAlignment.Bottom => size.Y, _ => 0f }),
            };
        }
    }

    extension(LightProbes)
    {
        /// <summary>What <paramref name="node"/> draws with.</summary>
        /// <param name="node">The node.</param>
        public static LightProbes From(LightProbeVolume node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var tint = node.OcclusionTint;
            return new LightProbes(node.Data is { } data ? ResourceHandle.Of(data) : default)
            {
                Energy = node.Energy,
                SkyOcclusion = node.SkyOcclusion,
                OcclusionTint = new Color(tint.R / 255f, tint.G / 255f, tint.B / 255f),
            };
        }
    }

    extension(LightShadow)
    {
        internal static LightShadow From(Light3D node) => new()
        {
            Casts = node.CastsShadows,
            Resolution = node.ShadowResolution,
            Bias = node.ShadowBias,
            NormalBias = node.ShadowNormalBias,
            Opacity = node.ShadowOpacity,
        };
    }

    extension(MarkerStyle)
    {
        /// <summary>The style of <paramref name="node"/>. Its texts, its value and its place belong to the entity.</summary>
        /// <param name="node">The node.</param>
        public static MarkerStyle From(UiMarker3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new MarkerStyle
            {
                Kind = node.Kind,
                ScreenOffset = node.ScreenOffset,
                MaxDistance = node.MaxDistance,
                FadeDistance = node.FadeDistance,
                ScaleWithDistance = node.ScaleWithDistance,
                ReferenceDistance = node.ReferenceDistance,
                MinScale = node.MinScale,
                Offscreen = node.Offscreen,
                EdgeMargin = node.EdgeMargin,
                Occlusion = node.Occlusion,
                OcclusionMask = node.OcclusionMask,
            };
        }
    }

    extension(MeshInstance)
    {
        /// <summary>What <paramref name="node"/> draws, without a skeleton.</summary>
        /// <param name="node">The node.</param>
        /// <exception cref="ArgumentException">It has no mesh.</exception>
        public static MeshInstance From(MeshInstance3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new MeshInstance(ResourceHandle.Of(node.Mesh ?? throw new ArgumentException("The node has no mesh.", nameof(node))),
                node.MaterialOverride is { } material ? ResourceHandle.Of(material) : default)
            {
                Overlay = node.MaterialOverlay is { } overlay ? ResourceHandle.Of(overlay) : default,
                LodBias = node.LodBias,
                Visible = node.Visible,
                CastsShadows = node.CastShadows,
                ShadowCasterLod = node.ShadowCasterLod,
                GIMode = node.GIMode,
            };
        }

        /// <summary>What <paramref name="node"/> draws: a <see cref="QuadMesh"/> with a material of its own. For many of the same, keep one and use it again.</summary>
        /// <param name="node">The node. One that faces the camera needs a <see cref="FacesCamera"/> besides.</param>
        /// <exception cref="ArgumentException">It has no texture.</exception>
        public static MeshInstance From(Sprite3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var texture = node.Texture ?? throw new ArgumentException("The node has no texture.", nameof(node));
            Mesh quad = new QuadMesh { Size = new Vector2(texture.Width, texture.Height) * node.PixelSize, CenterOffset = new Vector3(node.Offset * node.PixelSize, 0f) };
            var material = node.MaterialOverride ?? new StandardMaterial3D
            {
                AlbedoTexture = texture,
                AlbedoColor = node.Modulate,
                ShadingMode = node.Shaded ? ShadingMode.BlinnPhong : ShadingMode.Unshaded,
                DoubleSided = node.DoubleSided,
                Transparency = node.AlphaCut == SpriteAlphaCut.Discard ? AlphaMode.Cutout : AlphaMode.Blend,
                UvScale = new Vector2(node.FlipH ? -1f : 1f, node.FlipV ? -1f : 1f),
                UvOffset = new Vector2(node.FlipH ? 1f : 0f, node.FlipV ? 1f : 0f),
            };
            return new MeshInstance(ResourceHandle.Of(quad), ResourceHandle.Of(material))
            {
                Overlay = node.MaterialOverlay is { } overlay ? ResourceHandle.Of(overlay) : default,
                LodBias = node.LodBias,
                Visible = node.Visible,
                CastsShadows = node.CastShadows,
                ShadowCasterLod = node.ShadowCasterLod,
                GIMode = node.GIMode,
            };
        }
    }

    extension(MultiMeshInstance)
    {
        /// <summary>What <paramref name="node"/> draws.</summary>
        /// <param name="node">The node.</param>
        /// <exception cref="ArgumentException">It has no multimesh.</exception>
        public static MultiMeshInstance From(MultiMeshInstance3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new MultiMeshInstance(ResourceHandle.Of(node.Multimesh ?? throw new ArgumentException("The node has no multimesh.", nameof(node))),
                node.MaterialOverride is { } material ? ResourceHandle.Of(material) : default)
            {
                Overlay = node.MaterialOverlay is { } overlay ? ResourceHandle.Of(overlay) : default,
                LodBias = node.LodBias,
                Visible = node.Visible,
                CastsShadows = node.CastShadows,
                ShadowCasterLod = node.ShadowCasterLod,
                GIMode = node.GIMode,
            };
        }
    }

    extension(Ocean)
    {
        /// <summary>What <paramref name="node"/> is.</summary>
        /// <param name="node">The node.</param>
        public static Ocean From(Ocean3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new Ocean(River.Handle(node.Material))
            {
                BaseSpacing = node.BaseSpacing,
                PatchQuads = node.PatchQuads,
                Extent = node.Extent,
                FallbackDepth = node.FallbackDepth,
                LodBias = node.LodBias,
                Visible = node.Visible,
            };
        }
    }

    extension(OmniLightSource)
    {
        /// <summary>The settings of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static OmniLightSource From(OmniLight3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new OmniLightSource { Color = node.Color, Energy = node.Energy, Range = node.Range, Shadow = LightShadow.From(node) };
        }
    }

    extension(PolygonDrawing)
    {
        /// <summary>The polygon of a node, as it is without its skeleton.</summary>
        /// <param name="node">The node.</param>
        public static PolygonDrawing From(Polygon2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new PolygonDrawing
            {
                Polygon = node.Polygon,
                UV = node.UV,
                Color = node.Color,
                VertexColors = node.VertexColors,
                Offset = node.Offset,
                Texture = node.Texture,
                TextureOffset = node.TextureOffset,
                TextureScale = node.TextureScale,
                TextureRotation = node.TextureRotation,
                Polygons = node.Polygons,
                InternalVertexCount = node.InternalVertexCount,
            };
        }
    }

    extension(ReferenceGrid)
    {
        /// <summary>What a node has.</summary>
        internal static ReferenceGrid From(Grid3D node) => new(node.Style) { Size = node.GridSize };
    }

    extension(ReflectionProbe)
    {
        /// <summary>The settings of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static ReflectionProbe From(ReflectionProbe3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new ReflectionProbe
            {
                Extents = node.Extents,
                BoxProjection = node.BoxProjection,
                BlendDistance = node.BlendDistance,
                Intensity = node.Intensity,
                FollowsSun = node.UpdateMode == ReflectionProbeUpdateMode.SunStep,
            };
        }
    }

    extension(Rig)
    {
        /// <summary>The bones of <paramref name="skeleton"/>.</summary>
        /// <param name="skeleton">The node.</param>
        public static Rig From(Skeleton3D skeleton)
        {
            ArgumentNullException.ThrowIfNull(skeleton);
            return new Rig { BoneNames = [.. skeleton.BoneNames], BoneParents = [.. skeleton.BoneParents], BoneRests = [.. skeleton.BoneRests] };
        }
    }

    extension(River)
    {
        /// <summary>What <paramref name="node"/> is. Its <see cref="River3D.TerrainPath"/> is left out: <see cref="Rivers.Carve"/> finds the terrain, or is told.</summary>
        /// <param name="node">The node.</param>
        /// <exception cref="ArgumentException">It has no curve.</exception>
        public static River From(River3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new River(ResourceHandle.Of(node.Curve ?? throw new ArgumentException("The node has no curve.", nameof(node))), Handle(node.Material))
            {
                FallMaterial = Handle(node.FallMaterial),
                SprayMaterial = Handle(node.SprayMaterial),
                CarveId = StringName.Of(node.CarveId),
                SectionLength = node.SectionLength,
                CrossSegments = node.CrossSegments,
                UvLength = node.UvLength,
                MinSpeed = node.MinSpeed,
                MaxSpeed = node.MaxSpeed,
                SpeedPerSqrtSlope = node.SpeedPerSqrtSlope,
                SlopeWindow = node.SlopeWindow,
                FallSlope = node.FallSlope,
                FallMinHeight = node.FallMinHeight,
                BankWidth = node.BankWidth,
                ShoreLift = node.ShoreLift,
                EnforceDownhill = node.EnforceDownhill,
                Spray = node.Spray,
                Visible = node.Visible,
            };
        }
    }

    extension(SpineModel)
    {
        /// <summary>The settings of a sprite on the canvas. What it plays belongs to the entity.</summary>
        /// <param name="node">The node.</param>
        public static SpineModel From(SpineSprite node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new SpineModel { Data = node.SkeletonDataRes, Scale = 1f, Physics = Spine.Physics.Update };
        }

        /// <summary>The settings of <paramref name="node"/>. What it plays belongs to the entity.</summary>
        /// <param name="node">The node.</param>
        public static SpineModel From(SpineNode node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new SpineModel
            {
                Folder = node.Folder,
                Scale = node.SpineScale,
                ZSpacing = node.ZSpacing,
                Physics = node.UpdateType,
                CastsShadows = node.CastShadows,
                ShadowAlphaThreshold = node.ShadowAlphaThreshold,
                Billboard = node.Billboard,
            };
        }
    }

    extension(SpotLightSource)
    {
        /// <summary>The settings of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static SpotLightSource From(SpotLight3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new SpotLightSource
            {
                Color = node.Color,
                Energy = node.Energy,
                Range = node.Range,
                InnerConeAngle = node.InnerConeAngle,
                OuterConeAngle = node.OuterConeAngle,
                Shadow = LightShadow.From(node),
            };
        }
    }

    extension(SprayCards)
    {
        /// <summary>What <paramref name="node"/> is.</summary>
        /// <param name="node">The node.</param>
        public static SprayCards From(SprayCards3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new SprayCards(River.Handle(node.Material))
            {
                Extents = node.Extents,
                Count = node.Count,
                CardSize = node.CardSize,
                Drift = node.Drift,
                Seed = node.Seed,
                Visible = node.Visible,
            };
        }
    }

    extension(Sprite)
    {
        /// <summary>What <paramref name="node"/> shows, without what it has from the nodes above it.</summary>
        /// <param name="node">The node.</param>
        public static Sprite From(Sprite2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var whole = node is { RegionEnabled: false, Hframes: 1, Vframes: 1 };
            return new Sprite(node.Texture is { } texture ? ResourceHandle.Of(texture) : default)
            {
                Region = whole || node.Texture is null ? default : node.SourceRect,
                Offset = node.Offset,
                Color = Sprite.Mix(node.Modulate * node.SelfModulate),
                Centered = node.Centered,
                FlipH = node.FlipH,
                FlipV = node.FlipV,
                Visible = node.Visible,
            };
        }
    }

    extension(Terrain)
    {
        /// <summary>What <paramref name="node"/> is.</summary>
        /// <param name="node">The node.</param>
        /// <exception cref="ArgumentException">It has no data.</exception>
        public static Terrain From(Terrain3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new Terrain(ResourceHandle.Of(node.Data ?? throw new ArgumentException("The node has no data.", nameof(node))), Of(node.Material))
            {
                WaterMaterial = Of(node.WaterMaterial),
                LodBias = node.LodBias,
                MacroTexture = node.MacroTextureEnabled,
                MacroTextureResolution = node.MacroTextureResolution,
                Visible = node.Visible,
            };

            static ResourceHandle<Material> Of(Material? material) => material is null ? default : ResourceHandle.Of(material);
        }
    }

    extension(TileMap)
    {
        /// <summary>A map with the cells and settings of a node.</summary>
        /// <param name="layer">The node.</param>
        public static TileMap From(TileMapLayer layer)
        {
            ArgumentNullException.ThrowIfNull(layer);
            var map = (TileMap)layer.Map.Duplicate();
            map.YSortEnabled = layer.YSortEnabled;
            return map;
        }
    }

    extension(TreeInstance)
    {
        /// <summary>The tree that <paramref name="node"/> is, with a species of its own.</summary>
        /// <param name="node">The node.</param>
        public static TreeInstance From(Tree3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var species = new TreeSpecies
            {
                Options = node.Options,
                Preset = node.Preset,
                Seeds = node.Seed >= 0 ? [node.Seed] : [],
                Style = node.Style,
                Baked = node.BakedMesh is { } baked ? [baked] : [],
                BarkMaterial = node.BarkMaterial,
                LeafMaterial = node.LeafMaterial,
            };
            return new TreeInstance(ResourceHandle.Of(species))
            {
                Lod1Distance = node.Lod1Distance,
                Lod2Distance = node.Lod2Distance,
                MaxDistance = node.MaxDistance,
                Collision = node.Collision,
                CastsShadows = node.CastShadows,
                Visible = node.Visible,
            };
        }
    }

    extension(UiPanel)
    {
        /// <summary>The settings of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static UiPanel From(UiPanel3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new UiPanel(node.Resolution)
            {
                DpScale = node.DpScale,
                PixelSize = node.PixelSize,
                Background = new Color(node.Background.R / 255f, node.Background.G / 255f, node.Background.B / 255f),
                Transparent = node.Transparent,
                Shaded = node.Shaded,
                Brightness = node.Brightness,
                IgnoreExposure = node.IgnoreExposure,
                UpdateMode = node.UpdateMode,
                MaxUpdateDistance = node.MaxUpdateDistance,
                InputMode = node.InputMode switch
                {
                    PanelInputMode.Mouse => MainframeEngine.PanelInputMode.Mouse,
                    PanelInputMode.Crosshair => MainframeEngine.PanelInputMode.Crosshair,
                    _ => MainframeEngine.PanelInputMode.None,
                },
                MaxInteractDistance = node.MaxInteractDistance,
                RequireLineOfSight = node.RequireLineOfSight,
                ClickAction = node.ClickAction,
            };
        }
    }

    extension(VisibilityRange)
    {
        /// <summary>The range of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static VisibilityRange From(GeometryInstance3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var fades = node.VisibilityRangeFadeMode == VisibilityRangeFadeMode.Self;
            return new VisibilityRange(node.VisibilityRangeBegin, node.VisibilityRangeEnd)
            {
                BeginMargin = fades ? node.VisibilityRangeBeginMargin : 0f,
                EndMargin = fades ? node.VisibilityRangeEndMargin : 0f,
            };
        }
    }

    extension(BodyJoint2D)
    {
        /// <summary>What <paramref name="node"/> is, between no bodies.</summary>
        /// <param name="node">One of the engine's joints.</param>
        /// <exception cref="ArgumentException">It is of a type without a counterpart.</exception>
        public static BodyJoint2D From(Joint2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var joint = new BodyJoint2D
            {
                Enabled = node.Enabled,
                BodiesCollide = !node.DisableCollision,
                Stiffness = node.ConstraintHertz,
                Damping = node.ConstraintDampingRatio,
                BreakForce = node.BreakForce,
                BreakTorque = node.BreakTorque,
            };
            switch (node)
            {
                case PinJoint2D pin:
                    joint.Axis = BodyJoint3D.AxisOf(pin.AngularLimitEnabled, pin.AngularLimitLower, pin.AngularLimitUpper, pin.MotorEnabled, pin.MotorTargetVelocity, pin.MotorMaxTorque,
                        pin.SpringEnabled, pin.SpringTargetAngle, pin.SpringHertz, pin.SpringDampingRatio);
                    break;
                case DampedSpringJoint2D spring:
                    (joint.Kind, joint.AnchorB) = (JointKind2D.Spring, new Vector2(0f, spring.Length));
                    joint.Axis = JointAxis.Between(0f, spring.Length).WithSpring(spring.SpringHertz, spring.SpringDampingRatio, spring.RestLength);
                    break;
                case SliderJoint2D slider:
                    joint.Kind = JointKind2D.Slider;
                    joint.Axis = BodyJoint3D.AxisOf(slider.UseLimit, slider.LowerTranslation, slider.UpperTranslation, slider.MotorEnabled, slider.MotorTargetVelocity, slider.MotorMaxForce,
                        slider.SpringEnabled, slider.SpringTargetTranslation, slider.SpringHertz, slider.SpringDampingRatio);
                    break;
                case GrooveJoint2D groove:
                    (joint.Kind, joint.AnchorB) = (JointKind2D.Groove, new Vector2(0f, MathF.Min(groove.InitialOffset, groove.Length)));
                    joint.Axis = JointAxis.Between(0f, groove.Length);
                    break;
                case WeldJoint2D:
                    joint.Kind = JointKind2D.Weld;
                    break;
                case WheelJoint2D wheel:
                    joint.Kind = JointKind2D.Wheel;
                    joint.Axis = BodyJoint3D.AxisOf(wheel.UseLimit, wheel.LowerTranslation, wheel.UpperTranslation, wheel.MotorEnabled, wheel.MotorTargetVelocity, wheel.MotorMaxTorque,
                        wheel.SpringEnabled, 0f, wheel.SpringHertz, wheel.SpringDampingRatio);
                    break;
                case MotorJoint2D:
                    joint.Kind = JointKind2D.Pull;
                    break;
                default:
                    throw new ArgumentException($"{node.GetType().Name} has no counterpart.", nameof(node));
            }

            return joint;
        }
    }

    extension(JointPull2D)
    {
        /// <summary>What <paramref name="node"/> does.</summary>
        /// <param name="node">The node.</param>
        public static JointPull2D From(MotorJoint2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new JointPull2D
            {
                Offset = node.LinearOffset,
                Angle = node.AngularOffset,
                Frequency = node.LinearHertz,
                Damping = node.LinearDampingRatio,
                MaxForce = node.MaxSpringForce,
                TurnFrequency = node.AngularHertz,
                TurnDamping = node.AngularDampingRatio,
                MaxTorque = node.MaxSpringTorque,
                Velocity = node.LinearVelocity,
                Spin = node.AngularVelocity,
                VelocityMaxForce = node.MaxVelocityForce,
                SpinMaxTorque = node.MaxVelocityTorque,
            };
        }

        /// <summary>The give of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static JointPull2D From(WeldJoint2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new JointPull2D { Frequency = node.LinearHertz, Damping = node.LinearDampingRatio, TurnFrequency = node.AngularHertz, TurnDamping = node.AngularDampingRatio };
        }
    }

    extension(BodyJoint3D)
    {
        /// <summary>What <paramref name="node"/> is, between no bodies.</summary>
        /// <param name="node">One of the engine's joints.</param>
        /// <exception cref="ArgumentException">It is of a type without a counterpart.</exception>
        public static BodyJoint3D From(Joint3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var joint = new BodyJoint3D
            {
                Enabled = node.Enabled,
                BodiesCollide = !node.ExcludeNodesFromCollision,
                BreakForce = node.BreakForce,
                BreakTorque = node.BreakTorque,
            };
            switch (node)
            {
                case PinJoint3D:
                    break;
                case HingeJoint3D hinge:
                    joint.Kind = JointKind3D.Hinge;
                    joint.Axis = BodyJoint3D.AxisOf(hinge.UseLimit, float.DegreesToRadians(hinge.LowerAngleDegrees), float.DegreesToRadians(hinge.UpperAngleDegrees), hinge.MotorEnabled, hinge.MotorTargetVelocity, hinge.MotorMaxTorque,
                        hinge.SpringEnabled, float.DegreesToRadians(hinge.SpringTargetAngleDegrees), hinge.SpringFrequency, hinge.SpringDampingRatio);
                    break;
                case SliderJoint3D slider:
                    joint.Kind = JointKind3D.Slider;
                    joint.SliderTurns = slider.AllowTwist;
                    joint.Axis = BodyJoint3D.AxisOf(slider.UseLimit, slider.LowerDistance, slider.UpperDistance, slider.MotorEnabled, slider.MotorTargetVelocity, slider.MotorMaxForce,
                        slider.SpringEnabled, slider.SpringTargetPosition, slider.SpringFrequency, slider.SpringDampingRatio);
                    break;
                case ConeTwistJoint3D cone:
                    (joint.Kind, joint.Swing, joint.Twist) = (JointKind3D.Cone, float.DegreesToRadians(cone.SwingSpanDegrees), float.DegreesToRadians(cone.TwistSpanDegrees));
                    break;
                case DistanceJoint3D distance:
                    (joint.Kind, joint.AnchorB) = (JointKind3D.Distance, distance.AnchorB);
                    joint.Axis = JointAxis.Between(distance.MinLength, distance.MaxLength).WithSpring(distance.SpringFrequency, distance.SpringDampingRatio, distance.RestLength);
                    break;
                case WeldJoint3D:
                    joint.Kind = JointKind3D.Weld;
                    break;
                case Generic6DofJoint3D:
                    joint.Kind = JointKind3D.Axes;
                    break;
                default:
                    throw new ArgumentException($"{node.GetType().Name} has no counterpart.", nameof(node));
            }

            return joint;
        }
    }

    extension(JointAxes3D)
    {
        /// <summary>The axes of <paramref name="node"/>.</summary>
        /// <param name="node">The node.</param>
        public static JointAxes3D From(Generic6DofJoint3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new JointAxes3D
            {
                X = BodyJoint3D.AxisOf(node.LinearXMode, node.LinearXLower, node.LinearXUpper, node.LinearXMotorEnabled, node.LinearXMotorTargetVelocity, node.LinearXMotorMaxForce,
                    node.LinearXSpringEnabled, node.LinearXSpringTarget, node.LinearXSpringFrequency, node.LinearXSpringDampingRatio),
                Y = BodyJoint3D.AxisOf(node.LinearYMode, node.LinearYLower, node.LinearYUpper, node.LinearYMotorEnabled, node.LinearYMotorTargetVelocity, node.LinearYMotorMaxForce,
                    node.LinearYSpringEnabled, node.LinearYSpringTarget, node.LinearYSpringFrequency, node.LinearYSpringDampingRatio),
                Z = BodyJoint3D.AxisOf(node.LinearZMode, node.LinearZLower, node.LinearZUpper, node.LinearZMotorEnabled, node.LinearZMotorTargetVelocity, node.LinearZMotorMaxForce,
                    node.LinearZSpringEnabled, node.LinearZSpringTarget, node.LinearZSpringFrequency, node.LinearZSpringDampingRatio),
                TurnX = BodyJoint3D.AxisOf(node.AngularXMode, float.DegreesToRadians(node.AngularXLowerDegrees), float.DegreesToRadians(node.AngularXUpperDegrees), node.AngularXMotorEnabled, node.AngularXMotorTargetVelocity, node.AngularXMotorMaxTorque,
                    node.AngularXSpringEnabled, float.DegreesToRadians(node.AngularXSpringTargetDegrees), node.AngularXSpringFrequency, node.AngularXSpringDampingRatio),
                TurnY = BodyJoint3D.AxisOf(node.AngularYMode, float.DegreesToRadians(node.AngularYLowerDegrees), float.DegreesToRadians(node.AngularYUpperDegrees), node.AngularYMotorEnabled, node.AngularYMotorTargetVelocity, node.AngularYMotorMaxTorque,
                    node.AngularYSpringEnabled, float.DegreesToRadians(node.AngularYSpringTargetDegrees), node.AngularYSpringFrequency, node.AngularYSpringDampingRatio),
                TurnZ = BodyJoint3D.AxisOf(node.AngularZMode, float.DegreesToRadians(node.AngularZLowerDegrees), float.DegreesToRadians(node.AngularZUpperDegrees), node.AngularZMotorEnabled, node.AngularZMotorTargetVelocity, node.AngularZMotorMaxTorque,
                    node.AngularZSpringEnabled, float.DegreesToRadians(node.AngularZSpringTargetDegrees), node.AngularZSpringFrequency, node.AngularZSpringDampingRatio),
            };
        }
    }

    extension(ParticleEffect2D)
    {
        /// <summary>
        /// The settings of <paramref name="node"/>, with the same texture and material. Its amount ratio belongs to the entity (<see cref="Ecs.ParticleEmitter2D"/>).
        /// </summary>
        /// <param name="node">The node.</param>
        public static ParticleEffect2D From(GpuParticles2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new ParticleEffect2D
            {
                Texture = node.Texture,
                ProcessMaterial = node.ProcessMaterial,
                SimulationTarget = node.SimulationTarget,
                Amount = node.Amount,
                Lifetime = node.Lifetime,
                OneShot = node.OneShot,
                Preprocess = node.Preprocess,
                Explosiveness = node.Explosiveness,
                LocalCoords = node.LocalCoords,
                VisibilityRect = node.VisibilityRect,
            };
        }
    }

    extension(ParticleEffect3D)
    {
        /// <summary>
        /// The settings of <paramref name="node"/>, with the same materials and mesh. Its speed, its amount ratio and its seed belong to the entity
        /// (<see cref="Ecs.ParticleEmitter3D"/>).
        /// </summary>
        /// <param name="node">The node.</param>
        public static ParticleEffect3D From(GpuParticles3D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new ParticleEffect3D
            {
                ProcessMaterial = node.ProcessMaterial,
                SimulationTarget = node.SimulationTarget,
                DrawPass1 = node.DrawPass1,
                MaterialOverride = node.MaterialOverride,
                DrawOrder = node.DrawOrder,
                Amount = node.Amount,
                Lifetime = node.Lifetime,
                OneShot = node.OneShot,
                Preprocess = node.Preprocess,
                Explosiveness = node.Explosiveness,
                Randomness = node.Randomness,
                FixedFps = node.FixedFps,
                Interpolate = node.Interpolate,
                LocalCoords = node.LocalCoords,
                VisibilityAabb = node.VisibilityAabb,
            };
        }
    }

    extension(CameraView2D)
    {
        /// <summary>The settings of a node.</summary>
        /// <param name="node">The node.</param>
        public static CameraView2D From(Camera2D node)
        {
            ArgumentNullException.ThrowIfNull(node);
            return new CameraView2D
            {
                Zoom = node.Zoom,
                Offset = node.Offset,
                LimitMin = node.LimitEnabled ? new Vector2(node.LimitLeft, node.LimitTop) : new CameraView2D().LimitMin,
                LimitMax = node.LimitEnabled ? new Vector2(node.LimitRight, node.LimitBottom) : new CameraView2D().LimitMax,
                LimitSmoothed = node.LimitSmoothed,
                Smoothing = node.PositionSmoothingEnabled ? node.PositionSmoothingSpeed : 0f,
                RotationSmoothing = node.RotationSmoothingEnabled ? node.RotationSmoothingSpeed : 0f,
                Rotates = !node.IgnoreRotation,
                AnchorMode = node.AnchorMode,
                DragHorizontal = node.DragHorizontalEnabled,
                DragVertical = node.DragVerticalEnabled,
                DragMin = new Vector2(node.DragLeftMargin, node.DragTopMargin),
                DragMax = new Vector2(node.DragRightMargin, node.DragBottomMargin),
            };
        }
    }

    private static ResourceHandle<T> Handle<T>(T? resource)
        where T : Resource => resource is null ? default : ResourceHandle.Of(resource);
}

/// <summary>The second thing that a <see cref="LightProbeVolume"/> becomes.</summary>
internal static class BakesOfNodes
{
    extension(LightProbeBake)
    {
        /// <summary>What <paramref name="node"/> bakes, without the terrain it names.</summary>
        /// <param name="node">The node.</param>
        public static LightProbeBake From(LightProbeVolume node)
        {
            ArgumentNullException.ThrowIfNull(node);
            var settings = new LightProbeBakeSettings
            {
                Layout = node.Layout,
                ProbeSpacing = node.ProbeSpacing,
                LayerHeights = node.LayerHeights,
                RaysPerProbe = node.RaysPerProbe,
                Bounces = node.Bounces,
                Relight = node.Relight,
                RelightRays = node.RelightRays,
                RelightProbesPerFrame = node.RelightProbesPerFrame,
                RebakeProbesPerFrame = node.RebakeProbesPerFrame,
            };
            return new LightProbeBake(ResourceHandle.Of(settings)) { Size = node.Size, WhenStale = node.BakeWhenStale };
        }
    }
}
