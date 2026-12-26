using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

public sealed partial class TerrainWorld
{
    /// <summary>
    /// A tile in full detail, with its surfaces and lakes, and the parts of the rivers in it. Its edges have the same heights as those of the tiles beside it, bit for bit. Any thread may ask;
    /// it does all the work itself.
    /// </summary>
    /// <param name="tile">Where it is along X and Z.</param>
    /// <param name="cancel">Stops it.</param>
    public TerrainData CreateTile(Vector2I tile, CancellationToken cancel = default)
    {
        if (!Has(tile))
            throw new ArgumentOutOfRangeException(nameof(tile), tile, "The land has no such tile.");
        _ = Map; // sets the range of the heights
        var data = NewTile();
        var points = data.Quads;
        var corner = new Vector2((float)((tile.X - 0.5) * TileMeters), (float)((tile.Y - 0.5) * TileMeters));
        data.Holes = [.. Holes.Where(hole => hole.Touches(corner, TileMeters)).Select(hole => hole.From(corner))];
        data.EnsureLoaded();
        TerrainGenerator.Write(data, Make((tile.X - FirstTile) * points, (tile.Y - FirstTile) * points, points + 1, data.VertexSpacing, cancel));
        data.Rivers = RiversIn(tile);
        data.FoliageTypes = FoliageTypes;
        return data;
    }

    private TerrainData NewTile()
    {
        var spacing = Recipe!.VertexSpacing;
        var data = new TerrainData { SizeMeters = TileMeters, VertexSpacing = spacing, ChunkMeters = Math.Min((int)MathF.Round(64 * spacing), TileMeters), MaxWaterDepth = Math.Max(MaxWaterDepth, 1f) };
        if (HeightMax > HeightMin)
            (data.HeightMin, data.HeightMax) = (HeightMin, HeightMax);
        return data;
    }

    /// <summary>A square of the land. A point has the same height and water in every square, and the same surface when the spacing is the same.</summary>
    /// <param name="column">Its first point, counted from the corner of the land.</param>
    /// <param name="row">As <paramref name="column"/>.</param>
    /// <param name="side">Points along each side.</param>
    /// <param name="spacing">Metres between them.</param>
    /// <param name="cancel">Stops it.</param>
    internal TerrainGenerator.Made Make(int column, int row, int side, float spacing, CancellationToken cancel)
    {
        var (recipe, map) = (Recipe!, Map);
        var surfaces = recipe.Surfaces.Count > 0 ? new TerrainSurfaces(recipe, spacing) : null;
        var details = FirstDetail(recipe);
        var ground = surfaces is not null && recipe.Ground is { } look ? new TerrainGroundMap(recipe, look, spacing) : null;
        var apron = Math.Max(surfaces?.Apron ?? 0, ground?.Apron ?? 0) + TerrainGenerator.ApronOf(recipe, details, recipe.Steps.Count);
        (column, row) = (column - apron, row - apron);
        var field = new TerrainField(side + 2 * apron, spacing, column * spacing, row * spacing, 0, cancel) { OneThread = side <= TileMeters / Recipe!.VertexSpacing + 1 }; // tiles are made during play, and frames wait for the job workers
        var scale = spacing / MapSpacing;
        map.Fill(field, column, row, scale);
        TerrainGenerator.Run(recipe, field, details, recipe.Steps.Count);
        foreach (var trench in _trenches)
        {
            var across = trench.Widest * 2f / 0.006f; // as wide as a river is where so much land drains
            trench.Cut(field, column, row, across * across);
        }

        var wet = map.Flood(field, column, row, scale);
        return new TerrainGenerator.Made(TerrainGenerator.Middle(field.Heights, field, apron, side), surfaces?.Weights(field, apron, side - 1),
            wet ? TerrainGenerator.Middle(field.Water, field, apron, side) : null, null, [], ground?.Make(field, apron, side - 1));
    }

    // A river is cut where one of its points is the last in a tile: both parts have that point, with the same direction, so they join.
    private List<Curve3D> RiversIn(Vector2I tile)
    {
        var parts = new List<Curve3D>();
        var corner = new Vector3((tile.X - FirstTile) * TileMeters, 0f, (tile.Y - FirstTile) * TileMeters);
        foreach (var river in Rivers)
        {
            Curve3D? part = null;
            for (var i = 0; i + 1 < river.PointCount; i++)
            {
                var middle = 0.5f * (river.GetPointPosition(i) + river.GetPointPosition(i + 1)) - corner;
                if (middle.X < 0f || middle.Z < 0f || middle.X >= TileMeters || middle.Z >= TileMeters)
                {
                    part = null;
                    continue;
                }

                if (part is null)
                {
                    parts.Add(part = new Curve3D());
                    Add(part, river, i);
                }

                Add(part, river, i + 1);
            }
        }

        return parts;

        void Add(Curve3D part, Curve3D river, int i)
        {
            part.AddPoint(river.GetPointPosition(i) - corner, river.GetPointIn(i), river.GetPointOut(i));
            part.SetPointWidth(part.PointCount - 1, river.GetPointWidth(i));
            part.SetPointDepth(part.PointCount - 1, river.GetPointDepth(i));
        }
    }

    /// <summary>The entities of a tile: the terrain, and a river for each part of one.</summary>
    /// <param name="tile">Where it is along X and Z.</param>
    /// <param name="owned">Gets what has to go with them.</param>
    /// <param name="cancel">Stops it.</param>
    internal List<Prefab> MakeTile(Vector2I tile, List<Resource> owned, CancellationToken cancel)
    {
        var data = CreateTile(tile, cancel);
        data.GrowsNearby = true;
        owned.Add(data);
        using var world = new World();
        var corner = CornerOf(tile);
        var water = WaterMaterial is { } material ? ResourceHandle.Of(material) : default;
        Place(world.Spawn(new LocalTransform(corner.Offset),
            new Terrain(ResourceHandle.Of(data), Material is { } ground ? ResourceHandle.Of(ground) : default) { WaterMaterial = water, LodBias = LodBias }));
        foreach (var river in data.Rivers)
        {
            owned.Add(river);
            Place(world.Spawn(new LocalTransform(corner.Offset), new River(ResourceHandle.Of(river), water)));
        }

        List<Prefab> parts = [Prefab.Capture(world)]; // the ground first: the rest stands on it
        PutOn(parts, tile, data, default, 0, owned, cancel);
        return parts;

        void Place(Entity entity)
        {
            if (corner.Cell != default)
                world.Add(entity, corner.Cell);
        }
    }

    private void PutOn(List<Prefab> parts, Vector2I tile, TerrainData? data, in TerrainGenerator.Made coarse, int side, List<Resource> owned, CancellationToken cancel)
    {
        if (Populate is not { } populate)
            return;
        using var world = new World();
        populate(new TerrainTile(this, tile, data, coarse, side, world, CornerOf(tile), owned, cancel));
        if (world.EntityCount == 0)
            return;
        var things = Prefab.Capture(world);
        TreeInstances.Prepare(things, cancel);
        Forests.Prepare(things, cancel);
        parts.AddRange(StreamedCell.Slice(things));
    }

    private WorldPosition CornerOf(Vector2I tile)
    {
        var (x, z) = ((tile.X - 0.5) * TileMeters, (tile.Y - 0.5) * TileMeters);
        var cell = new WorldCell((int)Math.Round(x / WorldCell.Size), 0, (int)Math.Round(z / WorldCell.Size));
        return new WorldPosition(cell, new Vector3((float)(x - cell.X * (double)WorldCell.Size), 0f, (float)(z - cell.Z * (double)WorldCell.Size)));
    }
}
