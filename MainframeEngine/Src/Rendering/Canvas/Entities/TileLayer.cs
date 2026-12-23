using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Shows a <see cref="TileMap"/> at an entity with a <see cref="LocalTransform2D"/> (docs/2d/tile-maps.md#entities), and is solid where its tiles are.
/// Entities may share a map.
/// </summary>
/// <param name="map">The map, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct TileLayer(ResourceHandle<TileMap> map)
{
    /// <summary>The cells and their tiles.</summary>
    public ResourceHandle<TileMap> Map = map;

    /// <summary>Multiplied into the colours of the tiles; its alpha fades them.</summary>
    public Color Color = new(1f, 1f, 1f);

    internal int Slot; // of its bodies

    /// <summary>False hides it. It is still solid.</summary>
    public bool Visible = true;

    /// <summary>The tiles' collision polygons are static bodies of this entity, on the physics layers of the tile set.</summary>
    public bool Collides = true;

    /// <summary>No map yet.</summary>
    public TileLayer()
        : this(default)
    {
    }
}
