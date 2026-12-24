using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

/// <summary>
/// The networked entities of a <see cref="MultiplayerApi"/> (docs/networking/replication-of-entities.md). Every one has a slot, a small number that is the same on
/// all peers and indexes arrays; <see cref="Networked.Id"/> is the slot with a generation, so that what is still under way for its last owner is told apart.
/// </summary>
internal sealed partial class EntityReplication(SceneTree tree)
{
    private const int SlotBits = 24;
    private const int MaxSlots = 1 << SlotBits;

    private readonly List<RegisteredScene> _scenes = [];
    private readonly List<string> _sceneUids = [];
    private readonly Dictionary<uint, int> _scenesByHash = [];
    private ComponentReplicator[] _components = [];
    private ComponentReplicator<LocalTransform, EngineReplication.TransformCodec>? _transforms;
    private ComponentReplicator<WorldCell, EngineReplication.WorldCellCodec>? _cells;
    private ComponentReplicator? _itself; // of Networked, which every one of them has
    private int _words; // of _touched, per slot
    private int _slotCount = 1; // slot 0 is none
    private Entity[] _entities = [];
    private byte[] _generations = [];
    private uint[] _newest = []; // server: when anything about the entity changed; client: the newest snapshot that had it
    private uint[] _latest = []; // server: when each component of the entity changed, slot by slot
    private ulong[] _touched = []; // server: the component types it has or had, a bit each
    private Origin[] _origins = [];
    private int _inUse;

    /// <summary>What a networked entity is on another peer.</summary>
    private enum Kind : byte
    {
        /// <summary>A free slot.</summary>
        None,

        /// <summary>The root of a copy of a registered scene.</summary>
        Scene,

        /// <summary>An entity below such a root.</summary>
        Part,

        /// <summary>An entity of the level, which every peer loads by itself.</summary>
        Level,

        /// <summary>An entity with nothing but its replicated components.</summary>
        Bare,
    }

    private sealed record RegisteredScene(EntityScene Scene, string Uid, int[] Networked);

    private struct Origin
    {
        public Kind Kind;
        public int Scene; // Kind.Scene: its index; Kind.Level: the entity's number in the level
        public uint Level; // Kind.Level: the hash of the level
        public int Root; // Kind.Part: the slot of the root
        public int[]? Parts; // Kind.Scene: the slots of the other networked entities; 0 for one that is gone
        public uint Due; // server: the walk that is to write it
    }

    /// <summary>The world, if there is one.</summary>
    public World? World => tree.WorldOrNull;

    /// <summary>Networked entities.</summary>
    public int Count => _inUse;

    /// <summary>One more than the highest slot used so far.</summary>
    public int SlotCount => _slotCount;

    public Entity EntityOf(int slot) => _entities[slot];

    public uint LastApplied(int slot) => _newest[slot];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsOf(int slot, Entity entity) => (uint)slot < (uint)_slotCount && _entities[slot] == entity;

    /// <summary>The entity that is called <paramref name="id"/>, or null.</summary>
    public Entity Find(uint id)
    {
        var slot = SlotOf(id);
        return slot > 0 && slot < _slotCount && _generations[slot] == GenerationOf(id) && _origins[slot].Kind != Kind.None ? _entities[slot] : default;
    }

    /// <summary>Makes a scene known by the same number on every peer, and marks its networked entities so that any copy of it is recognised.</summary>
    public void Register(EntityScene scene, string uid)
    {
        var hash = Fnv.Add(Fnv.Offset, uid);
        if (_scenes.Exists(it => it.Uid == uid) || !_scenesByHash.TryAdd(hash, _scenes.Count))
            throw new InvalidOperationException($"Scene {uid} is already registered.");
        try
        {
            _scenes.Add(new RegisteredScene(scene, uid, scene.MarkNetworked(hash)));
            _sceneUids.Add(uid);
        }
        catch
        {
            _scenesByHash.Remove(hash);
            throw;
        }
    }

    /// <summary>The UIDs of the registered scenes, in order.</summary>
    public IReadOnlyList<string> SceneUids => _sceneUids;

    /// <summary>What both ends must agree on.</summary>
    public uint Fingerprint()
    {
        var hash = Fnv.Offset;
        foreach (var scene in _scenes)
        {
            hash = Fnv.Add(hash, scene.Uid);
            hash = Fnv.Add(hash, (uint)scene.Networked.Length);
        }

        foreach (var component in ReplicationRegistry.Components)
        {
            hash = Fnv.Add(hash, component.Name);
            hash = Fnv.Add(hash, component.SchemaHash);
        }

        return hash;
    }

    /// <summary>A server or client starts.</summary>
    public void Start()
    {
        var types = ReplicationRegistry.Components;
        _components = new ComponentReplicator[types.Count];
        for (var i = 0; i < types.Count; i++)
        {
            _components[i] = types[i].CreateReplicator(this, i);
            _transforms = _components[i] as ComponentReplicator<LocalTransform, EngineReplication.TransformCodec> ?? _transforms;
            _cells = _components[i] as ComponentReplicator<WorldCell, EngineReplication.WorldCellCodec> ?? _cells;
            _itself = _components[i] as ComponentReplicator<Networked, EngineReplication.NetworkedCodec> ?? _itself;
        }

        _words = (types.Count + 63) / 64;
        EnsureSlots(64);
    }

    /// <summary>The server or client stops.</summary>
    /// <param name="despawn">Whether what came from the server goes.</param>
    public void Stop(bool despawn)
    {
        var world = World;
        for (var slot = 1; slot < _slotCount; slot++)
        {
            var (kind, entity) = (_origins[slot].Kind, _entities[slot]);
            if (kind == Kind.None || world is null || !world.IsAlive(entity))
                continue;
            if (despawn && kind is Kind.Scene or Kind.Bare)
            {
                world.SendEvent(new NetworkDespawned(IdOf(slot)));
                world.Hierarchy.Despawn(entity);
            }
        }

        if (world is not null)
        {
            // All of them, also those that could not be shown: the next start looks at them afresh.
            foreach (var chunk in world.Query<Networked>())
            {
                foreach (ref var networked in chunk.Column<Networked>())
                    (networked.Slot, networked.Id) = (0, 0);
            }
        }

        _components = [];
        (_transforms, _cells, _itself) = (null, null, null);
        (_entities, _generations, _newest, _latest, _touched, _origins) = ([], [], [], [], [], []);
        (_slotCount, _inUse) = (1, 0);
        StopServer();
        StopClient();
    }

    private void EnsureSlots(int count)
    {
        if (count <= _entities.Length)
            return;
        var capacity = Math.Max(count, _entities.Length * 2);
        Array.Resize(ref _entities, capacity);
        Array.Resize(ref _generations, capacity);
        Array.Resize(ref _newest, capacity);
        Array.Resize(ref _latest, capacity * _components.Length);
        Array.Resize(ref _touched, capacity * _words);
        Array.Resize(ref _origins, capacity);
        if (InterestCellSize > 0f)
            Array.Resize(ref _places, capacity);
        foreach (var component in _components)
            component.EnsureSlots(capacity);
        foreach (var peer in _peers)
            peer.EnsureSlots(capacity);
    }

    private void Take(int slot, Entity entity, in Origin origin)
    {
        _entities[slot] = entity;
        _origins[slot] = origin;
        _newest[slot] = 0;
        _latest.AsSpan(slot * _components.Length, _components.Length).Clear();
        _touched.AsSpan(slot * _words, _words).Clear();
        _inUse++;
    }

    private void Free(int slot)
    {
        _origins[slot] = default;
        _entities[slot] = default;
        foreach (var component in _components)
            component.Release(slot);
        _inUse--;
    }

    private uint IdOf(int slot) => ((uint)_generations[slot] << SlotBits) | (uint)slot;

    private static int SlotOf(uint id) => (int)(id & (MaxSlots - 1));

    private static byte GenerationOf(uint id) => (byte)(id >> SlotBits);

    // A slot, then its generation: shorter than the id for the first of them.
    private void WriteId(NetBufferWriter writer, int slot)
    {
        writer.WriteVarUInt32((uint)slot);
        writer.Write(_generations[slot]);
    }

    private static uint ReadId(NetBufferReader reader)
    {
        var slot = reader.ReadVarUInt32();
        var generation = reader.ReadByte();
        if (slot == 0 || slot >= MaxSlots || generation == 0)
            throw new InvalidDataException($"Invalid entity id {slot}/{generation}.");
        return ((uint)generation << SlotBits) | slot;
    }

    /// <summary>The level of the world: a hash that peers with the same file share. 0 for none.</summary>
    private static uint HashOf(SceneEntities level) =>
        level.Scene is { } scene ? Fnv.Add(Fnv.Add(Fnv.Offset, scene.Uid ?? scene.ResourcePath ?? ""), (uint)scene.Prefab.Count) : 0;
}

/// <summary>Which entities a client is known to have in which state.</summary>
/// <param name="id">The client.</param>
internal sealed class EntityAcknowledgements(PeerId id)
{
    private readonly List<int>[] _sent = [.. Enumerable.Range(0, PeerState.SentSnapshotSlots).Select(static _ => new List<int>())];

    public PeerId Id => id;

    /// <summary>Whether it has joined.</summary>
    public bool IsReady { get; set; }

    /// <summary>Whether its <see cref="Cells"/> are to be found again: something of its own moved.</summary>
    public bool IsOutdated { get; set; } = true;

    /// <summary>With a <see cref="EntityReplication.InterestCellSize"/>: the cells it sees.</summary>
    public HashSet<long> Cells { get; } = [];

    /// <summary>As <see cref="Cells"/>, by slot: what it has of each entity.</summary>
    public Sight[] Sights { get; private set; } = [];

    /// <summary>As <see cref="Cells"/>, by slot: the <see cref="Ticks"/> of what it has <see cref="Sight.Kept"/>.</summary>
    public uint[] Kept { get; private set; } = [];

    /// <summary>As <see cref="Cells"/>: what it had of the last <see cref="EntityReplication.Gone"/>.</summary>
    public List<uint> Gone { get; } = [];

    /// <summary>As <see cref="Cells"/>: what it does not see any more since the last tick.</summary>
    public List<uint> OutOfSight { get; } = [];

    /// <summary>As <see cref="Cells"/>: the slots of what it is to have since the last tick.</summary>
    public List<int> Arrived { get; } = [];

    /// <summary>By slot: the newest acknowledged tick of a snapshot that had the entity. The largest number for one that it is not told about.</summary>
    public uint[] Ticks { get; private set; } = [];

    public void ClearNews()
    {
        Gone.Clear();
        OutOfSight.Clear();
        Arrived.Clear();
    }

    /// <summary>Where the next snapshot starts when the last was cut short.</summary>
    public int Cursor { get; set; }

    public void EnsureSlots(int capacity)
    {
        if (Ticks.Length >= capacity)
            return;
        var ticks = Ticks;
        Array.Resize(ref ticks, capacity);
        Ticks = ticks;
        var (sights, kept) = (Sights, Kept);
        Array.Resize(ref sights, capacity);
        Array.Resize(ref kept, capacity);
        (Sights, Kept) = (sights, kept);
        foreach (var sent in _sent)
            sent.EnsureCapacity(capacity);
    }

    /// <summary>The slots of the snapshot of <paramref name="tick"/>, to fill.</summary>
    public List<int> Begin(uint tick)
    {
        var sent = _sent[tick % PeerState.SentSnapshotSlots];
        sent.Clear();
        return sent;
    }

    public void Acknowledge(uint tick)
    {
        var ticks = Ticks;
        foreach (var slot in _sent[tick % PeerState.SentSnapshotSlots])
        {
            if (slot < ticks.Length && ticks[slot] < tick)
                ticks[slot] = tick;
        }
    }
}
