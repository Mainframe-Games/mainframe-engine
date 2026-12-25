using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Ground in 2D that paths lead over, as a mesh of any shape: what <see cref="NavigationRegion2D"/> is for a node (docs/navigation/navigation.md#ground-of-entities). It is on
/// the map of the tree's root, where a <see cref="LocalTransform2D"/> puts it, turned and scaled too. Areas that touch are connected, those of nodes as well. A change applies
/// at the next fixed step and has agents look for new paths.
/// </summary>
/// <param name="mesh">The mesh, which many entities can share.</param>
[Component]
public struct WalkableArea2D(ResourceHandle<NavigationPolygon> mesh)
{
    /// <summary>The mesh, in pixels around the entity.</summary>
    public ResourceHandle<NavigationPolygon> Mesh = mesh;

    /// <summary>False takes it off the map.</summary>
    public bool Enabled = true;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers = 1;

    /// <summary>Added to the cost of a path that comes in from another area.</summary>
    public float EnterCost;

    /// <summary>Multiplies the distance inside: mud above 1, a road below.</summary>
    public float TravelCost = 1f;

    /// <summary>Whether edges within <see cref="NavigationMap2D.EdgeConnectionMargin"/> of another area's are connected with them.</summary>
    public bool ConnectsEdges = true;

    internal int Slot; // in WalkableEntities2D, from 1

    /// <summary>One without a mesh yet.</summary>
    public WalkableArea2D()
        : this(default)
    {
    }
}

/// <summary>
/// Ground in 3D that paths lead over, as a mesh: what <see cref="NavigationRegion3D"/> is for a node. As <see cref="WalkableArea2D"/>, with a <see cref="LocalTransform"/>. A
/// path stays in one area.
/// </summary>
/// <param name="mesh">The mesh, which many entities can share.</param>
[Component]
public struct WalkableArea3D(ResourceHandle<NavigationMesh> mesh)
{
    /// <summary>The mesh, in metres around the entity.</summary>
    public ResourceHandle<NavigationMesh> Mesh = mesh;

    /// <summary>False takes it off the map.</summary>
    public bool Enabled = true;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers = 1;

    internal int Slot; // in WalkableEntities3D, from 1

    /// <summary>One without a mesh yet.</summary>
    public WalkableArea3D()
        : this(default)
    {
    }
}

/// <summary>
/// Ground in 2D that paths lead over, as a grid: what <see cref="NavigationGrid2D"/> is for a node. Cell (0, 0) starts where a <see cref="LocalTransform2D"/> puts the entity;
/// a grid does not turn or scale. The walls are in the <see cref="NavigationGridData"/>, where code changes them too.
/// </summary>
/// <param name="cells">The cells, which many entities can share.</param>
/// <param name="cellSize">The size of a cell in pixels.</param>
[Component]
public struct WalkableGrid2D(ResourceHandle<NavigationGridData> cells, Vector2 cellSize)
{
    /// <summary>The cells and which of them are walls.</summary>
    public ResourceHandle<NavigationGridData> Cells = cells;

    /// <summary>The size of a cell in pixels.</summary>
    public Vector2 CellSize = cellSize;

    /// <summary>When paths go diagonally between cells.</summary>
    public GridDiagonalMode DiagonalMode = GridDiagonalMode.OnlyIfNoObstacles;

    /// <summary>What a step costs.</summary>
    public GridHeuristic Heuristic = GridHeuristic.Octile;

    /// <summary>Jump point search: faster on open ground, and without weights.</summary>
    public bool Jumping;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers = 1;

    internal int Slot; // in WalkableEntities2D, from 1

    /// <summary>One without cells yet, of 32 pixels.</summary>
    public WalkableGrid2D()
        : this(default, new Vector2(32f))
    {
    }

    /// <summary>The cell that <paramref name="point"/> is in, which may be outside of the grid.</summary>
    /// <param name="origin">Where the entity is.</param>
    /// <param name="point">On the canvas.</param>
    public readonly Vector2I CellAt(Vector2 origin, Vector2 point) => WalkableEntities.CellAt(origin, point, CellSize);

    /// <summary>The middle of a cell.</summary>
    /// <param name="origin">Where the entity is.</param>
    /// <param name="cell">The cell.</param>
    public readonly Vector2 CenterOf(Vector2 origin, Vector2I cell) => WalkableEntities.CenterOf(origin, cell, CellSize);
}

/// <summary>
/// Ground in 3D that paths lead over, as a flat grid along X and Z at the height of the entity: what <see cref="NavigationGrid3D"/> is for a node. As
/// <see cref="WalkableGrid2D"/>, with a <see cref="LocalTransform"/>.
/// </summary>
/// <param name="cells">The cells, which many entities can share.</param>
/// <param name="cellSize">The size of a cell in metres, along X and Z.</param>
[Component]
public struct WalkableGrid3D(ResourceHandle<NavigationGridData> cells, Vector2 cellSize)
{
    /// <summary>The cells and which of them are walls.</summary>
    public ResourceHandle<NavigationGridData> Cells = cells;

    /// <summary>The size of a cell in metres, along X and Z.</summary>
    public Vector2 CellSize = cellSize;

    /// <summary>When paths go diagonally between cells.</summary>
    public GridDiagonalMode DiagonalMode = GridDiagonalMode.OnlyIfNoObstacles;

    /// <summary>What a step costs.</summary>
    public GridHeuristic Heuristic = GridHeuristic.Octile;

    /// <summary>Jump point search: faster on open ground, and without weights.</summary>
    public bool Jumping;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers = 1;

    internal int Slot; // in WalkableEntities3D, from 1

    /// <summary>One without cells yet, of a metre.</summary>
    public WalkableGrid3D()
        : this(default, Vector2.One)
    {
    }

    /// <summary>The cell (x, z) under <paramref name="point"/>, which may be outside of the grid.</summary>
    /// <param name="origin">Where the entity is.</param>
    /// <param name="point">In the same coordinates.</param>
    public readonly Vector2I CellAt(Vector3 origin, Vector3 point) => WalkableEntities.CellAt(new Vector2(origin.X, origin.Z), new Vector2(point.X, point.Z), CellSize);

    /// <summary>The middle of a cell, on the ground.</summary>
    /// <param name="origin">Where the entity is.</param>
    /// <param name="cell">The cell.</param>
    public readonly Vector3 CenterOf(Vector3 origin, Vector2I cell)
    {
        var flat = WalkableEntities.CenterOf(new Vector2(origin.X, origin.Z), cell, CellSize);
        return new Vector3(flat.X, origin.Y, flat.Y);
    }
}

/// <summary>
/// Makes the tiles of a <see cref="TileLayer"/> ground that paths lead over: what a <see cref="NavigationGrid2D"/> with a tile map as its source is for a node. It belongs on
/// the entity with the layer. The grid is the used part of the map, cell for cell, and follows what is painted. For square tiles.
/// </summary>
[Component]
public struct WalkableTiles2D
{
    private static readonly StringName s_solid = StringName.Of("solid");

    /// <summary>The physics layer of the tile set whose collision makes a wall.</summary>
    public int PhysicsLayer;

    /// <summary>The custom data (a bool) that makes a wall too. A tile set without it is fine.</summary>
    public StringName SolidData = s_solid;

    /// <summary>The custom data (a float) with how much slower a tile is to cross. Empty for none.</summary>
    public StringName WeightData;

    /// <inheritdoc cref="WalkableGrid2D.DiagonalMode"/>
    public GridDiagonalMode DiagonalMode = GridDiagonalMode.OnlyIfNoObstacles;

    /// <inheritdoc cref="WalkableGrid2D.Heuristic"/>
    public GridHeuristic Heuristic = GridHeuristic.Octile;

    /// <inheritdoc cref="WalkableGrid2D.Jumping"/>
    public bool Jumping;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers = 1;

    internal int Slot; // in WalkableEntities2D, from 1

    /// <summary>With the usual settings.</summary>
    public WalkableTiles2D()
    {
    }
}

/// <summary>How <see cref="GroundBaker"/> looks for walls for the <see cref="WalkableGrid2D"/> or <see cref="WalkableGrid3D"/> of the same entity. Without it, it uses these defaults.</summary>
[Component]
public struct GridBake
{
    /// <summary>The physics layers that make walls.</summary>
    public uint Mask = CollisionLayers.Default;

    /// <summary>How wide those who walk there are, half of it: what is closer to a wall is a wall too. In pixels or metres.</summary>
    public float AgentRadius;

    /// <summary>In 3D: what hangs higher than this above the ground is not in the way.</summary>
    public float AgentHeight = 1.5f;

    /// <summary>In 3D: what is lower than this is stepped over.</summary>
    public float AgentMaxClimb = 0.25f;

    /// <summary>With the defaults.</summary>
    public GridBake()
    {
    }
}

/// <summary>
/// A way between two points of the ground that no mesh joins: a jump, a ladder, a ferry; what <see cref="NavigationLink2D"/> is for a node. Each end is on the nearest
/// polygon within <see cref="NavigationMap2D.LinkConnectionRadius"/>. It moves nothing: an agent has it in <see cref="PathAgent2D.Link"/> while it is to cross. Links join
/// meshes, not grids.
/// </summary>
/// <param name="start">The entry, in pixels from the entity.</param>
/// <param name="end">The exit, in pixels from the entity.</param>
[Component]
public struct PathLink2D(Vector2 start, Vector2 end)
{
    /// <summary>The entry, in pixels from the entity. It turns and scales with it.</summary>
    public Vector2 Start = start;

    /// <summary>The exit.</summary>
    public Vector2 End = end;

    /// <summary>False closes it.</summary>
    public bool Enabled = true;

    /// <summary>Also from the end to the start.</summary>
    public bool Bidirectional = true;

    /// <summary>The navigation layers it is on.</summary>
    public uint Layers = 1;

    /// <summary>Added to the cost of a path that takes it.</summary>
    public float EnterCost;

    /// <summary>Multiplies its length.</summary>
    public float TravelCost = 1f;

    internal int Slot; // in WalkableEntities2D, from 1

    /// <summary>One without length yet.</summary>
    public PathLink2D()
        : this(default, default)
    {
    }
}
