using MainframeEngine.Ecs;
using MainframeEngine.Networking;

namespace MainframeEngine.Tests.Networking;

/// <summary>
/// A server and any number of clients, each with its own <see cref="SceneTree"/> and <see cref="MultiplayerApi"/>,
/// linked by <see cref="LoopbackTransport"/> (optionally degraded by <see cref="SimulatedTransport"/>), stepped
/// together at a fixed 60 Hz frame on a manual clock: deterministic.
/// </summary>
internal sealed class NetHarness : IDisposable
{
    public const float FrameTime = 1f / 60f;

    public const string TankUid = "scn_00000000a006";

    private readonly LoopbackTransport _endpoint;
    private readonly NetworkConditions? _conditions;
    private int _seed;

    public NetHarness(NetworkConditions? conditions = null, int seed = 1, Action<MultiplayerApi>? configure = null)
    {
        _conditions = conditions;
        _seed = seed;
        Configure = configure;
        ServerTree = CreateTree();
        Server = CreateApi(ServerTree);
        _endpoint = LoopbackTransport.CreateServer();
        Server.StartServer(Wrap(_endpoint));
    }

    public double Time { get; private set; }

    public SceneTree ServerTree { get; }

    public MultiplayerApi Server { get; }

    public List<Client> Clients { get; } = [];

    public Action<MultiplayerApi>? Configure { get; }

    /// <summary>A hull with a turret that turns by itself, of entities; <see cref="TankUid"/>.</summary>
    public static EntityScene TankScene { get; } = BuildTankScene();

    /// <summary>A harness whose peers know <see cref="TankScene"/>.</summary>
    public static NetHarness WithTanks(NetworkConditions? conditions = null, int seed = 1, Action<MultiplayerApi>? configure = null) => new(conditions, seed, api =>
    {
        api.RegisterScene(TankScene, TankUid);
        configure?.Invoke(api);
    });

    private static EntityScene BuildTankScene()
    {
        using var world = new World();
        var hull = world.Spawn(LocalTransform.Identity, new Networked(), new NetHealth());
        world.Spawn(new LocalTransform(System.Numerics.Vector3.UnitY), new Networked(), new Parent(hull), new NetAim());
        return EntityScene.FromWorld(world);
    }

    public sealed class Client(NetHarness harness, SceneTree tree, MultiplayerApi api, ITransport transport)
    {
        public SceneTree Tree { get; } = tree;
        public MultiplayerApi Api { get; } = api;
        public ITransport Transport { get; } = transport;

        /// <summary>When false the harness stops ticking this client (a frozen or vanished peer).</summary>
        public bool Ticking { get; set; } = true;

        public void Step(int frames = 1) => harness.Step(frames);
    }

    public static SceneTree CreateTree() => new();

    public MultiplayerApi CreateApi(SceneTree tree, MessageRegistry? messages = null)
    {
        var api = MultiplayerApi.Attach(tree, messages);
        Configure?.Invoke(api);
        return api;
    }

    /// <summary>Connects a new client (the handshake completes after a few <see cref="Step"/>s).</summary>
    public Client AddClient(Action<MultiplayerApi>? configure = null, MessageRegistry? messages = null, uint? connectData = null)
    {
        var tree = CreateTree();
        var api = CreateApi(tree, messages);
        configure?.Invoke(api);
        var transport = Wrap(_endpoint.ConnectClient(connectData ?? api.Messages.Fingerprint));
        api.StartClient(transport);
        var client = new Client(this, tree, api, transport);
        Clients.Add(client);
        return client;
    }

    /// <summary>Connects a client and steps until it joined.</summary>
    public Client Join()
    {
        var client = AddClient();
        StepUntil(() => client.Api.IsConnected);
        return client;
    }

    public ITransport Wrap(ITransport transport) =>
        _conditions is { } conditions ? new SimulatedTransport(transport, conditions, _seed++, () => Time) : transport;

    /// <summary>Runs <paramref name="frames"/> frames: the server tree, then every ticking client tree.</summary>
    public void Step(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
        {
            Time += FrameTime;
            var time = new GameTime { DeltaTime = FrameTime, FrameCount = (uint)(Time * 60) };
            ServerTree.Tick(time);
            foreach (var client in Clients)
                if (client.Ticking)
                    client.Tree.Tick(time);
        }
    }

    /// <summary>Spawns a copy of <see cref="TankScene"/> on the server.</summary>
    public Entity SpawnTank(float x = 0, PeerId authority = default) => Server.Spawn(TankScene, new LocalTransform(new System.Numerics.Vector3(x, 0, 0)), authority);

    /// <summary>What <paramref name="client"/> has for an entity of the server; null when it has none.</summary>
    public Entity Copy(Client client, Entity entity) => client.Api.FindEntity(ServerTree.World.Read<Networked>(entity).Id);

    public void StepUntil(Func<bool> condition, int maxFrames = 600)
    {
        for (var i = 0; i < maxFrames; i++)
        {
            if (condition())
                return;
            Step();
        }

        Assert.True(condition(), $"Condition not met within {maxFrames} frames.");
    }

    public void Dispose()
    {
        foreach (var client in Clients)
        {
            client.Api.Stop();
            client.Tree.Shutdown();
            client.Tree.Servers.Dispose();
        }

        Server.Stop();
        ServerTree.Shutdown();
        ServerTree.Servers.Dispose();
    }
}
