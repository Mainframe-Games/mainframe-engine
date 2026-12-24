using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;

namespace MainframeEngine;

/// <summary>
/// A texture made while it plays, such as wind, fire, rain or gravel underfoot: many short, overlapping pieces (grains) of a few recordings, each at
/// another place, time and pitch, so it never repeats (docs/audio/granular.md). Parameters of the game move its density, pitch, filter and volume along
/// curves. Play it like any <see cref="AudioStream"/>; <see cref="Ecs.GranularParams"/> or <see cref="AudioServer.SetParameter"/> sets the parameters.
/// </summary>
/// <remarks>
/// <para>Recordings are held decoded in memory, whatever their size. <see cref="AudioStream.File"/>, the load mode and the loop points of the sound itself are not used.</para>
/// <para>What it plays is put together at the first play or <see cref="AudioStream.Preload"/>; after a change to it, call <see cref="Rebuild"/>.</para>
/// </remarks>
[EditorIcon("wave-sine")]
public sealed class GranularSound : AudioStream
{
    /// <summary>The most layers one sound can have.</summary>
    public const int MaxLayers = 8;

    /// <summary>The most parameters one sound can have.</summary>
    public const int MaxParameters = 8;

    /// <summary>The most grains one voice plays at a time, in all its layers. A grain that is due while there are as many is left out.</summary>
    public const int MaxGrains = 64;

    /// <summary>What is heard together, such as the roar and the crackle of a fire.</summary>
    [Export]
    public List<GranularLayer> Layers { get; set; } = [];

    /// <summary>What the game can move.</summary>
    [Export]
    public List<GranularParameter> Parameters { get; set; } = [];

    /// <summary>
    /// For how many seconds grains start; it ends when the last one has. 0 goes on until it is stopped, and so does looping. Short ones make single
    /// sounds, such as a footstep on gravel.
    /// </summary>
    [Export(Range = "0,3600,0.001")]
    public float Duration { get; set; }

    /// <summary>Every play with the same seed has the same grains. 0 takes another one each time.</summary>
    [Export]
    public int Seed { get; set; }

    /// <summary>Has the next play use the sound as it is now. Voices that play go on as they were.</summary>
    public void Rebuild() => Invalidate();

    private protected override AudioSource? CreateSource()
    {
        var program = GranularProgram.Compile(this, out var problems);
        foreach (var problem in problems)
            Log.Warning($"[Audio] Granular sound '{ResourcePath ?? ResourceName}': {problem}");
        if (program is null)
            Fail("no layer has a recording to play");
        return program;
    }
}

/// <summary>One layer of a <see cref="GranularSound"/>: recordings, and how grains are cut from them.</summary>
[EditorIcon("wave-sine")]
public sealed class GranularLayer : Resource
{
    /// <summary>The recordings. Each grain takes any of them.</summary>
    [Export]
    public List<AudioStream> Clips { get; set; } = [];

    /// <summary>Where in the recordings grains may start, in seconds.</summary>
    [Export(Range = "0,3600,0.001")]
    public float RegionStart { get; set; }

    /// <summary>Where grains have to end, in seconds; 0 is the end of the recording.</summary>
    [Export(Range = "0,3600,0.001")]
    public float RegionEnd { get; set; }

    /// <summary>Grains a second. Where they overlap, more of them do not make it louder.</summary>
    [Export(Range = "0,1000,0.1")]
    public float Density { get; set; } = 20f;

    /// <summary>0 starts grains evenly, which can hum; 1 at any time, as drops and crackles do.</summary>
    [Export(Range = "0,1,0.01")]
    public float TimingRandomness { get; set; } = 0.5f;

    /// <summary>Length of a grain in milliseconds.</summary>
    [Export(Range = "1,2000,1")]
    public float LengthMs { get; set; } = 100f;

    /// <summary>How much of its length each grain may be shorter or longer.</summary>
    [Export(Range = "0,1,0.01")]
    public float LengthRandomness { get; set; } = 0.25f;

    /// <summary>How much of a grain fades in and out: 1 is all of it, for smooth textures; little keeps the attack of a crackle.</summary>
    [Export(Range = "0.01,1,0.01")]
    public float Fade { get; set; } = 1f;

    /// <summary>Semitones up or down.</summary>
    [Export(Range = "-48,48,0.1")]
    public float Pitch { get; set; }

    /// <summary>How many semitones each grain may be higher or lower.</summary>
    [Export(Range = "0,24,0.1")]
    public float PitchSpread { get; set; }

    /// <summary>Volume in dB.</summary>
    [Export(Range = "-80,24,0.1")]
    public float VolumeDb { get; set; }

    /// <summary>How many dB each grain may be quieter.</summary>
    [Export(Range = "0,60,0.1")]
    public float VolumeSpreadDb { get; set; }

    /// <summary>How far to the sides grains go, for sounds without a place. A 3D emitter hears them all from where it is.</summary>
    [Export(Range = "0,1,0.01")]
    public float StereoSpread { get; set; }

    /// <summary>The cutoff in Hz of the layer's low-pass; 20,000 is open.</summary>
    [Export(Range = "20,20000,1")]
    public float CutoffHz { get; set; } = MusicCurve.MaxCutoffHz;

    /// <summary>What the parameters change. Several of one target work together.</summary>
    [Export]
    public List<GranularCurve> Curves { get; set; } = [];
}

/// <summary>What a <see cref="GranularCurve"/> changes, and what its values are.</summary>
public enum GranularTarget
{
    /// <summary>dB on top of the layer's.</summary>
    Volume,

    /// <summary>Multiplies the layer's density.</summary>
    Density,

    /// <summary>Multiplies the length of new grains.</summary>
    Length,

    /// <summary>Semitones on top of the layer's, for new grains.</summary>
    Pitch,

    /// <summary>The cutoff in Hz. The lowest of the curves and the layer's own is used.</summary>
    Cutoff,
}

/// <summary>A setting of a <see cref="GranularLayer"/> over one parameter.</summary>
[EditorIcon("wave-sine")]
public sealed class GranularCurve : Resource
{
    /// <summary>The <see cref="GranularParameter.Name"/>.</summary>
    [Export]
    public string Parameter { get; set; } = "";

    [Export]
    public GranularTarget Target { get; set; }

    [Export]
    public MusicCurveShape Shape { get; set; }

    /// <summary>X is the parameter, Y the value. Outside of them the first or last one holds.</summary>
    [Export]
    public Vector2[] Points { get; set; } = [];
}

/// <summary>What the game can move in a <see cref="GranularSound"/>, such as the speed of the wind.</summary>
[EditorIcon("wave-sine")]
public sealed class GranularParameter : Resource
{
    [Export]
    public string Name { get; set; } = "";

    [Export]
    public float Min { get; set; }

    [Export]
    public float Max { get; set; } = 1f;

    /// <summary>The value until the game sets one.</summary>
    [Export]
    public float Default { get; set; }

    /// <summary>How fast it goes to a new value, in units a second; 0 is at once.</summary>
    [Export]
    public float SeekSpeed { get; set; }
}
