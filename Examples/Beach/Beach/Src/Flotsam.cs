using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>The drift logs and coconuts of <see cref="Shore.Beach"/>, and the ground they strand on.</summary>
internal static class Flotsam
{
    // Dry driftwood and a coconut in its husk.
    private const float WoodDensity = 560f;
    private const float CoconutDensity = 480f;

    // Metres a body lies in the sand: the shape that collides is that much smaller.
    private const float Sink = 0.025f;

    private const float GroundStep = 0.25f;

    private static readonly (Vector3 Place, float Turn, float Radius, float Length)[] s_logs =
    [
        (new Vector3(4f, 0.3f, -6f), 0.5f, 0.17f, 2.6f),
        (new Vector3(-5f, 0.3f, 5f), 1.3f, 0.14f, 2.0f),
        (new Vector3(0f, 0.3f, -11f), -0.4f, 0.21f, 3.2f),
        (new Vector3(6f, 0.3f, 3f), 0.1f, 0.12f, 1.5f),
    ];

    private static readonly Vector3[] s_coconuts =
    [
        new(-4f, 0.3f, -3f), new(6.5f, 0.3f, -3f), new(5.5f, 0.3f, 8f), new(-9f, 0.3f, -9f), new(-12f, 0.3f, 9f), new(2f, 0.3f, -7f),
    ];

    /// <summary>How many bodies there are.</summary>
    public static int Count => s_logs.Length + s_coconuts.Length;

    public static void Spawn(World world, float size)
    {
        Ground(world, size);
        var material = new ShaderMaterial { Shader = ResourceLoader.Load<Shader>("Assets/Shaders/flotsam.slang") };
        var index = 0;
        foreach (var (place, turn, radius, length) in s_logs)
        {
            var lying = Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f);
            var floater = new Floater { Radius = radius, Length = length, Mass = WoodDensity * MathF.PI * radius * radius * length, Index = index++ };
            Add(world, new LocalTransform(place, lying), floater, new CylinderShape3D { Radius = radius - Sink, Height = length }, Log(radius, length, index), material);
        }

        var husk = new ShaderMaterial { Shader = material.Shader };
        husk.SetShaderParameter("bark", new Vector3(0.30f, 0.17f, 0.08f));
        husk.SetShaderParameter("grain", 2.5f);
        const float Size = 0.13f;
        var ball = new SphereShape3D { Radius = Size - Sink / 2f };
        var coconut = Coconut(Size);
        foreach (var place in s_coconuts)
        {
            var floater = new Floater { Radius = Size, Mass = CoconutDensity * 4f / 3f * MathF.PI * Size * Size * Size, Index = index++ };
            Add(world, new LocalTransform(place, Quaternion.CreateFromYawPitchRoll(index, index * 2f, 0f)), floater, ball, coconut, husk);
        }
    }

    private static void Add(World world, LocalTransform place, Floater floater, Shape3D shape, Mesh mesh, Material material)
    {
        var body = new Body3D(floater.Mass) { Friction = 0.7f, AngularDamping = 0.6f };
        var entity = world.Spawn(place, default(GlobalTransform), body, new Collider3D(shape), default(BodyVelocity3D));
        world.Add(entity, floater);
        world.Add(entity, new MeshInstance(ResourceHandle.Of(mesh), ResourceHandle.Of(material)));
    }

    // The sand and the rocks, and a wall around the water, or things would drift out of it.
    private static void Ground(World world, float size)
    {
        var side = (int)(size / GroundStep) + 1;
        var heights = new float[side * side];
        for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
                heights[z * side + x] = Shores.Bed(Shore.Beach, size, x * GroundStep - size / 2f, z * GroundStep - size / 2f);
        var ground = new HeightMapShape3D { MapWidth = side, MapDepth = side, MapData = heights };
        world.Spawn(new LocalTransform(Vector3.Zero, Quaternion.Identity) { Scale = new Vector3(GroundStep, 1f, GroundStep) }, new Body3D(BodyMode.Static) { Friction = 0.7f }, new Collider3D(ground));

        var wall = new BoxShape3D { Size = new Vector3(1f, 20f, size) };
        for (var i = 0; i < 4; i++)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, i * MathF.PI / 2f);
            world.Spawn(new LocalTransform(Vector3.Transform(new Vector3(size / 2f - 0.5f, 0f, 0f), turn), turn), new Body3D(BodyMode.Static) { Friction = 0f }, new Collider3D(wall));
        }
    }

    // A trunk that is not quite round or straight and thinner towards one end, with cut ends.
    private static ArrayMesh Log(float radius, float length, int seed)
    {
        const int Rings = 14;
        const int Segments = 20;
        var shape = new MeshShape(Segments);
        for (var ring = 0; ring <= Rings; ring++)
        {
            var along = ring / (float)Rings;
            var bend = 0.10f * radius * MathF.Sin(along * 5f + seed);
            shape.Ring(segment =>
            {
                var angle = MathF.Tau * segment / Segments;
                var knots = 1f + 0.06f * MathF.Sin(angle * 3f + along * 7f + seed) + 0.05f * MathF.Sin(angle * 2f - along * 13f);
                var wide = radius * knots * float.Lerp(1.04f, 0.88f, along);
                return new Vector3(wide * MathF.Cos(angle) + bend, (along - 0.5f) * length, wide * MathF.Sin(angle));
            }, along * length);
        }

        return shape.Build(capped: true);
    }

    // Longer than it is wide, with the three flat sides of a husk.
    private static ArrayMesh Coconut(float radius)
    {
        const int Rings = 14;
        const int Segments = 20;
        var shape = new MeshShape(Segments);
        for (var ring = 0; ring <= Rings; ring++)
        {
            var (sin, cos) = MathF.SinCos(MathF.PI * ring / Rings);
            shape.Ring(segment =>
            {
                var angle = MathF.Tau * segment / Segments;
                var wide = radius * 0.95f * (1f + 0.05f * MathF.Cos(angle * 3f)) * sin;
                return new Vector3(wide * MathF.Cos(angle), -1.15f * radius * cos, wide * MathF.Sin(angle));
            }, ring / (float)Rings * radius * 3f);
        }

        return shape.Build(capped: false);
    }
}

/// <summary>Builds a closed body from rings of points around the Y axis, from the bottom up.</summary>
internal sealed class MeshShape(int segments)
{
    private readonly List<Vector3> _positions = [];
    private readonly List<Vector2> _uvs = [];
    private readonly List<Vector4> _colors = [];
    private readonly List<int> _indices = [];
    private int _rings;

    /// <param name="place">The point of each segment.</param>
    /// <param name="along">Metres from the first ring, for the UV.</param>
    public void Ring(Func<int, Vector3> place, float along)
    {
        for (var segment = 0; segment <= segments; segment++)
        {
            _positions.Add(place(segment % segments));
            _uvs.Add(new Vector2(segment / (float)segments, along));
            _colors.Add(Vector4.UnitW);
        }

        _rings++;
    }

    public ArrayMesh Build(bool capped)
    {
        var width = segments + 1;
        for (var ring = 0; ring < _rings - 1; ring++)
            for (var segment = 0; segment < segments; segment++)
            {
                var corner = ring * width + segment;
                _indices.AddRange([corner, corner + width, corner + 1, corner + 1, corner + width, corner + width + 1]);
            }

        if (capped)
        {
            Cap(0, up: false);
            Cap((_rings - 1) * width, up: true);
        }

        var normals = new Vector3[_positions.Count];
        for (var i = 0; i < _indices.Count; i += 3)
        {
            var (a, b, c) = (_indices[i], _indices[i + 1], _indices[i + 2]);
            var normal = Vector3.Cross(_positions[b] - _positions[a], _positions[c] - _positions[a]);
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
        }

        // The first and the last point of a ring are the same place.
        for (var ring = 0; ring < _rings; ring++)
            normals[ring * width] = normals[ring * width + segments] = normals[ring * width] + normals[ring * width + segments];
        for (var i = 0; i < normals.Length; i++)
            normals[i] = normals[i].LengthSquared() > 0f ? Vector3.Normalize(normals[i]) : Vector3.Normalize(_positions[i]);

        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface([.. _positions], normals, [.. _uvs], [.. _indices]) { Colors = [.. _colors] });
        return mesh;
    }

    // Its points are its own, so that the edge stays sharp. The red marks the cut.
    private void Cap(int ring, bool up)
    {
        var first = _positions.Count;
        var middle = Vector3.Zero;
        for (var segment = 0; segment < segments; segment++)
            middle += _positions[ring + segment] / segments;
        var cut = new Vector4(1f, 0f, 0f, 1f);
        _positions.Add(middle);
        _uvs.Add(Vector2.Zero);
        _colors.Add(cut);
        for (var segment = 0; segment < segments; segment++)
        {
            _positions.Add(_positions[ring + segment]);
            _uvs.Add(new Vector2(segment / (float)segments, 1f));
            _colors.Add(cut);
            var (here, next) = (first + 1 + segment, first + 1 + (segment + 1) % segments);
            _indices.AddRange(up ? [first, next, here] : [first, here, next]);
        }
    }
}
