namespace MainframeEngine.Ecs;

/// <summary>
/// A Spine skeleton at an entity with a <see cref="LocalTransform"/>, lit and with a shadow, or with a <see cref="LocalTransform2D"/> on the 2D canvas: what
/// <see cref="SpineNode"/> and <see cref="SpineSprite"/> are for nodes (docs/2d/spine-of-entities.md). It plays the clip that <see cref="Clip"/> names, as an <see cref="Animator"/> does; a system that writes another name has that
/// one start. Further tracks are on the <see cref="SpineFigures.StateOf"/> it.
/// </summary>
/// <param name="model">The export and its settings, from <see cref="ResourceHandle.Of{T}"/>.</param>
/// <param name="clip">The animation to play from the start.</param>
[Component]
public struct SpineFigure(ResourceHandle<SpineModel> model, StringName clip = default)
{
    /// <summary>The export and how it stands.</summary>
    public ResourceHandle<SpineModel> Model = model;

    /// <summary>The animation that plays on track 0, or has come to its end; empty for none, which leaves the bones to others.</summary>
    public StringName Clip = clip;

    /// <summary>The animation to go on with, in a loop, when one that does not loop comes to its end.</summary>
    public StringName Next;

    /// <summary>The skin; empty for the default one.</summary>
    public StringName Skin;

    /// <summary>Whether <see cref="Clip"/> starts over at its end.</summary>
    public bool Loops = true;

    /// <summary>Seconds over which a change of <see cref="Clip"/> mixes from the animation before; 0 switches at once.</summary>
    public float Blend;

    /// <summary>How fast it plays; a negative one plays backwards, without its events.</summary>
    public float Speed = 1f;

    /// <summary>Stands still.</summary>
    public bool Paused;

    /// <summary>Mirrored left to right.</summary>
    public bool Flipped;

    /// <summary>Whether it is drawn. A hidden one plays on.</summary>
    public bool Visible = true;

    /// <summary>Multiplies the colours of the skeleton (sRGB).</summary>
    public Color Color = new(1f, 1f, 1f);

    /// <summary>No model yet.</summary>
    public SpineFigure()
        : this(default)
    {
    }

    /// <summary>Seconds into the animation. <see cref="Seek"/> sets it.</summary>
    public float Position { readonly get; internal set; }

    /// <summary>Whether an animation that does not loop has come to its end, where its pose stays.</summary>
    public bool Finished { readonly get; internal set; }

    /// <summary>Plays <paramref name="clip"/>. The one that plays already goes on; one at its end starts again.</summary>
    /// <param name="clip">Its name in the skeleton.</param>
    /// <param name="loops">The <see cref="Loops"/>.</param>
    /// <param name="blend">The <see cref="Blend"/>.</param>
    /// <param name="speed">The <see cref="Speed"/>.</param>
    public void Play(StringName clip, bool loops = true, float blend = 0f, float speed = 1f)
    {
        Restarts |= Finished && clip == Clip;
        (Clip, Loops, Blend, Speed, Paused) = (clip, loops, blend, speed, false);
    }

    /// <summary>Starts <see cref="Clip"/> again, mixed in like any change of it.</summary>
    public void Restart() => Restarts = true;

    /// <summary>Goes to a place in the animation, without the events before it.</summary>
    /// <param name="seconds">Seconds from its start.</param>
    public void Seek(float seconds) => (SeekTo, Seeks) = (seconds, true);

    internal bool Restarts;
    internal bool Seeks;
    internal float SeekTo;
    internal int Slot; // in SpineFigures, from 1
}
