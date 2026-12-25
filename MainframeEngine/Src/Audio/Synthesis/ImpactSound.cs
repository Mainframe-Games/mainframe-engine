using MainframeEngine.Audio;

namespace MainframeEngine;

/// <summary>What something is made of, for how it sounds when it is hit (<see cref="ImpactSound"/>).</summary>
public enum ImpactMaterial
{
    /// <summary>A crate, a plank, a door: short and dull.</summary>
    Wood,

    /// <summary>A beam, a barrel, a tool: rings for long.</summary>
    Metal,

    /// <summary>A pane, a bottle: high, and rings.</summary>
    Glass,

    /// <summary>A rock, a slab, concrete: a high and short clack.</summary>
    Stone,

    /// <summary>A bucket, a case: hollow and short.</summary>
    Plastic,

    /// <summary>A plate, a tile, a pot: high, and rings for a moment.</summary>
    Ceramic,

    /// <summary>A body, a sack: a thud.</summary>
    Flesh,
}

/// <summary>
/// The sound of something that is hit, made while it plays (docs/audio/impacts.md): the tones that it rings with, struck as hard as the hit was, and a click.
/// One sound does for objects of any size, and no two hits are the same. <see cref="Ecs.ImpactSounds"/> plays it when a body hits something, and
/// <see cref="AudioServer.PlayImpact"/> for any other hit. Played like any other <see cref="AudioStream"/>, it is a hit of <see cref="FullImpulse"/>.
/// </summary>
/// <remarks>After a change to it, call <see cref="Rebuild"/>.</remarks>
[EditorIcon("wave-sine")]
public sealed class ImpactSound : AudioStream
{
    /// <summary>The most tones one sound can have.</summary>
    public const int MaxModes = 32;

    /// <summary>The tones, the click and the brightness it has where <see cref="Modes"/> is empty.</summary>
    [Export]
    public ImpactMaterial Material { get; set; }

    /// <summary>The largest side in metres of what is hit, for hits that do not say. Something twice as large sounds an octave lower and rings twice as long.</summary>
    [Export(Range = "0.01,20,0.01")]
    public float Size { get; set; } = 1f;

    /// <summary>The impulse in kg m/s of a hit at full volume. Those at a tenth of it are 15 dB quieter, and no hit is more than 6 dB louder.</summary>
    [Export(Range = "0.001,100000,0.001")]
    public float FullImpulse { get; set; } = 10f;

    /// <summary>Its own tones, such as those measured in a recording. Empty takes those of <see cref="Material"/>.</summary>
    [Export]
    public List<ImpactMode> Modes { get; set; } = [];

    /// <summary>The size in metres of the object that <see cref="Modes"/> are of.</summary>
    [Export(Range = "0.01,20,0.01")]
    public float ModesSize { get; set; } = 1f;

    /// <summary>With <see cref="Modes"/>: how loud the click of the contact is, beside the tones.</summary>
    [Export(Range = "0,1,0.01")]
    public float Click { get; set; } = 0.3f;

    /// <summary>With <see cref="Modes"/>: a hit of <see cref="FullImpulse"/> has less and less above this many Hz. A harder one has more.</summary>
    [Export(Range = "20,20000,1")]
    public float BrightnessHz { get; set; } = 4000f;

    /// <summary>Every hit with the same seed is detuned in the same way. 0 takes another one each time.</summary>
    [Export]
    public int Seed { get; set; }

    /// <summary>The sound of an object of <paramref name="material"/>.</summary>
    /// <param name="material">What it is made of.</param>
    /// <param name="size">Its largest side in metres.</param>
    /// <param name="fullImpulse"><see cref="FullImpulse"/>.</param>
    public static ImpactSound Of(ImpactMaterial material, float size = 1f, float fullImpulse = 10f) =>
        new() { Material = material, Size = size, FullImpulse = fullImpulse, ResourceName = material.ToString() };

    /// <summary>Has the next hit use the sound as it is now. Those that ring go on as they were.</summary>
    public void Rebuild() => Invalidate();

    private protected override AudioSource? CreateSource()
    {
        var program = ImpactProgram.Compile(this);
        if (program is null)
            Fail("none of its modes can be heard");
        return program;
    }
}

/// <summary>One of the tones that an <see cref="ImpactSound"/> rings with.</summary>
[EditorIcon("wave-sine")]
public sealed class ImpactMode : Resource
{
    /// <summary>A tone of 440 Hz.</summary>
    public ImpactMode()
    {
    }

    /// <summary>A tone.</summary>
    /// <param name="frequency"><see cref="Frequency"/>.</param>
    /// <param name="decay"><see cref="Decay"/>.</param>
    /// <param name="gain"><see cref="Gain"/>.</param>
    public ImpactMode(float frequency, float decay, float gain) => (Frequency, Decay, Gain) = (frequency, decay, gain);

    /// <summary>In Hz.</summary>
    [Export(Range = "10,20000,0.1")]
    public float Frequency { get; set; } = 440f;

    /// <summary>How many seconds it takes to get 60 dB quieter.</summary>
    [Export(Range = "0.001,60,0.001")]
    public float Decay { get; set; } = 0.5f;

    /// <summary>How loud it is beside the others.</summary>
    [Export(Range = "0,1,0.01")]
    public float Gain { get; set; } = 1f;
}

/// <summary>How something is hit, for <see cref="AudioServer.PlayImpact"/>.</summary>
/// <param name="impulse">In kg m/s, as <see cref="Ecs.ContactBegan.Impulse"/> has it: harder hits are louder and brighter.</param>
public readonly struct ImpactHit(float impulse)
{
    /// <summary>In kg m/s.</summary>
    public float Impulse { get; init; } = impulse;

    /// <summary>The largest side in metres of what is hit; 0 is the <see cref="ImpactSound.Size"/>.</summary>
    public float Size { get; init; }

    /// <summary>Where it is hit: 0 in the middle, where every other tone hardly rings, to 1 at an edge, where all do.</summary>
    public float Edge { get; init; } = 0.7f;
}
