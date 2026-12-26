using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A mesh as points with a colour, a normal and an area each, for the voxels of the <see cref="VoxelGi"/>: several levels, each with cells twice as large as the one before.
/// The words are those of a cube of <see cref="TreeVoxels"/>, with a quarter of the area over that of a side of the cell where it has the occlusion.
/// </summary>
internal sealed class GiPoints(Vector3 origin, Aabb bounds, TreeVoxelLevel[] levels, uint[] data)
{
    /// <summary>The points that a group of the kernel takes; levels are filled up to whole blocks with points of no area.</summary>
    public const int Block = 64;

    private const float FinestCell = 0.25f;
    private const int LevelCount = 6;
    private const int GridMax = 1022; // 10 bits an axis

    private struct Sum
    {
        public Vector3 Color, Normal;
        public float Area, Leaf;
    }

    /// <summary>The corner the cells are counted from.</summary>
    public Vector3 Origin { get; } = origin;

    public Aabb Bounds { get; } = bounds;

    /// <summary>Finest first.</summary>
    public TreeVoxelLevel[] Levels { get; } = levels;

    /// <summary>Two words a point.</summary>
    public uint[] Data { get; } = data;

    /// <summary>The coarsest level whose cells are no larger than <paramref name="size"/>, or the finest.</summary>
    public TreeVoxelLevel Pick(float size)
    {
        var picked = Levels.Length > 0 ? Levels[0] : default;
        foreach (var level in Levels)
        {
            if (level.CellSize <= size)
                picked = level;
        }

        return picked;
    }

    /// <summary>The points of <paramref name="mesh"/>, whose surfaces have the colour, share that is not transparent, and kind that <paramref name="look"/> says. Deterministic.</summary>
    public static GiPoints Make(Mesh mesh, Func<int, (Vector3 Color, float Coverage, bool Leaf)> look)
    {
        var bounds = Aabb.Empty;
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            if (mesh.GetSurface(s).IndexCount > 0)
                bounds = bounds.Merge(mesh.GetSurface(s).Bounds);
        }

        if (bounds.IsEmpty)
            return new GiPoints(Vector3.Zero, Aabb.Empty, [], []);
        var largest = MathF.Max(bounds.Size.X, MathF.Max(bounds.Size.Y, bounds.Size.Z));
        var cell = MathF.Max(FinestCell, largest / GridMax);
        var origin = bounds.Min - new Vector3(cell * 0.5f);
        var sums = new Dictionary<uint, Sum>();
        for (var s = 0; s < mesh.SurfaceCount; s++)
        {
            var surface = mesh.GetSurface(s);
            var (color, coverage, leaf) = look(s);
            if (coverage > 0f)
                Add(sums, surface.Positions, surface.Indices, color, coverage, leaf, origin, cell);
        }

        var levels = new List<TreeVoxelLevel>();
        var data = new List<uint>();
        for (var l = 0; l < LevelCount && sums.Count > 0; l++)
        {
            var first = data.Count / 2;
            foreach (var key in sums.Keys.Order())
            {
                data.Add(key);
                data.Add(Pack(sums[key], cell));
            }

            while (data.Count / 2 % Block != 0)
            {
                data.Add(0);
                data.Add(0);
            }

            levels.Add(new TreeVoxelLevel(cell, first, data.Count / 2 - first));
            if (sums.Count == 1)
                break;
            sums = Coarser(sums);
            cell *= 2f;
        }

        return new GiPoints(origin, bounds, [.. levels], [.. data]);
    }

    private static void Add(Dictionary<uint, Sum> sums, ReadOnlySpan<Vector3> positions, ReadOnlySpan<int> indices, Vector3 color, float coverage, bool leaf, Vector3 origin, float cell)
    {
        for (var t = 0; t + 2 < indices.Length; t += 3)
        {
            var (a, b, c) = (positions[indices[t]], positions[indices[t + 1]], positions[indices[t + 2]]);
            var normal = Vector3.Cross(b - a, c - a);
            var twice = normal.Length();
            if (!(twice > 1e-12f))
                continue;
            normal /= twice;

            // As many on each side as cover it with half a cell between them.
            var longest = MathF.Sqrt(MathF.Max((b - a).LengthSquared(), MathF.Max((c - b).LengthSquared(), (a - c).LengthSquared())));
            var n = (int)Math.Clamp(MathF.Ceiling(longest / (cell * 0.5f)), 1f, 4096f);
            var area = twice * 0.5f * coverage / ((float)n * n);
            var (u, v) = ((b - a) / n, (c - a) / n);
            for (var i = 0; i < n; i++)
            {
                for (var j = 0; j < n - i; j++)
                {
                    Put(a + u * (i + 1f / 3f) + v * (j + 1f / 3f));
                    if (j < n - i - 1)
                        Put(a + u * (i + 2f / 3f) + v * (j + 2f / 3f));
                }
            }

            void Put(Vector3 p)
            {
                p = (p - origin) / cell;
                var key = (uint)Math.Clamp((int)p.X, 0, 1023) | ((uint)Math.Clamp((int)p.Y, 0, 1023) << 10) | ((uint)Math.Clamp((int)p.Z, 0, 1023) << 20);
                ref var sum = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(sums, key, out _);
                sum.Color += color * area;
                sum.Normal += normal * area;
                sum.Area += area;
                sum.Leaf += leaf ? area : 0f;
            }
        }
    }

    private static Dictionary<uint, Sum> Coarser(Dictionary<uint, Sum> sums)
    {
        var result = new Dictionary<uint, Sum>();
        foreach (var (key, sum) in sums)
        {
            var half = (key >> 1) & 0x1FF7FDFF; // each axis by itself: without the bit of the next one
            ref var into = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(result, half, out _);
            into.Color += sum.Color;
            into.Normal += sum.Normal;
            into.Area += sum.Area;
            into.Leaf += sum.Leaf;
        }

        return result;
    }

    private static uint Pack(in Sum sum, float cell) => TreeVoxelBaker.Pack(sum.Color / sum.Area, sum.Normal, MathF.Max(sum.Area / (4f * cell * cell), 0.51f / 31f), sum.Leaf > 0.5f * sum.Area);
}
