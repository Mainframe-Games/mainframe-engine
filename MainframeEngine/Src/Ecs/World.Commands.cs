using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <content>Command buffers: the world's per-thread <see cref="Commands"/>, entity reservation and applying.</content>
public sealed unsafe partial class World
{
    /// <summary><see cref="EntityRecord.Row"/> of an index a command buffer holds for a spawn it has not applied yet.</summary>
    private const int ReservedRow = -2;

    private readonly Lock _reserveLock = new();
    private Commands?[] _commands = new Commands?[1];

    /// <summary>
    /// The world's command buffer for one thread; the same object on every call. A system on the main thread uses
    /// buffer 0; a job passes the thread index it is given (<see cref="IJobChunk.Execute"/>), so no two threads share
    /// a buffer. Call it for a new index from the main thread first: creating a buffer is not thread-safe.
    /// </summary>
    /// <param name="thread">0 for the main thread, or a job's thread index.</param>
    public Commands GetCommands(int thread = 0)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(thread);
        if (thread >= _commands.Length)
            Array.Resize(ref _commands, thread + 1);
        return _commands[thread] ??= new Commands(this);
    }

    /// <summary>A command buffer of its own, applied by <see cref="Commands.Apply"/> and not by <see cref="ApplyCommands"/>.</summary>
    public Commands CreateCommands()
    {
        ThrowIfDisposed();
        return new Commands(this);
    }

    /// <summary>
    /// The sync point: applies every buffer of <see cref="GetCommands"/>, thread 0 first, each in the order recorded.
    /// Not while a query is being iterated.
    /// </summary>
    public void ApplyCommands()
    {
        ThrowIfDisposed();
        ThrowIfIterating();
        foreach (var commands in _commands)
        {
            if (commands is { IsEmpty: false })
                commands.Apply();
        }
    }

    /// <summary>A buffer is applying this many commands.</summary>
    internal void CountCommands(int count) => _commandsApplied += count;

    /// <summary>
    /// Takes an entity index for a spawn that a command buffer will make later. Safe from any thread, unlike the
    /// structural changes, because jobs record spawns.
    /// </summary>
    internal Entity Reserve()
    {
        ThrowIfDisposed();
        lock (_reserveLock)
        {
            var index = TakeIndex();
            ref var record = ref _records[index];
            record.Row = ReservedRow;
            return new Entity(index, record.Generation);
        }
    }

    /// <summary>Gives back an index from <see cref="Reserve"/> whose spawn was dropped.</summary>
    internal void Release(Entity entity)
    {
        if (IsReserved(entity))
            FreeIndex(entity.Index);
    }

    /// <summary>Creates a reserved entity from the <paramref name="count"/> components encoded at <paramref name="at"/>; returns where they end.</summary>
    internal byte* ApplySpawn(Entity entity, byte* at, int count)
    {
        Span<int> ids = stackalloc int[count];
        var cursor = at;
        for (var i = 0; i < count; i++)
        {
            var header = Unsafe.ReadUnaligned<Commands.ComponentHeader>(cursor);
            ids[i] = header.Id;
            cursor += sizeof(Commands.ComponentHeader) + header.Size;
        }

        if (!IsReserved(entity))
            return cursor;

        var chunk = AddRow(GetArchetypeSorting(ids), out var row);
        ref var record = ref _records[entity.Index];
        record.Chunk = chunk;
        record.Row = row;
        chunk.Entities[row] = entity;
        _entityCount++;
        _structuralChanges++;

        for (var i = 0; i < count; i++)
            at = WriteEncoded(chunk, row, at);
        return at;
    }

    /// <summary>Applies an add of the component encoded at <paramref name="at"/>; returns where it ends.</summary>
    internal byte* ApplyAdd(Entity entity, byte* at)
    {
        var header = Unsafe.ReadUnaligned<Commands.ComponentHeader>(at);
        if (!IsAlive(entity))
            return at + sizeof(Commands.ComponentHeader) + header.Size;

        ref var record = ref _records[entity.Index];
        var source = record.Chunk!.Archetype;
        if (!source.Has(header.Id))
            Move(ref record, source.GetWithAdded(header.Id) ?? LinkWithAdded(source, header.Id));
        return WriteEncoded(record.Chunk!, record.Row, at);
    }

    internal void ApplyRemove(Entity entity, int id)
    {
        if (!IsAlive(entity))
            return;
        ref var record = ref _records[entity.Index];
        var source = record.Chunk!.Archetype;
        if (source.Has(id))
            Move(ref record, source.GetWithRemoved(id) ?? LinkWithRemoved(source, id));
    }

    private bool IsReserved(Entity entity) =>
        (uint)entity.Index < (uint)_recordCount
        && _records[entity.Index].Generation == entity.Generation
        && _records[entity.Index].Chunk is null
        && _records[entity.Index].Row == ReservedRow;

    /// <summary>Copies one encoded component into its column of the row and marks the column changed.</summary>
    private byte* WriteEncoded(Chunk chunk, int row, byte* at)
    {
        var header = Unsafe.ReadUnaligned<Commands.ComponentHeader>(at);
        at += sizeof(Commands.ComponentHeader);
        if (header.Size > 0)
        {
            var column = chunk.Archetype.ColumnOf(header.Id);
            chunk.Ticks[column] = _changeTick;
            Unsafe.CopyBlockUnaligned(chunk.Data + chunk.Offsets[column] + (row * header.Size), at, (uint)header.Size);
        }

        return at + header.Size;
    }
}
