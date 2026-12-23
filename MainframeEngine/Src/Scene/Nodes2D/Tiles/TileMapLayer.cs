using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// One layer of a tile map (Godot 4.3's <c>TileMapLayer</c>; there is no multi-layer <c>TileMap</c> node), a <see cref="TileMap"/> as a node: cells that
/// show tiles of a <see cref="TileSet"/>, stored, drawn and collided in square chunks of
/// <see cref="RenderingQuadrantSize"/> cells. Chunks draw through the canvas batcher as sub-items of the layer (one
/// batch per atlas when nothing else interleaves), only rebuild when one of their cells changes, and get one static
/// Box2D body per physics layer. With <see cref="CanvasItem.YSortEnabled"/> every chunk row is its own sub-item, sorted
/// with the layer's children. Cells are saved as one base64 line per chunk (<see cref="TileMapData"/>).
/// </summary>
/// <remarks>
/// Layers are ordinary canvas items: z index, modulate, material, visibility and y-sort come from
/// <see cref="CanvasItem"/>, and several layers are siblings. Painting allocates only when a chunk is created or a
/// draw list grows; an unchanged layer costs a bounds test per chunk per frame. See docs/2d/tile-maps.md.
/// </remarks>
[EditorIcon("grid-pattern", Family = EditorIconFamily.Space2D)]
public class TileMapLayer : Node2D
{
    private readonly TileMap _map;
    private bool _enabled = true;
    private bool _collisionEnabled = true;
    private DebugVisibilityMode _collisionVisibility;
    private TileBodies2D? _bodies;

    public TileMapLayer()
    {
        _map = new TileMap { Node = this };
        _map.Changed += () => Changed?.Invoke();
        SubItems = _map.SubItems;
    }

    /// <summary>Draws the layer and creates its bodies (Godot's <c>enabled</c>).</summary>
    [Export]
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;
            _enabled = value;
            SubItems = value ? _map.SubItems : null;
            QueueRedraw();
            RefreshBodies();
        }
    }

    /// <summary>The tiles the cells refer to.</summary>
    [Export]
    public TileSet? TileSet
    {
        get => _map.TileSet;
        set => _map.TileSet = value;
    }

    /// <summary>Added to every cell's y-sort position (pixels), when the layer is y-sorted.</summary>
    [Export]
    public int YSortOrigin
    {
        get => _map.YSortOrigin;
        set => _map.YSortOrigin = value;
    }

    /// <summary>Draws each row from right to left (Godot's <c>x_draw_order_reversed</c>).</summary>
    [Export]
    public bool XDrawOrderReversed
    {
        get => _map.XDrawOrderReversed;
        set => _map.XDrawOrderReversed = value;
    }

    /// <summary>The chunk edge in cells: drawing, culling and bodies are per chunk (Godot's rendering quadrant size).</summary>
    [Export(Range = "1,64,1")]
    public int RenderingQuadrantSize
    {
        get => _map.RenderingQuadrantSize;
        set => _map.RenderingQuadrantSize = value;
    }

    /// <summary>Creates static bodies for the tiles' collision polygons.</summary>
    [Export]
    public bool CollisionEnabled
    {
        get => _collisionEnabled;
        set
        {
            if (_collisionEnabled == value)
                return;
            _collisionEnabled = value;
            RefreshBodies();
        }
    }

    /// <summary>When the tiles' collision shapes are drawn (Godot's <c>collision_visibility_mode</c>).</summary>
    [Export]
    public DebugVisibilityMode CollisionVisibilityMode
    {
        get => _collisionVisibility;
        set => _collisionVisibility = value;
    }

    /// <inheritdoc cref="TileMap.TileMapData"/>
    [Export(Storage = true)]
    internal string[] TileMapData
    {
        get => _map.TileMapData;
        set => _map.TileMapData = value;
    }

    /// <summary>Raised when cells, properties or the tile set change (Godot's <c>changed</c>).</summary>
    [Signal]
    public event Action? Changed;

    /// <summary>The cells.</summary>
    internal TileMap Map => _map;

    /// <inheritdoc cref="TileMap.UsedCellCount"/>
    public int UsedCellCount => _map.UsedCellCount;

    /// <inheritdoc cref="TileMap.ChunkCount"/>
    public int ChunkCount => _map.ChunkCount;

    /// <inheritdoc cref="TileMap.TileSize"/>
    public Vector2I TileSize => _map.TileSize;

    internal IReadOnlyList<TileChunk> Chunks => _map.Chunks;

    // ── Cells ─────────────────────────────────────────────────────────────────────────────────────────────────

    /// <inheritdoc cref="TileMap.SetCell"/>
    public void SetCell(Vector2I coords, int sourceId = -1, Vector2I? atlasCoords = null, int alternative = 0) => _map.SetCell(coords, sourceId, atlasCoords, alternative);

    /// <inheritdoc cref="TileMap.EraseCell"/>
    public void EraseCell(Vector2I coords) => _map.EraseCell(coords);

    /// <inheritdoc cref="TileMap.GetCell"/>
    public TileCell GetCell(Vector2I coords) => _map.GetCell(coords);

    /// <inheritdoc cref="TileMap.SetCellData"/>
    public void SetCellData(Vector2I coords, TileCell cell) => _map.SetCellData(coords, cell);

    /// <inheritdoc cref="TileMap.Clear"/>
    public void Clear() => _map.Clear();

    /// <inheritdoc cref="TileMap.GetCellSourceId"/>
    public int GetCellSourceId(Vector2I coords) => _map.GetCellSourceId(coords);

    /// <inheritdoc cref="TileMap.GetCellAtlasCoords"/>
    public Vector2I GetCellAtlasCoords(Vector2I coords) => _map.GetCellAtlasCoords(coords);

    /// <inheritdoc cref="TileMap.GetCellAlternativeTile"/>
    public int GetCellAlternativeTile(Vector2I coords) => _map.GetCellAlternativeTile(coords);

    /// <inheritdoc cref="TileMap.GetCellTileData"/>
    public TileData? GetCellTileData(Vector2I coords) => _map.GetCellTileData(coords);

    /// <inheritdoc cref="TileMap.IsCellFlippedH"/>
    public bool IsCellFlippedH(Vector2I coords) => _map.IsCellFlippedH(coords);

    /// <inheritdoc cref="TileMap.IsCellFlippedV"/>
    public bool IsCellFlippedV(Vector2I coords) => _map.IsCellFlippedV(coords);

    /// <inheritdoc cref="TileMap.IsCellTransposed"/>
    public bool IsCellTransposed(Vector2I coords) => _map.IsCellTransposed(coords);

    /// <inheritdoc cref="TileMap.GetUsedCells"/>
    public int GetUsedCells(List<Vector2I> results) => _map.GetUsedCells(results);

    /// <inheritdoc cref="TileMap.GetUsedCellsById"/>
    public int GetUsedCellsById(List<Vector2I> results, int sourceId = -1, Vector2I? atlasCoords = null, int alternative = -1) => _map.GetUsedCellsById(results, sourceId, atlasCoords, alternative);

    /// <inheritdoc cref="TileMap.GetUsedRect"/>
    public Rect2I GetUsedRect() => _map.GetUsedRect();

    // ── Coordinates ───────────────────────────────────────────────────────────────────────────────────────────

    /// <inheritdoc cref="TileMap.LocalToMap"/>
    public Vector2I LocalToMap(Vector2 localPosition) => _map.LocalToMap(localPosition);

    /// <inheritdoc cref="TileMap.MapToLocal"/>
    public Vector2 MapToLocal(Vector2I mapPosition) => _map.MapToLocal(mapPosition);

    /// <inheritdoc cref="TileMap.GetNeighborCell"/>
    public static Vector2I GetNeighborCell(Vector2I coords, TileCellNeighbor neighbor) => TileMap.GetNeighborCell(coords, neighbor);

    /// <summary>
    /// The cell a collision at <paramref name="globalPosition"/> with surface <paramref name="normal"/> (pointing away
    /// from the tile) hit: the point is pushed half a pixel into the surface, Godot's usual idiom. False when that cell
    /// is empty.
    /// </summary>
    public bool GetCoordsForCollision(Vector2 globalPosition, Vector2 normal, out Vector2I coords)
    {
        var n = normal.LengthSquared() > 1e-12f ? Vector2.Normalize(normal) : Vector2.Zero;
        coords = LocalToMap(ToLocal(globalPosition - n * 0.5f));
        return !GetCell(coords).IsEmpty;
    }

    /// <summary>Applies pending chunk rebuilds now, drawing and bodies (Godot's <c>update_internals</c>).</summary>
    public void UpdateInternals()
    {
        _map.RebuildPendingChunks();
        _bodies?.FlushNow();
    }

    /// <summary>Rebuilds the draw lists of the chunks whose cells changed (the layer's own list stays empty).</summary>
    private protected override void DrawBuiltin() => _map.RebuildPendingChunks();

    // ── The map's changes ─────────────────────────────────────────────────────────────────────────────────────

    internal void OnChunkDirty(TileChunk chunk, bool physics)
    {
        if (physics)
            _bodies?.MarkChunkDirty(chunk);
        QueueRedraw();
    }

    internal void OnChunkRemoved(TileChunk chunk)
    {
        _bodies?.RemoveChunk(chunk);
        QueueRedraw();
    }

    internal void OnTilesChanged() => RefreshBodies();

    // ── Tree ──────────────────────────────────────────────────────────────────────────────────────────────────

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        TrackGlobalTransformChanges(true);
        RefreshBodies();
    }

    protected override void OnExitTree()
    {
        _bodies?.Dispose();
        _bodies = null;
        TrackGlobalTransformChanges(false);
        base.OnExitTree();
    }

    private protected override void OnGlobalTransformInvalidated() => _bodies?.MarkTransformDirty();

    private protected override void OnYSortEnabledChanged() => _map.YSortEnabled = YSortEnabled;

    // Bodies exist while the layer is in the tree with collision enabled and a tile set with physics layers (a purely
    // visual layer never creates a physics space).
    private void RefreshBodies()
    {
        if (!IsInsideTree)
            return;
        var wanted = _enabled && _collisionEnabled && TileSet is { PhysicsLayers.Count: > 0 };
        if (wanted && _bodies is null)
        {
            _bodies = PhysicsServer2D.For(Tree!).AddTileLayer(this);
            foreach (var chunk in _map.Chunks)
                _bodies.MarkChunkDirty(chunk);
        }
        else if (!wanted && _bodies is not null)
        {
            _bodies.Dispose();
            _bodies = null;
        }
    }

    internal TileBodies2D? Bodies => _bodies;
}
