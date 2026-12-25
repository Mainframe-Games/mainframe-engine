namespace MainframeEngine.Ecs;

/// <summary>
/// Has three bones of a <see cref="Skeleton"/> (hip, knee and ankle; shoulder, elbow and wrist) reach for an entity after its clips and systems: what
/// <see cref="TwoBoneIk3D"/> is for a node (docs/animation/entities.md#ik). Give each limb an entity with one of these. Without a <see cref="Target"/> that
/// entity is itself the goal: place it where the foot or hand should be.
/// </summary>
/// <param name="skeleton">The entity with the <see cref="Ecs.Skeleton"/>.</param>
/// <param name="root">The first bone.</param>
/// <param name="middle">The bone that bends, below it.</param>
/// <param name="end">The bone that gets to the goal, below that.</param>
[Component]
public struct BoneIk(Entity skeleton, StringName root, StringName middle, StringName end) : IEntityReferences
{
    /// <summary>The entity with the <see cref="Ecs.Skeleton"/>; its own entity when it is null.</summary>
    public Entity Skeleton = skeleton;

    /// <summary>The first bone: a hip, a shoulder.</summary>
    public StringName RootBone = root;

    /// <summary>The bone that bends: a knee, an elbow.</summary>
    public StringName MiddleBone = middle;

    /// <summary>The bone that gets to the goal: an ankle, a wrist.</summary>
    public StringName EndBone = end;

    /// <summary>What the end reaches for; its own entity when it is null.</summary>
    public Entity Target;

    /// <summary>What the middle bends towards; null keeps the bend of the pose.</summary>
    public Entity Pole;

    /// <summary>From 0, the pose as it was, to 1, the end at the goal.</summary>
    public float Influence = 1f;

    /// <summary>The end is turned as the goal is, too: a foot that stays flat.</summary>
    public bool TurnsEnd;

    /// <summary>No bones yet.</summary>
    public BoneIk()
        : this(default, default, default, default)
    {
    }

    /// <summary>How far the end was from the goal in the last frame, in metres of the skeleton.</summary>
    public float Distance { readonly get; internal set; }

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor)
    {
        visitor.Visit(ref Skeleton);
        visitor.Visit(ref Target);
        visitor.Visit(ref Pole);
    }

    internal int Slot;
}
