using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using System.Numerics;
using System.Text;

namespace MainframeEngine.Studio.Daw;

// Something that is hit.
internal sealed partial class SoundPanel
{
    private static readonly string[] s_recordings = ["*.wav", "*.ogg", "*.mp3", "*.flac"];

    private readonly TonesCanvas _tones = new();
    private readonly HitPad _hits = new();
    private int _tone = -1;
    private float _hitImpulse = 10f;
    private float _hitEdge = 0.7f;
    private bool _isToneMoved;

    internal TonesCanvas Tones => _tones;

    internal HitPad Pad => _hits;

    private (string Row, string Try, string Structure) FillImpact(ImpactSound sound)
    {
        var isOwn = sound.Modes.Count > 0;
        if (_tone >= sound.Modes.Count)
            _tone = -1;
        _tones.Tones.Clear();
        if (isOwn)
        {
            foreach (var mode in sound.Modes)
                _tones.Tones.Add(new TonesCanvas.Tone(mode.Frequency * Scale, mode.Decay / Scale, mode.Gain));
        }
        else if (sound.GetSource() is ImpactProgram program)
        {
            foreach (var mode in program.Modes)
                _tones.Tones.Add(new TonesCanvas.Tone(mode.Frequency / program.Size, mode.Decay * program.Size, mode.Gain / program.Modes[0].Gain));
        }

        (_tones.IsOwn, _tones.Selected, _hits.Size) = (isOwn, _tone, sound.Size);

        var row = new StringBuilder("<span class=\"label\">Material</span>");
        foreach (var material in Enum.GetValues<ImpactMaterial>())
            Button(row, "sound.material:" + material, material.ToString(), !isOwn && sound.Material == material, isOwn ? $"{material} — instead of its own tones" : null);
        row.Append("<span class=\"gap\"></span><span class=\"label\">Its own tones</span>");
        if (!isOwn)
            Button(row, "sound.own", "Edit Them", tip: "Makes the tones of the material its own, to be changed one by one");
        Button(row, "sound.fit", "From a Recording…", tip: "Finds the tones in the recording of one hit");
        if (isOwn)
            row.Append("<span class=\"label\">Drag a tone · double-click adds or removes one</span>");
        return (row.ToString(), "<span class=\"label\">Hit it · the size of the object to the right, how hard upwards</span>", $"{isOwn} {_tone >= 0}");
    }

    private void ImpactKnobs()
    {
        var knobs = _knobs.All;
        knobs.Add(new SoundKnob(new BuiltinParam("size", "Size", "m", 0.01f, 20f, 1f, ParamCurve.Log, Group: "Object"), () => _sound!.Impact!.Size, SetSize));
        knobs.Add(new SoundKnob(new BuiltinParam("full", "Full Impulse", "kg m/s", 0.01f, 10000f, 10f, ParamCurve.Log, Group: "Object"), () => _sound!.Impact!.FullImpulse, v => _sound!.Impact!.FullImpulse = v));
        if (_sound!.Impact!.Modes.Count > 0)
        {
            knobs.Add(new SoundKnob(new BuiltinParam("click", "Click", "pct", 0f, 1f, 0.3f, Group: "Own Tones"), () => _sound!.Impact!.Click, v => _sound!.Impact!.Click = v));
            knobs.Add(new SoundKnob(new BuiltinParam("bright", "Brightness", "Hz", 100f, 20000f, 4000f, ParamCurve.Log, Group: "Own Tones"), () => _sound!.Impact!.BrightnessHz, v => _sound!.Impact!.BrightnessHz = v));
        }

        if (_tone >= 0)
        {
            knobs.Add(new SoundKnob(new BuiltinParam("hz", "Pitch", "Hz", 20f, 20000f, 440f, ParamCurve.Log, Group: "Tone"), () => (Mode?.Frequency ?? 0f) * Scale, v => Mode!.Frequency = v / Scale));
            knobs.Add(new SoundKnob(new BuiltinParam("decay", "Rings For", "s", 0.005f, 20f, 0.5f, ParamCurve.Log, Group: "Tone"), () => (Mode?.Decay ?? 0f) / Scale, v => Mode!.Decay = v * Scale));
            knobs.Add(new SoundKnob(new BuiltinParam("gain", "Gain", "pct", 0f, 1f, 1f, Group: "Tone"), () => Mode?.Gain ?? 0f, v => Mode!.Gain = v));
        }

        knobs.Add(new SoundKnob(new BuiltinParam("impulse", "Impulse", "kg m/s", 0.01f, 10000f, 10f, ParamCurve.Log, Group: "Hit"), () => _hitImpulse, SetImpulse, IsEdit: false));
        knobs.Add(new SoundKnob(new BuiltinParam("edge", "Edge", "pct", 0f, 1f, 0.7f, Group: "Hit"), () => _hitEdge, v => _hitEdge = v, IsEdit: false));
    }

    private ImpactMode? Mode => _sound?.Impact is { } impact && (uint)_tone < (uint)impact.Modes.Count ? impact.Modes[_tone] : null;

    // From the object that the tones are of to one of the sound's size, which is what is shown.
    private float Scale => _sound?.Impact is { Size: > 0f } sound ? sound.ModesSize / sound.Size : 1f;

    private void SetSize(float size)
    {
        _sound!.Impact!.Size = size;
        if (_hits.Last is { } last)
            _hits.Last = (size, last.Force);
    }

    private void SetImpulse(float impulse)
    {
        _hitImpulse = impulse;
        if (_sound?.Impact is { } impact)
            _hits.Last = (_hits.Last?.Size ?? impact.Size, impulse / impact.FullImpulse);
        _pad.IsDirty = true;
    }

    private void Hit(ImpactSound sound, (float Size, float Force) hit)
    {
        _hits.Last = hit;
        _hitImpulse = hit.Force * sound.FullImpulse;
        _pad.IsDirty = true;
        Audio?.PlayImpact(sound, new ImpactHit(_hitImpulse) { Size = hit.Size, Edge = _hitEdge }, Bus, whilePaused: true);
    }

    private void PressImpact(ImpactSound sound, bool isMain, Vector2 point)
    {
        if (!isMain)
        {
            Hit(sound, _hits.At(point));
            return;
        }

        if (sound.Modes.Count == 0)
            return;
        _tone = _tones.Find(point);
        Touch();
    }

    private void MoveTone(bool isMain, Vector2 point)
    {
        if (!isMain || Mode is not { } mode)
            return;
        _isToneMoved = true;
        _sound!.Edit("Move Tone", () =>
        {
            mode.Frequency = MathF.Round(_tones.Hz(point.X) / Scale, 1);
            mode.Gain = MathF.Round(_tones.Gain(point.Y), 4);
        }, DragKey);
    }

    private void ToggleTone(ImpactSound sound, Vector2 point)
    {
        if (sound.Modes.Count == 0)
            return;
        if (_tones.Find(point) is >= 0 and var found)
        {
            _tone = found;
            DeleteTone(sound);
        }
        else if (sound.Modes.Count < ImpactSound.MaxModes)
        {
            _sound!.Edit("Add Tone", () => sound.Modes.Add(new ImpactMode(MathF.Round(_tones.Hz(point.X) / Scale, 1), 0.3f * Scale, MathF.Round(_tones.Gain(point.Y), 4))));
            _tone = sound.Modes.Count - 1;
        }
    }

    // The last one stays: without any it is that of the material again.
    private void DeleteTone(ImpactSound sound)
    {
        if (Mode is null || sound.Modes.Count < 2)
            return;
        _sound!.Edit("Delete Tone", () => sound.Modes.RemoveAt(_tone));
        _tone = -1;
    }

    private void RunImpact(ImpactSound sound, string name, string argument)
    {
        switch (name)
        {
            case "sound.material":
                _sound!.Edit("Set Material", () =>
                {
                    sound.Material = Enum.Parse<ImpactMaterial>(argument);
                    sound.Modes = [];
                });
                Play();
                break;
            case "sound.own" when sound.Modes.Count == 0 && sound.GetSource() is ImpactProgram program:
                _sound!.Edit("Edit Tones", () =>
                {
                    (sound.ModesSize, sound.Click, sound.BrightnessHz) = (sound.Size, program.Click, program.BrightnessHz);
                    sound.Modes = [.. program.Modes.Select(m => new ImpactMode(MathF.Round(m.Frequency / sound.Size, 1), MathF.Round(m.Decay * sound.Size, 4), MathF.Round(m.Gain / program.Modes[0].Gain, 4)))];
                });
                break;
            case "sound.fit":
                Daw.Files.Show(new FilePickerModel(FilePickerMode.Open, Path.GetDirectoryName(_sound!.FilePath)!, s_recordings), "The Recording of One Hit", "Find the Tones", Fit);
                break;
        }
    }

    /// <summary>Takes the tones of a recorded hit on an object of the size that the sound has.</summary>
    internal void Fit(string recording) => Guard($"No tones came out of {Path.GetFileName(recording)}", () =>
    {
        var sound = _sound!.Impact!;
        var clip = AudioClipData.Decode(recording);
        var mono = new float[clip.Frames];
        for (var i = 0; i < clip.Samples.Length; i++)
            mono[i / clip.Channels] += clip.Samples[i] / clip.Channels;
        var fit = ModeFit.Of(mono, clip.SampleRate, new ModeFitOptions(sound.Size, sound.FullImpulse));
        _sound.Edit("Tones from a Recording", () =>
            (sound.Modes, sound.ModesSize, sound.Click, sound.BrightnessHz) = (fit.Sound.Modes, fit.Sound.ModesSize, fit.Sound.Click, fit.Sound.BrightnessHz));
        _tone = -1;
        Daw.Say(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{fit.Sound.Modes.Count} tones have {fit.Explained * 100:0} % of the hit in {Path.GetFileName(recording)}"));
        Hit(sound, (sound.Size, 1f));
    });
}
