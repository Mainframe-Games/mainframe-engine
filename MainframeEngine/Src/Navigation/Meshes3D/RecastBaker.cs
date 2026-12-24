using System.Numerics;
using DotRecast.Core;
using DotRecast.Core.Numerics;
using DotRecast.Detour;
using DotRecast.Detour.Io;
using DotRecast.Recast;
using DotRecast.Recast.Geom;

namespace MainframeEngine;

/// <summary>
/// G3.12: bakes a <see cref="NavigationMesh"/> for a <see cref="NavigationRegion3D"/> with Recast (DotRecast, ADR 0264; the
/// only code besides <see cref="DetourMesh3D"/> that calls it). The source geometry — <see cref="MeshInstance3D"/>
/// surfaces and <see cref="StaticBody3D"/> collision shapes (boxes, spheres, capsules, cylinders, convex hulls, concave
/// faces, height maps) as the mesh's settings choose — is collected as one triangle soup in the region's local space
/// (counter-clockwise from outside, as the engine winds them: Recast reads upward normals as floor), then voxelised, split
/// into regions, traced and polygonised with the mesh's settings, and written as one Detour tile. Main thread; allocates.
/// </summary>
internal static class RecastBaker
{
    private const string Prefix = "dtmd1:";

    public static bool Bake(NavigationRegion3D region, NavigationMesh mesh, out Vector3[] vertices, out int[][] polygons,
        out string detourData, out string? error)
    {
        var soup = new TriangleSoup();
        Parse(region, mesh, soup);
        return Build(mesh, soup, out vertices, out polygons, out detourData, out error);
    }

    /// <summary>The mesh over what is in <paramref name="soup"/>.</summary>
    public static bool Build(NavigationMesh mesh, TriangleSoup soup, out Vector3[] vertices, out int[][] polygons, out string detourData, out string? error)
    {
        vertices = [];
        polygons = [];
        detourData = "";
        if (soup.TriangleCount == 0)
        {
            error = "there is no source geometry (meshes or static collision)";
            return false;
        }

        var nvp = Math.Clamp(mesh.VerticesPerPolygon, 3, 6);
        var geom = new RcSampleInputGeomProvider(soup.Vertices.ToArray(), soup.Indices.ToArray());
        // Recast rasterises surfaces only: the air inside a closed shape would be walkable floor. Each solid primitive's
        // footprint is marked unwalkable from its bottom to just below its lowest top (its top and a ramp stay walkable).
        foreach (var (footprint, bottom, top) in soup.Solids)
            if (top - mesh.CellHeight > bottom - mesh.CellHeight)
                geom.AddConvexVolume(footprint, bottom - mesh.CellHeight, top - mesh.CellHeight, new RcAreaModification(0));
        var partition = mesh.SamplePartitionType switch
        {
            NavigationMeshPartition.Monotone => RcPartition.MONOTONE,
            NavigationMeshPartition.Layers => RcPartition.LAYERS,
            _ => RcPartition.WATERSHED,
        };
        var config = new RcConfig(partition, mesh.CellSize, mesh.CellHeight, mesh.AgentMaxSlope, mesh.AgentHeight,
            mesh.AgentRadius, mesh.AgentMaxClimb, (int)mesh.RegionMinSize, (int)mesh.RegionMergeSize, mesh.EdgeMaxLength,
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

        RcBuilderResult result;
        try
        {
            result = new RcBuilder().Build(geom, new RcBuilderConfig(config, min, max), false);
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

    private static void Parse(NavigationRegion3D region, NavigationMesh mesh, TriangleSoup soup)
    {
        var toLocal = region.GlobalTransform.AffineInverse();
        var meshes = mesh.ParsedGeometryType != NavigationParsedGeometryType.StaticColliders;
        var colliders = mesh.ParsedGeometryType != NavigationParsedGeometryType.MeshInstances;
        void Visit(Node node, bool recurse)
        {
            switch (node)
            {
                case MeshInstance3D { Mesh: { } m } instance when meshes:
                    soup.AddMesh(m, toLocal * instance.GlobalTransform);
                    break;
                case StaticBody3D body when colliders && (body.CollisionLayer & mesh.CollisionMask) != 0:
                    foreach (var child in body.Children)
                        if (child is CollisionShape3D { Disabled: false, Shape: { } shape } owner)
                            soup.AddShape(shape, toLocal * owner.GlobalTransform);
                    break;
            }

            if (!recurse)
                return;
            foreach (var child in node.Children)
                Visit(child, true);
        }

        if (mesh.SourceGeometryMode == NavigationSourceGeometryMode.RootNodeChildren || region.Tree is not { } tree)
        {
            foreach (var child in region.Children)
                Visit(child, true);
            return;
        }

        foreach (var node in tree.GetNodesInGroup(mesh.SourceGroupName))
            Visit(node, mesh.SourceGeometryMode == NavigationSourceGeometryMode.GroupsWithChildren);
    }
}
