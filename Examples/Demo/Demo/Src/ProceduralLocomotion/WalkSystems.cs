using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Points to walk to one after the other, and then again from the first.</summary>
public sealed class Loop : Resource
{
    /// <summary>In metres.</summary>
    [Export]
    public Vector3[] Points { get; set; } = [];
}

/// <summary>Sends its <see cref="Walker"/> around a <see cref="Demo.Loop"/>.</summary>
[Component]
public struct Patrol()
{
    public ResourceHandle<Loop> Loop;

    /// <summary>The number of the point it goes to next.</summary>
    public int Next;

    /// <summary>Seconds to stand at each point.</summary>
    public float Pause;

    /// <summary>On every other leg of the loop the arms are the <see cref="Animator"/>'s.</summary>
    public bool Waves;

    /// <summary>How many points it has reached.</summary>
    public int Reached { readonly get; internal set; }

    internal bool Goes;
    internal float Wait;
}

/// <summary>On a <see cref="Walker"/> whose head turns to the camera.</summary>
[Component]
public struct LooksAtCamera;

/// <summary>On a <see cref="Skeleton"/> that gets a <see cref="Ragdoll"/>, so that hits move the upper body and a big shove knocks the character down.</summary>
[Component]
public struct Topples;

/// <summary>The Procedural Walk scene: where its characters go, what makes them fall, and the click that shoves them.</summary>
public static partial class WalkSystems
{
    /// <summary>In N·s. It staggers a healthy walker and knocks a limping one down.</summary>
    public const float Shove = 150f;

    private static readonly StringName s_shove = "shove";

    public static void AddTo(SceneTree tree) => AddSystems(tree.Schedules);

    [System]
    private static void GoRound(ref Walker walker, ref Patrol patrol, Res<ScheduleTime> time)
    {
        if (walker.GoesToTarget || patrol.Loop.Value is not { Points.Length: > 0 } loop)
            return;
        if (patrol.Goes) // and is there
        {
            patrol.Goes = false;
            patrol.Reached++;
            patrol.Next++;
            patrol.Wait = patrol.Pause;
        }

        patrol.Wait -= time.Value.Delta;
        if (patrol.Wait > 0f)
            return;
        walker.GoTo(loop.Points[patrol.Next % loop.Points.Length]);
        patrol.Goes = true;
        if (patrol.Waves)
            walker.Parts = patrol.Reached % 2 == 0 ? LocomotionParts.All & ~LocomotionParts.Arms : LocomotionParts.All;
    }

    [System(Schedule.FixedUpdate)]
    [With(typeof(Patrol))]
    private static void Fall(ref BodyVelocity3D velocity, Res<ScheduleTime> time) => velocity.Linear.Y -= 9.81f * time.Value.Delta;

    [System]
    [With(typeof(LooksAtCamera))]
    private static void Look(ref Walker walker, Res<SceneView> view) =>
        (walker.LooksAt, walker.LookWeight) = (view.Value.Position, view.Value.HasCamera ? 1f : 0f);

    /// <summary>
    /// Built here, not saved with the scene: the bodies come from trigonometry, whose last digit differs between arm64 and x64, so a saved copy would not match on every
    /// machine what the scene's builder makes.
    /// </summary>
    [System]
    [With(typeof(Topples))]
    [Without(typeof(Ragdoll))]
    private static void GiveRagdoll(Entity entity, in Skeleton skeleton, Commands commands)
    {
        if (skeleton.Rig.Value is not { } rig)
            return;
        commands.Add(entity, new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
        foreach (var body in Ragdoll.BodiesOf(rig, entity))
        {
            // The chest is held too, or the drives sag under gravity.
            var bone = body.Bone.Bone.Value.EndsWith("Spine2", StringComparison.Ordinal) ? body.Bone with { HoldStrength = 0.5f } : body.Bone;
            // They touch the ground (layer 1). The capsule of the character is on layer 3, so neither pushes the other.
            var made = commands.Spawn(body.Place, new Body3D(BodyMode.Kinematic) { Layer = CollisionLayers.Layer(2), Mask = CollisionLayers.Layer(1) }, body.Shape, bone);
            commands.Add(made, new BodyVelocity3D());
        }
    }

    /// <summary>
    /// Shoves the character that a click lands on, away from the camera. On the chest it staggers or, shoved hard enough, falls and gets up; a leg is hurt, and hurt enough the
    /// character limps on it.
    /// </summary>
    [System]
    private static void ShoveClicked(EventReader<ActionInput> input, Res<SceneView> view, ResMut<PhysicsDirectSpaceState3D> space, ResMut<Walkers> walkers)
    {
        foreach (ref readonly var it in input)
        {
            if (it.Action != s_shove || !it.Pressed)
                continue;
            var (from, direction) = view.Value.RayThrough(it.Position);
            var push = direction with { Y = 0f };
            if (push.LengthSquared() > 1e-6f && space.Value.RayCast(from, from + direction * 200f, out var hit))
                walkers.Value.ApplyImpulse(hit.Entity, Vector3.Normalize(push) * Shove, hit.Position);
        }
    }
}
