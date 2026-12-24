using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Benchmarks;

/// <summary>#448: 10,000 networked entities on 5 km by 5 km that all move, and 64 clients of which each has what is within some 100 m of its own one.</summary>
[MemoryDiagnoser]
public class InterestBenchmarks : IDisposable
{
    private const int Entities = 10_000;
    private const int Clients = 64;

    private SceneTree _tree = null!;
    private MultiplayerApi _server = null!;
    private EntityAcknowledgements[] _peers = null!;
    private Query _all = null!;
    private NetBufferWriter _writer = null!;
    private uint _tick = 1000;

    /// <summary>The size of a cell; 0 for everything to everyone.</summary>
    [Params(0, 50)]
    public float CellSize { get; set; }

    /// <summary>A server without connections.</summary>
    [GlobalSetup]
    public void Setup()
    {
        _tree = new SceneTree();
        _server = MultiplayerApi.Attach(_tree);
        _server.InterestCellSize = CellSize;
        _server.StartServer(LoopbackTransport.CreateServer());
        _peers = new EntityAcknowledgements[Clients];
        for (var i = 0; i < Clients; i++)
        {
            _peers[i] = _server.Replication.AddPeer(new PeerId((ulong)i + 1));
            _peers[i].IsReady = true;
        }

        for (var i = 0; i < Entities; i++)
        {
            var owner = i % (Entities / Clients) == 0 && i / (Entities / Clients) < Clients ? new PeerId((ulong)(i / (Entities / Clients)) + 1) : default;
            _tree.World.Spawn(new LocalTransform(new Vector3(i % 100 * 50f, 0f, i / 100 * 50f)), new Networked { Authority = owner }, new BenchNetScore());
        }

        _all = _tree.World.Query<LocalTransform, Networked>();
        _writer = new NetBufferWriter(1024 * 1024);
        for (var i = 0; i < 200; i++)
            Tick();
    }

    /// <summary>Ends it.</summary>
    [GlobalCleanup]
    public void Dispose()
    {
        _server?.Dispose();
        _writer?.ReleaseStorage();
        _tree?.Shutdown();
        GC.SuppressFinalize(this);
    }

    /// <summary>Moves everything by a third of a metre, as at 10 m/s, finds what changed and who sees what, and writes the snapshot of each client.</summary>
    /// <returns>The bytes of all snapshots.</returns>
    [Benchmark]
    public int Tick()
    {
        _tick++;
        var by = _tick / 1000 % 2 == 0 ? 0.33f : -0.33f;
        foreach (var chunk in _all)
        {
            foreach (ref var place in chunk.Column<LocalTransform>())
                place.Translation.X += by;
        }

        _server.Replication.Capture(_tick);
        var bytes = 0;
        foreach (var peer in _peers)
        {
            _writer.Reset();
            _server.Replication.WriteSnapshot(_writer, peer, _tick, budget: 0, out _);
            peer.Acknowledge(_tick);
            bytes += _writer.Length;
        }

        return bytes;
    }
}
