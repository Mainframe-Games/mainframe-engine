using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

using Color = System.Drawing.Color;
using Cube = (int X, int Y, int Z);

/// <summary>
/// Makes the stand-in of a cell that is not loaded (docs/engine/world-streaming.md#far-cells): one mesh of all that does not move in it. What is closer together than the detail becomes one, so
/// that the pieces of a house grow together and a lamp is gone, and the rest is simplified.
/// </summary>
/// <param name="detail">What is smaller is lost, in metres.</param>
internal sealed class FarCellBaker(float detail)
{
    private const float GroundSpacing = 4f; // metres between the vertices of a terrain
    private const float SkirtDepth = 4f;

    // How a material without textures looks, but for its colour, which goes to the vertices: all of one look are one draw.
    private readonly record struct Look(float Metallic, float Roughness, float Specular, float Shininess, Color Emission, float EmissionEnergy, ShadingMode Shading, CullMode Cull);

    private readonly record struct Corner(Cube Place, Cube Normal, Vector2I Uv, uint Color);

    /// <summary>The vertices and triangles of one material.</summary>
    private sealed class Part
    {
        public readonly Dictionary<Corner, int> Numbers = [];
        public readonly List<Corner> Corners = [];
        public readonly List<Vector3> Normals = [];
        public readonly List<Vector2> Uvs = [];
        public readonly List<int> Indices = [];
        public readonly HashSet<(int, int, int)> Seen = [];
    }

    private readonly Dictionary<Look, StandardMaterial3D> _plain = [];

    /// <summary>The stand-in of some entities, or null if nothing of them is seen from far away.</summary>
    /// <param name="world">Their world.</param>
    /// <param name="entities">The entities.</param>
    /// <param name="center">What the vertices are relative to.</param>
    public ArrayMesh? Bake(World world, List<Entity> entities, WorldPosition center)
    {
        var parts = new Dictionary<StandardMaterial3D, Part>(ReferenceEqualityComparer.Instance);
        var order = new List<StandardMaterial3D>();
        var grounds = new List<MeshSurface>();
        var places = new Dictionary<Cube, (Vector3 Sum, int Count)>();
        foreach (var entity in entities)
        {
            if (world.TryGet<Terrain>(entity, out var terrain))
            {
                if (EntityPlace.TryNext(world, entity, out var corner, out var its, drawn: false))
                    AddTerrain(terrain, corner.Translation + its.RelativeTo(center.Cell) - center.Offset);
                continue;
            }

            if (!world.TryGet<MeshInstance>(entity, out var instance) || !instance.Visible || instance.Mesh.Value is not { } mesh || world.Has<FacesCamera>(entity)
                || (world.TryGet<VisibilityRange>(entity, out var range) && range.End > 0f) || !EntityPlace.TryNext(world, entity, out var global, out var cell, drawn: false))
                continue;
            var transform = global.ToTransform3D();
            transform.Origin += cell.RelativeTo(center.Cell) - center.Offset;
            var model = transform.ToMatrix4x4();
            for (var i = 0; i < mesh.SurfaceCount; i++)
            {
                if ((instance.Material.Value ?? mesh.GetSurfaceMaterial(i) ?? StandardMaterial3D.Default) is not StandardMaterial3D material || !IsSolid(material))
                    continue;
                var color = Vector4.One;
                if (HasNoTexture(material))
                {
                    color = ToVector(material.AlbedoColor);
                    material = Plain(material);
                }

                Add(PartOf(material), places, mesh.GetSurface(i), model, color, hasUvs: !HasNoTexture(material));
            }
        }

        var result = new ArrayMesh();
        foreach (var material in order)
        {
            if (Finish(parts[material], places, material) is { } surface)
                result.AddSurface(surface);
        }

        foreach (var ground in grounds)
            result.AddSurface(ground);
        return result.SurfaceCount > 0 ? result : null;

        Part PartOf(StandardMaterial3D material)
        {
            if (!parts.TryGetValue(material, out var part))
            {
                parts.Add(material, part = new Part());
                order.Add(material);
            }

            return part;
        }

        void AddTerrain(in Terrain terrain, Vector3 corner)
        {
            if (terrain is { Visible: true, Data.Value: { } data })
                grounds.Add(Ground(data, terrain.Material.Value, terrain.WaterMaterial.Value, corner));
        }
    }

    // A terrain with a vertex every few metres, coloured by what it is painted with, and an edge that hangs down where the next one is finer.
    private MeshSurface Ground(TerrainData data, Material? material, Material? water, Vector3 corner)
    {
        var heights = data.Heights; // the water where there is some
        var bed = data.BedHeights;
        var wet = ToVector(((water as WaterMaterial3D) ?? TerrainGround.DefaultWaterMaterial).ScatterColor);
        var all = data.VerticesPerSide - 1;
        var step = 1;
        while (all / step > Math.Clamp(data.SizeMeters / GroundSpacing, 16, 128) && all % (step * 2) == 0)
            step *= 2;
        var quads = all / step;
        var side = quads + 1;
        var look = data.Profile == TerrainProfile.Realistic ? TerrainMacroTexture.Bake(data, material, Math.Max(quads, 2)) : null;
        var palette = material as TerrainMaterial3D ?? TerrainMaterial3D.CreateDefault();

        var positions = new Vector3[(side * side) + (side * 4)];
        var colors = new Vector4[positions.Length];
        for (var z = 0; z < side; z++)
        {
            for (var x = 0; x < side; x++)
            {
                var (i, j) = (x * step, z * step);
                var at = new Vector3(i * data.VertexSpacing, heights[(j * (all + 1)) + i], j * data.VertexSpacing);
                positions[(z * side) + x] = corner + at;
                colors[(z * side) + x] = at.Y - bed[(j * (all + 1)) + i] > 0.1f ? wet : ColorAt(at.X, at.Z);
            }
        }

        var indices = new List<int>(((quads * quads) + (quads * 4)) * 6);
        for (var z = 0; z < quads; z++)
        {
            for (var x = 0; x < quads; x++)
            {
                var a = (z * side) + x;
                indices.AddRange([a, a + side, a + 1, a + 1, a + side, a + side + 1]);
            }
        }

        var normals = MeshGeometry.ComputeSmoothNormals(positions.AsSpan(0, side * side).ToArray(), [.. indices]);
        Array.Resize(ref normals, positions.Length);
        var next = side * side;
        for (var edge = 0; edge < 4; edge++)
        {
            for (var i = 0; i < side; i++)
            {
                var above = Edge(edge, i);
                (positions[next + i], normals[next + i], colors[next + i]) = (positions[above] - (Vector3.UnitY * SkirtDepth), normals[above], colors[above]);
                if (i == quads)
                    continue;
                var beside = Edge(edge, i + 1);
                indices.AddRange([above, beside, next + i, beside, next + i + 1, next + i]);
            }

            next += side;
        }

        return new MeshSurface(positions, normals, [], [.. indices], Plain(new StandardMaterial3D { Roughness = 0.9f })) { Colors = colors };

        // Along each edge so that the quads below it face outwards.
        int Edge(int edge, int i) => edge switch
        {
            0 => i,
            1 => (quads * side) + quads - i,
            2 => (quads - i) * side,
            _ => (i * side) + quads,
        };

        Vector4 ColorAt(float x, float z)
        {
            if (look is null)
                return ToVector(palette.ColorOf(data.GetSurface(CellAt(x), CellAt(z))));
            var linear = look.AlbedoAt(x, z);
            return new Vector4(Encode(linear.X), Encode(linear.Y), Encode(linear.Z), 1f);
        }

        int CellAt(float metres) => Math.Clamp((int)(metres / data.CellSize), 0, data.CellsPerSide - 1);

        static float Encode(float v) => v <= 0.0031308f ? v * 12.92f : (1.055f * MathF.Pow(v, 1f / 2.4f)) - 0.055f;
    }

    private static Vector4 ToVector(Color color) => new Vector4(color.R, color.G, color.B, 255f) / 255f;

    private static bool IsSolid(StandardMaterial3D material) =>
        material is { Transparency: not AlphaMode.Blend, NoDepthTest: false, BillboardMode: BillboardMode.Disabled };

    private static bool HasNoTexture(StandardMaterial3D material) =>
        material is { AlbedoTexture: null, NormalTexture: null, OrmTexture: null, EmissionTexture: null };

    private StandardMaterial3D Plain(StandardMaterial3D material)
    {
        var look = new Look(material.Metallic, material.Roughness, material.Specular, material.Shininess, material.EmissionColor, material.EmissionEnergy, material.ShadingMode,
            material.RenderState.EffectiveCull);
        if (_plain.TryGetValue(look, out var plain))
            return plain;
        plain = new StandardMaterial3D
        {
            AlbedoColor = Color.White,
            VertexColorUseAsAlbedo = true,
            Metallic = look.Metallic,
            Roughness = look.Roughness,
            Specular = look.Specular,
            Shininess = look.Shininess,
            EmissionColor = look.Emission,
            EmissionEnergy = look.EmissionEnergy,
            ShadingMode = look.Shading,
            CullMode = look.Cull,
        };
        _plain.Add(look, plain);
        return plain;
    }

    private void Add(Part part, Dictionary<Cube, (Vector3 Sum, int Count)> places, MeshSurface surface, Matrix4x4 model, Vector4 color, bool hasUvs)
    {
        if (surface.IsSkinned || surface.VertexCount == 0)
            return;
        var scale = MathF.Sqrt(MathF.Max(Row(model, 0).LengthSquared(), MathF.Max(Row(model, 1).LengthSquared(), Row(model, 2).LengthSquared())));
        var indices = surface.Indices;
        foreach (var level in surface.Lods)
        {
            if (level.Error * scale > detail)
                break;
            (surface, indices) = level.Geometry is { } geometry ? (geometry, geometry.Indices) : (surface, level.Indices);
        }

        var positions = surface.Positions;
        var normals = surface.Normals.Length == positions.Length ? surface.Normals : MeshGeometry.ComputeSmoothNormals(positions, surface.Indices);
        if (!Matrix4x4.Invert(model, out var inverse))
            return; // flat
        var forNormals = Matrix4x4.Transpose(inverse);
        var numbers = new int[positions.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var position = Vector3.Transform(positions[i], model);
            var normal = Vector3.Normalize(Vector3.TransformNormal(normals[i], forNormals));
            var uv = hasUvs && surface.UVs.Length == positions.Length ? surface.UVs[i] : default;
            var place = Round(position / detail);
            ref var at = ref CollectionsMarshal.GetValueRefOrAddDefault(places, place, out _);
            at = (at.Sum + position, at.Count + 1);

            var own = surface.Colors.Length == positions.Length ? surface.Colors[i] * color : color;
            var corner = new Corner(place, Round(normal * 2f), new Vector2I((int)MathF.Round(uv.X * 16f), (int)MathF.Round(uv.Y * 16f)), MeshVertexExt.PackColor(own));
            if (!part.Numbers.TryGetValue(corner, out var number))
            {
                part.Numbers.Add(corner, number = part.Corners.Count);
                part.Corners.Add(corner);
                part.Normals.Add(Vector3.Zero);
                part.Uvs.Add(uv);
            }

            part.Normals[number] += normal;
            numbers[i] = number;
        }

        var mirrored = model.GetDeterminant() < 0f;
        for (var i = 0; i + 2 < indices.Length; i += 3)
        {
            var (a, b, c) = (numbers[indices[i]], numbers[indices[i + 1]], numbers[indices[i + 2]]);
            if (mirrored)
                (b, c) = (c, b);
            var (pa, pb, pc) = (part.Corners[a].Place, part.Corners[b].Place, part.Corners[c].Place);
            if (pa == pb || pb == pc || pc == pa)
                continue;
            while (a > b || a > c) // the same triangle always begins with the same corner
                (a, b, c) = (b, c, a);
            if (part.Seen.Add((a, b, c)))
                part.Indices.AddRange([a, b, c]);
        }
    }

    private MeshSurface? Finish(Part part, Dictionary<Cube, (Vector3 Sum, int Count)> places, StandardMaterial3D material)
    {
        if (part.Indices.Count == 0)
            return null;
        var positions = new Vector3[part.Corners.Count];
        var normals = new Vector3[positions.Length];
        for (var i = 0; i < positions.Length; i++)
        {
            var (sum, count) = places[part.Corners[i].Place];
            positions[i] = sum / count;
            normals[i] = part.Normals[i].LengthSquared() > 1e-6f ? Vector3.Normalize(part.Normals[i]) : Vector3.UnitY;
        }

        var indices = MeshSimplifier.IsAvailable ? Simplify(positions, normals, part.Indices) : [.. part.Indices];

        var (used, compact) = Compact(indices);
        var plain = HasNoTexture(material);
        var result = new MeshSurface([.. used.Select(i => positions[i])], [.. used.Select(i => normals[i])], plain ? [] : [.. used.Select(i => part.Uvs[i])], compact, material);
        if (used.Exists(i => part.Corners[i].Color != MeshVertexExt.White))
            result.Colors = [.. used.Select(i => Unpack(part.Corners[i].Color))];
        return result;
    }

    // What faces another way is simplified on its own: the two sides of a thin wall lie on each other by now, and the simplifier leaves edges with more than two triangles alone.
    private int[] Simplify(Vector3[] positions, Vector3[] normals, List<int> indices)
    {
        var sides = new List<int>[6];
        for (var i = 0; i < indices.Count; i += 3)
        {
            var (a, b, c) = (indices[i], indices[i + 1], indices[i + 2]);
            var facing = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
            var size = Vector3.Abs(facing);
            var axis = size.X > size.Y && size.X > size.Z ? 0 : size.Y > size.Z ? 1 : 2;
            (sides[(axis * 2) + (facing[axis] < 0f ? 1 : 0)] ??= []).AddRange([a, b, c]);
        }

        var result = new List<int>(indices.Count);
        foreach (var side in sides)
        {
            if (side is null)
                continue;
            var (used, simple) = Compact(side); // it also leaves places alone that other vertices, of no triangle here, are at
            foreach (var level in MeshSimplifier.GenerateLods(new MeshSurface([.. used.Select(i => positions[i])], [.. used.Select(i => normals[i])], [], simple)))
            {
                if (level.Error <= detail)
                    simple = level.Indices;
            }

            result.AddRange(simple.Select(i => used[i]));
        }

        return [.. result];
    }

    // The vertices that triangles use, and the triangles by their place among those.
    private static (List<int> Used, int[] Indices) Compact(IReadOnlyList<int> indices)
    {
        var numbers = new Dictionary<int, int>();
        var used = new List<int>();
        var result = new int[indices.Count];
        for (var i = 0; i < result.Length; i++)
        {
            if (!numbers.TryGetValue(indices[i], out var number))
            {
                numbers.Add(indices[i], number = used.Count);
                used.Add(indices[i]);
            }

            result[i] = number;
        }

        return (used, result);
    }

    private static Vector4 Unpack(uint color) => new Vector4(color & 0xFF, (color >> 8) & 0xFF, (color >> 16) & 0xFF, color >> 24) / 255f;

    private static Vector3 Row(Matrix4x4 m, int row) => new(m[row, 0], m[row, 1], m[row, 2]);

    private static Cube Round(Vector3 value) => ((int)MathF.Round(value.X), (int)MathF.Round(value.Y), (int)MathF.Round(value.Z));
}
