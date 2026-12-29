using System.Text.Json;
using MainframeEngine;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

// Content paths resolve against the output folder (ContentPaths, AssetDatabase.Current), not the working directory.
var options = HostOptions.Parse(args);
Directory.CreateDirectory(options.OutputDirectory);
if (options.PipelineCacheDirectory is not null)
    Environment.SetEnvironmentVariable(PipelineCache.DirectoryVariable, options.PipelineCacheDirectory);

// G15: the renderer's simulated device loss escapes Run like a real one; the scene checks the report and shuts down.
if (options.Scene == "device-lost")
{
    using var lostGame = new DeviceLostScene(options);
    VulkanDeviceLostException? lost = null;
    try
    {
        lostGame.Run();
    }
    catch (VulkanDeviceLostException e)
    {
        lost = e;
    }

    lostGame.CloseAfterLoss(lost);
    return WriteResult(lostGame.Result, ExitCode.Ok);
}

if (options.Scene == "gamehost")
{
    var (gameHostExit, gameHostResult) = GameHostRun.Run(options);
    return WriteResult(gameHostResult, gameHostExit);
}

RenderTestGame game = options.Scene switch
{
    "lit-shapes" => new LitShapesScene(options),
    "multi-light" => new MultiLightScene(options),
    "mouse-look" => new MouseLookScene(options),
    "spine" => new SpineScene(options),
    "spine-no-shadows" => new SpineNoShadowsScene(options),
    "spine-small-scale" => new SpineSmallScaleScene(options),
    "spine-2d" => new Spine2DScene(options),
    "spine-shadow" => new SpineShadowScene(options, SpineModel.DefaultShadowAlphaThreshold),
    "spine-shadow-quads" => new SpineShadowScene(options, 0f),
    "spine-shadow-spot" => new SpineShadowLightsScene(options, omni: false),
    "spine-shadow-omni" => new SpineShadowLightsScene(options, omni: true),
    "spine-billboard" => new SpineBillboardScene(options, yaw: 0f),
    "spine-billboard-yaw" => new SpineBillboardScene(options, yaw: 55f),
    "showcase" => new ShowcaseScene(options),
    "color-pipeline" => new ColorPipelineScene(options),
    "physics" => new PhysicsScene(options),
    "physics-debug" => new PhysicsDebugScene(options),
    "physics-joints" => new PhysicsJointsScene(options),
    "sky-grid" => new SkyGridScene(options),
    "materials" => new MaterialsScene(options),
    "outline" => new OutlineScene(options),
    "subviewport-capture" => new SubViewportCaptureScene(options),
    "subviewport-post" => new SubViewportPostScene(options),
    "viewport-material" => new ViewportMaterialScene(options),
    "offscreen-views" => new OffscreenViewsScene(options),
    "gltf" => new GltfScene(options),
    "instances" => new InstancesScene(options),
    "picking" => new PickingScene(options),
    "edit-mode" => new EditModeScene(options),
    "tool-shell" => new ToolShellScene(options),
    _ when options.Scene.StartsWith("studio-", StringComparison.Ordinal) => new StudioScene(options, options.Scene["studio-".Length..]),
    "ui-hud" => new UiHudScene(options),
    "ui-markers" => new UiMarkersScene(options),
    "ui-panel3d" => new UiPanel3DScene(options),
    "canvas" => new CanvasScene(options),
    "canvas-post" => new CanvasPostScene(options),
    "canvas-many-lights" => new CanvasManyLightsScene(options),
    "ui-effects" => new UiDocumentScene(options, "Assets/UI/effects.rml"),
    "ui-widgets" => new UiDocumentScene(options, "Assets/UI/widgets/demo.rml"),
    "ui-text" => new UiDocumentScene(options, "Assets/UI/text.rml"),
    "ui-region" => new UiRegionScene(options),
    "ui-preload" => new UiPreloadScene(options),
    "ui-scaling" => new UiScalingScene(options),
    "loading-screen" => new LoadingScreenScene(options),
    "ui-settings-menu" => new SettingsMenuScene(options),
    "ui-crash-prompt" => new CrashPromptScene(options),
    "csm" => new CsmScene(options),
    "shadow-pcf" => new ShadowPcfScene(options),
    "shadow-opacity" => new ShadowOpacityScene(options),
    "glow" => new GlowScene(options),
    "shadow-lights" => new ShadowLightsScene(options),
    "light-selection" => new LightSelectionScene(options),
    "clustered-lights" => new ClusteredLightsScene(options),
    // #440: the same scene at the world's origin, 50 km out and where the render origin moves (--count).
    "render-origin" => new RenderOriginScene(options),
    "render-origin-taa" => new RenderOriginScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    "shadow-cutout" => new ShadowCutoutScene(options),
    "sprite-billboard" => new SpriteBillboardScene(options),
    "spatial-shaders" => new SpatialShaderScene(options),
    // ADR 0205: the same under TAA (the depth prepass and velocity of spatial shaders).
    "spatial-shaders-taa" => new SpatialShaderScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    // Issue #262: back faces of an opaque Cull.Disabled spatial shader, with and without the depth prepass.
    "spatial-cull" => new SpatialCullScene(options),
    "spatial-cull-taa" => new SpatialCullScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    // Issue #312 (ADR 0308): global shader parameters in every pass; the TAA variant adds the depth prepass, the alloc one
    // sets a global every frame.
    "spatial-globals" => new SpatialGlobalsScene(options),
    "spatial-globals-taa" => new SpatialGlobalsScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    "spatial-globals-alloc" => new SpatialGlobalsScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }, animate: true),
    "label3d" => new Label3DScene(options),
    "label3d-layout" => new Label3DLayoutScene(options),
    "label3d-batch" => new Label3DBatchScene(options),
    "label3d-exposure" => new Label3DExposureScene(options),
    "gizmos" => new GizmoScene(options),
    "grid-analytic" => new GridAnalyticScene(options),
    "world-lines" => new WorldLinesScene(options),
    "gizmos-taa" => new GizmoScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    "particles-campfire" => new ParticleCampfireScene(options),
    "particles-rain" => new ParticleRainScene(options),
    "particles-stress" => new ParticleStressScene(options),
    "particles-gpu-match" => new ParticleGpuScene(options, ParticleGpuCheck.Match),
    "particles-gpu-preprocess" => new ParticleGpuScene(options, ParticleGpuCheck.Preprocess),
    "particles-gpu-draw" => new ParticleGpuScene(options, ParticleGpuCheck.Draw),
    "particles-gpu-resize" => new ParticleGpuScene(options, ParticleGpuCheck.Resize),
    "particles-gpu-oneshot" => new ParticleGpuScene(options, ParticleGpuCheck.OneShot),
    "particles-gpu-sort" => new ParticleGpuScene(options, ParticleGpuCheck.Sort),
    "particles-gpu-emit" => new ParticleGpuScene(options, ParticleGpuCheck.Emit),
    "particles-million" => new ParticleGpuScene(options, ParticleGpuCheck.Million),
    "particles-sorted-smoke" => new ParticleSortedSmokeScene(options),
    "particles-2d" => new Particle2DScene(options, Particle2DCheck.Golden),
    "particles-2d-match" => new Particle2DScene(options, Particle2DCheck.Match),
    "particles-2d-draw" => new Particle2DScene(options, Particle2DCheck.Draw),
    "polygon2d-skin" => new Polygon2DSkinScene(options),
    "animated-sprite" => new AnimatedSpriteScene(options),
    "sprite-order" => new SpriteOrderScene(options),
    "canvas-parts" => new CanvasPartsScene(options),
    "navigation" => new NavigationScene(options),
    "tiles" => new TilesScene(options),
    "tiles-seam" => new TilesScene(options, seam: true),
    "skinned" => new SkinnedScene(options),
    "skinned-crowd" => new SkinnedCrowdScene(options),
    "procedural-walk" => new ProceduralWalkScene(options),
    "compute-readback" => new ComputeReadbackScene(options, chain: false),
    "compute-chain" => new ComputeReadbackScene(options, chain: true),
    "compute-dispose" => new ComputeDisposeScene(options),
    "compute-resize" => new ComputeResizeScene(options),
    "compute-texture" => new ComputeTextureScene(options, dispose: false),
    "compute-texture-taa" => new ComputeTextureScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }, dispose: false),
    "compute-texture-dispose" => new ComputeTextureScene(options, dispose: true),
    "jobs" => new JobsScene(options),
    "gpu-instances" => new GpuInstanceScene(options),
    "multimesh-motion" => new MultiMeshMotionScene(options),
    "canvas-many-materials" => new CanvasManyMaterialsScene(options),
    "canvas-group" => new CanvasGroupScene(options),
    "canvas-texture-update" => new CanvasTextureUpdateScene(options),
    "shadow-shimmer" => new ShadowShimmerScene(options),
    "shadow-pcss" => new ShadowPcssScene(options),
    "contact-shadows" => new ContactShadowsScene(options),
    "shadow-staggered" => new ShadowStaggeredScene(options),
    "far-shadow" => new FarShadowScene(options),
    "sky-physical" => new PhysicalSkyScene(options),
    "day-night" => new DayNightScene(options),
    "clouds" => new CloudsScene(options),
    "clouds-volumetric" => new CloudsScene(options, CloudQuality.Volumetric),
    "fxaa" => new FxaaScene(options),
    "auto-exposure" => new AutoExposureScene(options),
    "auto-exposure-histogram" => new AutoExposureHistogramScene(options, histogram: true),
    "auto-exposure-average" => new AutoExposureHistogramScene(options, histogram: false),
    "pbr" => new PbrSpheresScene(options),
    "reflection-probe" => new ReflectionProbeScene(options),
    "lod" => new LodScene(options),
    "gpu-scene" => new GpuSceneScene(options),
    "gpu-scene-all" => new GpuSceneScene(options, all: true),
    "occlusion" => new OcclusionScene(options),
    "occlusion-street" => new OcclusionScene(options, street: true),
    "occlusion-street-fast" => new OcclusionScene(options, street: true, fast: true),
    "visibility-fade" => new VisibilityFadeScene(options),
    "visibility-fade-taa" => new VisibilityFadeScene(options, taa: true),
    "texture-compression" => new TextureCompressionScene(options),
    "texture-compression-decode" => new TextureCompressionScene(options, decode: true),
    "texture-requests" => new TextureRequestScene(options),
    "texture-streaming" => new TextureStreamingScene(options),
    "texture-streaming-walk" => new TextureStreamingScene(options, walk: true),
    "texture-streaming-8k" => new TextureStreaming8kScene(options),
    "far-horizon" => new FarHorizonScene(options),
    "depth-precision" => new DepthPrecisionScene(options),
    "decals" => new DecalScene(options),
    "pbr-ibl-hdr" => new HdrSkyScene(options),
    "fog" => new FogScene(options),
    "vertex-colors" => new VertexColorsScene(options),
    "multimesh" => new MultiMeshScene(options),
    "many-multimeshes" => new ManyMultiMeshesScene(options),
    "plants-come-near" => new PlantsComeNearScene(options),
    "hidden-meshes" => new HiddenMeshesScene(options),
    "streamed-land" => new StreamedLandScene(options),
    "foliage-wind" => new FoliageWindScene(options),
    "terrain" => new TerrainScene(options),
    "water" => new WaterScene(options),
    "water-refraction" => new WaterRefractionScene(options),
    "water-ssr" => new WaterSsrScene(options),
    "water-ssr-far" => new WaterSsrFarScene(options),
    "ssr-opaque" => new SsrOpaqueScene(options),
    "ssgi" => new SsgiScene(options),
    "water-fall" => new WaterFallScene(options),
    "water-underwater" => new WaterUnderwaterScene(options),
    "ocean" => new OceanScene(options, OceanTest.Strategy),
    "ocean-tiling" => new OceanScene(options, OceanTest.Tiling),
    "ocean-tiling-today" => new OceanScene(options, OceanTest.TodaysTiling),
    "ocean-wind" => new OceanScene(options, OceanTest.Wind),
    "ocean-calm" => new OceanScene(options, OceanTest.Calm),
    "ocean-today" => new OceanScene(options, OceanTest.StrategyToday),
    "ocean-surf" => new OceanScene(options, OceanTest.Surf),
    "ocean-coverage" => new OceanScene(options, OceanTest.Coverage),
    "ocean-edge" => new OceanScene(options, OceanTest.EdgeBands),
    "ocean-waves" => new OceanScene(options, OceanTest.Waves),
    "ocean-queries" => new OceanScene(options, OceanTest.Queries),
    "ocean-cracks" => new OceanScene(options, OceanTest.Cracks),
    "ocean-fly" => new OceanScene(options, OceanTest.Fly),
    "surf" => new SurfScene(options),
    "surf-tracks" => new SurfScene(options, tracks: true),
    "ocean-seams" => new OceanScene(options, OceanTest.Seams),
    "terrain-splat" => new TerrainSplatScene(options),
    "terrain-splat-compressed" => new TerrainSplatScene(options, compressed: true),
    "terrain-faceted" => new TerrainFacetedScene(options),
    "terrain-generated" => new TerrainGeneratedScene(options),
    "terrain-splat-layers" => new TerrainSplatLayersScene(options),
    "terrain-blend" => new TerrainBlendScene(options),
    "terrain-foliage" => new TerrainFoliageScene(options),
    "light-shafts" => new LightShaftsScene(options),
    "volumetric-fog" => new VolumetricFogScene(options),
    "volumetric-fog-high" => new VolumetricFogHighScene(options),
    "volumetric-fog-night" => new VolumetricFogNightScene(options),
    "velocity" => new VelocityScene(options),
    "post-copy" => new PostCopyScene(options),
    "taa-edges" => new TaaEdgesScene(options),
    "taa-edges-drift" => new TaaEdgesScene(options) { Drift = 0.006f },
    // ADR 0174: the edges at a render scale of 0.75, upscaled by TAAU or by FSR 1 (EASU + RCAS) with TAA off.
    "taau" => new TaaEdgesScene(options with
    {
        AntiAliasing = AntiAliasing.Taa,
        Scaling = Scaling3DMode.Taau,
        RenderScale = options.RenderScale ?? 0.75f,
    }),
    "fsr1" => new TaaEdgesScene(options with
    {
        AntiAliasing = options.AntiAliasing ?? AntiAliasing.None,
        Scaling = options.Scaling ?? Scaling3DMode.Fsr,
        RenderScale = options.RenderScale ?? 0.75f,
    }),
    "taau-foliage" => new FoliageWindScene(options with
    {
        AntiAliasing = AntiAliasing.Taa,
        Scaling = Scaling3DMode.Taau,
        RenderScale = options.RenderScale ?? 0.75f,
    }),
    "taa-ghost" => new TaaGhostScene(options),
    "taa-ghost-glass" => new TaaGhostScene(options) { Glass = true },
    "taa-label" => new TaaLabelScene(options),
    "taa-flicker" => new TaaFlickerScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    "taa-flicker-glass" => new TaaFlickerScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }) { Glass = true },
    "taa-glass-scene-change" => new TaaGlassSceneChangeScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    "taa-foliage" => new FoliageWindScene(options with { AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa }),
    "ssao" => new SsaoScene(options),
    "probes" => new ProbesScene(options),
    "post-grade" => new PostGradeScene(options),
    "post-dof" => new PostDofScene(options),
    "post-film" => new PostFilmScene(options),
    "tree-realistic" => new TreeScene(options, MainframeEngine.Trees.TreeStyle.Realistic),
    "tree-lowpoly" => new TreeScene(options, MainframeEngine.Trees.TreeStyle.LowPoly),
    "tree-forest" => new TreeForestScene(options),
    "tree-forest-g8e" => new TreeForestScene(options, foliageQuality: true),
    "tree-clusters" => new TreeClusterScene(options),
    "tree-impostor" => new TreeImpostorScene(options),
    "tree-voxels" => new TreeImpostorScene(options with { Count = 2 }),
    "tree-wind" => new TreeWindScene(options),
    "tree-bark" => new TreeBarkScene(options),
    "tree-species" => new TreeSpeciesScene(options),
    "tree-shadow-handoff" => new TreeShadowHandOffScene(options),
    // G8d.15: the Forest's frame in miniature, under TAAU at 0.75 as the Forest renders.
    "forest-mini" => new ForestMiniScene(options with
    {
        AntiAliasing = options.AntiAliasing ?? AntiAliasing.Taa,
        Scaling = options.Scaling ?? Scaling3DMode.Taau,
        RenderScale = options.RenderScale ?? 0.75f,
    }),
    _ => throw new ArgumentException(
        $"Unknown scene '{options.Scene}'. Known: lit-shapes, multi-light, mouse-look, spine, spine-no-shadows, spine-small-scale, spine-2d, spine-shadow, spine-shadow-quads, spine-shadow-spot, spine-shadow-omni, spine-billboard, spine-billboard-yaw, showcase, color-pipeline, " +
        "physics, physics-debug, physics-joints, procedural-walk, sky-grid, materials, outline, subviewport-capture, viewport-material, gltf, instances, picking, ui-hud, ui-markers, ui-effects, ui-widgets, ui-text, ui-region, ui-preload, ui-scaling, loading-screen, ui-settings-menu, ui-crash-prompt, device-lost, " +
        "csm, shadow-pcf, shadow-opacity, glow, shadow-lights, light-selection, clustered-lights, render-origin, render-origin-taa, shadow-cutout, sprite-billboard, spatial-shaders, spatial-shaders-taa, spatial-cull, spatial-cull-taa, label3d, label3d-layout, label3d-batch, label3d-exposure, particles-campfire, particles-rain, particles-stress, particles-gpu-match, particles-gpu-preprocess, particles-gpu-draw, particles-gpu-resize, particles-gpu-oneshot, particles-gpu-sort, particles-gpu-emit, particles-million, particles-sorted-smoke, particles-2d, particles-2d-match, particles-2d-draw, shadow-shimmer, shadow-pcss, contact-shadows, shadow-staggered, far-shadow, " +
        "sky-physical, fxaa, auto-exposure, auto-exposure-histogram, auto-exposure-average, pbr, fog, vertex-colors, multimesh, multimesh-motion, " +
        "foliage-wind, terrain, water, water-refraction, water-ssr, water-ssr-far, ssr-opaque, water-fall, terrain-splat, terrain-splat-layers, terrain-generated, terrain-blend, terrain-foliage, light-shafts, volumetric-fog, volumetric-fog-high, volumetric-fog-night, velocity, post-copy, taa-edges, taa-edges-drift, taa-ghost, taa-ghost-glass, taa-label, taa-flicker, taa-flicker-glass, taa-foliage, taau, fsr1, taau-foliage, ssao, " +
        "post-grade, post-dof, post-film, tree-realistic, tree-lowpoly, tree-forest, tree-forest-g8e, tree-clusters, tree-impostor, tree-voxels, tree-wind, tree-bark, tree-species, tree-shadow-handoff, forest-mini, gamehost."),
};

using (game)
{
    var exit = game.Run();
    return WriteResult(game.Result, exit);
}

int WriteResult(HostResult? result, ExitCode exit)
{
    if (result is null)
    {
        Console.Error.WriteLine($"Scene '{options.Scene}' did not complete (exit {exit}).");
        return 2;
    }

    // The result is written whatever the exit code, so tests can check Quit(ExitCode.Error) too.
    var json = JsonSerializer.Serialize(result with { ExitCode = (int)exit }, HostResult.JsonOptions);
    File.WriteAllText(Path.Combine(options.OutputDirectory, HostResult.FileName), json);
    return (int)exit;
}
