namespace MainframeEngine.Ecs;

/// <summary>
/// Draws an entity and all that is below it as one picture, so that fading it does not show where its parts overlap, or cuts what is below it to its own shape:
/// what <see cref="CanvasGroup"/> and <see cref="CanvasItem.ClipChildren"/> are for nodes (docs/2d/sprites-of-entities.md#groups). It is put where the entity's
/// <see cref="DrawOrder"/> says; the orders of the parts count among themselves. A group in a group is drawn as parts of the outer one.
/// </summary>
/// <remarks>Each group has a picture of the size of the window: use it for what needs it, not for every character.</remarks>
/// <param name="clips">See <see cref="Clips"/>.</param>
[Component]
public struct SpriteGroup(bool clips)
{
    /// <summary>Tints the picture, and fades it with its alpha. Not with <see cref="Clips"/>.</summary>
    public Color Color = new(1f, 1f, 1f);

    /// <summary>How far the picture reaches beyond its parts, in pixels of the window.</summary>
    public float Margin = 10f;

    /// <summary>What is below the entity shows only where the entity's own <see cref="Sprite"/>, <see cref="Drawing"/> or the like is.</summary>
    public bool Clips = clips;

    /// <summary>False hides the entity and all that is below it.</summary>
    public bool Visible = true;

    internal int Slot; // its picture in EntityCanvas, from 1

    /// <summary>One picture, not cut.</summary>
    public SpriteGroup()
        : this(false)
    {
    }
}
