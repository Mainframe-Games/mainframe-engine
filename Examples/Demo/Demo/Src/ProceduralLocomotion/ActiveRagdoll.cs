using MainframeEngine;

namespace Demo;

/// <summary>
/// Gives its character an active ragdoll when it enters the tree: hits move the upper body, a big shove knocks the
/// character down. Built at run time, not saved with the scene: <see cref="PhysicalBoneSimulator3D.Build"/> derives its
/// bodies with trigonometry, whose last digit differs between arm64 and x64, so a saved copy would not match the builder
/// on every machine.
/// </summary>
public sealed class ActiveRagdoll : Node
{
    [Export]
    public NodePath Skeleton { get; set; } = "../Model/Armature";

    [Export]
    public NodePath Locomotion { get; set; } = "../Locomotion";

    protected override void OnReady()
    {
        if (Tree is { EditMode: true })
            return;
        CallDeferred(Build); // the skeleton is ready, and not mid-way through entering the tree
    }

    private void Build()
    {
        if (GetNodeOrNull<Skeleton3D>(Skeleton) is not { } skeleton || GetNodeOrNull<ProceduralLocomotion3D>(Locomotion) is not { } legs)
            return;
        var simulator = PhysicalBoneSimulator3D.Build(skeleton);
        simulator.DriveStrength = 1f;
        simulator.HoldStrength = 1f;
        // Its bodies collide with the ground (layer 1) only; the character's capsule is on layer 3, so neither pushes the other.
        foreach (var child in simulator.Children)
            if (child is PhysicalBone3D bone)
            {
                bone.CollisionLayer = CollisionLayers.Layer(2);
                bone.CollisionMask = CollisionLayers.Layer(1);
                if (bone.BoneName.EndsWith("Spine2", StringComparison.Ordinal))
                    bone.HoldStrength = 0.5f; // the chest held to its world pose too, or the drives sag under gravity
            }

        skeleton.AddChild(simulator);
        legs.Simulator = legs.GetPathTo(simulator);
    }
}
