using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="MultiMeshInstance"/>s of a tree's entities. Each has a buffer of its own, so they have no rows in the <see cref="RenderWorld"/>: each view asks
/// <see cref="Near"/> for those that it may show. A large world has tens of thousands of them, nearly all too far away or too near (the levels of its trees), so what
/// does not change is not read again, and those out of reach cost a comparison of two boxes.
/// </summary>
internal sealed class EntityMultiMeshes(World world)
{
    /// <summary>Up to so many are put on the GPU as soon as they are there, so that a camera that turns to one makes nothing new.</summary>
    internal const int AllAtOnce = 4096;

    private readonly Query _query = world.Query<MultiMeshInstance, LocalTransform>();
    private readonly EntitySlots<Item> _slots = new();
    private readonly List<Item> _fresh = [];
    private readonly List<Material> _plants = []; // the materials of what may grow, which the renderer was told of
    private readonly List<EntityLook> _plantLooks = []; // for their meshes
    private FoliageType[] _plantsRead = [];
    private Reach[] _reaches = new Reach[16]; // by slot
    private Action<Item>? _release;
    private IEntityLooks? _renderer;
    private WorldCell _origin;
    private uint _frame;

    /// <summary>One of them.</summary>
    public sealed class Item
    {
        public MultiMeshInstance Given;
        public VisibilityRange Range;
        public Matrix4x4 Model;
        public uint ObjectId;
        public EntityLook? Look;
        public Material? Expected; // what the renderer was told of

        /// <summary>The frame in which its look was brought up to date.</summary>
        public uint Updated;

        /// <summary>It waits in the list of <see cref="Fresh"/>.</summary>
        public bool IsFresh;

        /// <summary>Whether no shadow of it reaches what the camera sees.</summary>
        public bool ShadowIsFar;
    }

    // Where an item may be drawn from. Squared distances; an End2 of 0 or less is hidden.
    private struct Reach
    {
        public Vector3 Min;
        public float Begin2;
        public Vector3 Max;
        public float End2;
        public bool Measured; // false: only the item itself knows
        public bool CastsFar; // into the coarse shadow passes, at any distance
    }

    /// <summary>Makes the objects for the first entity that shows <paramref name="multi"/> with <paramref name="material"/>, on the thread that loads it: a tile of a land comes with hundreds.</summary>
    public static void Prepare(MultiMesh multi, ResourceHandle<Material> material) => multi.Prepared = new Item { Look = LookOf(multi, material, default) };

    private static EntityLook LookOf(MultiMesh? multi, ResourceHandle<Material> material, ResourceHandle<Material> overlay) =>
        new(default, material, overlay) { FirstMaterials = new MaterialGpu?[multi?.Mesh?.SurfaceCount ?? 0], FirstMulti = new MultiMeshGpu() };

    /// <summary>Whether there is one, or was one.</summary>
    public bool Any => _slots.InUse > 0 || !_query.IsEmpty;

    /// <summary>How many there are, hidden ones too.</summary>
    public int Count => _slots.InUse;

    /// <summary>Reads what changed since <paramref name="lastRun"/>, before the first view of a frame.</summary>
    public void Extract(IEntityLooks renderer, WorldCell origin, ulong lastRun)
    {
        _renderer = renderer;
        _frame++;
        if (!ReferenceEquals(_plantsRead, world.Terrains.Plants))
            ExpectPlants(world.Terrains.Plants);
        if (!Any)
            return;
        var all = origin != _origin;
        _origin = origin;
        var rows = 0;
        foreach (var chunk in _query)
        {
            rows += chunk.Count;
            var settings = chunk.HasChanged<MultiMeshInstance>(lastRun) || (chunk.Has<VisibilityRange>() && chunk.HasChanged<VisibilityRange>(lastRun));
            if (settings || all || (chunk.Has<GlobalTransform>() ? chunk.HasChanged<GlobalTransform>(lastRun) : chunk.HasChanged<LocalTransform>(lastRun))
                || (chunk.Has<WorldCell>() && chunk.HasChanged<WorldCell>(lastRun)))
                Read(chunk, origin);
        }

        if (rows != _slots.InUse)
            TakeBack();
        if (!SceneLoadPacing.IsLoading)
            return;
        for (var slot = 1; slot <= _slots.Last; slot++) // behind the loading screen, what is out of reach too: flying there makes no new meshes
        {
            if (_reaches[slot].End2 > 0f)
                Update(_slots[slot]);
        }
    }

    /// <summary>
    /// Adds those to <paramref name="into"/> that a camera may see, or whose shadow it may: all but those that <see cref="IMultiMeshRange.Reach"/> rules out. Those that are
    /// to be drawn need <see cref="Update"/> first.
    /// </summary>
    /// <returns>How many are out of reach.</returns>
    public int Near(Vector3 camera, ShadowReach? shadows, List<Item> into)
    {
        var far = 0;
        var reaches = _reaches.AsSpan(0, Math.Min(_reaches.Length, _slots.Last + 1));
        for (var slot = 1; slot < reaches.Length; slot++)
        {
            ref readonly var reach = ref reaches[slot];
            if (reach.End2 <= 0f)
                continue;
            if (!reach.Measured)
            {
                into.Add(_slots[slot]);
                continue;
            }

            var (below, above) = (reach.Min - camera, camera - reach.Max);
            var nearest = Vector3.Max(Vector3.Max(below, above), Vector3.Zero).LengthSquared();
            var farthest = Vector3.Max(-below, -above).LengthSquared();
            var seen = nearest < reach.End2 && farthest >= reach.Begin2;
            if (!seen && !(reach.CastsFar && shadows is not null))
            {
                far++;
                continue;
            }

            var item = _slots[slot];
            item.ShadowIsFar = !item.Given.CastsShadows || shadows?.Holds(new Aabb(reach.Min, reach.Max)) != true;
            if (seen || !item.ShadowIsFar)
                into.Add(item);
            else
                far++;
        }

        return far;
    }

    /// <summary>
    /// Takes the next one that is not on the GPU yet, from the end of a list that <paramref name="left"/> counts down; null after the last. It stays in the list until it
    /// has been <see cref="Update"/>d and is ready. In a world with more than <see cref="AllAtOnce"/> there are none: they wait until they are near.
    /// </summary>
    public Item? Fresh(ref int left)
    {
        if (_slots.InUse > AllAtOnce)
        {
            foreach (var item in _fresh)
                item.IsFresh = false;
            _fresh.Clear();
            return null;
        }

        for (left = Math.Min(left, _fresh.Count) - 1; left >= 0; left--)
        {
            var item = _fresh[left];
            var gone = item.Look is null || !item.Given.Visible || item.Given.Instances.Value is null;
            if (!gone && !Update(item))
                continue;
            item.IsFresh = false;
            _fresh.RemoveAt(left);
            if (!gone)
                return item;
        }

        return null;
    }

    /// <summary>Brings the mesh and the materials of one that is to be drawn up to date, once a frame. False when there is nothing to draw.</summary>
    public bool Update(Item item)
    {
        var look = item.Look!;
        if (item.Updated != _frame)
        {
            item.Updated = _frame;
            look.Multi = item.Given.Instances.Value;
            _renderer!.Update(look);
        }

        return look.Ready;
    }

    /// <summary>Lets go of everything.</summary>
    public void Clear(IEntityLooks? renderer)
    {
        _renderer = renderer;
        ExpectPlants([]);
        _slots.Clear(_release ??= Release);
        Array.Clear(_reaches);
        foreach (var item in _fresh)
            item.IsFresh = false;
        _fresh.Clear();
    }

    private void Read(in ChunkView chunk, WorldCell origin)
    {
        var instances = chunk.ReadColumn<MultiMeshInstance>();
        var ranges = chunk.Has<VisibilityRange>() ? chunk.ReadColumn<VisibilityRange>() : default;
        for (var i = 0; i < instances.Length; i++)
        {
            var slot = instances[i].Slot;
            if (!_slots.IsOf(slot, chunk.Entities[i]))
            {
                var given = instances[i].Instances.Value;
                slot = _slots.Give(chunk.Entities[i], static () => new Item(), given?.Prepared);
                given?.Prepared = null;
                chunk.Column<MultiMeshInstance>()[i].Slot = slot;
                if (slot >= _reaches.Length)
                    Array.Resize(ref _reaches, Math.Max(slot + 1, _reaches.Length * 2));
            }

            var item = _slots[slot];
            item.Given = instances[i];
            item.Range = ranges.IsEmpty ? default : ranges[i];
            item.ObjectId = EntityMeshes.ObjectIdBit | (uint)chunk.Entities[i].Index;
            item.Model = EntityPlace.Transform3D(chunk, i, origin).ToMatrix4x4();
            if (item.Look is null || item.Look.Material != item.Given.Material || item.Look.Overlay != item.Given.Overlay)
            {
                if (item.Look is not null)
                    _renderer!.Release(item.Look);
                item.Look = LookOf(item.Given.Instances.Value, item.Given.Material, item.Given.Overlay);
                item.Updated = 0;
                Expect(item, null);
            }

            if (item.Expected is null)
                Expect(item, item.Given.Material.Value);
            if (item.Look is { ExpectedMesh: null, Gpu: null } look)
            {
                look.Multi = item.Given.Instances.Value;
                _renderer!.Expect(look);
            }

            _reaches[slot] = ReachOf(item);
            if (!item.IsFresh && item.Look.GpuMulti is null && item.Given.Visible && item.Given.Instances.Value is { GpuInstances: null })
            {
                item.IsFresh = true;
                _fresh.Add(item);
            }
        }
    }

    private static Reach ReachOf(Item item)
    {
        if (!item.Given.Visible || item.Given.Instances.Value is not { } multi)
            return default;
        if (multi.Range?.Reach is not { } reach || multi.GpuInstances is not null)
            return new Reach { End2 = float.PositiveInfinity };
        var bounds = reach.Bounds.Transform(item.Model);
        return new Reach
        {
            Min = bounds.Min,
            Max = bounds.Max,
            Begin2 = reach.Begin <= 0f ? 0f : reach.Begin * reach.Begin,
            End2 = reach.End > reach.Begin ? reach.End * reach.End : float.Epsilon, // nothing is so near
            Measured = true,
            CastsFar = item.Given.CastsShadows && item.Given.ShadowCasterLod == ShadowCasterLod.Coarse,
        };
    }

    private void TakeBack()
    {
        _slots.Begin();
        foreach (var chunk in _query)
        {
            var instances = chunk.ReadColumn<MultiMeshInstance>();
            for (var i = 0; i < instances.Length; i++)
                _slots.Meet(instances[i].Slot, chunk.Entities[i]);
        }

        _slots.TakeBack(_release ??= Release);
        for (var slot = 1; slot <= _slots.Last; slot++)
        {
            if (_slots.Find(slot) is null)
                _reaches[slot] = default;
        }
    }

    private void Release(Item item)
    {
        if (item.Look is { } look)
            _renderer?.Release(look);
        item.Look = null;
        Expect(item, null);
    }

    // Plants are spawned when the camera is so near that they are to be seen at once, and despawned behind it: the renderer keeps what they need meanwhile.
    private void ExpectPlants(FoliageType[] types)
    {
        var (before, looksBefore) = (_plants.Count, _plantLooks.Count);
        foreach (var type in types)
        {
            if (type.Mesh is not null)
            {
                var look = new EntityLook(default, default, default) { Multi = new MultiMesh { Mesh = type.Mesh } };
                _plantLooks.Add(look);
                _renderer?.Expect(look);
            }

            if (type.Material is { } one)
            {
                _plants.Add(one);
                continue;
            }

            for (var surface = 0; surface < (type.Mesh?.SurfaceCount ?? 0); surface++)
            {
                if (type.Mesh!.GetSurfaceMaterial(surface) is { } material)
                    _plants.Add(material);
            }
        }

        for (var i = before; i < _plants.Count; i++)
            _renderer?.Expect(_plants[i]);
        for (var i = 0; i < before; i++)
            _renderer?.Forget(_plants[i]);
        for (var i = 0; i < looksBefore; i++)
            _renderer?.Release(_plantLooks[i]);
        _plants.RemoveRange(0, before);
        _plantLooks.RemoveRange(0, looksBefore);
        _plantsRead = types;
    }

    private void Expect(Item item, Material? material)
    {
        if (material is not null)
            _renderer?.Expect(material);
        if (item.Expected is { } old)
            _renderer?.Forget(old);
        item.Expected = material;
    }
}
