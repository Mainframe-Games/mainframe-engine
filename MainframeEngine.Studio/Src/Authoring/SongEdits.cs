using System.Text.Json;
using MainframeEngine.Audio.Music;

namespace MainframeEngine.Studio;

/// <summary>What one edit made that later edits, or whoever sent them, need the name of.</summary>
/// <param name="Edit">The edit's index.</param>
/// <param name="Kind"><c>track</c>, <c>clip</c>, <c>insert</c>, <c>section</c>, <c>marker</c>, <c>layer</c>, <c>parameter</c>, <c>curve</c> or <c>transition</c>.</param>
/// <param name="Id">Its id, or its index for what has none.</param>
public readonly record struct SongEditCreated(int Edit, string Kind, string Id);

/// <summary>
/// Edits of a song as data (<c>mfe music edit</c>, docs/audio/studio-cli.md#edits): a JSON list of objects with an <c>op</c>, made through
/// <see cref="SongDocument"/>, so they are clamped, undone and written like edits in the view. A property an edit does not know is an error, and so is
/// a track, clip or section that is not there. Nothing is saved here; after a <see cref="SongEditException"/> the document holds the edits
/// before the failed one, and the caller drops it (or undoes them).
/// </summary>
public static class SongEdits
{
    /// <summary>Makes every edit of <paramref name="edits"/>: a list, or an object with a list <c>ops</c>.</summary>
    /// <param name="projectRoot">Where <c>preset</c> finds the project's own synth presets; null: only the factory's.</param>
    /// <param name="plugins">What <c>plugin</c> finds; null for <see cref="PluginCatalog.Current"/>.</param>
    public static IReadOnlyList<SongEditCreated> Apply(SongDocument document, JsonElement edits, string? projectRoot = null, PluginCatalog? plugins = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (edits.ValueKind == JsonValueKind.Object && edits.TryGetProperty("ops", out var list))
            edits = list;
        if (edits.ValueKind != JsonValueKind.Array)
            throw new SongEditException("The edits are a list of objects, or an object with a list \"ops\".");
        var created = new List<SongEditCreated>();
        var index = 0;
        foreach (var element in edits.EnumerateArray())
        {
            var op = "?";
            try
            {
                var reader = new SongEditReader(element, document.Song);
                op = reader.String("op");
                new Edit(document, reader, projectRoot, plugins, (kind, id) => created.Add(new SongEditCreated(index, kind, id))).Run(op);
            }
            catch (Exception e) when (e is SongEditException or ArgumentException or InvalidOperationException)
            {
                throw new SongEditException($"Edit {index} ({op}): {Reason(e)}.", e);
            }

            index++;
        }

        return created;
    }

    // Without the "(Parameter 'x')" of an argument exception, which names a parameter of the method and not the edit's.
    private static string Reason(Exception e)
    {
        var message = e.Message;
        if (e is ArgumentException { ParamName: { } name })
            message = message.Replace($" (Parameter '{name}')", "", StringComparison.Ordinal);
        return message.TrimEnd('.');
    }

    private readonly struct Edit(SongDocument document, SongEditReader read, string? projectRoot, PluginCatalog? plugins, Action<string, string> created)
    {
        private const string MasterName = "master";

        private Song Song => document.Song;

        public void Run(string op)
        {
            switch (op)
            {
                case "setSong": SetSong(); break;
                case "addTrack": AddTrack(); break;
                case "setTrack": SetTrack(Track(), index: read.Int("index")); break;
                case "removeTrack": Then(Track(), document.RemoveTrack); break;
                case "addInsert": AddInsert(); break;
                case "setInsert": SetInsert(); break;
                case "removeInsert": RemoveInsert(); break;
                case "addClip": AddClip(); break;
                case "setClip": SetClip(); break;
                case "copyClip": CopyClip(); break;
                case "removeClip": RemoveClip(); break;
                case "setNotes": SetNotes(); break;
                case "addNotes": AddNotes(); break;
                case "removeNotes": RemoveNotes(); break;
                case "moveNotes": MoveNotes(); break;
                case "quantizeNotes": QuantizeNotes(); break;
                case "setAdaptive": SetAdaptive(); break;
                case "removeAdaptive": Done(); document.DisableAdaptive(); break;
                case "addSection": AddSection(); break;
                case "setSection": SetSection(Section(read.String("section"))); break;
                case "removeSection": Then(Section(read.String("section")), document.RemoveSection); break;
                case "addMarker": AddMarker(); break;
                case "setMarker": SetMarker(Marker(read.String("marker"))); break;
                case "removeMarker": Then(Marker(read.String("marker")), document.RemoveMarker); break;
                case "addLayer": AddLayer(); break;
                case "setLayer": SetLayer(Layer(read.String("layer"))); break;
                case "removeLayer": Then(Layer(read.String("layer")), document.RemoveLayer); break;
                case "addParameter": AddParameter(); break;
                case "setParameter": EditParameter(); break;
                case "removeParameter": Then(Parameter(read.String("parameter")), document.RemoveParameter); break;
                case "addCurve": AddCurve(); break;
                case "setCurve": SetCurve(); break;
                case "removeCurve": Then(Item(Adaptive.Curves, "curve"), document.RemoveCurve); break;
                case "addTransition": AddTransition(); break;
                case "setTransition": SetTransition(); break;
                case "removeTransition": Then(Item(Adaptive.Transitions, "transition"), document.RemoveTransition); break;
                default: throw new SongEditException("there is no such edit; docs/audio/studio-cli.md lists them");
            }
        }

        private void Done() => read.Done();

        private void Then<T>(T target, Action<T> remove)
        {
            read.Done();
            remove(target);
        }

        // --- song -----------------------------------------------------------------------------------

        private void SetSong()
        {
            var tempo = read.Double("tempo");
            var volume = read.Float("volumeDb");
            int[]? signature = null;
            if (read.Try("timeSignature", out var value))
            {
                signature = value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2 && value[0].TryGetInt32(out var beats) && value[1].TryGetInt32(out var unit)
                    ? [beats, unit]
                    : throw SongEditReader.Wrong("timeSignature", "[beats, unit], such as [4, 4]");
            }

            SongEditReader? loop = read.Try("loop", out var loopValue) ? new SongEditReader(loopValue, Song) : null;
            SongEditReader? render = read.Try("render", out var renderValue) ? new SongEditReader(renderValue, Song) : null;
            Done();
            if (tempo is { } bpm)
                document.SetTempo(bpm);
            if (signature is [var top, var bottom])
                document.SetTimeSignature(top, bottom);
            if (volume is { } db)
                document.SetMasterVolume(db);
            if (loop is not null)
            {
                var enabled = loop.Bool("enabled") ?? true;
                var (start, end) = (loop.Position("start") ?? Song.Loop.Start, loop.Position("end") ?? Song.Loop.End);
                loop.Done();
                if (end <= start)
                    throw new SongEditException("the loop's end must be after its start");
                document.SetLoop(enabled, start, end);
            }

            if (render is not null)
            {
                var output = render.OptionalString("output");
                var hasOutput = render.Has("output");
                var (rate, quality, tail) = (render.Int("sampleRate"), render.Int("quality"), render.Double("tailSeconds"));
                var seamless = render.Bool("seamlessLoop");
                var format = render.Enum("sampleFormat", SongJsonContext.Default.SongSampleFormat);
                render.Done();
                document.SetRenderSettings(s =>
                {
                    s.Output = hasOutput ? output : s.Output;
                    s.SampleRate = rate ?? s.SampleRate;
                    s.Quality = quality ?? s.Quality;
                    s.TailSeconds = tail ?? s.TailSeconds;
                    s.SeamlessLoop = seamless ?? s.SeamlessLoop;
                    s.SampleFormat = format ?? s.SampleFormat;
                });
            }
        }

        // --- tracks ---------------------------------------------------------------------------------

        private SongTrack Track(string property = "track") => Named(read.String(property), Song.Tracks, static t => t.Id, static t => t.Name, "track");

        private void AddTrack()
        {
            var kind = read.Enum("kind", SongJsonContext.Default.SongTrackKind) ?? SongTrackKind.Instrument;
            var index = read.Int("index") ?? -1;
            var track = document.AddTrack(kind, read.OptionalString("name"), index: index);
            SetTrack(track, index: null);
            created("track", track.Id);
        }

        private void SetTrack(SongTrack track, int? index)
        {
            var name = read.OptionalString("name");
            var (volume, pan) = (read.Float("volumeDb"), read.Float("pan"));
            var (mute, solo) = (read.Bool("mute"), read.Bool("solo"));
            var (color, hasColor) = (read.OptionalString("color"), read.Has("color"));
            var (layer, hasLayer) = (read.OptionalString("layer"), read.Has("layer"));
            var (preset, plugin) = (read.OptionalString("preset"), read.OptionalString("plugin"));
            var patch = read.Object("patch", SongJsonContext.Default.SynthPatch);
            var values = read.Numbers("params");
            Done();
            if (preset is not null && patch is not null)
                throw new SongEditException("give a preset or a patch, not both");
            if (plugin is not null && (preset is not null || patch is not null || values is not null))
                throw new SongEditException("a preset, a patch and params are the wavetable synth's; a track with a plugin has none");
            if (name is not null)
                document.RenameTrack(track, name);
            if (volume is { } db)
                document.SetTrackVolume(track, db);
            if (pan is { } p)
                document.SetTrackPan(track, p);
            if (mute is { } m)
                document.SetTrackMute(track, m);
            if (solo is { } s)
                document.SetTrackSolo(track, s);
            if (hasColor)
                document.SetTrackColor(track, color);
            if (hasLayer)
                document.SetTrackLayer(track, layer is null or SongLayer.MainId ? null : Layer(layer).Id);
            if (preset is not null || patch is not null)
                SetPatch(track, preset, patch);
            if (plugin is not null)
            {
                if (track.Kind != SongTrackKind.Instrument)
                    throw new SongEditException($"'{track.Name}' is an audio track: it has no instrument");
                document.SetTrackInstrument(track, new InstrumentDescriptor { Plugin = FindPlugin(plugin, isInstrument: true) });
            }

            if (values is not null)
            {
                foreach (var id in values.Keys)
                {
                    if (SynthParams.Find(id) is null)
                        throw new SongEditException($"the wavetable synth has no parameter \"{id}\"; `mfe music effects wavetable` lists them");
                }

                document.SetSynthParams(track, values, "Synth Parameters");
            }

            if (index is { } at)
                document.MoveTrack(track, at);
        }

        private void SetPatch(SongTrack track, string? preset, SynthPatch? patch)
        {
            if (track.Kind != SongTrackKind.Instrument)
                throw new SongEditException($"'{track.Name}' is an audio track: it has no instrument");
            string? id = null;
            if (preset is not null)
            {
                var entry = FindPreset(preset, projectRoot);
                id = entry.Id;
                patch = SynthPresets.Patch(entry) ?? throw new SongEditException($"the preset '{preset}' cannot be read");
            }

            document.SetTrackInstrument(track, new InstrumentDescriptor { Builtin = InstrumentDescriptor.WavetableBuiltin, Patch = patch, Preset = id });
        }

        // --- inserts --------------------------------------------------------------------------------

        // The track of an insert, or null for the master's chain.
        private SongTrack? Chain() => read.String("track") == MasterName ? null : Track();

        private static List<PluginInsert> Inserts(SongDocument document, SongTrack? track) => track?.Inserts ?? document.Song.Master.Inserts;

        private void AddInsert()
        {
            var track = Chain();
            var plugin = read.OptionalString("plugin");
            var effect = plugin is null ? read.String("effect") : "";
            var (values, bypass) = (read.Numbers("params"), read.Bool("bypass"));
            var index = read.Int("index") ?? -1;
            Done();
            var insert = plugin is null ? document.AddBuiltinInsert(track, effect, index) : document.AddInsert(track, FindPlugin(plugin, isInstrument: false), index);
            SetInsertValues(insert, values, bypass);
            created("insert", Text(Inserts(document, track).IndexOf(insert)));
        }

        // By class ID, by name, or by name and maker.
        private PluginDescriptor FindPlugin(string given, bool isInstrument)
        {
            var catalog = plugins ?? PluginCatalog.Current;
            var kind = isInstrument ? "instrument" : "effect";
            var found = catalog.Find(given) is { } exact ? [exact]
                : catalog.Plugins.Where(p => string.Equals(p.Name, given, StringComparison.OrdinalIgnoreCase) || string.Equals(p.DisplayName, given, StringComparison.OrdinalIgnoreCase)).ToList();
            if (found.Count > 1)
                found = [.. found.Where(p => p.IsInstrument == isInstrument)];
            return found switch
            {
                [var only] when only.IsInstrument == isInstrument => only.ToDescriptor(),
                [_] => throw new SongEditException($"'{given}' is not an {kind}"),
                [] => throw new SongEditException($"there is no VST3 {kind} '{given}' on this computer; `mfe music plugins` lists them"),
                _ => throw new SongEditException($"'{given}' is several plugins: {string.Join(", ", found.Select(static p => $"{p.DisplayName} {p.ClassId}"))}"),
            };
        }

        private void SetInsert()
        {
            var track = Chain();
            var insert = Item(Inserts(document, track), "insert");
            var (values, bypass, index) = (read.Numbers("params"), read.Bool("bypass"), read.Int("index"));
            Done();
            SetInsertValues(insert, values, bypass);
            if (index is { } to)
                document.MoveInsert(track, insert, to);
        }

        private void SetInsertValues(PluginInsert insert, Dictionary<string, float>? values, bool? bypass)
        {
            if (values is not null)
            {
                var info = BuiltinEffects.Find(insert.Builtin ?? "") ?? throw new SongEditException("only a built-in effect's parameters can be set");
                foreach (var id in values.Keys)
                {
                    if (info.Find(id) is null)
                        throw new SongEditException($"{info.Name} has no parameter \"{id}\"; it has {string.Join(", ", info.Params.Select(static p => p.Id))}");
                }

                document.SetInsertParams(insert, values, info.Name + " Parameters");
            }

            if (bypass is { } off)
                document.SetInsertBypass(insert, off);
        }

        private void RemoveInsert()
        {
            var track = Chain();
            var insert = Item(Inserts(document, track), "insert");
            Done();
            document.RemoveInsert(track, insert);
        }

        // --- clips ----------------------------------------------------------------------------------

        private void AddClip()
        {
            var track = Track();
            var start = read.Position("start") ?? throw SongEditReader.Missing("start");
            var length = Positive("length") ?? throw SongEditReader.Missing("length");
            SongClip clip;
            if (track.Kind == SongTrackKind.Audio)
            {
                var file = read.String("file");
                var (offset, gain) = (read.Length("offset") ?? 0, read.Float("gainDb") ?? 0);
                Done();
                clip = document.AddAudioClip(track, file, start, length, offset, gain);
            }
            else
            {
                var notes = read.Notes("notes") ?? [];
                Done();
                var added = new MidiClip { Start = start, Length = length, Notes = notes };
                document.AddClip(track, added);
                clip = added;
            }

            created("clip", Text(track.Clips.IndexOf(clip)));
        }

        private void SetClip()
        {
            var track = Track();
            var clip = Item(track.Clips, "clip");
            var (start, length) = (read.Position("start"), Positive("length"));
            var target = read.Has("toTrack") ? Track("toTrack") : track;
            var (file, offset, gain) = (read.OptionalString("file"), read.Length("offset"), read.Float("gainDb"));
            Done();
            var audio = clip as AudioClip;
            if (audio is null && (file is not null || offset is not null || gain is not null))
                throw new SongEditException("file, offset and gainDb are for clips of audio tracks");
            document.MoveClip(track, clip, start ?? clip.Start, target);
            if (length is { } ticks)
                document.ResizeClip(clip, clip.Start, ticks);
            if (audio is not null && (file is not null || offset is not null))
                document.SetClipSource(audio, file ?? audio.File, offset ?? audio.Offset);
            if (audio is not null && gain is { } db)
                document.SetClipGain(audio, db);
            if (!ReferenceEquals(target, track))
                created("clip", Text(target.Clips.IndexOf(clip)));
        }

        private void CopyClip()
        {
            var track = Track();
            var clip = Item(track.Clips, "clip");
            var start = read.Position("start") ?? throw SongEditReader.Missing("start");
            var times = read.Int("times") ?? 1;
            var target = read.Has("toTrack") ? Track("toTrack") : track;
            Done();
            if (times is < 1 or > 1000)
                throw SongEditReader.Wrong("times", "1 to 1000");
            for (var i = 0; i < times; i++)
            {
                var copy = clip.Clone();
                copy.Start = start + i * clip.Length;
                document.AddClip(target, copy);
                created("clip", Text(target.Clips.IndexOf(copy)));
            }
        }

        private void RemoveClip()
        {
            var track = Track();
            var clip = Item(track.Clips, "clip");
            Done();
            document.RemoveClip(track, clip);
        }

        private long? Positive(string name) => read.Length(name) is not { } ticks ? null : ticks > 0 ? ticks : throw SongEditReader.Wrong(name, "more than 0");

        // --- notes ----------------------------------------------------------------------------------

        private MidiClip NoteClip() => Item(Track().Clips, "clip") as MidiClip ?? throw new SongEditException("an audio clip has no notes");

        private void SetNotes()
        {
            var clip = NoteClip();
            var notes = read.Notes("notes") ?? throw SongEditReader.Missing("notes");
            Done();
            document.ReplaceNotes(clip, notes);
        }

        private void AddNotes()
        {
            var clip = NoteClip();
            var notes = read.Notes("notes") ?? throw SongEditReader.Missing("notes");
            Done();
            document.AddNotes(clip, notes);
        }

        private void RemoveNotes()
        {
            var clip = NoteClip();
            var notes = Selected(clip);
            Done();
            document.RemoveNotes(clip, notes);
        }

        private void MoveNotes()
        {
            var clip = NoteClip();
            var notes = Selected(clip);
            var (by, semitones) = (read.Length("by") ?? 0, read.Int("semitones") ?? 0);
            var velocity = read.Int("velocity");
            Done();
            document.MoveNotes(notes, by, semitones);
            if (velocity is { } value)
                document.SetNoteVelocity(notes, value);
        }

        private void QuantizeNotes()
        {
            var clip = NoteClip();
            var notes = Selected(clip);
            var step = Positive("step") ?? throw SongEditReader.Missing("step");
            Done();
            document.QuantizeNotes(clip, notes, step);
        }

        // The clip's notes that start in [from, to) and have the pitch; every note when none of them is given.
        private List<MidiNote> Selected(MidiClip clip)
        {
            var (from, to) = (read.Position("from") ?? 0, read.Position("to") ?? long.MaxValue);
            int? pitch = read.Try("pitch", out var value) ? SongEditReader.Pitch(value, "pitch") : null;
            var notes = clip.Notes.FindAll(n => n.Start >= from && n.Start < to && (pitch is null || n.Pitch == pitch));
            return notes.Count > 0 ? notes : throw new SongEditException("no note of the clip is in that range");
        }

        // --- adaptive music -------------------------------------------------------------------------

        private SongAdaptive Adaptive => Song.Adaptive ?? throw new SongEditException("the song is not adaptive; setAdaptive or addSection makes it so");

        private void SetAdaptive()
        {
            document.EnableAdaptive();
            var (start, tail) = (read.OptionalString("start"), read.Double("tailSeconds"));
            var (output, hasOutput) = (read.OptionalString("output"), read.Has("output"));
            Done();
            if (start is not null)
                document.SetStartSection(Section(start).Id);
            if (tail is { } seconds)
                document.SetAdaptiveTailSeconds(seconds);
            if (hasOutput)
                document.SetAdaptiveOutput(output);
        }

        private SongSection Section(string name) => Named(name, Adaptive.Sections, static s => s.Id, static s => s.Name, "section");

        private SongMarker Marker(string name) => Named(name, Adaptive.Markers, static m => m.Id, static m => m.Name, "marker");

        private SongLayer Layer(string name) => Named(name, Adaptive.Layers, static l => l.Id, static l => l.Name, "layer");

        private MusicParameterInfo Parameter(string name) => Named(name, Adaptive.Parameters, static p => p.Name, static p => p.Name, "parameter");

        private void AddSection()
        {
            document.EnableAdaptive();
            var kind = read.Enum("kind", SongJsonContext.Default.MusicSectionKind) ?? MusicSectionKind.Section;
            var start = read.Position("start") ?? throw SongEditReader.Missing("start");
            var end = read.Position("end") ?? throw SongEditReader.Missing("end");
            var section = document.AddSection(read.String("name"), kind, start, end);
            SetSection(section);
            created("section", section.Id);
        }

        private void SetSection(SongSection section)
        {
            var (name, kind) = (read.OptionalString("name"), read.Enum("kind", SongJsonContext.Default.MusicSectionKind));
            var (start, end) = (read.Position("start"), read.Position("end"));
            var loop = read.Bool("loop");
            var (then, hasThen) = (read.OptionalString("then"), read.Has("then"));
            var (color, hasColor) = (read.OptionalString("color"), read.Has("color"));
            var quantize = read.Enum("quantize", SongJsonContext.Default.MusicQuantize);
            var pickup = read.Float("pickupBeats");
            Done();
            if (name is not null)
                document.RenameSection(section, name);
            if (kind is { } k)
                document.SetSectionKind(section, k);
            if (start is not null || end is not null)
                document.SetSectionRange(section, start ?? section.Start, end ?? section.End);
            if (loop is { } looping)
                document.SetSectionLoop(section, looping);
            if (hasThen)
                document.SetSectionThen(section, then is null ? null : Section(then).Id);
            if (hasColor)
                document.SetSectionColor(section, color);
            if (quantize is not null || pickup is not null)
                document.SetStingerTiming(section, quantize ?? section.Quantize ?? MusicQuantize.Beat, pickup ?? section.PickupBeats);
        }

        private void AddMarker()
        {
            document.EnableAdaptive();
            var at = read.Position("at") ?? throw SongEditReader.Missing("at");
            var marker = document.AddMarker(read.String("name"), at);
            SetMarker(marker);
            created("marker", marker.Id);
        }

        private void SetMarker(SongMarker marker)
        {
            var (name, at) = (read.OptionalString("name"), read.Position("at"));
            var (exit, tail) = (read.Bool("exit"), read.Bool("tail"));
            Done();
            if (name is not null)
                document.RenameMarker(marker, name);
            if (at is { } tick)
                document.MoveMarker(marker, tick);
            if (exit is { } e)
                document.SetMarkerExit(marker, e);
            if (tail is { } t)
                document.SetMarkerTail(marker, t);
        }

        private void AddLayer()
        {
            document.EnableAdaptive();
            var layer = document.AddLayer(read.String("name"));
            SetLayer(layer);
            created("layer", layer.Id);
        }

        private void SetLayer(SongLayer layer)
        {
            var name = read.OptionalString("name");
            var (color, hasColor) = (read.OptionalString("color"), read.Has("color"));
            var filter = read.Enum("filter", SongJsonContext.Default.MusicLayerFilter);
            Done();
            if (name is not null)
                document.RenameLayer(layer, name);
            if (hasColor)
                document.SetLayerColor(layer, color);
            if (filter is { } f)
                document.SetLayerFilter(layer, f);
        }

        private void AddParameter()
        {
            document.EnableAdaptive();
            var name = read.String("name");
            if (Adaptive.FindParameter(name) is not null)
                throw new SongEditException($"there is a parameter '{name}' already");
            var parameter = new MusicParameterInfo { Name = name };
            ReadParameter()(parameter);
            created("parameter", document.AddParameter(parameter).Name);
        }

        private void EditParameter()
        {
            var parameter = Parameter(read.String("parameter"));
            document.EditParameter(parameter, ReadParameter());
        }

        private Action<MusicParameterInfo> ReadParameter()
        {
            var (name, kind) = (read.OptionalString("name"), read.Enum("kind", SongJsonContext.Default.MusicParameterKind));
            var (min, max, seek) = (read.Float("min"), read.Float("max"), read.Float("seekSpeed"));
            var labels = Strings("labels");
            float? start = null;
            string? label = null;
            if (read.Try("default", out var value))
            {
                if (value.ValueKind == JsonValueKind.String)
                    label = value.GetString();
                else
                    start = read.Float("default");
            }

            Done();
            return p =>
            {
                p.Name = name ?? p.Name;
                p.Labels = labels ?? p.Labels;
                p.Kind = kind ?? (labels is null ? p.Kind : MusicParameterKind.Labeled);
                (p.Min, p.Max, p.SeekSpeed) = (min ?? p.Min, max ?? p.Max, seek ?? p.SeekSpeed);
                if (label is not null)
                {
                    var index = p.Labels?.IndexOf(label) ?? -1;
                    start = index >= 0 ? index : throw new SongEditException($"'{label}' is not one of the parameter's labels");
                }

                p.Default = start ?? p.Default;
            };
        }

        private void AddCurve()
        {
            var curve = new MusicCurveInfo
            {
                Layer = LayerId(read.String("layer")),
                Parameter = Parameter(read.String("parameter")).Name,
                Target = read.Enum("target", SongJsonContext.Default.MusicCurveTarget) ?? MusicCurveTarget.Volume,
                Shape = read.Enum("shape", SongJsonContext.Default.MusicCurveShape) ?? MusicCurveShape.Linear,
                Points = Points() ?? throw SongEditReader.Missing("points"),
            };
            Done();
            created("curve", Text(Adaptive.Curves.IndexOf(document.AddCurve(curve))));
        }

        private void SetCurve()
        {
            var curve = Item(Adaptive.Curves, "curve");
            var (points, shape) = (Points(), read.Enum("shape", SongJsonContext.Default.MusicCurveShape));
            Done();
            if (points is not null)
                document.SetCurvePoints(curve, points);
            if (shape is { } s)
                document.SetCurveShape(curve, s);
        }

        private List<MusicCurvePoint>? Points()
        {
            if (!read.Try("points", out var value))
                return null;
            var wrong = SongEditReader.Wrong("points", "a list of [parameter value, dB or Hz]");
            if (value.ValueKind != JsonValueKind.Array)
                throw wrong;
            var points = new List<MusicCurvePoint>();
            foreach (var point in value.EnumerateArray())
            {
                if (point.ValueKind != JsonValueKind.Array || point.GetArrayLength() != 2 || point[0].ValueKind != JsonValueKind.Number || point[1].ValueKind != JsonValueKind.Number)
                    throw wrong;
                points.Add(new MusicCurvePoint(point[0].GetSingle(), point[1].GetSingle()));
            }

            return points;
        }

        private void AddTransition()
        {
            var transition = new MusicTransitionInfo();
            var index = read.Int("index") ?? -1;
            ReadTransition()(transition);
            if (transition.From.Count == 0)
                throw SongEditReader.Missing("from");
            if (transition.To.Length == 0)
                throw SongEditReader.Missing("to");
            created("transition", Text(Adaptive.Transitions.IndexOf(document.AddTransition(transition, index))));
        }

        private void SetTransition()
        {
            var transition = Item(Adaptive.Transitions, "transition");
            var index = read.Int("index");
            document.EditTransition(transition, ReadTransition());
            if (index is { } to)
                document.MoveTransition(transition, to);
        }

        private Action<MusicTransitionInfo> ReadTransition()
        {
            var from = Strings("from")?.ConvertAll(SectionOrAny);
            var to = read.OptionalString("to") is { } target ? Section(target).Id : null;
            var (when, hasWhen) = (read.Object("when", SongJsonContext.Default.MusicConditionGroup), read.Has("when"));
            var quantize = read.Enum("quantize", SongJsonContext.Default.MusicQuantize);
            var every = read.Int("every");
            var entry = read.Enum("entry", SongJsonContext.Default.MusicEntry);
            var (fadeOut, fadeIn) = (read.Float("fadeOutBeats"), read.Float("fadeInBeats"));
            var (segment, hasSegment) = (read.OptionalString("segment"), read.Has("segment"));
            var (stinger, hasStinger) = (read.OptionalString("stinger"), read.Has("stinger"));
            segment = segment is null ? null : Section(segment).Id;
            stinger = stinger is null ? null : Section(stinger).Id;
            Done();
            return t =>
            {
                t.From = from ?? t.From;
                t.To = to ?? t.To;
                t.When = hasWhen ? when : t.When;
                t.Quantize = quantize ?? t.Quantize;
                t.Every = every ?? t.Every;
                t.Entry = entry ?? t.Entry;
                t.FadeOutBeats = fadeOut ?? t.FadeOutBeats;
                t.FadeInBeats = fadeIn ?? t.FadeInBeats;
                t.Segment = hasSegment ? segment : t.Segment;
                t.Stinger = hasStinger ? stinger : t.Stinger;
            };
        }

        private string SectionOrAny(string name) => name == "*" ? name : Section(name).Id;

        private string LayerId(string name) => name == SongLayer.MainId ? name : Layer(name).Id;

        // A text or a list of them.
        private List<string>? Strings(string name)
        {
            if (!read.Try(name, out var value))
                return null;
            if (value.ValueKind == JsonValueKind.String)
                return [value.GetString()!];
            if (value.ValueKind != JsonValueKind.Array || value.EnumerateArray().Any(static v => v.ValueKind != JsonValueKind.String))
                throw SongEditReader.Wrong(name, "a list of texts");
            return [.. value.EnumerateArray().Select(static v => v.GetString()!)];
        }

        // --- finding --------------------------------------------------------------------------------

        private T Item<T>(List<T> list, string property)
        {
            var index = read.Int(property) ?? throw SongEditReader.Missing(property);
            return index >= 0 && index < list.Count
                ? list[index]
                : throw new SongEditException(list.Count == 0 ? $"there is no {property} to name" : $"there is no {property} {index}: they are 0 to {list.Count - 1}");
        }

        private static string Text(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The preset <paramref name="name"/> means: its id, <c>category/name</c>, or its name when only one has it.</summary>
    public static SynthPresetEntry FindPreset(string name, string? projectRoot)
    {
        var all = SynthPresets.All(projectRoot);
        var found = all.FindAll(p => string.Equals(p.Id, name, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(p.Category + "/" + p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (found.Count == 0)
            found = all.FindAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        return found.Count switch
        {
            1 => found[0],
            0 => throw new SongEditException($"there is no preset '{name}'; `mfe music presets` lists them"),
            _ => throw new SongEditException($"'{name}' is several presets: {string.Join(", ", found.Select(static p => p.Category + "/" + p.Name))}"),
        };
    }

    // By id first, then by name when only one has it.
    private static T Named<T>(string key, List<T> list, Func<T, string> id, Func<T, string> name, string what)
        where T : class
    {
        if (list.Find(x => string.Equals(id(x), key, StringComparison.Ordinal)) is { } exact)
            return exact;
        var found = list.FindAll(x => string.Equals(name(x), key, StringComparison.OrdinalIgnoreCase));
        return found.Count switch
        {
            1 => found[0],
            0 => throw new SongEditException($"there is no {what} '{key}'{(list.Count == 0 ? "" : "; there are " + string.Join(", ", list.Select(x => id(x) == name(x) ? id(x) : $"{id(x)} ({name(x)})")))}"),
            _ => throw new SongEditException($"'{key}' names several {what}s ({string.Join(", ", found.Select(id))}); use the id"),
        };
    }
}
