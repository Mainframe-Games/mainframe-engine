using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Water that reads the scene behind it (ADR 0173): the water-scene pipeline layout (set 0 the frame set without its sampled
/// images, <see cref="FrameContext.LeanSetLayout"/>; sets 1-2 the mesh layout's; set 3 = the view's
/// <see cref="WaterSceneTextures"/> copy), its fallback set 3 (a white 1×1, for spray cards in
/// views without a copy), and the push block the water-scene shaders read (<c>include/water_scene.slang</c>).
/// </summary>
internal sealed unsafe partial class MeshRenderer
{
    private DescriptorSetLayout _sceneSetLayout;
    private PipelineLayout _waterScenePipelineLayout;
    private DescriptorPool _sceneFallbackPool;
    private DescriptorSet _sceneFallbackSet;
    private GpuBuffer _noSurf = null!; // binding 2 without a Surf

    /// <summary>The TAA reactivity refracting water writes (the scene alpha becomes 1 − this): ripples and SSR keep some history.</summary>
    internal const float WaterSceneReactivity = 0.85f;

    /// <summary>Set 3 of the water-scene pipelines: the copy (combined image sampler), its fp32 level-0 depth (sampled image) and the cells of a <see cref="SurfWater"/>.</summary>
    internal DescriptorSetLayout SceneSetLayout => _sceneSetLayout;

    /// <summary>Screen-space reflection quality of refracting water (<see cref="RenderServer.WaterSsr"/>).</summary>
    internal WaterSsrQuality WaterSsr { get; set; } = WaterSsrQuality.Low;

    /// <summary>How far water's screen-space reflections reach, in metres (<see cref="RenderServer.WaterSsrMaxDistance"/>; 0 = the screen edge).</summary>
    internal float WaterSsrMaxDistance { get; set; }

    /// <summary>The simulated water in the ocean of the world that is drawn.</summary>
    internal SurfPatch Surf { get; set; }

    /// <summary>The cells of <see cref="Surf"/>, or a buffer that is never read.</summary>
    internal GpuBuffer SurfCells => Surf.Cells?.Buffer ?? _noSurf;

    /// <summary>The first or the second buffer of the tracks in the sand of <see cref="Surf"/>, or one that is never read.</summary>
    internal GpuBuffer SurfRelief(int index) => Surf.Relief?[index].Buffer ?? _noSurf;

    private void CreateWaterSceneResources()
    {
        _sceneSetLayout = PipelineBuilder.CreateSetLayout(_ctx,
            [
                new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
                new DescriptorSetLayoutBinding { Binding = 1, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
                new DescriptorSetLayoutBinding { Binding = 2, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = FrameContext.PushConstantStages },
            ],
            "water scene set 3");
        // ADR 0299: set 0 without the terrain macro and SSR bindings, which keeps the fragment stage at 16 sampled images with the copy.
        _waterScenePipelineLayout = _ctx.Frame.CreatePipelineLayout(_shadowDescriptors, [_materialLayout, _sceneSetLayout], "mesh (water scene)",
            lean: true);
        _noSurf = GpuBuffer.Create(_ctx, 16, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.DeviceLocal);
        _sceneFallbackPool = PipelineBuilder.CreatePool(_ctx, 1,
            [
                new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 1 },
                new DescriptorPoolSize { Type = DescriptorType.SampledImage, DescriptorCount = 1 },
                new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = 1 },
            ], "water scene fallback");
        _sceneFallbackSet = PipelineBuilder.AllocateSet(_ctx, _sceneFallbackPool, _sceneSetLayout, "water scene fallback");
        PipelineBuilder.WriteImage(_ctx, _sceneFallbackSet, 0, new DescriptorImageInfo
        {
            Sampler = _whiteLinear.Sampler,
            ImageView = _whiteLinear.View,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
        });
        PipelineBuilder.WriteSampledImage(_ctx, _sceneFallbackSet, 1, new DescriptorImageInfo
        {
            ImageView = _whiteLinear.View,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
        });
        PipelineBuilder.WriteStorageBuffer(_ctx, _sceneFallbackSet, 2, new DescriptorBufferInfo(_noSurf.Handle, 0, Vk.WholeSize));
    }

    private void DisposeWaterSceneResources()
    {
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_sceneFallbackPool));
        _noSurf.Dispose();
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_waterScenePipelineLayout));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_sceneSetLayout));
    }

    /// <summary>True for shader sets drawn with the water-scene pipeline layout.</summary>
    internal static bool UsesSceneLayout(ShaderSetId shaders) => shaders is ShaderSetId.MeshWaterScene or ShaderSetId.MeshSpray or ShaderSetId.MeshDepthWaterScene;

    /// <summary>
    /// Binds sets 2 (the material's) and 3 (the view's copy, or the fallback) with the water-scene layout and pushes the
    /// material's block for a water-scene draw run. The caller has bound the lean variant of set 0
    /// (<see cref="FrameContext.BindLean"/>).
    /// </summary>
    private void BindWaterScene(CommandBuffer cb, MeshViewDraws view, MaterialGpu material)
    {
        var vk = _ctx.Vk;
        var sets = stackalloc DescriptorSet[2];
        sets[0] = material.Set;
        sets[1] = view.Scene?.WaterSet ?? _sceneFallbackSet;
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _waterScenePipelineLayout, 2, 2, sets, 0, null);

        var push = WaterScenePush.For(material.Material, view.Scene, WaterSsr, WaterSsrMaxDistance);
        if (view.Scene is not null && ReferenceEquals(material.Material, Surf.Ocean))
            (push.SurfPlace, push.SurfGrid, push.SurfBed) = (Surf.Place, Surf.Grid, Surf.Bed);
        push.Ssr.Y = Surf.Level;
        vk.CmdPushConstants(cb, _waterScenePipelineLayout, FrameContext.PushConstantStages, 0, WaterScenePush.Size, &push);
    }

    /// <summary>The push block of <c>include/water_scene.slang</c> (112 bytes).</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct WaterScenePush
    {
        public Vector4 Refraction; // strength, blur, the last level the blur scales to (5 at most), 1 with the view's copy
        public Vector4 Caustics;   // 1 / scale, strength, max depth, 1 for SSR
        public Vector4 Ssr;        // Hi-Z iteration budget, SurfPatch.Level, max distance (0 = the screen edge), thickness
        public Vector4 Extra;      // TAA reactivity, the copy's last level, 1 - ReflectionRipple, 1 - GlintStrength
        public Vector4 SurfPlace;  // SurfPatch.Place
        public Vector4 SurfGrid;   // SurfPatch.Grid
        public Vector4 SurfBed;    // SurfPatch.Bed

        public const uint Size = 112;

        /// <summary>
        /// The Hi-Z iteration budget, 0, the distance cap (m; 0 = to the screen edge) and the thickness (m) of a quality (ADR
        /// 0299; Off: no trace): Low 32 iterations and 0.5 m, High 64 and 0.35 m.
        /// </summary>
        public static Vector4 SsrSettings(WaterSsrQuality quality) => quality switch
        {
            WaterSsrQuality.High => new Vector4(64f, 0f, 0f, 0.35f),
            WaterSsrQuality.Low => new Vector4(32f, 0f, 0f, 0.5f),
            _ => Vector4.Zero,
        };

        /// <summary><see cref="SsrSettings(WaterSsrQuality)"/> capped at <paramref name="maxDistance"/> metres along the ray (0: the screen edge).</summary>
        public static Vector4 SsrSettings(WaterSsrQuality quality, float maxDistance)
        {
            var tier = SsrSettings(quality);
            return tier.X > 0f ? tier with { Z = MathF.Max(maxDistance, 0f) } : tier;
        }

        /// <summary>The last level refraction's blur scales to in a chain of <paramref name="mipCount"/> levels: today's look on any chain.</summary>
        public static float RefractionTop(int mipCount) => Math.Min(mipCount, WaterSceneTextures.RefractionLevels) - 1;

        public static WaterScenePush For(Material material, WaterSceneTextures? scene, WaterSsrQuality quality, float maxDistance = 0f)
        {
            var push = new WaterScenePush
            {
                Refraction = new Vector4(0f, 0f, scene is null ? 0f : RefractionTop(scene.MipCount), scene is null ? 0f : 1f),
                Ssr = SsrSettings(quality, maxDistance),
                Extra = new Vector4(WaterSceneReactivity, scene is null ? 0f : scene.MipCount - 1, 0f, 0f),
            };
            if (material is WaterMaterial3D water)
            {
                push.Refraction.X = MathF.Max(water.RefractionStrength, 0f);
                push.Refraction.Y = Math.Clamp(water.RefractionRoughness, 0f, 1f);
                push.Caustics = new Vector4(1f / MathF.Max(water.CausticsScale, 0.01f), MathF.Max(water.CausticsStrength, 0f),
                    MathF.Max(water.CausticsMaxDepth, 0.01f), water.ScreenSpaceReflections && quality != WaterSsrQuality.Off ? 1f : 0f);
                push.Extra.Z = 1f - Math.Clamp(water.ReflectionRipple, 0f, 1f);
                push.Extra.W = 1f - Math.Clamp(water.GlintStrength, 0f, 1f);
            }

            return push;
        }
    }
}
