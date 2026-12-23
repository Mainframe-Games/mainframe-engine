using System.Numerics;

namespace MainframeEngine;

/// <summary>The convex hull of a few points, for drawing: the physics library makes its own.</summary>
internal static class ConvexHull3D
{
    private readonly record struct Face(int A, int B, int C, Vector3 Normal, float Distance);

    /// <summary>The hull's triangles, three points each, counter-clockwise from outside. Empty when the points lie in one plane.</summary>
    public static Vector3[] Triangles(ReadOnlySpan<Vector3> points)
    {
        if (!FindStart(points, out var start, out var tolerance))
            return [];
        var inside = (points[start.A] + points[start.B] + points[start.C] + points[start.D]) / 4f;
        var faces = new List<Face>
        {
            Make(points, start.A, start.B, start.C, inside), Make(points, start.A, start.B, start.D, inside),
            Make(points, start.A, start.C, start.D, inside), Make(points, start.B, start.C, start.D, inside),
        };
        var edges = new HashSet<(int From, int To)>();
        for (var p = 0; p < points.Length; p++)
        {
            // The faces the point sees go; it is joined to the edges around the hole they leave.
            edges.Clear();
            for (var f = faces.Count - 1; f >= 0; f--)
            {
                var face = faces[f];
                if (Vector3.Dot(face.Normal, points[p]) - face.Distance <= tolerance)
                    continue;
                AddEdge(edges, face.A, face.B);
                AddEdge(edges, face.B, face.C);
                AddEdge(edges, face.C, face.A);
                faces.RemoveAt(f);
            }

            foreach (var (from, to) in edges)
                faces.Add(Make(points, from, to, p, inside));
        }

        var triangles = new Vector3[faces.Count * 3];
        for (var f = 0; f < faces.Count; f++)
        {
            triangles[f * 3] = points[faces[f].A];
            triangles[f * 3 + 1] = points[faces[f].B];
            triangles[f * 3 + 2] = points[faces[f].C];
        }

        return triangles;
    }

    // An edge two removed faces share runs through the hole, once in each direction.
    private static void AddEdge(HashSet<(int From, int To)> edges, int from, int to)
    {
        if (!edges.Remove((to, from)))
            edges.Add((from, to));
    }

    private static Face Make(ReadOnlySpan<Vector3> points, int a, int b, int c, Vector3 inside)
    {
        var normal = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
        var length = normal.Length();
        normal = length > 0f ? normal / length : Vector3.Zero;
        if (Vector3.Dot(normal, inside - points[a]) > 0f)
            (b, c, normal) = (c, b, -normal);
        return new Face(a, b, c, normal, Vector3.Dot(normal, points[a]));
    }

    // Four points that span a volume: far from the first, from that line, and from that plane.
    private static bool FindStart(ReadOnlySpan<Vector3> points, out (int A, int B, int C, int D) start, out float tolerance)
    {
        start = default;
        tolerance = 0f;
        if (points.Length < 4)
            return false;
        var first = points[0];
        var size = 0f;
        for (var i = 1; i < points.Length; i++)
            if (Vector3.Distance(points[i], first) is var distance && distance > size)
                (size, start.B) = (distance, i);
        tolerance = size * 1e-5f;
        var line = points[start.B] - first;
        var most = 0f;
        for (var i = 1; i < points.Length; i++)
            if (Vector3.Cross(points[i] - first, line).Length() is var area && area > most)
                (most, start.C) = (area, i);
        if (!(most > tolerance * size))
            return false;
        var normal = Vector3.Normalize(Vector3.Cross(line, points[start.C] - first));
        var height = tolerance;
        for (var i = 1; i < points.Length; i++)
            if (MathF.Abs(Vector3.Dot(points[i] - first, normal)) is var off && off > height)
                (height, start.D) = (off, i);
        return start.D != 0;
    }
}
