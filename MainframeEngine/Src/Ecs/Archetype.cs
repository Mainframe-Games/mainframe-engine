using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// One 16 KB block of an <see cref="Ecs.Archetype"/>'s entities, struct-of-arrays: the entity handles, then one column
/// per component. The object and its memory are pooled by the world, so the same chunk serves different archetypes over
/// its life.
/// </summary>
internal sealed unsafe class Chunk
{
    /// <summary>Bytes of entity and component data in every chunk.</summary>
    public const int Bytes = 16 * 1024;

    /// <summary>Chunk memory starts on a cache line.</summary>
    public const int MemoryAlignment = 64;

    public byte* Data;
    public Archetype Archetype = null!;
    public int IndexInArchetype;
    public int Count;

    /// <summary>The world's change tick at the last write to each column (docs/engine/ecs.md#change-ticks).</summary>
    public uint[] Ticks = new uint[8];

    /// <summary>Marks every column changed at <paramref name="tick"/>: rows were added or moved in.</summary>
    public void MarkAll(uint tick) => Ticks.AsSpan(0, Archetype.Ids.Length).Fill(tick);

    public Entity* Entities => (Entity*)Data;

    public static byte* AllocateMemory() => (byte*)NativeMemory.AlignedAlloc(Bytes, MemoryAlignment);

    public static void FreeMemory(byte* data) => NativeMemory.AlignedFree(data);
}

/// <summary>
/// Every entity with exactly one set of component types, stored in <see cref="Chunk"/>s. All chunks but the last are
/// full: a removed row is filled from the last row of the last chunk.
/// </summary>
internal sealed class Archetype
{
    public readonly World World;

    /// <summary>Component ids, ascending. Column <c>i</c> holds component <c>Ids[i]</c>.</summary>
    public readonly int[] Ids;

    /// <summary>Bytes per entity of each column; 0 for a tag.</summary>
    public readonly int[] Sizes;

    /// <summary>Where each column starts in a chunk, in bytes.</summary>
    public readonly int[] Offsets;

    /// <summary>One bit per component id.</summary>
    public readonly ulong[] Mask;

    /// <summary>Entities per chunk.</summary>
    public readonly int Capacity;

    public readonly ulong Hash;

    /// <summary>The next archetype whose id set has the same hash.</summary>
    public Archetype? NextInBucket;

    public Chunk[] Chunks = new Chunk[4];
    public int ChunkCount;
    public int EntityCount;

    private readonly int[] _columnById;
    private Archetype?[] _withAdded = [];
    private Archetype?[] _withRemoved = [];

    public Archetype(World world, ReadOnlySpan<int> sortedIds, ulong hash)
    {
        World = world;
        Ids = sortedIds.ToArray();
        Hash = hash;
        Sizes = new int[Ids.Length];
        Offsets = new int[Ids.Length];

        var maxId = Ids.Length == 0 ? -1 : Ids[^1];
        _columnById = new int[maxId + 1];
        Array.Fill(_columnById, -1);
        Mask = new ulong[(maxId >> 6) + 1];
        var bytesPerEntity = sizeof(ulong);
        for (var column = 0; column < Ids.Length; column++)
        {
            var id = Ids[column];
            _columnById[id] = column;
            Mask[id >> 6] |= 1UL << (id & 63);
            Sizes[column] = ComponentRegistry.Info(id).Size;
            bytesPerEntity += Sizes[column];
        }

        // Padding between columns can push the last one past the end: shrink until the layout fits.
        Capacity = Chunk.Bytes / bytesPerEntity;
        while (Capacity > 0 && Layout(Capacity) > Chunk.Bytes)
            Capacity--;
        if (Capacity == 0)
        {
            throw new ArgumentException(
                $"The components {Describe()} take {bytesPerEntity} bytes per entity, more than one {Chunk.Bytes}-byte chunk holds. "
                + "Keep large data in a server table and store a handle in the component.");
        }
    }

    /// <summary>The column of component <paramref name="id"/>, or -1 when the archetype does not have it.</summary>
    public int ColumnOf(int id)
    {
        var columns = _columnById;
        return (uint)id < (uint)columns.Length ? columns[id] : -1;
    }

    public bool Has(int id) => ColumnOf(id) >= 0;

    public Archetype? GetWithAdded(int id) => (uint)id < (uint)_withAdded.Length ? _withAdded[id] : null;

    public Archetype? GetWithRemoved(int id) => (uint)id < (uint)_withRemoved.Length ? _withRemoved[id] : null;

    public void SetWithAdded(int id, Archetype archetype) => SetEdge(ref _withAdded, id, archetype);

    public void SetWithRemoved(int id, Archetype archetype) => SetEdge(ref _withRemoved, id, archetype);

    public string Describe()
    {
        if (Ids.Length == 0)
            return "(none)";
        var names = new string[Ids.Length];
        for (var i = 0; i < Ids.Length; i++)
            names[i] = ComponentRegistry.Info(Ids[i]).Type.Name;
        return string.Join(", ", names);
    }

    private static void SetEdge(ref Archetype?[] edges, int id, Archetype archetype)
    {
        if (id >= edges.Length)
            Array.Resize(ref edges, Math.Max(id + 1, edges.Length * 2));
        edges[id] = archetype;
    }

    /// <summary>Places the columns for <paramref name="capacity"/> entities and returns the bytes used.</summary>
    private int Layout(int capacity)
    {
        var offset = sizeof(ulong) * capacity;
        for (var column = 0; column < Ids.Length; column++)
        {
            var alignment = ComponentRegistry.Info(Ids[column]).Alignment;
            offset = (offset + alignment - 1) & ~(alignment - 1);
            Offsets[column] = offset;
            offset += Sizes[column] * capacity;
        }

        return offset;
    }
}
