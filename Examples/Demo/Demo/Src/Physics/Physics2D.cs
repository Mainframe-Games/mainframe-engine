using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>Where a body goes back to when "Reset" is pressed.</summary>
/// <param name="place">In the scene.</param>
/// <param name="turn">In radians.</param>
[Component]
public struct Home2D(Vector2 place, float turn = 0f)
{
    public Vector2 Place = place;

    public float Turn = turn;
}

/// <summary>Rains circles and boxes into the funnel, one a frame. "Reset" starts it again.</summary>
/// <param name="bodies">How many.</param>
[Component]
public struct Rain2D(int bodies)
{
    public int Bodies = bodies;

    /// <summary>How many of them have come.</summary>
    public int Fallen { readonly get; internal set; }

    /// <summary>How many bodies there have been, those of clicks too: circles and boxes take turns, and so do the colours.</summary>
    internal int Spawned;
}

/// <summary>A body that rained or was clicked into the scene.</summary>
[Component]
public struct Dropped2D;

/// <summary>The body of a car, which drives back and forth along the ground with the motors of its <see cref="LeftWheel"/> and <see cref="RightWheel"/>.</summary>
/// <param name="leftWheel">The joint of the wheel.</param>
/// <param name="rightWheel">The joint of the other.</param>
[Component]
public struct Car2D(Entity leftWheel, Entity rightWheel) : IEntityReferences
{
    /// <summary>How fast the motors turn, in radians per second.</summary>
    public const float WheelSpeed = 8f;

    public Entity LeftWheel = leftWheel;

    public Entity RightWheel = rightWheel;

    /// <summary>Where it turns back, in pixels along X.</summary>
    public Vector2 Range = new(-450, 60);

    internal int End; // where it turned back last: 1 on the right, −1 on the left

    /// <summary>How many times it turned back.</summary>
    public int Turns { readonly get; internal set; }

    public Car2D()
        : this(default, default)
    {
    }

    public void VisitEntities(EntityVisitor visitor)
    {
        visitor.Visit(ref LeftWheel);
        visitor.Visit(ref RightWheel);
    }
}

/// <summary>
/// Beside a joint that pulls (<see cref="JointKind2D.Pull"/>): moves the place it pulls to up and down. The drag of the joint moves the platform at the speed of that place, and its
/// spring keeps it there.
/// </summary>
[Component]
public struct Lift2D()
{
    /// <summary>How far up it goes, in pixels.</summary>
    public float Travel = 220f;

    /// <summary>Seconds up and down.</summary>
    public float Period = 5f;

    internal float Time;
}

/// <summary>The Physics 2D scene: the rain, the car, the lift and the controls.</summary>
public static partial class Physics2D
{
    private const float Radius = 16f, Side = 30f;

    private static readonly StringName s_click = "click", s_reset = "reset", s_count = "count", s_shapes = "shapes", s_joints = "joints";
    private static readonly Collider2D s_circle = new(new CircleShape2D { Radius = Radius }), s_box = new(new RectangleShape2D { Size = new Vector2(Side) });
    private static readonly Drawing[] s_circles, s_boxes;

    static Physics2D()
    {
        var outline = new Vector4(0, 0, 0, 0.35f);
        Vector4[] colors = [new(0.91f, 0.36f, 0.25f, 1), new(0.98f, 0.8f, 0.08f, 1), new(0.27f, 0.55f, 0.94f, 1), new(0.2f, 0.83f, 0.6f, 1)];
        s_circles = Array.ConvertAll(colors, color => Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = Radius, Color = color, Outline = outline, OutlineWidth = 2f }));
        s_boxes = Array.ConvertAll(
            colors, color => Drawn(new DemoShape { Size = new Vector2(Side), Color = color, ColorBottom = color * new Vector4(0.7f, 0.7f, 0.7f, 1), Outline = outline, OutlineWidth = 2f }));
    }

    /// <summary>The motors turn the other way once at each end.</summary>
    [System(Schedule.FixedUpdate)]
    private static void Drive(ref Car2D car, in LocalTransform2D place, in BodyVelocity2D velocity, LookupMut<BodyJoint2D> joints)
    {
        var end = place.Translation.X > car.Range.Y && velocity.Linear.X > 0f ? 1 : place.Translation.X < car.Range.X && velocity.Linear.X < 0f ? -1 : 0;
        if (end == 0 || end == car.End)
            return;
        car.End = end;
        car.Turns++;
        joints[car.LeftWheel].Axis.MotorSpeed *= -1f;
        joints[car.RightWheel].Axis.MotorSpeed *= -1f;
    }

    /// <summary>Up and back down from rest at the bottom, easing in and out (Y is down).</summary>
    [System(Schedule.FixedUpdate)]
    private static void Lift(ref Lift2D lift, ref JointPull2D pull, Res<ScheduleTime> time)
    {
        lift.Time += (float)time.Value.Delta;
        var phase = lift.Time * MathF.Tau / lift.Period;
        pull.Offset = new Vector2(0f, -lift.Travel * 0.5f * (1f - MathF.Cos(phase)));
        pull.Velocity = new Vector2(0f, -lift.Travel * 0.5f * MathF.Tau / lift.Period * MathF.Sin(phase));
    }

    [System]
    private static void Tell(in Rain2D rain, ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (servers.Value.Get<PhysicsServer2D>() is not { } physics)
            return;
        var values = pages.Value[scene.Value["panel"]];
        settings.Value.For(scene.Value).Set(physics, static p => p.DebugDrawEnabled, static (p, on) => p.DebugDrawEnabled = on, values.Get(s_shapes, physics.DebugDrawEnabled));
        settings.Value.For(scene.Value).Set(physics, static p => p.DebugDrawJoints, static (p, on) => p.DebugDrawJoints = on, values.Get(s_joints, physics.DebugDrawJoints));
    }

    /// <summary>The rain, the clicks and "Reset". It has the world, since a reset touches a good part of it.</summary>
    [System]
    private static void Tend(World world, EventReader<ActionInput> input, EventReader<UiAction> actions, Res<CanvasView> view, Res<SceneEntities> scene, ResMut<UiPages> pages)
    {
        if (scene.Value.Find("rain") is not { IsNull: false } cloud || !world.Has<Rain2D>(cloud))
            return;
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_reset)
                Reset(world, cloud);
        }

        var rain = world.Read<Rain2D>(cloud);
        if (rain.Fallen < rain.Bodies)
        {
            world.Get<Rain2D>(cloud).Fallen++;
            Drop(world, cloud, new Vector2(GameRandom.NextSingle() * 500f - 250f, -420f));
        }

        foreach (ref readonly var it in input)
        {
            if (it.Action == s_click && it.Pressed)
                Drop(world, cloud, view.Value.ToCanvas(it.Position));
        }

        pages.Value[scene.Value["panel"]].Set(s_count, world.Query<Dropped2D>().EntityCount);
    }

    /// <summary>Adds a circle or a box, whichever is next.</summary>
    /// <param name="cloud">The entity with the <see cref="Rain2D"/>.</param>
    public static Entity Drop(World world, Entity cloud, Vector2 at)
    {
        var number = world.Get<Rain2D>(cloud).Spawned++;
        var round = number % 2 == 0;
        var body = world.Spawn(new LocalTransform2D(at), new Body2D(), round ? s_circle : s_box, new BodyVelocity2D(), (round ? s_circles : s_boxes)[number % s_circles.Length]);
        world.Add(body, new DrawOrder(Physics2DScene.InFront));
        world.Add<Dropped2D>(body);
        world.Add<WithScene>(body); // not attached to the scene, or it would not fall
        return body;
    }

    /// <summary>Takes the bodies away and has them rain again, puts the bridge, the platform and its crates where they were, and mends what broke.</summary>
    private static void Reset(World world, Entity cloud)
    {
        world.Despawn(world.Query<Dropped2D>());
        world.Get<Rain2D>(cloud).Fallen = 0;
        foreach (var chunk in world.Query<Home2D, LocalTransform2D, BodyVelocity2D>())
        {
            var homes = chunk.ReadColumn<Home2D>();
            var places = chunk.Column<LocalTransform2D>();
            var velocities = chunk.Column<BodyVelocity2D>();
            for (var i = 0; i < chunk.Count; i++)
            {
                (places[i].Translation, places[i].Rotation) = (homes[i].Place, homes[i].Turn);
                (velocities[i].Linear, velocities[i].Angular) = (Vector2.Zero, 0f);
            }
        }

        foreach (var chunk in world.Query<BodyJoint2D>())
        {
            foreach (ref var joint in chunk.Column<BodyJoint2D>())
                joint.Broken = false;
        }

        foreach (var chunk in world.Query<Lift2D>())
        {
            foreach (ref var lift in chunk.Column<Lift2D>())
                lift.Time = 0f;
        }
    }
}
