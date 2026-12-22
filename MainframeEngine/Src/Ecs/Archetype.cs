using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void MarkAll(uint tick)
    {
        // Runs for every row added or moved. Ticks holds at least 8, so up to 8 columns are one store.
        var ticks = Ticks;
        if (Archetype.Ids.Length <= 8)
            Vector256.Create(tick).CopyTo(ticks);
        else
            ticks.AsSpan().Fill(tick);
    }

    public Entity* Entities => (Entity*)Data;

    public static byte* AllocateMemory() => (byte*)NativeMemory.AlignedAlloc(Bytes, MemoryAlignment);

    public static void FreeMemory(byte* data) => NativeMemory.AlignedFree(data);
}

/// <summary>One column to copy when a row moves: where it starts in both chunks, and its bytes per entity.</summary>
internal readonly record struct ColumnCopy(int SourceOffset, int TargetOffset, int Size);

/// <summary>The step from one archetype to the one with a component more or less, worked out once.</summary>
internal sealed class ArchetypeEdge(Archetype target, ColumnCopy[] copies)
{
    public readonly Archetype Target = target;

    /// <summary>The columns both archetypes have; tags left out.</summary>
    public readonly ColumnCopy[] Copies = copies;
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

    /// <summary>The columns with data, each onto itself: what filling a freed row from another row copies.</summary>
    public readonly ColumnCopy[] RowCopies;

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
    private ArchetypeEdge?[] _withAdded = [];
    private ArchetypeEdge?[] _withRemoved = [];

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

        RowCopies = CopiesTo(this);
    }

    /// <summary>The column of component <paramref name="id"/>, or -1 when the archetype does not have it.</summary>
    public int ColumnOf(int id)
    {
        var columns = _columnById;
        return (uint)id < (uint)columns.Length ? columns[id] : -1;
    }

    public bool Has(int id) => ColumnOf(id) >= 0;

    public ArchetypeEdge? GetWithAdded(int id) => (uint)id < (uint)_withAdded.Length ? _withAdded[id] : null;

    public ArchetypeEdge? GetWithRemoved(int id) => (uint)id < (uint)_withRemoved.Length ? _withRemoved[id] : null;

    public ArchetypeEdge SetWithAdded(int id, Archetype target) => SetEdge(ref _withAdded, id, target);

    public ArchetypeEdge SetWithRemoved(int id, Archetype target) => SetEdge(ref _withRemoved, id, target);

    public string Describe()
    {
        if (Ids.Length == 0)
            return "(none)";
        var names = new string[Ids.Length];
        for (var i = 0; i < Ids.Length; i++)
            names[i] = ComponentRegistry.Info(Ids[i]).Type.Name;
        return string.Join(", ", names);
    }

    private ArchetypeEdge SetEdge(ref ArchetypeEdge?[] edges, int id, Archetype target)
    {
        if (id >= edges.Length)
            Array.Resize(ref edges, Math.Max(id + 1, edges.Length * 2));
        var edge = new ArchetypeEdge(target, CopiesTo(target));
        edges[id] = edge;
        return edge;
    }

    /// <summary>The columns with data that this archetype and <paramref name="target"/> share.</summary>
    private ColumnCopy[] CopiesTo(Archetype target)
    {
        var copies = new List<ColumnCopy>(Ids.Length);
        for (var column = 0; column < Ids.Length; column++)
        {
            var other = target.ColumnOf(Ids[column]);
            if (other >= 0 && Sizes[column] > 0)
                copies.Add(new ColumnCopy(Offsets[column], target.Offsets[other], Sizes[column]));
        }

        return [.. copies];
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
