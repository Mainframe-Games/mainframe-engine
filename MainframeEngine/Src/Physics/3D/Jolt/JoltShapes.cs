using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>Jolt shapes of the <see cref="Shape3D"/> resources. The scale of an entity goes into the shape, the rotation of its <see cref="Ecs.Collider3D"/> into the part.</summary>
internal static class JoltShapes
{
    private const int RoundSteps = 12;
    private const int LargeMesh = 256; // triangles, or heights: about 0.1 ms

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
        if (!HasScale(linear))
            throw new ArgumentException("it has no scale");
        if (!Split(linear, out var scale, out rotation))
            return shape is CompoundShape3D compound ? Join(compound, linear) : shape.IsConcave ? Mesh(Faces(shape), linear) : Hull(shape, linear);
        if (shape.JoltBuild is { } build)
        {
            build.Finish();
            shape.JoltBuild = null;
            if (build.Made is not null)
                shape.JoltCache = build.Made;
        }

        if (shape.JoltCache is not { } cached || cached.Scale != scale)
            shape.JoltCache = cached = Make(shape, scale);
        rotation = Quaternion.Normalize(rotation * cached.Rotation);
        return cached.Shape;
    }

    /// <summary>
    /// Starts making the shape on the job workers when it is a large triangle mesh or height field; <see cref="Get"/> takes the result, and waits for
    /// what is left of it.
    /// </summary>
    public static void BuildAhead(Shape3D shape, in Basis linear)
    {
        if (!IsLarge(shape) || !HasScale(linear) || !Split(linear, out var scale, out _))
            return;
        if (shape.JoltBuild is { } build ? build.Scale == scale : shape.JoltCache is { } cached && cached.Scale == scale)
            return;
        shape.JoltBuild = new Build(shape, scale);
    }

    /// <summary>Whether <see cref="BuildAhead"/> does something for it.</summary>
    public static bool IsLarge(Shape3D shape) => shape switch
    {
        ConcavePolygonShape3D polygon => polygon.Faces.Length >= LargeMesh * 3,
        HeightMapShape3D map => IsField(map.MapWidth, map.MapDepth) && map.MapWidth * map.MapDepth >= LargeMesh,
        _ => false,
    };

    private static bool HasScale(in Basis linear) =>
        linear.GetScale() is var scale && Smallest(scale) > 1e-6f && float.IsFinite(scale.X + scale.Y + scale.Z);

    // Scale and rotation; false for a sheared shape (a rotated one under an uneven scale), which is no longer the primitive it was.
    private static bool Split(in Basis linear, out Vector3 scale, out Quaternion rotation)
    {
        scale = linear.GetScale();
        rotation = Quaternion.Identity;
        var turn = new Basis(linear.X / scale.X, linear.Y / scale.Y, linear.Z / scale.Z);
        if (MathF.Abs(Vector3.Dot(turn.X, turn.Y)) + MathF.Abs(Vector3.Dot(turn.Y, turn.Z)) + MathF.Abs(Vector3.Dot(turn.X, turn.Z)) > 1e-3f)
            return false;
        if (turn.Determinant() < 0f)
        {
            turn.Z = -turn.Z;
            scale.Z = -scale.Z;
        }

        rotation = Quaternion.Normalize(turn.GetRotation());
        return true;
    }

    /// <summary>The shape as it is, for queries.</summary>
    public static JoltShape GetQuery(Shape3D shape)
    {
        if (shape.IsConcave)
            throw new NotSupportedException($"{shape.GetType().Name} cannot be used as a query shape (it is concave).");
        return Get(shape, Basis.Identity, out _);
    }

    private static Cached Make(Shape3D shape, Vector3 scale) => shape switch
    {
        ConcavePolygonShape3D polygon => new Cached(Mesh(polygon.Faces, Stretch(scale)), scale, Quaternion.Identity),
        HeightMapShape3D map when IsField(map.MapWidth, map.MapDepth) && scale.Z > 0f => Field(map.MapWidth, map.MapDepth, map.MapData, scale),
        HeightMapShape3D map => new Cached(Mesh(map.GetFaces(), Stretch(scale)), scale, Quaternion.Identity),
        CompoundShape3D compound => new Cached(Join(compound, Stretch(scale)), scale, Quaternion.Identity),
        _ => new Cached(Solid(shape, scale), scale, Quaternion.Identity),
    };

    private static Basis Stretch(Vector3 scale) => new(Vector3.UnitX * scale.X, Vector3.UnitY * scale.Y, Vector3.UnitZ * scale.Z);

    private static JoltShape Join(CompoundShape3D compound, in Basis linear)
    {
        if (compound.Shapes.Length == 0)
            throw new InvalidOperationException("CompoundShape3D needs at least one shape.");
        var parts = new JoltPart[compound.Shapes.Length];
        var made = new JoltShape[parts.Length]; // held until they are joined
        for (var i = 0; i < parts.Length; i++)
        {
            var shape = compound.Shapes[i] ?? throw new InvalidOperationException($"part {i} of a CompoundShape3D has no shape");
            var place = compound.PlaceOf(i);
            made[i] = Get(shape, linear * place.Basis, out var rotation);
            parts[i] = new JoltPart { Shape = made[i].Pointer, Position = linear.Transform(place.Origin), Rotation = rotation };
        }

        var joined = JoltShape.Compound(parts);
        GC.KeepAlive(made);
        return joined;
    }

    private static JoltShape Solid(Shape3D shape, Vector3 scale)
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
            default:
                return Hull(shape, Stretch(scale));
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

    // Jolt's height fields are square with at least 4 samples a side. The rest of a longer map's square has no ground, which costs memory.
    private static bool IsField(int width, int depth) =>
        Math.Min(width, depth) >= 4 && Math.Max(width, depth) is var side && side <= 16384 && side <= 4 * Math.Min(width, depth);

    // Jolt splits every cell along the other diagonal than HeightMapShape3D does, so the field lies a quarter turn around: its x runs along -z of
    // the map and its z along x. It keeps heights to 1/255 of what each 2 x 2 block spans.
    private static Cached Field(int width, int depth, float[] heights, Vector3 scale)
    {
        const float noGround = float.MaxValue;
        var side = Math.Max(width, depth);
        var samples = new float[side * side];
        for (var j = 0; j < side; j++)
            for (var i = 0; i < side; i++)
            {
                var from = (depth - 1 - i) * width + j;
                samples[j * side + i] = i >= depth || j >= width ? noGround : from < heights.Length ? heights[from] : 0f;
            }

        var offset = new Vector3((depth - 1) * -0.5f * scale.Z, 0f, (width - 1) * -0.5f * scale.X);
        var field = JoltShape.HeightField(samples, side, offset, new Vector3(scale.Z, scale.Y, scale.X));
        return new Cached(field, scale, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
    }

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

    /// <summary>What a <see cref="Shape3D"/> keeps: its Jolt shape at the scale it was used with last, and how that has to be turned.</summary>
    internal sealed record Cached(JoltShape Shape, Vector3 Scale, Quaternion Rotation);

    /// <summary>A shape being made on a worker, from the data its resource had when that began.</summary>
    internal sealed class Build : IJobChunk
    {
        private static readonly ProfilerMarker BuildMarker = new("Jolt build shape", ProfilerCategory.Physics);
        private readonly Vector3[]? _faces;
        private readonly float[] _heights = [];
        private readonly int _width;
        private readonly int _depth;
        private readonly JobHandle _job;

        public Build(Shape3D shape, Vector3 scale)
        {
            Scale = scale;
            if (shape is HeightMapShape3D map)
                (_width, _depth, _heights) = (map.MapWidth, map.MapDepth, map.MapData);
            else
                _faces = ((ConcavePolygonShape3D)shape).Faces;
            _job = Jobs.Schedule(1, this, JobLane.Background, default, BuildMarker);
        }

        public Vector3 Scale { get; }

        /// <summary>Null when Jolt refused the data: making it again says why.</summary>
        public Cached? Made { get; private set; }

        public void Finish() => _job.Complete();

        public void Execute(int chunk, int thread)
        {
            try
            {
                if (_faces is not null)
                    Made = new Cached(Mesh(_faces, Stretch(Scale)), Scale, Quaternion.Identity);
                else if (Scale.Z > 0f)
                    Made = Field(_width, _depth, _heights, Scale);
            }
            catch (ArgumentException)
            {
            }
        }
    }
}
