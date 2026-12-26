using System.Numerics;

namespace MainframeEngine;

/// <summary>The grounds that <see cref="VoxelGiRenderer"/> lights: those around the camera, of a world with one terrain or with tiles.</summary>
internal sealed class GiGrounds
{
    /// <summary>What a ground's material looks like from afar.</summary>
    internal sealed record Look(Material Material, Vector3[] Layers, Vector3 Flat);

    private readonly record struct Item(TerrainGround Ground, TerrainData Data, int Version, Vector3 Position, float Size, Look Look);

    private readonly Func<TerrainGround, Look> _lookOf;
    private List<Item> _items = [], _before = [];
    private int _last; // points are asked for in rows, so the ground of the one before is most often right

    /// <summary><paramref name="lookOf"/> is asked once for each material, until no ground has it.</summary>
    public GiGrounds(Func<TerrainGround, Look> lookOf) => _lookOf = lookOf;

    public bool Any => _items.Count > 0;

    public int Count => _items.Count;

    /// <summary>Takes the shown grounds within <paramref name="reach"/> metres of the camera, else the nearest one. True when they are others than last time, or were changed.</summary>
    public bool Gather(List<TerrainGround> grounds, Vector3 camera, float reach)
    {
        (_items, _before) = (_before, _items);
        _items.Clear();
        _last = 0;
        TerrainGround? nearest = null;
        var least = float.PositiveInfinity;
        foreach (var ground in grounds)
        {
            if (!ground.Shown)
                continue;
            var away = Away(ground.Position, ground.Data.Grid.Size, camera.X, camera.Z);
            if (away <= reach * reach)
                Add(ground);
            else if (away < least)
                (nearest, least) = (ground, away);
        }

        if (_items.Count == 0 && nearest is not null)
            Add(nearest);
        if (_items.Count != _before.Count)
            return true;
        for (var i = 0; i < _items.Count; i++)
        {
            if (_items[i] != _before[i])
                return true;
        }

        return false;
    }

    /// <summary>The ground at a point, or null past the edge of all.</summary>
    public (TerrainGround Ground, Look Look)? At(float x, float z)
    {
        if (_last < _items.Count && _items[_last] is var last && last.Ground.Contains(x, z))
            return (last.Ground, last.Look);
        for (var i = 0; i < _items.Count; i++)
        {
            if (!_items[i].Ground.Contains(x, z))
                continue;
            _last = i;
            return (_items[i].Ground, _items[i].Look);
        }

        return null;
    }

    /// <summary>The height at a point; past the edge of all, the height at the nearest edge.</summary>
    public float HeightAt(float x, float z)
    {
        if (At(x, z) is { } here)
            return here.Ground.HeightAt(x, z);
        var (nearest, least) = (0, float.PositiveInfinity);
        for (var i = 0; i < _items.Count; i++)
        {
            var away = Away(_items[i].Position, _items[i].Size, x, z);
            if (away < least)
                (nearest, least) = (i, away);
        }

        var (low, size) = (_items[nearest].Position, _items[nearest].Size);
        return _items[nearest].Ground.HeightAt(Math.Clamp(x, low.X, low.X + size), Math.Clamp(z, low.Z, low.Z + size));
    }

    private void Add(TerrainGround ground) =>
        _items.Add(new Item(ground, ground.Data, ground.Data.Version, ground.Position, ground.Data.Grid.Size, LookOf(ground)));

    private Look LookOf(TerrainGround ground)
    {
        var material = ground.RenderMaterial;
        return Find(_items, material) ?? Find(_before, material) ?? _lookOf(ground);

        static Look? Find(List<Item> items, Material material)
        {
            foreach (var item in items)
            {
                if (ReferenceEquals(item.Look.Material, material))
                    return item.Look;
            }

            return null;
        }
    }

    // The square of the distance to a ground, 0 above it.
    private static float Away(Vector3 low, float size, float x, float z)
    {
        var (dx, dz) = (x - Math.Clamp(x, low.X, low.X + size), z - Math.Clamp(z, low.Z, low.Z + size));
        return dx * dx + dz * dz;
    }
}
