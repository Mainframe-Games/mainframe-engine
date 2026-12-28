using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

public sealed partial class MultiplayerApi
{
    private const int SendTimeSlots = 64;

    private readonly List<PeerState> _peers = [];
    private readonly Dictionary<PeerId, PeerState> _peersById = [];
    private readonly List<PeerId> _readyPeers = [];
    private readonly (uint Tick, double Time)[] _sendTimes = new (uint, double)[SendTimeSlots];
    private uint _tick = 1;
    private double _tickAccumulator;

    /// <summary>
    /// Server: the most bytes one snapshot may carry (0, the default: unlimited). When the changed entities do not fit,
    /// the rest go out in the following ticks (each snapshot continues where the previous one stopped), so a burst of
    /// changes is spread instead of sent as one oversized, fragmented packet. Use about 1200 for internet play.
    /// </summary>
    public int MaxSnapshotBytes
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>
    /// Server: with a size, a client has only the entities that are near something of its own (docs/networking/replication-of-entities.md#only-what-is-near). The world is cut into square cells of this size, on the ground in 3D
    /// and on the canvas in 2D, and a client has what is in the cells of the entities with its <see cref="Networked.Authority"/> and in the eight around each. 0, the default, gives everything to everyone. Set it before the server starts.
    /// </summary>
    public float InterestCellSize
    {
        get => _replication.InterestCellSize;
        set
        {
            if (!(value >= 0f) || float.IsInfinity(value))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (Mode == MultiplayerMode.Server)
                throw new InvalidOperationException($"{nameof(InterestCellSize)} is set before the server starts.");
            _replication.InterestCellSize = value;
        }
    }

    /// <summary>Server: whether a client has a networked entity and is told of its changes: always, but for an <see cref="InterestCellSize"/>. For messages about something that not everyone can see.</summary>
    /// <param name="peer">The client; the server itself sees everything.</param>
    /// <param name="entity">The entity.</param>
    public bool IsSeenBy(PeerId peer, Entity entity) =>
        peer == ServerPeerId || (_peersById.TryGetValue(peer, out var state) && _replication.IsFollowed(state.Entities, entity));

    /// <summary>Server: clients that completed the handshake (and are not being disconnected), in join order. Valid until the next frame.</summary>
    public ReadOnlySpan<PeerId> ConnectedPeers => CollectionsMarshal.AsSpan(_readyPeers);

    /// <summary>Server: one client's traffic and acknowledgement state; false for an unknown peer.</summary>
    public bool GetPeerStats(PeerId peer, out PeerNetworkStats stats)
    {
        if (!_peersById.TryGetValue(peer, out var state))
        {
            stats = default;
            return false;
        }

        stats = new PeerNetworkStats(state.Id, state.Ready, state.AckedTick, state.BytesSent, state.SnapshotsSent,
            state.LastSnapshotBytes, state.RoundTripTime);
        return true;
    }

    // ------------------------------------------------------------------------------------------------
    // Spawning (server)
    // ------------------------------------------------------------------------------------------------

    private void ValidateAuthority(PeerId peer)
    {
        if (peer != ServerPeerId && !_readyPeers.Contains(peer))
            throw new ArgumentException($"{peer} is not a connected client (authority must be the server or a peer that joined).", nameof(peer));
    }

    /// <summary>Server: disconnects a client (<see cref="DisconnectReason.Kicked"/> unless another reason is given).</summary>
    public void Kick(PeerId peer, DisconnectReason reason = DisconnectReason.Kicked)
    {
        if (Mode != MultiplayerMode.Server || !_peersById.TryGetValue(peer, out var state) || state.Closing)
            return;
        Log.Info($"[Net] kicking {peer} ({reason})");
        Close(state, reason);
    }

    // Stops all traffic to the peer at once (it leaves ConnectedPeers); PeerLeft follows the transport's disconnect.
    private void Close(PeerState peer, DisconnectReason reason)
    {
        if (peer.Closing)
            return;
        peer.Closing = true;
        _readyPeers.Remove(peer.Id);
        _bus?.Disconnect(peer.Id, reason);
    }

    // ------------------------------------------------------------------------------------------------
    // Frame (server)
    // ------------------------------------------------------------------------------------------------

    private void ServerProcess(double delta)
    {
        CheckPeerTimeouts();

        var step = 1.0 / TickRate;
        _tickAccumulator += delta;
        if (_tickAccumulator + step * 1e-6 >= step)
        {
            var steps = (uint)Math.Max(1, Math.Floor((_tickAccumulator + step * 1e-6) / step));
            _tickAccumulator = Math.Max(0, _tickAccumulator - steps * step);
            if (_tickAccumulator > step)
                _tickAccumulator = 0; // a long stall: do not try to catch up
            _tick += steps;
            _bus!.Tick = _tick;
            _replication.Capture(_tick);
            SendEntityChanges();
            SendSnapshots();
        }
    }

    // What was despawned, then what was spawned, since the last tick. Every client gets the same bytes, but for an InterestCellSize.
    private void SendEntityChanges()
    {
        if (_readyPeers.Count == 0)
            return;
        if (InterestCellSize > 0f)
        {
            for (var i = _peers.Count - 1; i >= 0; i--)
                SendEntityChanges(_peers[i]);
            return;
        }

        if (_replication.Gone.Length > 0)
        {
            var message = new EntityDespawnsMessage { Entities = _replication };
            SendReliableToReady(in message);
        }

        for (var next = _replication.NewRoots.Length > 0 ? 0 : -1; next >= 0;)
        {
            _spawnWriter.Reset();
            next = _replication.WriteSpawns(_spawnWriter, _replication.NewRoots, next);
            var message = new EntitySpawnsMessage { Spawns = _spawnWriter };
            SendReliableToReady(in message);
        }
    }

    private void SendEntityChanges(PeerState peer)
    {
        if (!peer.Ready || peer.Closing)
            return;
        var news = peer.Entities;
        if (news.Gone.Count + news.OutOfSight.Count > 0)
        {
            var message = new EntityDespawnsMessage { Entities = _replication, Peer = news };
            if (!SendReliable(peer.Id, in message))
                return;
        }

        SendSpawns(peer.Id, CollectionsMarshal.AsSpan(news.Arrived));
    }

    private bool SendSpawns(PeerId peer, ReadOnlySpan<int> slots)
    {
        for (var next = slots.Length > 0 ? 0 : -1; next >= 0;)
        {
            _spawnWriter.Reset();
            next = _replication.WriteSpawns(_spawnWriter, slots, next);
            var message = new EntitySpawnsMessage { Spawns = _spawnWriter };
            if (!SendReliable(peer, in message))
                return false;
        }

        return true;
    }

    /// <summary>Server: spawns a copy of a registered scene, which every client gets too. A system can as well spawn the scene's <see cref="EntityScene.Prefab"/>.</summary>
    /// <param name="scene">A scene registered with <see cref="RegisterScene(EntityScene, string)"/>.</param>
    /// <param name="place">Where its root goes.</param>
    /// <param name="authority">The peer it belongs to: the server (default) or a connected client.</param>
    /// <returns>Its root.</returns>
    public Entity Spawn(EntityScene scene, in LocalTransform place, PeerId authority = default)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ThrowIfDisposed();
        if (Mode != MultiplayerMode.Server)
            throw new InvalidOperationException("Only a running server can spawn networked scenes.");
        ValidateAuthority(authority);
        var root = _tree.World.Spawn(scene.Prefab, place);
        _tree.World.Get<Networked>(root).Authority = authority;
        return root;
    }

    internal EntityReplication Replication => _replication;

    /// <summary>The server-side state of a client (tests, benchmarks).</summary>
    internal PeerState? PeerStateFor(PeerId peer) => _peersById.GetValueOrDefault(peer);

    private void SendSnapshots()
    {
        _sendTimes[_tick % SendTimeSlots] = (_tick, _time);
        for (var i = 0; i < _peers.Count; i++)
        {
            var peer = _peers[i];
            if (!peer.Ready || peer.Closing)
                continue;
            var message = new SnapshotMessage { Api = this, Peer = peer };
            var before = _bus!.Stats.BytesSent;
            if (!_bus.Send(peer.Id, in message, NetChannel.Unreliable))
                continue;
            var size = _bus.Stats.BytesSent - before;
            peer.BytesSent += size;
            peer.SnapshotsSent++;
            peer.LastSnapshotBytes = size;
            _stats.Snapshots++;
            _stats.LastSnapshotBytes = (int)size;
        }
    }

    private bool SendTracked<T>(PeerId peer, in T message, NetChannel channel) where T : struct, INetworkTransferable
    {
        var before = _bus!.Stats.BytesSent;
        if (!_bus.Send(peer, in message, channel))
            return false;
        if (_peersById.TryGetValue(peer, out var state))
            state.BytesSent += _bus.Stats.BytesSent - before;
        return true;
    }

    // Control messages (spawn, despawn, welcome) must arrive: a client that missed one would diverge (and
    // stop acknowledging), so a refused send disconnects it.
    private bool SendReliable<T>(PeerId peer, in T message) where T : struct, INetworkTransferable
    {
        if (SendTracked(peer, in message, NetChannel.Reliable))
            return true;
        if (_peersById.TryGetValue(peer, out var state))
        {
            Log.Warning($"[Net] {peer} refused a reliable {typeof(T).Name}; disconnecting it");
            Close(state, DisconnectReason.Closed);
        }

        return false;
    }

    private void SendReliableToReady<T>(in T message) where T : struct, INetworkTransferable
    {
        // Index loop from the end: a failed send closes the peer, which removes it from the list.
        for (var i = _readyPeers.Count - 1; i >= 0; i--)
        {
            if (i < _readyPeers.Count)
                SendReliable(_readyPeers[i], in message);
        }
    }

    // Snapshot: flags (bit 0: cut short by MaxSnapshotBytes, bit 1: entities follow), then the entities with something that the client has not acknowledged.
    internal void WriteSnapshot(NetBufferWriter writer, PeerState peer)
    {
        var flagsAt = writer.Length;
        writer.Write((byte)0);
        peer.BeginSnapshot(_tick);
        var truncated = _replication.WriteSnapshot(writer, peer.Entities, _tick, MaxSnapshotBytes, out var any);
        writer.PatchByte(flagsAt, (byte)((truncated ? 1 : 0) | (any ? 2 : 0)));
    }

    private void CheckPeerTimeouts()
    {
        for (var i = _peers.Count - 1; i >= 0; i--)
        {
            var peer = _peers[i];
            if (peer.Closing)
                continue;
            if (!peer.Ready && _time - peer.ConnectedAt > HandshakeTimeout)
            {
                Log.Warning($"[Net] {peer.Id} did not complete the handshake in {HandshakeTimeout} s");
                Close(peer, DisconnectReason.Timeout);
            }
            else if (peer.Ready && _time - peer.LastReceived > PeerTimeout)
            {
                Log.Warning($"[Net] {peer.Id} timed out (silent for {PeerTimeout} s)");
                Close(peer, DisconnectReason.Timeout);
            }
            else if (peer.Ready && _time - peer.LastAckProgress > PeerTimeout)
            {
                // Still talking, but not acknowledging new snapshots: it cannot apply them (it would only ever
                // receive larger and larger catch-up snapshots), so it is dropped rather than kept half-synchronized.
                Log.Warning($"[Net] {peer.Id} stopped acknowledging snapshots (newest {peer.AckedTick}, server at {_tick})");
                Close(peer, DisconnectReason.Timeout);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------
    // Messages (server)
    // ------------------------------------------------------------------------------------------------

    private void OnServerPeerConnected(PeerId peer)
    {
        var state = new PeerState(peer, _time) { Entities = _replication.AddPeer(peer) };
        _peers.Add(state);
        _peersById[peer] = state;
    }

    private void OnServerPeerDisconnected(PeerId peer, DisconnectReason reason)
    {
        if (!_peersById.Remove(peer, out var state))
            return;
        _peers.Remove(state);
        _replication.RemovePeer(state.Entities);
        _readyPeers.Remove(peer);
        if (!state.Ready)
            return;

        Log.Info($"[Net] {peer} left ({reason})");

        _replication.PeerLeft(peer, DespawnOwnedOnDisconnect);
        PeerLeft?.Invoke(peer, reason);
    }

    private void OnHello(in MessageContext context, in HelloMessage hello)
    {
        if (!_peersById.TryGetValue(context.Sender, out var peer) || peer.Ready || peer.Closing)
            return;
        peer.LastReceived = _time;

        if (hello.ReplicationFingerprint != ReplicationFingerprint)
        {
            Log.Warning($"[Net] refused {peer.Id}: replication fingerprint {hello.ReplicationFingerprint:X8} != {ReplicationFingerprint:X8} " +
                        "(different replicated components or spawnable scenes)");
            Close(peer, DisconnectReason.ProtocolMismatch);
            return;
        }

        peer.Ready = true;
        peer.LastAckProgress = _time;
        peer.AckedTick = _tick;
        // Everything as captured so far travels in the spawns; with an InterestCellSize, what is near does after the next tick.
        Array.Fill(peer.Entities.Ticks, InterestCellSize > 0f ? uint.MaxValue : _tick);
        peer.Entities.IsReady = true;
        _readyPeers.Add(peer.Id);
        _bus!.Tick = _tick;
        var welcome = new WelcomeMessage { PeerId = peer.Id, TickRate = (ushort)TickRate, Tick = _tick };
        if (!SendReliable(peer.Id, in welcome))
            return;

        if (InterestCellSize <= 0f && !SendSpawns(peer.Id, _replication.AllRoots()))
            return;

        Log.Info($"[Net] {peer.Id} joined");
        PeerJoined?.Invoke(peer.Id);
    }

    private void OnAck(in MessageContext context, in AckMessage ack)
    {
        if (!_peersById.TryGetValue(context.Sender, out var peer) || !peer.Ready || peer.Closing)
            return;
        peer.LastReceived = _time;
        if (ack.Tick > _tick || !peer.Acknowledge(ack.Tick))
            return;

        if (ack.Tick > peer.AckedTick)
        {
            peer.AckedTick = ack.Tick;
            peer.LastAckProgress = _time;
        }

        var sent = _sendTimes[ack.Tick % SendTimeSlots];
        if (sent.Tick == ack.Tick)
        {
            var sample = _time - sent.Time;
            peer.RoundTripTime = peer.RoundTripTime <= 0 ? sample : peer.RoundTripTime + (sample - peer.RoundTripTime) * 0.125;
        }
    }
}
