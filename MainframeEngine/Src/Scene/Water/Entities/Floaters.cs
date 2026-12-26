using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Has a dynamic <see cref="Body3D"/> float: water lifts it and takes it along, whether that of a <see cref="River"/>, an <see cref="Ocean"/>, a <see cref="Terrain"/> or a
/// <see cref="Surf"/>, whose water it pushes aside in turn (docs/worlds/water.md#floating). To the water it is round, a log or a ball, whatever its collider is.
/// It needs a <see cref="BodyVelocity3D"/>. Whether it swims depends on the mass of the body: water carries 1,000 kg for each m³ of the log.
/// </summary>
/// <param name="from">The middle of one end of the log, in the entity.</param>
/// <param name="to">The middle of the other end. The same place makes a ball.</param>
/// <param name="radius">In metres.</param>
[Component]
public struct Floating3D(Vector3 from, Vector3 to, float radius)
{
    /// <summary>The middle of one end of the log, in the entity.</summary>
    public Vector3 From = from;

    /// <summary>The middle of the other end. The same place makes a ball.</summary>
    public Vector3 To = to;

    /// <summary>In metres.</summary>
    public float Radius = radius;

    /// <summary>How much water holds it back and takes it along: 1 for something smooth, more for a tree with its branches.</summary>
    public float Drag = 1f;

    /// <summary>A ball around the entity.</summary>
    /// <param name="radius">In metres.</param>
    public Floating3D(float radius)
        : this(Vector3.Zero, Vector3.Zero, radius)
    {
    }

    /// <summary>The share of it that was under water in the last fixed step, from 0 to 1.</summary>
    public float Submerged { readonly get; internal set; }
}

/// <summary>An event (docs/engine/ecs.md#events): something with a <see cref="Floating3D"/> fell into water. For spray, rings and a sound.</summary>
/// <param name="Body">The entity.</param>
public readonly record struct WaterEntered(Entity Body)
{
    /// <summary>Where it met the surface, relative to the world's origin cell.</summary>
    public Vector3 Position { get; init; }

    /// <summary>How it moved past the water there, in m/s. Its Y is negative for something that falls.</summary>
    public Vector3 Velocity { get; init; }

    /// <summary>The speed towards the surface times the mass, in kg m/s: how big the splash is.</summary>
    public float Impulse { get; init; }
}

/// <summary>Moves the <see cref="Floating3D"/>s of a world before each step of the physics.</summary>
internal sealed class Floaters
{
    // m/s towards the surface, from which it is a splash.
    private const float Splash = 1f;

    // What wakes a body that lies still: m/s² of drag, or this much more or less of it under water.
    private const float Stir = 0.6f;
    private const float Change = 0.03f;

    private readonly World _world;
    private readonly Query _query;
    private SurfPress[] _pressing = new SurfPress[16];
    private int _count;

    public Floaters(World world)
    {
        _world = world;
        _query = world.Query<Floating3D, Body3D, BodyVelocity3D, LocalTransform>();
    }

    /// <summary>Those that were in water in the last step, for the simulated water to give way to.</summary>
    public ReadOnlySpan<SurfPress> Pressing => _pressing.AsSpan(0, _count);

    /// <summary>Once in every fixed step, before the bodies move.</summary>
    /// <param name="water">Of the world.</param>
    /// <param name="origin">The world's origin cell.</param>
    /// <param name="gravity">In m/s², downwards.</param>
    /// <param name="delta">Seconds.</param>
    public void Drive(WaterQueries water, WorldCell origin, float gravity, float delta)
    {
        _count = 0;
        if (_query.IsEmpty)
            return;
        Span<WaterSample> samples = stackalloc WaterSample[Buoyancy.Points];
        foreach (var chunk in _query)
        {
            if (chunk.Has<Parent>())
                continue;
            var bodies = chunk.ReadColumn<Body3D>();
            var transforms = chunk.ReadColumn<LocalTransform>();
            var speeds = chunk.ReadColumn<BodyVelocity3D>();
            for (var i = 0; i < bodies.Length; i++)
            {
                if (bodies[i].Mode != BodyMode.Dynamic)
                    continue;
                ref readonly var floating = ref chunk.ReadColumn<Floating3D>()[i];
                if (!(floating.Radius > 0f))
                    continue;
                var (place, rotation, scale) = (EntityPlace.In3D(chunk, i, origin), transforms[i].Rotation, transforms[i].Scale);
                Vector3 InWorld(Vector3 at) => place + Vector3.Transform(at * scale, rotation);
                var (from, to) = (InWorld(floating.From), InWorld(floating.To));
                var body = new Buoyancy.Body(from, to, floating.Radius, bodies[i].Mass, (from + to) / 2f);
                if (body.Mass <= 0f)
                    body = body with { Mass = body.Volume * Buoyancy.WaterDensity }; // as Body3D.Mass says
                var first = -1;
                for (var p = 0; p < Buoyancy.Points; p++)
                {
                    var at = body.Point(p);
                    samples[p] = water.TrySample(at, out var sample) ? sample : default;
                    if (sample.ColumnDepth > 0f && sample.SurfaceHeight > at.Y - body.Radius && (first < 0 || at.Y < body.Point(first).Y))
                        first = p;
                }

                var (linear, angular) = (speeds[i].Linear, speeds[i].Angular);
                var wet = Buoyancy.Push(body, samples, gravity * bodies[i].GravityScale, floating.Drag, delta, ref linear, ref angular);
                var before = floating.Submerged;
                if (speeds[i].Sleeping)
                {
                    // It may float or lie on the bed. Either way it stays until the water rises, falls, or pulls at it.
                    var pull = (linear - speeds[i].Linear) with { Y = 0f };
                    if (MathF.Abs(wet - before) < Change && pull.Length() < Stir * delta)
                    {
                        if (wet > 0f)
                            Press(body, default, default);
                        continue;
                    }

                    if (wet == 0f)
                        linear.Y -= gravity * delta; // the water is gone: a push that wakes it
                }

                if (wet != before)
                    chunk.Column<Floating3D>()[i].Submerged = wet;
                if (wet == 0f && !speeds[i].Sleeping)
                    continue;
                if (before == 0f && first >= 0)
                    Enter(chunk.Entities[i], body, first, samples[first], speeds[i]);
                if (wet > 0f)
                    Press(body, linear, angular);
                ref var speed = ref chunk.Column<BodyVelocity3D>()[i];
                (speed.Linear, speed.Angular) = (linear, angular);
            }
        }
    }

    private void Enter(Entity entity, in Buoyancy.Body body, int point, in WaterSample water, in BodyVelocity3D speed)
    {
        var at = body.Point(point);
        var past = speed.Linear + Vector3.Cross(speed.Angular, at - body.Pivot) - water.Flow;
        if (past.Y < -Splash)
            _world.SendEvent(new WaterEntered(entity) { Position = at with { Y = water.SurfaceHeight }, Velocity = past, Impulse = -past.Y * body.Mass });
    }

    private void Press(in Buoyancy.Body body, Vector3 linear, Vector3 angular)
    {
        if (_count == _pressing.Length)
            Array.Resize(ref _pressing, _count * 2);
        _pressing[_count++] = new SurfPress(body.From, body.Radius, body.To, linear, angular);
    }
}
