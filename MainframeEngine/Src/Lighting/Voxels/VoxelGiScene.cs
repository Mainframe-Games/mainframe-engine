using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine;

/// <summary>As the kernels have it: <c>GiInstance</c> in <c>include/voxel_gi.slang</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct GiInstanceRow
{
    public Vector4 Row0, Row1, Row2, Row3;
}

/// <summary>
/// What stands in a world as <see cref="GiPoints"/>, for the <see cref="VoxelGi"/>: its static meshes and trees. The points of a mesh are made on a worker; it is left out until
/// they are there. Gathering allocates nothing once it has grown.
/// </summary>
internal sealed class VoxelGiScene
{
    private readonly record struct Look(Mesh Mesh, Material? Bark, Material? Leaves, bool Tree);

    private sealed class Made
    {
        public GiPoints? Points;
        public uint First = uint.MaxValue; // in the buffer of all
    }

    /// <summary>One thing with points in the world.</summary>
    internal readonly record struct Item(GiPoints Points, uint First, Matrix4x4 Model, Vector3 Middle, float Radius);

    // The trees of a forest, in cells: a land has tens of thousands, and the voxels are around the camera.
    private sealed class Stand(TreePlacements trees)
    {
        public readonly TreePlacements Trees = trees;
        public readonly int Version = trees.Version;
        public readonly Aabb Around = AroundAll(trees);
        public Dictionary<Vector2I, Cell>? Cells; // null until the camera is near
        public int Taken; // of the trees that were taken out, how many are not in Cells
        public uint Seen;

        private static Aabb AroundAll(TreePlacements trees)
        {
            var around = Aabb.Empty;
            for (var i = 0; i < trees.Count; i++)
                around = around.Encapsulate(trees[i].Position);
            return around;
        }
    }

    private sealed class Cell
    {
        public Aabb Around = Aabb.Empty; // the places of its trees
        public readonly List<(Made Points, Matrix4x4 Place)> Trees = [];
    }

    private const float CellSize = 64f;
    private const float TreeSize = 40f; // no tree is larger

    private readonly Dictionary<Look, Made> _made = [];
    private readonly Dictionary<Entity, Stand> _stands = [];
    private readonly List<GiPoints> _uploaded = [];
    private readonly List<Made> _new = [];
    private readonly ProbeBakeSceneBuilder _colors = new(); // the mean colours of materials, on the worker
    private readonly TreeGenerator _generator = new();
    private World? _world;
    private Query? _meshes, _copies, _trees, _forests;
    private Item[] _items = [];
    private int _count;
    private uint _gathering;
    private Task _work = Task.CompletedTask;

    /// <summary>What there was at the last <see cref="Gather"/>.</summary>
    public ReadOnlySpan<Item> Items => _items.AsSpan(0, _count);

    /// <summary>All points, in the order of the buffer.</summary>
    public List<GiPoints> Uploaded => _uploaded;

    /// <summary>The words of <see cref="Uploaded"/>.</summary>
    public long Words { get; private set; }

    /// <summary>Whether points of something that was met are still being made.</summary>
    public bool IsMaking => !_work.IsCompleted || _new.Count > 0;

    /// <summary>Whether <see cref="Gather"/> would find points that were not there the last time.</summary>
    public bool HasNew => _new.Count > 0 && _work.IsCompleted;

    /// <summary>Waits for the points in work (tests, the first frame).</summary>
    public void Finish() => _work.Wait();

    /// <param name="world">The entities.</param>
    /// <param name="origin">What places are relative to.</param>
    /// <param name="camera">Where the camera is.</param>
    /// <param name="reach">How far from it, along X and Z, the trees of forests matter.</param>
    public void Gather(World world, WorldCell origin, Vector3 camera = default, float reach = float.PositiveInfinity)
    {
        _gathering++;
        if (!ReferenceEquals(_world, world))
        {
            _world = world;
            _meshes = world.QueryBuilder().With<MeshInstance>().With<LocalTransform>().Without<Ecs.Generated>().Without<Skinned>().Build();
            _copies = world.QueryBuilder().With<MultiMeshInstance>().With<LocalTransform>().Without<Ecs.Generated>().Without<Skinned>().Build();
            _trees = world.Query<TreeInstance, LocalTransform>();
            _forests = world.Query<Forest, LocalTransform>();
            _stands.Clear();
        }

        if (HasNew)
        {
            foreach (var made in CollectionsMarshal.AsSpan(_new))
            {
                if (made.Points is not { Data.Length: > 0 } points)
                    continue;
                made.First = (uint)(Words / 2);
                Words += points.Data.Length;
                _uploaded.Add(points);
            }

            _new.Clear();
        }

        _count = 0;
        foreach (var chunk in _meshes!)
        {
            var rows = chunk.ReadColumn<MeshInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, GIMode: GIMode.Static, Mesh.Value: { } mesh })
                    Add(Of(new Look(mesh, rows[i].Material.Value, null, false)), EntityPlace.Model(chunk, i, origin));
            }
        }

        foreach (var chunk in _copies!)
        {
            var rows = chunk.ReadColumn<MultiMeshInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is not { Visible: true, GIMode: GIMode.Static, Instances.Value: { Mesh: { } mesh } copies })
                    continue;
                var made = Of(new Look(mesh, rows[i].Material.Value, null, false));
                var model = EntityPlace.Model(chunk, i, origin);
                for (var k = 0; k < copies.DrawnInstanceCount; k++)
                    Add(made, copies.GetInstanceTransform(k).ToMatrix4x4() * model);
            }
        }

        foreach (var chunk in _trees!)
        {
            var rows = chunk.ReadColumn<TreeInstance>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is { Visible: true, Species.Value: { } species } && species.GetVariant(TreeInstances.VariantOf(rows[i], species), _generator) is { } tree)
                    Add(Of(species, tree), EntityPlace.Model(chunk, i, origin));
            }
        }

        foreach (var chunk in _forests!)
        {
            var rows = chunk.ReadColumn<Forest>();
            for (var i = 0; i < rows.Length; i++)
            {
                if (rows[i] is not { Visible: true, Trees.Value: { } trees })
                    continue;
                var model = EntityPlace.Model(chunk, i, origin);
                if (!_stands.TryGetValue(chunk.Entities[i], out var stand) || !ReferenceEquals(stand.Trees, trees) || stand.Version != trees.Version)
                    _stands[chunk.Entities[i]] = stand = new Stand(trees);
                stand.Seen = _gathering;
                if (!IsNear(stand.Around, model, camera, reach))
                    continue;
                if (stand.Cells is null)
                    Plant(stand);
                else
                    TakeOut(stand);
                foreach (var cell in stand.Cells!.Values)
                {
                    if (!IsNear(cell.Around, model, camera, reach))
                        continue;
                    foreach (ref readonly var tree in CollectionsMarshal.AsSpan(cell.Trees))
                        Add(tree.Points, tree.Place * model);
                }
            }
        }

        foreach (var (entity, stand) in _stands)
        {
            if (stand.Seen != _gathering)
                _stands.Remove(entity); // which a loop over a dictionary allows
        }
    }

    private static bool IsNear(in Aabb places, in Matrix4x4 model, Vector3 camera, float reach)
    {
        if (places.IsEmpty)
            return false;
        var box = places.Transform(model);
        var away = Vector3.Max(box.Min - camera, camera - box.Max);
        return MathF.Max(away.X, away.Z) <= reach + TreeSize;
    }

    private static void TakeOut(Stand stand)
    {
        for (; stand.Taken < stand.Trees.TakenOut.Count; stand.Taken++)
        {
            var gone = stand.Trees.TakenOut[stand.Taken].Position;
            if (!stand.Cells!.TryGetValue(TreePlacements.ChunkOf(gone, CellSize), out var cell))
                continue;
            var index = cell.Trees.FindIndex(tree => tree.Place.Translation == gone);
            if (index >= 0)
                cell.Trees.RemoveAt(index);
        }
    }

    private void Plant(Stand stand)
    {
        var trees = stand.Trees;
        stand.Taken = trees.TakenOut.Count;
        stand.Cells = [];
        for (var i = 0; i < trees.Count; i++)
        {
            var p = trees[i];
            if ((uint)p.Species >= (uint)trees.Species.Length || trees.Species[p.Species] is not { VariantCount: > 0 } species ||
                species.GetVariant(TreePlacements.VariantOf(p.Position, species.VariantCount), _generator) is not { } mesh)
                continue;
            var place = TreePlacements.ChunkOf(p.Position, CellSize);
            if (!stand.Cells.TryGetValue(place, out var cell))
                stand.Cells.Add(place, cell = new Cell());
            cell.Around = cell.Around.Encapsulate(p.Position);
            cell.Trees.Add((Of(species, mesh), Transform3D.FromTrs(p.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, p.Yaw), new Vector3(p.Scale)).ToMatrix4x4()));
        }
    }

    private Made Of(TreeSpecies species, TreeMesh tree) => Of(new Look(tree.Lods[0], species.ResolveBarkMaterial(tree), species.ResolveLeafMaterial(tree), true));

    private Made Of(in Look look)
    {
        if (_made.TryGetValue(look, out var made))
            return made;
        made = new Made();
        _made.Add(look, made);
        Start(look, made);
        return made;
    }

    // One after the other: the mean colours are kept between them.
    private void Start(Look look, Made made)
    {
        _new.Add(made);
        _work = _work.ContinueWith(_ => made.Points = GiPoints.Make(look.Mesh, s => LookOf(look, s)), TaskScheduler.Default);
    }

    private (Vector3 Color, float Coverage, bool Leaf) LookOf(in Look look, int surface)
    {
        var material = look.Tree ? look.Mesh.GetSurfaceMaterial(surface) ?? (surface == 0 ? look.Bark : look.Leaves)
            : look.Bark is SurfaceMaterials several ? several.Of(look.Mesh, surface) : look.Bark ?? look.Mesh.GetSurfaceMaterial(surface);
        if (material is StandardMaterial3D { Transparency: AlphaMode.Blend })
            return default;
        var (color, coverage) = _colors.MaterialAlbedo(material ?? StandardMaterial3D.Default);
        return (color, coverage, (look.Tree && surface > 0) || material is FoliageMaterial3D { Translucency: > 0f });
    }

    private void Add(Made made, in Matrix4x4 model)
    {
        if (made.First == uint.MaxValue || made.Points is not { } points)
            return;
        if (_count == _items.Length)
            Array.Resize(ref _items, Math.Max(256, _count * 2));
        var scale = MathF.Sqrt(MathF.Max(new Vector3(model.M11, model.M12, model.M13).LengthSquared(),
            MathF.Max(new Vector3(model.M21, model.M22, model.M23).LengthSquared(), new Vector3(model.M31, model.M32, model.M33).LengthSquared())));
        _items[_count++] = new Item(points, made.First, model, Vector3.Transform(points.Bounds.Center, model), points.Bounds.Size.Length() * 0.5f * scale);
    }
}
