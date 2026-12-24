using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Io;
using DotRecast.Recast;
using DotRecast.Recast.Geom;

namespace MainframeEngine;

/// <summary>
/// Makes a <see cref="NavigationMesh"/> out of triangles with Recast (DotRecast, ADR 0264; the only code besides <see cref="DetourMesh3D"/> that calls it), for
/// <see cref="GroundBaker"/>. The triangles are in the space of the ground, counter-clockwise from outside, as the engine winds them: Recast reads upward normals as
/// floor. They are voxelised, split into regions, traced and made polygons with the settings of the mesh, and written as one Detour tile. It allocates.
/// </summary>
internal static class RecastBaker
{
    private const string Prefix = "dtmd1:";

    /// <summary>The mesh over what is in <paramref name="soup"/>; with a <see cref="NavigationMesh.TileSize"/>, of the square of that size around its zero.</summary>
    public static bool Build(NavigationMesh mesh, TriangleSoup soup, out Vector3[] vertices, out int[][] polygons, out string detourData, out string? error)
    {
        (vertices, polygons, detourData) = ([], [], "");
        return Read(mesh, soup, out var geom, out error) && Build(mesh, geom!, Vector2.Zero, out vertices, out polygons, out detourData, out error);
    }

    /// <summary>What tiles are baked from; it may be read by many threads.</summary>
    public static bool Read(NavigationMesh mesh, TriangleSoup soup, out RcSampleInputGeomProvider? read, out string? error)
    {
        read = null;
        error = null;
        if (soup.TriangleCount == 0)
        {
            error = "there is no source geometry (meshes or static collision)";
            return false;
        }

        var geom = new RcSampleInputGeomProvider(soup.Vertices.ToArray(), soup.Indices.ToArray());
        // Recast rasterises surfaces only: the air inside a closed shape would be walkable floor. Each solid primitive's
        // footprint is marked unwalkable from its bottom to just below its lowest top (its top and a ramp stay walkable).
        foreach (var (footprint, bottom, top) in soup.Solids)
            if (top - mesh.CellHeight > bottom - mesh.CellHeight)
                geom.AddConvexVolume(footprint, bottom - mesh.CellHeight, top - mesh.CellHeight, new RcAreaModification(0));
        read = geom;
        return true;
    }

    /// <summary>One mesh; its vertices are relative to <paramref name="middle"/>, which is that of its tile.</summary>
    public static bool Build(NavigationMesh mesh, RcSampleInputGeomProvider geom, Vector2 middle, out Vector3[] vertices, out int[][] polygons, out string detourData, out string? error)
    {
        vertices = [];
        polygons = [];
        detourData = "";
        var nvp = Math.Clamp(mesh.VerticesPerPolygon, 3, 6);
        var tiled = mesh.TileSize > 0f;
        var across = tiled ? (int)MathF.Round(mesh.TileSize / mesh.CellSize) : 0;
        if (tiled && (across < 1 || MathF.Abs(across * mesh.CellSize - mesh.TileSize) > 1e-3f))
        {
            error = $"a tile of {mesh.TileSize} m is not a whole number of cells of {mesh.CellSize} m";
            return false;
        }

        var partition = mesh.SamplePartitionType switch
        {
            NavigationMeshPartition.Monotone => RcPartition.MONOTONE,
            NavigationMeshPartition.Layers => RcPartition.LAYERS,
            _ => RcPartition.WATERSHED,
        };
        var area = mesh.CellSize * mesh.CellSize;
        var (least, merged) = ((int)mesh.RegionMinSize, (int)mesh.RegionMergeSize);
        var config = new RcConfig(tiled, across, across, tiled ? RcConfig.CalcBorder(mesh.AgentRadius, mesh.CellSize) : 0, partition, mesh.CellSize, mesh.CellHeight, mesh.AgentMaxSlope, mesh.AgentHeight,
            mesh.AgentRadius, mesh.AgentMaxClimb, least * least * area, merged * merged * area, mesh.EdgeMaxLength,
            mesh.EdgeMaxError, nvp, mesh.DetailSampleDistance, mesh.DetailSampleMaxError, mesh.FilterLowHangingObstacles,
            mesh.FilterLedgeSpans, mesh.FilterWalkableLowHeightSpans, new RcAreaModification(0x3f), true);
        var min = geom.GetMeshBoundsMin();
        var max = geom.GetMeshBoundsMax();
        var filter = mesh.FilterBakingAabb;
        if (filter.Size.X > 0f && filter.Size.Y > 0f && filter.Size.Z > 0f)
        {
            min = RcVec3f.Max(min, new RcVec3f(filter.Min.X, filter.Min.Y, filter.Min.Z));
            max = RcVec3f.Min(max, new RcVec3f(filter.Max.X, filter.Max.Y, filter.Max.Z));
            if (min.X >= max.X || min.Y >= max.Y || min.Z >= max.Z)
            {
                error = "the baking AABB holds no geometry";
                return false;
            }
        }

        if (tiled)
        {
            // The square, whatever is in it, and heights on one lattice, so that neighbours that were baked apart fit.
            var half = mesh.TileSize / 2f;
            min = new RcVec3f(middle.X - half, MathF.Floor(min.Y / mesh.CellHeight) * mesh.CellHeight, middle.Y - half);
            max = new RcVec3f(middle.X + half, max.Y, middle.Y + half);
        }

        RcBuilderResult result;
        try
        {
            result = new RcBuilder().Build(geom, new RcBuilderConfig(config, min, max, 0, 0), false);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
        {
            error = $"Recast failed: {e.Message}";
            return false;
        }

        var poly = result.Mesh;
        var detail = result.MeshDetail;
        if (poly is null || poly.npolys == 0)
        {
            error = "nothing is walkable for these agent settings";
            return false;
        }

        poly.bmin -= new RcVec3f(middle.X, 0f, middle.Y);
        poly.bmax -= new RcVec3f(middle.X, 0f, middle.Y);
        if (detail is not null)
        {
            for (var i = 0; i < detail.nverts; i++)
                (detail.verts[i * 3], detail.verts[i * 3 + 2]) = (detail.verts[i * 3] - middle.X, detail.verts[i * 3 + 2] - middle.Y);
        }

        // Godot's API view: vertices in metres and each polygon's vertex list.
        vertices = new Vector3[poly.nverts];
        for (var i = 0; i < poly.nverts; i++)
            vertices[i] = new Vector3(poly.bmin.X + poly.verts[i * 3] * poly.cs, poly.bmin.Y + poly.verts[i * 3 + 1] * poly.ch,
                poly.bmin.Z + poly.verts[i * 3 + 2] * poly.cs);
        polygons = new int[poly.npolys][];
        for (var p = 0; p < poly.npolys; p++)
        {
            var count = 0;
            while (count < poly.nvp && poly.polys[p * 2 * poly.nvp + count] != RcRecast.RC_MESH_NULL_IDX)
                count++;
            var indices = new int[count];
            for (var k = 0; k < count; k++)
                indices[k] = poly.polys[p * 2 * poly.nvp + k];
            polygons[p] = indices;
            poly.flags[p] = 1;
        }

        var parameters = new DtNavMeshCreateParams
        {
            verts = poly.verts,
            vertCount = poly.nverts,
            polys = poly.polys,
            polyAreas = poly.areas,
            polyFlags = poly.flags,
            polyCount = poly.npolys,
            nvp = poly.nvp,
            detailMeshes = detail?.meshes,
            detailVerts = detail?.verts,
            detailVertsCount = detail?.nverts ?? 0,
            detailTris = detail?.tris,
            detailTriCount = detail?.ntris ?? 0,
            walkableHeight = mesh.AgentHeight,
            walkableRadius = mesh.AgentRadius,
            walkableClimb = mesh.AgentMaxClimb,
            bmin = poly.bmin,
            bmax = poly.bmax,
            cs = config.Cs,
            ch = config.Ch,
            buildBvTree = true,
        };
        var data = DtNavMeshBuilder.CreateNavMeshData(parameters);
        if (data is null)
        {
            error = "Detour could not build the tile (too many vertices for one tile?)";
            return false;
        }

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            new DtMeshDataWriter().Write(writer, data, RcByteOrder.LITTLE_ENDIAN, true);
        detourData = Prefix + Convert.ToBase64String(stream.ToArray());
        error = null;
        return true;
    }

    /// <summary>Reads <see cref="NavigationMesh.DetourData"/> back into a Detour tile (null when empty or corrupt).</summary>
    public static DtMeshData? Read(string detourData, int maxVertsPerPoly, out string? error)
    {
        error = null;
        if (detourData.Length == 0)
            return null;
        if (!detourData.StartsWith(Prefix, StringComparison.Ordinal))
        {
            error = "the Detour data has no dtmd1: prefix";
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(detourData[Prefix.Length..]);
            var buffer = new RcByteBuffer(bytes);
            buffer.Order(RcByteOrder.LITTLE_ENDIAN);
            return new DtMeshDataReader().Read(buffer, maxVertsPerPoly);
        }
        catch (Exception e) when (e is FormatException or IOException or IndexOutOfRangeException or ArgumentException)
        {
            error = $"the Detour data is corrupt ({e.Message})";
            return null;
        }
    }
}
