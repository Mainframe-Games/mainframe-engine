using System.Runtime.InteropServices;

namespace MainframeEngine.Networking;

// Engine messages of the multiplayer layer. They use the top ids of the MessageRegistry (MessageRegistry.MaxMessages
// - 16 and up), so game messages registered in order (0, 1, 2…) never collide with them and both ends agree.
// Messages whose payload is variable (spawns, snapshots) write straight from the MultiplayerApi's state and hand
// the reader back to it, so encoding and decoding allocate nothing.

internal static class ReplicationMessageIds
{
    public const ushort First = MessageRegistry.MaxMessages - 16;
    public const ushort Hello = First;
    public const ushort Welcome = First + 1;
    public const ushort Snapshot = First + 2;
    public const ushort Ack = First + 3;
    public const ushort EntitySpawns = First + 4;
    public const ushort EntityDespawns = First + 5;

    public static void Register(MessageRegistry registry)
    {
        registry.Register<HelloMessage>(Hello);
        registry.Register<WelcomeMessage>(Welcome);
        registry.Register<SnapshotMessage>(Snapshot);
        registry.Register<AckMessage>(Ack);
        registry.Register<EntitySpawnsMessage>(EntitySpawns);
        registry.Register<EntityDespawnsMessage>(EntityDespawns);
    }
}

/// <summary>Client → server, first message: the client's replication fingerprint.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct HelloMessage : INetworkTransferable
{
    public uint ReplicationFingerprint;

    public readonly void NetworkWrite(NetBufferWriter writer) => writer.Write(ReplicationFingerprint);

    public void NetworkRead(NetBufferReader reader) => ReplicationFingerprint = reader.ReadUInt32();
}

/// <summary>Server → client after a valid hello: the client's id and the server's clock.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct WelcomeMessage : INetworkTransferable
{
    public ulong PeerId;
    public ushort TickRate;
    public uint Tick;

    public readonly void NetworkWrite(NetBufferWriter writer)
    {
        writer.Write(PeerId);
        writer.Write(TickRate);
        writer.Write(Tick);
    }

    public void NetworkRead(NetBufferReader reader)
    {
        PeerId = reader.ReadUInt64();
        TickRate = reader.ReadUInt16();
        Tick = reader.ReadUInt32();
    }
}

/// <summary>Server → client, unreliable, every net tick: what changed since the client's acknowledged tick.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct SnapshotMessage : INetworkTransferable
{
    public MultiplayerApi? Api;
    public PeerState? Peer;
    public NetBufferReader? Reader;

    public readonly void NetworkWrite(NetBufferWriter writer) => Api!.WriteSnapshot(writer, Peer!);

    public void NetworkRead(NetBufferReader reader) => Reader = reader;
}

/// <summary>Client → server, unreliable, every net tick: newest fully applied snapshot (also the heartbeat).</summary>
[StructLayout(LayoutKind.Auto)]
internal struct AckMessage : INetworkTransferable
{
    public uint Tick;

    public readonly void NetworkWrite(NetBufferWriter writer) => writer.Write(Tick);

    public void NetworkRead(NetBufferReader reader) => Tick = reader.ReadUInt32();
}

/// <summary>Server → client: new entities, as many as fit in about a packet.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct EntitySpawnsMessage : INetworkTransferable
{
    public NetBufferWriter? Spawns;
    public NetBufferReader? Reader;

    public readonly void NetworkWrite(NetBufferWriter writer) => writer.Write(Spawns!.WrittenSpan);

    public void NetworkRead(NetBufferReader reader) => Reader = reader;
}

/// <summary>Server → client: entities that are gone.</summary>
[StructLayout(LayoutKind.Auto)]
internal struct EntityDespawnsMessage : INetworkTransferable
{
    public EntityReplication? Entities;
    public EntityAcknowledgements? Peer; // null: what all of them get
    public NetBufferReader? Reader;

    public readonly void NetworkWrite(NetBufferWriter writer) => Entities!.WriteDespawns(writer, Peer);

    public void NetworkRead(NetBufferReader reader) => Reader = reader;
}
