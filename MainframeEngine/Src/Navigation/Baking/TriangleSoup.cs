using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>The triangles that a bake in 3D reads, of meshes and shapes, in the space of the ground: as Recast's flat arrays, and shape by shape for grids.</summary>
internal sealed class TriangleSoup
{
    private const int RingSegments = 16;

    private readonly List<(int First, int End, bool Convex)> _shapes = []; // of Indices

    public readonly List<float> Vertices = [];
    public readonly List<int> Indices = [];
    public readonly List<(float[] Footprint, float Bottom, float Top)> Solids = [];

    public int TriangleCount => Indices.Count / 3;

    /// <summary>Forgets everything, for the next ones.</summary>
    public void Clear()
    {
        _shapes.Clear();
        Vertices.Clear();
        Indices.Clear();
        Solids.Clear();
    }

    /// <summary>The corners of all triangles, three for each.</summary>
    public ReadOnlySpan<Vector3> Corners() => MemoryMarshal.Cast<float, Vector3>(CollectionsMarshal.AsSpan(Vertices)); // each triangle has its own

    private int Vertex(Vector3 v)
    {
        Vertices.Add(v.X);
        Vertices.Add(v.Y);
        Vertices.Add(v.Z);
        return Vertices.Count / 3 - 1;
    }

    public void Triangle(Vector3 a, Vector3 b, Vector3 c, in Transform3D t)
    {
        Indices.Add(Vertex(t.TransformPoint(a)));
        Indices.Add(Vertex(t.TransformPoint(b)));
        Indices.Add(Vertex(t.TransformPoint(c)));
    }

    public void AddMesh(Mesh mesh, in Transform3D t)
    {
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            var surface = mesh.GetSurface(s);
            var positions = surface.Positions;
            var indices = surface.Indices;
            if (indices.Length >= 3)
            {
                for (var i = 0; i + 2 < indices.Length; i += 3)
                    if (indices[i] < positions.Length && indices[i + 1] < positions.Length && indices[i + 2] < positions.Length)
                        Triangle(positions[indices[i]], positions[indices[i + 1]], positions[indices[i + 2]], t);
            }
            else
            {
                for (var i = 0; i + 2 < positions.Length; i += 3)
                    Triangle(positions[i], positions[i + 1], positions[i + 2], t);
            }
        }
    }

    public void AddShape(Shape3D shape, in Transform3D t)
    {
        if (shape is CompoundShape3D compound)
        {
            for (var i = 0; i < compound.Shapes.Length; i++)
            {
                if (compound.Shapes[i] is { } part)
                    AddShape(part, t * compound.PlaceOf(i));
            }

            return;
        }

        var first = Indices.Count;
        AddTriangles(shape, t);
        if (Indices.Count > first)
            _shapes.Add((first, Indices.Count, shape is not (ConcavePolygonShape3D or HeightMapShape3D)));
    }

    /// <summary>Goes through the shapes, with the box around each.</summary>
    public IEnumerable<(int Shape, Vector3 Min, Vector3 Max)> Shapes()
    {
        for (var s = 0; s < _shapes.Count; s++)
        {
            var (min, max) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
            for (var i = _shapes[s].First; i < _shapes[s].End; i++)
            {
                var point = Corner(i);
                (min, max) = (Vector3.Min(min, point), Vector3.Max(max, point));
            }

            yield return (s, min, max);
        }
    }

    /// <summary>Whether a shape touches a box, or has it inside.</summary>
    /// <param name="shape">As <see cref="Shapes"/> has it.</param>
    /// <param name="centre">The middle of the box.</param>
    /// <param name="half">Half of its size.</param>
    public bool Overlaps(int shape, Vector3 centre, Vector3 half)
    {
        var (first, end, convex) = _shapes[shape];
        bool front = false, behind = false;
        for (var i = first; i < end; i += 3)
        {
            var (a, b, c) = (Corner(i) - centre, Corner(i + 1) - centre, Corner(i + 2) - centre);
            if (Overlaps(a, b, c, half))
                return true;
            var side = Vector3.Dot(Vector3.Cross(b - a, c - a), a);
            front |= side < 0f;
            behind |= side > 0f;
        }

        return convex && front != behind; // on the same side of every face: inside
    }

    // A triangle and a box around zero are apart when they are along one of 13 axes.
    private static bool Overlaps(Vector3 a, Vector3 b, Vector3 c, Vector3 half)
    {
        if (Apart(Vector3.UnitX) || Apart(Vector3.UnitY) || Apart(Vector3.UnitZ) || Apart(Vector3.Cross(b - a, c - a)))
            return false;
        ReadOnlySpan<Vector3> edges = [b - a, c - b, a - c];
        foreach (var edge in edges)
        {
            if (Apart(new Vector3(0f, -edge.Z, edge.Y)) || Apart(new Vector3(edge.Z, 0f, -edge.X)) || Apart(new Vector3(-edge.Y, edge.X, 0f)))
                return false;
        }

        return true;

        bool Apart(Vector3 axis)
        {
            var (p, q, r) = (Vector3.Dot(a, axis), Vector3.Dot(b, axis), Vector3.Dot(c, axis));
            var reach = Vector3.Dot(half, Vector3.Abs(axis));
            return MathF.Min(p, MathF.Min(q, r)) > reach || MathF.Max(p, MathF.Max(q, r)) < -reach;
        }
    }

    private Vector3 Corner(int index)
    {
        var v = Indices[index] * 3;
        return new Vector3(Vertices[v], Vertices[v + 1], Vertices[v + 2]);
    }

    private void AddTriangles(Shape3D shape, in Transform3D t)
    {
        switch (shape)
        {
            case BoxShape3D box:
                Box(box.Size * 0.5f, t);
                break;
            case SphereShape3D sphere:
                Capsule(sphere.Radius, 0f, t);
                Solid(t, sphere.Radius, 0f, 0f);
                break;
            case CapsuleShape3D capsule:
                {
                    var half = MathF.Max(0f, capsule.Height * 0.5f - capsule.Radius);
                    Capsule(capsule.Radius, half, t);
                    Solid(t, capsule.Radius, half, half);
                    break;
                }
            case CylinderShape3D cylinder:
                Cylinder(cylinder.Radius, cylinder.Height * 0.5f, t);
                Solid(t, cylinder.Radius, cylinder.Height * 0.5f, cylinder.Height * 0.5f);
                break;
            case ConvexPolygonShape3D convex:
                Hull(convex.Points, t);
                break;
            case ConcavePolygonShape3D concave:
                {
                    var faces = concave.Faces;
                    for (var i = 0; i + 2 < faces.Length; i += 3)
                        Triangle(faces[i], faces[i + 1], faces[i + 2], t);
                    break;
                }
            case HeightMapShape3D map:
                {
                    var faces = map.GetFaces();
                    for (var i = 0; i + 2 < faces.Length; i += 3)
                        Triangle(faces[i], faces[i + 1], faces[i + 2], t);
                    break;
                }
        }
    }

    private void Box(Vector3 h, in Transform3D t)
    {
        Span<Vector3> c =
        [
            new(-h.X, -h.Y, -h.Z), new(h.X, -h.Y, -h.Z), new(h.X, -h.Y, h.Z), new(-h.X, -h.Y, h.Z),
            new(-h.X, h.Y, -h.Z), new(h.X, h.Y, -h.Z), new(h.X, h.Y, h.Z), new(-h.X, h.Y, h.Z),
        ];
        // The solid inside: up to the lowest corner of the face that looks most upwards (a flat top, or a ramp's surface).
        Span<Vector3> world = stackalloc Vector3[8];
        for (var i = 0; i < 8; i++)
            world[i] = t.TransformPoint(c[i]);
        ReadOnlySpan<int> faces = [4, 7, 6, 5, 0, 1, 2, 3, 3, 2, 6, 7, 1, 0, 4, 5, 2, 1, 5, 6, 0, 3, 7, 4];
        var bestUp = float.NegativeInfinity;
        var top = 0f;
        for (var f = 0; f < 6; f++)
        {
            var a = world[faces[f * 4]];
            var up = Vector3.Normalize(Vector3.Cross(world[faces[f * 4 + 1]] - a, world[faces[f * 4 + 2]] - a)).Y;
            if (up <= bestUp)
                continue;
            bestUp = up;
            top = MathF.Min(MathF.Min(a.Y, world[faces[f * 4 + 1]].Y), MathF.Min(world[faces[f * 4 + 2]].Y, world[faces[f * 4 + 3]].Y));
        }

        AddSolid(world, top);
        // Each face counter-clockwise seen from outside.
        Quad(c[4], c[7], c[6], c[5], t); // top
        Quad(c[0], c[1], c[2], c[3], t); // bottom
        Quad(c[3], c[2], c[6], c[7], t); // +z
        Quad(c[1], c[0], c[4], c[5], t); // -z
        Quad(c[2], c[1], c[5], c[6], t); // +x
        Quad(c[0], c[3], c[7], c[4], t); // -x
    }

    private void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, in Transform3D t)
    {
        Triangle(a, b, c, t);
        Triangle(a, c, d, t);
    }

    // A round solid along its local Y: its footprint from rings round the axis; its lowest top is `topRise` above the
    // centre when it stands upright (a cylinder's cap, a capsule's upper equator), else the centre.
    private void Solid(in Transform3D t, float radius, float half, float topRise)
    {
        Span<Vector3> points = stackalloc Vector3[RingSegments * 2 + 2];
        var n = 0;
        for (var s = 0; s < RingSegments; s++)
        {
            var theta = MathF.Tau * s / RingSegments;
            var p = new Vector3(MathF.Cos(theta) * radius, 0f, MathF.Sin(theta) * radius);
            points[n++] = t.TransformPoint(p + new Vector3(0f, half, 0f));
            points[n++] = t.TransformPoint(p - new Vector3(0f, half, 0f));
        }

        points[n++] = t.TransformPoint(new Vector3(0f, half + radius, 0f));
        points[n++] = t.TransformPoint(new Vector3(0f, -half - radius, 0f));
        var axis = Vector3.Normalize(t.TransformDirection(Vector3.UnitY));
        var centre = t.TransformPoint(Vector3.Zero).Y;
        AddSolid(points[..n], axis.Y > 0.9f ? t.TransformPoint(new Vector3(0f, topRise, 0f)).Y : centre);
    }

    // The footprint (the XZ convex hull of the points, as Recast's x, y, z triplets) and height range of a solid.
    private void AddSolid(ReadOnlySpan<Vector3> points, float top)
    {
        var bottom = float.PositiveInfinity;
        var flat = new List<Vector2>(points.Length);
        foreach (var p in points)
        {
            bottom = MathF.Min(bottom, p.Y);
            flat.Add(new Vector2(p.X, p.Z));
        }

        var hull = Hull2D(flat);
        if (hull.Count < 3 || !(top > bottom))
            return;
        var footprint = new float[hull.Count * 3];
        for (var i = 0; i < hull.Count; i++)
        {
            footprint[i * 3] = hull[i].X;
            footprint[i * 3 + 1] = bottom;
            footprint[i * 3 + 2] = hull[i].Y;
        }

        Solids.Add((footprint, bottom, top));
    }

    // Andrew's monotone chain (sorted by x, then z): the convex hull, counter-clockwise.
    private static List<Vector2> Hull2D(List<Vector2> points)
    {
        points.Sort(static (a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hull = new List<Vector2>(points.Count + 1);
        for (var pass = 0; pass < 2; pass++)
        {
            var start = hull.Count;
            for (var k = 0; k < points.Count; k++)
            {
                var p = points[pass == 0 ? k : points.Count - 1 - k];
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], p) <= 0f)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p);
            }

            hull.RemoveAt(hull.Count - 1);
        }

        return hull;
    }

    private static float Cross(Vector2 o, Vector2 a, Vector2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

    // A sphere (half = 0) or capsule along Y: rings of latitude, the upper hemisphere raised by `half`.
    private void Capsule(float radius, float half, in Transform3D t)
    {
        const int rings = 8;
        Span<Vector3> previous = stackalloc Vector3[RingSegments];
        Span<Vector3> current = stackalloc Vector3[RingSegments];
        for (var r = 0; r <= rings; r++)
        {
            var phi = MathF.PI * r / rings;
            var y = MathF.Cos(phi) * radius + (r <= rings / 2 ? half : -half);
            var ring = MathF.Sin(phi) * radius;
            for (var s = 0; s < RingSegments; s++)
            {
                var theta = MathF.Tau * s / RingSegments;
                current[s] = new Vector3(MathF.Cos(theta) * ring, y, MathF.Sin(theta) * ring);
            }

            if (r > 0)
                Band(previous, current, t);
            if (r == rings / 2 && half > 0f)
            {
                // The straight middle: the same ring lowered by 2·half.
                current.CopyTo(previous);
                for (var s = 0; s < RingSegments; s++)
                    current[s] -= new Vector3(0f, 2f * half, 0f);
                Band(previous, current, t);
            }

            current.CopyTo(previous);
        }
    }

    private void Cylinder(float radius, float half, in Transform3D t)
    {
        Span<Vector3> top = stackalloc Vector3[RingSegments];
        Span<Vector3> bottom = stackalloc Vector3[RingSegments];
        for (var s = 0; s < RingSegments; s++)
        {
            var theta = MathF.Tau * s / RingSegments;
            top[s] = new Vector3(MathF.Cos(theta) * radius, half, MathF.Sin(theta) * radius);
            bottom[s] = top[s] with { Y = -half };
        }

        Band(top, bottom, t);
        for (var s = 1; s + 1 < RingSegments; s++)
        {
            Triangle(top[0], top[s + 1], top[s], t);       // up
            Triangle(bottom[0], bottom[s], bottom[s + 1], t); // down
        }
    }

    // Quads between two rings (upper then lower), facing outwards.
    private void Band(ReadOnlySpan<Vector3> upper, ReadOnlySpan<Vector3> lower, in Transform3D t)
    {
        for (var s = 0; s < RingSegments; s++)
        {
            var n = (s + 1) % RingSegments;
            Triangle(upper[s], upper[n], lower[n], t);
            Triangle(upper[s], lower[n], lower[s], t);
        }
    }

    // A convex hull by brute force (a face for every triple with all points on its inner side): fine for the few points
    // a collision hull has.
    private void Hull(ReadOnlySpan<Vector3> points, in Transform3D t)
    {
        var n = points.Length;
        if (n < 4 || n > 128)
            return;
        for (var i = 0; i < n; i++)
            for (var j = i + 1; j < n; j++)
                for (var k = j + 1; k < n; k++)
                {
                    var normal = Vector3.Cross(points[j] - points[i], points[k] - points[i]);
                    if (normal.LengthSquared() < 1e-12f)
                        continue;
                    bool above = false, below = false;
                    for (var m = 0; m < n && !(above && below); m++)
                    {
                        var d = Vector3.Dot(normal, points[m] - points[i]);
                        if (d > 1e-5f)
                            above = true;
                        else if (d < -1e-5f)
                            below = true;
                    }

                    if (above && below)
                        continue;
                    if (above)
                        Triangle(points[i], points[k], points[j], t); // flip so the normal points out
                    else
                        Triangle(points[i], points[j], points[k], t);
                }
    }
}
