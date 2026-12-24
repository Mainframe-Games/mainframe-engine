using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Something that paths lead over, which a navigation map has of a node or of an entity.</summary>
internal abstract class MapPart
{
    public Node? Node { get; init; }

    /// <summary><see cref="Entity.Null"/> for a node.</summary>
    public Entity Entity { get; set; }

    public string Name => Node?.Name ?? Entity.ToString();
}

/// <summary>A grid: of <see cref="NavigationGrid2D"/>, of <see cref="NavigationGrid3D"/> on its plane, or of an entity.</summary>
internal sealed class MapGrid : MapPart
{
    /// <summary>The cells that paths are searched on; they change in the map's sync only.</summary>
    public required AStarGrid2D Grid { get; init; }

    public uint Layers = 1;

    /// <summary>Of the plane, in 3D.</summary>
    public float Height;

    /// <summary>Of an entity's grid, as it was applied last.</summary>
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

    /// <summary>An entity's grid in the sync: what is new since the last one is applied. Returns whether something was.</summary>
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
                TileMapLayerBaker.Read(map, settings.Tiles.PhysicsLayer, settings.Tiles.SolidData.Value, settings.Tiles.WeightData.Value, Grid, scratch!, out error);
            }
            else
            {
                var cells = (NavigationGridData)settings.Source!;
                Grid.Region = cells.Region;
                Grid.Update();
                cells.TryApply(Grid, out error);
            }

            if (error is not null)
                Log.Warning($"[Navigation] The grid of {Name} has no walls: {error}.");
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

/// <summary>A 2D navigation mesh in its place: of a <see cref="NavigationRegion2D"/> or of an entity.</summary>
internal sealed class MapMesh2D : MapPart
{
    /// <summary>What the map's mesh is built from. It is built anew when one of them changes.</summary>
    public MeshSettings Settings;

    public readonly record struct MeshSettings(NavigationPolygon? Mesh, int Version, Transform2D Place, uint Layers, float EnterCost, float TravelCost, bool ConnectsEdges);
}

/// <summary>A way between two points of the 2D mesh: of a <see cref="NavigationLink2D"/> or of an entity.</summary>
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

/// <summary>A 3D navigation mesh in its place: of a <see cref="NavigationRegion3D"/> or of an entity.</summary>
internal sealed class MapMesh3D : MapPart
{
    private bool _warned;

    public DetourMesh3D Runtime { get; } = new();

    public NavigationMesh? Mesh { get; private set; }

    public bool Enabled = true;

    public uint Layers = 1;

    /// <summary>In the map's sync: loads the mesh when it changed, and moves it with its place. Returns whether something changed.</summary>
    public bool Apply(NavigationMesh? mesh, in Transform3D place)
    {
        var other = !ReferenceEquals(mesh, Mesh);
        Mesh = mesh;
        if (mesh is null || !mesh.IsBaked)
        {
            var had = Runtime.IsLoaded;
            Runtime.Unload();
            Runtime.Place(place);
            return had;
        }

        if (other || Runtime.Version != mesh.Version)
        {
            if (!Runtime.Load(mesh, place, out var error) && !_warned)
            {
                _warned = true;
                Log.Warning($"[Navigation] '{Name}' ignores its navigation mesh ({error}). Bake again.");
            }

            return true;
        }

        if (Runtime.Placed == place)
            return false;
        Runtime.Place(place);
        return true;
    }
}
