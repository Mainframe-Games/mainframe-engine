using MainframeEngine.Audio.Music;

namespace MainframeEngine.Audio;

/// <summary>
/// A <see cref="GranularSound"/> as its voices play it: checked, with decoded recordings and compiled curves. Never changes, so that the audio thread
/// reads it without a lock.
/// </summary>
internal sealed class GranularProgram : AudioSource
{
    /// <summary>More grains a second than this only hum.</summary>
    public const float MaxDensity = 1000f;

    private GranularProgram(string name, Layer[] layers, MusicParameterSet parameters, float duration, uint seed)
        : base(name, 2, 48000, -1) // the rate is only what positions are counted in
    {
        (Layers, Parameters, Duration, Seed) = (layers, parameters, duration, seed);
    }

    public Layer[] Layers { get; }

    /// <summary>Names, ranges and defaults. Each voice has its own values.</summary>
    public MusicParameterSet Parameters { get; }

    /// <summary>Seconds; 0 is endless.</summary>
    public float Duration { get; }

    /// <summary>0: another one for each play.</summary>
    public uint Seed { get; }

    /// <summary>Null when no layer can be heard.</summary>
    public static GranularProgram? Compile(GranularSound sound, out List<string> problems)
    {
        problems = [];
        var infos = new List<MusicParameterInfo>();
        foreach (var p in sound.Parameters)
        {
            if (p is null || string.IsNullOrEmpty(p.Name))
                problems.Add("a parameter has no name; it is ignored.");
            else if (infos.Exists(i => i.Name == p.Name))
                problems.Add($"there are two parameters '{p.Name}'; the second is ignored.");
            else if (infos.Count == GranularSound.MaxParameters)
                problems.Add($"parameter '{p.Name}' is one more than {GranularSound.MaxParameters}; it is ignored.");
            else
                infos.Add(new MusicParameterInfo { Name = p.Name, Min = p.Min, Max = p.Max, Default = p.Default, SeekSpeed = p.SeekSpeed });
        }

        var parameters = new MusicParameterSet(infos);
        var layers = new List<Layer>();
        for (var i = 0; i < sound.Layers.Count; i++)
        {
            if (layers.Count == GranularSound.MaxLayers)
            {
                problems.Add($"it has more than {GranularSound.MaxLayers} layers; the rest are ignored.");
                break;
            }

            if (sound.Layers[i] is { } layer && CompileLayer(layer, i, parameters, problems) is { } compiled)
                layers.Add(compiled);
        }

        if (layers.Count == 0)
            return null;
        var name = string.IsNullOrEmpty(sound.ResourceName) ? "Granular" : sound.ResourceName;
        return new GranularProgram(name, [.. layers], parameters, Finite(sound.Duration, 0f, 3600f, 0f), unchecked((uint)sound.Seed));
    }

    private static Layer? CompileLayer(GranularLayer layer, int index, MusicParameterSet parameters, List<string> problems)
    {
        var clips = new List<Clip>();
        foreach (var stream in layer.Clips)
        {
            var data = stream?.GetSource() switch // a file that does not load is reported by the stream
            {
                AudioClipData clip => clip,
                AudioStreamSource file => AudioClipCache.GetOrDecode(file.Path), // grains start anywhere, so it has to be in memory
                _ => null,
            };
            if (data is null || data.Frames < 2)
            {
                problems.Add($"layer {index}: '{stream?.File ?? stream?.ResourceName}' is no recording that can be cut; it is ignored.");
                continue;
            }

            var start = (int)Math.Clamp(Finite(layer.RegionStart, 0f, 3600f, 0f) * (double)data.SampleRate, 0, data.Frames);
            var end = layer.RegionEnd > 0f ? (int)Math.Clamp(layer.RegionEnd * (double)data.SampleRate, 0, data.Frames) : (int)data.Frames;
            if (end < start + 2)
            {
                problems.Add($"layer {index}: its region is empty in '{data.Path}'; all of it is used.");
                (start, end) = (0, (int)data.Frames);
            }

            clips.Add(new Clip(data.Samples, data.Channels == 2, (int)data.Frames, data.SampleRate, start, end));
        }

        if (clips.Count == 0)
        {
            problems.Add($"layer {index} has no recording; it is silent.");
            return null;
        }

        var curves = new List<Curve>();
        foreach (var curve in layer.Curves)
        {
            var parameter = curve is null ? -1 : parameters.IndexOf(curve.Parameter);
            var points = curve?.Points?.Where(p => float.IsFinite(p.X) && float.IsFinite(p.Y)).ToArray() ?? [];
            if (parameter < 0)
                problems.Add($"layer {index}: a curve is over '{curve?.Parameter}', which is no parameter; it is ignored.");
            else if (points.Length == 0)
                problems.Add($"layer {index}: the {curve!.Target} curve over '{curve.Parameter}' has no points; it is ignored.");
            else
            {
                var target = curve!.Target;
                curves.Add(new Curve(target, parameter, new ParameterCurve([.. points.Select(p => p.X)], [.. points.Select(p => Limit(target, p.Y))],
                    curve.Shape, stepped: false, logarithmic: target == GranularTarget.Cutoff)));
            }
        }

        var cutoff = Finite(layer.CutoffHz, MusicCurve.MinCutoffHz, MusicCurve.MaxCutoffHz, MusicCurve.MaxCutoffHz);
        return new Layer([.. clips], [.. curves])
        {
            Density = Finite(layer.Density, 0f, MaxDensity, 0f),
            TimingRandomness = Finite(layer.TimingRandomness, 0f, 1f, 0f),
            Length = Finite(layer.LengthMs, 1f, 2000f, 100f) / 1000f,
            LengthRandomness = Finite(layer.LengthRandomness, 0f, 1f, 0f),
            Fade = Finite(layer.Fade, 0.01f, 1f, 1f),
            Pitch = Finite(layer.Pitch, -48f, 48f, 0f),
            PitchSpread = Finite(layer.PitchSpread, 0f, 24f, 0f),
            VolumeDb = Finite(layer.VolumeDb, AudioMath.SilenceDb, 24f, 0f),
            VolumeSpreadDb = Finite(layer.VolumeSpreadDb, 0f, 60f, 0f),
            StereoSpread = Finite(layer.StereoSpread, 0f, 1f, 0f),
            CutoffHz = cutoff,
            Filtered = cutoff < MusicCurve.MaxCutoffHz || curves.Exists(c => c.Target == GranularTarget.Cutoff),
        };
    }

    private static float Limit(GranularTarget target, float y) => target switch
    {
        GranularTarget.Volume => Math.Clamp(y, AudioMath.SilenceDb, 24f),
        GranularTarget.Pitch => Math.Clamp(y, -48f, 48f),
        GranularTarget.Cutoff => Math.Clamp(y, MusicCurve.MinCutoffHz, MusicCurve.MaxCutoffHz),
        _ => Math.Clamp(y, 0f, 100f),
    };

    private static float Finite(float value, float min, float max, float otherwise) => float.IsFinite(value) ? Math.Clamp(value, min, max) : otherwise;

    /// <summary>A recording, with the frames that grains are cut from.</summary>
    public readonly record struct Clip(float[] Samples, bool Stereo, int Frames, int SampleRate, int Start, int End);

    public readonly record struct Curve(GranularTarget Target, int Parameter, ParameterCurve Values);

    public sealed class Layer(Clip[] clips, Curve[] curves)
    {
        public readonly Clip[] Clips = clips;
        public readonly Curve[] Curves = curves;

        public float Density { get; init; }
        public float TimingRandomness { get; init; }
        public float Length { get; init; } // seconds
        public float LengthRandomness { get; init; }
        public float Fade { get; init; }
        public float Pitch { get; init; }
        public float PitchSpread { get; init; }
        public float VolumeDb { get; init; }
        public float VolumeSpreadDb { get; init; }
        public float StereoSpread { get; init; }
        public float CutoffHz { get; init; }
        public bool Filtered { get; init; }
    }
}
