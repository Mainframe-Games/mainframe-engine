using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using System.Globalization;
using System.Numerics;
using System.Text;

namespace MainframeEngine.Studio.Daw;

// A texture made of grains.
internal sealed partial class SoundPanel
{
    private readonly RegionCanvas _region = new();
    private readonly GrainCurveCanvas _grainCurve = new();
    private readonly Dictionary<string, float> _values = new(StringComparer.Ordinal); // of the parameters, as they are tried
    private int _layer;
    private int _clip;
    private int _curve;
    private int _point = -1;
    private int _edge; // of the region that is dragged: 1 the start, 2 the end

    internal RegionCanvas Region => _region;

    internal GrainCurveCanvas GrainCurve => _grainCurve;

    private GranularLayer? Layer => _sound?.Granular is { } sound && (uint)_layer < (uint)sound.Layers.Count ? sound.Layers[_layer] : null;

    private GranularCurve? Curve => Layer is { } layer && (uint)_curve < (uint)layer.Curves.Count ? layer.Curves[_curve] : null;

    private float ValueOf(GranularParameter parameter) => _values.TryGetValue(parameter.Name, out var value) ? Math.Clamp(value, parameter.Min, MathF.Max(parameter.Min, parameter.Max)) : parameter.Default;

    private void SendValues(AudioServer audio, GranularSound? sound)
    {
        if (sound is null)
            return;
        foreach (var parameter in sound.Parameters)
            audio.SetParameter(_voice, parameter.Name, ValueOf(parameter));
    }

    private (string Row, string Try, string Structure) FillGranular(GranularSound sound)
    {
        _layer = Math.Clamp(_layer, 0, Math.Max(0, sound.Layers.Count - 1));
        var layer = Layer;
        _clip = Math.Clamp(_clip, 0, Math.Max(0, (layer?.Clips.Count ?? 0) - 1));
        _curve = Math.Clamp(_curve, 0, Math.Max(0, (layer?.Curves.Count ?? 0) - 1));
        ShowClip(layer);
        ShowCurve(sound);

        var row = new StringBuilder("<span class=\"label\">Layer</span>");
        for (var i = 0; i < sound.Layers.Count; i++)
            Button(row, "sound.layer:" + Number(i), Number(i + 1), i == _layer);
        if (sound.Layers.Count < GranularSound.MaxLayers)
            Button(row, "sound.layer_add", "+", tip: "Another layer, heard together with the others");
        if (sound.Layers.Count > 1)
            Button(row, "sound.layer_remove", "Remove", tip: "Removes this layer");
        row.Append("<span class=\"gap\"></span><span class=\"label\">Recordings</span>");
        for (var i = 0; i < (layer?.Clips.Count ?? 0); i++)
            Button(row, "sound.clip:" + Number(i), NameOf(layer!.Clips[i]), i == _clip);
        if (layer is not null)
            Button(row, "sound.clip_add", "Add…", tip: "Each grain is cut from any of the layer's recordings");
        if (layer?.Clips.Count > 0)
            Button(row, "sound.clip_remove", "Remove", tip: "Takes this recording out of the layer; the file stays");
        if (_region.Clip is not null)
            row.Append("<span class=\"gap\"></span><span class=\"label\">Drag the edges of the part that grains are cut from</span>");

        var attempt = new StringBuilder("<span class=\"label\">Parameters</span>");
        for (var i = 0; i < sound.Parameters.Count; i++)
            Button(attempt, "sound.parameter:" + Number(i), sound.Parameters[i].Name, tip: "Change or remove it");
        if (sound.Parameters.Count < GranularSound.MaxParameters)
            Button(attempt, "sound.parameter_add", "+", tip: "Another parameter that the game can set");
        attempt.Append("<span class=\"gap\"></span><span class=\"label\">Curves of layer ").Append(Number(_layer + 1)).Append("</span>");
        for (var i = 0; i < (layer?.Curves.Count ?? 0); i++)
            Button(attempt, "sound.curve:" + Number(i), $"{layer!.Curves[i].Target} over {layer.Curves[i].Parameter}", i == _curve);
        if (layer is not null && sound.Parameters.Count > 0)
            Button(attempt, "sound.curve_menu", "+", tip: "Has a parameter move something of this layer");
        if (Curve is { } curve)
        {
            Button(attempt, "sound.curve_shape", curve.Shape.ToString(), tip: "Between two points: a straight line, or a smooth one");
            Button(attempt, "sound.curve_remove", "Remove", tip: "Removes this curve");
        }

        var structure = string.Join('|', sound.Parameters.Select(static p => string.Create(CultureInfo.InvariantCulture, $"{p.Name} {p.Min} {p.Max} {p.Default}")));
        return (row.ToString(), attempt.ToString(), $"{_layer} {layer is null} {structure}");
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string NameOf(AudioStream? clip) => Path.GetFileNameWithoutExtension(clip?.ResourcePath ?? clip?.File ?? "") is { Length: > 0 } name ? name : "?";

    private void ShowClip(GranularLayer? layer)
    {
        var clip = layer is not null && _clip < layer.Clips.Count ? layer.Clips[_clip] : null;
        _region.Clip = clip?.GetSource() switch
        {
            AudioClipData data => data,
            AudioStreamSource file => AudioClipCache.GetOrDecode(file.Path),
            _ => null,
        };
        _region.Notice = clip is null ? "Add a recording of 1 to 10 seconds: grains are cut from it" : $"{NameOf(clip)} cannot be read: {clip.LoadError}";
        _region.Start = layer?.RegionStart ?? 0f;
        _region.End = layer is { RegionEnd: > 0f } ? layer.RegionEnd : _region.Seconds;
    }

    private void ShowCurve(GranularSound sound)
    {
        var parameter = Curve is { } curve ? sound.Parameters.Find(p => p.Name == curve.Parameter) : null;
        _grainCurve.Show(Curve, parameter);
        _grainCurve.Value = parameter is null ? 0f : ValueOf(parameter);
        _grainCurve.Notice = sound.Parameters.Count == 0 ? "Add a parameter, such as the speed of the wind, for the game to set"
            : Curve is null ? "Add a curve, to have a parameter move the volume, density, length, pitch or cutoff of this layer"
            : parameter is null ? $"The sound has no parameter '{Curve.Parameter}'" : "";
    }

    private void GranularKnobs()
    {
        var knobs = _knobs.All;
        foreach (var parameter in _sound!.Granular!.Parameters)
        {
            if (parameter.Max <= parameter.Min)
                continue;
            knobs.Add(new SoundKnob(new BuiltinParam(parameter.Name, parameter.Name, "", parameter.Min, parameter.Max, parameter.Default, Group: "Try It"),
                () => _sound?.Granular?.Parameters.Find(p => p.Name == parameter.Name) is { } now ? ValueOf(now) : 0f, v => SetValue(parameter.Name, v), IsEdit: false));
        }

        knobs.Add(new SoundKnob(new BuiltinParam("duration", "Duration", "s", 0f, 10f, 0f, Group: "Sound"), () => _sound!.Granular!.Duration, v => _sound!.Granular!.Duration = v, Tip: "at 0 it goes on until it is stopped"));
        if (Layer is null)
            return;
        Add("Density", "/s", 0.5f, 400f, 20f, ParamCurve.Log, "Grains", static l => l.Density, static (l, v) => l.Density = v);
        Add("Timing", "pct", 0f, 1f, 0.5f, ParamCurve.Linear, "Grains", static l => l.TimingRandomness, static (l, v) => l.TimingRandomness = v);
        Add("Length", "ms", 2f, 2000f, 100f, ParamCurve.Log, "Grains", static l => l.LengthMs, static (l, v) => l.LengthMs = v);
        Add("Length ±", "pct", 0f, 1f, 0.25f, ParamCurve.Linear, "Grains", static l => l.LengthRandomness, static (l, v) => l.LengthRandomness = v);
        Add("Fade", "pct", 0.01f, 1f, 1f, ParamCurve.Linear, "Grains", static l => l.Fade, static (l, v) => l.Fade = v);
        Add("Pitch", "st", -48f, 48f, 0f, ParamCurve.Linear, "Tone", static l => l.Pitch, static (l, v) => l.Pitch = v);
        Add("Pitch ±", "st", 0f, 24f, 0f, ParamCurve.Linear, "Tone", static l => l.PitchSpread, static (l, v) => l.PitchSpread = v);
        Add("Cutoff", "Hz", 20f, 20000f, 20000f, ParamCurve.Log, "Tone", static l => l.CutoffHz, static (l, v) => l.CutoffHz = v);
        Add("Volume", "dB", -60f, 24f, 0f, ParamCurve.Linear, "Level", static l => l.VolumeDb, static (l, v) => l.VolumeDb = v);
        Add("Volume −", "dB", 0f, 60f, 0f, ParamCurve.Linear, "Level", static l => l.VolumeSpreadDb, static (l, v) => l.VolumeSpreadDb = v);
        Add("Stereo", "pct", 0f, 1f, 0f, ParamCurve.Linear, "Level", static l => l.StereoSpread, static (l, v) => l.StereoSpread = v);

        void Add(string name, string unit, float min, float max, float start, ParamCurve scale, string group, Func<GranularLayer, float> get, Action<GranularLayer, float> set) =>
            knobs.Add(new SoundKnob(new BuiltinParam(name, name, unit, min, max, start, scale, Group: group), () => Layer is { } layer ? get(layer) : 0f, v => set(Layer!, v)));
    }

    /// <summary>What a game would set.</summary>
    internal void SetValue(string parameter, float value)
    {
        _values[parameter] = value;
        Audio?.SetParameter(_voice, parameter, value);
        if (_grainCurve.Parameter?.Name == parameter)
            _grainCurve.Value = value;
        _pad.IsDirty = true;
    }

    // ── The mouse ──────────────────────────────────────────────────────────────

    private void PressGranular(bool isMain, Vector2 point)
    {
        if (!isMain)
        {
            _point = _grainCurve.Find(point);
            return;
        }

        // The nearer edge comes to the mouse.
        if (_region.Clip is null)
            return;
        _edge = MathF.Abs(point.X - _region.X(_region.Start)) < MathF.Abs(point.X - _region.X(_region.End)) ? 1 : 2;
        MoveGranular(isMain, point);
    }

    private void MoveGranular(bool isMain, Vector2 point)
    {
        if (isMain && _edge != 0 && Layer is not null)
        {
            const float shortest = 0.01f;
            var at = MathF.Round(_region.SecondsAt(point.X), 3);
            _sound!.Edit("Set Region", () =>
            {
                if (_edge == 1)
                    Layer!.RegionStart = MathF.Max(0f, MathF.Min(at, _region.End - shortest));
                else
                    Layer!.RegionEnd = at >= _region.Seconds - shortest ? 0f : MathF.Max(at, _region.Start + shortest); // 0 is the end
            }, DragKey);
        }
        else if (!isMain && _point >= 0 && Curve is not null && _grainCurve.Parameter is not null)
        {
            // Between its neighbours, so that they stay in order.
            var to = _grainCurve.ValueAt(point);
            _sound!.Edit("Move Point", () =>
            {
                var points = (Vector2[])Curve!.Points.Clone();
                if (_point > 0)
                    to.X = MathF.Max(to.X, points[_point - 1].X);
                if (_point < points.Length - 1)
                    to.X = MathF.Min(to.X, points[_point + 1].X);
                points[_point] = to;
                Curve.Points = points;
            }, DragKey);
        }
    }

    private void TogglePoint(Vector2 point)
    {
        if (Curve is not { } curve || _grainCurve.Parameter is null)
            return;
        var found = _grainCurve.Find(point);
        if (found >= 0 && curve.Points.Length > 1)
            _sound!.Edit("Delete Point", () => curve.Points = [.. curve.Points.Where((_, i) => i != found)]);
        else if (found < 0)
            _sound!.Edit("Add Point", () => curve.Points = [.. curve.Points.Append(_grainCurve.ValueAt(point)).OrderBy(static p => p.X)]);
    }

    // ── Buttons ────────────────────────────────────────────────────────────────

    private void RunGranular(GranularSound sound, string name, string argument)
    {
        var layer = Layer;
        switch (name)
        {
            case "sound.layer": (_layer, _clip, _curve) = (Index(argument), 0, 0); Touch(); break;
            case "sound.layer_add" when sound.Layers.Count < GranularSound.MaxLayers:
                _sound!.Edit("Add Layer", () => sound.Layers.Add(new GranularLayer()));
                (_layer, _clip, _curve) = (sound.Layers.Count - 1, 0, 0);
                break;
            case "sound.layer_remove" when sound.Layers.Count > 1: _sound!.Edit("Remove Layer", () => sound.Layers.RemoveAt(_layer)); break;
            case "sound.clip": _clip = Index(argument); Touch(); break;
            case "sound.clip_add" when layer is not null:
                Daw.Files.Show(new FilePickerModel(FilePickerMode.Open, Path.GetDirectoryName(_sound!.FilePath)!, s_recordings), "Add a Recording", "Add", AddClip);
                break;
            case "sound.clip_remove" when layer?.Clips.Count > 0: _sound!.Edit("Remove Recording", () => layer.Clips.RemoveAt(_clip)); break;
            case "sound.curve": _curve = Index(argument); Touch(); break;
            case "sound.curve_menu": CurveMenu(sound); break;
            case "sound.curve_add" when layer is not null: AddCurve(sound, layer, argument); break;
            case "sound.curve_shape" when Curve is { } curve:
                _sound!.Edit("Set Shape", () => curve.Shape = curve.Shape == MusicCurveShape.Linear ? MusicCurveShape.Smooth : MusicCurveShape.Linear);
                break;
            case "sound.curve_remove" when Curve is not null: _sound!.Edit("Remove Curve", () => layer!.Curves.RemoveAt(_curve)); break;
            case "sound.parameter_add": AskForParameter(null); break;
            case "sound.parameter": AskForParameter(sound.Parameters[Index(argument)]); break;
        }
    }

    private static int Index(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>Has grains cut from another recording of the project.</summary>
    internal void AddClip(string path) => Guard($"Could not add {Path.GetFileName(path)}", () =>
    {
        if (Layer is not { } layer)
            return;
        var full = Path.GetFullPath(path);
        var content = Path.Combine(Daw.ProjectRoot, AssetDatabase.ContentFolder) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(content, StringComparison.Ordinal))
            throw new InvalidOperationException($"The game can only play recordings that are in the project's {AssetDatabase.ContentFolder} folder.");
        var clip = ResourceLoader.Load<AudioStream>(full);
        _sound!.Edit("Add Recording", () => layer.Clips.Add(clip));
        _clip = layer.Clips.Count - 1;
    });

    private void CurveMenu(GranularSound sound)
    {
        var items = new List<MenuItem>();
        foreach (var parameter in sound.Parameters)
        {
            items.Add(MenuItem.Header("Over " + parameter.Name));
            foreach (var target in Enum.GetValues<GranularTarget>())
                items.Add(new MenuItem(target.ToString(), $"sound.curve_add:{target} {parameter.Name}"));
        }

        var mouse = Daw.Mouse;
        Daw.Popup.Show(items, mouse.X, mouse.Y, Daw.Execute);
    }

    private void AddCurve(GranularSound sound, GranularLayer layer, string argument)
    {
        var split = argument.IndexOf(' ', StringComparison.Ordinal);
        var target = Enum.Parse<GranularTarget>(argument[..split]);
        if (sound.Parameters.Find(p => p.Name == argument[(split + 1)..]) is not { } parameter)
            return;
        var neutral = GrainCurveCanvas.NeutralOf(target);
        _sound!.Edit("Add Curve", () => layer.Curves.Add(new GranularCurve { Parameter = parameter.Name, Target = target, Points = [new(parameter.Min, neutral), new(parameter.Max, neutral)] }));
        _curve = layer.Curves.Count - 1;
    }

    private void AskForParameter(GranularParameter? parameter)
    {
        var input = parameter is null ? "speed 0 1 0" : string.Create(CultureInfo.InvariantCulture, $"{parameter.Name} {parameter.Min} {parameter.Max} {parameter.Default}");
        Daw.Message.Show(new MessageRequest
        {
            Title = parameter is null ? "New Parameter" : "Parameter " + parameter.Name,
            Message = "Its name, the lowest and the highest value, and the one it has until the game sets it:",
            Input = input,
            Icon = "adjustments-alt",
            Buttons = parameter is null ? ["Add", "Cancel"] : ["Change", "Remove", "Cancel"],
            Callback = (button, text) => Guard("Could not change the parameter", () =>
            {
                if (button == 0)
                    SetParameter(parameter?.Name, text);
                else if (button == 1 && parameter is not null)
                    RemoveParameter(parameter.Name);
            }),
        });
    }

    /// <summary>Adds a parameter, or changes one, whose curves go with it.</summary>
    /// <param name="existing">Its name until now; null for a new one.</param>
    /// <param name="text">Name, minimum, maximum and default.</param>
    internal void SetParameter(string? existing, string text)
    {
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var numbers = new float[3];
        var isRight = parts.Length == 4;
        for (var i = 0; isRight && i < 3; i++)
            isRight = float.TryParse(parts[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) && float.IsFinite(numbers[i]);
        if (!isRight || numbers[1] <= numbers[0])
            throw new InvalidOperationException("It takes a name and three numbers, the second above the first, such as: speed 0 1 0.3");
        var sound = _sound!.Granular!;
        var name = parts[0];
        if (name != existing && sound.Parameters.Exists(p => p.Name == name))
            throw new InvalidOperationException($"There is a parameter '{name}' already.");
        _sound.Edit(existing is null ? "Add Parameter" : "Change Parameter", () =>
        {
            var parameter = sound.Parameters.Find(p => p.Name == existing);
            if (parameter is null)
                sound.Parameters.Add(parameter = new GranularParameter());
            (parameter.Name, parameter.Min, parameter.Max, parameter.Default) = (name, numbers[0], numbers[1], Math.Clamp(numbers[2], numbers[0], numbers[1]));
            foreach (var curve in sound.Layers.SelectMany(static l => l.Curves).Where(c => existing is not null && c.Parameter == existing))
                curve.Parameter = name;
        });
        if (existing is not null && existing != name)
            _values.Remove(existing);
    }

    private void RemoveParameter(string name)
    {
        var sound = _sound!.Granular!;
        _sound.Edit("Remove Parameter", () =>
        {
            sound.Parameters.RemoveAll(p => p.Name == name);
            foreach (var layer in sound.Layers)
                layer.Curves.RemoveAll(c => c.Parameter == name);
        });
    }
}
