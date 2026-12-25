using System.Runtime.InteropServices;

namespace MainframeEngine.SteamAudio;

/// <summary>
/// Places sounds in 3D for headphones, with the head-related transfer function (HRTF) that comes with Steam Audio (docs/audio/steam-audio.md):
/// <c>audio.Spatializer = new SteamAudioSpatializer();</c>. On loudspeakers it sounds hollow, so leave it to the player.
/// </summary>
public sealed unsafe class SteamAudioSpatializer : AudioSpatializer
{
    private readonly Dictionary<int, nint> _hrtfs = []; // by sample rate
    private nint _context;

    /// <summary>Loads Steam Audio.</summary>
    /// <exception cref="InvalidOperationException">Its library is not there for this platform, or does not start.</exception>
    public SteamAudioSpatializer()
    {
        var settings = new Phonon.ContextSettings
        {
            Version = Phonon.Version,
            Simd = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? Phonon.SimdNeon : Phonon.SimdAvx2, // the most it may use
        };
        nint context;
        try
        {
            Check(Phonon.ContextCreate(&settings, &context), "start");
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new InvalidOperationException($"Steam Audio's library is not there for {RuntimeInformation.RuntimeIdentifier}: {e.Message}", e);
        }

        _context = context;
    }

    /// <summary>Goes between the directions that were measured instead of to the nearest one, for smoother moves. Costs about twice as much. Set it before the first sound. It does nothing on macOS, which always takes the nearest one.</summary>
    public bool Interpolate { get; init; } = true;

    /// <inheritdoc/>
    public override AudioSpatialVoice CreateVoice(int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_context == 0, this);
        var audio = new Phonon.AudioSettings { SampleRate = sampleRate, FrameSize = BinauralVoice.Frames };
        if (!_hrtfs.TryGetValue(sampleRate, out var hrtf))
        {
            var settings = new Phonon.HrtfSettings { Volume = 1f };
            Check(Phonon.HrtfCreate(_context, &audio, &settings, &hrtf), "load its HRTF");
            _hrtfs[sampleRate] = hrtf;
        }

        nint effect;
        Check(Phonon.BinauralEffectCreate(_context, &audio, &hrtf, &effect), "make a voice");
        // Between directions, 4.8.1 for macOS loses the time by which one ear hears a sound before the other (SteamAudioTests).
        return new BinauralVoice(effect, hrtf, Interpolate && !OperatingSystem.IsMacOS());
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        foreach (var each in _hrtfs.Values)
        {
            var hrtf = each;
            Phonon.HrtfRelease(&hrtf);
        }

        _hrtfs.Clear();
        var context = _context;
        _context = 0;
        if (context != 0)
            Phonon.ContextRelease(&context);
        base.Dispose(disposing);
    }

    private static void Check(int error, string what)
    {
        if (error != 0)
            throw new InvalidOperationException($"Steam Audio could not {what} (error {error}).");
    }
}
