using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What 2D and 3D share of the ground of entities.</summary>
internal static class WalkableEntities
{
    public static Vector2I CellAt(Vector2 origin, Vector2 point, Vector2 cellSize)
    {
        var local = (point - origin) / cellSize;
        return new Vector2I((int)MathF.Floor(local.X), (int)MathF.Floor(local.Y));
    }

    public static Vector2 CenterOf(Vector2 origin, Vector2I cell, Vector2 cellSize) => origin + new Vector2(cell.X + 0.5f, cell.Y + 0.5f) * cellSize;

    /// <summary>Whether a grid can be laid out.</summary>
    public static bool IsUsable(NavigationGridData? cells, Vector2 cellSize) => cells is { Region.Size: { X: > 0, Y: > 0 } } && cellSize is { X: > 0f, Y: > 0f };
}

/// <summary>
/// The parts of a map that entities have (ADR 0366), kept from sync to sync and compared with the components in each: entities have no moment in which they enter or change.
/// </summary>
/// <typeparam name="T">The kind of part.</typeparam>
internal sealed class EntityParts<T>
    where T : MapPart
{
    private readonly EntitySlots<T> _slots = new();
    private readonly Func<T> _create;
    private readonly Action<T> _release;
    private bool _changed;

    /// <param name="create">Makes a part.</param>
    /// <param name="reset">Clears one of an entity that is gone.</param>
    public EntityParts(Func<T> create, Action<T> reset)
    {
        _create = create;
        _release = part =>
        {
            _changed = true;
            reset(part);
        };
    }

    /// <summary>Those that were met in the last sync.</summary>
    public List<T> InUse { get; } = [];

    public void Begin()
    {
        _slots.Begin();
        _changed = false;
        InUse.Clear();
    }

    /// <summary>The part of an entity. <paramref name="slot"/> is its component's, and is written when the entity is new.</summary>
    public T Meet(int slot, Entity entity, out int own)
    {
        own = slot;
        if (!_slots.Meet(slot, entity))
        {
            own = _slots.Give(entity, _create);
            _slots[own].Entity = entity;
            _changed = true;
        }

        InUse.Add(_slots[own]);
        return _slots[own];
    }

    /// <summary>Takes back what was not met. Returns whether a part came or went.</summary>
    public bool End()
    {
        _slots.TakeBack(_release);
        return _changed;
    }

    public void Clear()
    {
        _slots.Clear(_release);
        InUse.Clear();
    }
}

/// <summary>The <see cref="WalkableArea2D"/>s, <see cref="WalkableGrid2D"/>s and <see cref="PathLink2D"/>s of a world, for the <see cref="NavigationMap2D"/> they are on.</summary>
internal sealed class WalkableEntities2D
{
    private readonly EntityParts<MapMesh2D> _meshes = new(static () => new MapMesh2D(), static mesh => mesh.Settings = default);
    private readonly EntityParts<MapLink2D> _links = new(static () => new MapLink2D(), static link => link.Settings = default);
    private readonly EntityParts<MapGrid> _grids = new(static () => new MapGrid { Grid = new AStarGrid2D() }, static grid => grid.Settings = default);
    private World? _world;
    private Query? _areas;
    private Query? _ways;
    private Query? _tiles;
    private Query? _tileMaps;
    private readonly List<Vector2I> _used = [];

    public List<MapMesh2D> Meshes => _meshes.InUse;

    public List<MapLink2D> Links => _links.InUse;

    public List<MapGrid> Grids => _grids.InUse;

    /// <summary>Whether <paramref name="world"/> has ground, or had some at the last sync.</summary>
    public bool IsIn(World? world)
    {
        if (!ReferenceEquals(world, _world))
        {
            _meshes.Clear();
            _links.Clear();
            _grids.Clear();
            _world = world;
            _areas = world?.Query<WalkableArea2D, LocalTransform2D>();
            _ways = world?.Query<PathLink2D, LocalTransform2D>();
            _tiles = world?.Query<WalkableGrid2D, LocalTransform2D>();
            _tileMaps = world?.Query<WalkableTiles2D, TileLayer, LocalTransform2D>();
        }

        return world is not null && (!_areas!.IsEmpty || !_ways!.IsEmpty || !_tiles!.IsEmpty || !_tileMaps!.IsEmpty || Meshes.Count + Links.Count + Grids.Count > 0);
    }

    /// <summary>In the map's sync. Returns whether a grid changed; <paramref name="mesh"/> becomes true when the mesh is to be built again.</summary>
    public bool Update(out bool mesh, bool already)
    {
        mesh = UpdateMeshes() | UpdateLinks() | already;
        return UpdateGrids();
    }

    private bool UpdateMeshes()
    {
        var changed = false;
        _meshes.Begin();
        foreach (var chunk in _areas!)
        {
            var areas = chunk.ReadColumn<WalkableArea2D>();
            for (var i = 0; i < areas.Length; i++)
            {
                ref readonly var area = ref areas[i];
                if (!area.Enabled || area.Mesh.Value is not { } polygon)
                    continue;
                var part = _meshes.Meet(area.Slot, chunk.Entities[i], out var slot);
                if (slot != area.Slot)
                    chunk.Column<WalkableArea2D>()[i].Slot = slot;
                var settings = new MapMesh2D.MeshSettings(polygon, polygon.Version, EntityPlace.Transform2D(chunk, i), area.Layers, Cost(area.EnterCost), Cost(area.TravelCost), area.ConnectsEdges);
                changed |= settings != part.Settings;
                part.Settings = settings;
            }
        }

        return _meshes.End() | changed;
    }

    private bool UpdateLinks()
    {
        var changed = false;
        _links.Begin();
        foreach (var chunk in _ways!)
        {
            var links = chunk.ReadColumn<PathLink2D>();
            for (var i = 0; i < links.Length; i++)
            {
                ref readonly var link = ref links[i];
                if (!link.Enabled)
                    continue;
                var part = _links.Meet(link.Slot, chunk.Entities[i], out var slot);
                if (slot != link.Slot)
                    chunk.Column<PathLink2D>()[i].Slot = slot;
                var place = EntityPlace.Transform2D(chunk, i);
                var settings = new MapLink2D.LinkSettings(place.TransformPoint(link.Start), place.TransformPoint(link.End), link.Bidirectional, link.Layers, Cost(link.EnterCost), Cost(link.TravelCost));
                changed |= settings != part.Settings;
                part.Settings = settings;
            }
        }

        return _links.End() | changed;
    }

    private bool UpdateGrids()
    {
        var changed = false;
        _grids.Begin();
        foreach (var chunk in _tiles!)
        {
            var grids = chunk.ReadColumn<WalkableGrid2D>();
            for (var i = 0; i < grids.Length; i++)
            {
                ref readonly var grid = ref grids[i];
                var cells = grid.Cells.Value;
                if (!WalkableEntities.IsUsable(cells, grid.CellSize))
                    continue;
                var part = _grids.Meet(grid.Slot, chunk.Entities[i], out var slot);
                if (slot != grid.Slot)
                    chunk.Column<WalkableGrid2D>()[i].Slot = slot;
                var settings = new MapGrid.GridSettings(cells, cells!.Version, grid.CellSize, grid.DiagonalMode, grid.Heuristic, grid.Jumping);
                changed |= part.Apply(settings, grid.Layers, EntityPlace.In2D(chunk, i), 0f);
            }
        }

        foreach (var chunk in _tileMaps!)
        {
            var layers = chunk.ReadColumn<TileLayer>();
            var tiles = chunk.ReadColumn<WalkableTiles2D>();
            for (var i = 0; i < tiles.Length; i++)
            {
                ref readonly var ground = ref tiles[i];
                if (layers[i].Map.Value is not { } map || !IsUsable(map.GetUsedRect().Size))
                    continue;
                var part = _grids.Meet(ground.Slot, chunk.Entities[i], out var slot);
                if (slot != ground.Slot)
                    chunk.Column<WalkableTiles2D>()[i].Slot = slot;
                var walls = new MapGrid.TileWalls(ground.PhysicsLayer, ground.SolidData, ground.WeightData);
                var settings = new MapGrid.GridSettings(map, map.Version, new Vector2(map.TileSize.X, map.TileSize.Y), ground.DiagonalMode, ground.Heuristic, ground.Jumping, walls);
                changed |= part.Apply(settings, ground.Layers, EntityPlace.In2D(chunk, i), 0f, _used);
            }
        }

        return _grids.End() | changed;
    }

    private static bool IsUsable(Vector2I size) => size is { X: > 0, Y: > 0 } && (long)size.X * size.Y <= AStarGrid2D.MaxCells;

    // A search never ends well with a cost below nothing.
    private static float Cost(float cost) => cost >= 0f && float.IsFinite(cost) ? cost : 0f;
}

/// <summary>The <see cref="WalkableArea3D"/>s and <see cref="WalkableGrid3D"/>s of a world, for the <see cref="NavigationMap3D"/> they are on.</summary>
internal sealed class WalkableEntities3D
{
    private readonly EntityParts<MapMesh3D> _meshes;
    private readonly Dictionary<DetourTiles3D.Kind, DetourTiles3D> _tileGrounds = [];
    private readonly EntityParts<MapGrid> _grids = new(static () => new MapGrid { Grid = new AStarGrid2D() }, static grid => grid.Settings = default);
    private World? _world;
    private Query? _areas;
    private Query? _tiles;

    public WalkableEntities3D()
    {
        _meshes = new EntityParts<MapMesh3D>(static () => new MapMesh3D(), mesh =>
        {
            NoteChange(mesh);
            mesh.Apply(null, 1, Transform3D.Identity);
        });
    }

    public List<MapMesh3D> Meshes => _meshes.InUse;

    public List<MapGrid> Grids => _grids.InUse;

    /// <summary>What changed in the last <see cref="Update"/>, on the map.</summary>
    public List<MapChange3D> Changes { get; } = [];

    /// <summary>The cell whose middle is the zero of the map (<see cref="World3D.OriginCell"/>).</summary>
    public WorldCell Origin { get; set; }

    /// <summary>Reads the tiles of the ground in <paramref name="prefab"/>, on a worker.</summary>
    public static void Prepare(Prefab prefab, CancellationToken token)
    {
        foreach (var part in prefab.Parts)
        {
            if (Array.IndexOf(part.Ids, ComponentType<WalkableArea3D>.Id) is not (>= 0 and var column))
                continue;
            foreach (ref readonly var area in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, WalkableArea3D>(part.Columns[column]))
            {
                token.ThrowIfCancellationRequested();
                area.Mesh.Value?.Prepare();
            }
        }
    }

    /// <inheritdoc cref="WalkableEntities2D.IsIn"/>
    public bool IsIn(World? world)
    {
        if (!ReferenceEquals(world, _world))
        {
            _meshes.Clear();
            _grids.Clear();
            _tileGrounds.Clear();
            Changes.Clear();
            Changes.Add(MapChange3D.Everywhere);
            _world = world;
            _areas = world?.Query<WalkableArea3D, LocalTransform>();
            _tiles = world?.Query<WalkableGrid3D, LocalTransform>();
        }

        return world is not null && (!_areas!.IsEmpty || !_tiles!.IsEmpty || Meshes.Count + Grids.Count > 0);
    }

    /// <summary>In the map's sync. Returns whether something changed.</summary>
    public bool Update()
    {
        var changed = Changes.Count > 0; // the world is another one
        foreach (var tiles in _tileGrounds.Values)
        {
            var at = new Transform3D(Basis.Identity, tiles.Cell.RelativeTo(Origin));
            if (at == tiles.Placed)
                continue;
            tiles.Place(at);
            Changes.Add(MapChange3D.Everywhere);
            changed = true;
        }

        _meshes.Begin();
        foreach (var chunk in _areas!)
        {
            var areas = chunk.ReadColumn<WalkableArea3D>();
            for (var i = 0; i < areas.Length; i++)
            {
                ref readonly var area = ref areas[i];
                if (!area.Enabled || area.Mesh.Value is not { } mesh)
                    continue;
                var part = _meshes.Meet(area.Slot, chunk.Entities[i], out var slot);
                if (slot != area.Slot)
                    chunk.Column<WalkableArea3D>()[i].Slot = slot;
                if (mesh is { TileSize: > 0f, IsBaked: true })
                {
                    var tiles = TilesOf(mesh, area.Layers);
                    var place = EntityPlace.Transform3D(chunk, i, tiles.Cell);
                    if (!ReferenceEquals(part.Tiles, tiles) || part.Place != place)
                        NoteChange(part); // where it was
                    if (!part.ApplyTile(mesh, tiles, place))
                        continue;
                }
                else
                {
                    if (part.Tiles is not null)
                        NoteChange(part);
                    if (!part.Apply(mesh, area.Layers, EntityPlace.Transform3D(chunk, i, Origin)))
                        continue;
                }

                NoteChange(part);
                changed = true;
            }
        }

        var gridsChanged = false;
        _grids.Begin();
        foreach (var chunk in _tiles!)
        {
            var grids = chunk.ReadColumn<WalkableGrid3D>();
            for (var i = 0; i < grids.Length; i++)
            {
                ref readonly var grid = ref grids[i];
                var cells = grid.Cells.Value;
                if (!WalkableEntities.IsUsable(cells, grid.CellSize))
                    continue;
                var part = _grids.Meet(grid.Slot, chunk.Entities[i], out var slot);
                if (slot != grid.Slot)
                    chunk.Column<WalkableGrid3D>()[i].Slot = slot;
                var place = EntityPlace.In3D(chunk, i, Origin);
                var settings = new MapGrid.GridSettings(cells, cells!.Version, grid.CellSize, grid.DiagonalMode, grid.Heuristic, grid.Jumping);
                gridsChanged |= part.Apply(settings, grid.Layers, new Vector2(place.X, place.Z), place.Y);
            }
        }

        if (_grids.End() | gridsChanged)
        {
            Changes.Add(MapChange3D.Everywhere);
            changed = true;
        }

        changed |= _meshes.End();
        if (changed)
            ForgetTiles();
        return changed;
    }

    // Ground whose tiles are all gone, as that of a level that was left.
    private void ForgetTiles()
    {
        foreach (var (kind, tiles) in _tileGrounds)
        {
            if (tiles.Count == 0 && !_meshes.InUse.Exists(mesh => ReferenceEquals(mesh.Tiles, tiles)))
                _tileGrounds.Remove(kind);
        }
    }

    private DetourTiles3D TilesOf(NavigationMesh mesh, uint layers)
    {
        var kind = new DetourTiles3D.Kind(mesh.TileSize, layers, Math.Clamp(mesh.VerticesPerPolygon, 3, 6));
        if (_tileGrounds.TryGetValue(kind, out var tiles))
            return tiles;
        tiles = new DetourTiles3D(kind, Origin);
        _tileGrounds.Add(kind, tiles);
        return tiles;
    }

    // A tile changes its own square; the size of other ground is not known.
    private void NoteChange(MapMesh3D part)
    {
        if (part.Tiles is not { } tiles)
        {
            if (part.Mesh is not null)
                Changes.Add(MapChange3D.Everywhere);
            return;
        }

        var middle = tiles.Placed.TransformPoint(part.Place.Origin);
        var half = new Vector2(part.Mesh!.TileSize / 2f);
        Changes.Add(new MapChange3D(new Vector2(middle.X, middle.Z) - half, new Vector2(middle.X, middle.Z) + half));
    }
}
