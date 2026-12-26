using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Trees;

namespace MainframeEngine;

/// <summary>One level of <see cref="TreeVoxels"/>: cubes of one size.</summary>
/// <param name="CellSize">The side of a cube in m.</param>
/// <param name="First">The first of its cubes.</param>
/// <param name="Count">How many.</param>
internal readonly record struct TreeVoxelLevel(float CellSize, int First, int Count);

/// <summary>
/// A tree as cubes of 5 to 40 cm, each with a colour, a normal and an occlusion of its own (docs/worlds/voxel-trees.md): what <see cref="VoxelTreeRenderer"/> draws from where
/// the cubes are about a pixel. Made on the CPU from the finest mesh, by <see cref="TreeVoxelBaker"/>.
/// </summary>
internal sealed class TreeVoxels(Vector3 origin, Aabb bounds, TreeVoxelLevel[] levels, uint[] data)
{
    /// <summary>The corner the cubes are counted from.</summary>
    public Vector3 Origin { get; } = origin;

    public Aabb Bounds { get; } = bounds;

    /// <summary>Finest first, each with cubes twice as large as the one before.</summary>
    public TreeVoxelLevel[] Levels { get; } = levels;

    /// <summary>
    /// Two words a cube. First: its place in cubes from <see cref="Origin"/>, 10 bits each for x, y and z. Second: the square root of the linear colour (5, 6 and 5 bits),
    /// the normal (octahedral, 5 bits each), the occlusion (5 bits) and whether it is of a leaf (the last bit).
    /// </summary>
    public uint[] Data { get; } = data;
}

/// <summary>Makes <see cref="TreeVoxels"/>.</summary>
internal static class TreeVoxelBaker
{
    /// <summary>The side of the finest cubes in m; those of a tree of more than 51 m are larger.</summary>
    public const float FinestCell = 0.05f;

    public const int LevelCount = 4;

    // Samples of a surface as large as the side of a finest cube.
    private const float SamplesPerCell = 5f;

    private const int GridBits = 10;

    private struct Sum
    {
        public Vector3 Color;
        public Vector3 Normal;
        public float Occlusion;
        public float Leaf; // m² of leaves
        public float Area; // m² of all
    }

    /// <summary><see cref="Bake"/> through the bake cache.</summary>
    public static TreeVoxels BakeCached(Mesh mesh, Material? bark, Material? leaves)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        using var hash = TreeBakeCache.Hasher("voxels-1");
        TreeImpostorBaker.AddLook(hash, mesh, bark, leaves);
        var entry = TreeBakeCache.Name(hash, "voxels");
        if (Load(entry) is { } cached)
            return cached;
        var voxels = Bake(mesh, bark, leaves);
        TreeBakeCache.Write(entry, writer =>
        {
            Write(writer, voxels.Origin);
            Write(writer, voxels.Bounds.Min);
            Write(writer, voxels.Bounds.Max);
            writer.Write(voxels.Levels.Length);
            foreach (var level in voxels.Levels)
            {
                writer.Write(level.CellSize);
                writer.Write(level.First);
                writer.Write(level.Count);
            }

            TreeBakeCache.WriteBytes(writer, MemoryMarshal.AsBytes<uint>(voxels.Data).ToArray());
        });
        return voxels;
    }

    /// <summary>
    /// The cubes of <paramref name="mesh"/>, whose first surface is drawn with <paramref name="bark"/> and the others with <paramref name="leaves"/>. Points all over its
    /// triangles that pass the alpha test add their colour, normal, occlusion and area to the cube they are in, on every level. Bark is solid: a cube with some is kept. A
    /// cube of leaves is kept as often as leaves of that area, lying anyhow, would hide what is behind them, so a crown lets as much light through as its mesh does.
    /// Deterministic.
    /// </summary>
    public static TreeVoxels Bake(Mesh mesh, Material? bark, Material? leaves)
    {
        ArgumentNullException.ThrowIfNull(mesh);
        var bounds = Aabb.Empty;
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            if (mesh.GetSurface(s).IndexCount > 0)
                bounds = bounds.Merge(mesh.GetSurface(s).Bounds);
        }

        if (bounds.IsEmpty)
            return new TreeVoxels(Vector3.Zero, Aabb.Empty, [], []);
        var largest = MathF.Max(bounds.Size.X, MathF.Max(bounds.Size.Y, bounds.Size.Z));
        var finest = MathF.Max(FinestCell, largest / ((1 << GridBits) - 2));
        var origin = bounds.Min - new Vector3(finest * 0.5f);

        var sums = new Dictionary<uint, Sum>[LevelCount];
        for (var l = 0; l < LevelCount; l++)
            sums[l] = [];
        var textures = new Dictionary<Texture2D, BakeTexture>(ReferenceEqualityComparer.Instance);
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            var surface = mesh.GetSurface(s);
            if (surface.IndexCount > 0)
                Add(surface, TreeImpostorBaker.BakeMaterialOf(mesh.GetSurfaceMaterial(s) ?? (s == 0 ? bark : leaves), textures, s > 0), origin, finest, sums);
        }

        var levels = new TreeVoxelLevel[LevelCount];
        var data = new List<uint>();
        for (var l = 0; l < LevelCount; l++)
        {
            var first = data.Count / 2;
            var cell = finest * (1 << l);
            var kept = new HashSet<uint>();
            foreach (var (key, sum) in sums[l])
            {
                if (Keeps(key, sum, cell))
                    kept.Add(key);
            }

            foreach (var key in kept.Order())
            {
                if (IsHidden(key, kept))
                    continue;
                data.Add(key);
                data.Add(Pack(sums[l][key]));
            }

            levels[l] = new TreeVoxelLevel(cell, first, data.Count / 2 - first);
        }

        return new TreeVoxels(origin, bounds, levels, [.. data]);
    }

    private static void Add(MeshSurface surface, in BakeMaterial material, Vector3 origin, float finest, Dictionary<uint, Sum>[] sums)
    {
        var (positions, normals, uvs, indices) = (surface.Positions, surface.Normals, surface.UVs, surface.Indices);
        var ao = surface.Custom0.Length == positions.Length ? surface.Custom0 : null;
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            int i0 = indices[t], i1 = indices[t + 1], i2 = indices[t + 2];
            Vector3 p0 = positions[i0], p1 = positions[i1], p2 = positions[i2];
            var area = 0.5f * Vector3.Cross(p1 - p0, p2 - p0).Length();
            if (area <= 1e-9f)
                continue;
            var count = Math.Max(1, (int)MathF.Ceiling(area / (finest * finest) * SamplesPerCell));
            var share = area / count;
            var lod = 0f;
            if (material.Albedo is { } image)
            {
                // The level whose texels are as far apart as the samples.
                var (u, v) = (uvs[i1] - uvs[i0], uvs[i2] - uvs[i0]);
                var texels = 0.5f * MathF.Abs(u.X * v.Y - u.Y * v.X) * image.Width * image.Height;
                lod = 0.5f * MathF.Log2(MathF.Max(texels / count, 1f));
            }

            for (var k = 0; k < count; k++)
            {
                // An R2 sequence, folded into the triangle.
                var a = Fraction(0.5f + (k + 1) * 0.7548776662466927);
                var b = Fraction(0.5f + (k + 1) * 0.5698402909980532);
                if (a + b > 1f)
                    (a, b) = (1f - a, 1f - b);
                var c = 1f - a - b;
                var color = material.Tint;
                if (material.Albedo is { } texture)
                {
                    var uv = c * uvs[i0] + a * uvs[i1] + b * uvs[i2];
                    var texel = texture.Sample(uv.X, uv.Y, lod);
                    if (texel.A < material.Cutoff)
                        continue;
                    color *= new Vector3(texel.R, texel.G, texel.B);
                }

                var place = (c * p0 + a * p1 + b * p2 - origin) / finest;
                var normal = c * normals[i0] + a * normals[i1] + b * normals[i2];
                var occlusion = ao is null ? 1f : c * ao[i0].W + a * ao[i1].W + b * ao[i2].W;
                int x = (int)place.X, y = (int)place.Y, z = (int)place.Z;
                for (var l = 0; l < sums.Length; l++)
                {
                    ref var sum = ref CollectionsMarshal.GetValueRefOrAddDefault(sums[l], Key(x >> l, y >> l, z >> l), out _);
                    sum.Color += color * share;
                    sum.Normal += normal * share;
                    sum.Occlusion += (occlusion > 0f ? Math.Min(occlusion, 1f) : 1f) * share;
                    sum.Leaf += material.Mask * share;
                    sum.Area += share;
                }
            }
        }
    }

    private static float Fraction(double x) => (float)(x - Math.Floor(x));

    private static uint Key(int x, int y, int z) => (uint)x | ((uint)y << GridBits) | ((uint)z << (2 * GridBits));

    private static bool Keeps(uint key, in Sum sum, float cell)
    {
        var face = cell * cell;
        if (sum.Area - sum.Leaf > 0.1f * face)
            return true;
        var opacity = 1f - MathF.Exp(-0.7f * sum.Area / face);
        var h = (key ^ (key >> 15)) * 0x2C1B3C6Du;
        h = (h ^ (h >> 12)) * 0x297A2D39u;
        return (h ^ (h >> 15)) * (1f / 4294967296f) < opacity;
    }

    // Behind six others, whichever side it is seen from.
    private static bool IsHidden(uint key, HashSet<uint> kept)
    {
        const uint mask = (1u << GridBits) - 1;
        uint x = key & mask, y = (key >> GridBits) & mask, z = (key >> (2 * GridBits)) & mask;
        if (x is 0 or mask || y is 0 or mask || z is 0 or mask)
            return false;
        const uint dy = 1u << GridBits, dz = 1u << (2 * GridBits);
        return kept.Contains(key - 1) && kept.Contains(key + 1) && kept.Contains(key - dy) && kept.Contains(key + dy) && kept.Contains(key - dz) && kept.Contains(key + dz);
    }

    private static uint Pack(in Sum sum)
    {
        var scale = 1f / sum.Area;
        return Pack(sum.Color * scale, sum.Normal, sum.Occlusion * scale, sum.Leaf > 0.5f * sum.Area);
    }

    /// <summary>The second word of a cube: see <see cref="TreeVoxels.Data"/>.</summary>
    internal static uint Pack(Vector3 linear, Vector3 normal, float occlusion, bool leaf)
    {
        var color = Vector3.SquareRoot(Vector3.Clamp(linear, Vector3.Zero, Vector3.One));
        var n = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : Vector3.UnitY;
        n /= MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z);
        var oct = n.Y >= 0f
            ? new Vector2(n.X, n.Z)
            : new Vector2((1f - MathF.Abs(n.Z)) * (n.X >= 0f ? 1f : -1f), (1f - MathF.Abs(n.X)) * (n.Z >= 0f ? 1f : -1f));
        return Bits(color.X, 31) | (Bits(color.Y, 63) << 5) | (Bits(color.Z, 31) << 11) |
               (Bits(oct.X * 0.5f + 0.5f, 31) << 16) | (Bits(oct.Y * 0.5f + 0.5f, 31) << 21) |
               (Bits(occlusion, 31) << 26) | (leaf ? 1u << 31 : 0u);
    }

    private static uint Bits(float value, uint most) => (uint)(Math.Clamp(value, 0f, 1f) * most + 0.5f);

    private static void Write(BinaryWriter writer, Vector3 v)
    {
        writer.Write(v.X);
        writer.Write(v.Y);
        writer.Write(v.Z);
    }

    private static Vector3 ReadVector(BinaryReader reader) => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

    private static TreeVoxels? Load(string entry)
    {
        using var reader = TreeBakeCache.TryRead(entry);
        if (reader is null)
            return null;
        try
        {
            var origin = ReadVector(reader);
            var bounds = new Aabb(ReadVector(reader), ReadVector(reader));
            var levels = new TreeVoxelLevel[Math.Clamp(reader.ReadInt32(), 0, LevelCount)];
            var count = 0;
            for (var l = 0; l < levels.Length; l++)
            {
                levels[l] = new TreeVoxelLevel(reader.ReadSingle(), reader.ReadInt32(), reader.ReadInt32());
                if (levels[l].First != count)
                    return null;
                count += levels[l].Count;
            }

            var bytes = TreeBakeCache.ReadBytes(reader);
            return bytes.Length == count * 2 * sizeof(uint) ? new TreeVoxels(origin, bounds, levels, MemoryMarshal.Cast<byte, uint>(bytes).ToArray()) : null;
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidDataException or IOException)
        {
            return null;
        }
    }
}
