using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>A headless tree with a 3D physics server, stepped at a fixed 60 Hz.</summary>
internal sealed class PhysicsHarness3D : IDisposable
{
    public const float Step = 1f / 60f;

    public PhysicsHarness3D(PhysicsSettings3D? settings = null)
    {
        Server = new PhysicsServer3D(settings ?? new PhysicsSettings3D());
        var servers = new ServerRegistry();
        servers.Register(Server);
        Tree = new SceneTree(servers);
    }

    public SceneTree Tree { get; }
    public World World => Tree.World;
    public PhysicsServer3D Server { get; }
    public PhysicsSpace3D Space => Server.Space!;
    public PhysicsDirectSpaceState3D Query => Tree.Root.World3D.DirectSpaceState;

    /// <summary>Runs <paramref name="frames"/> frames of <paramref name="delta"/> seconds (default: one physics step each).</summary>
    public void Run(int frames, float delta = Step)
    {
        var time = new GameTime { DeltaTime = delta };
        for (var i = 0; i < frames; i++)
            Tree.Tick(time);
    }

    public void RunSeconds(float seconds) => Run((int)MathF.Round(seconds / Step));

    /// <summary>A static ground whose top is at <paramref name="y"/>.</summary>
    public Entity AddFloor(float y = 0, float size = 40f) => AddStaticBox(new Vector3(0, y - 0.5f, 0), new Vector3(size, 1, size));

    public Entity AddStaticBox(Vector3 position, Vector3 size, Quaternion? rotation = null) =>
        World.Spawn(new LocalTransform(position, rotation ?? Quaternion.Identity, Vector3.One), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }));

    public Entity AddBox(Vector3 position, float size = 1f) => AddBody(position, new BoxShape3D { Size = new Vector3(size) });

    public Entity AddBody(Vector3 position, Shape3D shape, BodyMode mode = BodyMode.Dynamic) =>
        World.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(mode), new Collider3D(shape), default(BodyVelocity3D));

    public ref Body3D BodyOf(Entity entity) => ref World.Get<Body3D>(entity);

    public Vector3 PositionOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    public Vector3 VelocityOf(Entity entity) => World.Read<BodyVelocity3D>(entity).Linear;

    public void Dispose()
    {
        Tree.Shutdown();
        Tree.Servers.Dispose();
    }
}
