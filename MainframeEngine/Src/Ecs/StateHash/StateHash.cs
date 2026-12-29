using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// A number for everything in a <see cref="World"/>'s components: two runs of a game that did the same have the same one
/// (docs/input/input-replay.md#state-hashes). <see cref="Compute"/> hashes the columns that were written since the last call and
/// remembers the others, so it costs what changed. It allocates only for new chunks and component types.
/// </summary>
/// <remarks>
/// Not in it: what <see cref="StateLayout"/> leaves out, the entities the engine makes to show others (<see cref="Generated"/>), and what
/// systems keep outside components (resources, <c>Local</c>s, servers).
/// </remarks>
internal sealed unsafe class StateHash(World world)
{
    // Of one chunk: the hash of its entities, then of each column, as of _since.
    private struct Known
    {
        public ulong[] Columns;
        public Archetype? Archetype;
        public int Count;
    }

    private static ulong[] s_nameHashes = [];

    private Known[] _known = [];
    private ulong _since;

    /// <summary>The world it is of.</summary>
    public World World => world;

    /// <summary>The hash of the world as it is. On the main thread, outside of queries; moves <see cref="World.ChangeTick"/> on.</summary>
    public ulong Compute()
    {
        if (_known.Length < world.ChunkIdCount)
            Array.Resize(ref _known, Math.Max(world.ChunkIdCount, _known.Length * 2));

        var generated = ComponentType<Generated>.Id;
        var hash = 0ul; // a sum: in which order archetypes came to be is not state
        foreach (var archetype in world.Archetypes)
        {
            if (archetype.EntityCount == 0 || archetype.Has(generated))
                continue;
            var kind = XxHash64.Avalanche((ulong)archetype.Group);
            foreach (var id in archetype.Ids)
                kind += XxHash64.Avalanche(StateLayout.Of(id).Name);
            for (var i = 0; i < archetype.ChunkCount; i++)
                hash += Hash(archetype.Chunks[i], kind);
        }

        _since = world.ChangeTick;
        world.AdvanceChangeTick(); // what is written from here on is newer
        return XxHash64.Avalanche(hash);
    }

    /// <summary>The hash of where <see cref="GameRandom"/> is: a draw too many shows before its number does.</summary>
    public static ulong OfRandom()
    {
        var (seed, draws) = GameRandom.Position;
        return XxHash64.Avalanche(XxHash64.Round((ulong)seed, (ulong)draws));
    }

    private ulong Hash(Chunk chunk, ulong kind)
    {
        var archetype = chunk.Archetype;
        ref var known = ref _known[chunk.Id];
        var all = _since == 0 || !ReferenceEquals(known.Archetype, archetype) || known.Count != chunk.Count;
        if (known.Columns is null || known.Columns.Length <= archetype.Ids.Length)
            known.Columns = new ulong[archetype.Ids.Length + 1];
        (known.Archetype, known.Count) = (archetype, chunk.Count);

        var columns = known.Columns;
        if (all || World.IsNewer(chunk.RowsTick, _since))
            columns[0] = XxHash64.Hash(new ReadOnlySpan<byte>(chunk.Data, chunk.Count * sizeof(Entity)));
        var hash = XxHash64.Round(kind + (ulong)chunk.IndexInArchetype, columns[0]);
        for (var column = 0; column < archetype.Ids.Length; column++)
        {
            var layout = StateLayout.Of(archetype.Ids[column]);
            if (layout.IsEmpty)
                continue;
            if (all || World.IsNewer(chunk.Ticks[column], _since))
                columns[column + 1] = Column(chunk.Data + chunk.Offsets[column], chunk.Count, archetype.Sizes[column], layout);
            hash += XxHash64.Avalanche(columns[column + 1] ^ layout.Name); // a sum again: columns are in the order of ids, which differ
        }

        return XxHash64.Avalanche(hash);
    }

    /// <summary>The hash of <paramref name="count"/> components in a row.</summary>
    internal static ulong Column(byte* data, int count, int size, StateLayout layout)
    {
        if (layout.Mask is not { } mask)
            return XxHash64.Hash(new ReadOnlySpan<byte>(data, count * size));

        var hash = XxHash64.Prime5;
        var words = size / sizeof(ulong);
        fixed (byte* bits = mask)
        {
            for (var row = 0; row < count; row++, data += size)
            {
                for (var word = 0; word < words; word++)
                    hash = XxHash64.Round(hash, ((ulong*)data)[word] & ((ulong*)bits)[word]);
                for (var at = words * sizeof(ulong); at < size; at++)
                    hash = XxHash64.Round(hash, (ulong)(data[at] & bits[at]));
                foreach (var name in layout.Names)
                    hash = XxHash64.Round(hash, HashOf(*(StringName*)(data + name)));
            }
        }

        return XxHash64.Avalanche(hash);
    }

    private static ulong HashOf(StringName name)
    {
        var index = Unsafe.As<StringName, int>(ref name);
        var hashes = s_nameHashes;
        if (index >= hashes.Length)
            s_nameHashes = hashes = Grow(hashes, index);
        ref var hash = ref hashes[index];
        if (hash == 0)
            hash = XxHash64.Hash(name.Value);
        return hash;
    }

    private static ulong[] Grow(ulong[] hashes, int index)
    {
        Array.Resize(ref hashes, Math.Max(index + 1, Math.Max(64, hashes.Length * 2)));
        return hashes;
    }
}
