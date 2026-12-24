namespace MainframeEngine;

/// <summary>
/// A Spine export and how it stands in the world, for the entities that share it through a <see cref="Ecs.SpineFigure"/> (docs/2d/spine.md).
/// A change shows on every figure in the next frame. Models with the same <see cref="Folder"/> share the
/// skeleton data and the textures.
/// </summary>
[EditorIcon("bone")]
public sealed class SpineModel : Resource
{
    /// <summary>The <see cref="Scale"/> when none is set (SpineBoy is some 500 units tall).</summary>
    public const float DefaultScale = 0.02f;

    /// <summary>The <see cref="ShadowAlphaThreshold"/> when none is set: what is at least half opaque has a shadow.</summary>
    public const float DefaultShadowAlphaThreshold = 0.5f;

    /// <summary>
    /// The folder with the Spine export (<c>*.atlas</c> and <c>*.skel</c> or <c>*.json</c>, the <c>.skel</c> preferred), e.g. <c>Assets/Models/Spine/SpineBoy</c>.
    /// </summary>
    [Export(Directory = true)] public string Folder { get; set; } = "";

    /// <summary>The export by its files, with the crossfades of its animations, instead of the <see cref="Folder"/>.</summary>
    [Export] public SpineSkeletonDataResource? Data { get; set; }

    /// <summary>
    /// Skeleton units to metres, or to pixels on the canvas; a negative one stands on its head. Applied to what is drawn, not to the skeleton: Spine solves IK with
    /// absolute epsilons, so a skeleton scaled below 0.01 or so has wrong poses.
    /// </summary>
    [Export] public float Scale { get; set; } = DefaultScale;

    /// <summary>How far each slot is in front of the one before it, in metres, so that they do not flicker.</summary>
    [Export] public float ZSpacing { get; set; } = 0.01f;

    /// <summary>What the physics constraints of the skeleton do.</summary>
    [Export] public Spine.Physics Physics { get; set; } = Spine.Physics.None;

    /// <summary>Whether its figures are drawn into shadow maps.</summary>
    [Export] public bool CastsShadows { get; set; } = true;

    /// <summary>
    /// A shadow falls where the alpha of the atlas times that of the slot reaches this, so attachments cast their outline and a slot that fades out takes its shadow
    /// along; 0 casts the whole triangles.
    /// </summary>
    [Export(Range = "0,1,0.01")] public float ShadowAlphaThreshold { get; set; } = DefaultShadowAlphaThreshold;

    /// <summary>Has its figures face the camera, whatever their rotation; shadows fall from the pose that the main view sees.</summary>
    [Export] public BillboardMode Billboard { get; set; }
}
