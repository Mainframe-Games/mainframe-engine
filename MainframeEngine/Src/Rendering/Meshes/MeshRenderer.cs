using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>Per-frame counters of the mesh renderer (shown by the renderer debug window).</summary>
public struct MeshDrawStats
{
    /// <summary>Geometry instances considered (visible in the tree, with a mesh).</summary>
    public int Instances;

    /// <summary>Instances outside the camera frustum.</summary>
    public int Culled;

    /// <summary>Surface draws (instance × surface) submitted after culling.</summary>
    public int SurfaceInstances;

    /// <summary><c>vkCmdDrawIndexed</c> calls for meshes in colour passes (each draws a run of instances).</summary>
    public int DrawCalls;

    public int PipelineBinds;
    public int MaterialBinds;

    /// <summary>Instanced draws into shadow maps (every light, every face).</summary>
    public int ShadowDrawCalls;

    /// <summary>Caster instances drawn into shadow maps (summed over passes, after per-pass culling).</summary>
    public int ShadowInstances;

    /// <summary>Caster surfaces culled from shadow passes (summed over passes).</summary>
    public int ShadowCulled;

    /// <summary>Draws in object-ID passes.</summary>
    public int ObjectIdDrawCalls;

    /// <summary>Surface instances drawn at a coarser level of detail than the surface (G6.4).</summary>
    public int LodSurfaceInstances;

    /// <summary>Decals the prepared views apply (G6.5; summed over views).</summary>
    public int Decals;

    /// <summary>Instances that take at least one decal (G6.5; summed over views).</summary>
    public int DecalInstances;

    /// <summary>Instances outside their visibility range (<see cref="GeometryInstance3D.VisibilityRangeBegin"/>/End).</summary>
    public int OutOfRange;

    /// <summary>Surface instances drawn dithered in a visibility-range fade band (#309, <see cref="VisibilityRangeFadeMode.Self"/>).</summary>
    public int FadingSurfaceInstances;

    /// <summary><see cref="MultiMesh"/> instances in the surface draws submitted (summed over surfaces).</summary>
    public int MultiMeshInstances;

    /// <summary>Instanced draws in the depth prepass (ADR 0163).</summary>
    public int PrepassDrawCalls;

    /// <summary>
    /// <c>vkCmdDrawIndexedIndirect</c> calls of <see cref="MultiMesh.GpuInstances"/> sources, in every pass (also counted in
    /// that pass's draws; their instances, unknown to the CPU, are not in <see cref="MultiMeshInstances"/> or <see cref="Triangles"/>).
    /// </summary>
    public int IndirectDrawCalls;

    /// <summary>
    /// Instances the GPU culls itself (<see cref="RenderServer.GpuCulling"/>): how many of them it draws is not known here, so they
    /// are in none of the counts after culling. Those of chunks out of view are not among them, but in <see cref="Culled"/>.
    /// </summary>
    public int GpuInstances;

    /// <summary>The same for the shadow passes, added up: they are in neither <see cref="ShadowInstances"/> nor <see cref="ShadowCulled"/>.</summary>
    public int GpuShadowInstances;

    /// <summary>
    /// Triangles drawn in colour passes: each <see cref="DrawCalls"/> draw's index count / 3 × its instances (MultiMesh
    /// instances included). G10's "Triangles" counter.
    /// </summary>
    public long Triangles;
}

/// <summary>One surface in a colour/ID pass, of one instance or of a batch of them (#362).</summary>
internal struct MeshDrawItem
{
    /// <summary>The first of its instances in <see cref="MeshViewDraws.Instances"/>, and how many follow each other there.</summary>
    public int First;
    public int Count;

    /// <summary>The first of its instances in the view's instance buffer (once that is written: in the lists' order).</summary>
    public uint Place;
    public MeshGpu Mesh;
    public MaterialGpu Material;
    public PipelineEntry Pipeline;
    public int Surface;

    /// <summary>The surface's level of detail (G6.4; 0 = the surface).</summary>
    public int Lod;

    public bool Mirrored;

    /// <summary>A next-pass or overlay draw (skipped by the object-ID pass).</summary>
    public bool Extra;

    /// <summary>A <see cref="MultiMeshInstance3D"/>'s own instance buffer (drawn alone, never merged), else null.</summary>
    public GpuBuffer? Instances;
    public uint InstanceCount;

    /// <summary>A GPU instance source's commands (<see cref="MultiMeshGpu.Indirect"/>: the count is the GPU's), else null.</summary>
    public GpuBuffer? Indirect;

    /// <summary>The command in <see cref="Indirect"/> is this and <see cref="Surface"/> added up.</summary>
    public int IndirectBase;

    /// <summary>A GPU instance source's last-frame instances (the prepass's binding 3), else null.</summary>
    public GpuBuffer? PreviousInstances;

    /// <summary>
    /// The instance dithers in a visibility-range fade band (#309): its draws use the fade pipelines and push
    /// <see cref="Fade"/>, (fadeIn, fadeOut) of <see cref="GeometryInstance3D.VisibilityFade"/>.
    /// </summary>
    public bool Fades;
    public Vector2 Fade;
}

/// <summary>One surface of one shadow caster.</summary>
internal struct ShadowCasterItem
{
    public uint ObjectId;

    /// <summary>The model matrix for the view that collected the caster (billboards face its camera).</summary>
    public Matrix4x4 Model;
    public MeshGpu Mesh;
    public int Surface;

    /// <summary>The level of detail the view's camera picked (G6.4): shadows and the lit surface agree.</summary>
    public int Lod;
    public CullMode Cull;
    public bool Mirrored;

    /// <summary>The material of a cutout or foliage caster (bound as set 1 in the shadow pass); null for opaque casters.</summary>
    public MaterialGpu? Cutout;

    /// <summary>A foliage caster: the wind vertex shader, the second vertex stream (<see cref="Cutout"/> is its material).</summary>
    public bool Foliage;

    /// <summary>An impostor caster (ADR 0172): a quad facing the light (<see cref="Cutout"/> is its material); directional only.</summary>
    public bool Impostor;

    /// <summary>A spatial shader's caster (ADR 0205): its own shadow SPIR-V and set (<see cref="Cutout"/> is its material).</summary>
    public bool Spatial;

    /// <summary>World bounds of the instance (culled per shadow pass).</summary>
    public Aabb Bounds;

    /// <summary>A <see cref="MultiMeshInstance3D"/>'s own instance buffer (drawn alone), else null.</summary>
    public GpuBuffer? Instances;
    public uint InstanceCount;

    /// <summary>A GPU instance source's commands (<see cref="MultiMeshGpu.Indirect"/>), else null.</summary>
    public GpuBuffer? Indirect;

    /// <summary>The passes it casts into (ADR 0167): <see cref="MeshRenderer.FinePasses"/>, <see cref="MeshRenderer.CoarsePasses"/> or both.</summary>
    public byte Passes;

    /// <summary>The caster dithers as its lit surface does (#309, <see cref="MeshDrawItem.Fades"/>).</summary>
    public bool Fades;
    public Vector2 Fade;
}

/// <summary>A run of caster instances drawn with one instanced draw in one shadow pass.</summary>
internal struct ShadowCasterRun
{
    public MeshGpu Mesh;
    public MaterialGpu? Cutout;
    public bool Foliage;
    public bool Impostor;
    public bool Spatial;
    public GpuBuffer Instances;
    public int Surface;
    public int Lod;
    public CullMode Cull;
    public bool Mirrored;
    public uint FirstInstance;
    public uint InstanceCount;

    /// <summary>A GPU instance source's commands, else null (an instanced draw of <see cref="InstanceCount"/>).</summary>
    public GpuBuffer? Indirect;

    /// <summary>The command in <see cref="Indirect"/> is this and <see cref="Surface"/> added up.</summary>
    public int IndirectBase;

    /// <summary>The GPU culls its instances; <see cref="MeshRenderer.RecordShadowCulls"/> says where they are.</summary>
    public bool OnGpu;

    /// <summary>A fading caster (#309): the fade pipeline, <see cref="Fade"/> pushed at <see cref="ShadowSystem.CasterFadePushOffset"/>.</summary>
    public bool Fades;
    public Vector2 Fade;
}

/// <summary>The sorted draws of one view (main viewport, an offscreen view) for the current frame.</summary>
internal sealed class MeshViewDraws
{
    public readonly DrawList<MeshDrawItem> Opaque = new(256);
    public readonly DrawList<MeshDrawItem> Transparent = new(64);

    /// <summary>
    /// The casters that are not batched (#362): multimeshes, skinned and generated meshes, billboards, fading instances. The
    /// others are culled for each pass straight from <see cref="World"/>.
    /// </summary>
    public readonly DrawList<ShadowCasterItem> Casters = new(256);

    /// <summary>The instances of the opaque and transparent draws, in the order they were added (<see cref="MeshDrawItem.First"/>).</summary>
    public PlacedInstance[] Instances = new PlacedInstance[256];
    public int InstanceCount;

    /// <summary>The instances the main thread added one by one.</summary>
    public SingleInstance[] Singles = new SingleInstance[64];
    public int SingleCount;

    /// <summary>The rows <see cref="Instances"/> refers to, while <see cref="World"/> is at <see cref="RowVersion"/>.</summary>
    public readonly RenderRows Rows = new();
    public int RowVersion;

    /// <summary>The render world the view was prepared from, and what it was culled with.</summary>
    public RenderWorld? World;
    public CullLens Lens;

    /// <summary>Casting surfaces culled for each pass from <see cref="World"/> (0 when casters were not collected).</summary>
    public int CasterCount;

    /// <summary>Union of the casters' world bounds (cascades pull their near plane back to it).</summary>
    public Aabb CasterBounds = Aabb.Empty;

    /// <summary>The world's wind (and fog) when the view was prepared: foliage casters read the wind as push constants.</summary>
    public FrameEnvironment Environment;

    /// <summary>The view's camera when it was prepared: foliage casters test per-instance visibility ranges against it (ADR 0172).</summary>
    public Vector3 CameraPosition;

    /// <summary>What the view's instances are written relative to.</summary>
    public Vector3 Origin;

    /// <summary>This frame's shadow draws: runs of culled casters per pass (<see cref="PassRuns"/>).</summary>
    public ShadowCasterRun[] ShadowRuns = new ShadowCasterRun[64];
    public int ShadowRunCount;

    /// <summary>Per shadow pass index: (first run, run count) in <see cref="ShadowRuns"/>.</summary>
    public readonly (int First, int Count)[] PassRuns = new (int, int)[ShadowSystem.MaxShadowPasses];

    public ulong PreparedFrame;
    public ulong InstancesFrame;
    public ulong ShadowFrame;
    public GpuBuffer? InstanceBuffer;
    public uint FirstInstance;

    /// <summary>
    /// The depth prepass draws this view this frame (ADR 0163; the render server sets it before anything draws the view):
    /// its instances carry a previous-model block, and the scene pass draws the prepassed surfaces against the prepass depth.
    /// </summary>
    public bool Prepassed;

    /// <summary>Byte offset of the previous-model block in <see cref="InstanceBuffer"/> (binding 3), when <see cref="HasPreviousInstances"/>.</summary>
    public ulong PreviousInstanceOffset;
    public bool HasPreviousInstances;

    /// <summary>Blended draws of refracting water this frame (ADR 0173): the view splits its scene pass for a scene copy.</summary>
    public int SceneReaders;

    /// <summary>Blended draws of water this frame, whose depth <see cref="MeshRenderer.DrawDepthAfterBlended"/> writes (#486).</summary>
    public int DepthAfterBlended;

    /// <summary>The view's scene copy while its blended draws record after the split (ADR 0173), else null.</summary>
    public WaterSceneTextures? Scene;

    /// <summary>The decals the view applies this frame (G6.5; set 0 bindings 8 and 9 while the view draws).</summary>
    public readonly DecalSelection Decals = new();

    /// <summary>The GPU may cull the view's instances (<see cref="MeshRenderer.GpuCulling"/>): it is prepared before the frame records.</summary>
    public bool AllowsGpuCulling;

    /// <summary>The instances the GPU culls for the view, once it did (#442).</summary>
    public GpuCull? Gpu;

    /// <summary>The same for the frame's shadow passes.</summary>
    public GpuCull? GpuCasters;

    /// <summary><see cref="Gpu"/> is this frame's, and the GPU scene has the rows the view was culled from.</summary>
    public bool UsesGpuScene;

    public void Clear()
    {
        Gpu?.Clear();
        UsesGpuScene = false;
        SceneReaders = 0;
        DepthAfterBlended = 0;
        Opaque.Clear();
        Transparent.Clear();
        Casters.Clear();
        CasterBounds = Aabb.Empty;
        InstanceCount = 0;
        SingleCount = 0;
        Rows.Clear();
        World = null;
        CasterCount = 0;
        InstanceBuffer = null;
        ClearShadowRuns();
    }

    /// <summary>Makes room for <paramref name="count"/> more instances; returns the place of the first.</summary>
    public int Reserve(int count)
    {
        var first = InstanceCount;
        InstanceCount += count;
        if (InstanceCount > Instances.Length)
            Array.Resize(ref Instances, Math.Max(InstanceCount, Instances.Length * 2));
        return first;
    }

    /// <summary>Adds an instance of its own; returns the <see cref="PlacedInstance.Row"/> its draws use.</summary>
    public int AddSingle(in SingleInstance instance)
    {
        if (SingleCount == Singles.Length)
            Array.Resize(ref Singles, Singles.Length * 2);
        Singles[SingleCount] = instance;
        return ~SingleCount++;
    }

    /// <summary>The node (null for an entity's), model matrix and object ID of placed instance <paramref name="index"/> (tests).</summary>
    public (GeometryInstance3D? Node, Matrix4x4 Model, uint ObjectId) InstanceAt(int index)
    {
        var row = Instances[index].Row;
        return row >= 0
            ? (Rows.Instance(row).IsEntity ? null : World!.NodeAt(Rows.Instance(row).Node), Rows.Model(row), Rows.Instance(row).ObjectId)
            : (Singles[~row].Node < 0 ? null : World!.NodeAt(Singles[~row].Node), Singles[~row].Model, Singles[~row].ObjectId);
    }

    public void AddShadowRun(in ShadowCasterRun run)
    {
        if (ShadowRunCount == ShadowRuns.Length)
            Array.Resize(ref ShadowRuns, ShadowRuns.Length * 2);
        ShadowRuns[ShadowRunCount++] = run;
    }

    public void ClearShadowRuns()
    {
        Array.Clear(ShadowRuns, 0, ShadowRunCount); // drop the references
        ShadowRunCount = 0;
        Array.Clear(PassRuns);
    }
}

/// <summary>
/// Draws <see cref="GeometryInstance3D"/>s: owns the GPU copies of meshes, materials and textures (reference
/// counted by the nodes using them), the shared mesh pipeline layout and material set layout, the state-hash
/// <see cref="PipelineStateCache"/>, and the per-frame instance buffer. Each frame and view it culls the world's
/// instances against the camera, sorts opaque draws by pipeline → material → mesh and transparent ones back to
/// front, writes one <see cref="MeshInstanceData"/> per instance and records one instanced draw per run of equal
/// (pipeline, material, mesh surface). Shadow casters are batched by (cull mode, mesh surface) the same way.
/// </summary>
/// <remarks>Render thread only. Building and drawing are allocation-free once the lists and buffers have grown.</remarks>
internal sealed unsafe partial class MeshRenderer : IDisposable, IPipelineFactory
{
    private readonly IVulkanContext _ctx;
    private readonly ShadowSystem? _shadows;
    private readonly IShadowDescriptors _shadowDescriptors;
    private readonly DescriptorSetLayout _materialLayout;
    private readonly PipelineLayout _pipelineLayout;
    private readonly RenderPass _idPassPrototype;
    private readonly MaterialDescriptorAllocator _materialSets;
    private readonly GpuTexture _whiteSrgb;
    private readonly GpuTexture _flatNormal;
    private readonly GpuTexture _whiteLinear;
    private readonly InstanceBuffer _instances;
    private DecalAtlas? _decalAtlas;
    private readonly List<DecalSelection> _decalSelections = [];
    private readonly Dictionary<Mesh, MeshGpu> _meshes = new(ReferenceEqualityComparer.Instance);
    private readonly List<MeshGpu?> _meshTable = []; // by MeshGpu.Slot, for the render world's columns
    private readonly Stack<int> _freeMeshSlots = new();
    private readonly Dictionary<(Material, TerrainData?), MaterialGpu> _materials = new(MaterialKeyComparer.Instance);
    private readonly Dictionary<(Texture2D, TextureColorSpace, TextureSlot), TextureGpu> _textures = [];
    private readonly HashSet<MultiMeshGpu> _multiMeshes = [];
    private readonly List<MultiMeshGpu> _indirect = []; // GPU instance sources drawn this frame (RecordIndirectArgs)
    private int _nextMeshId = 1, _nextMaterialId = 1;
    private ulong _statsFrame;
    private int[] _visibleCasters = new int[256];
    private MeshSkinner? _skinner;
    private bool _warnedUnsupportedMaterial;
    private bool _disposed;

    public MeshRenderer(IVulkanContext ctx, ShadowSystem? shadows)
    {
        _ctx = ctx;
        Streamer = new TextureStreamer(ctx);
        _shadows = shadows;
        _shadowDescriptors = ShadowFallback.Resolve(shadows, ctx);

        ReadOnlySpan<DescriptorSetLayoutBinding> bindings =
        [
            // The parameters are read by the outline vertex shader too (its width).
            new() { Binding = 0, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit },
            new() { Binding = 1, DescriptorType = DescriptorType.Sampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 2, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 3, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 4, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 5, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
        ];
        _materialLayout = PipelineBuilder.CreateSetLayout(ctx, bindings, "material set 2");
        _pipelineLayout = ctx.Frame.CreatePipelineLayout(_shadowDescriptors, [_materialLayout], "mesh");
        _idPassPrototype = RenderTarget.CreateRenderPass(ctx, ObjectIdTargetDesc(FindDepthFormat(ctx)));
        _materialSets = new MaterialDescriptorAllocator(ctx, _materialLayout);
        shadows?.SetMaterialSetLayout(_materialLayout); // cutout casters alpha-test against the material
        Pipelines = new PipelineStateCache(this);
        _instances = new InstanceBuffer(ctx);

        // Fallbacks bound in empty texture slots (the shader ignores them unless its flag is set; the sampler of a
        // material without textures comes from the white texture: linear, repeat).
        ReadOnlySpan<byte> white = [255, 255, 255, 255];
        ReadOnlySpan<byte> flat = [128, 128, 255, 255];
        _whiteSrgb = GpuTexture.Create2D(ctx, 1, 1, white, TextureColorSpace.Srgb, TextureSampling.LinearRepeat);
        _flatNormal = GpuTexture.Create2D(ctx, 1, 1, flat, TextureColorSpace.Linear, TextureSampling.LinearRepeat);
        _whiteLinear = GpuTexture.Create2D(ctx, 1, 1, white, TextureColorSpace.Linear, TextureSampling.LinearRepeat); // ORM: × 1
        CreateSplatResources();
        CreateWaterSceneResources();
    }

    /// <summary>The state-hash pipeline cache (stats for tools and tests).</summary>
    public PipelineStateCache Pipelines { get; }

    public MeshDrawStats Stats;

    /// <summary>Layout shared by every mesh pipeline: set 0 frame, set 1 shadows, set 2 material.</summary>
    public PipelineLayout PipelineLayout => _pipelineLayout;

    public int MeshCount => _meshes.Count;
    public int MaterialCount => _materials.Count;
    public int TextureCount => _textures.Count;

    /// <summary>Tests: the GPU texture uploaded for <paramref name="texture"/> in <paramref name="slot"/>, if any.</summary>
    internal GpuTexture? FindTexture(Texture2D texture, TextureSlot slot)
    {
        foreach (var ((t, _, s), gpu) in _textures)
            if (t == texture && s == UploadSlot(texture, slot))
                return gpu.Gpu;
        return null;
    }
    public int InstanceCapacity => _instances.Capacity;

    /// <summary>The object-ID target layout: <c>R32_UINT</c> read back after the pass + depth.</summary>
    public static RenderTargetDesc ObjectIdTargetDesc(Format depthFormat) =>
        new("object ids", [RenderTargetAttachment.Readback(Format.R32Uint)], depthFormat);

    /// <summary>The scene target's depth format (offscreen views use the same, so they share pipelines).</summary>
    public static Format FindDepthFormat(IVulkanContext ctx) => ctx.SceneTarget.Depth?.Format ?? Format.D32Sfloat;

    /// <summary>
    /// The time a frame may spend creating GPU resources for nodes met the first time while a scene load warms up
    /// (<see cref="SceneLoadPacing"/>); further new nodes wait for the next frame.
    /// </summary>
    internal static readonly TimeSpan LoadCreationBudget = TimeSpan.FromMilliseconds(100);

    private long _creationTicks; // this frame's creation time while pacing (Stopwatch ticks)
    private int _deferredCreations;

    // A node whose GPU resources do not exist yet (or follow a new mesh): what pacing spreads over frames.
    private static bool NeedsCreation(GeometryInstance3D node) =>
        node.GpuMesh is null || !ReferenceEquals(node.GetRenderMesh(), node.ResolvedMesh) || node is MultiMeshInstance3D { GpuMultiMesh: null };

    // A new terrain chunk whose splat layers are still decoding or packing on the pool: it waits.
    private bool LayersDecoding(GeometryInstance3D node)
    {
        if (node.GetRenderMesh() is not { } mesh)
            return false;
        for (var s = 0; s < mesh.SurfaceCount; s++)
            if (node.GetRenderMaterial(mesh, s) is TerrainSplatMaterial3D splat && TerrainLayerPacker.Defer(splat, _ctx, StreamedLayerSize(splat)))
                return true;
        return false;
    }

    /// <summary>
    /// The frame being built: <see cref="IVulkanContext.FrameNumber"/> while it records, the next one before
    /// <c>BeginFrame</c> (the render server prepares draw lists before the frame starts).
    /// </summary>
    /// <remarks>
    /// Combined with a preparation epoch (<see cref="BeginPreparation"/>): when <c>BeginFrame</c> skips a frame
    /// (swapchain recreation) the predicted frame number repeats, and the epoch makes the next preparation rebuild
    /// instead of reusing lists that may reference freed nodes and resources.
    /// </remarks>
    private ulong CurrentFrame => ((_ctx.FrameStarted ? _ctx.FrameNumber : _ctx.FrameNumber + 1) << 16) | (_epoch & 0xFFFF);

    private ulong _epoch;
    private readonly List<MeshViewDraws> _prepared = [];
    private readonly InstanceWriter _instanceWriter = new();

    /// <summary>Starts a frame's preparation: every view, mesh and material is rebuilt/refreshed once more.</summary>
    public void BeginPreparation()
    {
        if (SceneLoadPacing.IsActive)
            SceneLoadPacing.ReportDeferred(_deferredCreations);
        _deferredCreations = 0;
        _prepared.Clear();
        _creationTicks = 0;
        _epoch++;
        _indirect.Clear(); // a skipped frame's sources are listed again
        _skinner?.BeginPreparation();
    }

    /// <summary>The compute pre-skinning pass (ADR 0207; created with the first skinned instance).</summary>
    internal MeshSkinner? Skinner => _skinner;

    /// <summary>
    /// Records this frame's compute pre-skinning of every skinned instance the frame's views prepared (ADR 0207): call
    /// after <c>BeginFrame</c>, with no render pass active, before the shadow pass (<see cref="RenderServer.SkinMeshes"/>).
    /// </summary>
    public void DispatchSkinning(CommandBuffer cb) => _skinner?.Dispatch(cb);

    // A skinned node's per-instance view (its frame's skinned vertices), queued for this frame's skinning pass.
    private MeshGpu SyncSkin(GeometryInstance3D node, MeshGpu mesh, SkinState pose)
    {
        var skinner = _skinner ??= new MeshSkinner(_ctx);
        var skin = node.GpuSkin;
        if (skin is not null && !ReferenceEquals(skin.Source, mesh))
        {
            skinner.Release(skin);
            skin = null;
        }

        skin ??= node.GpuSkin = skinner.Create(mesh, _nextMeshId++);
        if (skin.SourceGeneration != mesh.Generation)
        {
            skin.SourceGeneration = mesh.Generation;
            skin.View.SyncFromSource();
        }

        skin.Pose = pose;
        skinner.Queue(skin, CurrentFrame);
        return skin.View;
    }

    // ── Node resources ─────────────────────────────────────────────────────────

    /// <summary>
    /// Brings <paramref name="node"/>'s GPU references up to date (mesh, per-surface materials) and refreshes those
    /// resources once per frame. Returns false when the node has nothing to draw.
    /// </summary>
    private bool Sync(GeometryInstance3D node)
    {
        var mesh = node.GetRenderMesh();
        if (!ReferenceEquals(mesh, node.ResolvedMesh))
        {
            ReleaseGeometry(node);
            node.ResolvedMesh = mesh;
            if (mesh is not null)
                node.GpuMesh = AcquireMesh(mesh);
        }

        if (node.GpuMesh is not { } gpuMesh)
            return false;

        var frame = CurrentFrame;
        UpdateMesh(gpuMesh, frame);
        if (!gpuMesh.HasGeometry)
            return false;

        if (node.ResolvedMeshGeneration != gpuMesh.Generation || !ReferenceEquals(node.ResolvedOverride, node.MaterialOverride) ||
            node.ResolvedStamp != node.RenderStamp || node.GpuMaterials.Length != gpuMesh.Surfaces.Length ||
            !ReferenceEquals(node.ResolvedOverlay, node.MaterialOverlay) || node.ResolvedChainGeneration != Material.ChainGeneration)
            ResolveMaterials(node, mesh!, gpuMesh);

        PrepareMaterials(node.GpuMaterials, node.GpuExtraPasses, frame);
        return true;
    }

    // Refreshes a node's materials, each once per frame.
    private void PrepareMaterials(MaterialGpu?[] materials, MeshExtraPass[] extras, ulong frame)
    {
        foreach (var material in materials)
            if (material is not null && material.PreparedFrame != frame)
                PrepareMaterial(material);
        foreach (var extra in extras)
            if (extra.Material.PreparedFrame != frame)
                PrepareMaterial(extra.Material);
    }

    private void ResolveMaterials(GeometryInstance3D node, Mesh mesh, MeshGpu gpuMesh)
    {
        // Acquire the new references before releasing the old ones, so shared materials are not torn down.
        var chainGeneration = Material.ChainGeneration;
        var previous = node.GpuMaterials;
        var previousExtras = node.GpuExtraPasses;
        var overlay = node.MaterialOverlay;
        _surfaceMaterials.Clear();
        for (var s = 0; s < gpuMesh.Surfaces.Length; s++)
            _surfaceMaterials.Add(node.GetRenderMaterial(mesh, s));
        var (resolved, extras) = AcquireMaterials(overlay, mesh.Ground);

        ReleaseSet(node); // the set of the old materials
        ReleaseMaterials(previous, previousExtras);
        node.GpuMaterials = resolved;
        node.GpuExtraPasses = extras;
        node.ResolvedMeshGeneration = gpuMesh.Generation;
        node.ResolvedOverride = node.MaterialOverride;
        node.ResolvedOverlay = overlay;
        node.ResolvedChainGeneration = chainGeneration;
        node.ResolvedStamp = node.RenderStamp;
    }

    private readonly List<Material> _surfaceMaterials = [];

    // The GPU materials of the surfaces in _surfaceMaterials, and the extra passes (Godot's material chains): each surface material's next
    // passes, then the overlay and its next passes over every surface. Only on change, so the allocation is not per frame.
    private (MaterialGpu?[] Materials, MeshExtraPass[] Extras) AcquireMaterials(Material? overlay, TerrainData? terrain)
    {
        var surfaces = _surfaceMaterials.Count;
        var resolved = new MaterialGpu?[surfaces];
        var extraCount = 0;
        for (var s = 0; s < surfaces; s++)
        {
            // ADR 0296: a splat material has one entry per terrain, each binding the terrain's own weight maps.
            var material = _surfaceMaterials[s];
            resolved[s] = AcquireMaterial(material, material is TerrainSplatMaterial3D ? terrain : null);
            extraCount += ChainLength(material.NextPass) + ChainLength(overlay);
        }

        var extras = extraCount == 0 ? [] : new MeshExtraPass[extraCount];
        var e = 0;
        for (var s = 0; s < surfaces; s++)
        {
            var link = _surfaceMaterials[s].NextPass;
            for (var n = 0; link is not null && n < Material.MaxPassChain; n++, link = link.NextPass)
                extras[e++] = new MeshExtraPass(s, AcquireMaterial(link));
        }

        for (var s = 0; s < surfaces; s++)
        {
            var link = overlay;
            for (var n = 0; link is not null && n < Material.MaxPassChain; n++, link = link.NextPass)
                extras[e++] = new MeshExtraPass(s, AcquireMaterial(link));
        }

        return (resolved, extras);
    }

    private void ReleaseMaterials(MaterialGpu?[] materials, MeshExtraPass[] extras)
    {
        foreach (var material in materials)
            if (material is not null)
                ReleaseMaterial(material);
        foreach (var extra in extras)
            ReleaseMaterial(extra.Material);
    }

    private static int ChainLength(Material? first)
    {
        var n = 0;
        for (var link = first; link is not null && n < Material.MaxPassChain; link = link.NextPass)
            n++;
        return n;
    }

    /// <summary>Drops the node's references (it was freed, or its mesh changed).</summary>
    public void ReleaseGeometry(GeometryInstance3D node)
    {
        node.DropRenderColumns();
        ReleaseSet(node);
        ReleaseMaterials(node.GpuMaterials, node.GpuExtraPasses);
        node.GpuMaterials = [];
        node.GpuExtraPasses = [];
        node.ResolvedOverlay = null;
        if (node.GpuSkin is { } skin)
        {
            _skinner?.Release(skin);
            node.GpuSkin = null;
        }

        if (node.GpuMesh is { } mesh)
            ReleaseMesh(mesh);
        node.GpuMesh = null;
        node.ResolvedMesh = null;
        node.ResolvedMeshGeneration = -1;
        node.ResolvedOverride = null;
        if (node is MultiMeshInstance3D { GpuMultiMesh: { } multi } instance)
        {
            Release(multi);
            instance.GpuMultiMesh = null;
        }
    }

    private void Release(MultiMeshGpu multi)
    {
        multi.Release();
        _multiMeshes.Remove(multi);
    }

    // The instance buffer of a node or an entity, rebuilt when its multimesh, transform or mesh bounds changed; null when nothing is drawn.
    private MultiMeshGpu? SyncMultiMesh(ref MultiMeshGpu? own, MultiMesh multimesh, MeshGpu mesh, in Matrix4x4 model, uint objectId, Vector3 origin)
    {
        if (own is not { } gpu)
        {
            gpu = own = new MultiMeshGpu(_ctx);
            _multiMeshes.Add(gpu);
        }

        if (multimesh.GpuInstances is { } source)
        {
            if (!gpu.UpdateGpu(source, mesh, Compute!, origin))
                return null;
            if (gpu.ListedFrame != CurrentFrame)
            {
                gpu.ListedFrame = CurrentFrame;
                _indirect.Add(gpu);
            }

            return gpu;
        }

        return gpu.Update(multimesh, model, mesh.Bounds, objectId, CurrentFrame >> 16, origin) ? gpu : null;
    }

    // The lists of the GPU instance sources in a world with a render origin, relative to it.
    private void RecordRelativeInstances(CommandBuffer cb)
    {
        var any = false;
        foreach (var multi in _indirect)
        {
            if (!multi.IsRelative)
                continue;
            if (!any)
            {
                any = true;
                _instancesRelative ??= new ComputeShader("Shaders/Mesh/InstancesRelative.vk.comp.spv", new ComputeShaderLayout(
                    [new ComputeBufferSlot("source", 0, ReadOnly: true), new ComputeBufferSlot("counts", 1, ReadOnly: true),
                     new ComputeBufferSlot("relative", 2, ReadOnly: false)], sizeof(MultiMeshGpu.RelativePush), 64, 1, 1), "instances relative");
                ComputeBarriers.BeforeCompute(_ctx, cb); // the lists' writers, and last frame's draws of the copies
                _instancesRelative.Kernel(_ctx).Bind(cb);
            }

            multi.RecordRelative(_instancesRelative!.Kernel(_ctx), cb);
        }

        if (any)
            ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.ComputeShaderBit, AccessFlags.ShaderWriteBit,
                PipelineStageFlags.VertexInputBit, AccessFlags.VertexAttributeReadBit);
    }

    private ComputeShader? _instancesRelative;

    /// <summary>The render server's compute scheduler: GPU instance sources' buffers are created on it.</summary>
    internal ComputeScheduler? Compute { get; init; }

    /// <summary>
    /// Records the draw arguments of every GPU instance source the frame prepared (docs/shaders/compute.md#gpu-instance-sources):
    /// their index ranges when they changed, then each source's instance count copied into each surface's command. Call
    /// after the <see cref="ComputeStage.BeforeShadows"/> passes, before any draw, no render pass active.
    /// </summary>
    public void RecordIndirectArgs(CommandBuffer cb)
    {
        if (_indirect.Count == 0)
            return;
        RecordRelativeInstances(cb);
        // The counts' writers (this frame's passes or uploads) before the copies read them; last frame's indirect reads and
        // copies before these writes.
        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.ComputeShaderBit | PipelineStageFlags.TransferBit | PipelineStageFlags.DrawIndirectBit,
            AccessFlags.ShaderWriteBit | AccessFlags.TransferWriteBit, PipelineStageFlags.TransferBit,
            AccessFlags.TransferReadBit | AccessFlags.TransferWriteBit);
        var wrote = false;
        foreach (var multi in _indirect)
            wrote |= multi.WriteArgs(_ctx, cb);
        if (wrote)
            ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.TransferBit,
                AccessFlags.TransferWriteBit);
        foreach (var multi in _indirect)
            multi.CopyCount(_ctx, cb);
        ComputeBarriers.Memory(_ctx, cb, PipelineStageFlags.TransferBit, AccessFlags.TransferWriteBit, PipelineStageFlags.DrawIndirectBit,
            AccessFlags.IndirectCommandReadBit);
        _indirect.Clear();
    }

    // One instanced draw whose instance count the GPU wrote: the command in place `command` of a GPU source's arguments (its surface) or a GpuCull's.
    private void DrawIndirect(Vk vk, CommandBuffer cb, GpuBuffer args, int command)
    {
        vk.CmdDrawIndexedIndirect(cb, args.Handle, (ulong)command * MultiMeshGpu.ArgsStride, 1, MultiMeshGpu.ArgsStride);
        Stats.IndirectDrawCalls++;
    }

    private MeshGpu AcquireMesh(Mesh mesh)
    {
        if (!_meshes.TryGetValue(mesh, out var gpu))
        {
            gpu = new MeshGpu(_ctx, mesh, _nextMeshId++) { Slot = _freeMeshSlots.TryPop(out var slot) ? slot : _meshTable.Count };
            if (gpu.Slot == _meshTable.Count)
                _meshTable.Add(gpu);
            else
                _meshTable[gpu.Slot] = gpu;
            _meshes.Add(mesh, gpu);
        }

        gpu.RefCount++;
        return gpu;
    }

    private void ReleaseMesh(MeshGpu gpu)
    {
        if (--gpu.RefCount > 0)
            return;
        gpu.Release();
        _meshes.Remove(gpu.Mesh);
        _meshTable[gpu.Slot] = null;
        _freeMeshSlots.Push(gpu.Slot);
    }

    private MaterialGpu AcquireMaterial(Material material, TerrainData? terrain = null)
    {
        if (!_materials.TryGetValue((material, terrain), out var gpu))
        {
            gpu = new MaterialGpu(material, _nextMaterialId++) { Terrain = terrain };
            _materials.Add((material, terrain), gpu);
        }

        gpu.RefCount++;
        return gpu;
    }

    private void ReleaseMaterial(MaterialGpu gpu)
    {
        if (--gpu.RefCount > 0)
            return;
        DestroyMaterial(gpu);
        _materials.Remove((gpu.Material, gpu.Terrain));
    }

    private void DestroyMaterial(MaterialGpu gpu)
    {
        gpu.Params?.Dispose();
        gpu.Params = null;
        _materialSets.Free(gpu.SetPool, gpu.Set);
        gpu.Set = default;
        ReleaseTexture(gpu.Albedo);
        ReleaseTexture(gpu.Normal);
        ReleaseTexture(gpu.Emission);
        ReleaseTexture(gpu.Orm);
        gpu.Albedo = gpu.Normal = gpu.Emission = gpu.Orm = null;
        DestroySplat(gpu);
        DestroySpatial(gpu);
    }

    // ADR 0301: textures upload once per colour space, and once per slot only when block compression makes slots differ.
    private static TextureSlot UploadSlot(Texture2D texture, TextureSlot slot) =>
        texture.ImportSettings.Compression == TextureCompressionMode.None || texture.IsKtx2 ? TextureSlot.Data : slot;

    private TextureGpu? AcquireTexture(Texture2D? texture, TextureSlot slot)
    {
        if (texture is null)
            return null;
        var colorSpace = texture.ImportSettings.ResolveColorSpace(slot);
        var key = (texture, colorSpace, UploadSlot(texture, slot));
        if (!_textures.TryGetValue(key, out var gpu))
        {
            gpu = new TextureGpu(_ctx, texture, colorSpace, key.Item3, Streamer);
            _textures.Add(key, gpu);
        }

        gpu.RefCount++;
        return gpu;
    }

    private void ReleaseTexture(TextureGpu? gpu)
    {
        if (gpu is null || --gpu.RefCount > 0)
            return;
        gpu.Release();
        _textures.Remove((gpu.Texture, gpu.ColorSpace, gpu.Slot));
    }

    // ── Materials ──────────────────────────────────────────────────────────────

    private void PrepareMaterial(MaterialGpu gpu)
    {
        gpu.PreparedFrame = CurrentFrame;
        var material = gpu.Material;
        var outline = material as OutlineMaterial3D;
        var foliage = material as FoliageMaterial3D;
        var water = material as WaterMaterial3D;
        var splat = material as TerrainSplatMaterial3D;
        var faceted = material as TerrainMaterial3D; // G8a.4
        var impostor = material as ImpostorMaterial3D;   // ADR 0172
        var fall = material as WaterfallMaterial3D;   // ADR 0173
        var spray = material as SprayMaterial3D;
        // ADR 0205: a ShaderMaterial with a spatial shader (whose SPIR-V exists) draws with the shader's own pipelines.
        var shaderMaterial = material as ShaderMaterial;
        // The entry the material already uses, else a lookup (measured: the reference-keyed lookup allocated 24 bytes per
        // call, so steady frames skip it).
        var spatialShader = shaderMaterial?.Shader is { Spatial: not null } userShader
            ? ReferenceEquals(gpu.Spatial?.Shader.Shader, userShader) ? gpu.Spatial!.Shader : SpatialShaderFor(userShader)
            : null;
        gpu.ColorShaders = outline is not null ? ShaderSetId.MeshOutline : foliage is not null ? ShaderSetId.MeshFoliage
            : water is not null ? ShaderSetId.MeshWater : splat is not null ? ShaderSetId.MeshTerrainSplat
            : faceted is not null ? ShaderSetId.MeshTerrainFaceted
            : fall is not null ? ShaderSetId.MeshWaterfall : spray is not null ? ShaderSetId.MeshSpray
            : impostor is not null ? ShaderSetId.MeshImpostor : spatialShader is not null ? ShaderSetId.MeshSpatial : ShaderSetId.MeshLit;
        gpu.RefractsScene = water is { RefractionEnabled: true };
        gpu.DepthAfterBlended = water is not null;
        var waterFamily = water is not null || fall is not null || spray is not null;
        if (material is not StandardMaterial3D standard)
        {
            // Splat materials keep this default set too: the object-ID pass binds it with the shared layout.
            standard = StandardMaterial3D.Default;
            if (outline is null && foliage is null && !waterFamily && splat is null && faceted is null && impostor is null && !_warnedUnsupportedMaterial &&
                shaderMaterial?.Shader?.Spatial is null)
            {
                _warnedUnsupportedMaterial = true;
                Log.Warning($"[Mesh] {material.GetType().Name} is not supported by the renderer yet; drawing with the default material.");
            }
        }

        var changed = gpu.UploadedVersion != material.Version || gpu.Params is null;
        var rewrite = false;
        if (changed)
        {
            gpu.UploadedVersion = material.Version;
            // A spatial shader without SPIR-V draws as the default material: with its state, not the shader's.
            var state = shaderMaterial is not null && spatialShader is null ? StandardMaterial3D.Default.RenderState : material.RenderState;
            if (state != gpu.State || gpu.Params is null)
            {
                gpu.State = state;
                gpu.ResetPipelines();
            }

            gpu.RenderPriority = material.RenderPriority;
        }

        // Slots follow the material's textures and their colour space (an import-settings change moves a texture
        // to another (texture, colour space) upload without touching the material).
        // Water: the albedo slot holds the foam mask (linear), the normal slot the ripple normals (built-in when null), the
        // emission slot a refracting surface's caustic pattern (ADR 0173). Falls: streaks and ripples; spray: its noise.
        // Impostors (ADR 0172): albedo, object-space normal + depth, and the detail map in the emission slot.
        rewrite |= water is not null ? SwapTexture(water.FoamTexture ?? WaterTextures.Foam, colorUsage: false, ref gpu.Albedo)
            : fall is not null ? SwapTexture(fall.FoamTexture ?? WaterTextures.Foam, colorUsage: false, ref gpu.Albedo)
            : spray is not null ? SwapTexture(spray.NoiseTexture ?? WaterTextures.Mist, colorUsage: false, ref gpu.Albedo)
            : faceted is not null ? SwapTexture(FacetedSurfaceMap(faceted), colorUsage: true, ref gpu.Albedo)
            : SwapTexture(outline is not null ? null : foliage is not null ? foliage.AlbedoTexture : impostor is not null ? impostor.AlbedoTexture
                : standard.AlbedoTexture, colorUsage: true, ref gpu.Albedo);
        // Faceted terrains (G8a.4): the albedo slot is the surface map, the normal slot the palette, the emission slot the user map.
        rewrite |= SwapTexture(faceted is not null ? faceted.Palette : water is not null ? water.NormalMap ?? WaterTextures.Normal : fall is not null ? WaterTextures.Normal
            : outline is not null || spray is not null ? null : foliage is not null ? foliage.NormalTexture : impostor is not null ? impostor.NormalTexture
            : standard.NormalTexture, faceted is not null ? TextureSlot.Data : TextureSlot.Normal, ref gpu.Normal);
        // Foliage: the emission slot holds its linear thickness map (ADR 0172).
        rewrite |= faceted is not null
            ? SwapTexture(faceted.TintChannel >= 0 ? faceted.Ground?.GetUserTexture() : null, colorUsage: false, ref gpu.Emission)
            : water is not null
            ? SwapTexture(water.RefractionEnabled ? water.CausticsTexture ?? WaterTextures.Caustics : null, colorUsage: false, ref gpu.Emission)
            : foliage is not null || impostor is not null
                ? SwapTexture(foliage is not null ? foliage.ThicknessTexture : impostor!.DetailTexture, colorUsage: false, ref gpu.Emission)
                : SwapTexture(outline is null && !waterFamily ? standard.EmissionTexture : null, colorUsage: true, ref gpu.Emission);
        rewrite |= SwapTexture(outline is not null || waterFamily || impostor is not null || faceted is not null ? null
            : foliage is not null ? foliage.OrmTexture : standard.OrmTexture, colorUsage: false, ref gpu.Orm);

        // Textures re-uploaded (reimport, new import settings) since the set was written.
        rewrite |= RefreshTexture(gpu.Albedo, gpu.AlbedoGeneration);
        rewrite |= RefreshTexture(gpu.Normal, gpu.NormalGeneration);
        rewrite |= RefreshTexture(gpu.Emission, gpu.EmissionGeneration);
        rewrite |= RefreshTexture(gpu.Orm, gpu.OrmGeneration);

        if (changed || rewrite)
        {
            var flags = (gpu.Albedo?.Gpu is not null ? MaterialParams.HasAlbedo : 0) |
                        (gpu.Normal?.Gpu is not null ? MaterialParams.HasNormal : 0) |
                        (gpu.Emission?.Gpu is not null ? MaterialParams.HasEmission : 0) |
                        (gpu.Orm?.Gpu is not null ? MaterialParams.HasOrm : 0);
            var parameters = outline is not null ? MaterialParams.From(outline)
                : foliage is not null ? MaterialParams.From(foliage, flags)
                : water is not null ? MaterialParams.From(water, flags)
                : fall is not null ? MaterialParams.From(fall, flags)
                : spray is not null ? MaterialParams.From(spray, flags)
                : impostor is not null ? MaterialParams.From(impostor, flags)
                : faceted is not null ? MaterialParams.From(faceted, flags)
                : MaterialParams.From(standard, flags);
            if (gpu.Params is null)
            {
                gpu.Params = GpuBuffer.Create(_ctx, MaterialParams.Size, BufferUsageFlags.UniformBufferBit, GpuMemoryUsage.DeviceLocal);
                rewrite = true;
            }

            // Device-local: recorded by the upload queue at the start of the next frame, after earlier frames' reads.
            gpu.Params.Upload(MemoryMarshal.AsBytes(new ReadOnlySpan<MaterialParams>(in parameters)));
        }

        if (rewrite || gpu.Set.Handle == 0)
            WriteMaterialSet(gpu);
        if (splat is not null)
            PrepareSplat(gpu, splat);
        if (spatialShader is not null)
            PrepareSpatial(gpu, shaderMaterial!, spatialShader);
        else if (gpu.Spatial is not null)
        {
            DestroySpatial(gpu); // the material's shader changed to one without SPIR-V
            gpu.ResetPipelines();
        }
    }

    // The surface map a Faceted material reads: its terrain's (a 1 × 1 id-0 map without a Faceted terrain).
    private static Texture2D FacetedSurfaceMap(TerrainMaterial3D material) =>
        material.Ground is { Profile: TerrainProfile.Faceted } data ? data.GetSurfaceTexture() : NoSurfaceMap;

    private static readonly Texture2D NoSurfaceMap = Texture2D.FromPixels(1, 1, [0, 0, 0, 0], new TextureImportSettings
    {
        ColorSpace = TextureImportColorSpace.Linear,
        Mipmaps = false,
        Filter = TextureFilter.Nearest,
        Wrap = TextureWrap.Clamp,
    });

    // Points a texture slot at a texture (acquiring the new reference, releasing the old); true when it changed.
    private bool SwapTexture(Texture2D? texture, bool colorUsage, ref TextureGpu? slot) =>
        SwapTexture(texture, colorUsage ? TextureSlot.Albedo : TextureSlot.Data, ref slot);

    private bool SwapTexture(Texture2D? texture, TextureSlot usage, ref TextureGpu? slot)
    {
        var space = texture?.ImportSettings.ResolveColorSpace(usage);
        if (ReferenceEquals(slot?.Texture, texture) && slot?.ColorSpace == space && (texture is null || slot!.Slot == UploadSlot(texture, usage)))
            return false;
        var next = AcquireTexture(texture, usage);
        next?.Update();
        ReleaseTexture(slot);
        slot = next;
        return true;
    }

    private static bool RefreshTexture(TextureGpu? texture, int seenGeneration)
    {
        if (texture is null)
            return false;
        texture.Update(); // no-op unless the texture's version moved
        return texture.Generation != seenGeneration;
    }

    private void WriteMaterialSet(MaterialGpu gpu)
    {
        // A set may still be bound by frames in flight: write a fresh one, return the old one when they finish.
        _materialSets.Free(gpu.SetPool, gpu.Set);
        gpu.Set = _materialSets.Allocate(out var pool);
        gpu.SetPool = pool;

        var albedo = gpu.Albedo?.Gpu ?? _whiteSrgb;
        var normal = gpu.Normal?.Gpu ?? _flatNormal;
        var emission = gpu.Emission?.Gpu ?? _whiteSrgb;
        var orm = gpu.Orm?.Gpu ?? _whiteLinear;
        gpu.AlbedoGeneration = gpu.Albedo?.Generation ?? 0;
        gpu.NormalGeneration = gpu.Normal?.Generation ?? 0;
        gpu.EmissionGeneration = gpu.Emission?.Generation ?? 0;
        gpu.OrmGeneration = gpu.Orm?.Generation ?? 0;
        // One sampler for every texture of the material (MoltenVK's sampler budget): the first texture's.
        var sampler = (gpu.Albedo?.Gpu ?? gpu.Normal?.Gpu ?? gpu.Emission?.Gpu ?? gpu.Orm?.Gpu ?? _whiteSrgb).Sampler;

        var buffer = gpu.Params!.Descriptor(0, MaterialParams.Size);
        var images = stackalloc DescriptorImageInfo[5];
        images[0] = new DescriptorImageInfo { Sampler = sampler };
        images[1] = new DescriptorImageInfo { ImageView = albedo.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[2] = new DescriptorImageInfo { ImageView = normal.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[3] = new DescriptorImageInfo { ImageView = emission.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        images[4] = new DescriptorImageInfo { ImageView = orm.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };

        var writes = stackalloc WriteDescriptorSet[3];
        writes[0] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = gpu.Set,
            DstBinding = 0,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.UniformBuffer,
            PBufferInfo = &buffer,
        };
        writes[1] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = gpu.Set,
            DstBinding = 1,
            DescriptorCount = 1,
            DescriptorType = DescriptorType.Sampler,
            PImageInfo = images,
        };
        writes[2] = new WriteDescriptorSet
        {
            SType = StructureType.WriteDescriptorSet,
            DstSet = gpu.Set,
            DstBinding = 2,
            DescriptorCount = 4,
            DescriptorType = DescriptorType.SampledImage,
            PImageInfo = images + 1,
        };
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 3, writes, 0, null);
    }

    /// <summary>The pipeline for drawing <paramref name="gpu"/>'s surfaces (cached on the material).</summary>
    /// <param name="prepassed">A scene-pass draw of a surface the depth prepass drew (ADR 0163).</param>
    /// <param name="fade">
    /// A fading instance's draw (#309): the fade variant of the <see cref="PipelineKey.SupportsFade"/> sets, looked up in the
    /// cache rather than on the material (fading instances are few).
    /// </param>
    private PipelineEntry GetPipeline(MaterialGpu gpu, ShaderSetId shaders, bool mirrored, bool extraPass = false, bool streams = false,
        bool prepassed = false, bool fade = false)
    {
        // Only the lit shaders (and their prepass) have a variant for the second stream (foliage always reads it; outlines
        // and ids never do).
        streams &= shaders is ShaderSetId.MeshLit or ShaderSetId.MeshDepth;
        if (fade && PipelineKey.SupportsFade(shaders))
            return Pipelines.GetOrCreate(MaterialKey(gpu, shaders, mirrored, extraPass, streams, prepassed) with { Fade = true });
        ref var entry = ref gpu.Pipelines[MaterialGpu.PipelineIndex(shaders, extraPass, mirrored, streams, prepassed)];
        if (entry.Pipeline.Handle == 0)
            entry = Pipelines.GetOrCreate(MaterialKey(gpu, shaders, mirrored, extraPass, streams, prepassed));
        return entry;
    }

    private PipelineKey MaterialKey(MaterialGpu gpu, ShaderSetId shaders, bool mirrored, bool extraPass, bool streams, bool prepassed)
    {
        var pass = shaders switch
        {
            ShaderSetId.MeshObjectId or ShaderSetId.MeshObjectIdSpatial => _idPassPrototype,
            ShaderSetId.MeshDepth or ShaderSetId.MeshDepthFoliage or ShaderSetId.MeshDepthImpostor or ShaderSetId.MeshDepthSkinned
                or ShaderSetId.MeshDepthSpatial => PrepassRenderPass,
            _ => _ctx.RenderPass,
        };
        // A spatial material's own shaders (ADR 0205) key by its shader; the shared ID shaders do not.
        var userShader = shaders is ShaderSetId.MeshSpatial or ShaderSetId.MeshDepthSpatial or ShaderSetId.MeshObjectIdSpatial ? gpu.UserShader : 0;
        var key = PipelineKey.ForMaterial(shaders, gpu.State, mirrored, pass, extraPass, streams, prepassed, userShader);
        // #486: water's colour draw leaves the depth to DrawDepthAfterBlended.
        return gpu.DepthAfterBlended && shaders is ShaderSetId.MeshWater or ShaderSetId.MeshWaterScene ? key with { DepthWrite = false } : key;
    }

    /// <summary>Pushes a fading instance's pair (#309) at offset 0 of the scene layouts' push range (<c>MeshFadePush</c>).</summary>
    private void PushFade(CommandBuffer cb, Vector2 fade) =>
        _ctx.Vk.CmdPushConstants(cb, _pipelineLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(Vector2), &fade);

    // The renderer's depth prepass render pass (ADR 0163; created on first use).
    private RenderPass PrepassRenderPass => (_ctx as IPostProcessHost)?.PrepassRenderPass
        ?? throw new InvalidOperationException("The renderer has no depth prepass.");

    // ── Frame: build ───────────────────────────────────────────────────────────

    private void ResetStatsIfNewFrame()
    {
        if (_statsFrame == CurrentFrame)
            return;
        _statsFrame = CurrentFrame;
        Stats = default;
    }

    /// <summary>
    /// The largest projected error, in pixels, a level of detail may have and still draw (G6.4; Godot's
    /// <c>mesh_lod_threshold</c>, <c>rendering.meshLodThreshold</c>; default 1). 0 always draws the surfaces themselves.
    /// </summary>
    public float MeshLodThreshold { get; set; } = 1f;

    /// <summary>
    /// Builds draw lists by asking every node instead of from the render world: slower, the same lists. For the test that
    /// compares the two (<c>RenderExtractionTests</c>).
    /// </summary>
    internal bool AsksEveryNode { get; set; }

    /// <summary>
    /// Culls and sorts <paramref name="world"/>'s geometry for <paramref name="camera"/> into <paramref name="view"/>
    /// (once per frame), collecting shadow casters when <paramref name="collectCasters"/>. <paramref name="viewHeight"/> is
    /// the view's height in pixels for the level-of-detail selection (0: the main view's render height).
    /// </summary>
    public void Prepare(MeshViewDraws view, World3D world, ICamera camera, bool collectCasters, uint viewHeight = 0)
    {
        if (view.PreparedFrame == CurrentFrame)
            return;
        ResetStatsIfNewFrame();
        view.PreparedFrame = CurrentFrame;
        view.Clear();
        view.Environment = world.GetFrameEnvironment();

        var viewMatrix = camera.ViewMatrix;
        var frustum = new Frustum(viewMatrix * camera.ProjectionMatrix);
        var cameraPosition = camera.Position;
        view.CameraPosition = cameraPosition;
        view.Origin = world.RenderOrigin;
        // Camera forward in world space: -Z of the view matrix's rotation (row-vector convention: its third column).
        var forward = -new Vector3(viewMatrix.M13, viewMatrix.M23, viewMatrix.M33);
        // G6.4: pixels per mesh unit at distance 1 (perspective) for the level-of-detail selection.
        var projection = camera.ProjectionMatrix;
        var lodPixelScale = LodSelection.PixelScale(projection, viewHeight != 0 ? viewHeight : _ctx.RenderExtent.Height);
        var lodPerspective = LodSelection.IsPerspective(projection);
        var requestNear = TextureRequests ? NearPlane(camera) : 0f; // ADR 0302
        // G6.5: the view's decals (the nearest MaxDecals visible ones) before the instances test against them.
        var decals = view.Decals;
        var entityDecals = world.EntityDecals;
        var anyDecals = world.DecalList.Count > 0 || entityDecals is { Rows.Count: > 0 };
        decals.Select(world.DecalList, frustum, cameraPosition, anyDecals ? EnsureDecalAtlas(world.DecalList, entityDecals?.Settings) : null, entityDecals?.Rows);
        Stats.Decals += decals.Count;

        var pass = new ViewPass
        {
            View = view,
            ViewMatrix = viewMatrix,
            Forward = forward,
            RequestNear = requestNear,
            Entities = world.EntityMeshes,
            Lens = new CullLens
            {
                Frustum = frustum,
                CameraPosition = cameraPosition,
                LodPixelScale = lodPixelScale,
                LodPerspective = lodPerspective,
                LodThreshold = MeshLodThreshold,
                CollectCasters = collectCasters,
            },
        };
        _prepared.Add(view);
        view.World = world.RenderWorld;
        view.Lens = pass.Lens;
        if (AsksEveryNode)
        {
            foreach (var node in world.GeometryList)
                if (node.IsVisibleInTree())
                    AddFromNode(node, pass);
        }
        else
        {
            Extract(world);
            view.RowVersion = view.World.RowVersion;
            AddInstances(world.RenderWorld, pass);
            if (pass.Entities is { } entities)
                AddMultiMeshes(entities.Multis, pass);
        }

        view.Opaque.Sort();
        view.Transparent.Sort();
        view.Casters.Sort();
        if (decals.Count > 0)
        {
            decals.Upload(_ctx, view.Origin);
            if (!_decalSelections.Contains(decals))
                _decalSelections.Add(decals);
        }
    }

    /// <summary>What one view of <see cref="Prepare"/> compares every instance with.</summary>
    private struct ViewPass
    {
        public MeshViewDraws View;
        public Matrix4x4 ViewMatrix;
        public Vector3 Forward;
        public float RequestNear;

        /// <summary>The meshes of the world's entities.</summary>
        public EntityMeshes? Entities;
        public CullLens Lens;
    }

    /// <summary>
    /// Brings <paramref name="world"/>'s render world up to date, once per frame (#361): reads the nodes that reported a
    /// change or whose mesh changed. Nodes with nothing to draw yet are tried again next time.
    /// </summary>
    private void Extract(World3D world)
    {
        var render = world.RenderWorld;
        var frame = CurrentFrame;
        var first = render.CheckedFrame != frame;
        if (first || !ReferenceEquals(render.Renderer, this))
        {
            render.CheckedFrame = frame;
            if (!ReferenceEquals(render.Renderer, this) || render.ChainGeneration != Material.ChainGeneration)
            {
                render.Renderer = this;
                render.ChainGeneration = Material.ChainGeneration;
                render.MarkAllDirty();
            }
            else
            {
                CheckMeshes(render, frame);
            }
        }

        // A world that was not drawn for a while shows no motion for what happened meanwhile.
        var number = (uint)(frame >> 16);
        var moves = number - render.ReadFrame <= 1;
        render.ReadFrame = number;
        if (render.DirtyCount > 0)
        {
            foreach (var node in render.TakeDirty())
                if (!Refresh(render, node, number, moves))
                    render.MarkDirty(node);
            render.FinishDirty();
        }

        if (first)
        {
            world.EntityMeshes?.Extract(this, render, world.OriginCell, number, moves);
            render.MoveToAreas(); // later in the frame, the views before refer to the rows
        }
    }

    // Reads a node into its columns; false when it has to be read again next frame (its resources are not there yet).
    private bool Refresh(RenderWorld render, GeometryInstance3D node, uint frame, bool moves)
    {
        ref var instance = ref render.Instance(node);
        moves &= (instance.Flags & RenderInstanceFlags.Ready) != 0;
        instance.Flags = RenderInstanceFlags.None;
        if (!node.IsVisibleInTree())
            return true; // it reports becoming visible
        if (!node.ReportsRenderChanges)
        {
            instance.Flags = RenderInstanceFlags.Visible | RenderInstanceFlags.PerFrame;
            return true;
        }

        if (!Create(node, out var started))
            return false;
        EndCreation(started);
        if (node.GpuMesh is not { HasGeometry: true } mesh)
            return false;
        if (mesh.IsSkinned)
        {
            instance.Flags = RenderInstanceFlags.Visible | RenderInstanceFlags.PerFrame;
            return true;
        }

        var model = node.ModelMatrix;
        var range = node.GetRenderRange(LodSelection.MaxScale(model));
        render.Write(node, model, (node.CustomAabb ?? mesh.Bounds).Transform(model), range, frame, moves);
        var mirrored = IsMirrored(model);
        var set = SetFor(node, mesh, mirrored);
        var flags = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;
        if (node.CastShadows)
            flags |= RenderInstanceFlags.CastsShadows;
        if (mirrored)
            flags |= RenderInstanceFlags.Mirrored;
        if (range.Begin > 0f || range.End > 0f)
            flags |= RenderInstanceFlags.HasRange;
        if (node.MayOverrideRange)
            flags |= RenderInstanceFlags.AsksRange;
        if (node.VisibilityRangeFadeMode == VisibilityRangeFadeMode.Self)
            flags |= RenderInstanceFlags.Fades;
        instance.Mesh = mesh.Slot;
        instance.MeshGeneration = mesh.Generation;
        instance.Set = set.Slot;
        instance.CasterLod = node.ShadowCasterLod;
        instance.Flags = flags;
        node.RenderLod = 0;
        return true;
    }

    // Syncs a node, its GPU resources created within the frame's budget while a load warms up (ADR 0238); false when it has
    // nothing to draw this frame. started: when creating began, for EndCreation.
    private bool Create(GeometryInstance3D node, out long started)
    {
        started = SceneLoadPacing.IsActive && NeedsCreation(node) ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (started != 0 && (System.Diagnostics.Stopwatch.GetElapsedTime(0, _creationTicks) >= LoadCreationBudget || LayersDecoding(node)))
        {
            _deferredCreations++;
            return false;
        }

        if (Sync(node))
            return true;
        EndCreation(started);
        return false;
    }

    private void EndCreation(long started)
    {
        if (started != 0)
            _creationTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started;
    }

    // An instance whose node is asked for every view: a generated or skinned mesh, a multimesh, a billboard.
    private void AddFromNode(GeometryInstance3D node, in ViewPass pass)
    {
        if (!Create(node, out var started))
            return;

        Stats.Instances++;
        var mesh = node.GpuMesh!;
        // ADR 0207: a skinned instance draws its own pre-skinned vertices (a per-instance view of the mesh) and is
        // culled with its posed bounds.
        var pose = mesh.IsSkinned ? node.PrepareSkin(CurrentFrame) : null;
        if (pose is not null)
            mesh = SyncSkin(node, mesh, pose);
        var model = Billboard.Face(node.ModelMatrix, node.RenderBillboard, pass.ViewMatrix);
        if (node.RenderFixedPixelSize > 0f)
            model = Billboard.FixedSize(model, node.RenderFixedPixelSize, pass.ViewMatrix, pass.Lens.LodPixelScale, pass.Lens.LodPerspective);

        Aabb bounds;
        MultiMeshGpu? multi = null;
        if (node is MultiMeshInstance3D multiNode)
        {
            multi = multiNode.Multimesh is { } multimesh
                ? SyncMultiMesh(ref multiNode.GpuMultiMesh, multimesh, mesh, model, node.ObjectId, node.GetWorld3D()?.RenderOrigin ?? default)
                : null;
            EndCreation(started);
            if (multi is null)
                return;
            bounds = multi.WorldBounds;
        }
        else
        {
            EndCreation(started);
            bounds = (pose?.Bounds ?? mesh.Bounds).Transform(model);
        }

        if (node.CustomAabb is { } custom && multi?.Indirect is null)
            bounds = custom.Transform(model);

        var inRange = node.IsInVisibilityRange(pass.Lens.CameraPosition, bounds);
        var fade = inRange && multi is null ? node.GetVisibilityFade(pass.Lens.CameraPosition, bounds) : new Vector2(1f, 0f);
        AddInstance(pass, LookOf(node, pass.View.World!.IndexOf(node), pass, bounds, inRange), mesh, model, bounds, multi, IsMirrored(model), inRange, fade, LodSelection.MaxScale(model), node.LodBias);
    }

    /// <summary>What <see cref="AddInstance"/> draws of an instance besides its mesh and place.</summary>
    private readonly struct InstanceLook
    {
        /// <summary>Null for an entity's.</summary>
        public GeometryInstance3D? Node { get; init; }

        /// <summary><see cref="RenderInstance.Node"/>.</summary>
        public int Place { get; init; }
        public uint ObjectId { get; init; }
        public MaterialGpu?[] Materials { get; init; }
        public MeshExtraPass[] Extras { get; init; }

        /// <summary>The shadow passes it casts into; 0 for none.</summary>
        public byte CasterPasses { get; init; }

        /// <summary>Its shadow has a range of its own and does not fade with it.</summary>
        public bool ShadowRange { get; init; }

        /// <summary><see cref="SingleInstance.FacesCamera"/>.</summary>
        public bool FacesCamera { get; init; }
    }

    private static InstanceLook LookOf(GeometryInstance3D node, int place, in ViewPass pass, in Aabb bounds, bool inRange, bool casts = true) => new()
    {
        Node = node,
        Place = place,
        ObjectId = node.ObjectId,
        Materials = node.GpuMaterials,
        Extras = node.GpuExtraPasses,

        // Casters cast where they are drawn, or over their own shadow range (ADR 0179); a coarse caster (a tree's
        // coarse shadow level, an impostor) also casts into the coarse passes from any distance.
        CasterPasses = casts && pass.Lens.CollectCasters && node.CastShadows
            ? CasterPasses(node.ShadowCasterLod, node.HasShadowRange ? node.IsInShadowRange(pass.Lens.CameraPosition, bounds) : inRange)
            : (byte)0,
        ShadowRange = node.HasShadowRange,
    };

    // The shadow casters and draws of one instance. fade (#309): a single instance in a fade band dithers (its
    // StandardMaterial3D surfaces), shadows too.
    private void AddInstance(in ViewPass pass, in InstanceLook look, MeshGpu mesh, in Matrix4x4 model, in Aabb bounds, MultiMeshGpu? multi,
        bool mirrored, bool inRange, Vector2 fade, float maxScale, float lodBias, int row = -1)
    {
        var view = pass.View;
        var decals = view.Decals;
        var materials = look.Materials;
        var surfaces = mesh.Surfaces;
        var multiInstances = multi?.Instances;
        var multiCount = multi?.Count ?? 0u;
        var multiPrevious = multi?.PreviousInstances; // last frame's instances (binding 3), when they moved
        var gpuSource = multi?.Indirect is not null ? multi : null; // a GPU instance source: its own level, bounds and commands

        // G6.4: the error a level may have here; casters use the same level as the lit surface, even when culled.
        var allowedError = mesh.MaxLevels > 1
            ? LodSelection.AllowedError(pass.Lens.LodPixelScale, pass.Lens.LodPerspective, LodSelection.Distance(pass.Lens.CameraPosition, bounds),
                maxScale, pass.Lens.LodThreshold, lodBias)
            : 0f;
        var fades = fade.X < 1f || fade.Y > 0f;
        if (look.CasterPasses != 0)
            AddCasters(view, look, model, mesh, mirrored, bounds, multiInstances, multiCount, gpuSource, allowedError, fades && !look.ShadowRange, fade);

        if (!inRange)
        {
            Stats.OutOfRange++;
            return;
        }

        for (var s = 0; s < surfaces.Length; s++)
            if (materials[s] is { NeedsStreams: true })
                mesh.EnsureStreams();

        if (!pass.Lens.Frustum.Intersects(bounds))
        {
            Stats.Culled++;
            return;
        }

        if (TextureRequests)
            RequestTextures(look.Node, mesh, materials, model, bounds, pass.Lens.CameraPosition, pass.Lens.LodPixelScale, pass.Lens.LodPerspective, pass.RequestNear);

        var depth = Vector3.Dot(bounds.Center - pass.Lens.CameraPosition, pass.Forward);
        var lods = mesh.Lods;
        var nodeLod = 0;
        var single = view.AddSingle(new SingleInstance { Model = model, ObjectId = look.ObjectId, Node = look.Place, Row = row, FacesCamera = look.FacesCamera });
        var decalMask = decals.Count > 0 && multiInstances is null ? decals.MaskFor(bounds) : 0u;
        if (decalMask != 0u)
            Stats.DecalInstances++;
        for (var s = 0; s < surfaces.Length; s++)
        {
            if (surfaces[s].IndexCount == 0 || materials[s] is not { } material)
                continue;
            var lod = gpuSource?.LodOf(s) ?? LodSelection.Select(lods[s], allowedError);
            nodeLod = Math.Max(nodeLod, lod);
            var surfaceFades = fades && PipelineKey.SupportsFade(material.ColorShaders);
            var pipeline = GetPipeline(material, material.ColorShaders, mirrored, streams: surfaces[s].HasStreams, fade: surfaceFades);
            var item = new MeshDrawItem
            {
                Fades = surfaceFades,
                Fade = surfaceFades ? fade : default,
                First = view.Reserve(1),
                Count = 1,
                Mesh = mesh,
                Material = material,
                Pipeline = pipeline,
                Surface = s,
                Lod = lod,
                Mirrored = mirrored,
                Instances = multiInstances,
                InstanceCount = multiCount,
                Indirect = gpuSource?.Indirect,
                PreviousInstances = multiPrevious,
            };
            view.Instances[item.First] = new PlacedInstance { Row = single, DecalMask = material.ReceivesDecals ? decalMask : 0u };
            if (material.State.IsTransparent)
            {
                view.Transparent.Add(DrawSortKey.Transparent(material.RenderPriority, depth, pipeline.Id, material.Id), item);
                if (material.RefractsScene)
                    view.SceneReaders++;
                if (material.DepthAfterBlended)
                    view.DepthAfterBlended++;
            }
            else
            {
                view.Opaque.Add(DrawSortKey.Opaque(pipeline.Id, material.Id, mesh.Id, s, lod), item);
            }

            Stats.SurfaceInstances++;
            if (surfaceFades)
                Stats.FadingSurfaceInstances++;
            if (lod != 0)
                Stats.LodSurfaceInstances++;
            Stats.MultiMeshInstances += (int)multiCount;
        }

        look.Node?.RenderLod = nodeLod;
        foreach (var extra in look.Extras)
        {
            if (surfaces[extra.Surface].IndexCount == 0)
                continue;
            var lod = gpuSource?.LodOf(extra.Surface) ?? LodSelection.Select(lods[extra.Surface], allowedError);
            var material = extra.Material;
            if (material.NeedsStreams)
                mesh.EnsureStreams();
            var extraFades = fades && PipelineKey.SupportsFade(material.ColorShaders);
            var pipeline = GetPipeline(material, material.ColorShaders, mirrored, extraPass: true, streams: surfaces[extra.Surface].HasStreams,
                fade: extraFades);
            var item = new MeshDrawItem
            {
                Fades = extraFades,
                Fade = extraFades ? fade : default,
                First = view.Reserve(1),
                Count = 1,
                Mesh = mesh,
                Material = material,
                Pipeline = pipeline,
                Surface = extra.Surface,
                Lod = lod,
                Mirrored = mirrored,
                Extra = true,
                Instances = multiInstances,
                InstanceCount = multiCount,
                Indirect = gpuSource?.Indirect,
                PreviousInstances = multiPrevious,
            };
            view.Instances[item.First] = new PlacedInstance { Row = single };
            if (material.State.IsTransparent)
                view.Transparent.Add(DrawSortKey.Transparent(material.RenderPriority, depth, pipeline.Id, material.Id), item);
            else
                view.Opaque.Add(DrawSortKey.Opaque(pipeline.Id, material.Id, mesh.Id, extra.Surface, lod), item);
            Stats.SurfaceInstances++;
        }
    }

    // G6.5: the shared decal atlas, rebuilt when a decal of this world shows a texture it does not hold.
    private DecalAtlas EnsureDecalAtlas(List<Decal> decals, List<DecalSettings>? entities)
    {
        var atlas = _decalAtlas ??= new DecalAtlas(_ctx);
        var holds = true;
        foreach (var decal in decals)
            holds = holds && Holds(atlas, decal);
        if (entities is not null)
        {
            foreach (var settings in entities)
                holds = holds && Holds(atlas, settings);
        }

        if (!holds)
            atlas.Rebuild(entities is null ? decals : [.. decals, .. entities]);
        return atlas;

        static bool Holds(DecalAtlas atlas, IDecalSettings decal) =>
            atlas.Holds(decal.TextureAlbedo) && atlas.Holds(decal.TextureNormal) && atlas.Holds(decal.TextureOrm) && atlas.Holds(decal.TextureEmission);
    }

    /// <summary>The shared decal atlas (G6.5), once a world had decals.</summary>
    internal DecalAtlas? DecalAtlas => _decalAtlas;

    /// <summary>Caster pass mask: the fine shadow passes (nearer cascades, atlas tiles, cubes).</summary>
    internal const byte FinePasses = 1;

    /// <summary>Caster pass mask: the coarse shadow passes (<see cref="ShadowPass.Coarse"/>: far cascades, the far shadow).</summary>
    internal const byte CoarsePasses = 2;

    // One caster item per shadow-casting surface of node.
    private static void AddCasters(MeshViewDraws view, in InstanceLook look, in Matrix4x4 model, MeshGpu mesh, bool mirrored, in Aabb bounds,
        GpuBuffer? multiInstances, uint multiCount, MultiMeshGpu? gpuSource, float allowedError, bool fades, Vector2 fade)
    {
        var materials = look.Materials;
        var surfaces = mesh.Surfaces;
        var lods = mesh.Lods;
        var casts = false;
        for (var s = 0; s < surfaces.Length; s++)
        {
            if (surfaces[s].IndexCount == 0 || materials[s] is not { } m || !m.State.CastsShadows)
                continue;
            if (m.NeedsStreams)
                mesh.EnsureStreams();
            var cull = m.State.EffectiveCull;
            var foliage = m.FoliageCaster;
            var impostor = m.ImpostorCaster;
            var spatial = m.SpatialCaster; // ADR 0205: its vertex() and alpha scissor run in the shadow pass
            var cutout = CasterMaterial(m);
            var lod = gpuSource?.LodOf(s) ?? LodSelection.Select(lods[s], allowedError);
            var surfaceFades = fades && PipelineKey.SupportsFade(m.ColorShaders); // as its lit surface (#309)
            view.Casters.Add(CasterKey(cull, mirrored, cutout?.Id ?? 0, mesh.Id, s, lod, surfaceFades),
                new ShadowCasterItem
                {
                    ObjectId = look.ObjectId,
                    Model = model,
                    Mesh = mesh,
                    Surface = s,
                    Lod = lod,
                    Cull = cull,
                    Mirrored = mirrored,
                    Cutout = cutout,
                    Foliage = foliage,
                    Impostor = impostor,
                    Spatial = spatial,
                    Bounds = bounds,
                    Instances = multiInstances,
                    InstanceCount = multiCount,
                    Indirect = gpuSource?.Indirect,
                    Passes = look.CasterPasses,
                    Fades = surfaceFades,
                    Fade = surfaceFades ? fade : default,
                });
            casts = true;
        }

        if (casts)
            view.CasterBounds = view.CasterBounds.Merge(bounds);
    }

    /// <summary>Triangles of a draw of <paramref name="indexCount"/> indices (a triangle list) × <paramref name="instances"/>.</summary>
    internal static long TrianglesOf(uint indexCount, uint instances) => indexCount / 3 * (long)instances;

    /// <summary>
    /// The shadow passes a caster draws into (ADR 0167, 0179): <paramref name="castsFine"/> (in its visibility range, or
    /// its shadow range) puts it into the fine passes, and an <see cref="ShadowCasterLod.All"/> caster into the coarse ones
    /// too; a <see cref="ShadowCasterLod.Coarse"/> caster is in the coarse passes from any distance, a
    /// <see cref="ShadowCasterLod.Fine"/> one never.
    /// </summary>
    internal static byte CasterPasses(ShadowCasterLod lod, bool castsFine) => lod switch
    {
        ShadowCasterLod.Fine => castsFine ? FinePasses : (byte)0,
        ShadowCasterLod.Coarse => castsFine ? (byte)(FinePasses | CoarsePasses) : CoarsePasses,
        _ => castsFine ? (byte)(FinePasses | CoarsePasses) : (byte)0,
    };

    /// <summary>
    /// Caster sort key: <c>[fade 1][cull 2][mirrored 1][cutout material 20][mesh 20][surface 12][lod 3]</c>: opaque casters
    /// (material 0) first, so pipelines and material sets change as rarely as possible; fading casters (#309) last.
    /// </summary>
    internal static ulong CasterKey(CullMode cull, bool mirrored, int cutoutMaterialId, int meshId, int surface, int lod = 0, bool fades = false) =>
        (fades ? 1ul << 58 : 0ul) | ((ulong)cull & 0x3) << 56 | (mirrored ? 1ul << 55 : 0ul) | ((ulong)(uint)cutoutMaterialId & 0xFFFFF) << 35 |
        ((ulong)(uint)meshId & 0xFFFFF) << 15 | ((ulong)(uint)surface & 0xFFF) << 3 | ((ulong)(uint)lod & 0x7);

    internal static bool IsMirrored(in Matrix4x4 model) => Determinant3(model) < 0f;

    internal static float Determinant3(in Matrix4x4 m) =>
        m.M11 * (m.M22 * m.M33 - m.M23 * m.M32) -
        m.M12 * (m.M21 * m.M33 - m.M23 * m.M31) +
        m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);

    // ── Frame: record ──────────────────────────────────────────────────────────

    /// <summary>
    /// Writes the instances of every view the frame prepared. Call once the frame is recording, before anything can add or
    /// remove a node: the views refer to rows of the render world. A view prepared later writes its own when it first draws.
    /// </summary>
    public void WriteInstances()
    {
        foreach (var view in _prepared)
            if (!IsStale(view))
                EnsureInstances(view);
        RecordGpuCulls(_ctx.CurrentCommandBuffer);
        _prepared.Clear();
    }

    /// <summary>
    /// Writes the view's colour-pass instances (opaque then transparent) once per frame; for a prepassed view (ADR 0163)
    /// followed by a block of their previous model matrices, read at the same instance index through
    /// binding 3 bound <see cref="MeshViewDraws.PreviousInstanceOffset"/> bytes further in. False when there is nothing to draw.
    /// </summary>
    private bool EnsureInstances(MeshViewDraws view)
    {
        if (view.InstancesFrame == CurrentFrame && (view.InstanceBuffer is null || !view.Prepassed || view.HasPreviousInstances))
            return view.InstanceBuffer is not null;
        view.InstancesFrame = CurrentFrame;
        view.HasPreviousInstances = false;
        view.InstanceBuffer = null;
        var count = view.InstanceCount;
        if (count == 0 || view.World is not { } world || view.RowVersion != world.RowVersion)
            return false;

        _instanceWriter.Clear();
        PlaceDraws(view.Opaque);
        PlaceDraws(view.Transparent);
        if (view.Prepassed)
            foreach (ref var single in view.Singles.AsSpan(0, view.SingleCount))
                single.Previous = single.FacesCamera ? single.Model with { Translation = view.Rows.Previous(single.Row, (uint)_ctx.FrameNumber).Translation }
                    : single.Row >= 0 ? view.Rows.Previous(single.Row, (uint)_ctx.FrameNumber)
                    : single.Node < 0 ? single.Model // an entity's multimesh, whose buffer says how its instances moved
                    : world.NodeAt(single.Node).Motion.Previous(single.Model, _ctx.FrameNumber);

        fixed (MeshInstanceData* data = _instances.Allocate(view.Prepassed ? count * 2 : count, out var buffer, out var first))
        {
            _instanceWriter.Write(view.Rows, view.Instances, view.Singles, (uint)_ctx.FrameNumber, data, view.Prepassed ? data + count : null, view.Origin);
            view.InstanceBuffer = buffer;
            view.FirstInstance = first;
        }

        view.PreviousInstanceOffset = (ulong)count * MeshInstanceData.Size;
        view.HasPreviousInstances = view.Prepassed;
        return true;
    }

    // Gives a list's draws their instances' places, in its order: equal draws next to each other become one.
    private void PlaceDraws(DrawList<MeshDrawItem> list)
    {
        for (var k = 0; k < list.Count; k++)
        {
            ref var item = ref list[k];
            item.Place = (uint)_instanceWriter.Add(item.First, item.Count);
        }
    }

    /// <summary>Records the view's opaque and cutout draws (inside a scene pass; the frame view must be current).</summary>
    public void DrawOpaque(MeshViewDraws view, CommandBuffer cb) => DrawList(view, view.Opaque, cb, ShaderSetId.MeshLit);

    /// <summary>Records the view's blended draws, back to front.</summary>
    public void DrawTransparent(MeshViewDraws view, CommandBuffer cb) =>
        DrawList(view, view.Transparent, cb, ShaderSetId.MeshLit);

    /// <summary>
    /// Records the depth of the view's water (#486, <see cref="MaterialGpu.DepthAfterBlended"/>), after every blended draw
    /// of the view (meshes, particles, labels): they tested the depth without the surface, and what reads the scene depth
    /// after the pass (the volumetric fog's march, depth of field) finds it. The colour draw's vertex shader and sets, no fragment stage.
    /// </summary>
    public void DrawDepthAfterBlended(MeshViewDraws view, CommandBuffer cb) =>
        DrawList(view, view.Transparent, cb, ShaderSetId.MeshLit, depthOnly: true);

    /// <summary>Records every draw of the view into an object-ID pass (pipelines built for <see cref="ObjectIdTargetDesc"/>).</summary>
    public void DrawObjectIds(MeshViewDraws view, CommandBuffer cb)
    {
        DrawList(view, view.Opaque, cb, ShaderSetId.MeshObjectId);
        DrawList(view, view.Transparent, cb, ShaderSetId.MeshObjectId);
    }

    /// <summary>
    /// Records the view's depth prepass (ADR 0163; inside the prepass render pass, the frame view current, the view
    /// <see cref="MeshViewDraws.Prepassed"/>): every opaque and cutout surface of a <see cref="MaterialGpu.Prepassable"/>
    /// material, with this frame's and last frame's model matrices (binding 3) for the velocity. Next passes and overlays
    /// are not prepassed.
    /// </summary>
    public void DrawPrepass(MeshViewDraws view, CommandBuffer cb) => DrawDepthAndVelocity(view, view.Opaque, translucent: false, cb);

    /// <summary>
    /// Records the depth and motion vectors of the view's glass (#293; inside the prepass's translucent pass, which
    /// loads the scene depth and velocity, before TAA resolves; the view <see cref="MeshViewDraws.Prepassed"/>): every
    /// blended surface of a <see cref="MaterialGpu.TranslucentPrepassable"/> material, with the prepass shaders.
    /// </summary>
    public void DrawTranslucentDepthAndVelocity(MeshViewDraws view, CommandBuffer cb) =>
        DrawDepthAndVelocity(view, view.Transparent, translucent: true, cb);

    /// <summary>Whether <see cref="DrawTranslucentDepthAndVelocity"/> has anything to draw this frame.</summary>
    public bool HasTranslucentDepthAndVelocity(MeshViewDraws view)
    {
        if (!view.Prepassed || IsStale(view))
            return false;
        for (var k = 0; k < view.Transparent.Count; k++)
        {
            if (!view.Transparent[k].Extra && view.Transparent[k].Material.TranslucentPrepassable)
                return true;
        }

        return false;
    }

    // A view keeps the draws of the last frame that prepared it, and a node freed since (a scene change into a world without
    // geometry, which prepares nothing) has released their meshes and materials: only this frame's draws are recorded.
    private bool IsStale(MeshViewDraws view) => view.PreparedFrame != CurrentFrame;

    private void DrawDepthAndVelocity(MeshViewDraws view, DrawList<MeshDrawItem> list, bool translucent, CommandBuffer cb)
    {
        if (list.Count == 0 || !view.Prepassed || IsStale(view))
            return;
        ResetStatsIfNewFrame();
        if (!EnsureInstances(view))
            return;
        var instanceBuffer = view.InstanceBuffer!;
        var vk = _ctx.Vk;
        var frame = _ctx.Frame;
        PipelineBuilder.SetViewport(vk, cb, frame.Extent, flipY: true);
        frame.Bind(cb, _pipelineLayout, _shadowDescriptors);
        PushFade(cb, new Vector2(1f, 0f)); // #309: Mesh(Depth).vk.frag read the pair under kFade, which validation counts as a use

        var instanceHandle = instanceBuffer.Handle;
        var zero = 0ul;
        var previousOffset = view.PreviousInstanceOffset;
        vk.CmdBindVertexBuffers(cb, 1, 1, &instanceHandle, &zero);
        vk.CmdBindVertexBuffers(cb, VertexLayouts.PreviousInstanceBinding, 1, &instanceHandle, &previousOffset);
        var boundInstances = instanceHandle;
        var boundPrevious = instanceHandle;

        Pipeline boundPipeline = default;
        MaterialGpu? boundMaterial = null;
        MeshGpu? boundMesh = null;
        var count = list.Count;
        var i = 0;
        while (i < count)
        {
            ref var item = ref list[i];
            var end = i + 1;
            var instanceCount = (uint)item.Count;
            while (end < count && SameDraw(ref item, ref list[end]))
                instanceCount += (uint)list[end++].Count;

            var material = item.Material;
            if (item.Extra || !(translucent ? material.TranslucentPrepassable : material.Prepassable))
            {
                i = end;
                continue;
            }

            var range = item.Mesh.Range(item.Surface, item.Lod);
            // ADR 0207: a skinned instance's previous pose comes from last frame's skinned vertices (binding 5).
            var skinned = item.Mesh.Skin is not null && !range.HasStreams && material.DepthShaders == ShaderSetId.MeshDepth;
            var pipeline = GetPipeline(material, skinned ? ShaderSetId.MeshDepthSkinned : material.DepthShaders, item.Mirrored,
                streams: range.HasStreams, fade: item.Fades).Pipeline;
            if (pipeline.Handle != boundPipeline.Handle)
            {
                vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
                boundPipeline = pipeline;
                Stats.PipelineBinds++;
            }

            if (!ReferenceEquals(material, boundMaterial))
            {
                // The shared layout's set 2 (a terrain splat material's default set: the prepass reads no splat data); a
                // spatial material's own set with its shader's layout (ADR 0205).
                var set = material.Spatial?.Set ?? material.Set;
                vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, material.Spatial?.Shader.Layout ?? _pipelineLayout, 2, 1, &set, 0, null);
                boundMaterial = material;
                Stats.MaterialBinds++;
            }

            if (!ReferenceEquals(item.Mesh, boundMesh))
            {
                BindMesh(vk, cb, item.Mesh);
                boundMesh = item.Mesh;
            }

            if (skinned)
            {
                var previousVertices = (item.Mesh.Skin!.Previous ?? item.Mesh.Vertices!).Handle;
                vk.CmdBindVertexBuffers(cb, VertexLayouts.PreviousSkinnedBinding, 1, &previousVertices, &zero);
            }

            // A multimesh draws its own instances at binding 1, and at binding 3 last frame's when it has them (a GPU
            // source's, a moved CPU multimesh's with KeepPreviousTransforms), else its own again (zero velocity).
            var instances = item.Instances?.Handle ?? instanceHandle;
            var previousInstances = item.PreviousInstances?.Handle ?? instances;
            if (instances.Handle != boundInstances.Handle || previousInstances.Handle != boundPrevious.Handle)
            {
                var previous = item.Instances is null ? previousOffset : 0ul;
                vk.CmdBindVertexBuffers(cb, 1, 1, &instances, &zero);
                vk.CmdBindVertexBuffers(cb, VertexLayouts.PreviousInstanceBinding, 1, &previousInstances, &previous);
                boundInstances = instances;
                boundPrevious = previousInstances;
            }

            if (item.Fades)
                PushFade(cb, item.Fade);
            if (item.Indirect is not null)
                DrawIndirect(vk, cb, item.Indirect, item.IndirectBase + item.Surface);
            else if (item.Instances is not null)
                vk.CmdDrawIndexed(cb, range.IndexCount, item.InstanceCount, range.FirstIndex, range.VertexOffset, 0);
            else
                vk.CmdDrawIndexed(cb, range.IndexCount, instanceCount, range.FirstIndex, range.VertexOffset, view.FirstInstance + item.Place);
            Stats.PrepassDrawCalls++;
            i = end;
        }
    }

    private void DrawList(MeshViewDraws view, DrawList<MeshDrawItem> list, CommandBuffer cb, ShaderSetId shaders,
        bool depthOnly = false)
    {
        if (list.Count == 0 || IsStale(view) || (depthOnly && view.DepthAfterBlended == 0))
            return;
        ResetStatsIfNewFrame();
        if (!EnsureInstances(view))
            return;
        var instanceBuffer = view.InstanceBuffer!;
        var vk = _ctx.Vk;
        var frame = _ctx.Frame;
        PipelineBuilder.SetViewport(vk, cb, frame.Extent, flipY: true);
        frame.Bind(cb, _pipelineLayout, _shadowDescriptors);
        PushFade(cb, new Vector2(1f, 0f)); // #309: Mesh(Depth).vk.frag read the pair under kFade, which validation counts as a use

        var instanceHandle = instanceBuffer.Handle;
        var zero = 0ul;
        vk.CmdBindVertexBuffers(cb, 1, 1, &instanceHandle, &zero);
        var boundInstances = instanceHandle;

        Pipeline boundPipeline = default;
        MaterialGpu? boundMaterial = null;
        MeshGpu? boundMesh = null;
        var leanSets = false; // ADR 0299: set 0 is the lean variant (water-scene and terrain splat runs)
        var count = list.Count;
        var i = 0;
        while (i < count)
        {
            ref var item = ref list[i];
            var end = i + 1;
            var instanceCount = (uint)item.Count;
            while (end < count && SameDraw(ref item, ref list[end]))
                instanceCount += (uint)list[end++].Count;

            if (shaders == ShaderSetId.MeshObjectId && item.Extra)
            {
                i = end; // overlays and next passes are not pickable
                continue;
            }

            if (depthOnly && (item.Extra || !item.Material.DepthAfterBlended))
            {
                i = end;
                continue;
            }

            // ADR 0173: refracting water reads the view's scene copy when the view made one (else its alpha-blended look).
            var sceneShaders = shaders == ShaderSetId.MeshObjectId ? shaders
                : item.Material.RefractsScene && view.Scene is not null ? ShaderSetId.MeshWaterScene : item.Material.ColorShaders;

            // ADR 0163: after a depth prepass its surfaces test the prepass depth and do not write it (cutouts: EQUAL, no discard).
            var pipeline = depthOnly
                ? Pipelines.GetOrCreate(MaterialKey(item.Material, sceneShaders, item.Mirrored, false, false, false) with { DepthWrite = true, DepthOnly = true }).Pipeline
                : shaders == ShaderSetId.MeshObjectId ? GetPipeline(item.Material, item.Material.IdShaders, item.Mirrored).Pipeline
                : sceneShaders == ShaderSetId.MeshWaterScene ? GetPipeline(item.Material, sceneShaders, item.Mirrored, extraPass: item.Extra).Pipeline
                : view.Prepassed && !item.Extra && item.Material.Prepassable
                    ? GetPipeline(item.Material, item.Material.ColorShaders, item.Mirrored, streams: item.Mesh.Surfaces[item.Surface].HasStreams, prepassed: true,
                        fade: item.Fades).Pipeline
                    : item.Pipeline.Pipeline;
            if (pipeline.Handle != boundPipeline.Handle)
            {
                vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
                boundPipeline = pipeline;
                Stats.PipelineBinds++;
            }

            // ADR 0299: water-scene and terrain splat runs bind set 0 without its sampled images, which disturbs the later
            // sets: rebind them. Both lean layouts share sets 0-1 and the push range, so one bind serves either.
            var water = UsesSceneLayout(sceneShaders);
            var lean = water || sceneShaders == ShaderSetId.MeshTerrainSplat;
            if (lean != leanSets)
            {
                if (lean)
                    frame.BindLean(cb, LayoutFor(sceneShaders), _shadowDescriptors);
                else
                    frame.Bind(cb, _pipelineLayout, _shadowDescriptors);
                leanSets = lean;
                boundMaterial = null;
            }

            if (!ReferenceEquals(item.Material, boundMaterial))
            {
                if (water)
                {
                    BindWaterScene(cb, view, item.Material); // ADR 0173: sets 2 and 3 and the push block
                }
                else
                {
                    // Terrain splat colour draws bind their own set 2 with their layout (sets 0 and 1: the lean ones, above).
                    // A spatial material binds its own set in every pass, with its shader's layout (ADR 0205).
                    var splat = shaders != ShaderSetId.MeshObjectId && item.Material.ColorShaders == ShaderSetId.MeshTerrainSplat;
                    var set = item.Material.Spatial is { } spatial ? spatial.Set : splat ? item.Material.Splat!.Set : item.Material.Set;
                    var layout = item.Material.Spatial?.Shader.Layout ?? (splat ? _splatPipelineLayout : _pipelineLayout);
                    vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, 2, 1, &set, 0, null);
                }
                boundMaterial = item.Material;
                Stats.MaterialBinds++;
            }

            if (!ReferenceEquals(item.Mesh, boundMesh))
            {
                BindMesh(vk, cb, item.Mesh);
                boundMesh = item.Mesh;
            }

            // A multimesh draws its own instances; the view's buffer comes back for the next run.
            var instances = item.Instances?.Handle ?? instanceHandle;
            if (instances.Handle != boundInstances.Handle)
            {
                vk.CmdBindVertexBuffers(cb, 1, 1, &instances, &zero);
                boundInstances = instances;
            }

            var range = item.Mesh.Range(item.Surface, item.Lod);
            var drawInstances = item.Instances is not null ? item.InstanceCount : instanceCount;
            if (item.Fades && shaders != ShaderSetId.MeshObjectId)
                PushFade(cb, item.Fade);
            if (item.Indirect is not null)
                DrawIndirect(vk, cb, item.Indirect, item.IndirectBase + item.Surface);
            else if (item.Instances is not null)
                vk.CmdDrawIndexed(cb, range.IndexCount, item.InstanceCount, range.FirstIndex, range.VertexOffset, 0);
            else
                vk.CmdDrawIndexed(cb, range.IndexCount, drawInstances, range.FirstIndex, range.VertexOffset, view.FirstInstance + item.Place);
            if (shaders == ShaderSetId.MeshObjectId)
            {
                Stats.ObjectIdDrawCalls++;
            }
            else
            {
                Stats.DrawCalls++;
                Stats.Triangles += TrianglesOf(range.IndexCount, drawInstances);
            }
            i = end;
        }

        if (leanSets)
            frame.Bind(cb, _pipelineLayout, _shadowDescriptors); // later draws expect the normal set 0
    }

    // Binds a mesh's vertices (binding 0), its second stream when it has one (binding 2) and its indices.
    private static void BindMesh(Vk vk, CommandBuffer cb, MeshGpu mesh)
    {
        var zero = 0ul;
        var vertices = mesh.Vertices!.Handle;
        vk.CmdBindVertexBuffers(cb, 0, 1, &vertices, &zero);
        if (mesh.Streams is { } streams)
        {
            var handle = streams.Handle;
            vk.CmdBindVertexBuffers(cb, 2, 1, &handle, &zero);
        }

        if (mesh.WindStreams is { } wind)
        {
            var handle = wind.Handle;
            vk.CmdBindVertexBuffers(cb, VertexLayouts.WindBinding, 1, &handle, &zero);
        }

        vk.CmdBindIndexBuffer(cb, mesh.Indices!.Handle, 0, IndexType.Uint32);
    }

    // Material entries by reference: (material, null), or (splat material, terrain) for terrain chunks (ADR 0296).
    private sealed class MaterialKeyComparer : IEqualityComparer<(Material, TerrainData?)>
    {
        public static readonly MaterialKeyComparer Instance = new();

        public bool Equals((Material, TerrainData?) a, (Material, TerrainData?) b) => ReferenceEquals(a.Item1, b.Item1) && ReferenceEquals(a.Item2, b.Item2);

        public int GetHashCode((Material, TerrainData?) key) =>
            HashCode.Combine(RuntimeHelpers.GetHashCode(key.Item1), key.Item2 is null ? 0 : RuntimeHelpers.GetHashCode(key.Item2));
    }

    private static bool SameDraw(ref MeshDrawItem a, ref MeshDrawItem b) =>
        a.Instances is null && b.Instances is null && ReferenceEquals(a.Mesh, b.Mesh) && a.Surface == b.Surface && a.Lod == b.Lod && ReferenceEquals(a.Material, b.Material) &&
        a.Pipeline.Pipeline.Handle == b.Pipeline.Pipeline.Handle && a.Extra == b.Extra && a.Fades == b.Fades && a.Fade == b.Fade;

    /// <summary>
    /// Culls the view's casters against one shadow pass (its light frustum, and the light's sphere when it has a range)
    /// and writes the surviving instances, in sort order, as runs of equal (cull, mirrored, cutout material, mesh
    /// surface) for <see cref="DrawShadowCasters"/>. Returns false when nothing casts into the pass. Call for every
    /// pass of the frame before recording.
    /// </summary>
    public bool CullShadowCasters(MeshViewDraws view, in ShadowPass pass)
    {
        var frame = CurrentFrame;
        if (view.ShadowFrame != frame)
        {
            view.ShadowFrame = frame;
            view.ClearShadowRuns();
            view.GpuCasters?.Clear();
        }

        ResetStatsIfNewFrame();
        var firstRun = view.ShadowRunCount;
        var any = CullBatchedCasters(view, pass) | CullListedCasters(view, pass);
        view.PassRuns[pass.Index] = (firstRun, view.ShadowRunCount - firstRun);
        return any;
    }

    // The casters of the view's own list (MeshViewDraws.Casters).
    private bool CullListedCasters(MeshViewDraws view, in ShadowPass pass)
    {
        var casters = view.Casters;
        var count = casters.Count;
        if (count == 0)
            return false;

        if (_visibleCasters.Length < count)
            _visibleCasters = new int[Math.Max(count, _visibleCasters.Length * 2)];
        var visible = 0;
        var frustum = pass.Frustum;
        var sphere = pass.LightRange > 0f;
        var center = pass.LightPosition;
        var radius = pass.LightRange;
        var mask = pass.Coarse ? CoarsePasses : FinePasses;
        for (var k = 0; k < count; k++)
        {
            ref var item = ref casters[k];
            if ((item.Passes & mask) == 0)
                continue;
            if (sphere && !SphereIntersects(item.Bounds, center, radius))
                continue;
            if (frustum.Intersects(item.Bounds))
                _visibleCasters[visible++] = k;
        }

        Stats.ShadowCulled += count - visible;
        if (visible == 0)
            return false;

        // Multimesh casters draw their own buffer; the others get this pass's instances.
        var plain = 0;
        for (var v = 0; v < visible; v++)
            if (casters[_visibleCasters[v]].Instances is null)
                plain++;
        GpuBuffer? buffer = null;
        uint first = 0;
        var data = plain > 0 ? _instances.Allocate(plain, out buffer, out first) : default;

        var written = 0;
        for (var v = 0; v < visible; v++)
        {
            ref var item = ref casters[_visibleCasters[v]];
            if (item.Instances is null)
            {
                data[written] = new MeshInstanceData(item.Model, view.Origin, item.ObjectId);
                if (v > 0 && SameCaster(ref casters[_visibleCasters[v - 1]], ref item))
                {
                    view.ShadowRuns[view.ShadowRunCount - 1].InstanceCount++;
                    written++;
                    Stats.ShadowInstances++;
                    continue;
                }
            }

            var own = item.Instances is not null;
            view.AddShadowRun(new ShadowCasterRun
            {
                Mesh = item.Mesh,
                Cutout = item.Cutout,
                Foliage = item.Foliage,
                Impostor = item.Impostor,
                Spatial = item.Spatial,
                Instances = own ? item.Instances! : buffer!,
                Surface = item.Surface,
                Lod = item.Lod,
                Cull = item.Cull,
                Mirrored = item.Mirrored,
                FirstInstance = own ? 0 : first + (uint)written,
                InstanceCount = own ? item.InstanceCount : 1,
                Indirect = own ? item.Indirect : null,
                Fades = item.Fades,
                Fade = item.Fade,
            });
            Stats.ShadowInstances += own ? (int)item.InstanceCount : 1;
            if (!own)
                written++;
        }

        return true;
    }

    internal static bool SphereIntersects(in Aabb box, Vector3 center, float radius)
    {
        var closest = Vector3.Clamp(center, box.Min, box.Max);
        return Vector3.DistanceSquared(closest, center) <= radius * radius;
    }

    /// <summary>
    /// Records the casters <see cref="CullShadowCasters"/> kept for <paramref name="pass"/> (inside its shadow render
    /// pass; the light matrix is bound by the shadow system). Cutout casters bind their material as set 1.
    /// </summary>
    public void DrawShadowCasters(MeshViewDraws view, CommandBuffer cb, in ShadowPass pass)
    {
        if (_shadows is null || view.ShadowFrame != CurrentFrame)
            return;
        var (firstRun, runCount) = view.PassRuns[pass.Index];
        if (runCount == 0)
            return;

        var vk = _ctx.Vk;
        var zero = 0ul;
        var point = pass.IsPoint;
        var lightPosRange = new Vector4(pass.LightPosition - pass.Origin, pass.LightRange);
        if (point)
            vk.CmdPushConstants(cb, _shadows.ShadowPointLayout, ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit, 64, 16, &lightPosRange);

        Pipeline bound = default;
        MeshGpu? boundMesh = null;
        MaterialGpu? boundMaterial = null;
        GpuBuffer? boundInstances = null;
        var windPushed = false;
        for (var r = firstRun; r < firstRun + runCount; r++)
        {
            ref var run = ref view.ShadowRuns[r];
            if (run.Impostor && point)
                continue; // impostors face directional lights only
            if ((run.Foliage || run.Impostor || run.Spatial) && !windPushed)
            {
                // The casters' set 0 is the light matrix: the wind and time come as push constants (offset 0, unused by
                // the instanced casters, whose model matrices are per instance).
                var wind = new FoliageCasterWind(view.Environment, _ctx.Frame.Time, view.CameraPosition - view.Origin, pass);
                vk.CmdPushConstants(cb, point ? _shadows.ShadowPointLayout : _shadows.Shadow2DLayout,
                    point ? ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit : ShaderStageFlags.VertexBit, 0,
                    (uint)sizeof(FoliageCasterWind), &wind);
                windPushed = true;
            }

            // ADR 0205: a spatial caster runs its shader's shadow stages with its own set 1.
            var spatial = run.Spatial ? run.Cutout?.Spatial : null;
            var pipeline = spatial is not null
                ? SpatialCasterPipeline(spatial.Shader, point, run.Cull, run.Mirrored)
                : _shadows.GetInstancedCasterPipeline(point, run.Cull, run.Mirrored, run.Cutout is not null, run.Foliage, run.Impostor, run.Fades);
            if (pipeline.Handle != bound.Handle)
            {
                vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
                bound = pipeline;
            }

            if (run.Cutout is { } material && !ReferenceEquals(material, boundMaterial))
            {
                // Set 0 (the light VP) stays bound: the cutout and spatial caster layouts share it and the push range.
                var layout = spatial is not null ? point ? spatial.Shader.CasterLayoutPoint : spatial.Shader.CasterLayout2D : _shadows.CutoutLayout(point);
                var set = spatial?.Set ?? material.Set;
                vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, 1, 1, &set, 0, null);
                boundMaterial = material;
            }

            if (!ReferenceEquals(run.Instances, boundInstances))
            {
                var instances = run.Instances.Handle;
                vk.CmdBindVertexBuffers(cb, 1, 1, &instances, &zero);
                boundInstances = run.Instances;
            }

            if (!ReferenceEquals(run.Mesh, boundMesh))
            {
                BindMesh(vk, cb, run.Mesh);
                boundMesh = run.Mesh;
            }

            if (run.Fades) // #309: the caster layouts of a kind share the range that holds the pair
                _shadows.PushCasterFade(cb, point, run.Fade);

            var range = run.Mesh.Range(run.Surface, run.Lod);
            if (run.Indirect is not null)
                DrawIndirect(vk, cb, run.Indirect, run.IndirectBase + run.Surface);
            else
                vk.CmdDrawIndexed(cb, range.IndexCount, run.InstanceCount, range.FirstIndex, range.VertexOffset, run.FirstInstance);
            Stats.ShadowDrawCalls++;
        }
    }

    private static bool SameCaster(ref ShadowCasterItem a, ref ShadowCasterItem b) =>
        a.Instances is null && b.Instances is null && ReferenceEquals(a.Mesh, b.Mesh) && a.Surface == b.Surface && a.Lod == b.Lod && a.Cull == b.Cull && a.Mirrored == b.Mirrored &&
        ReferenceEquals(a.Cutout, b.Cutout) && a.Fades == b.Fades && a.Fade == b.Fade;

    // ── IPipelineFactory ───────────────────────────────────────────────────────

    Pipeline IPipelineFactory.Create(in PipelineKey key)
    {
        if (key.UserShader != 0)
            return CreateSpatialPipeline(key);
        if (key.IsDepthPrepass)
            return CreatePrepassPipeline(key);

        var state = new PipelineState
        {
            CullMode = key.Cull switch
            {
                CullMode.Front => CullModeFlags.FrontBit,
                CullMode.Disabled => CullModeFlags.None,
                _ => CullModeFlags.BackBit,
            },
            // The main pass flips Y (negative viewport height), which keeps counter-clockwise = front; mirrored
            // instances (negative determinant) reverse the winding.
            FrontFace = key.Mirrored ? FrontFace.Clockwise : FrontFace.CounterClockwise,
            DepthTest = !key.NoDepthTest,
            DepthWrite = key.DepthWrite,
            // ADR 0163: a prepassed surface lands on its own prepass depth; a cutout only where the prepass kept it.
            // #309: a prepassed fading surface likewise lands only where the prepass's dither kept it (and still discards).
            DepthCompare = key.Prepassed ? key.Alpha == AlphaMode.Cutout || key.Fade ? CompareOp.Equal : DepthConvention.CloserOrEqual
                : key.ExtraPass ? DepthConvention.CloserOrEqual : DepthConvention.Closer,
            Blend = key.DepthOnly ? BlendMode.None
                : key.Alpha != AlphaMode.Blend || key.Shaders == ShaderSetId.MeshObjectId ? BlendMode.Opaque
                // ADR 0173: refracting water composes the scene behind it itself; its alpha marks TAA's reactivity.
                : key.Shaders == ShaderSetId.MeshWaterScene
                    ? key.RenderPass == _ctx.RenderPass.Handle ? BlendMode.ColorOnlyReactive : BlendMode.ColorOnly
                // ADR 0166: water in the main scene pass marks the scene alpha (TAA's reactive mask); sub-viewports keep theirs.
                : key.Shaders is ShaderSetId.MeshWater or ShaderSetId.MeshWaterfall or ShaderSetId.MeshSpray &&
                  key.RenderPass == _ctx.RenderPass.Handle ? BlendMode.AlphaReactive
                // Other blended surfaces (glass) mark only where they are when they write no depth or motion vectors: TAA
                // must not judge them by the opaque surface behind (its temporal moments, Taa.vk.frag). Glass that
                // writes its own (#293, DrawTranslucentDepthAndVelocity) needs no mark.
                : key.RenderPass == _ctx.RenderPass.Handle && !key.DepthAndVelocity ? BlendMode.AlphaMarked
                : BlendMode.Alpha,
        };

        // Constant 0: the alpha mode (a prepassed cutout runs as opaque: the EQUAL depth test replaces its discard, and
        // keeps early depth testing on); 1: multiply the albedo by the vertex colour (Mesh.vk.frag, second-stream surfaces).
        var streams = key.VertexLayout == VertexLayoutId.MeshInstancedExt;
        var alphaMode = key.Prepassed && key.Alpha == AlphaMode.Cutout ? AlphaMode.Opaque : key.Alpha;
        // 2 (Mesh.vk.frag, fade pipelines only): dither by the pushed fade pair (#309). Prepassed ones keep the discard
        // as well as the EQUAL test: a stand-in coplanar with the instance it replaces has the same depth.
        var fadeConstant = key.Fade;
        var constants = stackalloc int[3] { (int)alphaMode, streams ? 1 : 0, 1 };
        var entries = stackalloc SpecializationMapEntry[3]
        {
            new() { ConstantID = 0, Offset = 0, Size = sizeof(int) },
            new() { ConstantID = 1, Offset = sizeof(int), Size = sizeof(int) },
            new() { ConstantID = 2, Offset = 2 * sizeof(int), Size = sizeof(int) },
        };
        var specialization = new SpecializationInfo
        {
            MapEntryCount = fadeConstant ? 3u : 2u,
            PMapEntries = entries,
            DataSize = (fadeConstant ? 3u : 2u) * sizeof(int),
            PData = constants,
        };
        var fragment = key.Shaders switch
        {
            ShaderSetId.MeshObjectId => "Shaders/Mesh/MeshId.vk.frag.spv",
            ShaderSetId.MeshFoliage => "Shaders/Foliage/Foliage.vk.frag.spv",
            ShaderSetId.MeshWater => "Shaders/Water/Water.vk.frag.spv",
            ShaderSetId.MeshWaterScene => "Shaders/Water/WaterScene.vk.frag.spv",
            ShaderSetId.MeshWaterfall => "Shaders/Water/Waterfall.vk.frag.spv",
            ShaderSetId.MeshSpray => "Shaders/Water/Spray.vk.frag.spv",
            ShaderSetId.MeshTerrainSplat => "Shaders/Terrain/TerrainSplat.vk.frag.spv",
            ShaderSetId.MeshTerrainFaceted => "Shaders/Terrain/TerrainFaceted.vk.frag.spv",
            ShaderSetId.MeshImpostor => "Shaders/Impostor/Impostor.vk.frag.spv",
            _ => "Shaders/Mesh/Mesh.vk.frag.spv",
        };
        // Each vertex shader writes only what its fragment shader reads (Slang drops unread fragment inputs, and an
        // unread vertex output is a validation warning): the ID pass has its own.
        var vertex = key.Shaders switch
        {
            ShaderSetId.MeshOutline => "Shaders/Mesh/MeshOutline.vk.vert.spv",
            ShaderSetId.MeshObjectId => "Shaders/Mesh/MeshId.vk.vert.spv",
            ShaderSetId.MeshFoliage => "Shaders/Foliage/Foliage.vk.vert.spv",
            ShaderSetId.MeshWater or ShaderSetId.MeshWaterScene or ShaderSetId.MeshWaterfall => "Shaders/Water/Water.vk.vert.spv",
            ShaderSetId.MeshSpray => "Shaders/Water/Spray.vk.vert.spv",
            ShaderSetId.MeshImpostor => "Shaders/Impostor/Impostor.vk.vert.spv",
            _ when streams => "Shaders/Mesh/MeshExt.vk.vert.spv",
            _ => "Shaders/Mesh/Mesh.vk.vert.spv",
        };
        var attributes = key.Shaders switch
        {
            ShaderSetId.MeshObjectId => VertexLayouts.MeshIdAttributes,
            ShaderSetId.MeshFoliage => VertexLayouts.FoliageAttributes,
            ShaderSetId.MeshWater or ShaderSetId.MeshWaterScene or ShaderSetId.MeshWaterfall or ShaderSetId.MeshSpray => VertexLayouts.WaterAttributes,
            ShaderSetId.MeshImpostor => VertexLayouts.ImpostorAttributes,
            ShaderSetId.MeshOutline => VertexLayouts.MeshOutlineAttributes,
            _ when streams => VertexLayouts.MeshExtAttributes,
            _ => VertexLayouts.MeshAttributes,
        };
        var bindings = key.Shaders == ShaderSetId.MeshFoliage ? VertexLayouts.FoliageBindings
            : streams ? VertexLayouts.MeshInstancedExtBindings : VertexLayouts.MeshInstancedBindings;
        return PipelineBuilder.Create(_ctx, state, LayoutFor(key.Shaders), new RenderPass(key.RenderPass),
            vertex, key.DepthOnly ? null : fragment, bindings, attributes, // #486: water's depth shades nothing
            $"mesh ({key.Shaders}, {key.Alpha}, cull {key.Cull}{(key.Mirrored ? ", mirrored" : "")}{(key.ExtraPass ? ", extra pass" : "")}{(streams ? ", streams" : "")}{(key.Prepassed ? ", prepassed" : "")}{(key.Fade ? ", fade" : "")}{(key.DepthOnly ? ", depth only" : "")})",
            &specialization);
    }

    // The depth prepass (ADR 0163): the material's culling and winding, depth LESS with writes, the velocity attachment;
    // constants 0: the alpha mode (cutouts alpha-test), 1: the vertex colour's alpha multiplies the albedo's.
    private Pipeline CreatePrepassPipeline(in PipelineKey key)
    {
        var state = new PipelineState
        {
            CullMode = key.Cull switch
            {
                CullMode.Front => CullModeFlags.FrontBit,
                CullMode.Disabled => CullModeFlags.None,
                _ => CullModeFlags.BackBit,
            },
            FrontFace = key.Mirrored ? FrontFace.Clockwise : FrontFace.CounterClockwise,
            DepthTest = true,
            DepthWrite = true,
            DepthCompare = DepthConvention.Closer,
            Blend = BlendMode.Opaque,
        };

        var foliage = key.Shaders == ShaderSetId.MeshDepthFoliage;
        var impostor = key.Shaders == ShaderSetId.MeshDepthImpostor;
        var skinned = key.Shaders == ShaderSetId.MeshDepthSkinned; // ADR 0207: last frame's skinned position at binding 5
        var streams = key.VertexLayout == VertexLayoutId.MeshInstancedExt;
        // 2 (MeshDepth.vk.frag, fade pipelines only): dither by the pushed fade pair (#309).
        var constants = stackalloc int[3] { (int)key.Alpha, streams ? 1 : 0, 1 };
        var entries = stackalloc SpecializationMapEntry[3]
        {
            new() { ConstantID = 0, Offset = 0, Size = sizeof(int) },
            new() { ConstantID = 1, Offset = sizeof(int), Size = sizeof(int) },
            new() { ConstantID = 2, Offset = 2 * sizeof(int), Size = sizeof(int) },
        };
        var specialization = new SpecializationInfo
        {
            MapEntryCount = key.Fade ? 3u : 2u,
            PMapEntries = entries,
            DataSize = (key.Fade ? 3u : 2u) * sizeof(int),
            PData = constants,
        };
        var vertex = foliage ? "Shaders/Foliage/FoliageDepth.vk.vert.spv"
            : impostor ? "Shaders/Impostor/ImpostorDepth.vk.vert.spv"
            : skinned ? "Shaders/Mesh/MeshDepthSkinned.vk.vert.spv"
            : streams ? "Shaders/Mesh/MeshDepthExt.vk.vert.spv"
            : "Shaders/Mesh/MeshDepth.vk.vert.spv";
        var attributes = foliage ? VertexLayouts.DepthFoliageAttributes : impostor ? VertexLayouts.ImpostorDepthAttributes
            : skinned ? VertexLayouts.DepthSkinnedAttributes
            : streams ? VertexLayouts.DepthExtAttributes : VertexLayouts.DepthAttributes;
        var fragment = foliage ? "Shaders/Foliage/FoliageDepth.vk.frag.spv"
            : impostor ? "Shaders/Impostor/ImpostorDepth.vk.frag.spv"
            : "Shaders/Mesh/MeshDepth.vk.frag.spv";
        return PipelineBuilder.Create(_ctx, state, _pipelineLayout, new RenderPass(key.RenderPass), vertex, fragment,
            foliage ? VertexLayouts.DepthFoliageBindings : skinned ? VertexLayouts.DepthSkinnedBindings
                : streams ? VertexLayouts.DepthExtBindings : VertexLayouts.DepthBindings, attributes,
            $"mesh prepass ({key.Shaders}, {key.Alpha}, cull {key.Cull}{(key.Mirrored ? ", mirrored" : "")}{(streams ? ", streams" : "")}{(key.Fade ? ", fade" : "")})",
            &specialization);
    }

    void IPipelineFactory.Destroy(Pipeline pipeline) => _ctx.Deletions.Enqueue(GpuDeletion.Of(pipeline));

    /// <summary>
    /// Push constants of the foliage and impostor shadow casters (offset 0, 64 bytes; <c>include/foliage_caster.slang</c>):
    /// the frame's wind and time, the view's camera (per-instance visibility ranges, ADR 0172), whether the pass is coarse
    /// and the direction towards a directional light (impostor casters face it), which the caster layouts cannot read
    /// from set 0.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FoliageCasterWind(in FrameEnvironment environment, float time, Vector3 camera, in ShadowPass pass)
    {
        public Vector4 Wind = environment.Wind;
        public Vector4 WindParams = environment.WindParams;
        public Vector4 Time = new(time, camera.X, camera.Y, camera.Z);
        public Vector4 Pass = MaterialParams.Prefix(pass.Coarse ? 1f : 0f, TowardsLight(pass.ViewProjection));

        // The light's forward axis of an orthographic light matrix (row vectors: clip z grows along its third column), negated.
        private static Vector3 TowardsLight(in Matrix4x4 viewProjection)
        {
            var forward = new Vector3(viewProjection.M13, viewProjection.M23, viewProjection.M33);
            return forward.LengthSquared() > 1e-20f ? -Vector3.Normalize(forward) : Vector3.UnitY;
        }
    }

    /// <summary>Releases every GPU object (nodes still holding references are reset by the render server).</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var mesh in _meshes.Values)
            mesh.Release();
        _meshes.Clear();
        _sets.Clear();
        foreach (var multi in _multiMeshes)
            multi.Invalidate();
        _multiMeshes.Clear();
        foreach (var material in _materials.Values)
        {
            material.Params?.Dispose();
            material.Params = null;
            material.Spatial?.Params?.Dispose();
        }

        _materials.Clear();
        Streamer.Dispose(); // completes its reads; textures and arrays then release their images
        foreach (var texture in _textures.Values)
            texture.Release();
        _textures.Clear();
        _instances.Dispose();
        _skinner?.Dispose();
        _instancesRelative?.Dispose();
        DisposeGpuScene();
        _decalAtlas?.Dispose();
        foreach (var selection in _decalSelections)
            selection.ReleaseBuffers();
        _decalSelections.Clear();
        _materialSets.Dispose();
        Pipelines.Dispose();
        _whiteSrgb.Dispose();
        _flatNormal.Dispose();
        _whiteLinear.Dispose();
        DisposeSplatResources();
        DisposeWaterSceneResources();
        DisposeSpatialResources();
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_pipelineLayout));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_materialLayout));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_idPassPrototype));
    }
}
