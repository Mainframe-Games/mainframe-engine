namespace MainframeEngine.Ecs;

/// <summary>
/// Emits particles from where an entity is: what <see cref="GpuParticles3D"/> is for a node, with the settings in a <see cref="ParticleEffect3D"/> that many
/// entities share (docs/rendering/particles-3d.md#emitters-as-entities). With a <see cref="LocalTransform"/> the tree simulates it once a frame, on the target the effect
/// says, and draws it in the world of its root; there is no system to add. The particles go with their entity.
/// </summary>
/// <param name="effect">The effect, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct ParticleEmitter3D(ResourceHandle<ParticleEffect3D> effect)
{
    /// <summary>The effect.</summary>
    public ResourceHandle<ParticleEffect3D> Effect = effect;

    /// <summary>
    /// New particles start. Cleared, those that live go on to their end. The engine clears it when an effect that fires once is over; setting it then fires
    /// again.
    /// </summary>
    public bool Emitting = true;

    /// <summary>Multiplies the speed of the simulation; 0 holds it.</summary>
    public float SpeedScale = 1f;

    /// <summary>The part (0..1) of the effect's amount that emits.</summary>
    public float AmountRatio = 1f;

    /// <summary>The seed of its random numbers; 0 takes a new one from <see cref="GameRandom"/> at each start.</summary>
    public uint Seed;

    /// <summary>No effect yet.</summary>
    public ParticleEmitter3D()
        : this(default(ResourceHandle<ParticleEffect3D>))
    {
    }

    /// <summary>Particles alive; on the GPU as read back a few frames late.</summary>
    public int LiveCount { readonly get; internal set; }

    /// <summary>The last particle of an effect that fires once has ended in this frame. True for one frame.</summary>
    public bool Finished { readonly get; internal set; }

    internal bool Restarting;
    internal bool ByHand; // particles wait for it to start
    internal int Slot; // its simulation in ParticleEmitters, from 1

    /// <summary>Ends every particle and starts from the start.</summary>
    public void Restart()
    {
        Emitting = true;
        Restarting = true;
    }
}
