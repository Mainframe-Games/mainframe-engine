using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// A reusable path result of <see cref="NavigationMap2D.QueryPath"/>: the points (pixels), the node each point belongs to
/// (<see cref="Owners"/>: the grid or navigation region, or a <see cref="NavigationLink2D"/>) and, on grid regions, the
/// cell behind each point. Its buffers grow when a longer path arrives and never shrink, so a query that reuses it allocates
/// nothing in steady state.
/// </summary>
public sealed class NavigationPath2D
{
    private Vector2[] _points;
    private Vector2I[] _cells;
    private Vector2I[] _rawCells; // the search's full cell path, before post-processing
    private MapPart?[] _parts;
    private Node?[] _owners;
    private Entity[] _entities;
    private int _count;

    public NavigationPath2D(int capacity = 64)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        capacity = Math.Max(2, capacity);
        _points = new Vector2[capacity];
        _cells = new Vector2I[capacity];
        _rawCells = new Vector2I[capacity];
        _parts = new MapPart?[capacity];
        _owners = new Node?[capacity];
        _entities = new Entity[capacity];
    }

    /// <summary>The path's points, from the start to the end.</summary>
    public ReadOnlySpan<Vector2> Points => _points.AsSpan(0, _count);

    /// <summary>The cells behind <see cref="Points"/> (one per point) on grid regions.</summary>
    public ReadOnlySpan<Vector2I> Cells => _cells.AsSpan(0, _count);

    /// <summary>
    /// The node behind each point: the <see cref="NavigationGrid2D"/> or <see cref="NavigationRegion2D"/> it lies on, or
    /// the <see cref="NavigationLink2D"/> whose entry or exit it is (G3.9).
    /// </summary>
    public ReadOnlySpan<Node?> Owners => _owners.AsSpan(0, _count);

    /// <summary>
    /// The entity behind each point, <see cref="Entity.Null"/> where it is a node: the one with the <see cref="WalkableGrid2D"/> or <see cref="WalkableArea2D"/> (in 3D their
    /// counterparts) it lies on, or with the <see cref="PathLink2D"/> whose entry or exit it is.
    /// </summary>
    public ReadOnlySpan<Entity> OwnerEntities => _entities.AsSpan(0, _count);

    public int Count => _count;

    /// <summary>The query's outcome (<see cref="GridPathStatus.NotFound"/> before the first query).</summary>
    public GridPathStatus Status { get; internal set; } = GridPathStatus.NotFound;

    /// <summary>The grid region the path runs on (null on navigation meshes, or when there was none).</summary>
    public NavigationGrid2D? Region { get; internal set; }

    /// <summary>The map iteration the path was computed against.</summary>
    public uint MapIteration { get; internal set; }

    public void Clear()
    {
        ClearOwners();
        _count = 0;
        Status = GridPathStatus.NotFound;
        Region = null;
    }

    internal Span<Vector2I> RawCells => _rawCells;

    internal int Capacity => _points.Length;

    internal void EnsureCapacity(int count)
    {
        if (count <= _points.Length)
            return;
        var size = Math.Max(count, _points.Length * 2);
        Array.Resize(ref _points, size);
        Array.Resize(ref _cells, size);
        Array.Resize(ref _parts, size);
        Array.Resize(ref _owners, size);
        Array.Resize(ref _entities, size);
        _rawCells = new Vector2I[size];
    }

    internal void SetCount(int count) => _count = count;

    /// <summary>The last part of a query: names the node or the entity of each part in <see cref="PartBuffer"/>.</summary>
    internal void NameOwners()
    {
        for (var i = 0; i < _count; i++)
            (_owners[i], _entities[i]) = (_parts[i]?.Node, _parts[i]?.Entity ?? Entity.Null);
    }

    /// <summary>The entity whose link the path crosses on its way to point <paramref name="index"/>; <see cref="Entity.Null"/> when it does not, or when it is a node's.</summary>
    internal Entity LinkTo(int index) => index > 0 && index < _count && _parts[index] is MapLink2D link && ReferenceEquals(_parts[index - 1], link) ? link.Entity : Entity.Null;

    private void ClearOwners()
    {
        Array.Clear(_parts, 0, _count);
        Array.Clear(_owners, 0, _count);
        Array.Clear(_entities, 0, _count);
    }

    /// <summary>G3.10: this path becomes a copy of <paramref name="other"/> (an async request's delivery; grows, never allocates once warm).</summary>
    internal void CopyFrom(NavigationPath2D other)
    {
        ClearOwners();
        EnsureCapacity(other._count);
        other._points.AsSpan(0, other._count).CopyTo(_points);
        other._cells.AsSpan(0, other._count).CopyTo(_cells);
        other._parts.AsSpan(0, other._count).CopyTo(_parts);
        other._owners.AsSpan(0, other._count).CopyTo(_owners);
        other._entities.AsSpan(0, other._count).CopyTo(_entities);
        _count = other._count;
        Status = other.Status;
        Region = other.Region;
        MapIteration = other.MapIteration;
    }

    internal Span<Vector2> PointBuffer => _points;

    internal Span<Vector2I> CellBuffer => _cells;

    internal Span<MapPart?> PartBuffer => _parts;
}
