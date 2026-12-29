namespace MainframeEngine.Networking;

public sealed partial class MultiplayerApi
{
    private PeerId _serverPeer;
    private bool _transportConnected;
    private bool _welcomed;
    private int _serverTickRate = DefaultTickRate;
    private uint _lastAppliedTick;
    private uint _lastUntruncatedTick;
    private uint _ackTick;
    private double _serverTickEstimate;
    private bool _clockStarted;
    private double _ackTimer;
    private double _lastServerMessage;
    private double _clientStartedAt;
    private DisconnectReason _pendingDisconnectReason;

    /// <summary>Client: the server tick being shown by interpolated members (estimated server tick minus the delay).</summary>
    public double RenderTick => _serverTickEstimate - InterpolationDelay * _serverTickRate;

    /// <summary>Client: the estimated current server tick (smoothed from snapshot arrivals).</summary>
    public double EstimatedServerTick => _serverTickEstimate;

    /// <summary>Client: the server's snapshot rate (from the handshake).</summary>
    public int ServerTickRate => _serverTickRate;

    private void ResetClientState()
    {
        _serverPeer = default;
        _transportConnected = false;
        _welcomed = false;
        _serverTickRate = DefaultTickRate;
        _lastAppliedTick = 0;
        _lastUntruncatedTick = 0;
        _ackTick = 0;
        _serverTickEstimate = 0;
        _clockStarted = false;
        _ackTimer = 0;
        _lastServerMessage = _time;
    }

    private void ClientProcess(double delta)
    {
        // Lifecycle: the handshake must finish, and the server must keep talking (snapshots every tick).
        if (!_welcomed && _time - _clientStartedAt > HandshakeTimeout)
        {
            Log.Warning($"[Net] no answer from the server within {HandshakeTimeout} s");
            RequestStop(DisconnectReason.Timeout);
            return;
        }

        if (_welcomed && _time - _lastServerMessage > PeerTimeout)
        {
            Log.Warning($"[Net] server silent for {PeerTimeout} s");
            RequestStop(DisconnectReason.Timeout);
            return;
        }

        if (!_welcomed)
            return;

        // Snapshots are acknowledged as they are applied; without one for a tick interval the newest acknowledgement
        // is repeated as the heartbeat.
        _ackTimer += delta;
        var step = 1.0 / _serverTickRate;
        if (_ackTimer + step * 1e-6 >= step)
            SendAck();
    }

    private void SendAck()
    {
        _ackTimer = 0;
        var ack = new AckMessage { Tick = _ackTick };
        _bus?.Send(_serverPeer, in ack, NetChannel.Unreliable);
    }

    private void RequestStop(DisconnectReason reason)
    {
        _pendingDisconnectReason = reason;
        _stopRequested = true;
    }

    // After a disconnect (or timeout): despawn what the server spawned, report it, go offline.
    private void StopAfterDisconnect()
    {
        var reason = _pendingDisconnectReason;
        var wasClient = Mode == MultiplayerMode.Client;
        var neverJoined = !_welcomed;
        var candidates = _connectCandidates;
        var selector = _connectSelector;
        var next = _connectIndex + 1;
        Stop();

        // A connect string with more addresses: an attempt that never got through moves on to the next one.
        if (wasClient && neverJoined && candidates is not null && next < candidates.Count
            && reason is DisconnectReason.ConnectFailed or DisconnectReason.Timeout)
        {
            _connectCandidates = candidates;
            _connectSelector = selector;
            Log.Info($"[Net] '{candidates[next - 1]}' failed ({reason}); trying the next address");
            if (TryConnectFrom(next))
                return;
        }

        if (wasClient)
            Disconnected?.Invoke(reason);
    }

    private void AdvanceClock(double delta)
    {
        if (_clockStarted)
            _serverTickEstimate += delta * _serverTickRate;
    }

    // The clock follows snapshot arrivals: small errors are corrected gradually (no visible jumps), large ones
    // (a stall, a clock reset) snap.
    private void SyncClock(uint tick)
    {
        if (!_clockStarted)
        {
            _serverTickEstimate = tick;
            _clockStarted = true;
            return;
        }

        var error = tick - _serverTickEstimate;
        if (Math.Abs(error) > _serverTickRate)
        {
            _serverTickEstimate = tick;
            _replication.ClearInterpolation();
        }
        else
        {
            _serverTickEstimate += error * 0.1;
        }
    }

    private void ApplyInterpolation()
    {
        if (!Interpolation || !_clockStarted)
            return;

        _replication.Interpolate(RenderTick, _lastUntruncatedTick, MaxExtrapolation * _serverTickRate);
    }

    // ------------------------------------------------------------------------------------------------
    // Messages (client)
    // ------------------------------------------------------------------------------------------------

    private void OnClientConnected(PeerId server)
    {
        _serverPeer = server;
        _transportConnected = true;
        _lastServerMessage = _time;
        var hello = new HelloMessage { ReplicationFingerprint = ReplicationFingerprint };
        _bus!.Send(server, in hello);
    }

    private void OnClientDisconnected(PeerId server, DisconnectReason reason)
    {
        Log.Info(_transportConnected ? $"[Net] disconnected from the server ({reason})" : $"[Net] could not connect ({reason})");
        RequestStop(reason);
    }

    private void OnWelcome(in MessageContext context, in WelcomeMessage welcome)
    {
        if (_welcomed || context.Sender != _serverPeer)
            return;
        _welcomed = true;
        _lastServerMessage = _time;
        LocalPeerId = new PeerId(welcome.PeerId);
        _serverTickRate = Math.Max(1, (int)welcome.TickRate);
        _serverTickEstimate = welcome.Tick;
        _clockStarted = true;
        Log.Info($"[Net] joined the server as {LocalPeerId} ({_serverTickRate} Hz)");
        ConnectedToServer?.Invoke();
    }

    private void OnEntitySpawns(in MessageContext context, in EntitySpawnsMessage message)
    {
        if (context.Sender != _serverPeer)
            return;
        _lastServerMessage = _time;
        _stats.Spawns += _replication.ReadSpawns(message.Reader!, context.Header.Tick);
    }

    private void OnEntityDespawns(in MessageContext context, in EntityDespawnsMessage message)
    {
        if (context.Sender != _serverPeer)
            return;
        _lastServerMessage = _time;
        _replication.ReadDespawns(message.Reader!);
    }

    private void OnSnapshot(in MessageContext context, in SnapshotMessage message)
    {
        if (context.Sender != _serverPeer)
            return;
        _lastServerMessage = _time;
        if (!_welcomed)
            return;

        var tick = context.Header.Tick;
        if (_lastAppliedTick != 0 && tick <= _lastAppliedTick)
        {
            _stats.SnapshotsDiscarded++; // late, duplicated or reordered: a newer one already applied
            return;
        }

        var reader = message.Reader!;
        var start = reader.Position;
        var flags = reader.ReadByte();
        var truncated = (flags & 1) != 0;
        _lastAppliedTick = tick;
        var complete = (flags & 2) == 0 || _replication.ReadSnapshot(reader, tick, _lastUntruncatedTick, applyDirectly: !Interpolation);

        // A snapshot cut by the server's byte budget does not prove that absent entities were still.
        if (!truncated)
            _lastUntruncatedTick = tick;
        _stats.Snapshots++;
        _stats.LastSnapshotBytes = reader.Position - start + MessageHeader.Size;
        SyncClock(tick);
        if (complete)
        {
            _ackTick = tick;
            SendAck();
        }
    }
}
