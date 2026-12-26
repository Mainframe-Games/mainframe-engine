using System.Numerics;

namespace MainframeEngine;

/// <content>What is where on the ground.</content>
public sealed partial class TerrainGround
{
    /// <inheritdoc />
    public Aabb WaterBounds
    {
        get
        {
            if (_wetBounds.IsEmpty)
                return _wetBounds;
            var o = Position;
            return new Aabb(_wetBounds.Min + o, _wetBounds.Max + o);
        }
    }

    /// <inheritdoc />
    /// <remarks>Over a wet point of the map: the surface is <see cref="HeightAt"/> + <see cref="WaterDepthAt"/>; still water.</remarks>
    public bool TrySample(Vector3 position, out WaterSample sample)
    {
        sample = default;
        if (!Contains(position.X, position.Z))
            return false;
        var depth = WaterDepthAt(position.X, position.Z);
        if (!(depth > 0f))
            return false;
        sample = new WaterSample(HeightAt(position.X, position.Z) + depth, depth, Vector3.Zero);
        return true;
    }
    private TerrainData Loaded()
    {
        _data.EnsureLoaded();
        return _data;
    }

    /// <summary>True when world point (<paramref name="x"/>, <paramref name="z"/>) is over the map.</summary>
    public bool Contains(float x, float z)
    {
        var data = Loaded();
        var o = Position;
        var size = data.Grid.Size;
        x -= o.X;
        z -= o.Z;
        return x >= 0f && z >= 0f && x <= size && z <= size;
    }

    /// <summary>The ground height (world Y) at world (<paramref name="x"/>, <paramref name="z"/>): exact on the drawn LOD 0 triangle.</summary>
    public float HeightAt(float x, float z)
    {
        var data = Loaded();
        var o = Position;
        return o.Y + data.Grid.HeightAt(data.BedHeights, x - o.X, z - o.Z);
    }

    /// <summary>The face normal of the LOD 0 triangle under world (<paramref name="x"/>, <paramref name="z"/>): what physics sees.</summary>
    public Vector3 NormalAt(float x, float z)
    {
        var data = Loaded();
        var o = Position;
        return data.Grid.FaceNormalAt(data.BedHeights, x - o.X, z - o.Z);
    }

    /// <summary>The interpolated vertex normal at world (<paramref name="x"/>, <paramref name="z"/>): what the mesh shades with.</summary>
    public Vector3 SmoothNormalAt(float x, float z)
    {
        var data = Loaded();
        var o = Position;
        return data.Grid.SmoothNormalAt(data.BedHeights, x - o.X, z - o.Z);
    }

    /// <summary>
    /// The strongest splat layer (Realistic) or surface id (Faceted) of the cell under world (<paramref name="x"/>,
    /// <paramref name="z"/>); <see cref="WaterSurface"/> where there is water unless <paramref name="ignoreWater"/>.
    /// </summary>
    public int SurfaceAt(float x, float z, bool ignoreWater = false)
    {
        var data = Loaded();
        if (!ignoreWater && WaterDepthAt(x, z) > 0f)
            return WaterSurface;
        Cell(data, x, z, out var u, out var v);
        return data.GetSurface(u, v);
    }

    /// <summary>
    /// The <see cref="TerrainLayer.Tag"/> of the strongest layer under world (<paramref name="x"/>, <paramref name="z"/>)
    /// when <see cref="Material"/> is a <see cref="TerrainSplatMaterial3D"/>, or the <see cref="TerrainSurface.Tag"/> of
    /// the cell's surface when a Faceted terrain draws with a <see cref="TerrainMaterial3D"/> (footsteps, friction); null
    /// where there is water (unless <paramref name="ignoreWater"/>), without such a material, or past its layers.
    /// </summary>
    public string? SurfaceTagAt(float x, float z, bool ignoreWater = false)
    {
        if (RenderMaterial is TerrainMaterial3D faceted && Loaded().Profile == TerrainProfile.Faceted)
        {
            var id = SurfaceAt(x, z, ignoreWater);
            return (uint)id < (uint)faceted.Surfaces.Length ? faceted.Surfaces[id]?.Tag : null;
        }

        if (Material is not TerrainSplatMaterial3D splat || Loaded().Profile != TerrainProfile.Realistic)
            return null;
        var surface = SurfaceAt(x, z, ignoreWater);
        return surface < splat.LayerCount ? splat.Layers[surface]?.Tag : null;
    }

    /// <summary>The weight (0..1) of splat layer <paramref name="layer"/> in the cell under world (<paramref name="x"/>, <paramref name="z"/>).</summary>
    public float LayerWeightAt(int layer, float x, float z)
    {
        var data = Loaded();
        Cell(data, x, z, out var u, out var v);
        return data.GetLayerWeight(layer, u, v);
    }

    /// <summary>User channel <paramref name="channel"/> (0..3) of the cell under world (<paramref name="x"/>, <paramref name="z"/>).</summary>
    public byte UserChannelAt(int channel, float x, float z)
    {
        var data = Loaded();
        Cell(data, x, z, out var u, out var v);
        return data.GetUserChannel(channel, u, v);
    }

    /// <summary>
    /// Water depth in metres above the bed at world (<paramref name="x"/>, <paramref name="z"/>), interpolated on the
    /// same triangle as <see cref="HeightAt"/> (so HeightAt + WaterDepthAt is the water surface); 0 when dry.
    /// </summary>
    public float WaterDepthAt(float x, float z)
    {
        var data = Loaded();
        var o = Position;
        var grid = data.Grid;
        grid.Locate(x - o.X, z - o.Z, out var i, out var j, out var fx, out var fz);
        var water = data.WaterPixels;
        var stride = grid.Stride;
        var k = j * stride + i;
        var f = TerrainGrid.Interpolate(grid.IsDiagonalB(i, j), water[k * 4], water[(k + 1) * 4], water[(k + stride) * 4],
            water[(k + stride + 1) * 4], fx, fz);
        return f <= 0f ? 0f : f / 255f * data.MaxWaterDepth;
    }

    /// <summary>Whether there is a hole at a place of the world (<see cref="TerrainData.Holes"/>): no ground to stand on, whatever <see cref="HeightAt"/> says.</summary>
    public bool IsHole(float x, float z)
    {
        var data = Loaded();
        if (data.HoleQuads.IsEmpty || !Contains(x, z))
            return false;
        data.Grid.Locate(x - Position.X, z - Position.Z, out var i, out var j, out _, out _);
        return data.IsHoleQuad(i, j);
    }

    /// <summary>
    /// Casts a ray (world space) against the ground, analytically on the full-resolution triangles, from either side.
    /// </summary>
    public bool Raycast(Vector3 origin, Vector3 direction, float maxDistance, out TerrainHit hit)
    {
        hit = default;
        var data = Loaded();
        var o = Position;
        var local = origin - o;
        if (!data.Grid.Raycast(data.BedHeights, data.ChunkMin, data.ChunkMax, data.ChunkQuads,
                data.HeightMin - data.MaxWaterDepth, data.HeightMax, data.HoleQuads, local, direction, maxDistance, out var distance, out var normal))
            return false;
        var dir = Vector3.Normalize(direction);
        hit = new TerrainHit(origin + dir * distance, normal, distance);
        return true;
    }

    private void Cell(TerrainData data, float x, float z, out int u, out int v)
    {
        var o = Position;
        var cell = data.CellSize;
        var size = data.CellsPerSide;
        var gx = (x - o.X) / cell;
        var gz = (z - o.Z) / cell;
        u = float.IsNaN(gx) ? 0 : (int)Math.Clamp(gx, 0f, size - 1);
        v = float.IsNaN(gz) ? 0 : (int)Math.Clamp(gz, 0f, size - 1);
    }
}
