using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>Shader pairs mesh pipelines are built from (part of <see cref="PipelineKey"/>).</summary>
public enum ShaderSetId : byte
{
    /// <summary><c>Mesh/Mesh.vk.vert</c> + <c>Mesh/Mesh.vk.frag</c>: lit/unshaded StandardMaterial3D, HDR colour.</summary>
    MeshLit,

    /// <summary><c>Mesh/Mesh.vk.vert</c> + <c>Mesh/MeshId.vk.frag</c>: object ids into an <c>R32_UINT</c> target.</summary>
    MeshObjectId,

    /// <summary><c>Mesh/MeshOutline.vk.vert</c> + <c>Mesh/Mesh.vk.frag</c>: <see cref="OutlineMaterial3D"/> (inverted hull).</summary>
    MeshOutline,

    /// <summary>
    /// <c>Foliage/Foliage.vk.vert</c> + <c>Foliage/Foliage.vk.frag</c>: <see cref="FoliageMaterial3D"/> (vertex wind,
    /// translucency); always <see cref="VertexLayoutId.MeshInstancedExt"/>.
    /// </summary>
    MeshFoliage,

    /// <summary>
    /// <c>Water/Water.vk.vert</c> + <c>Water/Water.vk.frag</c>: <see cref="WaterMaterial3D"/> (flow normals, reflection,
    /// absorption, foam; ADR 0159); always <see cref="VertexLayoutId.MeshInstancedExt"/>.
    /// </summary>
    MeshWater,

    /// <summary>
    /// <c>Mesh/Mesh.vk.vert</c> + <c>Terrain/TerrainSplat.vk.frag</c>: <see cref="TerrainSplatMaterial3D"/>, with its own
    /// set 2 layout and pipeline layout (ADR 0156).
    /// </summary>
    MeshTerrainSplat,

    /// <summary>
    /// The depth prepass (ADR 0163) of lit, unshaded and terrain surfaces: <c>Mesh/MeshDepth.vk.vert</c> (or
    /// <c>MeshDepthExt.vk.vert</c> with vertex streams) + <c>Mesh/MeshDepth.vk.frag</c> (velocity, cutout alpha test)
    /// into the prepass render pass; previous model matrices at binding 3.
    /// </summary>
    MeshDepth,

    /// <summary>The depth prepass of <see cref="FoliageMaterial3D"/>: <c>Foliage/FoliageDepth.vk.vert</c> (wind now and a frame ago) + <c>Foliage/FoliageDepth.vk.frag</c>.</summary>
    MeshDepthFoliage,

    /// <summary><c>Impostor/Impostor.vk.vert</c> + <c>Impostor/Impostor.vk.frag</c>: <see cref="ImpostorMaterial3D"/> (ADR 0172).</summary>
    MeshImpostor,

    /// <summary>The depth prepass of <see cref="ImpostorMaterial3D"/>: <c>Impostor/ImpostorDepth.vk.vert</c> + <c>.frag</c>.</summary>
    MeshDepthImpostor,

    /// <summary>
    /// <c>Water/WaterScene.vk.vert</c> + <c>Water/WaterScene.vk.frag</c>: a refracting <see cref="WaterMaterial3D"/> (ADR 0173)
    /// in a view with a scene copy, with the water-scene pipeline layout (set 3: the copy).
    /// </summary>
    MeshWaterScene,

    /// <summary><c>Water/Water.vk.vert</c> + <c>Water/Waterfall.vk.frag</c>: <see cref="WaterfallMaterial3D"/> (ADR 0173).</summary>
    MeshWaterfall,

    /// <summary>
    /// <c>Water/Spray.vk.vert</c> + <c>Water/Spray.vk.frag</c>: <see cref="SprayMaterial3D"/> cards (ADR 0173), with the
    /// water-scene pipeline layout (soft against the scene copy).
    /// </summary>
    MeshSpray,

    /// <summary>
    /// The depth prepass of a skinned instance (ADR 0207): <c>Mesh/MeshDepthSkinned.vk.vert</c> (last frame's skinned
    /// position at binding 5 for the velocity) + <c>Mesh/MeshDepth.vk.frag</c>.
    /// </summary>
    MeshDepthSkinned,

    /// <summary>
    /// A <see cref="ShaderMaterial"/> with a spatial surface shader (ADRs 0205, 0237): the shader's colour pass SPIR-V
    /// (<see cref="PipelineKey.UserShader"/> says which), its own pipeline layout; always <see cref="VertexLayoutId.MeshInstancedExt"/>.
    /// </summary>
    MeshSpatial,

    /// <summary>The depth prepass of a spatial shader (its <c>.depth</c> SPIR-V: <c>vertex()</c> now and a frame ago).</summary>
    MeshDepthSpatial,

    /// <summary>The object-ID pass of a spatial shader (its <c>.id</c> SPIR-V: displaced, cut out like the colour pass).</summary>
    MeshObjectIdSpatial,

    /// <summary>
    /// <c>Mesh/Mesh.vk.vert</c> + <c>Terrain/TerrainFaceted.vk.frag</c>: <see cref="TerrainMaterial3D"/> (the Faceted look,
    /// G8a.4) on the shared mesh layout: the albedo slot is the surface map, the normal slot the palette.
    /// </summary>
    MeshTerrainFaceted,

    /// <summary>
    /// Water's depth and motion for an upscaler (docs/rendering/post-processing.md#dlss): <c>Water/WaterDepth.vk.vert</c> +
    /// <c>Mesh/MeshDepth.vk.frag</c>; always <see cref="VertexLayoutId.MeshInstancedExt"/>.
    /// </summary>
    MeshDepthWater,

    /// <summary>
    /// As <see cref="MeshDepthWater"/>, for refracting water that shows the simulated water of a <see cref="SurfWater"/>: <c>Water/WaterSceneDepth.vk.vert</c>,
    /// with the layout of <see cref="MeshWaterScene"/>.
    /// </summary>
    MeshDepthWaterScene,
}

/// <summary>
/// Everything that distinguishes one mesh pipeline from another: shader set, vertex layout, the material's
/// fixed-function state and the render pass. Equal keys share one <c>VkPipeline</c> (see
/// <see cref="PipelineStateCache"/>), so a thousand materials with the same state cost one pipeline.
/// </summary>
/// <param name="Shaders">Vertex + fragment shaders.</param>
/// <param name="VertexLayout">Vertex input bindings/attributes.</param>
/// <param name="Alpha">Blending and the alpha-test specialization constant.</param>
/// <param name="Cull">Faces culled (double-sided materials resolve to <see cref="CullMode.Disabled"/>).</param>
/// <param name="Mirrored">Front faces are clockwise (instances with a negative-determinant transform).</param>
/// <param name="DepthWrite">Depth writes (off for blended surfaces).</param>
/// <param name="RenderPass">The render pass (or a compatible one) the pipeline is used in.</param>
/// <param name="ExtraPass">A next pass or overlay draw: depth test less-or-equal, so it lands on the surface drawn before.</param>
/// <param name="Prepassed">
/// A colour draw of a surface the depth prepass already drew (ADR 0163): no depth writes, depth test less-or-equal, and
/// cutouts test EQUAL without their <c>discard</c> (the prepass kept only what passed the alpha test).
/// </param>
/// <param name="NoDepthTest">No depth test (<see cref="StandardMaterial3D.NoDepthTest"/>); never for the object-ID shaders.</param>
/// <param name="UserShader">
/// The user shader the pipeline runs (ADR 0205: a spatial <see cref="Shader"/>'s dense id in the mesh renderer, from 1), 0
/// for the engine's shader sets. User-shader pipelines key by it with the same state fields as the built-in ones.
/// </param>
/// <param name="DepthAndVelocity">
/// A blended surface that writes its own depth and motion vectors before TAA (<see cref="MaterialRenderState.OutputsDepthAndVelocity"/>):
/// it blends without TAA's presence mark.
/// </param>
/// <param name="Fade">
/// A fading instance's draw (#309, <see cref="Ecs.VisibilityRange"/>; <see cref="SupportsFade"/> shader sets):
/// the fragment shader dithers by the pushed fade pair (<c>include/visibility_fade.slang</c>). A prepassed one also tests
/// EQUAL, like a prepassed cutout, but keeps its discard: a stand-in coplanar with the instance it replaces has the same
/// depth, so EQUAL alone would let it cover the other's pixels.
/// </param>
/// <param name="DepthOnly">
/// Water's depth after every blended draw (#486, <see cref="MaterialGpu.DepthAfterBlended"/>): the colour pipeline's
/// vertex shader with no fragment stage and no colour writes, depth written where the surface is the closest.
/// </param>
public readonly record struct PipelineKey(
    ShaderSetId Shaders,
    VertexLayoutId VertexLayout,
    AlphaMode Alpha,
    CullMode Cull,
    bool Mirrored,
    bool DepthWrite,
    ulong RenderPass,
    bool ExtraPass = false,
    bool Prepassed = false,
    bool NoDepthTest = false,
    int UserShader = 0,
    bool DepthAndVelocity = false,
    bool Fade = false,
    bool DepthOnly = false)
{
    /// <summary>
    /// True for the shader sets with a fade variant (#309): those of <c>Mesh.vk.frag</c> (lit, unshaded, outlines) and
    /// <c>MeshDepth.vk.frag</c> (their prepass). Other sets switch at the outer edges of the fade bands.
    /// </summary>
    public static bool SupportsFade(ShaderSetId shaders) =>
        shaders is ShaderSetId.MeshLit or ShaderSetId.MeshOutline or ShaderSetId.MeshDepth or ShaderSetId.MeshDepthSkinned;

    /// <summary>
    /// The key for drawing a material's surfaces with <paramref name="shaders"/> into <paramref name="renderPass"/>.
    /// The object-ID shaders never blend (integer target) and always write depth, so blended materials share the
    /// opaque ID pipeline.
    /// </summary>
    /// <remarks>
    /// <paramref name="streams"/>: the surface draws with the second vertex stream
    /// (<see cref="VertexLayoutId.MeshInstancedExt"/>); foliage always does, the object-ID shaders never read it.
    /// </remarks>
    public static PipelineKey ForMaterial(ShaderSetId shaders, in MaterialRenderState state, bool mirrored, RenderPass renderPass,
        bool extraPass = false, bool streams = false, bool prepassed = false, int userShader = 0)
    {
        var alpha = state.Alpha;
        var depthWrite = state.DepthWrite && !prepassed;
        var noDepthTest = state.NoDepthTest;
        if (shaders is ShaderSetId.MeshObjectId or ShaderSetId.MeshObjectIdSpatial)
        {
            if (alpha == AlphaMode.Blend)
                alpha = AlphaMode.Opaque;
            depthWrite = true;
            noDepthTest = false; // picking finds what is in front, even under a no-depth-test tag
        }

        var layout = shaders switch
        {
            ShaderSetId.MeshFoliage or ShaderSetId.MeshWater or ShaderSetId.MeshDepthFoliage or ShaderSetId.MeshWaterScene
                or ShaderSetId.MeshWaterfall or ShaderSetId.MeshSpray or ShaderSetId.MeshSpatial or ShaderSetId.MeshDepthSpatial
                or ShaderSetId.MeshObjectIdSpatial or ShaderSetId.MeshDepthWater or ShaderSetId.MeshDepthWaterScene => VertexLayoutId.MeshInstancedExt,
            ShaderSetId.MeshLit or ShaderSetId.MeshDepth when streams => VertexLayoutId.MeshInstancedExt,
            _ => VertexLayoutId.MeshInstanced,
        };
        return new PipelineKey(shaders, layout, alpha, state.EffectiveCull, mirrored, depthWrite, renderPass.Handle, extraPass, prepassed,
            noDepthTest, userShader, state.OutputsDepthAndVelocity && alpha == AlphaMode.Blend);
    }

    /// <summary>True for the depth prepass's shader sets (ADR 0163).</summary>
    public bool IsDepthPrepass => Shaders is ShaderSetId.MeshDepth or ShaderSetId.MeshDepthFoliage or ShaderSetId.MeshDepthImpostor
        or ShaderSetId.MeshDepthSkinned or ShaderSetId.MeshDepthSpatial or ShaderSetId.MeshDepthWater or ShaderSetId.MeshDepthWaterScene;
}

/// <summary>A cached pipeline and its small dense id (used in draw sort keys).</summary>
public readonly record struct PipelineEntry(Pipeline Pipeline, int Id);

/// <summary>Creates and destroys the pipelines a <see cref="PipelineStateCache"/> holds.</summary>
internal interface IPipelineFactory
{
    Pipeline Create(in PipelineKey key);

    void Destroy(Pipeline pipeline);
}

/// <summary>
/// State-hash cache of <c>VkPipeline</c>s: one pipeline per distinct <see cref="PipelineKey"/>, created on first
/// request (through the persisted <see cref="PipelineCache"/>, so a warm start is cheap) and kept until disposal.
/// Lookups are allocation-free; the renderer caches the entry per material so steady-state frames do not even hash.
/// </summary>
public sealed class PipelineStateCache : IDisposable
{
    /// <summary>Ids (1-based) must fit the 12-bit pipeline field of the draw sort keys.</summary>
    public const int MaxPipelines = 4095;

    private readonly IPipelineFactory _factory;
    private readonly Dictionary<PipelineKey, PipelineEntry> _entries = [];
    private bool _disposed;

    internal PipelineStateCache(IPipelineFactory factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    /// <summary>Distinct pipelines created.</summary>
    public int Count => _entries.Count;

    /// <summary>Requests answered from the cache.</summary>
    public long Hits { get; private set; }

    /// <summary>Requests that created a pipeline.</summary>
    public long Misses { get; private set; }

    /// <summary>The pipeline for <paramref name="key"/>, created on the first request.</summary>
    public PipelineEntry GetOrCreate(in PipelineKey key)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_entries.TryGetValue(key, out var entry))
        {
            Hits++;
            return entry;
        }

        if (_entries.Count >= MaxPipelines)
            throw new InvalidOperationException($"More than {MaxPipelines} distinct mesh pipelines; check for runaway material state.");
        Misses++;
        entry = new PipelineEntry(_factory.Create(key), _entries.Count + 1);
        _entries.Add(key, entry);
        return entry;
    }

    /// <summary>True if a pipeline exists for <paramref name="key"/> (no creation).</summary>
    public bool Contains(in PipelineKey key) => _entries.ContainsKey(key);

    /// <summary>Destroys every pipeline (through the factory, which defers to the deletion queue).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var entry in _entries.Values)
            _factory.Destroy(entry.Pipeline);
        _entries.Clear();
    }
}
