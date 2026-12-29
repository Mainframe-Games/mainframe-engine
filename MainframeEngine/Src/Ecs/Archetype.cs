using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace MainframeEngine.Ecs;

/// <summary>
/// One 16 or 128 KB block of an <see cref="Ecs.Archetype"/>'s entities, struct-of-arrays: the entity handles, then one column
/// per component. The object and its memory are pooled by the world, so the same chunk serves different archetypes over
/// its life, always at the same size.
/// </summary>
internal sealed unsafe class Chunk
{
    /// <summary>Bytes of entity and component data in an archetype's first chunks, and the most one entity can take.</summary>
    public const int SmallBytes = 16 * 1024;

    /// <summary>
    /// Bytes in the chunks after them. The memory system streams a column well only in long stretches: on an M5 a loop
    /// over 1M entities takes a third less time than with 16 KB, close to one contiguous array (ADR 0324).
    /// </summary>
    public const int LargeBytes = 128 * 1024;

    /// <summary>Chunk memory starts on a cache line.</summary>
    public const int MemoryAlignment = 64;

    /// <summary>A small number of its own among the world's chunks, for arrays indexed by chunk.</summary>
    public readonly int Id;
    public readonly bool IsLarge;
    public byte* Data;

    /// <summary>Where the archetype's columns start in a chunk of this size, in bytes.</summary>
    public int[] Offsets = [];

    /// <summary>Entities the chunk holds when full.</summary>
    public int Capacity;

    public Archetype Archetype = null!;
    public int IndexInArchetype;
    public int Count;

    /// <summary>The world's change tick at the last write to each column (docs/engine/ecs.md#change-ticks).</summary>
    public ulong[] Ticks = new ulong[8];

    /// <summary>The change tick at which a row was last added or moved in.</summary>
    public ulong RowsTick;

    /// <summary>Marks every column changed at <paramref name="tick"/>: rows were added or moved in.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void MarkAll(ulong tick)
    {
        // Runs for every row added or moved. Ticks holds at least 8, and more only for more columns.
        RowsTick = tick;
        var ticks = Ticks;
        if (ticks.Length <= 8)
            Vector512.Create(tick).CopyTo(ticks); // all 8
        else
            ticks.AsSpan().Fill(tick);
    }

    public Entity* Entities => (Entity*)Data;

    public Chunk(int id, bool large)
    {
        Id = id;
        IsLarge = large;
        Data = (byte*)NativeMemory.AlignedAlloc(large ? LargeBytes : (nuint)SmallBytes, MemoryAlignment);
    }

    public static void FreeMemory(byte* data) => NativeMemory.AlignedFree(data);
}

/// <summary>One column to copy when a row moves: where it starts in both chunks, and its bytes per entity.</summary>
internal readonly record struct ColumnCopy(int SourceOffset, int TargetOffset, int Size);

/// <summary>
/// The columns to copy when a row moves from one archetype to another, listed for each pair of chunk sizes, so that a
/// move looks nothing up per column.
/// </summary>
internal readonly struct RowCopies(Archetype source, Archetype target)
{
    private readonly ColumnCopy[] _smallToSmall = List(source, source.Small, target, target.Small);
    private readonly ColumnCopy[] _smallToLarge = List(source, source.Small, target, target.Large);
    private readonly ColumnCopy[] _largeToSmall = List(source, source.Large, target, target.Small);
    private readonly ColumnCopy[] _largeToLarge = List(source, source.Large, target, target.Large);

    public ColumnCopy[] Between(Chunk source, Chunk target) => source.IsLarge
        ? target.IsLarge ? _largeToLarge : _largeToSmall
        : target.IsLarge ? _smallToLarge : _smallToSmall;

    /// <summary>The columns with data that both archetypes have.</summary>
    private static ColumnCopy[] List(Archetype source, in ChunkLayout from, Archetype target, in ChunkLayout to)
    {
        var copies = new List<ColumnCopy>(source.Ids.Length);
        for (var column = 0; column < source.Ids.Length; column++)
        {
            var other = target.ColumnOf(source.Ids[column]);
            if (other >= 0 && source.Sizes[column] > 0)
                copies.Add(new ColumnCopy(from.Offsets[column], to.Offsets[other], source.Sizes[column]));
        }

        return [.. copies];
    }
}

/// <summary>How one archetype fills a chunk of one size.</summary>
internal readonly record struct ChunkLayout(int Capacity, int[] Offsets);

/// <summary>The step from one archetype to the one with a component more or less, worked out once.</summary>
internal sealed class ArchetypeEdge(Archetype target, RowCopies copies)
{
    public readonly Archetype Target = target;

    /// <summary>The columns both archetypes have; tags left out.</summary>
    public readonly RowCopies Copies = copies;
}

/// <summary>
/// Every entity with exactly one set of component types, stored in <see cref="Chunk"/>s. All chunks but the last are
/// full: a removed row is filled from the last row of the last chunk. Entities that <see cref="World.SetGroup"/> puts in a
/// group have an archetype object of their own, with the same components, so their chunks hold that group only.
/// </summary>
internal sealed class Archetype
{
    public readonly World World;

    /// <summary>Component ids, ascending. Column <c>i</c> holds component <c>Ids[i]</c>.</summary>
    public readonly int[] Ids;

    /// <summary>Bytes per entity of each column; 0 for a tag.</summary>
    public readonly int[] Sizes;

    /// <summary>Small chunks an archetype gets before large ones, together as big as one large chunk.</summary>
    public const int SmallChunks = Chunk.LargeBytes / Chunk.SmallBytes;

    public readonly ChunkLayout Small;
    public readonly ChunkLayout Large;

    /// <summary>The columns with data, each onto itself: what filling a freed row from another row copies.</summary>
    public readonly RowCopies RowCopies;

    /// <summary>One bit per component id.</summary>
    public readonly ulong[] Mask;

    public readonly ulong Hash;

    /// <summary>The next archetype whose id set has the same hash.</summary>
    public Archetype? NextInBucket;

    public Chunk[] Chunks = new Chunk[4];
    public int ChunkCount;
    public int EntityCount;

    /// <summary>The archetype of the entities with these components outside any group; itself for that one.</summary>
    public readonly Archetype Ungrouped;

    /// <summary>The group its entities are in, when <see cref="IsGroup"/>.</summary>
    public long Group;

    /// <summary>The groups of this archetype that have entities, and archetype objects whose group emptied, for the next one.</summary>
    public Dictionary<long, Archetype>? Groups;
    public Stack<Archetype>? EmptyGroups;

    public bool IsGroup => !ReferenceEquals(Ungrouped, this);

    private readonly int[] _columnById;
    private ArchetypeEdge?[] _withAdded = [];
    private ArchetypeEdge?[] _withRemoved = [];

    public Archetype(World world, ReadOnlySpan<int> sortedIds, ulong hash)
    {
        World = world;
        Ungrouped = this;
        Ids = sortedIds.ToArray();
        Hash = hash;
        Sizes = new int[Ids.Length];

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

        Small = Layout(Chunk.SmallBytes, bytesPerEntity, 1);
        if (Small.Capacity == 0)
        {
            throw new ArgumentException(
                $"The components {Describe()} take {bytesPerEntity} bytes per entity, more than one {Chunk.SmallBytes}-byte chunk holds. "
                + "Keep large data in a server table and store a handle in the component.");
        }

        // Columns of a large chunk start on a cache line, which costs it next to nothing.
        Large = Layout(Chunk.LargeBytes, bytesPerEntity, Chunk.MemoryAlignment);
        RowCopies = new RowCopies(this, this);
    }

    /// <summary>An archetype for a group of <paramref name="ungrouped"/>'s entities.</summary>
    public Archetype(Archetype ungrouped)
    {
        World = ungrouped.World;
        Ungrouped = ungrouped;
        Ids = ungrouped.Ids;
        Hash = ungrouped.Hash;
        Sizes = ungrouped.Sizes;
        Mask = ungrouped.Mask;
        Small = ungrouped.Small;
        Large = ungrouped.Large;
        RowCopies = ungrouped.RowCopies;
        _columnById = ungrouped._columnById;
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
        var edge = new ArchetypeEdge(target, new RowCopies(this, target));
        edges[id] = edge;
        return edge;
    }

    /// <summary>As many entities as fit in <paramref name="bytes"/>, with every column aligned to at least <paramref name="alignment"/>.</summary>
    private ChunkLayout Layout(int bytes, int bytesPerEntity, int alignment)
    {
        // Padding between columns can push the last one past the end: shrink until the layout fits.
        var offsets = new int[Ids.Length];
        var capacity = bytes / bytesPerEntity;
        while (capacity > 0 && Place(offsets, capacity, alignment) > bytes)
            capacity--;
        return new ChunkLayout(capacity, offsets);
    }

    /// <summary>Places the columns for <paramref name="capacity"/> entities and returns the bytes used.</summary>
    private int Place(int[] offsets, int capacity, int minimumAlignment)
    {
        var offset = sizeof(ulong) * capacity;
        for (var column = 0; column < Ids.Length; column++)
        {
            var alignment = Math.Max(ComponentRegistry.Info(Ids[column]).Alignment, minimumAlignment);
            offset = (offset + alignment - 1) & ~(alignment - 1);
            offsets[column] = offset;
            offset += Sizes[column] * capacity;
        }

        return offset;
    }
}
