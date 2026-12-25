using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The navigation debug draw into a viewport's <see cref="SceneViewport.DebugLines"/> (z = 0 plane, pixels): each grid's
/// outline, cell lines, solid cells (outline and cross) and weighted cells (dashed), and each agent's path, next path
/// position and target, in <see cref="NavigationDebugColors"/>. Cells are culled to the view (the editor camera or the
/// current <see cref="Camera2D"/>); a view showing more than <see cref="MaxDetailedCells"/> cells of a grid draws only
/// its outline. Allocation-free.
/// </summary>
internal static class NavigationDebugDraw
{
    /// <summary>Above this many visible cells a grid draws only its outline (keeps far zooms under the line cap).</summary>
    public const int MaxDetailedCells = 32_768;

    public static bool HasDebugAgents(NavigationMap2D map)
    {
        var agents = map.AgentList;
        for (var i = 0; i < agents.Count; i++)
            if (agents[i].DebugEnabled)
                return true;
        return false;
    }

    public static void Draw(NavigationMap2D map, SceneViewport viewport, bool all)
    {
        var lines = viewport.DebugLines;
        var view = VisibleRect(viewport);
        if (all)
        {
            var regions = map.Grids;
            for (var i = 0; i < regions.Count; i++)
                DrawGrid(lines, regions[i].Grid, view);
            DrawMesh(lines, map.Mesh, view);
        }

        var agents = map.AgentList;
        for (var i = 0; i < agents.Count; i++)
            if (all || agents[i].DebugEnabled)
                DrawAgent(lines, agents[i]);
        if (!all)
            return;
        var obstacles = map.ObstacleList;
        for (var i = 0; i < obstacles.Count; i++)
            DrawObstacle(lines, obstacles[i], NavigationDebugColors.Obstacle);
    }

    /// <summary>What entities look for paths, avoid and are avoided, as nodes that do.</summary>
    public static void DrawEntities(World world, NavigationServer2D server, DebugLines lines)
    {
        foreach (var chunk in world.Query<AvoidanceAgent2D, AvoidanceVelocity2D, LocalTransform2D>())
        {
            var agents = chunk.ReadColumn<AvoidanceAgent2D>();
            var velocities = chunk.ReadColumn<AvoidanceVelocity2D>();
            for (var i = 0; i < agents.Length; i++)
                DrawAvoidance(lines, EntityPlace.In2D(chunk, i), agents[i].Radius, velocities[i].Safe);
        }

        foreach (var chunk in world.Query<PathAgent2D, LocalTransform2D>())
        {
            foreach (ref readonly var agent in chunk.ReadColumn<PathAgent2D>())
            {
                if (server.PathOf(agent) is { } path)
                    DrawPath(lines, path.Points, agent.State == PathAgentState.Following ? agent.PathIndex : -1, agent.Target, agent.TargetDesiredDistance);
            }
        }

        foreach (var chunk in world.Query<AvoidanceObstacle2D, LocalTransform2D>())
        {
            var obstacles = chunk.ReadColumn<AvoidanceObstacle2D>();
            for (var i = 0; i < obstacles.Length; i++)
            {
                ref readonly var obstacle = ref obstacles[i];
                var place = EntityPlace.Transform2D(chunk, i);
                var color = NavigationDebugColors.Obstacle;
                if (obstacle.Layers == 0)
                    color.W *= 0.4f;
                DrawObstacle(lines, place, obstacle.Radius, default, color);
                if (obstacle.Outline.Value is not { } outline)
                    continue;
                foreach (var polygon in outline.Outlines)
                    DrawObstacle(lines, place, 0f, polygon, color);
            }
        }
    }

    /// <summary>G3.7: an obstacle's radius circle and polygon outline (also the editor's selection gizmo, in its colour).</summary>
    internal static void DrawObstacle(DebugLines lines, NavigationObstacle2D obstacle, Vector4 color)
    {
        if (!obstacle.AvoidanceEnabled)
            color.W *= 0.4f;
        DrawObstacle(lines, obstacle.GlobalTransform, obstacle.Radius, obstacle.VerticesSpan, color);
    }

    private static void DrawObstacle(DebugLines lines, in Transform2D transform, float radius, ReadOnlySpan<Vector2> vertices, Vector4 color)
    {
        if (radius > 0f)
            lines.AddCircle2D(Transform2D.Identity, transform.Origin, radius, color);
        if (vertices.Length < 2)
            return;
        var previous = transform.TransformPoint(vertices[^1]);
        for (var i = vertices.Length == 2 ? 1 : 0; i < vertices.Length; i++)
        {
            var next = transform.TransformPoint(vertices[i]);
            Line(lines, previous, next, color);
            previous = next;
        }
    }

    /// <summary>
    /// G3.9: the navigation mesh — every polygon's edges (faint, culled to the view; only the borders past
    /// <see cref="MaxDetailedCells"/> visible polygons), the borders (edges with no neighbour), the edge connections between
    /// regions, and each link with its ends (faded while it joins nothing).
    /// </summary>
    internal static void DrawMesh(DebugLines lines, NavMesh2D mesh, (Vector2 Min, Vector2 Max)? view)
    {
        var faint = NavigationDebugColors.CellLines;
        var visible = 0;
        for (var p = 0; p < mesh.PolyCount && visible <= MaxDetailedCells; p++)
            if (Overlaps(view, mesh.PolyMin[p], mesh.PolyMax[p]))
                visible++;
        if (visible <= MaxDetailedCells)
        {
            for (var p = 0; p < mesh.PolyCount; p++)
            {
                if (!Overlaps(view, mesh.PolyMin[p], mesh.PolyMax[p]))
                    continue;
                for (var k = 0; k < mesh.PolySize[p]; k++)
                {
                    var (u, v) = mesh.Edge(p, k);
                    if (u < v) // an inner edge is drawn by one of its two polygons (borders below)
                        Line(lines, mesh.Vertices[u], mesh.Vertices[v], faint);
                }
            }
        }

        var border = NavigationDebugColors.Region;
        foreach (var (a, b) in mesh.BorderEdges)
            if (Overlaps(view, Vector2.Min(a, b), Vector2.Max(a, b)))
                Line(lines, a, b, border);
        var connection = NavigationDebugColors.EdgeConnection;
        foreach (var (a, b) in mesh.EdgeConnections)
        {
            Line(lines, a, b, connection);
            var mid = (a + b) * 0.5f;
            Cross(lines, mid, 3f, connection);
        }

        var links = mesh.Links;
        for (var i = 0; i < links.Count; i++)
        {
            var color = NavigationDebugColors.Link;
            if (!mesh.LinkConnected[i])
                color.W *= 0.4f;
            DrawLink(lines, mesh.LinkStart[i], mesh.LinkEnd[i], links[i].Settings.Bidirectional, color);
        }
    }

    /// <summary>A link: its line, a circle at each end and an arrow head at the end (both ends when bidirectional).</summary>
    internal static void DrawLink(DebugLines lines, Vector2 start, Vector2 end, bool bidirectional, Vector4 color)
    {
        Line(lines, start, end, color);
        lines.AddCircle2D(Transform2D.Identity, start, 4f, color);
        lines.AddCircle2D(Transform2D.Identity, end, 4f, color);
        Arrow(lines, start, end, color);
        if (bidirectional)
            Arrow(lines, end, start, color);
    }

    private static void Arrow(DebugLines lines, Vector2 from, Vector2 to, Vector4 color)
    {
        var d = to - from;
        var length = d.Length();
        if (length < 1e-3f)
            return;
        d /= length;
        var tip = to - d * 4f;
        var side = new Vector2(-d.Y, d.X) * 4f;
        Line(lines, tip, tip - d * 6f + side, color);
        Line(lines, tip, tip - d * 6f - side, color);
    }

    private static bool Overlaps((Vector2 Min, Vector2 Max)? view, Vector2 min, Vector2 max) =>
        view is not { } v || !(v.Max.X < min.X || v.Max.Y < min.Y || v.Min.X > max.X || v.Min.Y > max.Y);

    // The world rectangle the view shows, from the orthographic camera it renders with (null: unknown, draw everything).
    private static (Vector2 Min, Vector2 Max)? VisibleRect(SceneViewport viewport)
    {
        var camera = viewport.CameraOverride ?? viewport.ActiveCamera2D?.RenderCamera ?? viewport.EntityCamera2D?.SyncRenderCamera();
        if (camera is null)
        {
            // An entity's camera, or none: what the canvas shows, unless a 3D camera looks at the lines.
            return viewport.ViewCamera is null && viewport.Tree is { WorldOrNull: { } world } tree && ReferenceEquals(viewport, tree.Root) && world.HasResource<CanvasView>()
                && world.Resource<CanvasView>().Seen is { Size: { X: > 0f, Y: > 0f } } seen
                ? (seen.Position, seen.End)
                : null;
        }

        var projection = camera.ProjectionMatrix;
        if (projection.M44 != 1f || !Matrix4x4.Invert(camera.ViewMatrix * projection, out var inverse))
            return null; // perspective (a 3D view): no culling
        var min = new Vector2(float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity);
        for (var i = 0; i < 4; i++)
        {
            var ndc = new Vector4((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, 0.5f, 1f);
            var world = Vector4.Transform(ndc, inverse);
            var p = new Vector2(world.X, world.Y) / world.W;
            min = Vector2.Min(min, p);
            max = Vector2.Max(max, p);
        }

        return (min, max);
    }

    private static void DrawGrid(DebugLines lines, AStarGrid2D grid, (Vector2 Min, Vector2 Max)? view)
    {
        var region = grid.Region;
        if (grid.IsDirty || region.Size.X <= 0 || region.Size.Y <= 0)
            return;
        var cell = grid.CellSize;
        var origin = grid.Offset;
        var min = origin + new Vector2(region.Position.X, region.Position.Y) * cell;
        var max = origin + new Vector2(region.End.X, region.End.Y) * cell;
        Rect(lines, min, max, NavigationDebugColors.Region);

        // The visible cells (all of them without a view).
        int x0 = region.Position.X, y0 = region.Position.Y, x1 = region.End.X, y1 = region.End.Y;
        if (view is { } v)
        {
            if (v.Max.X < min.X || v.Max.Y < min.Y || v.Min.X > max.X || v.Min.Y > max.Y)
                return;
            x0 = Math.Max(x0, (int)MathF.Floor((v.Min.X - origin.X) / cell.X));
            y0 = Math.Max(y0, (int)MathF.Floor((v.Min.Y - origin.Y) / cell.Y));
            x1 = Math.Min(x1, (int)MathF.Ceiling((v.Max.X - origin.X) / cell.X));
            y1 = Math.Min(y1, (int)MathF.Ceiling((v.Max.Y - origin.Y) / cell.Y));
        }

        if (x1 <= x0 || y1 <= y0 || (long)(x1 - x0) * (y1 - y0) > MaxDetailedCells)
            return;

        var cellLines = NavigationDebugColors.CellLines;
        var top = origin.Y + y0 * cell.Y;
        var bottom = origin.Y + y1 * cell.Y;
        for (var x = x0 + 1; x < x1; x++)
        {
            var px = origin.X + x * cell.X;
            Line(lines, new Vector2(px, top), new Vector2(px, bottom), cellLines);
        }

        var left = origin.X + x0 * cell.X;
        var right = origin.X + x1 * cell.X;
        for (var y = y0 + 1; y < y1; y++)
        {
            var py = origin.Y + y * cell.Y;
            Line(lines, new Vector2(left, py), new Vector2(right, py), cellLines);
        }

        var solid = NavigationDebugColors.Solid;
        var weighted = NavigationDebugColors.Weighted;
        var inset = cell * 0.08f;
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var index = grid.Index(x, y);
                var a = origin + new Vector2(x, y) * cell + inset;
                var b = origin + new Vector2(x + 1, y + 1) * cell - inset;
                if (grid.IsSolid(index))
                {
                    Rect(lines, a, b, solid);
                    Line(lines, a, b, solid);
                    Line(lines, new Vector2(a.X, b.Y), new Vector2(b.X, a.Y), solid);
                }
                else if (grid.HasWeights && grid.WeightAt(index) != 1f)
                {
                    Dashed(lines, a, new Vector2(b.X, a.Y), weighted);
                    Dashed(lines, new Vector2(b.X, a.Y), b, weighted);
                    Dashed(lines, b, new Vector2(a.X, b.Y), weighted);
                    Dashed(lines, new Vector2(a.X, b.Y), a, weighted);
                }
            }
        }
    }

    private static void DrawAgent(DebugLines lines, NavigationAgent2D agent)
    {
        if (agent.AvoidanceEnabled && agent.Parent is Node2D body)
            DrawAvoidance(lines, body.GlobalPosition, agent.Radius, agent.SafeVelocity);
        DrawPath(lines, agent.GetCurrentNavigationPath(), agent.IsNavigationFinishedNoUpdate ? -1 : agent.GetCurrentNavigationPathIndex(), agent.TargetPosition, agent.TargetDesiredDistance);
    }

    // G3.7: the avoidance radius, and the last safe velocity (a quarter second of travel) when moving.
    private static void DrawAvoidance(DebugLines lines, Vector2 at, float radius, Vector2 safe)
    {
        lines.AddCircle2D(Transform2D.Identity, at, radius, NavigationDebugColors.Avoidance);
        if (safe != Vector2.Zero)
            Line(lines, at, at + safe * 0.25f, NavigationDebugColors.Avoidance);
    }

    // The point it heads for and the target only while it is on its way: with an index from 0.
    private static void DrawPath(DebugLines lines, ReadOnlySpan<Vector2> path, int index, Vector2 target, float arrives)
    {
        var color = NavigationDebugColors.Path;
        for (var i = 1; i < path.Length; i++)
            Line(lines, path[i - 1], path[i], color);
        if (path.Length == 0 || index < 0)
            return;
        Cross(lines, path[Math.Min(index, path.Length - 1)], 5f, NavigationDebugColors.NextPosition);
        var radius = MathF.Max(arrives, 4f);
        lines.AddCircle2D(Transform2D.Identity, target, radius, NavigationDebugColors.Target);
        Cross(lines, target, radius * 0.6f, NavigationDebugColors.Target);
    }

    private static void Line(DebugLines lines, Vector2 a, Vector2 b, Vector4 color) =>
        lines.AddLine(new Vector3(a, 0f), new Vector3(b, 0f), color);

    private static void Rect(DebugLines lines, Vector2 min, Vector2 max, Vector4 color)
    {
        Line(lines, min, new Vector2(max.X, min.Y), color);
        Line(lines, new Vector2(max.X, min.Y), max, color);
        Line(lines, max, new Vector2(min.X, max.Y), color);
        Line(lines, new Vector2(min.X, max.Y), min, color);
    }

    // Two dashes per edge (the middle fifth and the outer fifths left out).
    private static void Dashed(DebugLines lines, Vector2 a, Vector2 b, Vector4 color)
    {
        var d = b - a;
        Line(lines, a + d * 0.1f, a + d * 0.4f, color);
        Line(lines, a + d * 0.6f, a + d * 0.9f, color);
    }

    private static void Cross(DebugLines lines, Vector2 at, float size, Vector4 color)
    {
        Line(lines, at - new Vector2(size, 0f), at + new Vector2(size, 0f), color);
        Line(lines, at - new Vector2(0f, size), at + new Vector2(0f, size), color);
    }
}
