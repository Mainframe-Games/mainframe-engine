using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Makes this entity a joint of a <see cref="Walker"/> without a skeleton: a robot of separate parts (docs/animation/entities.md#robots). The walker turns the
/// entity by its <see cref="LocalTransform"/>, and moves the hips. How the joints stand when the walker begins is their rest. Entities between two joints stay the game's.
/// </summary>
/// <param name="walker">The entity with the <see cref="Ecs.Walker"/>.</param>
/// <param name="bone">Which joint it is.</param>
[Component]
public struct WalkerJoint(Entity walker, HumanoidBone bone) : IEntityReferences
{
    /// <summary>The entity with the <see cref="Ecs.Walker"/>.</summary>
    public Entity Walker = walker;

    /// <summary>
    /// Which joint it is. The hips and both upper and lower legs are needed; a leg without a foot ends at <see cref="WalkerSettings.LegEnd"/>.
    /// </summary>
    public HumanoidBone Bone = bone;

    /// <summary>The hips of no walker yet.</summary>
    public WalkerJoint()
        : this(default, HumanoidBone.Hips)
    {
    }

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Walker);
}

/// <summary>
/// The <see cref="WalkerJoint"/>s of one walker as the bones of a skeleton, with the entities between them, and an end for a leg without a foot. The
/// transforms are copied into the pose before the walker works and out of it after.
/// </summary>
internal sealed class EntityJoints
{
    private readonly (Entity Entity, HumanoidBone Bone)[] _joints;
    private readonly Entity[] _entities; // of the bones; the ends have none
    private readonly bool[] _written;

    private EntityJoints((Entity, HumanoidBone)[] joints, Entity[] entities, bool[] written, SkeletonPose pose, HumanoidMap map)
    {
        (_joints, _entities, _written) = (joints, entities, written);
        (Pose, Map) = (pose, map);
    }

    public SkeletonPose Pose { get; }

    public HumanoidMap Map { get; }

    /// <summary>The bones that are entities.</summary>
    public int Count => _entities.Length;

    /// <summary>Whether these are the joints it was made of.</summary>
    public bool IsOf(List<(Entity Entity, HumanoidBone Bone)> joints) => _joints.AsSpan().SequenceEqual(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(joints));

    /// <summary>Null when they do not make a walker, for the reason in <paramref name="problem"/>.</summary>
    public static EntityJoints? Of(World world, Entity root, List<(Entity Entity, HumanoidBone Bone)> joints, Vector3 legEnd, out string? problem)
    {
        var bones = new Dictionary<Entity, HumanoidBone>();
        foreach (var (entity, bone) in joints)
            bones[entity] = bone;

        // Each joint and what is between it and the root, parents first.
        var entities = new List<Entity>();
        var parents = new List<int>();
        foreach (var (entity, bone) in joints)
        {
            var chain = new Stack<Entity>();
            var at = entity;
            while (at != root && !entities.Contains(at))
            {
                chain.Push(at);
                if (!world.TryGet<Parent>(at, out var parent) || parent.Value.IsNull || !world.Has<LocalTransform>(parent.Value))
                {
                    problem = $"its {bone} is not under it";
                    return null;
                }

                at = parent.Value;
            }

            while (chain.TryPop(out var next))
            {
                parents.Add(world.TryGet<Parent>(next, out var parent) ? entities.IndexOf(parent.Value) : -1);
                entities.Add(next);
            }
        }

        var map = new Dictionary<HumanoidBone, string>();
        var names = new List<string>();
        var rests = new List<Transform3D>();
        var written = new bool[entities.Count];
        for (var i = 0; i < entities.Count; i++)
        {
            written[i] = bones.TryGetValue(entities[i], out var bone);
            names.Add(written[i] ? bone.ToString() : $"#{i}");
            if (written[i])
                map[bone] = names[i];
            var place = world.Read<LocalTransform>(entities[i]);
            rests.Add(Transform3D.FromTrs(place.Translation, place.Rotation, place.Scale));
        }

        problem = WalkerCore.Missing(new HumanoidMap(map), feet: false) is { } missing ? $"it has no joint for {missing}" : null;
        if (problem is not null)
            return null;
        foreach (var (upper, lower, foot) in new[]
                 {
                     (HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.LeftFoot),
                     (HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg, HumanoidBone.RightFoot),
                 })
        {
            if (map.ContainsKey(foot))
                continue;
            var knee = names.IndexOf(lower.ToString());
            names.Add(foot.ToString());
            parents.Add(knee);
            rests.Add(new Transform3D(Basis.Identity, legEnd != Vector3.Zero ? legEnd : LegEnd(rests, parents, names.IndexOf(upper.ToString()), knee)));
            map[foot] = foot.ToString();
        }

        var pose = new SkeletonPose();
        pose.SetBones([.. names], [.. parents], [.. rests]);
        return new EntityJoints([.. joints], [.. entities], written, pose, new HumanoidMap(map));
    }

    // As far below the knee as the knee is below the hip.
    private static Vector3 LegEnd(List<Transform3D> rests, List<int> parents, int hip, int knee)
    {
        var (hipAt, kneeAt) = (Global(hip), Global(knee));
        return kneeAt.Basis.Inverse().Transform(kneeAt.Origin - hipAt.Origin);

        Transform3D Global(int bone)
        {
            var global = rests[bone];
            for (var at = parents[bone]; at >= 0; at = parents[at])
                global = rests[at] * global;
            return global;
        }
    }

    /// <summary>Takes where the entities are, which others may have moved. False when one is gone.</summary>
    public bool Read(World world)
    {
        for (var i = 0; i < _entities.Length; i++)
        {
            if (!world.TryGet<LocalTransform>(_entities[i], out var place))
                return false;
            (Pose.Positions[i], Pose.Rotations[i], Pose.Scales[i]) = (place.Translation, place.Rotation, place.Scale);
        }

        for (var i = _entities.Length; i < Pose.BoneCount; i++)
            Pose.Rotations[i] = Quaternion.Identity;
        Pose.Changed();
        return true;
    }

    /// <summary>Puts the joints where the walker has them.</summary>
    public void Write(World world)
    {
        for (var i = 0; i < _entities.Length; i++)
        {
            if (!_written[i])
                continue;
            ref readonly var place = ref world.Read<LocalTransform>(_entities[i]);
            if (place.Translation != Pose.Positions[i] || place.Rotation != Pose.Rotations[i])
                world.Set(_entities[i], place with { Translation = Pose.Positions[i], Rotation = Pose.Rotations[i] });
        }
    }
}
