using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What the renderer knows about an instance. The culling shader (<c>SceneCull.vk.comp</c>) reads the same values.</summary>
[Flags]
internal enum RenderInstanceFlags : ushort
{
    None = 0,

    /// <summary>It is shown.</summary>
    Visible = 1,

    /// <summary>The columns are up to date and its mesh and materials are on the GPU.</summary>
    Ready = 2,

    CastsShadows = 8,

    /// <summary>The model matrix mirrors: front faces wind the other way.</summary>
    Mirrored = 16,

    /// <summary><see cref="RenderRange"/> has a begin or an end.</summary>
    HasRange = 32,

    /// <summary>The instance fades at the ends of its range.</summary>
    Fades = 128,

    /// <summary>It is turned to each view's camera: every view places it itself. Its bounds hold it whichever way it is turned.</summary>
    FacesCamera = 256,
}

/// <summary>What an instance draws, and which entity it stands for.</summary>
internal struct RenderInstance
{
    /// <summary>The entity's place in <see cref="EntityMeshes"/>.</summary>
    public int Slot;

    /// <summary>The mesh's place in the renderer's table of meshes.</summary>
    public int Mesh;

    /// <summary>The instance's <see cref="RenderSet"/>, while it is <see cref="RenderInstanceFlags.Ready"/>.</summary>
    public int Set;

    /// <summary>What the ID pass writes for it.</summary>
    public uint ObjectId;

    public RenderInstanceFlags Flags;

    public ShadowCasterLod CasterLod;

    /// <summary>The frame (its low 32 bits) the model matrix last changed in: <see cref="RenderPreviousModel"/> holds for that frame.</summary>
    public uint MovedFrame;

    /// <summary>The world's change tick when anything of the row was last written: with <see cref="Slot"/> it says whether a copy of the row is current.</summary>
    public ulong Revision;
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
/// The render side of a <see cref="World3D"/>'s <see cref="MeshInstance"/>s (#361, docs/rendering/render-world.md): one entity of its own for
/// each, with what culling needs in columns. <see cref="EntityMeshes"/> writes to it what changed, once per frame.
/// </summary>
/// <remarks>
/// All instances have the same components. Rows are grouped by area; in one, the last row takes a removed one's place.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "World3D has no end of its own; the ECS world's finalizer frees the chunks with it.")]
internal sealed partial class RenderWorld
{
    private readonly World _entities = new();
    private readonly Query _instances;

    public RenderWorld() => _instances = _entities.Query<RenderInstance, RenderModel, RenderBounds, RenderRange>();

    /// <summary>The instances' chunks. Iterating blocks <see cref="Add"/> and <see cref="Remove"/>.</summary>
    public Query Instances => _instances;

    public int Count => _entities.EntityCount;

    /// <summary>Goes up when rows move or go: <see cref="RenderRows"/> of an earlier value must not be read.</summary>
    public int RowVersion { get; private set; }

    /// <summary>The renderer's frame it was last brought up to date in.</summary>
    public ulong ReadIn { get; set; }

    /// <summary>Adds an instance, not drawn yet.</summary>
    /// <param name="slot">The entity's place in <see cref="EntityMeshes"/>.</param>
    /// <param name="objectId">What the ID pass writes.</param>
    public Entity Add(int slot, uint objectId)
    {
        RowVersion++;
        return _entities.Spawn(new RenderInstance { Slot = slot, ObjectId = objectId, Revision = _entities.ChangeTick }, default(RenderModel), default(RenderPreviousModel), default(RenderBounds), default(RenderRange));
    }

    public void Remove(Entity instance)
    {
        if (_entities.GroupOf(instance) is { } area)
            Leave(area);
        _entities.Despawn(instance);
        RowVersion++;
    }

    /// <summary>The instance's row, to change.</summary>
    public ref RenderInstance Instance(Entity instance)
    {
        ref var row = ref _entities.Get<RenderInstance>(instance);
        row.Revision = _entities.ChangeTick;
        return ref row;
    }

    /// <summary>
    /// Stores where an instance is in frame <paramref name="frame"/>. <paramref name="moves"/>: it was there in the frame before, so a different matrix is
    /// motion; else it starts at rest. Threads may write different ones at a time: true asks for it to be passed to <see cref="AddStrays"/> after all of them.
    /// </summary>
    public bool Write(Entity instance, in Matrix4x4 model, in Aabb bounds, in RenderRange range, uint frame, bool moves)
    {
        // Looked up once for all columns: this runs for every instance that moves.
        var chunk = _entities.Locate(instance, out var row);
        ref var current = ref Column<RenderModel>(chunk, row).Value;
        ref var written = ref Column<RenderInstance>(chunk, row);
        if (!moves || written.MovedFrame != frame) // read twice in a frame: the first time saw last frame's matrix
            Column<RenderPreviousModel>(chunk, row).Value = moves ? current : model;
        written.MovedFrame = frame;
        written.Revision = _entities.ChangeTick;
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
}
