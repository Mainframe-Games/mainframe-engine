using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>A capsule that walks to its spot at the target, wherever its <see cref="PathAgent3D"/> leads, and stands there. They are on layer 2 and collide with layer 1.</summary>
[Component]
public struct Chaser3D()
{
    /// <summary>In metres per second.</summary>
    public float Speed = 3.5f;

    /// <summary>Where it stands at the target, so that they do not pile up.</summary>
    public Vector3 Spot;
}

/// <summary>Where the capsules go. A click on the level moves it.</summary>
[Component]
public struct ChaseTarget3D
{
    /// <summary>It lies on what was clicked, for ground on several levels; otherwise on the floor.</summary>
    public bool KeepsHeight;
}

/// <summary>The Navigation 3D and Navigation Mesh 3D scenes: the capsules, the click and the controls.</summary>
public static partial class Chase3D
{
    /// <summary>The target is a disc: this far above the place itself.</summary>
    public const float DiscHeight = 0.05f;

    /// <summary>From the middle of a capsule to its feet.</summary>
    public const float HalfHeight = 0.7f;

    private static readonly StringName s_click = "click", s_debug = "debug", s_arrived = "arrived", s_total = "total";
    private static readonly string[] s_chasers = [.. Enumerable.Range(0, 8).Select(static i => $"chaser{i}")];

    [System(Schedule.FixedUpdate)]
    private static void Aim(ref PathAgent3D agent, in Chaser3D chaser, Res<SceneEntities> scene, Lookup<LocalTransform> places) =>
        agent.Target = places[scene.Value["target"]].Translation + chaser.Spot - new Vector3(0f, DiscHeight, 0f);

    [System(Schedule.FixedUpdate)]
    private static void Walk(in LocalTransform place, ref BodyVelocity3D velocity, in Character3D character, in Chaser3D chaser, in PathAgent3D agent, Res<ScheduleTime> time)
    {
        var fall = velocity.Linear.Y - 9.8f * time.Value.Delta;
        var way = agent.State == PathAgentState.Following ? (agent.Next - place.Translation) with { Y = 0f } : Vector3.Zero;
        velocity.Linear = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) * chaser.Speed : Vector3.Zero;
        velocity.Linear.Y = character.OnFloor ? MathF.Max(fall, -1f) : fall;
    }

    [System]
    private static void MoveTarget(ref LocalTransform place, in ChaseTarget3D target, EventReader<ActionInput> input, Res<SceneView> view, ResMut<PhysicsDirectSpaceState3D> space)
    {
        foreach (ref readonly var it in input)
        {
            if (it.Action != s_click || !it.Pressed)
                continue;
            var (from, direction) = view.Value.RayThrough(it.Position);
            if (space.Value.RayCast(from, from + direction * 200f, out var hit))
                place.Translation = new Vector3(hit.Position.X, (target.KeepsHeight ? hit.Position.Y : 0f) + DiscHeight, hit.Position.Z);
        }
    }

    [System]
    [With(typeof(ChaseTarget3D))]
    private static void Tell(ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene, Lookup<PathAgent3D> agents)
    {
        var values = pages.Value[scene.Value["panel"]];
        if (servers.Value.Get<NavigationServer3D>() is { } navigation)
            settings.Value.For(scene.Value).Set(navigation, static n => n.DebugDrawEnabled, static (n, on) => n.DebugDrawEnabled = on, values.Get(s_debug, true));

        int total = 0, arrived = 0;
        foreach (var id in s_chasers)
        {
            if (scene.Value.Find(id) is not { IsNull: false } chaser)
                break;
            total++;
            arrived += agents[chaser].State == PathAgentState.Arrived ? 1 : 0;
        }

        values.Set(s_total, total);
        values.Set(s_arrived, arrived);
    }

    /// <summary>Spawns the capsules of a scene and the target they go to: the first on it, the others on a ring around it.</summary>
    /// <param name="target">On the ground.</param>
    /// <param name="start">Where the capsule of a number stands first.</param>
    internal static void SpawnChasers(World world, Dictionary<string, Entity> ids, Vector3 target, bool keepsHeight, float disc, int count, Func<int, Vector3> start, float ring, float arrives)
    {
        ids["target"] = world.Spawn(
            new LocalTransform(target + new Vector3(0f, DiscHeight, 0f)),
            Shown(new CylinderMesh { TopRadius = disc, BottomRadius = disc, Height = 0.1f }, new StandardMaterial3D { AlbedoColor = Color.FromArgb(255, 115, 217) }),
            new ChaseTarget3D { KeepsHeight = keepsHeight });
        for (var i = 0; i < count; i++)
        {
            var hue = Chase2D.ColorFor(i / (float)count);
            var angle = (i - 1) * MathF.Tau / (count - 1);
            var chaser = ids[s_chasers[i]] = world.Spawn(
                new LocalTransform(start(i)),
                new Body3D(BodyMode.Kinematic) { Layer = 2, Mask = 1 },
                new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 2f * HalfHeight }),
                new Character3D());
            world.Add(chaser, new BodyVelocity3D());
            world.Add(chaser, new PathAgent3D(target) { HeightOffset = HalfHeight, PathDesiredDistance = 0.4f, TargetDesiredDistance = arrives, TargetRepathDistance = 0.1f });
            world.Add(chaser, new Chaser3D { Spot = i == 0 ? Vector3.Zero : Rounded(new Vector3(MathF.Cos(angle), 0f, MathF.Sin(angle)) * ring) });
            world.Add(chaser, Shown(new CapsuleMesh { Radius = 0.3f, Height = 2f * HalfHeight }, new StandardMaterial3D
            {
                AlbedoColor = Color.FromArgb((int)(hue.X * 255), (int)(hue.Y * 255), (int)(hue.Z * 255)),
                Roughness = 0.5f,
            }));
        }
    }

    /// <summary>A box to walk on or round.</summary>
    internal static Entity Box(World world, LocalTransform place, Vector3 size, Color color, float roughness)
    {
        var box = world.Spawn(place, new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }));
        world.Add(box, Shown(new BoxMesh { Size = size }, new StandardMaterial3D { AlbedoColor = color, Roughness = roughness }));
        return box;
    }

    /// <summary>What both scenes are seen by: the camera, looking down at <paramref name="tilt"/> degrees, and the sun.</summary>
    internal static void SpawnView(World world, Dictionary<string, Entity> ids, Vector3 camera, float tilt)
    {
        ids["camera"] = world.Spawn(new LocalTransform(camera, Turn(tilt, 0f)), new CameraView());
        ids["sun"] = world.Spawn(new LocalTransform(Vector3.Zero, Turn(-60f, -35f)), new DirectionalLightSource { Energy = 1.2f });
    }
}
