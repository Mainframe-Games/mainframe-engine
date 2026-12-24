using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// One level of detail of a <see cref="Tree3D"/>: an internal, unsaved child (no <see cref="Node.Owner"/>, so the scene
/// writer skips it and a viewport click selects the tree) drawing one <see cref="TreeMesh.Lods"/> mesh within its
/// visibility range, so exactly one level draws. Surface 0 (bark) and 1 (leaves) draw with the tree's materials unless
/// <see cref="GeometryInstance3D.MaterialOverride"/> or the mesh's own surface materials say otherwise.
/// </summary>
[EditorIcon("tree")]
public sealed class TreeLod3D : MeshInstance3D
{
    /// <summary>The tree that owns this level (null when detached).</summary>
    public Tree3D? TreeNode { get; internal set; }

    /// <summary>The level: 0 is the finest.</summary>
    public int Lod { get; internal set; }

    internal Material? BarkMaterial;
    internal Material? LeafMaterial;

    internal override bool MayOverrideRange => false;

    internal override Material GetRenderMaterial(Mesh mesh, int surface) =>
        TreeSurfaceMaterial(MaterialOverride, mesh, surface, BarkMaterial, LeafMaterial);

    /// <summary>
    /// The material of a tree surface: the override, else the mesh surface's own material (a hand-made bake), else the
    /// tree's bark (surface 0) or leaf (surface 1) material, else the default.
    /// </summary>
    internal static Material TreeSurfaceMaterial(Material? materialOverride, Mesh mesh, int surface, Material? bark, Material? leaves) =>
        materialOverride ?? mesh.GetSurfaceMaterial(surface) ?? (surface == 0 ? bark : leaves) ?? StandardMaterial3D.Default;
}

/// <summary>
/// One batch of a <see cref="TreeScatter"/>: the trees of one species variant in one chunk at one level of detail, as a
/// <see cref="MultiMeshInstance3D"/> whose visibility range is the level's. Internal and unsaved, like
/// <see cref="TreeLod3D"/>.
/// </summary>
[EditorIcon("stack-2")]
public sealed class TreeScatterBatch3D : MultiMeshInstance3D
{
    /// <summary>What it shows.</summary>
    internal TreeBatch Batch { get; init; } = new();

    /// <summary>The chunk (scatter-local XZ ÷ <see cref="TreeScatter.ChunkSize"/>, floored).</summary>
    public Vector2I Chunk => Batch.Chunk;

    /// <summary>Index into <see cref="TreeScatter.Species"/>.</summary>
    public int Species => Batch.Species;

    /// <summary>The species variant (seed or baked mesh).</summary>
    public int Variant => Batch.Variant;

    /// <summary>The level of detail: 0 is the finest.</summary>
    public int Lod => Batch.Lod;

    /// <summary>Levels of the variant (the last one runs to <see cref="TreeScatter.MaxDistance"/>).</summary>
    public int LodCount => Batch.LodCount;

    /// <summary>This level is the variant's octahedral impostor (ADR 0172; the last level).</summary>
    public bool IsImpostor => Batch.IsImpostor;

    /// <summary>The variant's last level is an impostor (<see cref="TreeScatter.ImpostorDistance"/>).</summary>
    public bool HasImpostorLevel => Batch.HasImpostorLevel;

    internal override bool HasShadowRange => Batch.HasShadowRange;

    /// <summary>Takes the range and the shadows of <see cref="Batch"/>.</summary>
    internal void Apply()
    {
        (VisibilityRangeBegin, VisibilityRangeEnd) = (Batch.Begin, Batch.End);
        (CastShadows, ShadowCasterLod) = (Batch.CastsShadows, Batch.CasterLod);
    }

    internal override bool IsInShadowRange(Vector3 cameraPosition, in Aabb worldBounds) => Batch.HasShadowRange
        ? Batch.Casts(cameraPosition, ModelMatrix, worldBounds)
        : base.IsInShadowRange(cameraPosition, worldBounds);

    /// <summary>
    /// Per instance: true when one of the batch's trees lies within the level's range ± its fade margin (exact, so a chunk
    /// draws only the levels its trees use); per chunk: the bounds centre's distance against the visibility range. With
    /// the node's own range cleared (both 0: a prewarm showing everything, so its material and pipelines get created at
    /// load), it is drawn, as any node is (its material still drops the trees out of the level's range).
    /// </summary>
    public override bool IsInVisibilityRange(Vector3 cameraPosition, in Aabb worldBounds) =>
        Batch.Origins is null || (VisibilityRangeBegin <= 0f && VisibilityRangeEnd <= 0f)
            ? base.IsInVisibilityRange(cameraPosition, worldBounds)
            : Batch.IsDrawn(cameraPosition, ModelMatrix, worldBounds);

    internal override Material GetRenderMaterial(Mesh mesh, int surface) =>
        TreeLod3D.TreeSurfaceMaterial(MaterialOverride, mesh, surface, Batch.Bark, Batch.Leaves);
}
