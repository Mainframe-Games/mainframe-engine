using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Trees;

namespace MainframeEngine;

internal sealed partial class ProbeBakeSceneBuilder
{
    /// <summary>What an input was read from: a node, or an entity of the world beside the tree.</summary>
    internal readonly record struct Source(Node? Node, Entity Entity)
    {
        public static implicit operator Source(Node node) => new(node, default);

        public static implicit operator Source(Entity entity) => new(null, entity);
    }

    /// <summary>
    /// What the re-bakes of one volume keep between captures (#485), so a re-bake costs about what changed, not the scene:
    /// <list type="bullet">
    /// <item>the terrain's copies and proxy (<see cref="Terrain"/>);</item>
    /// <item>one <see cref="Captured"/> input per node or entity (its instances' world transforms), read again only when the
    /// node's stamp moved: its mesh, material, transform or visibility, a multimesh's <see cref="MultiMesh.Version"/>, a
    /// scatter's placements or species;</item>
    /// <item>the proxies (mesh triangles and BVHs, tree capsules and leaf grids), rebuilt when the
    /// <see cref="Mesh.Version"/> or a <see cref="Material.Version"/> they were built from moved;</item>
    /// <item>the textures' mean colours (decoded once per texture object);</item>
    /// <item>the last scene: returned as it is when nothing changed, and its branch BVH kept while no tree changed.</item>
    /// </list>
    /// The capture still visits every node (a type test and a stamp compare each). A scene built with a cache hashes
    /// nothing: a re-bake keeps the bake's hash. One capture and one build at a time, never together: the nodes'
    /// inputs and the stamps belong to the main thread, the proxies and the scene to the task that builds; a
    /// <see cref="Captured"/> is immutable once made.
    /// </summary>
    internal sealed class SceneCache
    {
        private readonly Dictionary<Source, Captured> _nodes = [];
        private readonly Dictionary<(Mesh, Material?), MeshKey> _meshKeys = [];
        private readonly Dictionary<(TreeMesh, Material?, Material?), TreeKey> _treeKeys = [];
        private int _capture, _nodesSeen, _meshKeysSeen, _treeKeysSeen;

        // The build task's.
        private readonly Dictionary<Texture2D, Vector4> _textureMeans = new(ReferenceEqualityComparer.Instance);
        private List<Captured>? _builtItems;
        private ProbeBakeScene? _scene;
        private ProbeBakeScene.TerrainProxy? _builtTerrain;
        private (Vector3 Direction, Vector3 Radiance) _builtSun;
        private Vector3[] _builtSky = [];

        public TerrainCache Terrain { get; } = new();

        /// <summary>Nodes whose inputs the last capture read again (0 in an unchanged scene).</summary>
        public int NodesRead { get; private set; }

        /// <summary>Instances (transforms) the last capture read again.</summary>
        public int InstancesRead { get; private set; }

        /// <summary>Nodes the last capture kept an input for.</summary>
        public int NodeCount => _nodes.Count;

        /// <summary>Mesh proxies, tree proxies, scenes and branch BVHs built so far (tests).</summary>
        public int MeshBuilds, TreeBuilds, SceneBuilds, BranchBuilds;

        // ── The capture (main thread) ────────────────────────────────────────────────────────────────────────────

        public List<Captured> Begin()
        {
            _capture++;
            (_nodesSeen, _meshKeysSeen, _treeKeysSeen, NodesRead, InstancesRead) = (0, 0, 0, 0, 0);
            return new List<Captured>(_nodes.Count);
        }

        // Drops what this capture did not meet: nodes removed, hidden or no longer static, and their proxies.
        public void End()
        {
            if (_nodes.Count > _nodesSeen)
                foreach (var (node, item) in _nodes)
                    if (item.SeenAt != _capture)
                        _nodes.Remove(node);
            if (_meshKeys.Count > _meshKeysSeen)
                foreach (var (id, key) in _meshKeys)
                    if (key.CheckedAt != _capture)
                        _meshKeys.Remove(id);
            if (_treeKeys.Count > _treeKeysSeen)
                foreach (var (id, key) in _treeKeys)
                    if (key.CheckedAt != _capture)
                        _treeKeys.Remove(id);
        }

        private Captured Seen(Captured item)
        {
            item.SeenAt = _capture;
            _nodesSeen++;
            return item;
        }

        private Captured Read(Source node, Captured item, int instances)
        {
            _nodes[node] = item;
            NodesRead++;
            InstancesRead += instances;
            return Seen(item);
        }

        // The key's content stamp, compared with the mesh and its materials once per capture.
        private int Check(MeshKey key)
        {
            if (key.CheckedAt != _capture)
            {
                key.CheckedAt = _capture;
                _meshKeysSeen++;
                key.Refresh();
            }

            return key.Content;
        }

        private int Check(TreeKey key)
        {
            if (key.CheckedAt != _capture)
            {
                key.CheckedAt = _capture;
                _treeKeysSeen++;
                key.Refresh();
            }

            return key.Content;
        }

        private TreeKey KeyOf(TreeMesh mesh, Material? bark, Material? leaves)
        {
            if (!_treeKeys.TryGetValue((mesh, bark, leaves), out var key))
                _treeKeys.Add((mesh, bark, leaves), key = new TreeKey(mesh, bark, leaves));
            return key;
        }

        /// <summary>A mesh instance's input (<paramref name="multimesh"/>: every drawn instance of it).</summary>
        public Captured Meshes(Source node, Mesh mesh, Material? materialOverride, in Transform3D global, MultiMesh? multimesh)
        {
            var kept = _nodes.GetValueOrDefault(node) as CapturedMeshes;
            var key = kept is not null && ReferenceEquals(kept.Key.Mesh, mesh) && ReferenceEquals(kept.Key.Override, materialOverride) ? kept.Key : null;
            if (key is null && !_meshKeys.TryGetValue((mesh, materialOverride), out key))
                _meshKeys.Add((mesh, materialOverride), key = new MeshKey(mesh, materialOverride));
            var content = Check(key);
            var version = multimesh?.Version ?? 0;
            if (kept is not null && ReferenceEquals(kept.Key, key) && kept.Content == content && kept.Global == global &&
                ReferenceEquals(kept.Multimesh, multimesh) && kept.Version == version)
                return Seen(kept);

            Transform3D[] world;
            if (multimesh is null)
            {
                world = [global];
            }
            else
            {
                world = new Transform3D[multimesh.DrawnInstanceCount];
                for (var i = 0; i < world.Length; i++)
                    world[i] = global * multimesh.GetInstanceTransform(i);
            }

            return Read(node, new CapturedMeshes(key, content, global, multimesh, version, world), world.Length);
        }

        /// <summary>One tree's input.</summary>
        public Captured Tree(Source tree, TreeMesh mesh, Material? bark, Material? leaves, in Transform3D global)
        {
            var key = KeyOf(mesh, bark, leaves);
            var content = Check(key);
            if (_nodes.GetValueOrDefault(tree) is CapturedTrees { Placements: null } kept && ReferenceEquals(kept.Slots[0].Key, key) &&
                kept.Slots[0].Content == content && kept.Global == global)
                return Seen(kept);
            return Read(tree, new CapturedTrees(null, [], global, [new TreeSlot(0, 0, 0, key, content)], [0], [global]), 1);
        }

        /// <summary>The input of many trees: every placement's variant and world transform, as <see cref="AddScatter"/> adds them.</summary>
        public Captured Scatter(Source scatter, TreeSpecies[] species, float[] data, in Transform3D global, TreeGenerator generator)
        {
            if (_nodes.GetValueOrDefault(scatter) is CapturedTrees kept && ReferenceEquals(kept.Placements, data) &&
                kept.Species.AsSpan().SequenceEqual(species) && kept.Global == global)
            {
                // The variants and materials the placements resolved to: the species are plain objects, so ask again.
                var same = true;
                foreach (var slot in kept.Slots)
                {
                    var s = species[slot.Species];
                    var now = s is not null && s.VariantCount == slot.VariantCount ? KeyOf(s, slot.Variant, generator) : null;
                    same &= s?.VariantCount == slot.VariantCount && ReferenceEquals(now, slot.Key) && (now is null || Check(now) == slot.Content);
                }

                if (same)
                    return Seen(kept);
            }

            var count = data.Length / TreeScatter.PlacementStride;
            var slotOf = new int[species.Length][]; // per species and variant: its slot + 1
            var slots = new List<TreeSlot>();
            var kindOf = new int[count];
            var world = new Transform3D[count];
            var n = 0;
            for (var i = 0; i < count; i++)
            {
                var p = TreeScatter.PlacementAt(data, i);
                if ((uint)p.Species >= (uint)species.Length || species[p.Species] is not { } s)
                    continue;
                var variants = slotOf[p.Species] ??= new int[s.VariantCount];
                var v = TreeScatter.VariantOf(p.Position, variants.Length);
                if (variants[v] == 0)
                {
                    var key = KeyOf(s, v, generator);
                    slots.Add(new TreeSlot(p.Species, v, variants.Length, key, key is null ? 0 : Check(key)));
                    variants[v] = slots.Count;
                }

                if (slots[variants[v] - 1].Key is null)
                    continue;
                kindOf[n] = variants[v] - 1;
                world[n++] = global * Transform3D.FromTrs(p.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, p.Yaw), new Vector3(p.Scale));
            }

            Array.Resize(ref kindOf, n);
            Array.Resize(ref world, n);
            return Read(scatter, new CapturedTrees(data, [.. species], global, [.. slots], kindOf, world), n);
        }

        private TreeKey? KeyOf(TreeSpecies species, int variant, TreeGenerator generator) =>
            species.GetVariant(variant, generator) is { } mesh
                ? KeyOf(mesh, species.ResolveBarkMaterial(mesh), species.ResolveLeafMaterial(mesh))
                : null;

        // ── The build (a task) ───────────────────────────────────────────────────────────────────────────────────

        /// <summary>A builder that takes its proxies and texture means from this cache and hashes nothing.</summary>
        public ProbeBakeSceneBuilder Builder() => new() { _cache = this, _hashing = false, _textureMeans = _textureMeans };

        /// <summary>
        /// The scene of <paramref name="builder"/> (the terrain and the lighting already added) with
        /// <paramref name="items"/>: the last one when they are what it was built from.
        /// </summary>
        public ProbeBakeScene Scene(ProbeBakeSceneBuilder builder, List<Captured> items)
        {
            var sky = builder.Sky.Coefficients;
            if (_scene is { } kept && ReferenceEquals(_builtTerrain, builder._terrain) && _builtSun == (builder.SunDirection, builder.SunRadiance) &&
                _builtSky.AsSpan().SequenceEqual(sky) && Same(items, _builtItems!))
                return kept;
            foreach (var item in items)
                item.Replay(builder);
            var scene = builder.Build(previous: _scene);
            SceneBuilds++;
            if (!ReferenceEquals(scene.Branches, _scene?.Branches))
                BranchBuilds++;
            (_scene, _builtItems, _builtTerrain, _builtSun, _builtSky) = (scene, items, builder._terrain, (builder.SunDirection, builder.SunRadiance), sky);
            return scene;
        }

        private static bool Same(List<Captured> a, List<Captured> b)
        {
            if (a.Count != b.Count)
                return false;
            for (var i = 0; i < a.Count; i++)
                if (!ReferenceEquals(a[i], b[i]))
                    return false;
            return true;
        }
    }

    /// <summary>One node's input, kept by a <see cref="SceneCache"/> while the node is unchanged. Immutable but for the main thread's mark.</summary>
    internal abstract class Captured
    {
        public int SeenAt; // main thread: the capture that last met the node

        public abstract void Replay(ProbeBakeSceneBuilder builder);
    }

    private sealed class CapturedMeshes(MeshKey key, int content, Transform3D global, MultiMesh? multimesh, int version, Transform3D[] world) : Captured
    {
        public MeshKey Key => key;
        public int Content => content;
        public Transform3D Global => global;
        public MultiMesh? Multimesh => multimesh;
        public int Version => version;

        public override void Replay(ProbeBakeSceneBuilder builder)
        {
            foreach (var transform in world)
                builder.AddMesh(key, content, transform);
        }
    }

    // A (species, variant) a scatter's placements use, with what it resolved to (null: no mesh, its placements are skipped).
    private readonly record struct TreeSlot(int Species, int Variant, int VariantCount, TreeKey? Key, int Content);

    private sealed class CapturedTrees(float[]? placements, TreeSpecies?[] species, Transform3D global, TreeSlot[] slots, int[] slotOf, Transform3D[] world) : Captured
    {
        public float[]? Placements => placements; // null: a Tree3D
        public TreeSpecies?[] Species => species; // a copy: the scatter's array can be edited in place
        public Transform3D Global => global;
        public TreeSlot[] Slots => slots;

        public override void Replay(ProbeBakeSceneBuilder builder)
        {
            for (var i = 0; i < world.Length; i++)
                builder.AddTreeInstance(slots[slotOf[i]].Key!, slots[slotOf[i]].Content, world[i]);
        }
    }

    private static bool Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        return true;
    }

    private static bool SetReference<T>(ref T? field, T? value) where T : class
    {
        if (ReferenceEquals(field, value))
            return false;
        field = value;
        return true;
    }

    /// <summary>
    /// A mesh with a material override, as the proxies are shared: <see cref="Content"/> moves when the mesh's version or
    /// a material it is drawn with (the reference or its version) changed since the last capture.
    /// </summary>
    internal sealed class MeshKey(Mesh mesh, Material? materialOverride)
    {
        private int _meshVersion;
        private Material?[] _materials = [];
        private int[] _versions = [];

        public Mesh Mesh => mesh;
        public Material? Override => materialOverride;

        // Main thread.
        public int CheckedAt;
        public int Content;

        // The build task: the proxy and the content it was built from.
        public ProbeTriangleMesh? Proxy;
        public bool Traced;
        public int Built;

        public void Refresh()
        {
            var changed = Set(ref _meshVersion, mesh.Version);
            var count = materialOverride is null ? mesh.SurfaceCount : 1;
            if (_materials.Length != count)
            {
                (_materials, _versions) = (new Material?[count], new int[count]);
                changed = true;
            }

            for (var s = 0; s < count; s++)
            {
                var material = materialOverride ?? mesh.GetSurfaceMaterial(s);
                changed |= SetReference(ref _materials[s], material) | Set(ref _versions[s], material?.Version ?? 0);
            }

            if (changed)
                Content++;
        }
    }

    /// <summary>A tree variant with the materials its proxy is built from (see <see cref="MeshKey"/>).</summary>
    internal sealed class TreeKey(TreeMesh mesh, Material? bark, Material? leaves)
    {
        private ArrayMesh[]? _lods;
        private ArrayMesh?[] _lodMeshes = [];
        private int[] _lodVersions = [];
        private TreeOptions? _options;
        private int _optionsVersion, _seed, _barkVersion, _leavesVersion;

        public TreeMesh Mesh => mesh;
        public Material? Bark => bark;
        public Material? Leaves => leaves;

        // Main thread.
        public int CheckedAt;
        public int Content;

        // The build task.
        public ProbeBakeScene.TreeProxy? Proxy;
        public int Built;

        public void Refresh()
        {
            var lods = mesh.Lods;
            var changed = SetReference(ref _lods, lods) | SetReference(ref _options, mesh.Options) | Set(ref _optionsVersion, mesh.Options?.Version ?? 0) |
                          Set(ref _seed, mesh.Seed) | Set(ref _barkVersion, bark?.Version ?? 0) | Set(ref _leavesVersion, leaves?.Version ?? 0);
            if (_lodMeshes.Length != lods.Length)
            {
                (_lodMeshes, _lodVersions) = (new ArrayMesh?[lods.Length], new int[lods.Length]);
                changed = true;
            }

            for (var i = 0; i < lods.Length; i++)
                changed |= SetReference(ref _lodMeshes[i], lods[i]) | Set(ref _lodVersions[i], lods[i].Version);
            if (changed)
                Content++;
        }
    }
}
