namespace MainframeEngine.Ecs;

/// <summary>
/// Gives an entity bones: what <see cref="Skeleton3D"/> is for a node (docs/animation/entities.md). They are in the space of its
/// <see cref="LocalTransform"/>. <see cref="Skeletons.PoseOf"/> has how they stand; <see cref="Skinned"/> meshes and
/// <see cref="BoneAttachment"/>s follow them.
/// </summary>
/// <param name="rig">The bones, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct Skeleton(ResourceHandle<Rig> rig)
{
    /// <summary>The bones.</summary>
    public ResourceHandle<Rig> Rig = rig;

    /// <summary>Its pose in <see cref="Skeletons"/>. A copy of the component does not share it.</summary>
    internal int Slot;

    /// <summary>No bones yet.</summary>
    public Skeleton()
        : this(default)
    {
    }
}

/// <summary>
/// Has the <see cref="MeshInstance"/> of an entity deform with a skeleton, when its mesh has skinning weights. An entity with this is drawn on its own,
/// not batched with others that look alike.
/// </summary>
/// <param name="skeleton">The entity with the <see cref="Skeleton"/>. The mesh stays at its bind pose while that has none.</param>
/// <param name="skin">Maps the joints of the mesh to bones; <c>default</c>: joint <c>i</c> is bone <c>i</c>, bound at its rest.</param>
[Component]
public struct Skinned(Entity skeleton, ResourceHandle<Skin> skin = default) : IEntityReferences
{
    /// <summary>The entity with the <see cref="Ecs.Skeleton"/>.</summary>
    public Entity Skeleton = skeleton;

    /// <summary>Maps the joints of the mesh to bones.</summary>
    public ResourceHandle<Skin> Skin = skin;

    /// <summary>No skeleton yet.</summary>
    public Skinned()
        : this(default)
    {
    }

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Skeleton);
}

/// <summary>
/// Keeps an entity on a bone of its <see cref="Parent"/>, which has a <see cref="Skeleton"/>: a tool in a hand, a hat. What <see cref="BoneAttachment3D"/> is
/// for a node. Its <see cref="LocalTransform"/> is written every frame; give it children to have them stand off the bone.
/// </summary>
/// <param name="bone">The name of the bone.</param>
[Component]
public struct BoneAttachment(StringName bone)
{
    /// <summary>The name of the bone. Where the skeleton has none of this name, the entity stays where it is.</summary>
    public StringName Bone = bone;

    /// <summary>No bone yet.</summary>
    public BoneAttachment()
        : this(default)
    {
    }

    // The bone as last looked up, and what for.
    internal StringName Found;
    internal int Index;
    internal int Slot;
    internal int BonesVersion;
}
