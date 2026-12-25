namespace MainframeEngine;

/// <summary>
/// A Spine export and how it stands in the world, for the entities that share it through a <see cref="Ecs.SpineFigure"/> (docs/2d/spine-of-entities.md).
/// The settings are those of a <see cref="SpineNode"/>; a change shows on every figure in the next frame. Models with the same <see cref="Folder"/> share the
/// skeleton data and the textures.
/// </summary>
[EditorIcon("bone")]
public sealed class SpineModel : Resource
{
    /// <inheritdoc cref="SpineNode.Folder"/>
    [Export(Directory = true)] public string Folder { get; set; } = "";

    /// <summary>The export by its files, with the crossfades of its animations, instead of the <see cref="Folder"/>.</summary>
    [Export] public SpineSkeletonDataResource? Data { get; set; }

    /// <summary>Skeleton units to metres, or to pixels on the canvas. Applied to what is drawn, not to the skeleton; a negative one stands on its head.</summary>
    [Export] public float Scale { get; set; } = SpineNode.DefaultSpineScale;

    /// <inheritdoc cref="SpineNode.ZSpacing"/>
    [Export] public float ZSpacing { get; set; } = 0.01f;

    /// <summary>What the physics constraints of the skeleton do.</summary>
    [Export] public Spine.Physics Physics { get; set; } = Spine.Physics.None;

    /// <summary>Whether its figures are drawn into shadow maps.</summary>
    [Export] public bool CastsShadows { get; set; } = true;

    /// <inheritdoc cref="SpineNode.ShadowAlphaThreshold"/>
    [Export(Range = "0,1,0.01")] public float ShadowAlphaThreshold { get; set; } = SpineNode.DefaultShadowAlphaThreshold;

    /// <summary>Has its figures face the camera, whatever their rotation; shadows fall from the pose that the main view sees.</summary>
    [Export] public BillboardMode Billboard { get; set; }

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
