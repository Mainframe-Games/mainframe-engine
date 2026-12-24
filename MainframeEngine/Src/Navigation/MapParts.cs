using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Something that paths lead over, which a navigation map has of an entity.</summary>
internal abstract class MapPart
{
    public Entity Entity { get; set; }
}

/// <summary>The grid of a <see cref="WalkableGrid2D"/>, a <see cref="WalkableTiles2D"/> or, on its plane, a <see cref="WalkableGrid3D"/>.</summary>
internal sealed class MapGrid : MapPart
{
    /// <summary>The cells that paths are searched on; they change in the map's sync only.</summary>
    public required AStarGrid2D Grid { get; init; }

    public uint Layers = 1;

    /// <summary>Of the plane, in 3D.</summary>
    public float Height;

    /// <summary>As they were applied last.</summary>
    public GridSettings Settings;

    /// <param name="Source">A <see cref="NavigationGridData"/>, or the <see cref="TileMap"/> that it follows.</param>
    /// <param name="Version">Of the source.</param>
    /// <param name="CellSize">The size of a cell.</param>
    /// <param name="DiagonalMode">When paths go diagonally.</param>
    /// <param name="Heuristic">What a step costs.</param>
    /// <param name="Jumping">Jump point search.</param>
    /// <param name="Tiles">What makes a wall of a tile.</param>
    public readonly record struct GridSettings(Resource? Source, int Version, Vector2 CellSize, GridDiagonalMode DiagonalMode, GridHeuristic Heuristic, bool Jumping, TileWalls Tiles = default);

    /// <inheritdoc cref="WalkableTiles2D"/>
    public readonly record struct TileWalls(int PhysicsLayer, StringName SolidData, StringName WeightData);

    /// <summary>In the sync: what is new since the last one is applied. Returns whether something was.</summary>
    public bool Apply(in GridSettings settings, uint layers, Vector2 offset, float height, List<Vector2I>? scratch = null)
    {
        var changed = false;
        if (settings != Settings)
        {
            Settings = settings;
            Grid.DiagonalMode = settings.DiagonalMode;
            Grid.DefaultComputeHeuristic = Grid.DefaultEstimateHeuristic = settings.Heuristic;
            Grid.JumpingEnabled = settings.Jumping;
            Grid.CellSize = settings.CellSize;
            string? error;
            if (settings.Source is TileMap map)
            {
                Grid.Region = map.GetUsedRect();
                Grid.Update();
                Grid.ClearCells();
                TileMapWalls.Read(map, settings.Tiles.PhysicsLayer, settings.Tiles.SolidData.Value, settings.Tiles.WeightData.Value, Grid, scratch!, out error);
            }
            else
            {
                var cells = (NavigationGridData)settings.Source!;
                Grid.Region = cells.Region;
                Grid.Update();
                cells.TryApply(Grid, out error);
            }

            if (error is not null)
                Log.Warning($"[Navigation] The grid of {Entity} has no walls: {error}.");
            changed = true;
        }

        if (layers != Layers || offset != Grid.Offset || height != Height)
        {
            (Layers, Grid.Offset, Height) = (layers, offset, height);
            changed = true;
        }

        return changed;
    }
}

/// <summary>A 2D navigation mesh of a <see cref="WalkableArea2D"/> in its place.</summary>
internal sealed class MapMesh2D : MapPart
{
    /// <summary>What the map's mesh is built from. It is built anew when one of them changes.</summary>
    public MeshSettings Settings;

    public readonly record struct MeshSettings(NavigationPolygon? Mesh, int Version, Transform2D Place, uint Layers, float EnterCost, float TravelCost, bool ConnectsEdges);
}

/// <summary>A way between two points of the 2D mesh, of a <see cref="PathLink2D"/>.</summary>
internal sealed class MapLink2D : MapPart
{
    public LinkSettings Settings;

    /// <param name="Start">On the map.</param>
    /// <param name="End">On the map.</param>
    /// <param name="Bidirectional">Also from the end to the start.</param>
    /// <param name="Layers">Navigation layers.</param>
    /// <param name="EnterCost">Added to a path that takes it.</param>
    /// <param name="TravelCost">Multiplies its length.</param>
    public readonly record struct LinkSettings(Vector2 Start, Vector2 End, bool Bidirectional, uint Layers, float EnterCost, float TravelCost);
}

/// <summary>A 3D navigation mesh of a <see cref="WalkableArea3D"/> in its place: alone, or a tile of <see cref="DetourTiles3D"/>.</summary>
internal sealed class MapMesh3D : MapPart
{
    private readonly DetourMesh3D _own;
    private long _tile; // in Tiles; 0 when it could not be added
    private int _tileVersion;
    private bool _warned;

    public MapMesh3D() => _own = new DetourMesh3D(this);

    /// <summary>What paths on it are searched on.</summary>
    public DetourMesh3D Runtime => Tiles ?? _own;

    public NavigationMesh? Mesh { get; private set; }

    /// <summary>The ground it is a tile of; null when it stands alone.</summary>
    public DetourTiles3D? Tiles { get; private set; }

    /// <summary>Where the entity is; of a tile from the middle of <see cref="DetourTiles3D.Cell"/>.</summary>
    public Transform3D Place { get; private set; } = Transform3D.Identity;

    public bool IsLoaded => Tiles is null ? _own.IsLoaded : _tile != 0;

    /// <summary>In the map's sync: loads the mesh when it changed, and moves it with its place. Returns whether something changed.</summary>
    public bool Apply(NavigationMesh? mesh, uint layers, in Transform3D place)
    {
        var changed = LeaveTiles() | _own.Layers != layers;
        _own.Layers = layers;
        var other = !ReferenceEquals(mesh, Mesh);
        Mesh = mesh;
        Place = place;
        if (mesh is null || !mesh.IsBaked)
        {
            var had = _own.IsLoaded;
            _own.Unload();
            _own.Place(place);
            return had | changed;
        }

        if (other || _own.Version != mesh.Version)
        {
            if (!_own.Load(mesh, place, out var error))
                Warn(error);
            return true;
        }

        if (_own.Placed == place)
            return changed;
        _own.Place(place);
        return true;
    }

    /// <summary>As <see cref="Apply"/>, for a mesh that is a tile of <paramref name="tiles"/>; <paramref name="place"/> is in their space.</summary>
    public bool ApplyTile(NavigationMesh mesh, DetourTiles3D tiles, in Transform3D place)
    {
        if (ReferenceEquals(mesh, Mesh) && ReferenceEquals(tiles, Tiles) && _tileVersion == mesh.Version && Place == place)
            return false;
        LeaveTiles();
        _own.Unload();
        (Mesh, Tiles, Place, _tileVersion) = (mesh, tiles, place, mesh.Version);
        _tile = tiles.Add(this, mesh, place, out var error);
        if (_tile == 0)
            Warn(error);
        return true;
    }

    private bool LeaveTiles()
    {
        if (Tiles is null)
            return false;
        if (_tile != 0)
            Tiles.Remove(_tile);
        (Tiles, _tile, Mesh) = (null, 0, null);
        return true;
    }

    private void Warn(string? error)
    {
        if (!_warned)
            Log.Warning($"[Navigation] {Entity} ignores its navigation mesh ({error}). Bake again.");
        _warned = true;
    }
}
