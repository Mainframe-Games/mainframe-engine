using System.Buffers.Binary;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Benchmarks;

/// <summary>What a <see cref="BenchNetBox"/> has beside its place.</summary>
[Replicated]
public struct BenchNetScore
{
    /// <summary>The score.</summary>
    public int Value;
}

/// <summary>
/// <see cref="ReplicationBenchmarks"/> with entities (#378): the same place, rotation and number for each, ten times as many of them. The goal is that one costs
/// no more than a node did at a thousand. The last two are what most of a large world does.
/// </summary>
[MemoryDiagnoser]
public class EntityReplicationBenchmarks : IDisposable
{
    private SceneTree _serverTree = null!;
    private SceneTree _clientTree = null!;
    private MultiplayerApi _server = null!;
    private MultiplayerApi _client = null!;
    private Query _boxes = null!;
    private PeerState _peer = null!;
    private EntityAcknowledgements _upToDate = null!;
    private NetBufferWriter _writer = null!;
    private byte[] _packet = [];
    private ITransportListener _clientListener = null!;
    private uint _tick;
    private uint _clientTick;

    /// <summary>Networked entities.</summary>
    [Params(1000, 10_000)]
    public int EntityCount { get; set; }

    /// <summary>A server and a client that has everything.</summary>
    [GlobalSetup]
    public void Setup()
    {
        using var content = new World();
        content.Spawn(LocalTransform.Identity, new Networked(), new BenchNetScore());
        var scene = EntityScene.FromWorld(content);
        _serverTree = new SceneTree();
        _clientTree = new SceneTree();
        _server = MultiplayerApi.Attach(_serverTree);
        _client = MultiplayerApi.Attach(_clientTree);
        _server.RegisterScene(scene, "scn_00000000b002");
        _client.RegisterScene(scene, "scn_00000000b002");
        var endpoint = LoopbackTransport.CreateServer();
        _server.StartServer(endpoint);
        _client.StartClient(endpoint.ConnectClient(_client.Messages.Fingerprint));
        _serverTree.World.Spawn(scene.Prefab, new LocalTransform[EntityCount]);
        _boxes = _serverTree.World.Query<LocalTransform, BenchNetScore>();
        var time = new GameTime { DeltaTime = 1f / 60f };
        for (var i = 0; i < 20; i++)
        {
            _serverTree.Tick(time);
            _clientTree.Tick(time);
        }

        if (!_client.IsConnected || _client.Stats.NetworkedEntities != EntityCount)
            throw new InvalidOperationException("Replication setup failed.");

        _peer = _server.PeerStateFor(_client.LocalPeerId)!;
        _clientListener = _client.Bus!;
        _writer = new NetBufferWriter(1024 * 1024);
        _tick = _server.Tick + 1000;
        _clientTick = _tick;
        Move(_tick);
        Array.Fill(_peer.Entities.Ticks, _tick - 1); // every entity changed since its last acknowledgement
        _upToDate = _server.Replication.AddPeer();
        Array.Fill(_upToDate.Ticks, uint.MaxValue);
        _server.Bus!.Tick = _tick;
        _packet = _server.Bus.Encode(new SnapshotMessage { Api = _server, Peer = _peer }, out _).ToArray();
    }

    private void Move(uint tick)
    {
        foreach (var chunk in _boxes)
        {
            var places = chunk.Column<LocalTransform>();
            var scores = chunk.Column<BenchNetScore>();
            for (var i = 0; i < places.Length; i++)
            {
                places[i].Translation.X += 0.01f;
                places[i].Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (tick * 0.01f) + i);
                scores[i].Value = (int)tick;
            }
        }

        _server.Replication.Capture(tick);
    }

    /// <summary>Ends both.</summary>
    [GlobalCleanup]
    public void Dispose()
    {
        _client?.Dispose();
        _server?.Dispose();
        _writer?.ReleaseStorage();
        _clientTree?.Shutdown();
        _serverTree?.Shutdown();
        GC.SuppressFinalize(this);
    }

    /// <summary>Server: move everything and find what changed.</summary>
    [Benchmark]
    public void CaptureChanges() => Move(++_tick);

    /// <summary>Server: one client's snapshot with everything in it.</summary>
    [Benchmark]
    public int EncodeSnapshot()
    {
        _writer.Reset();
        _server.WriteSnapshot(_writer, _peer);
        return _writer.Length;
    }

    /// <summary>Client: read a snapshot with everything in it.</summary>
    [Benchmark]
    public uint DecodeSnapshot()
    {
        BinaryPrimitives.WriteUInt32LittleEndian(_packet.AsSpan(3), ++_clientTick); // a newer tick each time
        _clientListener.OnReceive(LoopbackTransport.RemotePeerId, NetChannel.Unreliable, _packet);
        _server.Bus!.Poll(); // drain the acknowledgement, which is ahead of the server
        return _client.Tick;
    }

    /// <summary>Server: find that nothing changed.</summary>
    [Benchmark]
    public void CaptureNothing() => _server.Replication.Capture(++_tick);

    /// <summary>Server: a snapshot for a client that has everything.</summary>
    [Benchmark]
    public int EncodeNothing()
    {
        _writer.Reset();
        _server.Replication.WriteSnapshot(_writer, _upToDate, _tick, budget: 0, mustWrite: true, out _);
        return _writer.Length;
    }
}
