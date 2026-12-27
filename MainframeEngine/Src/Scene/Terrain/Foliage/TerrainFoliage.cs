using System.Numerics;

namespace MainframeEngine;

/// <summary>What draws the tiles of a <see cref="TerrainFoliage"/>.</summary>
internal interface IFoliageHost
{
    /// <summary>A tile has other plants, or none (<see cref="TerrainFoliage.Tile.Multimesh"/> is null): it is drawn anew or not at all.</summary>
    void OnTile(FoliageType type, TerrainFoliage.Tile tile);

    /// <summary>A tile is drawn up to <paramref name="cull"/> metres away, or not at all while its <see cref="TerrainFoliage.Tile.Drawn"/> is 0.</summary>
    void OnShown(TerrainFoliage.Tile tile, float cull);
}

/// <summary>
/// The foliage of a <see cref="TerrainGround"/> (G8a scatter, ADR 0157): the <see cref="TerrainData.FoliageTypes"/> as one
/// <see cref="MultiMesh"/> per (tile, type). A tile is a terrain chunk, or a part of one (<see cref="FoliageType.Subdivisions"/>).
/// </summary>
/// <remarks>
/// <para>Placement (<c>FoliagePlacement</c>) is deterministic; an edit of heights,
/// splat weights or water rebuilds only the tiles whose instances it can touch, and a change to the type list or a
/// type rebuilds that type.</para>
/// <para>Every frame each tile draws the first factor × count of its
/// instances, which are sorted by a uniform per-instance hash key, with the distance factor 1 up to <see cref="FoliageType.CullDistance"/> −
/// <see cref="FoliageType.ThinBand"/>, falling linearly to 0 at the cull distance, where the tile hides; the ground's
/// <see cref="TerrainGround.FoliageDensityScale"/> and <see cref="TerrainGround.FoliageDistanceScale"/> scale both at run time. That
/// allocates nothing and uploads nothing.</para>
/// <para>The tiles of a generated land (<see cref="TerrainData.GrowsNearby"/>) are placed on workers when the camera comes near, and let go when it leaves: a square kilometre of meadow has
/// millions of plants.</para>
/// </remarks>
public sealed class TerrainFoliage
{
    private const int PlacedAtOnce = 2;

    private readonly TerrainGround _ground;
    private IFoliageHost? _host;
    private TypeState[] _types = [];
    private FoliageType[]? _builtList;

    internal TerrainFoliage(TerrainGround ground) => _ground = ground;

    /// <summary>Foliage types built (the length of the terrain data's list when it was last built).</summary>
    public int TypeCount => _types.Length;

    /// <summary>Tiles per map side of type <paramref name="type"/>.</summary>
    public int GetTilesPerSide(int type) => _types[type].TilesPerSide;

    internal Tile GetTile(int type, int tx, int tz) => _types[type].Tiles[tz * _types[type].TilesPerSide + tx];

    /// <summary>Instances placed in tile (<paramref name="tx"/>, <paramref name="tz"/>) of type <paramref name="type"/> (drawn or not).</summary>
    public int GetTileInstanceCount(int type, int tx, int tz) => _types[type].Tiles[tz * _types[type].TilesPerSide + tx].Data.Count;

    /// <summary>How many times tile (<paramref name="tx"/>, <paramref name="tz"/>) of <paramref name="type"/> was built (tests).</summary>
    internal int GetTileBuilds(int type, int tx, int tz) => _types[type].Tiles[tz * _types[type].TilesPerSide + tx].Builds;

    /// <summary>Instances of every type placed over the whole map.</summary>
    public int TotalInstances
    {
        get
        {
            var total = 0;
            foreach (var state in _types)
                foreach (var tile in state.Tiles)
                    total += tile.Data.Count;
            return total;
        }
    }

    /// <summary>Instances of every type drawn after the last distance update.</summary>
    public int DrawnInstances
    {
        get
        {
            var total = 0;
            foreach (var state in _types)
                foreach (var tile in state.Tiles)
                    total += tile.Drawn;
            return total;
        }
    }

    /// <summary>
    /// Sets every tile's drawn prefix for a camera at <paramref name="localCamera"/> (terrain-local): the first
    /// factor × count instances (sorted by a uniform hash key, so the instances keyed below the factor); a tile with none
    /// hides. Allocation-free and O(1) per tile.
    /// </summary>
    internal void UpdateDistances(Vector3 localCamera)
    {
        // Runtime quality knobs (TerrainGround.FoliageDensityScale / FoliageDistanceScale): fewer of the same sorted
        // instances and a shorter cull distance, with no rebuild.
        var density = _ground.FoliageDensityScale;
        var reach = _ground.FoliageDistanceScale;
        foreach (var state in _types)
        {
            if (state.Type is not { } type)
                continue;
            var cull = type.CullDistance * reach;
            var band = MathF.Max(type.ThinBand * reach, 1e-3f);
            foreach (var tile in state.Tiles)
            {
                if (tile.Multimesh is not { } multimesh)
                    continue;
                var distance = Vector3.Distance(localCamera, tile.Center);
                var factor = Math.Clamp((cull - distance) / band, 0f, 1f) * density;
                var drawn = (int)(factor * tile.Data.Count + 0.5f); // the keys are uniform: ≈ the instances keyed below the factor
                tile.Drawn = drawn;
                if (drawn > 0)
                    multimesh.VisibleInstanceCount = drawn;
                _host?.OnShown(tile, cull);
            }
        }
    }

    /// <summary>With <see cref="TerrainData.GrowsNearby"/>: places the tiles that a camera at <paramref name="localCamera"/> is about to see, nearest first, and lets go of those far behind it.</summary>
    /// <param name="localCamera">Where it is on the terrain.</param>
    /// <param name="here">Places them at once and on this thread, for runs that must be the same every time.</param>
    internal void Grow(Vector3 localCamera, bool here)
    {
        if (!_ground.Data.GrowsNearby)
            return;
        var (busy, nearest) = (0, float.PositiveInfinity);
        var (next, nextState) = ((Tile?)null, (TypeState?)null);
        for (var i = 0; i < _types.Length; i++)
        {
            var state = _types[i];
            if (state.Type is not { } type)
                continue;
            var seen = type.CullDistance * _ground.FoliageDistanceScale + state.TileSize; // a tile more than is drawn: the way it comes in
            foreach (var tile in state.Tiles)
            {
                if (tile.IsPlacing)
                {
                    if (tile.TakePlaced() is not { } placed)
                    {
                        busy++;
                        continue;
                    }

                    Take(_ground.Data, type, state, tile, placed);
                }

                var distance = Vector3.Distance(localCamera, tile.Center);
                if (tile.Builds == 0)
                {
                    if (distance >= seen)
                        continue;
                    if (here)
                        Take(_ground.Data, type, state, tile, FoliagePlacement.BuildTile(_ground.Data, type, tile.TypeIndex, tile.X, tile.Z));
                    else if (distance < nearest)
                        (nearest, next, nextState) = (distance, tile, state);
                }
                else if (distance > seen + state.TileSize)
                {
                    tile.Builds = 0;
                    tile.Data = FoliageTileData.Empty;
                    tile.Drawn = 0;
                    if (tile.Multimesh is null)
                        continue;
                    tile.Multimesh = null;
                    _host?.OnTile(type, tile);
                }
            }
        }

        if (next is not null && busy < PlacedAtOnce)
            next.Place(_ground.Data, nextState!.Type!);
    }

    // ── Building ───────────────────────────────────────────────────────────────

    /// <summary>Has <paramref name="host"/> draw the tiles, also those that are built already.</summary>
    internal void ShowIn(IFoliageHost host)
    {
        _host = host;
        foreach (var state in _types)
            foreach (var tile in state.Tiles)
                if (tile.Multimesh is not null)
                    host.OnTile(state.Type!, tile);
    }

    /// <summary>Lets go of the tiles.</summary>
    internal void Clear()
    {
        FreeTiles();
        _host = null;
    }

    /// <summary>Builds everything again that is built.</summary>
    internal void RebuildAll()
    {
        for (var i = 0; i < _types.Length; i++)
            if (_types[i].Type is { } type)
                BuildType(_ground.Data, i, type);
    }

    /// <summary>Rebuilds the types whose list entry, settings or mesh changed (or all when the list changed).</summary>
    internal void Sync()
    {
        var data = _ground.Data;
        var list = data.FoliageTypes;
        if (!ReferenceEquals(list, _builtList) || list.Length != _types.Length)
        {
            FreeTiles();
            _builtList = list;
            _types = new TypeState[list.Length];
            for (var i = 0; i < list.Length; i++)
                _types[i] = new TypeState(list[i]);
        }

        for (var i = 0; i < _types.Length; i++)
        {
            var state = _types[i];
            var type = list[i];
            if (!ReferenceEquals(state.Type, type) || state.Stamp != Stamp(type))
                BuildType(data, i, type);
        }
    }

    // The type's settings and its mesh's content (a mesh edited in place moves the bounds).
    private static long Stamp(FoliageType? type) => type is null ? 0 : ((long)type.Version << 32) | (uint)(type.Mesh?.Version ?? 0);

    private void BuildType(TerrainData data, int index, FoliageType? type)
    {
        var state = _types[index];
        FreeTiles(state);
        state.Type = type;
        state.Stamp = Stamp(type);
        if (type is null)
        {
            state.Tiles = [];
            state.TilesPerSide = 0;
            return;
        }

        var n = FoliagePlacement.TilesPerSide(data, type);
        state.TilesPerSide = n;
        state.TileSize = FoliagePlacement.TileSize(data, type);
        state.Tiles = new Tile[n * n];
        for (var tz = 0; tz < n; tz++)
            for (var tx = 0; tx < n; tx++)
            {
                state.Tiles[tz * n + tx] = new Tile { TypeIndex = index, X = tx, Z = tz, Center = CenterOf(data, type, state.TileSize, tx, tz) };
                if (!data.GrowsNearby)
                    BuildTile(data, index, tx, tz);
            }
    }

    private void BuildTile(TerrainData data, int typeIndex, int tx, int tz)
    {
        var state = _types[typeIndex];
        var type = state.Type!;
        var tile = state.Tiles[tz * state.TilesPerSide + tx];
        if (data.GrowsNearby && tile.Builds == 0)
            return; // placed from what the data is then
        Take(data, type, state, tile, FoliagePlacement.BuildTile(data, type, typeIndex, tx, tz));
    }

    private static Vector3 CenterOf(TerrainData data, FoliageType type, float size, int tx, int tz)
    {
        var (min, max) = data.ChunkHeightRange(
            Math.Min(tx / Math.Max(1, type.Subdivisions), data.ChunksPerSide - 1),
            Math.Min(tz / Math.Max(1, type.Subdivisions), data.ChunksPerSide - 1));
        return new Vector3((tx + 0.5f) * size, 0.5f * (min + max), (tz + 0.5f) * size);
    }

    private void Take(TerrainData data, FoliageType type, TypeState state, Tile tile, FoliageTileData built)
    {
        tile.Data = built;
        tile.Builds++;
        var size = state.TileSize;
        tile.Center = CenterOf(data, type, size, tile.X, tile.Z);
        tile.Drawn = built.Count;
        if (built.Count == 0)
        {
            if (tile.Multimesh is null)
                return;
            tile.Multimesh = null;
        }
        else
        {
            tile.Origin = new Vector3(tile.X * size, 0f, tile.Z * size);
            var multimesh = tile.Multimesh ??= built.Plants ?? new MultiMesh();
            multimesh.Mesh = type.Mesh;
            multimesh.Transforms = built.Transforms;
            multimesh.CustomAabb = built.Bounds;
            multimesh.VisibleInstanceCount = built.Count;
        }

        _host?.OnTile(type, tile);
    }

    internal void OnChanged(in TerrainChange change)
    {
        if ((change.Layers & (TerrainLayers.Height | TerrainLayers.Surface | TerrainLayers.Water | TerrainLayers.Foliage | TerrainLayers.Holes)) == 0 ||
            change.Cells.Size.X <= 0 || change.Cells.Size.Y <= 0)
            return;
        var data = _ground.Data;

        // The touched area in metres, grown by a vertex (normals read neighbours).
        var cell = data.CellSize;
        var grow = data.VertexSpacing;
        var x0 = change.Cells.Position.X * cell - grow;
        var z0 = change.Cells.Position.Y * cell - grow;
        var x1 = change.Cells.End.X * cell + grow;
        var z1 = change.Cells.End.Y * cell + grow;
        for (var i = 0; i < _types.Length; i++)
        {
            var state = _types[i];
            if (state.Tiles.Length == 0)
                continue;

            // A tile holds points up to half a tile (fuzz) beyond its edges.
            var size = state.TileSize;
            var n = state.TilesPerSide;
            var tx0 = Math.Clamp((int)MathF.Floor((x0 - size * 0.5f) / size), 0, n - 1);
            var tz0 = Math.Clamp((int)MathF.Floor((z0 - size * 0.5f) / size), 0, n - 1);
            var tx1 = Math.Clamp((int)MathF.Floor((x1 + size * 0.5f) / size), 0, n - 1);
            var tz1 = Math.Clamp((int)MathF.Floor((z1 + size * 0.5f) / size), 0, n - 1);
            for (var tz = tz0; tz <= tz1; tz++)
                for (var tx = tx0; tx <= tx1; tx++)
                    BuildTile(data, i, tx, tz);
        }
    }

    private void FreeTiles()
    {
        foreach (var state in _types)
            FreeTiles(state);
        _types = [];
        _builtList = null;
    }

    private void FreeTiles(TypeState state)
    {
        foreach (var tile in state.Tiles)
        {
            tile.Abandon();
            if (tile.Multimesh is null)
                continue;
            tile.Multimesh = null;
            _host?.OnTile(state.Type!, tile);
        }

        state.Tiles = [];
    }

    private sealed class TypeState(FoliageType? type)
    {
        public FoliageType? Type = type;
        public long Stamp = long.MinValue;
        public int TilesPerSide;
        public float TileSize;
        public Tile[] Tiles = [];
    }

    /// <summary>The plants of one type on one piece of the ground.</summary>
    internal sealed class Tile : IThreadPoolWorkItem // and not a task, which would be made anew for each tile that the camera comes near
    {
        private const int Idle = 0, Placing = 1, Placed = 2;

        private (TerrainData Data, FoliageType Type) _from;
        private FoliageTileData? _placed; // null when placing failed
        private Exception? _error;
        private int _state;

        public FoliageTileData Data = FoliageTileData.Empty;

        /// <summary>The plants from <see cref="Origin"/>; null without any.</summary>
        public MultiMesh? Multimesh;

        /// <summary>What grows there, as its host was last told.</summary>
        public FoliageType? Type;

        public Vector3 Origin;
        public Vector3 Center;
        public int TypeIndex;
        public int X;
        public int Z;
        public int Drawn;
        public int Builds;

        /// <summary>The entity that draws it.</summary>
        public Ecs.Entity Entity;

        /// <summary>A worker places its plants, or has done so and <see cref="TakePlaced"/> has not been asked for them.</summary>
        public bool IsPlacing => Volatile.Read(ref _state) != Idle;

        /// <summary>Has a worker place its plants.</summary>
        public void Place(TerrainData data, FoliageType type)
        {
            (_from, _placed, _error) = ((data, type), null, null);
            Volatile.Write(ref _state, Placing);
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }

        /// <summary>What the worker has placed, once; null while it still works.</summary>
        public FoliageTileData? TakePlaced()
        {
            if (Volatile.Read(ref _state) != Placed)
                return null;
            _state = Idle;
            if (_error is { } error)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error);
            var placed = _placed;
            (_from, _placed) = (default, null);
            return placed;
        }

        /// <summary>Nobody will ask for what is being placed.</summary>
        public void Abandon()
        {
            if (Interlocked.Exchange(ref _state, Idle) == Placed)
                _placed?.Drop();
        }

        void IThreadPoolWorkItem.Execute()
        {
            try
            {
                var (data, type) = _from;
                _placed = FoliagePlacement.BuildTile(data, type, TypeIndex, X, Z);
                _placed.MakePlants(type);
            }
            catch (Exception e)
            {
                _error = e; // thrown where it is asked for
            }

            if (Interlocked.CompareExchange(ref _state, Placed, Placing) != Placing)
                _placed?.Drop();
        }
    }
}
