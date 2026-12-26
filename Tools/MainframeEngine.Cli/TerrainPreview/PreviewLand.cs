using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Cli.TerrainPreview;

/// <summary>What the pictures are of: one terrain, or a land of many tiles. Places are in metres from its corner.</summary>
internal abstract class PreviewLand(PreviewGround ground)
{
    /// <summary>Its colours.</summary>
    public PreviewGround Ground { get; } = ground;

    /// <summary>Metres along each side.</summary>
    public abstract float Size { get; }

    /// <summary>Points along each side of the map from above.</summary>
    public abstract int MapSide { get; }

    /// <summary>Metres between them.</summary>
    public abstract float MapSpacing { get; }

    public abstract (float Lowest, float Highest) Range { get; }

    public abstract IReadOnlyList<Curve3D> Rivers { get; }

    /// <summary>Where the corner is in the world.</summary>
    public virtual Vector3 Corner => Vector3.Zero;

    /// <summary>How far the shadows reach.</summary>
    public abstract float ShadowDistance { get; }

    /// <summary>The height of a point of the map, that of the water where there is some.</summary>
    public abstract float MapHeight(int column, int row);

    public abstract bool InLake(int column, int row);

    public abstract Vector3 ColorAt(int column, int row);

    /// <summary>The height that somebody stands at.</summary>
    public virtual float ExactHeight(float x, float z) => Height(x, z);

    /// <summary>Brings it into the world.</summary>
    /// <param name="world">The world.</param>
    /// <param name="camera">What the pictures are taken with.</param>
    /// <param name="eyes">Where the pictures near the ground are taken from.</param>
    public abstract void Spawn(World world, Entity camera, IReadOnlyList<Vector3> eyes);

    public float Height(float x, float z) =>
        MapHeight(Math.Clamp((int)MathF.Round(x / MapSpacing), 0, MapSide - 1), Math.Clamp((int)MathF.Round(z / MapSpacing), 0, MapSide - 1));

    public bool InLake(float x, float z) => InLake((int)(x / MapSpacing), (int)(z / MapSpacing));
}

/// <summary>One terrain.</summary>
internal sealed class PreviewTerrain(TerrainData data, PreviewGround ground) : PreviewLand(ground)
{
    private readonly float[] _heights = data.Heights.ToArray();

    public override float Size => data.SizeMeters;

    public override int MapSide => data.VerticesPerSide;

    public override float MapSpacing => data.VertexSpacing;

    public override (float Lowest, float Highest) Range => data.BedRange;

    public override IReadOnlyList<Curve3D> Rivers => data.Rivers;

    public override float ShadowDistance => data.SizeMeters * 1.5f;

    public override float MapHeight(int column, int row) => _heights[row * MapSide + column];

    public override bool InLake(int column, int row) => data.GetWaterFraction(column, row) > 0f;

    public override Vector3 ColorAt(int column, int row) => Ground.ColorOf(data, column, row);

    public override void Spawn(World world, Entity camera, IReadOnlyList<Vector3> eyes)
    {
        Ground.Plant(data, eyes);
        world.Spawn(new LocalTransform(Vector3.Zero), new Terrain(ResourceHandle.Of(data), ResourceHandle.Of<Material>(Ground.Material())) { LodBias = 4f });
        foreach (var river in data.Rivers)
            world.Spawn(new LocalTransform(Vector3.Zero), new River(ResourceHandle.Of(river)));
    }
}

/// <summary>A land of many tiles.</summary>
internal sealed class PreviewWorld : PreviewLand
{
    private readonly TerrainWorld _land;
    private readonly TerrainGenerator.Made _map;

    public PreviewWorld(TerrainWorld land, PreviewGround ground)
        : base(ground)
    {
        _land = land;
        _map = land.Make(0, 0, MapSide, land.MapSpacing, default);
        Range = TerrainGenerator.Range(_map.Heights);
    }

    public override float Size => _land.SizeMeters;

    public override int MapSide => _land.SizeMeters / _land.MapSpacing + 1;

    public override float MapSpacing => _land.MapSpacing;

    public override (float Lowest, float Highest) Range { get; }

    public override IReadOnlyList<Curve3D> Rivers => _land.Rivers;

    public override Vector3 Corner => new((float)_land.Corner.X, 0f, (float)_land.Corner.Z);

    public override float ShadowDistance => 2500f;

    public override float MapHeight(int column, int row) => _map.Heights[row * MapSide + column] + (_map.Water?[row * MapSide + column] ?? 0f);

    public override bool InLake(int column, int row) => _map.Water?[row * MapSide + column] > 0f;

    public override Vector3 ColorAt(int column, int row) => _map.Surfaces is { } surfaces
        ? Ground.ColorOf(surfaces, _map.Ground, Math.Min(row, MapSide - 2) * (MapSide - 1) + Math.Min(column, MapSide - 2))
        : new Vector3(0.6f);

    public override float ExactHeight(float x, float z)
    {
        var spacing = _land.Recipe!.VertexSpacing;
        return _land.Make((int)MathF.Round(x / spacing), (int)MathF.Round(z / spacing), 2, spacing, default).Heights[0];
    }

    public override void Spawn(World world, Entity camera, IReadOnlyList<Vector3> eyes)
    {
        _land.Material = Ground.Material();
        _land.LodBias = 4f;
        if (eyes.Count > 0 && _land.FoliageTypes.Length == 0)
            _land.FoliageTypes = Ground.Grass();
        world.Add(camera, new StreamingSource { Radius = 700f, Ahead = 1f, Far = Size * 1.5f });
        world.Spawn(new StreamedWorld(ResourceHandle.Of(new StreamedCells { Land = _land })));
    }
}
