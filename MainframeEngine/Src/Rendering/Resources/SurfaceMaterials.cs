namespace MainframeEngine;

/// <summary>
/// A material for each surface of a mesh that has none of its own, for the one handle that a <see cref="Ecs.MeshInstance"/> has: the bark and the leaves of a tree, whose
/// levels of detail are shared by trees of other looks. The renderer takes it apart; nothing draws with it.
/// </summary>
internal sealed class SurfaceMaterials(params Material?[] materials) : Material
{
    /// <inheritdoc/>
    public override MaterialRenderState RenderState => (materials is [{ } first, ..] ? first : StandardMaterial3D.Default).RenderState;

    /// <summary>All of them.</summary>
    public ReadOnlySpan<Material?> All => materials;

    /// <summary>What a surface of <paramref name="mesh"/> is drawn with. A material that the mesh has goes first.</summary>
    public Material Of(Mesh mesh, int surface) =>
        mesh.GetSurfaceMaterial(surface) ?? materials[Math.Min(surface, materials.Length - 1)] ?? StandardMaterial3D.Default;
}
