using System.Numerics;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="NavigationMesh"/>es with a <see cref="NavigationMesh.TileSize"/> that make one ground: tiles of one <c>DtNavMesh</c>, which joins the edges that neighbours have on their
/// common border. Tiles come and go in the map's sync. The tile of a mesh is around its entity; it is moved there when it is loaded, as Detour has one space for all.
/// </summary>
/// <param name="kind">What its tiles have in common.</param>
/// <param name="cell">The cell whose middle is the zero of that space: near the first tile, so that numbers are small.</param>
internal sealed class DetourTiles3D(DetourTiles3D.Kind kind, WorldCell cell) : DetourMesh3D
{
    private const int MaxTiles = 4096;
    private const float Tolerance = 0.02f; // metres off the lattice of tiles
    private readonly Dictionary<int, MapMesh3D> _owners = []; // by the index of the tile
    private Vector2 _corner; // of tile (0, 0)

    /// <param name="TileSize">In metres.</param>
    /// <param name="Layers">Navigation layers.</param>
    /// <param name="VerticesPerPolygon">Detour has one number for all tiles.</param>
    public readonly record struct Kind(float TileSize, uint Layers, int VerticesPerPolygon);

    public WorldCell Cell => cell;

    public int Count => _owners.Count;

    /// <summary>Adds the tile of a mesh whose entity is at <paramref name="place"/>, metres from the middle of <see cref="Cell"/>. Returns 0 and why when it cannot.</summary>
    public long Add(MapMesh3D owner, NavigationMesh mesh, in Transform3D place, out string? error)
    {
        var at = place.Origin;
        if (Vector3.Distance(place.Basis.X, Vector3.UnitX) + Vector3.Distance(place.Basis.Z, Vector3.UnitZ) + Vector3.Distance(place.Basis.Y, Vector3.UnitY) > 1e-3f)
        {
            error = "a tile cannot turn or scale";
            return 0;
        }

        if (mesh.TakeTile(out error) is not { } data)
            return 0;
        var corner = new Vector2(at.X, at.Z) - new Vector2(kind.TileSize / 2f);
        if (Mesh is null)
        {
            _corner = corner;
            var parameters = new DtNavMeshParams { orig = new RcVec3f(corner.X, 0f, corner.Y), tileWidth = kind.TileSize, tileHeight = kind.TileSize, maxTiles = MaxTiles, maxPolys = 1 << 16 };
            var nav = new DtNavMesh();
            if (nav.Init(parameters, kind.VerticesPerPolygon).Failed())
            {
                error = "Detour could not make ground of tiles";
                return 0;
            }

            Layers = kind.Layers;
            Use(nav, mesh);
        }

        var (x, z) = ((corner.X - _corner.X) / kind.TileSize, (corner.Y - _corner.Y) / kind.TileSize);
        var (tileX, tileZ) = (MathF.Round(x), MathF.Round(z));
        if (MathF.Max(MathF.Abs(x - tileX), MathF.Abs(z - tileZ)) * kind.TileSize > Tolerance)
        {
            error = $"it is not a whole number of tiles of {kind.TileSize} m away from the others";
            return 0;
        }

        // Exactly on the lattice, so that the borders of neighbours are the same numbers.
        var by = new Vector3(_corner.X + (tileX + 0.5f) * kind.TileSize, at.Y, _corner.Y + (tileZ + 0.5f) * kind.TileSize);
        Move(data.verts, by);
        Move(data.detailVerts, by);
        (data.header.x, data.header.y) = ((int)tileX, (int)tileZ);
        data.header.bmin = ToRc(FromRc(data.header.bmin) + by);
        data.header.bmax = ToRc(FromRc(data.header.bmax) + by);
        if (Mesh!.AddTile(data, 0, 0, out var tile).Failed())
        {
            error = _owners.Count >= MaxTiles ? $"there are {MaxTiles} tiles already" : "there is another tile in its place";
            return 0;
        }

        _owners.Add(Mesh.GetTileByRef(tile).index, owner);
        return tile;
    }

    /// <summary>Takes a tile away again.</summary>
    public void Remove(long tile)
    {
        _owners.Remove(Mesh!.GetTileByRef(tile).index);
        Mesh.RemoveTile(tile);
    }

    protected override MapPart? OwnerOf(long poly)
    {
        Mesh!.GetTileAndPolyByRefUnsafe(poly, out var tile, out _);
        return _owners.GetValueOrDefault(tile.index);
    }

    // The target is where nothing is loaded: the last ground on the straight line to it will do, and there is a better path when more has come.
    protected override long FindTowards(DtNavMeshQuery query, RcVec3f target, RcVec3f from, IDtQueryFilter filter, out RcVec3f point)
    {
        point = target;
        if (IsTileAt(target))
            return 0; // there is ground, but none to stand on
        var (start, end) = (FromRc(from), FromRc(target));
        var length = new Vector2(end.X - start.X, end.Z - start.Z).Length();
        var steps = (int)MathF.Min(length / (kind.TileSize / 4f), 4096f);
        var around = new RcVec3f(kind.TileSize / 4f, 1000f, kind.TileSize / 4f);
        for (var i = steps - 1; i > 0; i--)
        {
            var at = ToRc(Vector3.Lerp(start, end, (float)i / steps));
            if (IsTileAt(at) && query.FindNearestPoly(at, around, filter, out var poly, out point, out _).Succeeded() && poly != 0)
                return poly;
        }

        point = target;
        return 0;
    }

    private bool IsTileAt(RcVec3f point)
    {
        Mesh!.CalcTileLoc(point, out var x, out var z);
        return Mesh.GetTileRefAt(x, z, 0) != 0;
    }

    private static void Move(float[]? points, Vector3 by)
    {
        for (var i = 0; i + 2 < (points?.Length ?? 0); i += 3)
            (points![i], points[i + 1], points[i + 2]) = (points[i] + by.X, points[i + 1] + by.Y, points[i + 2] + by.Z);
    }
}
