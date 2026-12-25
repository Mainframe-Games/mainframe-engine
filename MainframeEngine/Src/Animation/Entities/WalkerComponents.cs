using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Walks a humanoid <see cref="Ecs.Skeleton"/> from what a system wants of it, without clips: what <see cref="ProceduralLocomotion3D"/> is for a node
/// (docs/animation/entities.md#walking). It goes on the entity that moves: the feet step where that goes. When the entity is a
/// <see cref="Character3D"/>, the walker steers it too: after <see cref="Schedule.FixedUpdate"/> it writes the horizontal part of the
/// <see cref="BodyVelocity3D"/> and turns the entity. Gravity stays the game's. <c>default</c> does not work: start from a constructor.
/// </summary>
/// <param name="skeleton">The entity with the <see cref="Ecs.Skeleton"/>.</param>
[Component]
public struct Walker(Entity skeleton) : IEntityReferences
{
    /// <summary>The entity with the <see cref="Ecs.Skeleton"/>, or that the <see cref="WalkerJoint"/>s are under; its own entity when it is null.</summary>
    public Entity Skeleton = skeleton;

    /// <summary>What walkers of a kind share: styles, motion matching, distances. Null has the defaults.</summary>
    public ResourceHandle<WalkerSettings> Settings;

    /// <summary>How to walk: <c>walk</c>, <c>run</c>, <c>sneak</c>, <c>limp</c>, or the name of one of the <see cref="WalkerSettings.Styles"/>. An injury makes it <c>limp</c>.</summary>
    public StringName Style = "walk";

    /// <summary>Where to walk, in the world; its length does not count. Zero stops on both feet.</summary>
    public Vector3 Direction;

    /// <summary>In m/s; 0 is the style's own.</summary>
    public float Speed;

    /// <summary>What to turn to while it stands, stepping. Zero leaves it.</summary>
    public Vector3 Facing;

    /// <summary>It walks to <see cref="Target"/> instead of in a <see cref="Direction"/>. False again when it is there, with a <see cref="WalkerArrived"/>.</summary>
    public bool GoesToTarget;

    /// <summary>Where to, in metres and in the coordinates of the nodes, whatever <see cref="WorldCell"/> the entity is in.</summary>
    public Vector3 Target;

    /// <summary>This near the target, it stops.</summary>
    public float StopDistance = 0.3f;

    /// <summary>What the head turns to, in the coordinates of <see cref="Target"/>.</summary>
    public Vector3 LooksAt;

    /// <summary>How far it turns there, from 0, not at all, to 1.</summary>
    public float LookWeight;

    /// <summary>Off, it writes nothing and steers nothing. Turned on again, it goes on from what the skeleton shows.</summary>
    public bool Enabled = true;

    /// <summary>It steers the <see cref="Character3D"/>. Off, a system does, and the feet follow.</summary>
    public bool Steers = true;

    /// <summary>How much of its pose is written over what the skeleton has, from 0 to 1. A change eases in.</summary>
    public float Weight = 1f;

    /// <summary>The parts it writes; the others stay an <see cref="Animator"/>'s or a system's. A change blends.</summary>
    public LocomotionParts Parts = LocomotionParts.All;

    /// <summary>The leg a limp spares.</summary>
    public Foot HurtLeg = Foot.Right;

    /// <summary>In kg: what a shove has to move (<see cref="Walkers.ApplyImpulse"/>).</summary>
    public float Mass = 70f;

    /// <summary>
    /// When its skeleton has a <see cref="Ragdoll"/>, a hit moves the bodies above the hips, and a shove that no step can catch knocks it down until it gets up
    /// again. Off, it only staggers, and the ragdoll is a system's.
    /// </summary>
    public bool UsesRagdoll = true;

    /// <summary>Seconds that the bodies above the hips move after a hit.</summary>
    public float ReactionTime = 1f;

    /// <summary>With the <see cref="Ecs.Skeleton"/> on its own entity.</summary>
    public Walker()
        : this(default)
    {
    }

    /// <summary>How fast it goes, in m/s, as of the last frame.</summary>
    public float CurrentSpeed { readonly get; internal set; }

    /// <summary>Where in its cycle it is, from 0 to 1. The left foot touches the ground at 0.</summary>
    public float Phase { readonly get; internal set; }

    /// <summary>It walks, rather than stand or step on the spot.</summary>
    public bool IsMoving { readonly get; internal set; }

    /// <summary>A shove is more than its feet can hold, so they step after it.</summary>
    public bool IsStaggering { readonly get; internal set; }

    /// <summary>It was knocked down, and is not on its feet yet.</summary>
    public bool IsDown { readonly get; internal set; }

    /// <summary>It is down, and getting up.</summary>
    public bool IsGettingUp { readonly get; internal set; }

    /// <summary>Its upper body is moved by a hit.</summary>
    public bool IsReacting { readonly get; internal set; }

    /// <summary>How much work it is this frame, by how far the camera is.</summary>
    public LocomotionDetail Detail { readonly get; internal set; }

    /// <summary>Walks to <paramref name="target"/> and stops there.</summary>
    /// <param name="target">In metres, in the coordinates of the nodes.</param>
    public void GoTo(Vector3 target) => (Target, GoesToTarget) = (target, true);

    /// <summary>Stops on both feet.</summary>
    public void Stop() => (Direction, GoesToTarget) = (Vector3.Zero, false);

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Skeleton);

    internal int Slot;
}

/// <summary>A foot of a <see cref="Walker"/> touched the ground.</summary>
/// <param name="Entity">The entity with the walker.</param>
/// <param name="Foot">Which.</param>
/// <param name="Position">Where, in the coordinates of the nodes.</param>
/// <param name="Normal">Of the ground there.</param>
public readonly record struct FootPlanted(Entity Entity, Foot Foot, Vector3 Position, Vector3 Normal);

/// <summary>A <see cref="Walker"/> walks in another style: a system asked, its speed left the range of the one before, or it is hurt.</summary>
/// <param name="Entity">The entity with the walker.</param>
/// <param name="Style">The name of the style.</param>
public readonly record struct GaitChanged(Entity Entity, StringName Style);

/// <summary>A <see cref="Walker"/> stands on both feet again.</summary>
/// <param name="Entity">The entity with the walker.</param>
public readonly record struct WalkerStopped(Entity Entity);

/// <summary>A <see cref="Walker"/> is at its <see cref="Walker.Target"/>.</summary>
/// <param name="Entity">The entity with the walker.</param>
public readonly record struct WalkerArrived(Entity Entity);

/// <summary>A <see cref="Walker"/> stopped before a step higher than its style takes. Told once, and again only after the way was clear.</summary>
/// <param name="Entity">The entity with the walker.</param>
public readonly record struct WalkerBlocked(Entity Entity);

/// <summary>A <see cref="Walker"/> was knocked down: its <see cref="Ragdoll"/> falls, and it does not steer until it is up again.</summary>
/// <param name="Entity">The entity with the walker.</param>
public readonly record struct WalkerFell(Entity Entity);

/// <summary>A <see cref="Walker"/> that fell stands on both feet again.</summary>
/// <param name="Entity">The entity with the walker.</param>
/// <param name="FromFaceDown">It lay on its face, not on its back.</param>
public readonly record struct WalkerGotUp(Entity Entity, bool FromFaceDown);
