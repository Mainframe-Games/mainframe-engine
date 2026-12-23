using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>Jolt shapes of the <see cref="Shape3D"/> resources. The scale of a <see cref="CollisionShape3D"/> goes into the shape, its rotation into the part.</summary>
internal static class JoltShapes
{
    private const int RoundSteps = 12;

    // Jolt can round the edges of a shape inside its surface to make contacts cheaper. Characters then climb kerbs they should stop at, and it
    // measured no faster.
    private const float Sharp = 0f;

    /// <summary>
    /// The shape under <paramref name="linear"/> (rotation and scale), to be placed with <paramref name="rotation"/>. Bodies that use one resource at
    /// one scale share the Jolt shape, which the resource keeps.
    /// </summary>
    /// <exception cref="ArgumentException">The shape is degenerate (no volume, no scale).</exception>
    /// <exception cref="InvalidOperationException">A resource that is not complete.</exception>
    public static JoltShape Get(Shape3D shape, in Basis linear, out Quaternion rotation)
    {
        var scale = linear.GetScale();
        if (!(Smallest(scale) > 1e-6f) || !float.IsFinite(scale.X + scale.Y + scale.Z))
            throw new ArgumentException("it has no scale");
        var turn = new Basis(linear.X / scale.X, linear.Y / scale.Y, linear.Z / scale.Z);
        if (MathF.Abs(Vector3.Dot(turn.X, turn.Y)) + MathF.Abs(Vector3.Dot(turn.Y, turn.Z)) + MathF.Abs(Vector3.Dot(turn.X, turn.Z)) > 1e-3f)
        {
            // Sheared (a rotated shape under an uneven scale): no longer the primitive it was.
            rotation = Quaternion.Identity;
            return shape.IsConcave ? Mesh(Faces(shape), linear) : Hull(shape, linear);
        }

        if (turn.Determinant() < 0f)
        {
            turn.Z = -turn.Z;
            scale.Z = -scale.Z;
        }

        rotation = Quaternion.Normalize(turn.GetRotation());
        if (shape.JoltCache is { } cached && cached.Scale == scale)
            return cached.Shape;
        var made = Make(shape, scale);
        shape.JoltCache = new Cached(made, scale);
        return made;
    }

    /// <summary>The shape as it is, for queries.</summary>
    public static JoltShape GetQuery(Shape3D shape)
    {
        if (shape.IsConcave)
            throw new NotSupportedException($"{shape.GetType().Name} cannot be used as a query shape (it is concave).");
        return Get(shape, Basis.Identity, out _);
    }

    private static JoltShape Make(Shape3D shape, Vector3 scale)
    {
        var size = Vector3.Abs(scale);
        switch (shape)
        {
            case BoxShape3D box:
                return JoltShape.Box(box.Size * size, Sharp);
            case SphereShape3D sphere when Even(size.X, size.Y) && Even(size.X, size.Z):
                return JoltShape.Sphere(sphere.Radius * size.X);
            case CapsuleShape3D capsule when Even(size.X, size.Y) && Even(size.X, size.Z):
                return JoltShape.Capsule((capsule.MidHeight + 2f * capsule.Radius) * size.X, capsule.Radius * size.X);
            case CylinderShape3D cylinder when Even(size.X, size.Z):
                return JoltShape.Cylinder(cylinder.Height * size.Y, cylinder.Radius * size.X, Sharp);
            case { IsConcave: true }:
                return Mesh(Faces(shape), new Basis(Vector3.UnitX * scale.X, Vector3.UnitY * scale.Y, Vector3.UnitZ * scale.Z));
            default:
                return Hull(shape, new Basis(Vector3.UnitX * scale.X, Vector3.UnitY * scale.Y, Vector3.UnitZ * scale.Z));
        }
    }

    private static bool Even(float a, float b) => MathF.Abs(a - b) <= 1e-4f * MathF.Max(a, b);

    private static float Smallest(Vector3 v) => MathF.Min(v.X, MathF.Min(v.Y, v.Z));

    private static JoltShape Hull(Shape3D shape, in Basis linear)
    {
        var points = Outline(shape);
        for (var i = 0; i < points.Length; i++)
            points[i] = linear.Transform(points[i]);
        using var hull = JoltShape.Convex(points, Sharp);
        return JoltShape.Centred(hull);
    }

    /// <summary>Points whose hull is the shape (close to it for round ones); a new array.</summary>
    private static Vector3[] Outline(Shape3D shape)
    {
        switch (shape)
        {
            case ConvexPolygonShape3D polygon:
                if (polygon.Points.Length < 4)
                    throw new InvalidOperationException("ConvexPolygonShape3D needs at least 4 points.");
                return [.. polygon.Points];
            case BoxShape3D box:
                var corners = new Vector3[8];
                for (var i = 0; i < corners.Length; i++)
                    corners[i] = box.Size * new Vector3((i & 1) - 0.5f, (i >> 1 & 1) - 0.5f, (i >> 2) - 0.5f);
                return corners;
            case SphereShape3D sphere:
                return Round(sphere.Radius, 0f);
            case CapsuleShape3D capsule:
                return Round(capsule.Radius, capsule.MidHeight * 0.5f);
            case CylinderShape3D cylinder:
                var rims = new Vector3[RoundSteps * 4];
                for (var i = 0; i < rims.Length; i++)
                {
                    var (sin, cos) = MathF.SinCos(MathF.Tau * (i / 2) / (RoundSteps * 2));
                    rims[i] = new Vector3(cos * cylinder.Radius, ((i & 1) - 0.5f) * cylinder.Height, sin * cylinder.Radius);
                }

                return rims;
            default:
                throw new NotSupportedException($"{shape.GetType().Name} has no convex outline.");
        }
    }

    // A ball cut in half, its halves `middle` away from the origin.
    private static Vector3[] Round(float radius, float middle)
    {
        var points = new List<Vector3> { new(0, radius + middle, 0), new(0, -radius - middle, 0) };
        for (var ring = 0; ring < RoundSteps / 2; ring++)
        {
            var (y, r) = MathF.SinCos(MathF.PI * 0.5f * ring / (RoundSteps / 2));
            for (var i = 0; i < RoundSteps; i++)
            {
                var (sin, cos) = MathF.SinCos(MathF.Tau * i / RoundSteps);
                points.Add(new Vector3(cos * r * radius, y * radius + middle, sin * r * radius));
                points.Add(new Vector3(cos * r * radius, -y * radius - middle, sin * r * radius));
            }
        }

        return [.. points];
    }

    private static ReadOnlySpan<Vector3> Faces(Shape3D shape) => shape switch
    {
        ConcavePolygonShape3D polygon => polygon.Faces,
        HeightMapShape3D map => map.GetFaces(),
        _ => throw new NotSupportedException($"{shape.GetType().Name} has no faces."),
    };

    // Jolt smooths the seams between triangles that share vertices, so equal corners become one.
    private static JoltShape Mesh(ReadOnlySpan<Vector3> faces, in Basis linear)
    {
        if (faces.Length < 3)
            throw new ArgumentException("it has no faces");
        var numbers = new Dictionary<Vector3, int>(faces.Length / 4);
        var vertices = new List<Vector3>(faces.Length / 4);
        var indices = new int[faces.Length / 3 * 3];
        for (var i = 0; i < indices.Length; i++)
        {
            ref var number = ref CollectionsMarshal.GetValueRefOrAddDefault(numbers, faces[i], out var known);
            if (!known)
            {
                number = vertices.Count;
                vertices.Add(linear.Transform(faces[i]));
            }

            indices[i] = number;
        }

        if (linear.Determinant() < 0f) // mirrored: the outside stays outside
            for (var i = 0; i < indices.Length; i += 3)
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        return JoltShape.Mesh(CollectionsMarshal.AsSpan(vertices), indices);
    }

    /// <summary>What a <see cref="Shape3D"/> keeps: its Jolt shape at the scale it was used with last.</summary>
    internal sealed record Cached(JoltShape Shape, Vector3 Scale);
}
