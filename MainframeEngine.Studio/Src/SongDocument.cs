namespace MainframeEngine.Studio;

/// <summary>
/// An open song: the <see cref="Studio.Song"/>, its file and its own undo history.
/// Every edit goes through a method here and is one undoable action; objects (tracks, clips, notes) keep their identity
/// through undo and redo, so the UI may hold references. Continuous edits (drags, sliders) pass the same
/// <c>mergeKey</c> for every step and become one history entry (call <see cref="UndoRedo.EndMerge"/> on release, as the
/// inspector does).
/// </summary>
public sealed partial class SongDocument : IDisposable
{
    public const int MinPitch = 0;
    public const int MaxPitch = 127;

    private bool _disposed;

    public SongDocument(Song song, string filePath, bool readOnly = false, string? readOnlyNotice = null)
    {
        Song = song ?? throw new ArgumentNullException(nameof(song));
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        IsReadOnly = readOnly;
        ReadOnlyNotice = readOnlyNotice;
        History.Changed += OnHistoryChanged;
    }

    public Song Song { get; }

    public string FilePath { get; private set; }

    /// <summary>The file name without extension (the default render name).</summary>
    public string Name => Path.GetFileNameWithoutExtension(FilePath);

    public UndoRedo History { get; } = new();

    public bool IsDirty => History.IsDirty;

    /// <summary>True for files of a newer version: edits are refused and Save throws.</summary>
    public bool IsReadOnly { get; }

    public string? ReadOnlyNotice { get; }

    /// <summary>Bumped on every change (edit, undo, redo): the engine rebuilds its snapshot when it differs.</summary>
    public int Version { get; private set; }

    /// <summary>Raised after every edit, undo and redo.</summary>
    public event Action? Changed;

    /// <summary>Opens <paramref name="path"/> (read-only when it is from a newer format).</summary>
    public static SongDocument Load(string path)
    {
        var content = File.ReadAllBytes(path);
        var result = SongFormat.Parse(content, Path.GetFileName(path));
        if (result.Notice is not null)
            Log.Warning($"[Music] {result.Notice}");
        return new SongDocument(result.Song, path, result.ReadOnly, result.Notice) { _file = content };
    }

    /// <summary>Writes the song to <see cref="FilePath"/> and marks the history saved.</summary>
    public void Save()
    {
        if (IsReadOnly)
            throw new InvalidOperationException(ReadOnlyNotice ?? "The song is read-only.");
        WriteFile();
        AssetDatabase.Current.Register(Song.Uid, FilePath);
        History.MarkSaved();
    }

    /// <summary>The file moved (FileSystem panel): follow it.</summary>
    public void Rename(string newPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newPath);
        FilePath = Path.GetFullPath(newPath);
        _file = null;
    }

    // --- tracks ---------------------------------------------------------------------------------

    /// <summary>Adds a track (instrument tracks default to the wavetable synth) at <paramref name="index"/> (−1 = end).</summary>
    public SongTrack AddTrack(SongTrackKind kind, string? name = null, InstrumentDescriptor? instrument = null, int index = -1)
    {
        var track = new SongTrack
        {
            Id = Song.NextTrackId(),
            Kind = kind,
            Name = string.IsNullOrWhiteSpace(name) ? (kind == SongTrackKind.Audio ? "Audio" : "Instrument") + " " + (Song.Tracks.Count + 1) : name,
            Instrument = kind == SongTrackKind.Instrument ? instrument ?? InstrumentDescriptor.Wavetable() : null,
        };
        var at = index < 0 || index > Song.Tracks.Count ? Song.Tracks.Count : index;
        Commit("Add Track", () => Song.Tracks.Insert(at, track), () => Song.Tracks.Remove(track));
        return track;
    }

    public void RemoveTrack(SongTrack track)
    {
        var index = IndexOf(track);
        Commit("Remove Track", () => Song.Tracks.Remove(track), () => Song.Tracks.Insert(index, track));
    }

    /// <summary>Moves a track to <paramref name="newIndex"/> in the track list.</summary>
    public void MoveTrack(SongTrack track, int newIndex)
    {
        var old = IndexOf(track);
        newIndex = Math.Clamp(newIndex, 0, Song.Tracks.Count - 1);
        if (old == newIndex)
            return;
        Commit("Move Track", () => Reinsert(track, newIndex), () => Reinsert(track, old));
    }

    public void RenameTrack(SongTrack track, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Set("Rename Track", track.Name, name.Trim(), v => track.Name = v, null);
    }

    public void SetTrackColor(SongTrack track, string? color) => Set("Track Color", track.Color, color, v => track.Color = v, null);

    public void SetTrackVolume(SongTrack track, float volumeDb, string? mergeKey = null) =>
        Set("Track Volume", track.VolumeDb, Math.Clamp(volumeDb, AudioMath.SilenceDb, 24f), v => track.VolumeDb = v, mergeKey);

    public void SetTrackPan(SongTrack track, float pan, string? mergeKey = null) =>
        Set("Track Pan", track.Pan, Math.Clamp(pan, -1f, 1f), v => track.Pan = v, mergeKey);

    public void SetTrackMute(SongTrack track, bool mute) => Set(mute ? "Mute Track" : "Unmute Track", track.Mute, mute, v => track.Mute = v, null);

    public void SetTrackSolo(SongTrack track, bool solo) => Set(solo ? "Solo Track" : "Unsolo Track", track.Solo, solo, v => track.Solo = v, null);

    /// <summary>Replaces an instrument track's instrument (null: none). Edits of one gesture pass a mergeKey.</summary>
    public void SetTrackInstrument(SongTrack track, InstrumentDescriptor? instrument, string? mergeKey = null) =>
        Set("Track Instrument", track.Instrument, instrument, v => track.Instrument = v, mergeKey, alwaysCommit: true);

    // --- the wavetable synth (an instrument track whose instrument is builtin: wavetable) -----------

    private SynthPatch Synth(SongTrack track)
    {
        IndexOf(track);
        if (track.Instrument is not { IsWavetable: true } instrument)
            throw new ArgumentException($"'{track.Name}' does not play the wavetable synth.", nameof(track));
        return instrument.Patch ??= SynthPatch.Init();
    }

    /// <summary>Sets one synth parameter (knob drags: pass a mergeKey). Undo restores the old value, or its absence.</summary>
    public void SetSynthParam(SongTrack track, string id, float value, string? mergeKey = null)
    {
        var patch = Synth(track);
        var param = SynthParams.Find(id) ?? throw new ArgumentException($"The synth has no parameter '{id}'.", nameof(id));
        value = param.Clamp(value);
        var had = patch.Params is not null && patch.Params.ContainsKey(id);
        var old = had ? patch.Params![id] : param.Default;
        if (had && old == value)
            return;
        Commit(SynthParams.ProductName + ": " + param.Name, () => (patch.Params ??= new(StringComparer.Ordinal))[id] = value, () =>
        {
            if (had)
                patch.Params![id] = old;
            else
                patch.Params?.Remove(id);
        }, mergeKey);
    }

    /// <summary>Sets several synth parameters as one history entry named <paramref name="name"/> (Init, presets, resets).</summary>
    public void SetSynthParams(SongTrack track, IReadOnlyDictionary<string, float> values, string name, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(values);
        var patch = Synth(track);
        var old = patch.Params is null ? null : new Dictionary<string, float>(patch.Params, StringComparer.Ordinal);
        var next = old is null ? new Dictionary<string, float>(StringComparer.Ordinal) : new Dictionary<string, float>(old, StringComparer.Ordinal);
        var changed = false;
        foreach (var (id, raw) in values)
        {
            var value = SynthParams.Find(id) is { } p ? p.Clamp(raw) : raw;
            if (next.TryGetValue(id, out var current) && current == value)
                continue;
            next[id] = value;
            changed = true;
        }

        if (changed)
            Commit(name, () => patch.Params = new Dictionary<string, float>(next, StringComparer.Ordinal),
                () => patch.Params = old is null ? null : new Dictionary<string, float>(old, StringComparer.Ordinal), mergeKey);
    }

    /// <summary>Replaces the whole patch (Init, a preset; <paramref name="preset"/> names it): one undo step.</summary>
    public void SetSynthPatch(SongTrack track, SynthPatch patch, string name, string? preset = null)
    {
        ArgumentNullException.ThrowIfNull(patch);
        Synth(track);
        var instrument = track.Instrument!;
        var (old, oldPreset) = (instrument.Patch, instrument.Preset);
        Commit(name, () => (instrument.Patch, instrument.Preset) = (patch, preset), () => (instrument.Patch, instrument.Preset) = (old, oldPreset));
    }

    /// <summary>Sets oscillator <paramref name="oscillator"/>'s (<c>a</c> or <c>b</c>) wavetable.</summary>
    public void SetSynthTable(SongTrack track, string oscillator, SynthTableRef table)
    {
        ArgumentNullException.ThrowIfNull(table);
        if (oscillator is not ("a" or "b"))
            throw new ArgumentException("The oscillators are 'a' and 'b'.", nameof(oscillator));
        var patch = Synth(track);
        var old = patch.Tables is not null && patch.Tables.TryGetValue(oscillator, out var t) ? t : null;
        Commit("Wavetable", () => (patch.Tables ??= new(StringComparer.Ordinal))[oscillator] = table, () =>
        {
            if (old is null)
                patch.Tables?.Remove(oscillator);
            else
                patch.Tables![oscillator] = old;
        });
    }

    /// <summary>Adds a mod-matrix route (at most <see cref="SynthPatch.MaxRoutes"/> play).</summary>
    public void AddModRoute(SongTrack track, SynthModRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        var patch = Synth(track);
        Commit("Add Modulation", () => (patch.Matrix ??= []).Add(route), () => patch.Matrix?.Remove(route));
    }

    /// <summary>Replaces route <paramref name="index"/> (amount drags: pass a mergeKey).</summary>
    public void SetModRoute(SongTrack track, int index, SynthModRoute route, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(route);
        var matrix = Synth(track).Matrix ?? throw new ArgumentOutOfRangeException(nameof(index));
        var old = matrix[index];
        Commit("Modulation", () => matrix[index] = route, () => matrix[index] = old, mergeKey);
    }

    public void RemoveModRoute(SongTrack track, int index)
    {
        var matrix = Synth(track).Matrix ?? throw new ArgumentOutOfRangeException(nameof(index));
        var old = matrix[index];
        Commit("Remove Modulation", () => matrix.RemoveAt(index), () => matrix.Insert(index, old));
    }

    /// <summary>Sets LFO <paramref name="lfo"/>'s (0–3) drawn shape (null: back to its built-in shapes).</summary>
    public void SetLfoShape(SongTrack track, int lfo, SynthLfoShape? shape, string? mergeKey = null)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan((uint)lfo, 3u, nameof(lfo));
        var patch = Synth(track);
        var old = patch.LfoShapes is { } shapes && lfo < shapes.Count ? shapes[lfo] : null;
        Commit("LFO Shape", () => Assign(shape), () => Assign(old), mergeKey);

        void Assign(SynthLfoShape? value)
        {
            patch.LfoShapes ??= [];
            while (patch.LfoShapes.Count <= lfo)
                patch.LfoShapes.Add(null);
            patch.LfoShapes[lfo] = value;
        }
    }

    /// <summary>Adds a built-in effect to the synth's FX rack (−1: the end). Its parameters and bypass use <see cref="SetInsertParam"/> / <see cref="SetInsertBypass"/>.</summary>
    public PluginInsert AddSynthFx(SongTrack track, string builtinId, int index = -1)
    {
        var info = BuiltinEffects.Find(builtinId) ?? throw new ArgumentException($"No built-in effect '{builtinId}'.", nameof(builtinId));
        var fx = Synth(track).Fx ??= [];
        var insert = PluginInsert.ForBuiltin(info);
        var at = index < 0 || index > fx.Count ? fx.Count : index;
        Commit("Add " + info.Name, () => fx.Insert(at, insert), () => fx.Remove(insert));
        return insert;
    }

    public void RemoveSynthFx(SongTrack track, PluginInsert insert)
    {
        var fx = Synth(track).Fx;
        var index = fx?.IndexOf(insert) ?? -1;
        if (index < 0)
            throw new ArgumentException("The effect is not in the synth's rack.", nameof(insert));
        Commit("Remove Effect", () => fx!.Remove(insert), () => fx!.Insert(index, insert));
    }

    public void MoveSynthFx(SongTrack track, PluginInsert insert, int newIndex)
    {
        var fx = Synth(track).Fx;
        var old = fx?.IndexOf(insert) ?? -1;
        if (old < 0)
            throw new ArgumentException("The effect is not in the synth's rack.", nameof(insert));
        newIndex = Math.Clamp(newIndex, 0, fx!.Count - 1);
        if (old == newIndex)
            return;
        Commit("Move Effect", () => Move(newIndex), () => Move(old));

        void Move(int to)
        {
            fx.Remove(insert);
            fx.Insert(to, insert);
        }
    }

    // --- plugin inserts (track: null = the master) -------------------------------------------------

    /// <summary>Adds an insert effect to a track's (or, with a null track, the master's) chain at <paramref name="index"/> (−1 = end).</summary>
    public PluginInsert AddInsert(SongTrack? track, PluginDescriptor plugin, int index = -1)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        var list = Inserts(track);
        var insert = new PluginInsert { Plugin = plugin };
        var at = index < 0 || index > list.Count ? list.Count : index;
        Commit("Add Insert", () => list.Insert(at, insert), () => list.Remove(insert));
        return insert;
    }

    /// <summary>Adds a built-in effect at its defaults to a track's (null: the master's) chain at <paramref name="index"/> (−1 = end).</summary>
    public PluginInsert AddBuiltinInsert(SongTrack? track, string builtinId, int index = -1)
    {
        var info = BuiltinEffects.Find(builtinId) ?? throw new ArgumentException($"No built-in effect '{builtinId}'.", nameof(builtinId));
        var list = Inserts(track);
        var insert = PluginInsert.ForBuiltin(info);
        var at = index < 0 || index > list.Count ? list.Count : index;
        Commit("Add " + info.Name, () => list.Insert(at, insert), () => list.Remove(insert));
        return insert;
    }

    /// <summary>Puts <paramref name="replacement"/> where <paramref name="old"/> is in its chain (a plugin dropped on an occupied slot).</summary>
    public void ReplaceInsert(SongTrack? track, PluginInsert old, PluginInsert replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        var list = Inserts(track);
        var index = list.IndexOf(old);
        if (index < 0)
            throw new ArgumentException("The insert is not in this chain.", nameof(old));
        Commit("Replace Insert", () => list[index] = replacement, () => list[index] = old);
    }

    /// <summary>Sets one built-in parameter (knob drags: pass a mergeKey). Undo restores the old value, or its absence.</summary>
    public void SetInsertParam(PluginInsert insert, string id, float value, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(insert);
        var info = BuiltinEffects.Find(insert.Builtin ?? "") ?? throw new ArgumentException("Not a built-in effect insert.", nameof(insert));
        var param = info.Find(id) ?? throw new ArgumentException($"'{info.Name}' has no parameter '{id}'.", nameof(id));
        value = param.Clamp(value);
        var had = insert.Params is not null && insert.Params.TryGetValue(id, out var current);
        var old = had ? insert.Params![id] : param.Default;
        if (had && old == value)
            return;
        Commit(info.Name + ": " + param.Name, () => (insert.Params ??= new(StringComparer.Ordinal))[id] = value, () =>
        {
            if (had)
                insert.Params![id] = old;
            else
                insert.Params?.Remove(id);
        }, mergeKey);
    }

    /// <summary>
    /// Replaces a built-in's parameters with <paramref name="values"/> merged over the current ones (EQ handle drags move
    /// frequency and gain together; Reset and presets pass every parameter). One history entry named <paramref name="name"/>.
    /// </summary>
    public void SetInsertParams(PluginInsert insert, IReadOnlyDictionary<string, float> values, string name, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(insert);
        ArgumentNullException.ThrowIfNull(values);
        var info = BuiltinEffects.Find(insert.Builtin ?? "") ?? throw new ArgumentException("Not a built-in effect insert.", nameof(insert));
        var old = insert.Params is null ? null : new Dictionary<string, float>(insert.Params, StringComparer.Ordinal);
        var next = old is null ? new Dictionary<string, float>(StringComparer.Ordinal) : new Dictionary<string, float>(old, StringComparer.Ordinal);
        var changed = false;
        foreach (var (id, raw) in values)
        {
            var value = info.Find(id) is { } p ? p.Clamp(raw) : raw;
            if (next.TryGetValue(id, out var current) && current == value)
                continue;
            next[id] = value;
            changed = true;
        }

        if (!changed)
            return;
        Commit(name, () => insert.Params = new Dictionary<string, float>(next, StringComparer.Ordinal),
            () => insert.Params = old is null ? null : new Dictionary<string, float>(old, StringComparer.Ordinal), mergeKey);
    }

    public void RemoveInsert(SongTrack? track, PluginInsert insert)
    {
        var list = Inserts(track);
        var index = list.IndexOf(insert);
        if (index < 0)
            throw new ArgumentException("The insert is not in this chain.", nameof(insert));
        Commit("Remove Insert", () => list.Remove(insert), () => list.Insert(index, insert));
    }

    /// <summary>Moves an insert to <paramref name="newIndex"/> in its chain (processing order).</summary>
    public void MoveInsert(SongTrack? track, PluginInsert insert, int newIndex)
    {
        var list = Inserts(track);
        var old = list.IndexOf(insert);
        if (old < 0)
            throw new ArgumentException("The insert is not in this chain.", nameof(insert));
        newIndex = Math.Clamp(newIndex, 0, list.Count - 1);
        if (old == newIndex)
            return;
        Commit("Move Insert", () => Move(newIndex), () => Move(old));

        void Move(int to)
        {
            list.Remove(insert);
            list.Insert(to, insert);
        }
    }

    public void SetInsertBypass(PluginInsert insert, bool bypass) =>
        Set(bypass ? "Bypass Insert" : "Enable Insert", insert.Bypass, bypass, v => insert.Bypass = v, null);

    /// <summary>
    /// Records a plugin's state (base64, captured from the plugin host) on its <see cref="InstrumentDescriptor"/> or
    /// <see cref="PluginInsert"/>. Undo restores the previous state, which the plugin rack pushes back to the plugin.
    /// </summary>
    public void SetPluginState(object owner, string? state)
    {
        switch (owner)
        {
            case InstrumentDescriptor instrument:
                Set("Plugin State", instrument.State, state, v => instrument.State = v, null);
                break;
            case PluginInsert insert:
                Set("Plugin State", insert.State, state, v => insert.State = v, null);
                break;
            default:
                throw new ArgumentException("Not a plugin owner.", nameof(owner));
        }
    }

    private List<PluginInsert> Inserts(SongTrack? track)
    {
        if (track is null)
            return Song.Master.Inserts;
        IndexOf(track);
        return track.Inserts;
    }

    // --- clips ----------------------------------------------------------------------------------

    public MidiClip AddMidiClip(SongTrack track, long start, long length)
    {
        RequireKind(track, SongTrackKind.Instrument);
        var clip = new MidiClip { Start = Math.Max(0, start), Length = Math.Max(1, length) };
        AddClip(track, clip);
        return clip;
    }

    /// <summary>Places <paramref name="file"/> (asset UID or project path) on an audio track.</summary>
    public AudioClip AddAudioClip(SongTrack track, string file, long start, long length, long offset = 0, float gainDb = 0)
    {
        RequireKind(track, SongTrackKind.Audio);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        var clip = new AudioClip { File = file, Start = Math.Max(0, start), Length = Math.Max(1, length), Offset = Math.Max(0, offset), GainDb = gainDb };
        AddClip(track, clip);
        return clip;
    }

    /// <summary>Adds an existing clip object (paste, duplicate) to a track of the matching kind.</summary>
    public void AddClip(SongTrack track, SongClip clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        RequireKind(track, clip is AudioClip ? SongTrackKind.Audio : SongTrackKind.Instrument);
        Commit("Add Clip", () => track.Clips.Add(clip), () => track.Clips.Remove(clip));
    }

    public void RemoveClip(SongTrack track, SongClip clip)
    {
        var index = track.Clips.IndexOf(clip);
        if (index < 0)
            throw new ArgumentException("The clip is not on the track.", nameof(clip));
        Commit("Remove Clip", () => track.Clips.Remove(clip), () => track.Clips.Insert(index, clip));
    }

    /// <summary>Moves a clip in time and optionally to another track of the same kind (drags: pass a mergeKey).</summary>
    public void MoveClip(SongTrack track, SongClip clip, long newStart, SongTrack? toTrack = null, string? mergeKey = null)
    {
        var target = toTrack ?? track;
        RequireKind(target, track.Kind);
        var oldStart = clip.Start;
        var oldIndex = track.Clips.IndexOf(clip);
        if (oldIndex < 0)
            throw new ArgumentException("The clip is not on the track.", nameof(clip));
        newStart = Math.Max(0, newStart);
        if (oldStart == newStart && ReferenceEquals(target, track))
            return;
        Commit("Move Clip",
            () =>
            {
                clip.Start = newStart;
                if (!ReferenceEquals(target, track) && track.Clips.Remove(clip))
                    target.Clips.Add(clip);
            },
            () =>
            {
                clip.Start = oldStart;
                if (!ReferenceEquals(target, track) && target.Clips.Remove(clip))
                    track.Clips.Insert(Math.Min(oldIndex, track.Clips.Count), clip);
            }, mergeKey);
    }

    /// <summary>
    /// Sets a clip's start and length (edge drags). Trimming an audio clip's left edge moves its <c>offset</c> by the same
    /// amount so the audio stays in place.
    /// </summary>
    public void ResizeClip(SongClip clip, long newStart, long newLength, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(clip);
        newStart = Math.Max(0, newStart);
        newLength = Math.Max(1, newLength);
        var (oldStart, oldLength) = (clip.Start, clip.Length);
        var audio = clip as AudioClip;
        var oldOffset = audio?.Offset ?? 0;
        var newOffset = audio is null ? 0 : Math.Max(0, oldOffset + newStart - oldStart);
        if (oldStart == newStart && oldLength == newLength)
            return;
        Commit("Resize Clip",
            () =>
            {
                clip.Start = newStart;
                clip.Length = newLength;
                if (audio is not null)
                    audio.Offset = newOffset;
            },
            () =>
            {
                clip.Start = oldStart;
                clip.Length = oldLength;
                if (audio is not null)
                    audio.Offset = oldOffset;
            }, mergeKey);
    }

    public void SetClipGain(AudioClip clip, float gainDb, string? mergeKey = null) =>
        Set("Clip Gain", clip.GainDb, Math.Clamp(gainDb, AudioMath.SilenceDb, 24f), v => clip.GainDb = v, mergeKey);

    /// <summary>Makes an audio clip play <paramref name="file"/> (asset UID or project path) from <paramref name="offset"/> ticks into it.</summary>
    public void SetClipSource(AudioClip clip, string file, long offset)
    {
        ArgumentNullException.ThrowIfNull(clip);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);
        Set("Clip Sound", (clip.File, clip.Offset), (file, Math.Max(0, offset)), v => (clip.File, clip.Offset) = v, null);
    }

    // --- notes ----------------------------------------------------------------------------------

    /// <summary>Makes <paramref name="notes"/> the clip's only notes, in this order (one history entry).</summary>
    public void ReplaceNotes(MidiClip clip, IReadOnlyList<MidiNote> notes)
    {
        ArgumentNullException.ThrowIfNull(clip);
        var next = notes.Select(static n => n.Clone()).ToArray();
        foreach (var note in next)
            Sanitize(note);
        var old = clip.Notes;
        List<MidiNote> replacement = [.. next];
        Commit("Set Notes", () => clip.Notes = replacement, () => clip.Notes = old);
    }

    /// <summary>Adds notes to a clip (one history entry).</summary>
    public void AddNotes(MidiClip clip, IReadOnlyList<MidiNote> notes)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (notes.Count == 0)
            return;
        var added = notes.ToArray();
        foreach (var note in added)
            Sanitize(note);
        Commit(added.Length == 1 ? "Add Note" : "Add Notes", () => clip.Notes.AddRange(added), () =>
        {
            foreach (var note in added)
                clip.Notes.Remove(note);
        });
    }

    /// <summary>
    /// A MIDI recording pass: puts <paramref name="clip"/> on <paramref name="track"/> (if it is not there yet) spanning
    /// <paramref name="start"/>..+<paramref name="length"/> with exactly <paramref name="notes"/> (clip-relative). Every
    /// pass of a take passes the same <paramref name="mergeKey"/>, so the take is ONE history entry ("Record") whose undo
    /// removes the clip; end the take with <c>History.EndMerge()</c>.
    /// </summary>
    public void CommitRecording(SongTrack track, MidiClip clip, long start, long length, IReadOnlyList<MidiNote> notes, string mergeKey)
    {
        ArgumentNullException.ThrowIfNull(clip);
        RequireKind(track, SongTrackKind.Instrument);
        var added = notes.Select(n => n.Clone()).ToArray();
        foreach (var note in added)
            Sanitize(note);
        start = Math.Max(0, start);
        length = Math.Max(1, length);
        Commit("Record", () =>
        {
            clip.Start = start;
            clip.Length = length;
            clip.Notes = [.. added];
            if (!track.Clips.Contains(clip))
                track.Clips.Add(clip);
        }, () => track.Clips.Remove(clip), mergeKey);
    }

    public MidiNote AddNote(MidiClip clip, int pitch, long start, long length, int velocity = 100)
    {
        var note = new MidiNote { Pitch = pitch, Start = start, Length = length, Velocity = velocity };
        AddNotes(clip, [note]);
        return note;
    }

    public void RemoveNotes(MidiClip clip, IReadOnlyList<MidiNote> notes)
    {
        var removed = notes.Where(clip.Notes.Contains).Distinct().Select(n => (Note: n, Index: clip.Notes.IndexOf(n))).OrderBy(p => p.Index).ToArray();
        if (removed.Length == 0)
            return;
        Commit(removed.Length == 1 ? "Remove Note" : "Remove Notes", () =>
        {
            foreach (var (note, _) in removed)
                clip.Notes.Remove(note);
        }, () =>
        {
            foreach (var (note, index) in removed)
                clip.Notes.Insert(Math.Min(index, clip.Notes.Count), note);
        });
    }

    /// <summary>Moves notes by <paramref name="deltaTicks"/> and <paramref name="deltaPitch"/> from where they are now (drags: mergeKey).</summary>
    public void MoveNotes(IReadOnlyList<MidiNote> notes, long deltaTicks, int deltaPitch, string? mergeKey = null)
    {
        if (notes.Count == 0 || (deltaTicks == 0 && deltaPitch == 0))
            return;
        var minStart = notes.Min(n => n.Start);
        var minPitch = notes.Min(n => n.Pitch);
        var maxPitch = notes.Max(n => n.Pitch);
        deltaTicks = Math.Max(deltaTicks, -minStart);
        deltaPitch = Math.Clamp(deltaPitch, MinPitch - minPitch, MaxPitch - maxPitch);
        SetNotes("Move Notes", notes, n => (n.Pitch + deltaPitch, n.Start + deltaTicks, n.Length, n.Velocity), mergeKey);
    }

    /// <summary>Changes the notes' lengths by <paramref name="deltaTicks"/> (minimum 1 tick).</summary>
    public void ResizeNotes(IReadOnlyList<MidiNote> notes, long deltaTicks, string? mergeKey = null)
    {
        if (notes.Count == 0 || deltaTicks == 0)
            return;
        SetNotes("Resize Notes", notes, n => (n.Pitch, n.Start, Math.Max(1, n.Length + deltaTicks), n.Velocity), mergeKey);
    }

    public void SetNoteVelocity(IReadOnlyList<MidiNote> notes, int velocity, string? mergeKey = null)
    {
        velocity = Math.Clamp(velocity, 1, 127);
        SetNotes("Note Velocity", notes, n => (n.Pitch, n.Start, n.Length, velocity), mergeKey);
    }

    /// <summary>
    /// Snaps the notes' starts to multiples of <paramref name="step"/> ticks, measured in song time (the grid follows the
    /// clip's position), as one history entry.
    /// </summary>
    public void QuantizeNotes(MidiClip clip, IReadOnlyList<MidiNote> notes, long step)
    {
        ArgumentNullException.ThrowIfNull(clip);
        if (step <= 1 || notes.Count == 0)
            return;
        SetNotes("Quantize", notes, n => (n.Pitch, Math.Max(0, SongGrid.Round(clip.Start + n.Start, step) - clip.Start), n.Length, n.Velocity), null);
    }

    // --- song settings --------------------------------------------------------------------------

    public void SetTempo(double bpm, string? mergeKey = null) => Set("Tempo", Song.Tempo, Math.Clamp(bpm, 20, 999), v => Song.Tempo = v, mergeKey);

    public void SetTimeSignature(int beats, int unit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(beats, 1);
        if (unit is not (1 or 2 or 4 or 8 or 16 or 32))
            throw new ArgumentOutOfRangeException(nameof(unit), "The beat unit is a power of two up to 32.");
        var old = Song.TimeSignature;
        if (old.Length == 2 && old[0] == beats && old[1] == unit)
            return;
        int[] value = [beats, unit];
        Commit("Time Signature", () => Song.TimeSignature = value, () => Song.TimeSignature = old);
    }

    public void SetMasterVolume(float volumeDb, string? mergeKey = null) =>
        Set("Master Volume", Song.Master.VolumeDb, Math.Clamp(volumeDb, AudioMath.SilenceDb, 24f), v => Song.Master.VolumeDb = v, mergeKey);

    /// <summary>Sets the loop toggle and region (ticks; <paramref name="end"/> &gt; <paramref name="start"/>).</summary>
    public void SetLoop(bool enabled, long start, long end, string? mergeKey = null)
    {
        start = Math.Max(0, start);
        end = Math.Max(start + 1, end);
        var old = Song.Loop.Clone();
        if (old.Enabled == enabled && old.Start == start && old.End == end)
            return;
        Commit("Loop", () => Assign(enabled, start, end), () => Assign(old.Enabled, old.Start, old.End), mergeKey);

        void Assign(bool e, long s, long en) => (Song.Loop.Enabled, Song.Loop.Start, Song.Loop.End) = (e, s, en);
    }

    /// <summary>Edits the render settings through <paramref name="edit"/> on a copy (one history entry).</summary>
    public void SetRenderSettings(Action<SongRenderSettings> edit, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(edit);
        var old = Song.Render.Clone();
        var value = old.Clone();
        edit(value);
        value.SampleRate = Math.Clamp(value.SampleRate, 8000, 192000);
        value.Quality = Math.Clamp(value.Quality, 0, 10);
        value.TailSeconds = double.IsFinite(value.TailSeconds) ? Math.Clamp(value.TailSeconds, 0, 60) : 0;
        Commit("Render Settings", () => Song.Render = value.Clone(), () => Song.Render = old.Clone(), mergeKey);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        History.Changed -= OnHistoryChanged;
        History.Clear();
    }

    // --- plumbing -------------------------------------------------------------------------------

    private void OnHistoryChanged()
    {
        Version++;
        Changed?.Invoke();
    }

    private void Commit(string name, Action apply, Action revert, string? mergeKey = null)
    {
        if (IsReadOnly)
            throw new InvalidOperationException(ReadOnlyNotice ?? "The song is read-only.");
        History.Commit(new SongAction(name, apply, revert), mergeKey: mergeKey);
    }

    private void Set<T>(string name, T old, T value, Action<T> assign, string? mergeKey, bool alwaysCommit = false)
    {
        if (!alwaysCommit && EqualityComparer<T>.Default.Equals(old, value))
            return;
        Commit(name, () => assign(value), () => assign(old), mergeKey);
    }

    private void SetNotes(string name, IReadOnlyList<MidiNote> notes, Func<MidiNote, (int Pitch, long Start, long Length, int Velocity)> next, string? mergeKey)
    {
        var targets = notes.Distinct().ToArray();
        if (targets.Length == 0)
            return;
        var before = targets.Select(n => (n.Pitch, n.Start, n.Length, n.Velocity)).ToArray();
        var after = targets.Select(next).ToArray();
        if (before.AsSpan().SequenceEqual(after))
            return;
        Commit(name, () => Apply(targets, after), () => Apply(targets, before), mergeKey);

        static void Apply(MidiNote[] targets, (int Pitch, long Start, long Length, int Velocity)[] values)
        {
            for (var i = 0; i < targets.Length; i++)
                (targets[i].Pitch, targets[i].Start, targets[i].Length, targets[i].Velocity) = values[i];
        }
    }

    private int IndexOf(SongTrack track)
    {
        var index = Song.Tracks.IndexOf(track);
        return index >= 0 ? index : throw new ArgumentException("The track is not in this song.", nameof(track));
    }

    private void Reinsert(SongTrack track, int index)
    {
        Song.Tracks.Remove(track);
        Song.Tracks.Insert(index, track);
    }

    private void RequireKind(SongTrack track, SongTrackKind kind)
    {
        IndexOf(track);
        if (track.Kind != kind)
            throw new ArgumentException($"'{track.Name}' is an {track.Kind.ToString().ToLowerInvariant()} track.", nameof(track));
    }

    private static void Sanitize(MidiNote note)
    {
        note.Pitch = Math.Clamp(note.Pitch, MinPitch, MaxPitch);
        note.Start = Math.Max(0, note.Start);
        note.Length = Math.Max(1, note.Length);
        note.Velocity = Math.Clamp(note.Velocity, 1, 127);
    }
}

/// <summary>
/// One song edit: <c>apply</c> sets the new state, <c>revert</c> the old (both absolute, so redo after undo is exact).
/// Merging (drags) keeps the first entry's revert and takes the latest apply.
/// </summary>
internal sealed class SongAction(string name, Action apply, Action revert) : IUndoAction
{
    private Action _apply = apply;

    public string Name { get; } = name;

    public void Do() => _apply();

    public void Undo() => revert();

    public bool TryMerge(IUndoAction next)
    {
        if (next is not SongAction other || !string.Equals(other.Name, Name, StringComparison.Ordinal))
            return false;
        _apply = other._apply;
        return true;
    }
}
