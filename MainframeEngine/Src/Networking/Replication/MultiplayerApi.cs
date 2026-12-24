using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

/// <summary>What a <see cref="MultiplayerApi"/> is doing.</summary>
public enum MultiplayerMode : byte
{
    /// <summary>Not started (or stopped): nothing is replicated.</summary>
    Offline,

    /// <summary>The authoritative host: it has the say over the networked entities and sends snapshots of them.</summary>
    Server,

    /// <summary>Connected (or connecting) to a server: it shows the networked entities of the server.</summary>
    Client,
}

/// <summary>
/// The multiplayer of one <see cref="SceneTree"/>, with the server in charge: every entity with a <see cref="Networked"/> is on the clients too, with its
/// <see cref="ReplicatedAttribute"/> components as delta snapshots at <see cref="TickRate"/> (docs/networking/replication-of-entities.md). It carries the messages of
/// the game and runs the connections (handshake, timeouts, kicks) over any <see cref="ITransport"/>.
/// </summary>
/// <remarks>
/// <para>
/// A server in the M2 sense: register it with the tree's <see cref="ServerRegistry"/> (<see cref="Attach"/> does both;
/// <see cref="Engine"/> registers one as <see cref="Engine.Multiplayer"/>). It receives at the start of every frame's
/// process step (so messages and snapshots are there before the systems run) and sends at the end of the frame,
/// with its own fixed network tick, separate from rendering and physics.
/// </para>
/// <para>
/// Steady-state ticks allocate nothing on either side (change detection and serialization are generated code, see
/// <see cref="IReplicationCodec{T}"/>). Single-threaded, like the tree.
/// </para>
/// </remarks>
public sealed partial class MultiplayerApi : IFrameServer
{
    /// <summary>The server's id in <see cref="Networked.Authority"/> and <see cref="Received{T}.Sender"/>.</summary>
    public static readonly PeerId ServerPeerId = new(0);

    /// <summary>A client's <see cref="LocalPeerId"/> before the server assigned one.</summary>
    public static readonly PeerId UnassignedPeerId = new(ulong.MaxValue);

    /// <summary>Default snapshot rate (Hz).</summary>
    public const int DefaultTickRate = 30;

    private readonly SceneTree _tree;
    private readonly Action _onProcessFrame;
    private readonly NetBufferWriter _spawnWriter = new(2048);
    private readonly EntityReplication _replication;

    private MessageBus? _bus;
    private NetworkStats _stats;
    private double _time;
    private double _rateWindowStart;
    private long _rateBytesSent;
    private long _rateBytesReceived;
    private bool _stopRequested;
    private List<NetworkAddress>? _connectCandidates;
    private TransportSelector? _connectSelector;
    private int _connectIndex;
    private bool _disposed;

    /// <param name="tree">The tree whose world is replicated.</param>
    /// <param name="messages">
    /// Message types (game messages plus the multiplayer layer's own, which use the top 16 ids). A new registry by
    /// default; the same game types must be registered on both ends.
    /// </param>
    public MultiplayerApi(SceneTree tree, MessageRegistry? messages = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        _tree = tree;
        Messages = messages ?? new MessageRegistry();
        if (Messages.IsFrozen)
            throw new ArgumentException("The message registry is already in use; give the multiplayer API its own.", nameof(messages));
        ReplicationMessageIds.Register(Messages);
        _replication = new EntityReplication(tree);

        _onProcessFrame = OnProcessFrame;
        tree.ProcessFrame += _onProcessFrame;
    }

    /// <summary>Creates a multiplayer API for <paramref name="tree"/> and registers it with <see cref="SceneTree.Servers"/>.</summary>
    public static MultiplayerApi Attach(SceneTree tree, MessageRegistry? messages = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var api = new MultiplayerApi(tree, messages);
        tree.Servers.Register(api);
        tree.WorldOrNull?.SetResource(api);
        return api;
    }

    // ------------------------------------------------------------------------------------------------
    // State and settings
    // ------------------------------------------------------------------------------------------------

    public SceneTree Tree => _tree;

    /// <summary>Message types; register game messages before starting, subscribe on <see cref="Bus"/>.</summary>
    public MessageRegistry Messages { get; }

    /// <summary>The message bus while started (game messages: <see cref="MessageBus.Subscribe{T}"/>, <see cref="MessageBus.Send{T}"/>).</summary>
    public MessageBus? Bus => _bus;

    public MultiplayerMode Mode { get; private set; }

    /// <summary>
    /// True on the server and while offline (Godot's rule: a game with no peer is its own authority, id
    /// <see cref="ServerPeerId"/>, so server-stepped logic runs in single-player and tool scenes). False only on a client.
    /// </summary>
    public bool IsServer => Mode != MultiplayerMode.Client;

    public bool IsClient => Mode == MultiplayerMode.Client;

    /// <summary>Server: running. Client: the handshake completed (<see cref="ConnectedToServer"/> was raised).</summary>
    public bool IsConnected => Mode == MultiplayerMode.Server || (Mode == MultiplayerMode.Client && _welcomed);

    /// <summary>This peer's id: <see cref="ServerPeerId"/> on the server, the id the server assigned on a client.</summary>
    public PeerId LocalPeerId { get; private set; } = ServerPeerId;

    /// <summary>
    /// Snapshots per second sent by the server (1–255, default <see cref="DefaultTickRate"/>). Set it before starting:
    /// clients learn it in the handshake.
    /// </summary>
    public int TickRate
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 255);
            if (Mode != MultiplayerMode.Offline && value != field)
                throw new InvalidOperationException("Set TickRate before starting; clients learn it in the handshake.");
            field = value;
        }
    } = DefaultTickRate;

    /// <summary>Server: the current network tick. Client: the newest snapshot tick applied. 0 while offline.</summary>
    public uint Tick => Mode switch
    {
        MultiplayerMode.Server => _tick,
        MultiplayerMode.Client => _lastAppliedTick,
        _ => 0,
    };

    /// <summary>Client: interpolate <see cref="ReplicatedAttribute.Interpolate"/> members (default true); false snaps to every snapshot.</summary>
    public bool Interpolation
    {
        get;
        set
        {
            field = value;
            if (!value)
                _replication.ClearInterpolation(); // what is on its way is there
        }
    } = true;

    /// <summary>Client: how far in the past (seconds) interpolated members are shown; about three snapshots by default.</summary>
    public float InterpolationDelay
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 0.1f;

    /// <summary>Client: how long (seconds) a moving member keeps its velocity when snapshots are late, before it stops.</summary>
    public float MaxExtrapolation
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = 0.25f;

    /// <summary>A peer silent for this long (seconds) is disconnected with <see cref="DisconnectReason.Timeout"/>.</summary>
    public float PeerTimeout
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0);
            field = value;
        }
    } = 10f;

    /// <summary>A connection that has not completed the handshake within this time (seconds) is dropped.</summary>
    public float HandshakeTimeout
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, 0);
            field = value;
        }
    } = 5f;

    /// <summary>Server: despawn the entities a client had authority over when it leaves (default); false hands them to the server.</summary>
    public bool DespawnOwnedOnDisconnect { get; set; } = true;

    /// <summary>Totals and rates.</summary>
    public NetworkStats Stats
    {
        get
        {
            var stats = _stats;
            if (_bus is not null)
            {
                stats.BytesSent = _bus.Stats.BytesSent;
                stats.BytesReceived = _bus.Stats.BytesReceived;
            }

            stats.NetworkedEntities = _replication.Count;
            return stats;
        }
    }

    /// <summary>The fingerprint exchanged in the handshake: the spawnable scenes and the <see cref="ReplicationRegistry.Components"/>.</summary>
    public uint ReplicationFingerprint { get; private set; }

    /// <summary>Scenes that can be spawned, in registration order (both ends must register the same, in the same order).</summary>
    public IReadOnlyList<string> SpawnableScenes => _replication.SceneUids;

    // ------------------------------------------------------------------------------------------------
    // Events
    // ------------------------------------------------------------------------------------------------

    /// <summary>Server: a client completed the handshake (it has received every networked entity).</summary>
    public event Action<PeerId>? PeerJoined;

    /// <summary>Server: a client left (after <see cref="PeerJoined"/>).</summary>
    public event Action<PeerId, DisconnectReason>? PeerLeft;

    /// <summary>Client: the server accepted us; <see cref="LocalPeerId"/> is set.</summary>
    public event Action? ConnectedToServer;

    /// <summary>Client: the connection ended or could not be made. What the server spawned is despawned.</summary>
    public event Action<DisconnectReason>? Disconnected;

    // ------------------------------------------------------------------------------------------------
    // Spawnable scenes
    // ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Makes <paramref name="scene"/> spawnable: from then on every copy of it that the server spawns, by a system, a <see cref="Prefab"/> or
    /// <see cref="Spawn(EntityScene, in LocalTransform, PeerId)"/>, is spawned on the clients (docs/networking/replication-of-entities.md). Its root must have a
    /// <see cref="Networked"/>. Both ends must register the same scenes in the same order, before copies are spawned and before starting.
    /// </summary>
    /// <param name="scene">The scene.</param>
    /// <param name="uid">Its UID; defaults to <see cref="Resource.Uid"/> (required for scenes made in code).</param>
    public void RegisterScene(EntityScene scene, string? uid = null)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ThrowIfDisposed();
        if (Mode != MultiplayerMode.Offline)
            throw new InvalidOperationException("Register spawnable scenes before starting the server or client.");
        _replication.Register(scene, uid ?? scene.Uid ?? throw new ArgumentException("The scene has no UID; pass one.", nameof(scene)));
    }

    /// <summary>The living entity whose <see cref="Networked.Id"/> is <paramref name="id"/>, or <see cref="Entity.Null"/>.</summary>
    public Entity FindEntity(uint id) => _replication.Find(id) is var entity && _tree.WorldOrNull is { } world && world.IsAlive(entity) ? entity : default;

    /// <summary>
    /// The same, but only if it belongs to <paramref name="owner"/>. For a server that a client has sent a message about one of its entities: with
    /// <see cref="Received{T}.Sender"/>, nobody can move somebody else's.
    /// </summary>
    /// <param name="id">Its <see cref="Networked.Id"/>.</param>
    /// <param name="owner">The peer that must be its <see cref="Networked.Authority"/>.</param>
    public Entity FindEntity(uint id, PeerId owner) =>
        FindEntity(id) is { IsNull: false } entity && _tree.World.TryGet<Networked>(entity, out var networked) && networked.Authority == owner ? entity : default;

    // ------------------------------------------------------------------------------------------------
    // Start / stop
    // ------------------------------------------------------------------------------------------------

    /// <summary>Starts a server on <paramref name="transport"/> (an accepting transport, e.g. <see cref="EnetTransport.Listen"/>). Owns it.</summary>
    public void StartServer(ITransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ThrowIfDisposed();
        if (!transport.IsServer)
            throw new ArgumentException("A server needs an accepting transport.", nameof(transport));
        Start(transport, MultiplayerMode.Server);
        LocalPeerId = ServerPeerId;
        _tick = 1;
        _tickAccumulator = 0;
        Log.Info($"[Net] multiplayer server started ({TickRate} Hz, {_replication.SceneUids.Count} spawnable scenes)");
    }

    /// <summary>Starts a client on <paramref name="transport"/> (a connecting transport, e.g. <see cref="EnetTransport.Connect"/> with <see cref="MessageRegistry.Fingerprint"/>). Owns it.</summary>
    public void StartClient(ITransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ThrowIfDisposed();
        if (transport.IsServer)
            throw new ArgumentException("A client needs a connecting transport.", nameof(transport));
        _connectCandidates = null; // an explicit transport: no address fallback
        StartClientCore(transport);
    }

    private void StartClientCore(ITransport transport)
    {
        Start(transport, MultiplayerMode.Client);
        LocalPeerId = UnassignedPeerId;
        ResetClientState();
        _clientStartedAt = _time;
    }

    /// <summary>Listens for ENet clients on <paramref name="port"/>.</summary>
    public void Host(ushort port, int maxClients, string? bindAddress = null)
    {
        if (!RefusedWhileSimulating("Host"))
            StartServer(EnetTransport.Listen(port, maxClients, bindAddress));
    }

    /// <summary>Connects to an ENet server.</summary>
    public void Connect(string host, ushort port, uint timeoutMs = 0)
    {
        if (!RefusedWhileSimulating("Connect"))
            StartClient(EnetTransport.Connect(host, port, Messages.Fingerprint, timeoutMs));
    }

    // The editor's Simulate (G7.5) runs game code in the editor process: no socket opens there (Play runs the game for that).
    private bool RefusedWhileSimulating(string what)
    {
        if (!_tree.IsSimulating)
            return false;
        Log.Warning($"[Net] {what} refused: the editor is simulating the scene (use Play for networking).");
        return true;
    }

    /// <summary>
    /// Connects through <paramref name="connectString"/>: a <see cref="NetworkAddress"/> list such as a Steam lobby's
    /// <c>connect</c> metadata (<c>"steam:7656…;enet:203.0.113.5:7777"</c>), trying each in order (see
    /// <see cref="TransportSelector"/>). Connections complete asynchronously: if one then fails (no answer, or no
    /// handshake in time) the next address is tried, and <see cref="Disconnected"/> is raised only when none is left.
    /// False when no address could even be opened.
    /// </summary>
    public bool TryConnect(string connectString, TransportSelector? selector = null)
    {
        ArgumentNullException.ThrowIfNull(connectString);
        ThrowIfDisposed();
        if (RefusedWhileSimulating("TryConnect"))
            return false;
        if (Mode != MultiplayerMode.Offline)
            throw new InvalidOperationException($"Already running as {Mode}; call Stop first.");
        _connectSelector = selector ?? TransportSelector.Default;
        _connectCandidates = NetworkAddress.ParseList(connectString);
        return TryConnectFrom(0);
    }

    // Opens the first usable candidate at or after `index`; remembers where it is for the fallback.
    private bool TryConnectFrom(int index)
    {
        var candidates = _connectCandidates;
        var selector = _connectSelector;
        if (candidates is null || selector is null)
            return false;
        for (var i = index; i < candidates.Count; i++)
        {
            if (!selector.TryConnect(candidates[i], Messages.Fingerprint, out var transport, out var failure))
            {
                Log.Info($"[Net] cannot use '{candidates[i]}': {failure}");
                continue;
            }

            Log.Info($"[Net] connecting through {candidates[i]}");
            _connectIndex = i;
            StartClientCore(transport);
            return true;
        }

        _connectCandidates = null;
        _connectSelector = null;
        return false;
    }

    private void Start(ITransport transport, MultiplayerMode mode)
    {
        if (Mode != MultiplayerMode.Offline)
        {
            transport.Dispose();
            throw new InvalidOperationException($"Already running as {Mode}; call Stop first.");
        }

        ReplicationFingerprint = _replication.Fingerprint();
        _replication.Start();
        _bus = new MessageBus(transport, Messages);
        if (mode == MultiplayerMode.Server)
        {
            _bus.PeerConnected += OnServerPeerConnected;
            _bus.PeerDisconnected += OnServerPeerDisconnected;
            _bus.Subscribe<HelloMessage>(OnHello);
            _bus.Subscribe<AckMessage>(OnAck);
        }
        else
        {
            _bus.PeerConnected += OnClientConnected;
            _bus.PeerDisconnected += OnClientDisconnected;
            _bus.Subscribe<WelcomeMessage>(OnWelcome);
            _bus.Subscribe<SnapshotMessage>(OnSnapshot);
            _bus.Subscribe<EntitySpawnsMessage>(OnEntitySpawns);
            _bus.Subscribe<EntityDespawnsMessage>(OnEntityDespawns);
        }

        foreach (var events in _messageEvents)
            events.Subscribe(_bus);
        Mode = mode;
        _stats = default;
        _rateWindowStart = _time;
        _rateBytesSent = 0;
        _rateBytesReceived = 0;
        _stopRequested = false;
    }

    /// <summary>
    /// Stops. A server keeps its entities and clients see it shut down; a client despawns every
    /// entity that the server spawned.
    /// </summary>
    public void Stop()
    {
        if (Mode == MultiplayerMode.Offline)
            return;

        var wasClient = Mode == MultiplayerMode.Client;
        Mode = MultiplayerMode.Offline;
        _connectCandidates = null;
        _connectSelector = null;
        var bus = _bus;
        _bus = null;
        bus?.Dispose();

        _replication.Stop(despawn: wasClient);
        _peers.Clear();
        _peersById.Clear();
        _readyPeers.Clear();
        ResetClientState();
        LocalPeerId = ServerPeerId;
        Log.Info($"[Net] multiplayer {(wasClient ? "client" : "server")} stopped");
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        Stop();
        _disposed = true;
        _tree.ProcessFrame -= _onProcessFrame;
        _spawnWriter.ReleaseStorage();
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    // ------------------------------------------------------------------------------------------------
    // Frame
    // ------------------------------------------------------------------------------------------------

    // Start of the tree's process step: receive, then (clients) apply interpolation for this frame.
    private void OnProcessFrame()
    {
        foreach (var events in _messageEvents)
            events.DeliverOwn();
        if (_bus is null)
            return;

        var delta = Math.Max(0f, _tree.ProcessDeltaTime);
        _time += delta;
        _bus.Poll();
        if (_stopRequested)
        {
            StopAfterDisconnect();
            return;
        }

        if (Mode == MultiplayerMode.Client)
        {
            AdvanceClock(delta);
            ApplyInterpolation();
        }
    }

    /// <summary>End of the frame: send.</summary>
    void IFrameServer.Process(in GameTime gameTime)
    {
        if (_bus is null)
            return;

        if (Mode == MultiplayerMode.Server)
            ServerProcess(Math.Max(0f, gameTime.DeltaTime));
        else
            ClientProcess(Math.Max(0f, gameTime.DeltaTime));

        if (_stopRequested)
        {
            StopAfterDisconnect();
            return;
        }

        _bus?.Flush();
        UpdateRates();
    }

    private void UpdateRates()
    {
        var elapsed = _time - _rateWindowStart;
        if (elapsed < 1 || _bus is null)
            return;
        var stats = _bus.Stats;
        _stats.SendBytesPerSecond = (stats.BytesSent - _rateBytesSent) / elapsed;
        _stats.ReceiveBytesPerSecond = (stats.BytesReceived - _rateBytesReceived) / elapsed;
        _rateBytesSent = stats.BytesSent;
        _rateBytesReceived = stats.BytesReceived;
        _rateWindowStart = _time;
    }
}
