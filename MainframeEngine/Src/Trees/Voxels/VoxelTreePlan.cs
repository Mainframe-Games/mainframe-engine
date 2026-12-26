using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>The trees of one species variant in one chunk that are drawn as cubes from <see cref="TreeStandSettings.VoxelDistance"/> on.</summary>
internal sealed class VoxelTreeBatch
{
    public required TreeVoxels Voxels { get; init; }

    /// <summary>Where the trees stand, in the space of the forest.</summary>
    public required Transform3D[] Places { get; set; }

    /// <summary>What is around them all, that of the meshes, so that a chunk switches from one to the other as a whole.</summary>
    public required Aabb Bounds { get; init; }

    public Material? Bark { get; init; }
    public Material? Leaves { get; init; }

    /// <summary>How tall the species is (m, before the scale of a tree): distances are to the nearest point of that line, as those of the meshes.</summary>
    public float Height { get; init; }

    /// <summary>Whether each tree switches by itself, as its meshes do.</summary>
    public bool PerTree { get; init; }
}

/// <summary>Those of <see cref="TreeStand.Voxels"/> that are in one chunk.</summary>
/// <param name="Chunk">Which.</param>
/// <param name="Around">What holds them, and every point that distances are measured to.</param>
/// <param name="First">The first of them.</param>
/// <param name="Count">How many there are.</param>
internal readonly record struct VoxelTreeChunk(Vector2I Chunk, Aabb Around, int First, int Count);

/// <summary>A forest with trees drawn as cubes, where it is this frame.</summary>
internal readonly record struct VoxelForest(TreeStand Stand, Matrix4x4 Model);

/// <summary>What the shaders know of a tree: <c>VoxelTree</c> in <c>include/voxel_trees.slang</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct VoxelTreeRow
{
    public Vector4 Row0, Row1, Row2, Row3, Tint, Translucency;
    public uint First, Count, Unused0, Unused1;
}

/// <summary>
/// Which trees of the <see cref="VoxelForest"/>s a camera sees as cubes, nearest first, and which size of cube each has (docs/worlds/voxel-trees.md). Allocates nothing
/// once it has grown.
/// </summary>
internal sealed class VoxelTreePlan
{
    /// <summary>The most trees of a view: what is left of an id beside <see cref="CubeBits"/>.</summary>
    public const int MaxTrees = 4095;

    /// <summary>A level with more cubes than this many bits count is not used.</summary>
    public const int CubeBits = 20;

    /// <summary>The finest cubes that are at least this many pixels large are drawn.</summary>
    public const float MinPixels = 1.5f;

    private float[] _distances = [];
    private VoxelTreeRow[] _rows = [];
    private int _count;

    /// <summary>What the last <see cref="Build"/> found.</summary>
    public ReadOnlySpan<VoxelTreeRow> Rows => _rows.AsSpan(0, Math.Min(_count, MaxTrees));

    /// <summary>All their cubes together.</summary>
    public long Cubes { get; private set; }

    /// <param name="forests">The forests.</param>
    /// <param name="first">Where the cubes of a tree start in the buffer of all; the largest number for one that is not there.</param>
    /// <param name="camera">Where the camera is.</param>
    /// <param name="frustum">What it sees.</param>
    /// <param name="pixels">How many pixels large a length of 1 m is at a distance of 1 m.</param>
    /// <param name="origin">What the rows' places are relative to (<see cref="World3D.RenderOrigin"/>).</param>
    public void Build(List<VoxelForest> forests, Dictionary<TreeVoxels, uint> first, Vector3 camera, in Frustum frustum, float pixels, Vector3 origin)
    {
        (_count, Cubes) = (0, 0);
        foreach (var forest in CollectionsMarshal.AsSpan(forests))
        {
            var settings = forest.Stand.Settings;
            var (begin, end) = settings.VoxelRange;
            var fade = MathF.Max(settings.LodFadeMargin, 0f);
            var (near, far) = (MathF.Max(begin - fade, 0f), end > 0f ? end + fade : float.PositiveInfinity);
            foreach (ref readonly var chunk in CollectionsMarshal.AsSpan(forest.Stand.VoxelChunks))
            {
                var around = chunk.Around.Transform(forest.Model);
                if (Vector3.Distance(camera, Vector3.Clamp(camera, around.Min, around.Max)) > far
                    || Vector3.Max(camera - around.Min, around.Max - camera).Length() < near || !frustum.Intersects(around))
                    continue;
                foreach (var batch in CollectionsMarshal.AsSpan(forest.Stand.Voxels).Slice(chunk.First, chunk.Count))
                {
                    var bounds = batch.Bounds.Transform(forest.Model);
                    if (!frustum.Intersects(bounds) || !first.TryGetValue(batch.Voxels, out var start) || start == uint.MaxValue)
                        continue;
                    var margin = batch.PerTree ? fade : 0f;
                    var middle = Vector3.Distance(camera, bounds.Center);
                    foreach (ref readonly var place in batch.Places.AsSpan())
                    {
                        var model = place.ToMatrix4x4() * forest.Model;
                        var distance = TreeStand.Distance(camera, model.Translation, new Vector3(model.M21, model.M22, model.M23) * batch.Height);
                        var share = VisibilityRange.Share(batch.PerTree ? distance : middle, begin, end, margin);
                        if (share <= 0f || !frustum.Intersects(batch.Voxels.Bounds.Transform(model)))
                            continue;
                        var scale = new Vector3(model.M21, model.M22, model.M23).Length();
                        if (Pick(batch.Voxels, scale * pixels / MathF.Max(distance, 0.01f)) is not { Count: > 0 } level)
                            continue;
                        Add(distance, Row(batch, model, level, start, scale, share, origin, settings));
                    }
                }
            }
        }

        _distances.AsSpan(0, _count).Sort(_rows.AsSpan(0, _count)); // the nearest first: they hide the most of the others
        foreach (ref readonly var row in Rows)
            Cubes += row.Count;
    }

    /// <summary>The level of a tree whose cubes of 1 m would be <paramref name="pixels"/> large.</summary>
    internal static TreeVoxelLevel Pick(TreeVoxels voxels, float pixels)
    {
        var picked = default(TreeVoxelLevel);
        foreach (var level in voxels.Levels)
        {
            if (level.Count > 1 << CubeBits)
                continue;
            picked = level;
            if (level.CellSize * pixels >= MinPixels)
                break;
        }

        return picked;
    }

    private static VoxelTreeRow Row(VoxelTreeBatch batch, in Matrix4x4 model, in TreeVoxelLevel level, uint start, float scale, float share, Vector3 origin,
        in TreeStandSettings settings)
    {
        var cell = level.CellSize;
        var leaves = batch.Leaves as FoliageMaterial3D; // others neither vary nor let light through
        var tint = leaves is null ? Vector3.One : InstanceVariation.Tint(model.Translation, settings.InstanceValueJitter, settings.InstanceHueJitter);
        var glow = leaves?.TranslucencyColor ?? System.Drawing.Color.White;
        return new VoxelTreeRow
        {
            Row0 = new Vector4(new Vector3(model.M11, model.M12, model.M13) * cell, cell * scale),
            Row1 = new Vector4(new Vector3(model.M21, model.M22, model.M23) * cell, share),
            Row2 = new Vector4(new Vector3(model.M31, model.M32, model.M33) * cell, Roughness(batch.Bark)),
            Row3 = new Vector4(Vector3.Transform(batch.Voxels.Origin, model) - origin, Roughness(batch.Leaves)),
            Tint = new Vector4(tint, Math.Clamp(leaves?.Translucency ?? 0f, 0f, 1f)),
            Translucency = new Vector4(ColorSpace.SrgbToLinear(new Vector3(glow.R, glow.G, glow.B) / 255f), MathF.Max(leaves?.TranslucencyScatter ?? 1f, 0.01f)),
            First = start + (uint)level.First,
            Count = (uint)level.Count,
        };
    }

    private static float Roughness(Material? material) => material switch
    {
        FoliageMaterial3D foliage => Math.Clamp(foliage.Roughness, 0f, 1f),
        StandardMaterial3D standard => Math.Clamp(standard.Roughness, 0f, 1f),
        _ => 1f,
    };

    private void Add(float distance, in VoxelTreeRow row)
    {
        if (_count == _rows.Length)
        {
            Array.Resize(ref _rows, Math.Max(256, _count * 2));
            Array.Resize(ref _distances, _rows.Length);
        }

        (_distances[_count], _rows[_count]) = (distance, row);
        _count++;
    }
}
