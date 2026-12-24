using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// A 2D light at an entity with a <see cref="LocalTransform2D"/>: as Godot's <c>PointLight2D</c>. Its texture says where it is bright. 32 are drawn in a frame
/// (docs/2d/sprites-of-entities.md#lights).
/// </summary>
/// <param name="texture">The shape of the light, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct CanvasLight(ResourceHandle<Texture2D> texture)
{
    /// <summary>The shape of the light.</summary>
    public ResourceHandle<Texture2D> Texture = texture;

    /// <summary>Its colour; the alpha scales it, as <see cref="Energy"/> does.</summary>
    public Color Color = new(1f, 1f, 1f);

    /// <summary>How strong it is.</summary>
    public float Energy = 1f;

    /// <summary>The size of the texture.</summary>
    public float Scale = 1f;

    /// <summary>Moves the texture away from the entity.</summary>
    public Vector2 Offset;

    /// <summary>Added to what it lights, taken from it, or mixed in.</summary>
    public Light2DBlendMode BlendMode;

    /// <summary>The <see cref="DrawOrder.Layer"/> it lights.</summary>
    public int Layer;

    /// <summary>It lights what shares a bit with it (<see cref="CanvasLook.LightMask"/>).</summary>
    public uint LightMask = 1;

    /// <summary>The lowest <see cref="DrawOrder.Z"/> it lights.</summary>
    public int ZMin = -1024;

    /// <summary>The highest <see cref="DrawOrder.Z"/> it lights.</summary>
    public int ZMax = 1024;

    /// <summary>False switches it off.</summary>
    public bool Enabled = true;

    /// <summary>Without a texture it lights nothing.</summary>
    public CanvasLight()
        : this(default)
    {
    }
}
