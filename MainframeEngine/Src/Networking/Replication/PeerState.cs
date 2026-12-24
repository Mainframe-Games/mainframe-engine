namespace MainframeEngine.Networking;

/// <summary>A client of the server-side <see cref="MultiplayerApi"/>.</summary>
internal sealed class PeerState
{
    /// <summary>Snapshots remembered for acknowledgement (about two seconds at 30 Hz).</summary>
    public const int SentSnapshotSlots = 64;

    private readonly uint[] _sentTicks = new uint[SentSnapshotSlots];
    private uint _lastAcknowledged;

    public PeerState(PeerId id, double connectedAt)
    {
        Id = id;
        ConnectedAt = connectedAt;
        LastReceived = connectedAt;
        LastAckProgress = connectedAt;
    }

    public PeerId Id { get; }

    /// <summary>Handshake done: receives spawns, snapshots and messages.</summary>
    public bool Ready { get; set; }

    public double ConnectedAt { get; }

    public double LastReceived { get; set; }

    /// <summary>When an acknowledgement last moved <see cref="AckedTick"/> forward.</summary>
    public double LastAckProgress { get; set; }

    /// <summary>Newest snapshot tick the client fully applied.</summary>
    public uint AckedTick { get; set; }

    /// <summary>What it has acknowledged of the networked entities.</summary>
    public required EntityAcknowledgements Entities { get; init; }

    public long BytesSent { get; set; }

    public long SnapshotsSent { get; set; }

    public long LastSnapshotBytes { get; set; }

    /// <summary>Smoothed round-trip time in seconds (snapshot → acknowledgement); 0 until measured.</summary>
    public double RoundTripTime { get; set; }

    /// <summary>Kicked or refused: ignore its messages until the transport reports the disconnect.</summary>
    public bool Closing { get; set; }

    /// <summary>The snapshot of <paramref name="tick"/> is sent.</summary>
    public void BeginSnapshot(uint tick) => _sentTicks[tick % SentSnapshotSlots] = tick;

    /// <summary>
    /// The client fully applied the snapshot of <paramref name="tick"/>: every entity it carried is acknowledged up to that
    /// tick. False for ticks no longer remembered (too old) or already processed.
    /// </summary>
    public bool Acknowledge(uint tick)
    {
        var index = (int)(tick % SentSnapshotSlots);
        if (_sentTicks[index] != tick || tick == _lastAcknowledged)
            return false;
        _lastAcknowledged = tick;
        Entities.Acknowledge(tick);
        return true;
    }
}
