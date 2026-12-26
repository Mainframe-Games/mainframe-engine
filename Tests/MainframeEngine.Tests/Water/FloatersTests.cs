using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Water;

/// <summary><see cref="Floating3D"/> with the physics.</summary>
public sealed class FloatersTests : IDisposable
{
    private sealed class Basin : IWaterBody3D
    {
        public float Level { get; set; }

        public Vector3 Flow { get; set; }

        public Aabb WaterBounds => new(new Vector3(-50f, -10f, -50f), new Vector3(50f, 10f, 50f));

        public bool TrySample(Vector3 position, out WaterSample sample)
        {
            sample = new WaterSample(Level, Level + 10f, Flow);
            return true;
        }
    }

    private readonly PhysicsHarness3D _h = new();
    private readonly Basin _basin = new();

    public FloatersTests() => World.Resource<WaterQueries>().Register(_basin);

    private World World => _h.Tree.World;

    public void Dispose() => _h.Dispose();

    private Entity AddBall(float height, float density, float radius = 0.5f) => World.Spawn(
        new LocalTransform(new Vector3(0f, height, 0f)),
        new Body3D(density * 4f / 3f * MathF.PI * radius * radius * radius),
        new Collider3D(new SphereShape3D { Radius = radius }),
        new BodyVelocity3D(),
        new Floating3D(radius));

    [Fact]
    public void ALightBodyStaysUpAndAHeavyOneSinks()
    {
        var light = AddBall(0f, 500f);
        var heavy = AddBall(0f, 3000f);
        World.Get<LocalTransform>(heavy).Translation.X = 10f;

        _h.Run(400);

        Assert.InRange(World.Read<LocalTransform>(light).Translation.Y, -0.15f, 0.15f);
        Assert.InRange(World.Read<Floating3D>(light).Submerged, 0.4f, 0.6f);
        Assert.True(World.Read<LocalTransform>(heavy).Translation.Y < -5f);
    }

    [Fact]
    public void AFallIntoWaterIsToldOnce()
    {
        var ball = AddBall(4f, 500f);
        var told = new List<WaterEntered>();
        using var splashes = World.ReadEvents<WaterEntered>();
        for (var i = 0; i < 200; i++)
        {
            _h.Run(1);
            told.AddRange(splashes.Read());
        }

        var one = Assert.Single(told);
        Assert.Equal(ball, one.Body);
        Assert.Equal(0f, one.Position.Y, 3);
        Assert.InRange(one.Velocity.Y, -9f, -7f); // √(2 · 9.81 · 3.5)
        Assert.True(one.Impulse > 1000f);
    }

    [Fact]
    public void OneThatSleepsWakesWhenTheWaterFalls()
    {
        var ball = AddBall(0f, 500f);
        for (var i = 0; i < 1200 && !World.Read<BodyVelocity3D>(ball).Sleeping; i++)
            _h.Run(1);
        Assert.True(World.Read<BodyVelocity3D>(ball).Sleeping);

        _basin.Level = -3f;
        _h.Run(300);

        Assert.InRange(World.Read<LocalTransform>(ball).Translation.Y, -3.2f, -2.8f);
    }

    [Fact]
    public void FloatingAllocatesNothing()
    {
        _basin.Flow = Vector3.UnitX * 0.2f;
        for (var i = 0; i < 20; i++)
            World.Get<LocalTransform>(AddBall(0f, 500f)).Translation = new Vector3(i * 2f - 20f, 0f, 0f);
        _h.Run(60);

        Assert.Equal(0, AllocationGate.SmallestWindow(() => World.Floaters.Drive(World.Resource<WaterQueries>(), default, 9.81f, 1f / 60f)));
    }
}
