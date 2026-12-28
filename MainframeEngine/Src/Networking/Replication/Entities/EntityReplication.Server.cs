using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

internal sealed partial class EntityReplication
{
    private readonly List<EntityAcknowledgements> _peers = [];
    private readonly Stack<int> _freeSlots = new();
    private readonly List<Entity> _new = [];
    private readonly List<int> _newRoots = [];
    private readonly List<int> _all = [];
    private readonly List<uint> _gone = [];
    private readonly Dictionary<Entity, int> _levelNumbers = [];
    private World? _capturedWorld;
    private Query? _networked;
    private SceneEntities? _numberedLevel;
    private uint _levelHash;
    private ulong _since;
    private uint _structure;
    private uint _walk;

    /// <summary>What was despawned at the last <see cref="Capture"/>.</summary>
    public ReadOnlySpan<uint> Gone => CollectionsMarshal.AsSpan(_gone);

    /// <summary>The slots of what was spawned at the last <see cref="Capture"/>: clients are sent these whole.</summary>
    public ReadOnlySpan<int> NewRoots => CollectionsMarshal.AsSpan(_newRoots);

    public EntityAcknowledgements AddPeer(PeerId id)
    {
        var peer = new EntityAcknowledgements(id);
        peer.EnsureSlots(_entities.Length);
        _peers.Add(peer);
        return peer;
    }

    public void RemovePeer(EntityAcknowledgements peer) => _peers.Remove(peer);

    private void StopServer()
    {
        _peers.Clear();
        _freeSlots.Clear();
        _newRoots.Clear();
        _gone.Clear();
        _levelNumbers.Clear();
        _moved.Clear();
        _attached.Clear();
        _places = [];
        (_numberedLevel, _capturedWorld, _networked) = (null, null, null);
        (_levelHash, _since, _structure) = (0, 0, 0);
    }

    /// <summary>A component of an entity changed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void MarkChanged(int slot, int component, uint tick)
    {
        _newest[slot] = tick;
        _latest[(slot * _components.Length) + component] = tick;
    }

    /// <summary>An entity got a component.</summary>
    public void MarkHad(int slot, int component) => _touched[(slot * _words) + (component >> 6)] |= 1UL << (component & 63);

    /// <summary>
    /// Finds what was spawned, despawned and changed since the last time. Chunks that nothing wrote to are skipped by their change ticks
    /// (docs/engine/ecs.md#change-ticks); in the others, values are compared with the last ones, so that only fields that differ are sent.
    /// </summary>
    public void Capture(uint tick)
    {
        _newRoots.Clear();
        _gone.Clear();
        foreach (var peer in _peers)
            peer.ClearNews();
        if (World is not { } world)
            return;
        if (!ReferenceEquals(world, _capturedWorld))
        {
            _capturedWorld = world;
            _networked = world.Query<Networked>();
            _structure = world.StructureVersion - 1;
        }

        if (_structure != world.StructureVersion)
        {
            FindGone(world);
            FindNew(world);
            foreach (var component in _components)
                component.CaptureRemovals(_slotCount, tick);
            _structure = world.StructureVersion;
        }

        if (_inUse == 0)
            return;
        foreach (var component in _components)
            component.Capture(_since, tick);
        if (InterestCellSize > 0f)
            UpdateInterest(world, tick);
        _since = world.ChangeTick;
        world.AdvanceChangeTick();
        if (InterestCellSize > 0f)
            return;
        foreach (var root in _newRoots)
        {
            Acknowledge(root, tick);
            foreach (var part in _origins[root].Parts ?? [])
                Acknowledge(part, tick);
        }
    }

    // What a spawn message has is not sent again.
    private void Acknowledge(int slot, uint tick)
    {
        foreach (var peer in _peers)
            peer.Ticks[slot] = tick;
    }

    private void FindGone(World world)
    {
        for (var slot = 1; slot < _slotCount; slot++)
        {
            ref var origin = ref _origins[slot];
            if (origin.Kind == Kind.None || (world.IsAlive(_entities[slot]) && world.Has<Networked>(_entities[slot])))
                continue;
            _gone.Add(IdOf(slot));
            ForgetInterest(slot);
            if (origin.Kind == Kind.Part)
                RemovePart(slot);
            foreach (var part in origin.Parts ?? [])
            {
                if (part != 0 && _origins[part].Kind == Kind.Part)
                    Leave(world, part); // the clients' go with the root
            }

            Leave(world, slot);
        }
    }

    private void RemovePart(int slot)
    {
        var parts = _origins[_origins[slot].Root].Parts!;
        parts[Array.IndexOf(parts, slot)] = 0;
    }

    private void Leave(World world, int slot)
    {
        if (world.IsAlive(_entities[slot]) && world.Has<Networked>(_entities[slot]))
        {
            ref var networked = ref world.Get<Networked>(_entities[slot]);
            (networked.Slot, networked.Id) = (-1, 0);
        }

        Free(slot);
        _freeSlots.Push(slot);
    }

    private void FindNew(World world)
    {
        _new.Clear();
        foreach (var chunk in _networked!)
        {
            var entities = chunk.Entities;
            var networked = chunk.ReadColumn<Networked>();
            for (var row = 0; row < entities.Length; row++)
            {
                if (networked[row].Slot >= 0 && !IsOf(networked[row].Slot, entities[row]))
                    _new.Add(entities[row]);
            }
        }

        if (_new.Count == 0)
            return;
        NumberLevel(world);
        foreach (var entity in _new)
        {
            if (world.Read<Networked>(entity) is { Scene: not 0, Part: > 0 })
                continue;
            if (OriginOf(world, entity) is { } origin)
                _newRoots.Add(Give(world, entity, origin));
            else
                world.Get<Networked>(entity).Slot = -1;
        }

        foreach (var entity in _new)
        {
            if (world.Read<Networked>(entity) is not { Scene: not 0, Part: > 0 } networked)
                continue;
            if (RootOf(world, entity, networked.Scene) is not (> 0 and var root) || _origins[root].Parts![networked.Part - 1] != 0)
            {
                world.Get<Networked>(entity).Slot = -1;
                Log.Error($"[Net] {entity} is a part of the scene {SceneName(networked.Scene)} but not in a new copy of it; clients will not see it");
                continue;
            }

            _origins[root].Parts![networked.Part - 1] = Give(world, entity, new Origin { Kind = Kind.Part, Root = root });
        }

        if (InterestCellSize > 0f)
            FindAbove(world);
    }

    private int Give(World world, Entity entity, in Origin origin)
    {
        if (!_freeSlots.TryPop(out var slot))
        {
            slot = _slotCount++;
            if (slot >= MaxSlots)
                throw new InvalidOperationException($"More than {MaxSlots} networked entities.");
            EnsureSlots(_slotCount);
        }

        if (++_generations[slot] == 0)
            _generations[slot] = 1;
        Take(slot, entity, origin);
        if (InterestCellSize > 0f)
        {
            foreach (var peer in _peers)
                Show(peer, slot, Sight.None, uint.MaxValue);
        }

        ref var networked = ref world.Get<Networked>(entity);
        (networked.Slot, networked.Id) = (slot, IdOf(slot));
        return slot;
    }

    private Origin? OriginOf(World world, Entity entity)
    {
        var hash = world.Read<Networked>(entity).Scene;
        if (hash != 0)
        {
            if (_scenesByHash.TryGetValue(hash, out var scene))
                return new Origin { Kind = Kind.Scene, Scene = scene, Parts = new int[_scenes[scene].Networked.Length - 1] };
            Log.Error($"[Net] {entity} is of a scene that is registered with another MultiplayerApi, not with this one; clients will not see it");
            return null;
        }

        return _levelNumbers.TryGetValue(entity, out var number)
            ? new Origin { Kind = Kind.Level, Scene = number, Level = _levelHash }
            : new Origin { Kind = Kind.Bare };
    }

    private void NumberLevel(World world)
    {
        var level = world.Resource<SceneEntities>();
        if (ReferenceEquals(level, _numberedLevel))
            return;
        _numberedLevel = level;
        _levelHash = HashOf(level);
        _levelNumbers.Clear();
        for (var number = 0; number < level.Numbered.Length; number++)
            _levelNumbers.Add(level.Numbered[number], number);
    }

    private static Entity ParentOf(World world, Entity entity) =>
        world.TryGet<Parent>(entity, out var parent) && world.IsAlive(parent.Value) ? parent.Value : default;

    private int RootOf(World world, Entity entity, uint scene)
    {
        for (var above = ParentOf(world, entity); !above.IsNull; above = ParentOf(world, above))
        {
            if (world.TryGet<Networked>(above, out var networked) && networked.Scene == scene && networked.Part == 0)
                return IsOf(networked.Slot, above) ? networked.Slot : 0;
        }

        return 0;
    }

    private string SceneName(uint hash) => _scenesByHash.TryGetValue(hash, out var scene) ? _scenes[scene].Scene.ResourcePath ?? _scenes[scene].Uid : "?";

    /// <summary>What belonged to a peer that has left: despawned, or the server's.</summary>
    public void PeerLeft(PeerId peer, bool despawn)
    {
        if (World is not { } world)
            return;
        // Not by slot: some may have been spawned since the last net tick, and have none yet.
        _new.Clear();
        foreach (var chunk in world.Query<Networked>())
        {
            var networked = chunk.ReadColumn<Networked>();
            for (var row = 0; row < networked.Length; row++)
            {
                if (networked[row].Authority == peer)
                    _new.Add(chunk.Entities[row]);
            }
        }

        NumberLevel(world);
        foreach (var entity in _new)
        {
            if (!world.IsAlive(entity))
                continue; // it went with what it was attached to
            if (despawn && world.Read<Networked>(entity).Part == 0 && !_levelNumbers.ContainsKey(entity))
                world.Hierarchy.Despawn(entity);
            else
                world.Get<Networked>(entity).Authority = MultiplayerApi.ServerPeerId;
        }
    }

    // ---- messages ----

    /// <summary>Writes the ids of <see cref="Gone"/>; for one client, of those that it had, and of what it only does not see any more.</summary>
    public void WriteDespawns(NetBufferWriter writer, EntityAcknowledgements? peer)
    {
        WriteIds(writer, peer?.Gone ?? _gone);
        WriteIds(writer, peer?.OutOfSight ?? []);
    }

    private static void WriteIds(NetBufferWriter writer, List<uint> ids)
    {
        writer.WriteVarUInt32((uint)ids.Count);
        foreach (var id in ids)
        {
            writer.WriteVarUInt32((uint)SlotOf(id));
            writer.Write(GenerationOf(id));
        }
    }

    /// <summary>
    /// Writes the spawns of <paramref name="slots"/> until the message is long enough, from <paramref name="next"/> on. What something is attached to comes before it.
    /// </summary>
    /// <returns>Where the next message starts; -1 after the last.</returns>
    public int WriteSpawns(NetBufferWriter writer, ReadOnlySpan<int> slots, int next)
    {
        const int enough = 1024;
        if (next == 0)
        {
            _walk++;
            foreach (var slot in slots)
                _origins[slot].Due = _walk;
        }

        while (next < slots.Length && writer.Length < enough)
        {
            WriteSpawn(writer, slots[next]);
            next++;
        }

        writer.Write((byte)Kind.None);
        return next < slots.Length ? next : -1;
    }

    /// <summary>The slots of everything that is spawned, for a client that has just joined.</summary>
    public ReadOnlySpan<int> AllRoots()
    {
        _all.Clear();
        for (var slot = 1; slot < _slotCount; slot++)
        {
            if (_origins[slot].Kind is not (Kind.None or Kind.Part))
                _all.Add(slot);
        }

        return CollectionsMarshal.AsSpan(_all);
    }

    private void WriteSpawn(NetBufferWriter writer, int slot)
    {
        ref var origin = ref _origins[slot];
        if (origin.Due != _walk)
            return; // written already, or something that the client has
        origin.Due = 0;
        var world = World!;
        var parent = origin.Kind == Kind.Level ? default : ParentOf(world, _entities[slot]);
        var parentSlot = !parent.IsNull && world.TryGet<Networked>(parent, out var above) && IsOf(above.Slot, parent) ? above.Slot : 0;
        if (parentSlot > 0)
            WriteSpawn(writer, _origins[parentSlot].Kind == Kind.Part ? _origins[parentSlot].Root : parentSlot);

        writer.Write((byte)origin.Kind);
        if (origin.Kind is Kind.Scene or Kind.Level)
            writer.WriteVarUInt32((uint)origin.Scene);
        if (origin.Kind == Kind.Level)
            writer.Write(origin.Level);
        else
            WriteParent(writer, parent, parentSlot);

        WriteState(writer, slot);
        foreach (var part in origin.Parts ?? [])
        {
            writer.Write(part != 0);
            if (part != 0)
                WriteState(writer, part);
        }
    }

    // 0: none, 1: a networked entity, 2: one of the level.
    private void WriteParent(NetBufferWriter writer, Entity parent, int parentSlot)
    {
        if (parentSlot > 0)
        {
            writer.Write((byte)1);
            WriteId(writer, parentSlot);
            return;
        }

        if (!parent.IsNull)
        {
            NumberLevel(World!);
            if (_levelNumbers.TryGetValue(parent, out var number))
            {
                writer.Write((byte)2);
                writer.Write(_levelHash);
                writer.WriteVarUInt32((uint)number);
                return;
            }

            Log.Warning($"[Net] {parent} is neither networked nor of the level, so clients cannot attach anything to it");
        }

        writer.Write((byte)0);
    }

    // The entity, a length, and the components with something newer than since.
    private void WriteState(NetBufferWriter writer, int slot, uint since = 0)
    {
        WriteId(writer, slot);
        var length = writer.Length;
        writer.Write((byte)0);
        var latest = _latest.AsSpan(slot * _components.Length, _components.Length);
        for (var word = 0; word < _words; word++)
        {
            for (var bits = _touched[(slot * _words) + word]; bits != 0; bits &= bits - 1)
            {
                var component = (word << 6) + BitOperations.TrailingZeroCount(bits);
                if (latest[component] > since)
                    _components[component].Write(writer, slot, since);
            }
        }

        writer.PatchVarLength(length);
    }

    /// <summary>
    /// Writes the entities with something newer than <paramref name="peer"/> has acknowledged: slot, generation, length, then each changed component with a mask of
    /// its fields; a slot of 0 ends them. Nothing when there are none.
    /// </summary>
    /// <param name="writer">The snapshot.</param>
    /// <param name="peer">The client.</param>
    /// <param name="tick">The snapshot's tick.</param>
    /// <param name="budget">The length the snapshot should stay within; 0 for any. One entity is written whatever its size.</param>
    /// <param name="any">Whether it wrote anything.</param>
    /// <returns>Whether some did not fit.</returns>
    public bool WriteSnapshot(NetBufferWriter writer, EntityAcknowledgements peer, uint tick, int budget, out bool any)
    {
        var sent = peer.Begin(tick);
        var start = budget > 0 && peer.Cursor < _slotCount ? Math.Max(peer.Cursor, 1) : 1;
        var stopped = WriteRange(writer, peer, sent, start, _slotCount, budget);
        if (stopped < 0 && start > 1)
            stopped = WriteRange(writer, peer, sent, 1, start, budget);
        any = sent.Count > 0;
        if (any)
            writer.WriteVarUInt32(0);
        peer.Cursor = Math.Max(stopped, 0);
        return stopped >= 0;
    }

    // Returns the slot that did not fit, or -1.
    private int WriteRange(NetBufferWriter writer, EntityAcknowledgements peer, List<int> sent, int from, int to, int budget)
    {
        var newest = _newest.AsSpan(0, to);
        var known = peer.Ticks.AsSpan(0, to);
        for (var slot = from; slot < to; slot++)
        {
            if (newest[slot] <= known[slot])
            {
                // Most have nothing new most of the time: pass over them many at once.
                while (slot + Vector<uint>.Count <= to && !Vector.GreaterThanAny(new Vector<uint>(newest[slot..]), new Vector<uint>(known[slot..])))
                    slot += Vector<uint>.Count;
                if (slot >= to)
                    break;
                if (newest[slot] <= known[slot])
                    continue;
            }

            var start = writer.Length;
            WriteState(writer, slot, known[slot]);
            if (budget > 0 && writer.Length + 1 > budget && sent.Count > 0) // 1: the 0 at the end
            {
                writer.Truncate(start);
                return slot;
            }

            sent.Add(slot);
        }

        return -1;
    }
}
