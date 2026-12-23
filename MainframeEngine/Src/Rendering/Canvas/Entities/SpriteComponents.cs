using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// A picture on the 2D canvas at an entity with a <see cref="LocalTransform2D"/>: what <see cref="Sprite2D"/> is for a node (docs/2d/sprites-of-entities.md). A
/// <see cref="DrawOrder"/> says what is in front, a <see cref="CanvasLook"/> how it is drawn.
/// </summary>
/// <param name="texture">The picture, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct Sprite(ResourceHandle<Texture2D> texture)
{
    /// <summary>The picture, or the sheet it is in.</summary>
    public ResourceHandle<Texture2D> Texture = texture;

    /// <summary>The part of the texture to draw, in its pixels; a size of zero is all of it.</summary>
    public Rect2 Region;

    /// <summary>Moves the picture away from the entity, in its own coordinates.</summary>
    public Vector2 Offset;

    /// <summary>Multiplied into the picture; its alpha fades it.</summary>
    public Color Color = new(1f, 1f, 1f);

    /// <summary>The middle of the picture is where the entity is; false for its top left corner.</summary>
    public bool Centered = true;

    /// <summary>Mirrored left to right.</summary>
    public bool FlipH;

    /// <summary>Mirrored top to bottom.</summary>
    public bool FlipV;

    /// <summary>False hides it.</summary>
    public bool Visible = true;

    /// <summary>No picture yet.</summary>
    public Sprite()
        : this(default)
    {
    }

    /// <summary>What <paramref name="node"/> shows, without what it has from the nodes above it.</summary>
    /// <param name="node">The node.</param>
    public static Sprite From(Sprite2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var whole = node is { RegionEnabled: false, Hframes: 1, Vframes: 1 };
        return new Sprite(node.Texture is { } texture ? ResourceHandle.Of(texture) : default)
        {
            Region = whole || node.Texture is null ? default : node.SourceRect,
            Offset = node.Offset,
            Color = Mix(node.Modulate * node.SelfModulate),
            Centered = node.Centered,
            FlipH = node.FlipH,
            FlipV = node.FlipV,
            Visible = node.Visible,
        };
    }

    internal static Color Mix(Vector4 modulate) => new(modulate.X, modulate.Y, modulate.Z, modulate.W);
}

/// <summary>How an entity is sorted by its height on the canvas among those with the same <see cref="DrawOrder.Order"/>.</summary>
public enum DepthSort : byte
{
    /// <summary>It is not: <see cref="DrawOrder.Order"/> alone decides.</summary>
    None,

    /// <summary>What is further down is in front, as in a game seen from above.</summary>
    ByY,

    /// <summary>It is a part of its <see cref="Parent"/>, and in front or behind other things with it. <see cref="DrawOrder.Order"/> then is among the parts: below 0 is behind the parent.</summary>
    WithParent,
}

/// <summary>What is in front of what on the 2D canvas. An entity without one has all at 0.</summary>
/// <param name="z">The <see cref="Z"/>.</param>
[Component]
public struct DrawOrder(int z)
{
    /// <summary>
    /// 0 is the world that the <see cref="CameraView2D"/> shows. The others stay on the screen: from 1 on in front of it, below 0 behind it.
    /// </summary>
    public int Layer;

    /// <summary>Within the layer, higher is in front (−4096 … 4096).</summary>
    public int Z = z;

    /// <summary>Within the same <see cref="Z"/>, higher is in front.</summary>
    public int Order;

    /// <summary>Whether what is further down is in front.</summary>
    public DepthSort Sort;
}

/// <summary>How the canvas draws an entity, where that is not as usual.</summary>
[Component]
public struct CanvasLook()
{
    /// <summary>A <see cref="CanvasItemMaterial"/> or a <see cref="ShaderMaterial"/>; <c>default</c> for neither.</summary>
    public ResourceHandle<Material> Material;

    /// <summary>The <see cref="PointLight2D"/>s whose item mask shares a bit with it light it.</summary>
    public uint LightMask = 1;

    /// <summary><see cref="CanvasTextureFilter.Nearest"/> for pixel art; <c>default</c> is linear.</summary>
    public CanvasTextureFilter Filter;

    /// <summary>What is beyond the edge of the texture; <c>default</c> is its edge.</summary>
    public CanvasTextureRepeat Repeat;
}
