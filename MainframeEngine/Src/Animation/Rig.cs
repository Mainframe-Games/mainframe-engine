namespace MainframeEngine;

/// <summary>
/// The bones of a model, shared by every entity with a <see cref="Ecs.Skeleton"/> of it: names, parents and rests, as a <see cref="Skeleton3D"/>
/// has them. How they stand is each entity's own.
/// </summary>
[EditorIcon("bone")]
public sealed class Rig : Resource
{
    /// <inheritdoc cref="Skeleton3D.BoneNames"/>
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

    /// <inheritdoc cref="Skeleton3D.BoneParents"/>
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

    /// <inheritdoc cref="Skeleton3D.BoneRests"/>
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

    /// <summary>The bones of <paramref name="skeleton"/>.</summary>
    /// <param name="skeleton">The node.</param>
    public static Rig From(Skeleton3D skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        return new Rig { BoneNames = [.. skeleton.BoneNames], BoneParents = [.. skeleton.BoneParents], BoneRests = [.. skeleton.BoneRests] };
    }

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
