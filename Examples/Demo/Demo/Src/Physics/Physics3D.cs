using System.Numerics;
using Color = System.Drawing.Color;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>Where a body goes back to when "Reset" is pressed.</summary>
/// <param name="place">In the scene.</param>
[Component]
public struct Home3D(Vector3 place)
{
    public Vector3 Place = place;

    public Quaternion Turn = Quaternion.Identity;
}

/// <summary>The crates of the scene: a stack at the start, and what the player drops and rains onto it.</summary>
[Component]
public struct CratePile
{
    /// <summary>How many crates there have been. The colour and the number of the next come from it.</summary>
    public int Spawned;

    internal bool Stacked;
}

/// <summary>A crate.</summary>
[Component]
public struct Crate
{
    /// <summary>The crates count up from 0 in the order they came.</summary>
    public int Number;

    /// <summary>Which of the four colours it has.</summary>
    public int Color;
}

/// <summary>Slides back and forth along X and shoves the crates.</summary>
[Component]
public struct Pusher3D()
{
    /// <summary>How far it goes from the middle, in metres.</summary>
    public float Amplitude = 4.5f;

    internal float Time;
}

/// <summary>A figure of capsules (<see cref="MannequinPart"/>s) that stands until something that moves by itself touches it. Then it falls. "Reset" stands it up again.</summary>
[Component]
public struct Mannequin3D
{
    public bool Fallen;

    /// <summary>How many times it was knocked down.</summary>
    public int Falls { readonly get; internal set; }
}

/// <summary>A part of a <see cref="Mannequin3D"/>: held while that stands, and loose when it falls.</summary>
/// <param name="figure">The entity with the <see cref="Mannequin3D"/>.</param>
[Component]
public struct MannequinPart(Entity figure) : IEntityReferences
{
    public Entity Figure = figure;

    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Figure);
}

/// <summary>The Physics 3D scene: the crates, the pusher, the mannequin and the controls. <see cref="CrateSaves"/> has its save games.</summary>
public static partial class Physics3D
{
    /// <summary>Crates have a layer of their own, so that the pusher, which only minds the floor, walks into them. They collide with everything.</summary>
    public const uint CrateLayer = 1u << 1;

    /// <summary>The parts of the mannequin pass through each other, and hit the rest.</summary>
    public const uint MannequinLayer = 1u << 2;

    private static readonly StringName s_drop = "drop", s_rain = "rain", s_reset = "reset", s_count = "count", s_shapes = "shapes", s_joints = "joints";
    private static readonly Collider3D s_crate = new(new BoxShape3D { Size = new Vector3(0.8f) });
    private static readonly ImpactSounds s_knocks = new(ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Wood, size: 0.8f, fullImpulse: 12f)));
    private static readonly MeshInstance[] s_looks = Looks();

    private static MeshInstance[] Looks()
    {
        var box = new BoxMesh { Size = new Vector3(0.8f) };
        Color[] colors = [Color.FromArgb(232, 93, 63), Color.FromArgb(250, 204, 21), Color.FromArgb(70, 140, 240), Color.FromArgb(52, 211, 153)];
        return Array.ConvertAll(colors, color => Plain(box, color));
    }

    [System(Schedule.FixedUpdate)]
    private static void Push(ref Pusher3D pusher, ref BodyVelocity3D velocity, Res<ScheduleTime> time)
    {
        pusher.Time += time.Value.Delta;
        velocity.Linear = new Vector3(MathF.Cos(pusher.Time * 0.6f) * pusher.Amplitude * 0.6f, velocity.Linear.Y - 9.81f * time.Value.Delta, 0f);
    }

    [System(Schedule.FixedUpdate)]
    private static void Knock(Entity figure, ref Mannequin3D mannequin, EventReader<ContactBegan> contacts, Lookup<MannequinPart> parts, Lookup<Body3D> bodies)
    {
        foreach (ref readonly var it in contacts)
        {
            if (mannequin.Fallen || !parts.TryGet(it.Body, out var part) || part.Figure != figure || parts.Has(it.Other)
                || !bodies.TryGet(it.Other, out var other) || other.Mode != BodyMode.Dynamic)
                continue;
            mannequin.Fallen = true;
            mannequin.Falls++;
        }
    }

    [System(Schedule.FixedUpdate)]
    [After(typeof(Physics3D), nameof(Knock))]
    private static void LetGo(ref Body3D body, in MannequinPart part, Lookup<Mannequin3D> mannequins) =>
        body.Mode = mannequins[part.Figure].Fallen ? BodyMode.Dynamic : BodyMode.Kinematic;

    [System]
    private static void Tell(in CratePile pile, ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (servers.Value.Get<PhysicsServer3D>() is not { } physics)
            return;
        var values = pages.Value[scene.Value["panel"]];
        settings.Value.For(scene.Value).Set(physics, static p => p.DebugDrawEnabled, static (p, on) => p.DebugDrawEnabled = on, values.Get(s_shapes, physics.DebugDrawEnabled));
        settings.Value.For(scene.Value).Set(physics, static p => p.DebugDrawJoints, static (p, on) => p.DebugDrawJoints = on, values.Get(s_joints, physics.DebugDrawJoints));
    }

    /// <summary>The crates and "Reset". It has the world, since a reset touches a good part of it.</summary>
    [System]
    private static void Tend(
        World world, EventReader<ActionInput> input, EventReader<UiAction> actions, Res<SceneView> view, ResMut<PhysicsDirectSpaceState3D> space, Res<SceneEntities> scene, ResMut<UiPages> pages)
    {
        if (PileOf(world) is not { IsNull: false } pile)
            return;
        if (!world.Read<CratePile>(pile).Stacked)
            Stack(world, pile);

        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_rain)
                Rain(world, pile);
            else if (it.Action == s_reset)
                Reset(world, pile);
        }

        foreach (ref readonly var it in input)
        {
            if (!it.Pressed)
                continue;
            if (it.Action == s_rain)
                Rain(world, pile);
            else if (it.Action == s_drop && !it.ByMouse) // a gamepad drops over the middle of the floor
                Drop(world, pile, new Vector3(GameRandom.NextSingle() * 4f - 2f, 6f, GameRandom.NextSingle() * 2f - 1f));
            else if (it.Action == s_drop)
            {
                var (from, direction) = view.Value.RayThrough(it.Position);
                if (space.Value.RayCast(from, from + direction * 200f, out var hit))
                    Drop(world, pile, hit.Position + new Vector3(0f, 4f, 0f));
            }
        }

        pages.Value[scene.Value["panel"]].Set(s_count, world.Query<Crate>().EntityCount);
    }

    /// <summary>The entity with the <see cref="CratePile"/>, or none in another scene.</summary>
    public static Entity PileOf(World world) =>
        world.Resource<SceneEntities>().Find("crates") is { IsNull: false } pile && world.Has<CratePile>(pile) ? pile : Entity.Null;

    /// <summary>Adds a crate in the next colour.</summary>
    /// <param name="pile">The entity with the <see cref="CratePile"/>.</param>
    public static Entity Drop(World world, Entity pile, Vector3 at) =>
        Place(world, pile, new CrateState(at, Quaternion.Identity, Vector3.Zero, world.Read<CratePile>(pile).Spawned % s_looks.Length));

    /// <summary>What a save has of the crates, the oldest first.</summary>
    public static CrateSave Snapshot(World world, Entity pile)
    {
        var crates = new List<(int Number, CrateState State)>();
        foreach (var chunk in world.Query<Crate, LocalTransform, BodyVelocity3D>())
        {
            var kinds = chunk.ReadColumn<Crate>();
            var places = chunk.ReadColumn<LocalTransform>();
            var velocities = chunk.ReadColumn<BodyVelocity3D>();
            for (var i = 0; i < chunk.Count; i++)
                crates.Add((kinds[i].Number, new CrateState(places[i].Translation, places[i].Rotation, velocities[i].Linear, kinds[i].Color)));
        }

        crates.Sort(static (a, b) => a.Number.CompareTo(b.Number));
        return new CrateSave(crates.ConvertAll(static it => it.State), world.Read<CratePile>(pile).Spawned);
    }

    /// <summary>Has the crates of a save in place of those that are there.</summary>
    public static void Restore(World world, Entity pile, CrateSave save)
    {
        world.Despawn(world.Query<Crate>());
        world.Get<CratePile>(pile).Spawned = 0;
        foreach (var crate in save.Crates)
            Place(world, pile, crate);
        ref var spawned = ref world.Get<CratePile>(pile).Spawned;
        spawned = Math.Max(spawned, save.Spawned);
    }

    private static Entity Place(World world, Entity pile, CrateState state)
    {
        var kind = new Crate { Number = world.Get<CratePile>(pile).Spawned++, Color = Math.Clamp(state.Color, 0, s_looks.Length - 1) };
        var crate = world.Spawn(
            new LocalTransform(state.Position, state.Rotation), new Body3D(2f) { Layer = CrateLayer, Mask = CollisionLayers.All, ReportsContacts = true }, s_crate, new BodyVelocity3D(state.Velocity), s_looks[kind.Color]);
        world.Add(crate, kind);
        world.Add(crate, s_knocks);
        world.Add<WithScene>(crate); // not attached to the scene, or it would not fall
        return crate;
    }

    private static void Stack(World world, Entity pile)
    {
        world.Get<CratePile>(pile).Stacked = true;
        for (var layer = 0; layer < 5; layer++)
        {
            for (var i = 0; i < 5 - layer; i++)
                Drop(world, pile, new Vector3(-1.8f + i * 0.85f + layer * 0.42f, 0.4f + layer * 0.82f, 0f));
        }
    }

    private static void Rain(World world, Entity pile)
    {
        for (var i = 0; i < 10; i++)
            Drop(world, pile, new Vector3(GameRandom.NextSingle() * 6f - 3f, 8 + i, GameRandom.NextSingle() * 4f - 2f));
    }

    /// <summary>Has the stack as at the start, stands the mannequin up and hangs the sign up again.</summary>
    private static void Reset(World world, Entity pile)
    {
        world.Despawn(world.Query<Crate>());
        Stack(world, pile);
        foreach (var chunk in world.Query<Home3D, LocalTransform, BodyVelocity3D>())
        {
            var homes = chunk.ReadColumn<Home3D>();
            var places = chunk.Column<LocalTransform>();
            var velocities = chunk.Column<BodyVelocity3D>();
            for (var i = 0; i < chunk.Count; i++)
            {
                places[i] = new LocalTransform(homes[i].Place, homes[i].Turn);
                (velocities[i].Linear, velocities[i].Angular) = (Vector3.Zero, Vector3.Zero);
            }
        }

        foreach (var chunk in world.Query<Mannequin3D>())
        {
            foreach (ref var mannequin in chunk.Column<Mannequin3D>())
                mannequin.Fallen = false;
        }

        foreach (var chunk in world.Query<BodyJoint3D>())
        {
            foreach (ref var joint in chunk.Column<BodyJoint3D>())
                joint.Broken = false;
        }
    }
}
