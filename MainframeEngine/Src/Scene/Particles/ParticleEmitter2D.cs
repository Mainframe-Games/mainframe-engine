namespace MainframeEngine.Ecs;

/// <summary>
/// Emits particles on the 2D canvas from where an entity is: what <see cref="GpuParticles2D"/> is for a node, with the settings in a <see cref="ParticleEffect2D"/> that many
/// entities share (docs/2d/sprites-of-entities.md#particles). With a <see cref="LocalTransform2D"/> the tree simulates it once a frame, on the target the effect says; there is
/// no system to add. The particles go with their entity.
/// </summary>
/// <param name="effect">The effect, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct ParticleEmitter2D(ResourceHandle<ParticleEffect2D> effect)
{
    /// <summary>The effect.</summary>
    public ResourceHandle<ParticleEffect2D> Effect = effect;

    /// <summary>Multiplied into the colours of the particles; its alpha fades them.</summary>
    public Color Color = new(1f, 1f, 1f);

    /// <summary>
    /// New particles start. Cleared, those that live go on to their end. The engine clears it when an effect that fires once is over; setting it then fires
    /// again.
    /// </summary>
    public bool Emitting = true;

    /// <summary>Multiplies the speed of the simulation; 0 holds it.</summary>
    public float SpeedScale = 1f;

    /// <summary>The part (0..1) of the effect's amount that emits.</summary>
    public float AmountRatio = 1f;

    /// <summary>False hides the particles, which go on.</summary>
    public bool Visible = true;

    /// <summary>The seed of its random numbers; 0 takes a new one from <see cref="GameRandom"/> at each start.</summary>
    public uint Seed;

    /// <summary>No effect yet.</summary>
    public ParticleEmitter2D()
        : this(default(ResourceHandle<ParticleEffect2D>))
    {
    }

    /// <summary>Particles alive; on the GPU as read back a few frames late.</summary>
    public int LiveCount { readonly get; internal set; }

    /// <summary>The last particle of an effect that fires once has ended in this frame. True for one frame.</summary>
    public bool Finished { readonly get; internal set; }

    internal bool Restarting;
    internal int Slot; // its simulation in ParticleEmitters2D, from 1

    /// <summary>Ends every particle and starts from the start.</summary>
    public void Restart()
    {
        Emitting = true;
        Restarting = true;
    }
}
