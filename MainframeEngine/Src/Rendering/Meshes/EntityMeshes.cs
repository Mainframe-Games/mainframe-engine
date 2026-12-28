using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>A mesh with the materials that entities draw it with (<see cref="MeshInstance"/>), shared by all that look alike.</summary>
internal sealed class EntityLook(ResourceHandle<Mesh> mesh, ResourceHandle<Material> material, ResourceHandle<Material> overlay, Entity owner = default)
{
    /// <summary>The one entity that has it, when a skeleton moves its vertices.</summary>
    public readonly Entity Owner = owner;

    public readonly ResourceHandle<Mesh> Mesh = mesh;
    public readonly ResourceHandle<Material> Material = material;
    public readonly ResourceHandle<Material> Overlay = overlay;

    /// <summary>The instances of a <see cref="MultiMeshInstance"/>, which has a look of its own.</summary>
    public MultiMesh? Multi;

    /// <summary>What is drawn.</summary>
    public Mesh? Source => Multi is { } multi ? multi.Mesh : Mesh.Value;

    /// <summary>Entities that have it.</summary>
    public int Users;

    /// <summary>Entities that have it and are to be drawn (<see cref="MeshInstance.Visible"/>).</summary>
    public int Shown;

    /// <summary>Its place among the looks that are brought up to date every frame; -1 while it is not one of them.</summary>
    public int Followed = -1;

    /// <summary>The mesh and materials are on the GPU, and there is something to draw.</summary>
    public bool Ready;

    /// <summary>No entity shows it yet, and it is not on the GPU: a few of these are done each frame.</summary>
    public bool Waits;

    /// <summary>The last <see cref="IEntityLooks.Update"/> changed something the instances' columns depend on.</summary>
    public bool Changed;

    /// <summary>The mesh's bounds and place, while <see cref="Ready"/>.</summary>
    public Aabb Bounds;
    public int MeshSlot;

    // The renderer's.
    public Mesh? ResolvedMesh;
    public Material? ResolvedMaterial;
    public Material? ResolvedOverlay;
    public int ResolvedGeneration = -1;
    public int ResolvedChainGeneration;
    public MeshGpu? Gpu;
    public MaterialGpu?[] Materials = [];
    public MaterialGpu?[]? FirstMaterials; // the array for them, made with the look: the first draw of a multimesh allocates nothing
    public MeshExtraPass[] Extras = [];
    public RenderSet? Set;
    public RenderSet? MirroredSet;
    public SkinnedMeshGpu? Skin;
    public SkinState? Pose;
    public MultiMeshGpu? GpuMulti;
    public MultiMeshGpu? FirstMulti; // likewise, for GpuMulti
    public MeshGpu? ExpectedMesh; // kept for Gpu until that is there
}

/// <summary>What <see cref="EntityMeshes"/> needs of the renderer.</summary>
internal interface IEntityLooks
{
    /// <summary>Brings a look's GPU resources up to date: every frame while an entity that is to be drawn has it, or it is not ready.</summary>
    void Update(EntityLook look);

    /// <summary>The place of the look's <see cref="RenderSet"/>, while it is <see cref="EntityLook.Ready"/>.</summary>
    int SetOf(EntityLook look, bool mirrored);

    /// <summary>Has the vertices of a look with an <see cref="EntityLook.Owner"/> follow its <see cref="EntityLook.Pose"/> this frame.</summary>
    void Skin(EntityLook look);

    /// <summary>No entity has the look any more.</summary>
    void Release(EntityLook look);

    /// <summary>
    /// The look may be drawn later: what its mesh needs besides the GPU's memory is made now, so that the first draw allocates nothing. Until <see cref="Release"/>.
    /// </summary>
    void Expect(EntityLook look)
    {
    }

    /// <summary>Something that may be drawn later has <paramref name="material"/>: what takes long for it can be prepared ahead.</summary>
    void Expect(Material material)
    {
    }

    /// <summary>The end of one <see cref="Expect"/>.</summary>
    void Forget(Material material)
    {
    }
}

/// <summary>
/// The <see cref="MeshInstance"/>s of a tree's entities in the <see cref="RenderWorld"/> (ADR 0350): one row each. Once a frame
/// <see cref="Extract"/> goes over the chunks somebody wrote since the last one; what only moved is written on the job workers.
/// </summary>
internal sealed class EntityMeshes : IJobChunk
{
    /// <summary>Set in the object id of an entity's instance; the rest is its <see cref="Entity.Index"/>.</summary>
    public const uint ObjectIdBit = 1u << 31;

    private const int RowsPerSlice = 512;
    private const int SkinnedPerSlice = 8;
    private const int SkinnedWeight = 64; // a palette takes as long as about this many matrices
    private const int PageBits = 10;
    private const int RowsPerPage = 1 << PageBits;
    private const int HiddenPerFrame = 4; // looks that no entity shows yet and that are put on the GPU in a frame: a tile of a terrain comes with hundreds
    private const int RowsForJobs = 1024; // fewer are written before a sleeping worker would have started

    private static readonly ProfilerMarker ExtractMarker = new("Entity meshes extract", ProfilerCategory.Render);

    private readonly World _world;
    private readonly Query _query;
    private readonly EntityMultiMeshes _multis;
    private readonly Dictionary<(ResourceHandle<Mesh> Mesh, ResourceHandle<Material> Material, ResourceHandle<Material> Overlay, Entity Owner), EntityLook> _looks = [];
    private readonly List<EntityLook> _followed = []; // those brought up to date every frame; the others wait until an entity with one is shown
    private readonly List<EntityLook> _unused = [];
    private readonly Stack<int> _free = new();
    private readonly GoneRows _gone;
    private Row[][] _rows = []; // by slot, in pages: one more costs the same however many there are, where a longer array would be a copy of all in one frame
    private GlobalTransform[][] _places = []; // likewise: where the row was written, apart so that finding what moved reads little
    private int _slotCount;
    private int _count;
    private Slice[] _slices = [];
    private int _sliceCount;
    private World3D? _world3D;
    private IEntityLooks? _renderer;
    private RenderWorld? _render;
    private WorldCell _origin;
    private ulong _lastRun;
    private uint _frame;
    private int _hiddenLeft;
    private bool _moves;

    /// <summary>What the render world was last told of an entity.</summary>
    private struct Row
    {
        public Entity Owner;
        public Entity Render;
        public EntityLook? Look;
        public MeshInstance Given;
        public Skinned Skinned;
        public VisibilityRange Range;
        public BillboardMode Faces;

        /// <summary>The columns say it is drawn.</summary>
        public bool Shown;

        /// <summary>Shown since the last write of its matrix: it starts at rest.</summary>
        public bool Fresh;

        /// <summary>Its bounds or range have to be written also when it did not move.</summary>
        public bool Dirty;

        public bool Mirrored;
    }

    private sealed class Slice
    {
        public bool Skinned;
        public ChunkView Chunk;
        public readonly List<Entity> Strays = [];
        public readonly List<int> Turned = []; // slots whose matrix began or ceased to mirror
    }

    public EntityMeshes(World world)
    {
        _world = world;
        _query = world.Query<MeshInstance, LocalTransform>();
        _multis = new EntityMultiMeshes(world);
        _gone = new GoneRows(this);
        world.AdvanceChangeTick(); // the tick before the first run is one that something can be newer than
    }

    private ref Row RowAt(int slot) => ref _rows[slot >> PageBits][slot & (RowsPerPage - 1)];

    private ref GlobalTransform PlaceAt(int slot) => ref _places[slot >> PageBits][slot & (RowsPerPage - 1)];

    /// <summary>Entities with a row in the render world.</summary>
    public int Count => _count;

    /// <summary>Whether there is something to draw, or to take away.</summary>
    public bool Any
    {
        get
        {
            if (_count > 0 || _multis.Any)
                return true;
            foreach (var chunk in _query)
                return chunk.Count > 0;
            return false;
        }
    }

    /// <summary>The <see cref="MultiMeshInstance"/>s, which every view draws apart.</summary>
    public EntityMultiMeshes Multis => _multis;

    /// <summary>Has <paramref name="world3D"/> draw the entities.</summary>
    public void ShowIn(World3D world3D)
    {
        if (ReferenceEquals(_world3D, world3D))
            return;
        Clear();
        _world3D = world3D;
        world3D.EntityMeshes = this;
    }

    /// <summary>How the entity in place <paramref name="slot"/> turns to the camera.</summary>
    public BillboardMode FacesAt(int slot) => RowAt(slot).Faces;

    /// <summary>The range of the entity in place <paramref name="slot"/>.</summary>
    public ref readonly VisibilityRange RangeAt(int slot) => ref RowAt(slot).Range;

    /// <summary>
    /// Writes to <paramref name="render"/> what changed since the last call. <paramref name="moves"/>: the world was drawn in the frame before, so
    /// a different matrix is motion.
    /// </summary>
    public void Extract(IEntityLooks renderer, RenderWorld render, WorldCell origin, uint frame, bool moves, JobScheduler? jobs = null)
    {
        using var scope = ExtractMarker.Auto();
        if (!ReferenceEquals(_renderer, renderer) || !ReferenceEquals(_render, render))
        {
            TakeAll();
            (_renderer, _render) = (renderer, render);
        }

        _multis.Extract(renderer, origin, _lastRun);
        (_frame, _moves) = (frame, moves);
        var all = origin != _origin;
        _origin = origin;
        var looksChanged = false;
        _hiddenLeft = HiddenPerFrame;
        for (var i = 0; i < _followed.Count;)
        {
            var look = _followed[i];
            if (look.Shown == 0 && look.Ready) // hidden, like the levels of a terrain that are not drawn: no entity shows what changes
            {
                Unfollow(look);
                continue;
            }

            if (!look.Waits || look.Shown > 0 || TakesHidden())
            {
                look.Waits = false;
                renderer.Update(look);
                if (look.Shown == 0)
                    PrepareSet(look);
                looksChanged |= look.Changed && look.Shown > 0; // hidden ones are read when they are shown
            }

            i++;
        }

        var rows = 0;
        var written = 0;
        _sliceCount = 0;
        foreach (var chunk in _query)
        {
            rows += chunk.Count;
            var skinned = chunk.Has<Skinned>();
            var settings = looksChanged || chunk.HasChanged<MeshInstance>(_lastRun) || (chunk.Has<VisibilityRange>() && chunk.HasChanged<VisibilityRange>(_lastRun))
                || (chunk.Has<FacesCamera>() && chunk.HasChanged<FacesCamera>(_lastRun))
                || (skinned && chunk.HasChanged<Skinned>(_lastRun));
            if (settings)
                Check(chunk);
            else if (!all && !skinned && !(chunk.Has<GlobalTransform>() ? chunk.HasChanged<GlobalTransform>(_lastRun) : chunk.HasChanged<LocalTransform>(_lastRun))
                && !(chunk.Has<WorldCell>() && chunk.HasChanged<WorldCell>(_lastRun)))
                continue;

            if (skinned)
                _world.Skeletons.Solve(jobs); // several meshes may read one skeleton
            var size = skinned ? SkinnedPerSlice : RowsPerSlice;
            for (var first = 0; first < chunk.Count; first += size)
                AddSlice(chunk.Slice(first, Math.Min(size, chunk.Count - first)), skinned);
            written += chunk.Count * (skinned ? SkinnedWeight : 1);
        }

        if (rows != _count) // every row has a place of its own now, so the rest are of entities that are gone
            TakeBack(jobs);
        if (written >= RowsForJobs)
            (jobs ?? Jobs.Shared).Schedule(_sliceCount, this, default, ExtractMarker).Complete();
        else
            for (var i = 0; i < _sliceCount; i++)
                WriteSlice(_slices[i]);

        for (var i = 0; i < _sliceCount; i++)
        {
            var slice = _slices[i];
            if (slice.Skinned)
                Skin(slice.Chunk);
            foreach (var slot in slice.Turned)
                Describe(ref RowAt(slot));
            slice.Turned.Clear();
            render.AddStrays(slice.Strays);
            slice.Strays.Clear();
            slice.Chunk = default;
        }

        ReleaseUnused();
        _lastRun = _world.ChangeTick;
        _world.AdvanceChangeTick();
    }

    /// <summary>Takes everything out of the render world and lets go of the looks.</summary>
    public void Clear()
    {
        TakeAll();
        if (_world3D is not null)
            _world3D.EntityMeshes = null;
        (_world3D, _renderer, _render) = (null, null, null);
    }

    private void AddSlice(in ChunkView chunk, bool skinned)
    {
        if (_sliceCount == _slices.Length)
            Array.Resize(ref _slices, Math.Max(16, _slices.Length * 2));
        var slice = _slices[_sliceCount++] ??= new Slice();
        (slice.Chunk, slice.Skinned) = (chunk, skinned);
    }

    // Gives new entities a row, and reads the settings of the others again where they changed.
    private void Check(in ChunkView chunk)
    {
        var entities = chunk.Entities;
        var instances = chunk.ReadColumn<MeshInstance>();
        var ranges = chunk.Has<VisibilityRange>() ? chunk.ReadColumn<VisibilityRange>() : default;
        var skins = chunk.Has<Skinned>() ? chunk.ReadColumn<Skinned>() : default;
        var faces = chunk.Has<FacesCamera>() ? chunk.ReadColumn<FacesCamera>() : default;
        for (var i = 0; i < instances.Length; i++)
        {
            ref readonly var instance = ref instances[i];
            var slot = instance.Slot - 1;
            var known = slot >= 0 && slot < _slotCount && RowAt(slot).Owner == entities[i];
            if (!known)
            {
                slot = Add(entities[i]);
                chunk.Column<MeshInstance>()[i].Slot = slot + 1;
            }

            ref var row = ref RowAt(slot);
            var range = ranges.IsEmpty ? default : ranges[i];
            var skinned = skins.IsEmpty ? default : skins[i];
            var facing = faces.IsEmpty ? BillboardMode.Disabled : faces[i].Mode;
            var owner = !skins.IsEmpty && instance.Mesh.Value is { IsSkinned: true } ? entities[i] : default;
            if (known && !row.Look!.Changed && Same(row.Given, instance) && Same(row.Range, range) && Same(row.Skinned, skinned) && row.Faces == facing && row.Look.Owner == owner)
                continue;
            var (look, wasShown) = (row.Look, row.Given.Visible);
            if (look is null || look.Mesh != instance.Mesh || look.Material != instance.Material || look.Overlay != instance.Overlay || look.Owner != owner)
            {
                row.Look = Take(instance, owner);
                if (look is not null)
                    Leave(look, wasShown);
                wasShown = false;
            }

            if (instance.Visible && !wasShown)
                Show(row.Look!);
            else if (!instance.Visible && wasShown)
                row.Look!.Shown--;
            row.Given = instance;
            row.Range = range;
            row.Skinned = skinned;
            row.Faces = facing;
            row.Dirty = true;
            Describe(ref row);
        }
    }

    private int Add(Entity entity)
    {
        if (!_free.TryPop(out var slot))
        {
            slot = _slotCount++;
            if (slot >> PageBits == _rows.Length)
            {
                _rows = [.. _rows, new Row[RowsPerPage]];
                _places = [.. _places, new GlobalTransform[RowsPerPage]];
            }
        }

        RowAt(slot) = new Row { Owner = entity, Render = _render!.Add(slot, ObjectIdBit | (uint)entity.Index) };
        _count++;
        return slot;
    }

    private void Remove(int slot)
    {
        ref var row = ref RowAt(slot);
        _render!.Remove(row.Render);
        Leave(row.Look!, row.Given.Visible);
        row = default;
        _free.Push(slot);
        _count--;
    }

    private void TakeBack(JobScheduler? jobs)
    {
        var pages = (_slotCount + RowsPerPage - 1) >> PageBits;
        _gone.Find(pages, _slotCount >= RowsForJobs ? jobs ?? Jobs.Shared : null);
        for (var page = 0; page < pages; page++)
        {
            foreach (var slot in _gone.In(page))
                Remove(slot);
        }
    }

    // Looks for the rows whose entity is gone: that asks the world for each, in no order, so with tens of thousands it is worth the workers.
    private sealed class GoneRows(EntityMeshes meshes) : IJobChunk
    {
        private readonly List<List<int>> _pages = [];

        public List<int> In(int page) => _pages[page];

        public void Find(int pages, JobScheduler? jobs)
        {
            while (_pages.Count < pages)
                _pages.Add([]);
            if (jobs is not null)
                jobs.Schedule(pages, this, default, ExtractMarker).Complete();
            else
                for (var page = 0; page < pages; page++)
                    Execute(page, 0);
        }

        public void Execute(int chunk, int thread)
        {
            var (world, found) = (meshes._world, _pages[chunk]);
            found.Clear();
            var first = chunk << PageBits;
            for (var slot = first; slot < Math.Min(first + RowsPerPage, meshes._slotCount); slot++)
            {
                var owner = meshes.RowAt(slot).Owner;
                if (owner != Entity.Null && !(world.TryGet<MeshInstance>(owner, out var instance) && instance.Slot == slot + 1 && world.Has<LocalTransform>(owner)))
                    found.Add(slot);
            }
        }
    }

    private void TakeAll()
    {
        _multis.Clear(_renderer);
        for (var slot = 0; slot < _slotCount; slot++)
            if (RowAt(slot).Owner != Entity.Null)
                Remove(slot);
        ReleaseUnused();
        _free.Clear();
        _slotCount = 0;
        _lastRun = 0;
    }

    private EntityLook Take(in MeshInstance instance, Entity owner)
    {
        var key = (instance.Mesh, instance.Material, instance.Overlay, owner);
        if (!_looks.TryGetValue(key, out var look))
        {
            look = new EntityLook(instance.Mesh, instance.Material, instance.Overlay, owner);
            _looks.Add(key, look);
            look.Waits = !instance.Visible && !TakesHidden();
            if (!look.Waits)
                _renderer!.Update(look);
            if (!instance.Visible)
                PrepareSet(look);
            look.Changed = false; // for those that have had it before, and there are none
            Follow(look);
        }

        look.Users++;
        return look;
    }

    // What a hidden look is drawn with is made while nothing shows it, so that the frame in which an entity does allocates nothing.
    private void PrepareSet(EntityLook look)
    {
        if (look.Ready)
            _renderer!.SetOf(look, mirrored: false);
    }

    // One more entity draws the look, which may have been left as it was for as long as none did.
    private void Show(EntityLook look)
    {
        look.Shown++;
        if (look.Followed >= 0 && look.Ready)
            return;
        look.Waits = false;
        _renderer!.Update(look);
        if (look.Followed < 0)
            Follow(look);
    }

    // Whether there is time in this frame for one more look that nothing shows. Behind a loading screen there always is.
    private bool TakesHidden() => SceneLoadPacing.IsLoading || _hiddenLeft-- > 0;

    private void Follow(EntityLook look)
    {
        look.Followed = _followed.Count;
        _followed.Add(look);
    }

    private void Unfollow(EntityLook look)
    {
        var last = _followed[^1];
        (_followed[look.Followed], last.Followed) = (last, look.Followed);
        _followed.RemoveAt(_followed.Count - 1);
        look.Followed = -1;
    }

    private void Leave(EntityLook look, bool shown)
    {
        if (shown)
            look.Shown--;
        if (--look.Users == 0)
            _unused.Add(look);
    }

    // At the end of the frame's extraction: another entity may have taken the look since.
    private void ReleaseUnused()
    {
        foreach (var look in _unused)
        {
            if (look.Users > 0 || !_looks.Remove((look.Mesh, look.Material, look.Overlay, look.Owner)))
                continue;
            if (look.Followed >= 0)
                Unfollow(look);
            _renderer!.Release(look);
        }

        _unused.Clear();
    }

    // What the culling knows of an instance besides where it is.
    private void Describe(ref Row row)
    {
        ref var instance = ref _render!.Instance(row.Render);
        var look = row.Look!;
        var shown = row.Given.Visible && look.Ready;
        row.Fresh |= shown && !row.Shown;
        row.Shown = shown;
        if (!shown)
        {
            instance.Flags = RenderInstanceFlags.None;
            return;
        }

        var flags = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;
        if (row.Given.CastsShadows)
            flags |= RenderInstanceFlags.CastsShadows;
        if (row.Mirrored)
            flags |= RenderInstanceFlags.Mirrored;
        if (row.Range.Begin > 0f || row.Range.End > 0f)
            flags |= RenderInstanceFlags.HasRange;
        if (row.Range.Fades)
            flags |= RenderInstanceFlags.Fades;
        if (row.Faces != BillboardMode.Disabled)
            flags |= RenderInstanceFlags.FacesCamera;
        instance.Mesh = look.MeshSlot;
        instance.Set = _renderer!.SetOf(look, row.Mirrored);
        instance.CasterLod = row.Given.ShadowCasterLod;
        instance.Flags = flags;
    }

    // Queues what follows a skeleton.
    private void Skin(in ChunkView chunk)
    {
        foreach (ref readonly var instance in chunk.ReadColumn<MeshInstance>())
        {
            ref readonly var row = ref RowAt(instance.Slot - 1);
            if (row.Shown && !row.Look!.Owner.IsNull)
                _renderer!.Skin(row.Look);
        }
    }

    // Works out how the skeleton moves the vertices; true when that changed.
    private bool Bend(in Row row, in Matrix4x4 model)
    {
        if (row.Look is not { Pose: { } pose } look || row.Given.Mesh.Value is not { } mesh)
            return false;
        var before = pose.Version;
        if (_world.Skeletons.Find(row.Skinned.Skeleton) is not { } skeleton || !EntityPlace.TryModel(_world, row.Skinned.Skeleton, _origin, out var place))
            return false;
        Matrix4x4.Invert(model, out var toMesh);
        return pose.Update(mesh, row.Skinned.Skin.Value, skeleton, place * toMesh) && pose.Version != before;
    }

    void IJobChunk.Execute(int chunk, int thread) => WriteSlice(_slices[chunk]);

    // Where the instances of a slice are.
    private void WriteSlice(Slice slice)
    {
        var chunk = slice.Chunk;
        var instances = chunk.ReadColumn<MeshInstance>();
        var globals = chunk.Has<GlobalTransform>() ? chunk.ReadColumn<GlobalTransform>() : default;
        var locals = chunk.ReadColumn<LocalTransform>();
        var cells = chunk.Has<WorldCell>() ? chunk.ReadColumn<WorldCell>() : default;
        var render = _render!;
        for (var i = 0; i < instances.Length; i++)
        {
            var slot = instances[i].Slot - 1;
            var place = globals.IsEmpty ? GlobalTransform.From(locals[i]) : globals[i];
            if (!cells.IsEmpty || _origin != default)
            {
                var offset = (cells.IsEmpty ? default : cells[i]).RelativeTo(_origin);
                (place.Row0.W, place.Row1.W, place.Row2.W) = (place.Row0.W + offset.X, place.Row1.W + offset.Y, place.Row2.W + offset.Z);
            }

            ref var row = ref RowAt(slot);
            if (!row.Shown || (!slice.Skinned && !row.Dirty && !row.Fresh && PlaceAt(slot) == place))
                continue;
            var model = Matrix4x4.Transpose(new Matrix4x4(
                place.Row0.X, place.Row0.Y, place.Row0.Z, place.Row0.W,
                place.Row1.X, place.Row1.Y, place.Row1.Z, place.Row1.W,
                place.Row2.X, place.Row2.Y, place.Row2.Z, place.Row2.W,
                0f, 0f, 0f, 1f));
            if (slice.Skinned && !Bend(row, model) && !row.Dirty && !row.Fresh && PlaceAt(slot) == place)
                continue;
            PlaceAt(slot) = place;
            var bounds = row.Look!.Pose is { JointCount: > 0 } pose ? pose.Bounds : row.Look.Bounds;
            var range = row.Range.ToRenderRange();
            range.LodBias = row.Given.LodBias;
            range.MaxScale = LodSelection.MaxScale(model);
            var inWorld = row.Faces == BillboardMode.Disabled ? bounds.Transform(model) : Billboard.Reach(bounds, model);
            if (render.Write(row.Render, model, inWorld, range, _frame, _moves && !row.Fresh))
                slice.Strays.Add(row.Render);
            row.Dirty = row.Fresh = false;
            var mirrored = MeshRenderer.IsMirrored(model);
            if (mirrored == row.Mirrored)
                continue;
            row.Mirrored = mirrored;
            slice.Turned.Add(slot);
        }
    }

    private static bool Same<T>(in T a, in T b)
        where T : unmanaged =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in b)));
}
