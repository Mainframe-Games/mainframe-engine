using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Plays the clips of a library on an entity's <see cref="Skeleton"/> and on <see cref="AnimationTarget"/>s: what <see cref="AnimationPlayer"/> is for a node
/// (docs/animation/entities.md#clips). It plays the clip that <see cref="Clip"/> names; a system that writes another name has that one start, over a crossfade
/// of <see cref="Blend"/> seconds.
/// </summary>
/// <param name="library">The clips, from <see cref="ResourceHandle.Of{T}"/>.</param>
/// <param name="clip">The clip to play from the start.</param>
[Component]
public struct Animator(ResourceHandle<AnimationLibrary> library, StringName clip = default) : IEntityReferences
{
    /// <summary>The clips.</summary>
    public ResourceHandle<AnimationLibrary> Library = library;

    /// <summary>The clip that plays, or has come to its end; empty for none, which leaves the pose as it is.</summary>
    public StringName Clip = clip;

    /// <summary>The clip to go on with when one that does not loop comes to its end.</summary>
    public StringName Next;

    /// <summary>Seconds over which a change of <see cref="Clip"/> goes from the pose before to the new clip; 0 switches at once.</summary>
    public float Blend;

    /// <summary>How fast it plays; a negative one plays backwards, from the end.</summary>
    public float Speed = 1f;

    /// <summary>Stands still, and leaves the bones to others.</summary>
    public bool Paused;

    /// <summary>Goes on in every fixed step, before <see cref="Schedule.FixedUpdate"/>, instead of once a frame before <see cref="Schedule.PostUpdate"/>: for root motion that moves a body.</summary>
    public bool FixedStep;

    /// <summary>The entity with the <see cref="Ecs.Skeleton"/> that it moves, when that is another one.</summary>
    public Entity Skeleton;

    /// <summary>The bone whose movement along the ground and turning are taken out of the pose and given in <see cref="RootPosition"/> and <see cref="RootYaw"/>; empty for none.</summary>
    public StringName RootBone;

    /// <summary><see cref="RootPosition"/> has the movement up and down too.</summary>
    public bool RootVertical;

    /// <summary>No clips yet.</summary>
    public Animator()
        : this(default)
    {
    }

    /// <summary>Seconds into the clip. <see cref="Seek"/> sets it.</summary>
    public double Position { readonly get; internal set; }

    /// <summary>Whether a clip that does not loop has come to its end, where its pose stays.</summary>
    public bool Finished { readonly get; internal set; }

    /// <summary>How far <see cref="RootBone"/> moved in the last step, in the space of the skeleton as it faced before the step.</summary>
    public Vector3 RootPosition { readonly get; internal set; }

    /// <summary>How far <see cref="RootBone"/> turned about the up axis in the last step, in radians.</summary>
    public float RootYaw { readonly get; internal set; }

    /// <summary>Plays <paramref name="clip"/>. The one that plays already goes on; one at its end starts again.</summary>
    /// <param name="clip">Its name in <see cref="Library"/>.</param>
    /// <param name="blend">The <see cref="Blend"/>.</param>
    /// <param name="speed">The <see cref="Speed"/>.</param>
    public void Play(StringName clip, float blend = 0f, float speed = 1f)
    {
        Restarts |= Finished && clip == Clip;
        (Clip, Blend, Speed, Paused) = (clip, blend, speed, false);
    }

    /// <summary>Starts <see cref="Clip"/> again, over a crossfade like any change of it.</summary>
    public void Restart() => Restarts = true;

    /// <summary>Goes to a place in the clip, without the events before it.</summary>
    /// <param name="seconds">Seconds from its start; kept within its length.</param>
    public void Seek(double seconds) => (SeekTo, Seeks) = (seconds, true);

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Skeleton);

    internal bool Restarts;
    internal bool Seeks;
    internal double SeekTo;
    internal int Slot;
}

/// <summary>
/// Has the clips of an <see cref="Animator"/> move this entity: tracks without a bone whose path is <see cref="Path"/> write its <see cref="LocalTransform"/>
/// (a lid, a wheel, a door), value and bezier tracks the fields of its components, and audio tracks play on its <see cref="AudioEmitter3D"/>.
/// </summary>
/// <param name="animator">The entity with the <see cref="Animator"/>.</param>
/// <param name="path">The <see cref="AnimationTrack.Path"/> of its tracks.</param>
[Component]
public struct AnimationTarget(Entity animator, StringName path) : IEntityReferences
{
    /// <summary>The entity with the <see cref="Ecs.Animator"/>.</summary>
    public Entity Animator = animator;

    /// <summary>The <see cref="AnimationTrack.Path"/> of its tracks.</summary>
    public StringName Path = path;

    /// <summary>Of no animator yet.</summary>
    public AnimationTarget()
        : this(default, default)
    {
    }

    /// <inheritdoc/>
    public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Animator);
}

/// <summary>An <see cref="Animator"/> passed a key of an <see cref="EventTrack"/>, such as a foot on the ground or a sword at its reach, or of a <see cref="MethodTrack"/>.</summary>
/// <param name="Entity">The entity with the animator.</param>
/// <param name="Clip">The clip.</param>
/// <param name="Name">The event's name, or the method's.</param>
public readonly record struct ClipEvent(Entity Entity, StringName Clip, StringName Name)
{
    /// <summary>For a <see cref="MethodTrack"/>, the entity with its path in an <see cref="AnimationTarget"/>, if there is one.</summary>
    public Entity Target { get; init; }

    /// <summary>For a <see cref="MethodTrack"/>, the key's arguments as the JSON array that the clip has.</summary>
    public StringName Arguments { get; init; }
}

/// <summary>A clip of an <see cref="Animator"/> that does not loop came to its end.</summary>
/// <param name="Entity">The entity with the animator.</param>
/// <param name="Clip">The clip.</param>
public readonly record struct ClipFinished(Entity Entity, StringName Clip);
