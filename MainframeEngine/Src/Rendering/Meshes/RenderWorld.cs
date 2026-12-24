using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What the renderer knows about an instance without asking its node.</summary>
[Flags]
internal enum RenderInstanceFlags : ushort
{
    None = 0,

    /// <summary>The node and all its 3D ancestors are visible.</summary>
    Visible = 1,

    /// <summary>The columns are up to date and the node's GPU mesh and materials exist.</summary>
    Ready = 2,

    /// <summary>
    /// The node can change without saying so (a generated mesh, a pose, a multimesh) or faces each view's camera: every
    /// view asks the node, and the columns hold nothing.
    /// </summary>
    PerFrame = 4,

    CastsShadows = 8,

    /// <summary>The model matrix mirrors: front faces wind the other way.</summary>
    Mirrored = 16,

    /// <summary><see cref="RenderRange"/> has a begin or an end.</summary>
    HasRange = 32,

    /// <summary>The node's class is a game's and may override <see cref="GeometryInstance3D.IsInVisibilityRange(Vector3, in Aabb)"/>.</summary>
    AsksRange = 64,

    /// <summary>The instance fades at the ends of its range.</summary>
    Fades = 128,

    /// <summary>An entity's that is turned to each view's camera: every view places it itself. Its bounds hold it whichever way it is turned.</summary>
    FacesCamera = 256,
}

/// <summary>Which node or entity an instance stands for, and the mesh its columns were read from.</summary>
internal struct RenderInstance
{
    /// <summary>The node's place in <see cref="RenderWorld.NodeAt"/>; for an entity's, the complement of its place in <see cref="EntityMeshes"/>.</summary>
    public int Node;

    /// <summary>It stands for an entity, and there is no node to ask.</summary>
    public readonly bool IsEntity => Node < 0;

    /// <summary>The mesh's place in the renderer's table of meshes.</summary>
    public int Mesh;

    /// <summary>The mesh's generation when the columns were read: a changed mesh has other bounds and surfaces.</summary>
    public int MeshGeneration;

    /// <summary>The instance's <see cref="RenderSet"/>, while it is <see cref="RenderInstanceFlags.Ready"/>.</summary>
    public int Set;

    /// <summary>The node's <see cref="GeometryInstance3D.ObjectId"/>.</summary>
    public uint ObjectId;

    public RenderInstanceFlags Flags;

    public ShadowCasterLod CasterLod;

    /// <summary>The frame (its low 32 bits) the model matrix last changed in: <see cref="RenderPreviousModel"/> holds for that frame.</summary>
    public uint MovedFrame;
}

/// <summary>The instance's model matrix.</summary>
internal struct RenderModel
{
    public Matrix4x4 Value;
}

/// <summary>The model matrix before the last change, for motion vectors (<see cref="RenderInstance.MovedFrame"/>).</summary>
internal struct RenderPreviousModel
{
    public Matrix4x4 Value;
}

/// <summary>The instance's world bounds.</summary>
internal struct RenderBounds
{
    public Aabb World;
}

/// <summary>The distances the instance draws between (0: open), and its level-of-detail values.</summary>
internal struct RenderRange
{
    public float Begin;
    public float End;
    public float LodBias;

    /// <summary>The model matrix's largest scale, which turns a mesh error into a world one.</summary>
    public float MaxScale;

    /// <summary>The distances between which an instance that fades (<see cref="RenderInstanceFlags.Fades"/>) is whole.</summary>
    public float WholeBegin;
    public float WholeEnd;

    /// <summary>Whether an instance that fades is in one of its bands at <paramref name="distance"/>.</summary>
    public readonly bool IsFading(float distance) => distance < WholeBegin || distance > WholeEnd;
}

/// <summary>
/// The render side of a <see cref="World3D"/>'s <see cref="GeometryInstance3D"/>s and <see cref="MeshInstance"/>s (#361, docs/rendering/render-world.md):
/// one entity for each, with what culling needs in columns. Nodes report changes with <see cref="MarkDirty"/>;
/// <c>MeshRenderer.Extract</c> copies the changed ones once per frame, so an unchanged node costs a few bytes read
/// from its chunk and is not touched itself.
/// </summary>
/// <remarks>
/// All instances have the same components. Rows are grouped by area; in one, the last row takes a removed one's place.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "World3D has no end of its own; the ECS world's finalizer frees the chunks with it.")]
internal sealed partial class RenderWorld
{
    private readonly World _entities = new();
    private readonly Query _instances;
    private GeometryInstance3D?[] _nodes = new GeometryInstance3D?[64];
    private int[] _free = new int[16];
    private int _freeCount;
    private int _nodeCount;
    private List<GeometryInstance3D> _dirty = [];
    private List<GeometryInstance3D> _taken = [];

    public RenderWorld() => _instances = _entities.Query<RenderInstance, RenderModel, RenderBounds, RenderRange>();

    /// <summary>The instances' chunks. Iterating blocks <see cref="Add"/> and <see cref="Remove"/>.</summary>
    public Query Instances => _instances;

    public int Count => _entities.EntityCount;

    /// <summary>Nodes waiting to be read.</summary>
    public int DirtyCount => _dirty.Count;

    /// <summary>The frame the renderer last checked every instance's mesh in.</summary>
    public ulong CheckedFrame { get; set; }

    /// <summary>How often a mesh of the renderer had changed when the instances were last compared with their meshes.</summary>
    public int SeenMeshChanges { get; set; }

    /// <summary>Goes up when rows move or their values change.</summary>
    public int Version { get; private set; }

    /// <summary>Goes up when rows move or go: <see cref="RenderRows"/> of an earlier value must not be read.</summary>
    public int RowVersion { get; private set; }

    /// <summary>The frame nodes were last read in. A gap before the current one means there is no motion to show.</summary>
    public uint ReadFrame { get; set; }

    /// <summary>The renderer whose meshes the columns refer to.</summary>
    public MeshRenderer? Renderer { get; set; }

    /// <summary><see cref="Material.ChainGeneration"/> when the instances were last read.</summary>
    public int ChainGeneration { get; set; }

    public GeometryInstance3D NodeAt(int index) => _nodes[index]!;

    public void Add(GeometryInstance3D node)
    {
        var index = _freeCount > 0 ? _free[--_freeCount] : _nodeCount++;
        if (index == _nodes.Length)
            Array.Resize(ref _nodes, _nodes.Length * 2);
        _nodes[index] = node;
        node.RenderEntity = _entities.Spawn(new RenderInstance { Node = index, ObjectId = node.ObjectId }, default(RenderModel), default(RenderPreviousModel), default(RenderBounds), default(RenderRange));
        Version++;
        RowVersion++;
        MarkDirty(node);
    }

    /// <summary>Adds the instance of an entity, not drawn yet. <see cref="EntityMeshes"/> keeps it up to date.</summary>
    /// <param name="slot">Its place there.</param>
    /// <param name="objectId">What the ID pass writes.</param>
    public Entity AddEntity(int slot, uint objectId)
    {
        Version++;
        RowVersion++;
        return _entities.Spawn(new RenderInstance { Node = ~slot, ObjectId = objectId }, default(RenderModel), default(RenderPreviousModel), default(RenderBounds), default(RenderRange));
    }

    public void RemoveEntity(Entity instance)
    {
        if (_entities.GroupOf(instance) is { } area)
            Leave(area);
        _entities.Despawn(instance);
        Version++;
        RowVersion++;
    }

    public void Remove(GeometryInstance3D node)
    {
        var index = _entities.Read<RenderInstance>(node.RenderEntity).Node;
        if (_entities.GroupOf(node.RenderEntity) is { } area)
            Leave(area);
        _entities.Despawn(node.RenderEntity);
        node.RenderEntity = default;
        Version++;
        RowVersion++;
        _nodes[index] = null;
        if (_freeCount == _free.Length)
            Array.Resize(ref _free, _free.Length * 2);
        _free[_freeCount++] = index;
        if (node.RenderDirtyPlace > 0)
        {
            // A world that is never drawn (a headless server) never empties the list: removing must not search it.
            var last = _dirty[^1];
            _dirty[node.RenderDirtyPlace - 1] = last;
            last.RenderDirtyPlace = node.RenderDirtyPlace;
            _dirty.RemoveAt(_dirty.Count - 1);
            node.RenderDirtyPlace = 0;
        }
    }

    /// <summary>Has the renderer read <paramref name="node"/> again before it draws.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void MarkDirty(GeometryInstance3D node)
    {
        if (node.RenderDirtyPlace > 0)
            return;
        _dirty.Add(node);
        node.RenderDirtyPlace = _dirty.Count;
    }

    public void MarkAllDirty()
    {
        for (var i = 0; i < _nodeCount; i++)
            if (_nodes[i] is { } node)
                MarkDirty(node);
    }

    /// <summary>
    /// The nodes to read now. Marking one while the list is walked puts it on the next list. Call
    /// <see cref="FinishDirty"/> after.
    /// </summary>
    public List<GeometryInstance3D> TakeDirty()
    {
        (_dirty, _taken) = (_taken, _dirty);
        foreach (var node in _taken)
            node.RenderDirtyPlace = 0;
        return _taken;
    }

    public void FinishDirty() => _taken.Clear();

    /// <summary>The node's row, to change.</summary>
    public ref RenderInstance Instance(GeometryInstance3D node) => ref Instance(node.RenderEntity);

    public ref RenderInstance Instance(Entity instance)
    {
        Version++;
        return ref _entities.Get<RenderInstance>(instance);
    }

    /// <summary>The node's place in <see cref="NodeAt"/>.</summary>
    public int IndexOf(GeometryInstance3D node) => _entities.Read<RenderInstance>(node.RenderEntity).Node;

    /// <summary>
    /// Stores everything read from a node in frame <paramref name="frame"/>. <paramref name="moves"/>: the instance was there in
    /// the frame before, so a different matrix is motion; else it starts at rest.
    /// </summary>
    public void Write(GeometryInstance3D node, in Matrix4x4 model, in Aabb bounds, in RenderRange range, uint frame, bool moves)
    {
        if (Write(node.RenderEntity, model, bounds, range, frame, moves))
            _strays.Add(node.RenderEntity);
    }

    /// <summary>
    /// The same for any instance. Threads may write different ones at a time: true asks for it to be passed to <see cref="AddStrays"/>, and after
    /// all of them comes <see cref="OnWritten"/>.
    /// </summary>
    public bool Write(Entity instance, in Matrix4x4 model, in Aabb bounds, in RenderRange range, uint frame, bool moves)
    {
        // Looked up once for all columns: this runs for every instance that moves.
        var chunk = _entities.Locate(instance, out var row);
        ref var current = ref Column<RenderModel>(chunk, row).Value;
        ref var movedFrame = ref Column<RenderInstance>(chunk, row).MovedFrame;
        if (!moves || movedFrame != frame) // read twice in a frame: the first time saw last frame's matrix
            Column<RenderPreviousModel>(chunk, row).Value = moves ? current : model;
        movedFrame = frame;
        current = model;
        Column<RenderBounds>(chunk, row).World = bounds;
        Column<RenderRange>(chunk, row) = range;
        return !IsInArea(chunk.Archetype.IsGroup ? chunk.Archetype.Group : null, bounds);
    }

    // Marks the column changed, as World.Get does.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private unsafe ref T Column<T>(Chunk chunk, int row)
        where T : unmanaged
    {
        var column = chunk.Archetype.ColumnOf(ComponentType<T>.Id);
        chunk.Ticks[column] = _entities.ChangeTick;
        return ref ((T*)(chunk.Data + chunk.Offsets[column]))[row];
    }

    /// <summary>Lists instances that are outside their area.</summary>
    public void AddStrays(List<Entity> strays) => _strays.AddRange(strays);

    /// <summary>Instances were written without a node.</summary>
    public void OnWritten() => Version++;
}
