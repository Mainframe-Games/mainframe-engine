using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// A tile of a <see cref="TerrainWorld"/> that has its ground and waits for what stands on it (<see cref="TerrainWorld.Populate"/>): the ground to ask, and a small world to spawn into.
/// Places on it are in metres from its corner.
/// </summary>
public sealed class TerrainTile
{
    private readonly WorldPosition _corner;
    private readonly List<Resource> _owned;
    private readonly TerrainGenerator.Made _coarse;
    private readonly int _side; // points of the coarse ground, with one around it

    internal TerrainTile(TerrainWorld land, Vector2I place, TerrainData? data, in TerrainGenerator.Made coarse, int side, World world, WorldPosition corner, List<Resource> owned, CancellationToken cancel)
    {
        (Land, Place, Data, _coarse, _side, World, _corner, _owned, Cancel) = (land, place, data, coarse, side, world, corner, owned, cancel);
        SizeMeters = land.TileMeters;
        Spacing = data?.VertexSpacing ?? land.FarSpacing * 0.5f;
    }

    /// <summary>The land it is of.</summary>
    public TerrainWorld Land { get; }

    /// <summary>Where it is, counted in tiles.</summary>
    public Vector2I Place { get; }

    /// <summary>
    /// The tile is a stand-in, drawn while the tile itself is not there: only what is seen from far away belongs on it, such as a <see cref="Forest"/> of flat pictures, without
    /// anything solid.
    /// </summary>
    public bool IsFar => Data is null;

    /// <summary>The ground in full detail; null for a stand-in.</summary>
    public TerrainData? Data { get; }

    /// <summary>What is spawned here comes with the tile and goes with it.</summary>
    public World World { get; }

    /// <summary>Stops the work.</summary>
    public CancellationToken Cancel { get; }

    /// <summary>Metres along each side.</summary>
    public int SizeMeters { get; }

    /// <summary>Metres between two points whose height is known: for a stand-in more than for the tile.</summary>
    public float Spacing { get; }

    /// <summary>The place in the world of its corner along X, exact far from the origin too.</summary>
    public double X => (Place.X - 0.5) * SizeMeters;

    /// <summary>As <see cref="X"/>, along Z.</summary>
    public double Z => (Place.Y - 0.5) * SizeMeters;

    /// <summary>The height of the ground.</summary>
    /// <param name="x">Metres from the corner along X.</param>
    /// <param name="z">Metres from the corner along Z.</param>
    public float HeightAt(float x, float z)
    {
        if (Data is { } data)
            return data.Grid.HeightAt(data.BedHeights, x, z);
        var (i, fx, fz) = At(x, z);
        var h = _coarse.Heights;
        return float.Lerp(float.Lerp(h[i], h[i + 1], fx), float.Lerp(h[i + _side], h[i + _side + 1], fx), fz);
    }

    /// <summary>What the ground faces.</summary>
    /// <inheritdoc cref="HeightAt" path="/param"/>
    public Vector3 NormalAt(float x, float z)
    {
        if (Data is { } data)
            return data.Grid.SmoothNormalAt(data.BedHeights, x, z);
        var (i, _, _) = At(x, z);
        var h = _coarse.Heights;
        return Vector3.Normalize(new Vector3(h[i] - h[i + 1] + h[i + _side] - h[i + _side + 1], 2f * Spacing, h[i] - h[i + _side] + h[i + 1] - h[i + _side + 1]));
    }

    /// <summary>How much of a layer lies there, 0 to 1.</summary>
    /// <param name="layer">Its number.</param>
    /// <param name="x">Metres from the corner along X.</param>
    /// <param name="z">Metres from the corner along Z.</param>
    public float LayerAt(int layer, float x, float z)
    {
        if ((uint)layer >= TerrainData.MaxLayers)
            return 0f;
        if (Data is { } data)
            return data.GetLayerWeight(layer, Math.Clamp((int)(x / data.CellSize), 0, data.CellsPerSide - 1), Math.Clamp((int)(z / data.CellSize), 0, data.CellsPerSide - 1));
        if (_coarse.Surfaces is not { } surfaces)
            return layer == 0 ? 1f : 0f;
        var (i, _, _) = At(x, z);
        return layer / 4 < surfaces.Length ? (surfaces[layer / 4][i / _side * (_side - 1) + i % _side] >> (layer % 4 * 8) & 255u) / 255f : 0f;
    }

    /// <summary>Metres of water over the ground: that of the lakes. The rivers are in <see cref="TerrainData.Rivers"/>.</summary>
    /// <inheritdoc cref="HeightAt" path="/param"/>
    public float WaterDepthAt(float x, float z)
    {
        if (Data is { } data)
        {
            data.Grid.Locate(x, z, out var column, out var row, out var fx, out var fz);
            var (water, k, stride) = (data.WaterPixels, row * data.VerticesPerSide + column, data.VerticesPerSide);
            return TerrainGrid.Interpolate(data.Grid.IsDiagonalB(column, row), water[k * 4], water[(k + 1) * 4], water[(k + stride) * 4], water[(k + stride + 1) * 4], fx, fz) / 255f * data.MaxWaterDepth;
        }

        return _coarse.Water is { } depths ? depths[At(x, z).Index] : 0f;
    }

    /// <summary>Whether there is a hole (<see cref="TerrainWorld.Holes"/>). A stand-in has none, and says where they would be.</summary>
    /// <inheritdoc cref="HeightAt" path="/param"/>
    public bool IsHole(float x, float z)
    {
        var at = new Vector2((float)(X + x), (float)(Z + z));
        foreach (var hole in Land.Holes)
            if (hole.Covers(at))
                return true;
        return false;
    }

    /// <summary>Spawns an entity on the tile.</summary>
    /// <param name="local">Its place from the corner of the tile.</param>
    public Entity Spawn(in LocalTransform local)
    {
        var entity = World.Spawn(local with { Translation = local.Translation + _corner.Offset });
        if (_corner.Cell != default)
            World.Add(entity, _corner.Cell);
        return entity;
    }

    /// <summary>Lets a resource go with the tile. For what was made for this tile alone.</summary>
    /// <param name="resource">A mesh, the places of trees, …</param>
    /// <returns>It.</returns>
    public T Own<T>(T resource)
        where T : Resource
    {
        _owned.Add(resource);
        return resource;
    }

    private (int Index, float X, float Z) At(float x, float z)
    {
        (x, z) = (Math.Clamp(x / Spacing + 1f, 0f, _side - 1.001f), Math.Clamp(z / Spacing + 1f, 0f, _side - 1.001f));
        return ((int)z * _side + (int)x, x - (int)x, z - (int)z);
    }
}
