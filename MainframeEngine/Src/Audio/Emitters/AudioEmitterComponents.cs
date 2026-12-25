using System.Numerics;
using MainframeEngine.Audio;

namespace MainframeEngine.Ecs;

/// <summary>
/// Plays a sound that comes from nowhere, such as a voice-over, wind or a click, one sound at a time
/// (docs/audio/audio.md#emitters-as-entities). It needs no place. Sounds that may overlap are <see cref="AudioServer.PlayOneShot"/>, and music that follows the
/// game is a <see cref="MusicPlayer"/>.
/// </summary>
/// <param name="stream">The sound, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct AudioEmitter(ResourceHandle<AudioStream> stream)
{
    /// <summary>The sound. A change is heard from the next <see cref="Play"/> on.</summary>
    public ResourceHandle<AudioStream> Stream = stream;

    /// <summary>The bus it plays on, as of the next <see cref="Play"/>.</summary>
    public AudioBusName Bus;

    /// <summary>
    /// It is to be heard. Setting it starts the sound and clearing it stops it; the <see cref="AudioServer"/> clears it when the sound has ended, also where
    /// nobody hears it.
    /// </summary>
    public bool Playing = true;

    /// <summary>Goes on at the start after the end.</summary>
    public bool Loop;

    /// <summary>Holds the sound without stopping it. A paused game does too, unless <see cref="PlaysWhilePaused"/>.</summary>
    public bool Paused;

    /// <summary>Goes on while the game is paused, as the sounds of a pause menu do.</summary>
    public bool PlaysWhilePaused;

    /// <summary>Where in the sound it starts, in seconds.</summary>
    public float From;

    /// <summary>Volume in dB.</summary>
    public float VolumeDb;

    /// <summary>Speed and pitch; 1 is as recorded.</summary>
    public float PitchScale = 1f;

    /// <summary>When a bus has no voice left, the lowest goes first.</summary>
    public int Priority;

    /// <summary>What becomes of the sound while it has no voice.</summary>
    public VirtualMode VirtualMode;

    internal bool Restart;
    internal int Voice; // its voice in EmitterVoices, from 1

    /// <summary>No sound yet.</summary>
    public AudioEmitter()
        : this(default(ResourceHandle<AudioStream>))
    {
    }

    /// <summary>Starts the sound, from the start if it is playing.</summary>
    public void Play()
    {
        Playing = true;
        Restart = true;
    }
}

/// <summary>
/// Plays a sound from where an entity is, in 3D, one sound at a time
/// (docs/audio/audio.md#emitters-as-entities). With a <see cref="LocalTransform"/> the tree's <see cref="AudioServer"/> plays it; there is no system to add.
/// It plays from when it is spawned on, unless <see cref="Playing"/> is cleared, and stops with its entity.
/// </summary>
/// <param name="stream">The sound, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct AudioEmitter3D(ResourceHandle<AudioStream> stream)
{
    /// <summary>The sound. A change is heard from the next <see cref="Play"/> on.</summary>
    public ResourceHandle<AudioStream> Stream = stream;

    /// <summary>The bus it plays on, as of the next <see cref="Play"/>.</summary>
    public AudioBusName Bus;

    /// <summary>
    /// It is to be heard. Setting it starts the sound and clearing it stops it; the <see cref="AudioServer"/> clears it when the sound has ended, also where
    /// nobody hears it.
    /// </summary>
    public bool Playing = true;

    /// <summary>Goes on at the start after the end.</summary>
    public bool Loop;

    /// <summary>Holds the sound without stopping it. A paused game does too, unless <see cref="PlaysWhilePaused"/>.</summary>
    public bool Paused;

    /// <summary>Goes on while the game is paused, as the sounds of a pause menu do.</summary>
    public bool PlaysWhilePaused;

    /// <summary>Where in the sound it starts, in seconds.</summary>
    public float From;

    /// <summary>Volume in dB.</summary>
    public float VolumeDb;

    /// <summary>Speed and pitch; 1 is as recorded.</summary>
    public float PitchScale = 1f;

    /// <summary>When a bus has no voice left, the lowest goes first.</summary>
    public int Priority;

    /// <summary>What becomes of the sound while it has no voice.</summary>
    public VirtualMode VirtualMode;

    /// <summary>How it fades with distance.</summary>
    public AttenuationModel AttenuationModel = AttenuationModel.Inverse;

    /// <summary>Within this many metres it is at full volume.</summary>
    public float UnitSize = 10f;

    /// <summary>Beyond this many metres it is silent; 0 is no limit.</summary>
    public float MaxDistance;

    /// <summary>How steeply it fades.</summary>
    public float RolloffFactor = 1f;

    /// <summary>The cutoff in Hz of the low-pass at the largest distance; 0 is none.</summary>
    public float LowPassAtMaxDistance;

    /// <summary>How far it goes to one side; 0 stays in the middle.</summary>
    public float PanningStrength = 1f;

    /// <summary>Shifts the pitch with its speed and the listener's.</summary>
    public bool DopplerTracking;

    /// <summary>It is not muffled by what is in its way (<see cref="AudioServer.OccluderLayers"/>), as a voice on the radio.</summary>
    public bool ThroughWalls;

    internal bool Restart;
    internal int Voice; // its voice in EmitterVoices, from 1

    /// <summary>No sound yet.</summary>
    public AudioEmitter3D()
        : this(default(ResourceHandle<AudioStream>))
    {
    }

    /// <summary>Starts the sound, from the start if it is playing.</summary>
    public void Play()
    {
        Playing = true;
        Restart = true;
    }
}

/// <summary>Plays a sound from where an entity is, in 2D, by its <see cref="LocalTransform2D"/>. As <see cref="AudioEmitter3D"/>, in pixels.</summary>
/// <param name="stream">The sound, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct AudioEmitter2D(ResourceHandle<AudioStream> stream)
{
    /// <summary>The sound. A change is heard from the next <see cref="Play"/> on.</summary>
    public ResourceHandle<AudioStream> Stream = stream;

    /// <summary>The bus it plays on, as of the next <see cref="Play"/>.</summary>
    public AudioBusName Bus;

    /// <summary>
    /// It is to be heard. Setting it starts the sound and clearing it stops it; the <see cref="AudioServer"/> clears it when the sound has ended, also where
    /// nobody hears it.
    /// </summary>
    public bool Playing = true;

    /// <summary>Goes on at the start after the end.</summary>
    public bool Loop;

    /// <summary>Holds the sound without stopping it. A paused game does too, unless <see cref="PlaysWhilePaused"/>.</summary>
    public bool Paused;

    /// <summary>Goes on while the game is paused, as the sounds of a pause menu do.</summary>
    public bool PlaysWhilePaused;

    /// <summary>Where in the sound it starts, in seconds.</summary>
    public float From;

    /// <summary>Volume in dB.</summary>
    public float VolumeDb;

    /// <summary>Speed and pitch; 1 is as recorded.</summary>
    public float PitchScale = 1f;

    /// <summary>When a bus has no voice left, the lowest goes first.</summary>
    public int Priority;

    /// <summary>What becomes of the sound while it has no voice.</summary>
    public VirtualMode VirtualMode;

    /// <summary>Beyond this many pixels from the middle of the view it is silent.</summary>
    public float MaxDistance = 2000f;

    /// <summary>How it fades: 1 evenly, higher sooner.</summary>
    public float Attenuation = 1f;

    /// <summary>How far it goes to one side; 0 stays in the middle.</summary>
    public float PanningStrength = 1f;

    internal bool Restart;
    internal int Voice; // its voice in EmitterVoices, from 1

    /// <summary>No sound yet.</summary>
    public AudioEmitter2D()
        : this(default(ResourceHandle<AudioStream>))
    {
    }

    /// <summary>Starts the sound, from the start if it is playing.</summary>
    public void Play()
    {
        Playing = true;
        Restart = true;
    }
}
