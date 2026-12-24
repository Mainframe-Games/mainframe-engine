namespace MainframeEngine.Ecs;

/// <summary>
/// Makes an entity a tree (docs/worlds/procedural-trees.md#trees-of-entities): generated from its species, drawn at three levels of detail, with a trunk to bump into. What
/// <see cref="Tree3D"/> is for a node. Trees of one species and variant share their meshes. For hundreds of trees or more, use a <see cref="Forest"/>.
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

/// <summary>
/// Makes an entity a forest (docs/worlds/procedural-trees.md#trees-of-entities): thousands of trees in square chunks, each drawn at the level of detail that its distance asks
/// for, as flat pictures far away if you like, with trunks to bump into. What <see cref="TreeScatter"/> is for a node.
/// </summary>
/// <param name="trees">Which trees, and where on the entity.</param>
[Component]
public struct Forest(ResourceHandle<TreePlacements> trees)
{
    /// <summary>Which trees, and where on the entity.</summary>
    public ResourceHandle<TreePlacements> Trees = trees;

    /// <inheritdoc cref="TreeScatter.ChunkSize"/>
    public float ChunkSize = 32f;

    /// <summary>From how far, in m, level 1 is drawn instead of level 0.</summary>
    public float Lod1Distance = 30f;

    /// <summary>From how far, in m, level 2 is drawn instead of level 1.</summary>
    public float Lod2Distance = 75f;

    /// <summary>From how far, in m, trees are not drawn; 0 for never.</summary>
    public float MaxDistance;

    /// <summary>From how far, in m, a tree is a flat picture that faces the camera (ADR 0172), lit as the others are; 0 for never. Realistic trees only.</summary>
    public float ImpostorDistance;

    /// <inheritdoc cref="TreeScatter.ImpostorShadowDensity"/>
    public float ImpostorShadowDensity = 1f;

    /// <inheritdoc cref="TreeScatter.ImpostorFrames"/>
    public int ImpostorFrames = 8;

    /// <inheritdoc cref="TreeScatter.ImpostorResolution"/>
    public int ImpostorResolution = 128;

    /// <summary>Half the width, in m, of the band in which a tree fades from one level to the next, with <see cref="TreeLodSelection.PerInstance"/>.</summary>
    public float LodFadeMargin = 3f;

    /// <inheritdoc cref="TreeScatter.InstanceValueJitter"/>
    public float ValueJitter;

    /// <inheritdoc cref="TreeScatter.InstanceHueJitter"/>
    public float HueJitter;

    /// <inheritdoc cref="TreeScatter.ShadowMaxLod"/>
    public int ShadowMaxLod = 1;

    /// <inheritdoc cref="TreeScatter.ShadowCoarseLod"/>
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
