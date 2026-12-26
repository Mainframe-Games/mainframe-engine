using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>On a <see cref="Skeleton"/> that gets a <see cref="Ragdoll"/>.</summary>
[Component]
public struct Topples()
{
    /// <summary>How strongly the falling bones go on with their clips, to start with: 1 staggers when it is hit, 0 is limp.</summary>
    public float Strength = 1f;

    /// <summary>A bone that is held in its place as the pelvis is, or none.</summary>
    public StringName Held;

    /// <summary>The layers of its bodies. A character's own capsule is on layer 3, so neither pushes the other.</summary>
    public uint Layer = CollisionLayers.Layer(2);

    /// <summary>What they touch: the ground is on layer 1.</summary>
    public uint Mask = CollisionLayers.Layer(1);

    /// <summary>Whether what they touch is told (<see cref="ContactBegan"/>).</summary>
    public bool ReportsContacts;
}

/// <summary>
/// Makes the ragdolls of the scenes. They are not saved with a scene: the bodies come from trigonometry, whose last digit differs between arm64 and x64, so a saved copy
/// would not match on every machine what the scene's builder makes.
/// </summary>
public static partial class RagdollSystems
{
    public static void AddTo(SceneTree tree) => AddSystems(tree.Schedules);

    [System]
    [Without(typeof(Ragdoll))]
    private static void GiveRagdoll(Entity entity, in Skeleton skeleton, in Topples topples, Commands commands)
    {
        if (skeleton.Rig.Value is not { } rig)
            return;
        commands.Add(entity, new Ragdoll { DriveStrength = topples.Strength, HoldStrength = topples.Strength });
        foreach (var body in Ragdoll.BodiesOf(rig, entity))
        {
            var bone = !topples.Held.IsEmpty && body.Bone.Bone == topples.Held ? body.Bone with { HoldStrength = 1f } : body.Bone;
            var made = commands.Spawn(body.Place, new Body3D(BodyMode.Kinematic) { Layer = topples.Layer, Mask = topples.Mask, ReportsContacts = topples.ReportsContacts }, body.Shape, bone);
            commands.Add(made, new BodyVelocity3D());
        }
    }
}
