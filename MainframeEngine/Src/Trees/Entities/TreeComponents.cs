namespace MainframeEngine.Ecs;

/// <summary>
/// Makes an entity a tree (docs/worlds/procedural-trees.md#trees-of-entities): generated from its species, drawn at three levels of detail, with a trunk to bump into. Trees of one species and variant share their meshes. For hundreds of trees or more, use a <see cref="Forest"/>.
/// </summary>
/// <param name="species">The kind of tree. A change to it shows in the same frame.</param>
/// <param name="variant">Which of its variants.</param>
[Component]
public struct TreeInstance(ResourceHandle<TreeSpecies> species, int variant = 0)
{
    /// <summary>The kind of tree: its preset or options, seeds, style and materials, or trees that are baked.</summary>
    public ResourceHandle<TreeSpecies> Species = species;

    /// <summary>Which of the species' variants, from 0. A higher number than it has starts again from the first.</summary>
    public int Variant = variant;

    /// <summary>From how far, in m, level 1 is drawn instead of level 0.</summary>
    public float Lod1Distance = 30f;

    /// <summary>From how far, in m, level 2 is drawn instead of level 1.</summary>
    public float Lod2Distance = 75f;

    /// <summary>From how far, in m, it is not drawn; 0 for never.</summary>
    public float MaxDistance;

    /// <summary>The layers its trunk is on.</summary>
    public uint CollisionLayer = CollisionLayers.Default;

    /// <summary>The layers its trunk meets.</summary>
    public uint CollisionMask = CollisionLayers.Default;

    /// <summary>Whether its trunk is solid.</summary>
    public bool Collision = true;

    /// <summary>Whether it casts shadows.</summary>
    public bool CastsShadows = true;

    /// <summary>False hides it. Its trunk is still solid.</summary>
    public bool Visible = true;

    internal int Slot; // in TreeInstances, from 1

    /// <summary>No species yet.</summary>
    public TreeInstance()
        : this(default(ResourceHandle<TreeSpecies>))
    {
    }
}

/// <summary>
/// Makes an entity a forest (docs/worlds/procedural-trees.md#trees-of-entities): thousands of trees in square chunks, each drawn at the level of detail that its distance asks
/// for, as flat pictures far away if you like, with trunks to bump into.
/// </summary>
/// <param name="trees">Which trees, and where on the entity.</param>
[Component]
public struct Forest(ResourceHandle<TreePlacements> trees)
{
    /// <summary>Which trees, and where on the entity.</summary>
    public ResourceHandle<TreePlacements> Trees = trees;

    /// <summary>Side of the square chunks (m) the placements are bucketed into: smaller chunks switch levels closer to each tree, larger ones draw less often.</summary>
    public float ChunkSize = 32f;

    /// <summary>From how far, in m, level 1 is drawn instead of level 0.</summary>
    public float Lod1Distance = 30f;

    /// <summary>From how far, in m, level 2 is drawn instead of level 1.</summary>
    public float Lod2Distance = 75f;

    /// <summary>From how far, in m, trees are not drawn; 0 for never.</summary>
    public float MaxDistance;

    /// <summary>From how far, in m, a tree is a flat picture that faces the camera (ADR 0172), lit as the others are; 0 for never. A LowPoly tree switches with its chunk, whatever the level selection.</summary>
    public float ImpostorDistance;

    /// <summary>
    /// From how far, in m, a tree is drawn as cubes of 5 to 40 cm, each about two pixels large (docs/worlds/voxel-trees.md): up to <see cref="ImpostorDistance"/>, or to
    /// <see cref="MaxDistance"/>; 0 (default) for never. They are lit as leaves and bark are, cost much less than leaf cards of the same size and keep their depth, but do not
    /// move in the wind, so begin where that is hard to see: 25 m or more. The trees still cast the shadows of their meshes. Only the main view shows them.
    /// </summary>
    public float VoxelDistance;

    /// <summary>
    /// The share of each impostor's silhouette that casts into the sun's shadow maps (<see cref="ImpostorMaterial3D.ShadowDensity"/>,
    /// ADR 0172): 1 (default) casts the whole baked view; less lets light through the far trees' canopies, as the sparse mesh
    /// levels do.
    /// </summary>
    public float ImpostorShadowDensity = 1f;

    /// <summary>Views per side of the impostors' octahedral grid (8: 64 views).</summary>
    public int ImpostorFrames = 8;

    /// <summary>Pixels per impostor view (128: a 1024² atlas at 8 frames).</summary>
    public int ImpostorResolution = 128;

    /// <summary>Half the width, in m, of the band in which a tree fades from one level to the next, with <see cref="TreeLodSelection.PerInstance"/>.</summary>
    public float LodFadeMargin = 3f;

    /// <summary>
    /// Per-tree brightness variation (ADR 0175, <see cref="InstanceVariation"/>): every tree's bark, leaves and impostor
    /// scale by 1 ± this, from a hash of its position; 0 (default): off.
    /// </summary>
    public float ValueJitter;

    /// <summary>Per-tree hue variation (ADR 0175): warmer or cooler by up to this; 0 (default): off.</summary>
    public float HueJitter;

    /// <summary>
    /// The coarsest level that casts shadows (default 1): batches above it do not. Far chunks (level 2, from
    /// <see cref="Lod2Distance"/>) lie at the end of the sun's shadow range, where their leaf cards would fill the last
    /// cascade for shadows hidden by distance and fog; 2 casts from every level, 0 only from level 0.
    /// </summary>
    public int ShadowMaxLod = 1;

    /// <summary>
    /// From how far, in m, level 1 casts instead of level 0; 0 (default) for <see cref="Lod1Distance"/>. A finer mesh is seen in the crown much farther away than in its
    /// shadow, so a forest that draws level 0 for long can still cast the cheaper level from nearer.
    /// </summary>
    public float ShadowLod1Distance;

    /// <summary>
    /// The level that casts into the sun's coarse shadow passes (ADR 0167; default −1: none, every level up to
    /// <see cref="ShadowMaxLod"/> casts everywhere). From 0 up, that level casts into the coarse passes (the light's last
    /// <see cref="DirectionalLight.CoarseCascades"/> cascades and its far shadow) from any distance whatever its visibility
    /// range, and into the fine passes from where the finer casting levels end (ADR 0179: not
    /// from where it is drawn, so no tree loses its shadow between its last casting mesh level and the impostor); the finer
    /// levels up to <see cref="ShadowMaxLod"/> cast only into the fine passes. Far cascades draw every tree at that cheap
    /// level, near cascades still get the far trees' long shadows. With <see cref="ImpostorDistance"/>, the impostor level
    /// (the mesh level count, 3) casts as one quad per tree facing the sun (ADR 0172): the cheapest coarse caster. A light
    /// with no coarse cascades (<see cref="DirectionalLight.CoarseCascades"/> 0) then draws the same casters in every
    /// cascade, and only its far shadow draws every tree at the coarse level.
    /// </summary>
    public int ShadowCoarseLod = -1;

    /// <summary>The layers the trunks are on.</summary>
    public uint CollisionLayer = CollisionLayers.Default;

    /// <summary>The layers the trunks meet.</summary>
    public uint CollisionMask = CollisionLayers.Default;

    /// <summary>Whether a chunk picks one level for all its trees, or each tree its own.</summary>
    public TreeLodSelection LodSelection;

    /// <summary>Whether the trunks are solid.</summary>
    public bool Collision = true;

    /// <summary>Whether the trees cast shadows.</summary>
    public bool CastsShadows = true;

    /// <summary>False hides it. Its trunks are still solid.</summary>
    public bool Visible = true;

    internal int Slot; // in Forests, from 1

    /// <summary>No trees yet.</summary>
    public Forest()
        : this(default(ResourceHandle<TreePlacements>))
    {
    }

    internal readonly TreeStandSettings Settings => new()
    {
        ChunkSize = ChunkSize,
        Lod1Distance = Lod1Distance,
        Lod2Distance = Lod2Distance,
        MaxDistance = MaxDistance,
        ImpostorDistance = ImpostorDistance,
        VoxelDistance = VoxelDistance,
        ShadowLod1Distance = ShadowLod1Distance,
        ImpostorShadowDensity = ImpostorShadowDensity,
        ImpostorFrames = ImpostorFrames,
        ImpostorResolution = ImpostorResolution,
        LodSelection = LodSelection,
        LodFadeMargin = LodFadeMargin,
        InstanceValueJitter = ValueJitter,
        InstanceHueJitter = HueJitter,
        CastShadows = CastsShadows,
        ShadowMaxLod = ShadowMaxLod,
        ShadowCoarseLod = ShadowCoarseLod,
        Collision = Collision,
    };
}
