using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

internal struct Drift
{
    public Vector3 Velocity;
}

internal static partial class SceneSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Move(ref LocalTransform transform, in Drift drift, Res<ScheduleTime> time) =>
        transform.Translation += drift.Velocity * time.Value.Delta;
}

/// <summary>Schedules run by the tree, over the entities of its world (docs/engine/transforms.md).</summary>
public sealed class SceneTreeEcsTests
{
    private static readonly GameTime Frame = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    [Fact]
    public void ASystemMovesAnEntityAndWhatHangsFromIt()
    {
        var tree = new SceneTree();
        SceneSystems.AddSystems(tree.Schedules);
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var parent = tree.World.Spawn(new LocalTransform(Vector3.Zero) { Rotation = turned }, default(GlobalTransform), new Drift { Velocity = new Vector3(60, 0, 0) });
        var child = tree.World.Spawn(new LocalTransform(Vector3.UnitY), default(GlobalTransform), new Parent(parent));
        var rider = tree.World.Spawn(new LocalTransform(Vector3.UnitZ), default(GlobalTransform), new Parent(child));

        tree.Tick(Frame);
        tree.Tick(Frame);
        Near(new Vector3(2, 1, 0), child);
        Near(new Vector3(3, 1, 0), rider);

        // Set from outside: the system goes on from there.
        tree.World.Get<LocalTransform>(parent).Translation = new Vector3(10, 0, 0);
        tree.Tick(Frame);
        Near(new Vector3(11, 0, 0), parent);

        tree.Paused = true;
        tree.Tick(Frame);
        Near(new Vector3(11, 0, 0), parent);
        tree.Shutdown();

        void Near(Vector3 expected, Entity entity)
        {
            var actual = tree.World.Read<GlobalTransform>(entity).Translation;
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");
        }
    }

    /// <summary>The unit-level allocation gate for a frame: fixed step, systems, transforms and input over 10,000 entities, a hundred of them parents that move.</summary>
    [Fact]
    public void ASteadyFrameOverTenThousandEntitiesAllocatesNothing()
    {
        var tree = new SceneTree();
        SceneSystems.AddSystems(tree.Schedules);
        for (var branch = 0; branch < 100; branch++)
        {
            var parent = tree.World.Spawn(new LocalTransform(new Vector3(branch, 0, 0)), default(GlobalTransform), new Drift { Velocity = Vector3.One });
            for (var leaf = 0; leaf < 99; leaf++)
                tree.World.Spawn(new LocalTransform(new Vector3(0, leaf, 0)), default(GlobalTransform), new Parent(parent));
        }

        var input = new InputEventMouseMotion();
        void Run(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                tree.Tick(Frame);
                tree.PushInput(input);
            }
        }

        Run(30);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Run(120)));
        tree.Shutdown();
    }
}
