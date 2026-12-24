namespace MainframeEngine;

/// <summary>
/// A draw list of a <see cref="TileMap"/> (Godot's rendering quadrants): a chunk of it, or a row of a chunk while rows are sorted by their
/// height. Each is culled on its own bounds (docs/2d/tile-maps.md).
/// </summary>
internal sealed class CanvasSubItem
{
    /// <summary>The commands; vertices are relative to <see cref="Transform"/>.</summary>
    public readonly CanvasDrawList DrawList = new();

    /// <summary>The sub-item's transform relative to the map (its origin is the y-sort position).</summary>
    public Transform2D Transform = Transform2D.Identity;

    /// <summary>Added to the entity's z (tiles with their own <c>ZIndex</c>).</summary>
    public int ZOffset;
}
