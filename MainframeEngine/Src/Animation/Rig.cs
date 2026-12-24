namespace MainframeEngine;

/// <summary>
/// The bones of a model, shared by every entity with a <see cref="Ecs.Skeleton"/> of it: names, parents and rests. How they stand is each entity's own.
/// </summary>
[EditorIcon("bone")]
public sealed class Rig : Resource
{
    /// <summary>The bone names (unique; bone tracks and skins find bones by name).</summary>
    [Export]
    public string[] BoneNames
    {
        get;
        set
        {
            field = value ?? [];
            Version++;
        }
    } = [];

    /// <summary>Each bone's parent index, −1 for a root. A parent comes before its children.</summary>
    [Export]
    public int[] BoneParents
    {
        get;
        set
        {
            field = value ?? [];
            Version++;
        }
    } = [];

    /// <summary>Each bone's rest (bind) transform relative to its parent bone (or the skeleton for roots).</summary>
    [Export]
    public Transform3D[] BoneRests
    {
        get;
        set
        {
            field = value ?? [];
            Version++;
        }
    } = [];

    /// <summary>Bumped when the bones change.</summary>
    public int Version { get; private set; }

    /// <summary>A pose of these bones at their rests that belongs to no entity: for tools that bake, check or read clips (docs/animation/animation.md).</summary>
    public SkeletonPose CreatePose()
    {
        var pose = new SkeletonPose();
        Apply(pose);
        return pose;
    }

    /// <summary>Gives <paramref name="pose"/> these bones, at their rests. What does not fit is put right and logged once.</summary>
    internal void Apply(SkeletonPose pose)
    {
        var count = BoneNames.Length;
        if (BoneParents.Length != count || BoneRests.Length != count)
        {
            Log.Error($"[Rig] '{ResourceName}': {count} names, {BoneParents.Length} parents and {BoneRests.Length} rests; every bone needs one of each. It has no bones now.");
            (BoneNames, BoneParents, BoneRests) = ([], [], []);
        }

        for (var i = 0; i < BoneParents.Length; i++)
        {
            if (BoneParents[i] < i && BoneParents[i] >= -1)
                continue;
            Log.Error($"[Rig] '{ResourceName}': bone {i} ('{BoneNames[i]}') has parent {BoneParents[i]}; parents must come before their children. It is a root now.");
            BoneParents[i] = -1;
        }

        pose.SetBones(BoneNames, BoneParents, BoneRests);
    }
}
