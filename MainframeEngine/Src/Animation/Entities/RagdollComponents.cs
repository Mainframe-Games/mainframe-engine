using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Lets the bones of a <see cref="Skeleton"/> be moved by bodies: what <see cref="PhysicalBoneSimulator3D"/> is for a node (docs/animation/entities.md#ragdolls).
/// It goes on the entity with the skeleton, and each body is an entity with a <see cref="RagdollBone"/>. Until something is <see cref="Simulated"/>, the
/// bodies go where the clips take the bones: they push what they touch, and rays hit them. <see cref="Build"/> makes the bodies for a skeleton.
/// </summary>
/// <remarks>
/// Drives hold a falling body to its clips, and a hold keeps it on its feet: with both, a character that is hit sways and goes on. They are soft, up to
/// a torque or force, and work in the solver: give the physics at least 2 substeps, or a stack of bones sags.
/// </remarks>
[Component]
public struct Ragdoll()
{
    /// <summary>All its bones fall. To let only some of them, set <see cref="RagdollBone.Simulated"/>.</summary>
    public bool Simulated;

    /// <summary>How much of the pose of the simulated bones comes from their bodies: 0 is the clips, 1 the bodies.</summary>
    public float Influence = 1f;

    /// <summary>How strongly simulated bones turn towards their clips, relative to the bone above them, from 0 to 1. 0 is limp.</summary>
    public float DriveStrength;

    /// <summary>How stiff the drives are at full strength, in Hz. Those that hold a person up are at 30.</summary>
    public float DriveFrequency = 30f;

    /// <summary>1 comes to rest without swinging.</summary>
    public float DriveDamping = 1f;

    /// <summary>The most torque of a drive at full strength (N·m).</summary>
    public float DriveMaxTorque = 200f;

    /// <summary>How strongly bones with a <see cref="RagdollBone.HoldStrength"/> are held where the clips have them in the world, from 0 to 1.</summary>
    public float HoldStrength;

    /// <summary>How stiff the holds are at full strength, in Hz. A held pelvis carries the whole body.</summary>
    public float HoldFrequency = 15f;

    /// <inheritdoc cref="DriveDamping"/>
    public float HoldDamping = 1f;

    /// <summary>The most force of a hold at full strength (N).</summary>
    public float HoldMaxForce = 2000f;

    /// <summary>The most torque of a hold at full strength (N·m).</summary>
    public float HoldMaxTorque = 500f;

    internal int Slot;

    /// <summary>
    /// Gives a skeleton a ragdoll: a capsule of 1 kg for each bone that is long enough, up to its first child, joined to the one above by a cone of 45° with
    /// 30° of twist. The first one, usually the pelvis, has a <see cref="RagdollBone.HoldStrength"/> of 1. Change what does not fit your character, or
    /// save the result in a scene.
    /// </summary>
    /// <param name="world">The world. No query may be running.</param>
    /// <param name="skeleton">The entity with the <see cref="Skeleton"/>. It gets a <see cref="Ragdoll"/> if it has none.</param>
    /// <param name="minBoneLength">Shorter bones get no body and stand as the clips have them (m).</param>
    /// <returns>The entities of the bodies, that of a bone after those above it. They go with the skeleton.</returns>
    /// <exception cref="ArgumentException">The entity has no skeleton with a rig.</exception>
    public static Entity[] Build(World world, Entity skeleton, float minBoneLength = 0.05f)
    {
        ArgumentNullException.ThrowIfNull(world);
        if (!world.TryGet<Skeleton>(skeleton, out var bones) || bones.Rig.Value is not { } rig)
            throw new ArgumentException($"{skeleton} has no Skeleton with a Rig.", nameof(skeleton));
        if (!world.Has<Ragdoll>(skeleton))
            world.Add(skeleton, new Ragdoll());
        var parts = BodiesOf(rig, skeleton, minBoneLength);
        var entities = new Entity[parts.Length];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = world.Spawn(parts[i].Place, new Body3D(BodyMode.Kinematic), new BodyVelocity3D(), parts[i].Shape, parts[i].Bone);
        return entities;
    }

    /// <summary>
    /// What <see cref="Build"/> makes, for a system to spawn with its <see cref="Commands"/>, changed as it likes. Each needs a <see cref="Body3D"/> and a
    /// <see cref="BodyVelocity3D"/> as well, and the skeleton a <see cref="Ragdoll"/>.
    /// </summary>
    /// <param name="rig">The bones.</param>
    /// <param name="skeleton">The entity with the <see cref="Skeleton"/>.</param>
    /// <param name="minBoneLength">Shorter bones get no body and stand as the clips have them (m).</param>
    /// <returns>One for each bone that is long enough, after those above it.</returns>
    public static RagdollBody[] BodiesOf(Rig rig, Entity skeleton, float minBoneLength = 0.05f)
    {
        ArgumentNullException.ThrowIfNull(rig);
        var pose = new SkeletonPose();
        rig.Apply(pose);
        var parts = RagdollPart.Of(pose, minBoneLength);
        var bodies = new RagdollBody[parts.Count];
        for (var i = 0; i < bodies.Length; i++)
        {
            var part = parts[i];
            (pose.GlobalRestOf(part.Bone) * part.Offset).Decompose(out var place, out var turn, out _);
            bodies[i] = new RagdollBody(
                new LocalTransform(place, turn, Vector3.One),
                new Collider3D(new CapsuleShape3D { Radius = part.Radius, Height = part.Length }),
                new RagdollBone(skeleton, pose.NameOf(part.Bone))
                {
                    Offset = part.Offset.Origin,
                    Rotation = part.Offset.Basis.GetRotation(),
                    JointOffset = part.JointOffset.Origin,
                    JointRotation = part.JointOffset.Basis.GetRotation(),
                    HoldStrength = i == 0 ? 1f : 0f,
                });
        }

        return bodies;
    }
}

/// <summary>One body of <see cref="Ragdoll.BodiesOf"/>.</summary>
/// <param name="Place">Where it is in the skeleton at rest. The ragdoll places it before it is seen.</param>
/// <param name="Shape">A capsule along the bone.</param>
/// <param name="Bone">What it is the body of, and how it hangs on the one above.</param>
public readonly record struct RagdollBody(LocalTransform Place, Collider3D Shape, RagdollBone Bone);

/// <summary>
/// The body of one bone of a <see cref="Ragdoll"/>. Its entity has a <see cref="Body3D"/>, a <see cref="Collider3D"/>, a <see cref="BodyVelocity3D"/> and no
/// <see cref="Parent"/>. The ragdoll places it, says whether it is <see cref="BodyMode.Kinematic"/> or <see cref="BodyMode.Dynamic"/>, joins it to the
/// body of the nearest bone above that has one, and takes it away with the skeleton. The bodies of one ragdoll never touch each other.
/// </summary>
/// <param name="skeleton">The entity with the <see cref="Ecs.Skeleton"/> and the <see cref="Ragdoll"/>.</param>
/// <param name="bone">The name of the bone.</param>
[Component]
public struct RagdollBone(Entity skeleton, StringName bone) : IEntityReferences
{
    /// <summary>The entity with the <see cref="Ecs.Skeleton"/> and the <see cref="Ragdoll"/>.</summary>
    public Entity Skeleton = skeleton;

    /// <summary>The name of the bone.</summary>
    public StringName Bone = bone;

    /// <summary>Where the body is in the bone.</summary>
    public Vector3 Offset;

    /// <summary>How the body is turned in the bone.</summary>
    public Quaternion Rotation = Quaternion.Identity;

    /// <summary>What joins it to the body above.</summary>
    public PhysicalBoneJointType Joint = PhysicalBoneJointType.ConeTwist;

    /// <summary>Where the joint is in the body: the start of the bone.</summary>
    public Vector3 JointOffset;

    /// <summary>How the joint is turned in the body: a cone and a slider are along its X, a hinge turns about its Z.</summary>
    public Quaternion JointRotation = Quaternion.Identity;

    /// <summary>How far a cone lets it swing, in radians. All limits are measured from the skeleton at rest.</summary>
    public float Swing = MathF.PI / 4f;

    /// <summary>How far a cone lets it twist either way, in radians.</summary>
    public float Twist = MathF.PI / 6f;

    /// <summary>The least a hinge turns, in radians, or a slider moves, in metres.</summary>
    public float Lower;

    /// <summary>The most a hinge turns, in radians, or a slider moves, in metres.</summary>
    public float Upper;

    /// <summary>Its part of <see cref="Ragdoll.DriveStrength"/>: 0 leaves this bone limp.</summary>
    public float DriveStrength = 1f;

    /// <summary>Its part of <see cref="Ragdoll.HoldStrength"/>: usually 1 on the pelvis and 0 elsewhere.</summary>
    public float HoldStrength;

    /// <summary>This bone falls, also while the others do not: one arm of a character that walks on.</summary>
    public bool Simulated;

    /// <summary>No bone yet.</summary>
    public RagdollBone()
        : this(default, default)
    {
    }

    /// <summary>While simulated, how far it is turned away from its clip, relative to the bone above, in radians.</summary>
    public float DriveError { readonly get; internal set; }

    /// <summary>While simulated, how far it is from where the clips have it in the world, in metres: a character far off has lost its balance.</summary>
    public float HoldError { readonly get; internal set; }

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Skeleton);

    internal int Slot;
}
