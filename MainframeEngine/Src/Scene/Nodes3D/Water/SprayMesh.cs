using System.Numerics;

namespace MainframeEngine;

/// <summary>The cards of a <see cref="SprayCards3D"/> or an <see cref="Ecs.SprayCards"/>.</summary>
internal readonly record struct SprayShape(int Count, Vector3 Extents, float CardSize, float Drift, int Seed)
{
    public static SprayShape Default => new(8, new Vector3(1.5f, 0.4f, 1f), 1.6f, 0.6f, 1);
}

/// <summary>Makes the mesh of spray cards: four vertices per card at its centre, which the vertex shader turns to the camera.</summary>
internal sealed class SprayMesh
{
    private MeshSurface? _surface;

    /// <summary>What spray without a material is drawn with.</summary>
    public static SprayMaterial3D DefaultMaterial => field ??= new SprayMaterial3D { ResourceName = "Spray (default)" };

    public ArrayMesh Mesh { get; } = new();

    /// <param name="shape">The cards.</param>
    /// <param name="material">Says how far they rise and grow, which the bounds need.</param>
    public void Build(in SprayShape shape, SprayMaterial3D material)
    {
        var count = Math.Clamp(shape.Count, 1, 64);
        var positions = new Vector3[count * 4];
        var corners = new Vector3[count * 4];
        var uvs = new Vector2[count * 4];
        var custom = new Vector4[count * 4];
        var indices = new int[count * 6];
        var state = (uint)shape.Seed * 2654435761u + 0x9E3779B9u;
        var extents = Vector3.Max(shape.Extents, Vector3.Zero);
        var cardSize = MathF.Max(shape.CardSize, 0.05f);
        var farthest = MathF.Max(shape.Drift, 0f);
        for (var c = 0; c < count; c++)
        {
            var centre = new Vector3((Next(ref state) * 2f - 1f) * extents.X, (Next(ref state) * 2f - 1f) * extents.Y,
                (Next(ref state) * 2f - 1f) * extents.Z);
            var size = cardSize * (0.75f + 0.5f * Next(ref state));
            var phase = (c + Next(ref state) * 0.5f) / count; // spread over the cycle
            var rise = 0.6f + 0.6f * Next(ref state);
            var angle = Next(ref state) * MathF.Tau;
            var drift = farthest * (0.3f + 0.7f * Next(ref state));
            var parameters = new Vector4(phase, rise, MathF.Cos(angle) * drift, MathF.Sin(angle) * drift);
            for (var k = 0; k < 4; k++)
            {
                var x = (k & 1) == 0 ? -1f : 1f;
                var y = k < 2 ? -1f : 1f;
                var v = c * 4 + k;
                positions[v] = centre;
                corners[v] = new Vector3(x, y, size);
                uvs[v] = new Vector2(x * 0.5f + 0.5f, 0.5f - y * 0.5f);
                custom[v] = parameters;
            }

            var i = c * 6;
            var b = c * 4;
            indices[i] = b;
            indices[i + 1] = b + 1;
            indices[i + 2] = b + 2;
            indices[i + 3] = b + 1;
            indices[i + 4] = b + 3;
            indices[i + 5] = b + 2;
        }

        if (_surface is null)
            Mesh.AddSurface(_surface = new MeshSurface());
        _surface.Positions = positions;
        _surface.Normals = corners;
        _surface.UVs = uvs;
        _surface.Indices = indices;
        _surface.Custom0 = custom;

        // Every card at its largest, its highest and drifted farthest (rotation about Y included).
        var reach = cardSize * 1.25f * MathF.Max(material.Growth, 1f) * 0.75f + farthest;
        var horizontal = MathF.Sqrt(extents.X * extents.X + extents.Z * extents.Z) + reach;
        Mesh.CustomBounds = new Aabb(new Vector3(-horizontal, -extents.Y - reach, -horizontal),
            new Vector3(horizontal, extents.Y + reach + material.Rise * 1.2f, horizontal));
    }

    // A small LCG in [0, 1): the same cards on every machine.
    private static float Next(ref uint state)
    {
        state = state * 1664525u + 1013904223u;
        return (state >> 8) / 16777216f;
    }
}
