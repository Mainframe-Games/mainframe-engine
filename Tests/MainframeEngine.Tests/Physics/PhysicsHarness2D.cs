using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>Box2D keeps its worlds in a process-wide table: tests that create 2D worlds don't run in parallel.</summary>
[CollectionDefinition(nameof(SerialBox2D), DisableParallelization = true)]
public sealed class SerialBox2D;

/// <summary>A headless tree with a 2D physics server (100 px/m, 980 px/s² down = +Y: 2D is Y-down), stepped at 60 Hz.</summary>
internal sealed class PhysicsHarness2D : IDisposable
{
    public const float Step = 1f / 60f;

    public PhysicsHarness2D(PhysicsSettings2D? settings = null)
    {
        Server = new PhysicsServer2D(settings ?? new PhysicsSettings2D());
        var servers = new ServerRegistry();
        servers.Register(Server);
        Tree = new SceneTree(servers);
    }

    public SceneTree Tree { get; }
    public PhysicsServer2D Server { get; }
    public PhysicsSpace2D Space => Server.Space!;
    public PhysicsDirectSpaceState2D Query => Tree.Root.World2D.DirectSpaceState;

    public void Run(int frames, float delta = Step)
    {
        var time = new GameTime { DeltaTime = delta };
        for (var i = 0; i < frames; i++)
            Tree.Tick(time);
    }

    public void RunSeconds(float seconds) => Run((int)MathF.Round(seconds / Step));

    /// <summary>A static ground whose top is at <paramref name="y"/> (pixels; the ground extends down, +Y).</summary>
    public Entity AddGround(float y = 0, float width = 4000) => AddStaticBox(new Vector2(0, y + 50), new Vector2(width, 100));

    public Entity AddBox(Vector2 position, float size = 50) => Tree.World.Spawn(new LocalTransform2D(position), default(GlobalTransform2D), new Body2D(BodyMode.Dynamic),
        new Collider2D(new RectangleShape2D { Size = new Vector2(size) }), default(BodyVelocity2D));

    public Entity AddStaticBox(Vector2 position, Vector2 size) =>
        Tree.World.Spawn(new LocalTransform2D(position), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = size }));

    public void Dispose()
    {
        Tree.Shutdown();
        Tree.Servers.Dispose();
    }
}
