namespace MainframeEngine.Studio.Daw;

/// <summary>What is under the tracks (P, X, View › Curves), or nothing.</summary>
internal enum SongBottomPanel
{
    PianoRoll,
    Mixer,
    None,

    /// <summary>An adaptive song's curve editor (a layer's volume or cutoff over a parameter).</summary>
    Curves,
}

/// <summary>The area that last took a click (Del, Cmd+D and the clipboard act on it).</summary>
internal enum SongArea
{
    None,
    Arrangement,
    PianoRoll,

    /// <summary>The Curves pane (an adaptive song's curve editor).</summary>
    Curves,
}

/// <summary>
/// The song that is open: its <see cref="SongDocument"/>, its own <see cref="SongPlayer"/> and the view of it, which is snap, zoom and scroll of the arrangement and the piano roll, and the selected track,
/// clip and notes. <see cref="SongView"/> draws its canvases, and gives the mouse on them to <see cref="Controller"/>.
/// </summary>
internal sealed class SongTab : IDisposable
{
    private bool _disposed;

    internal SongTab(SongDocument document, SongPlayer player)
    {
        Document = document ?? throw new ArgumentNullException(nameof(document));
        Player = player ?? throw new ArgumentNullException(nameof(player));
        Arrangement = new ArrangementCanvas(this);
        PianoRoll = new PianoRollCanvas(this);
        Curves = new SongCurves(this);
        CurvesCanvas = new CurvesCanvas(this);
        Controller = new SongCanvasController(this);
        Baked = new BakedAudition(() => Player.Server);
        Midi = new SongMidiInput(document, player, () => SelectedTrack);
        SelectedTrack = document.Song.Tracks.Count > 0 ? document.Song.Tracks[0] : null;
        SelectedClip = SelectedTrack?.Clips.Count > 0 ? SelectedTrack.Clips[0] : null;
        ShowRollNotes();
        document.Changed += OnDocumentChanged;
    }

    public SongDocument Document { get; }

    public SongPlayer Player { get; }

    public SongCanvasController Controller { get; }

    /// <summary>MIDI keyboard input: live play, record-arm, recording (ADR 0148).</summary>
    public SongMidiInput Midi { get; }

    public ArrangementCanvas Arrangement { get; }

    public PianoRollCanvas PianoRoll { get; }

    /// <summary>The Adaptive panel's Baked mode: the song's last bake through an <c>AdaptiveMusicInstance</c>.</summary>
    public BakedAudition Baked { get; }

    /// <summary>Adaptive playback plays the last bake (true) or the song model through the <see cref="SongEngine"/> (Live).</summary>
    public bool AuditionBaked { get; private set; }

    /// <summary>Switches Live / Baked (what plays stops); Baked only when a bake exists.</summary>
    public void SetAuditionBaked(bool baked)
    {
        baked &= Baked.Available(Document);
        if (baked == AuditionBaked)
            return;
        StopAdaptive();
        AuditionBaked = baked;
        ViewVersion++;
    }

    /// <summary>
    /// The playhead's tick: the baked music's (its section's start plus how far into it the instance is) while the bake
    /// plays, else the player's heard position.
    /// </summary>
    public double PlayheadTicks
    {
        get
        {
            if (AuditionBaked && Baked.Instance is { Playing: true } baked && baked.GetPosition() is { Section: { } id } position &&
                Document.Song.Adaptive?.FindSection(id) is { } section)
                return section.Start + Document.Song.SecondsToTicks(position.Seconds);
            return Player.PositionTicks;
        }
    }

    /// <summary>Adaptive playback runs, live or baked.</summary>
    public bool IsPlayingAdaptive => AuditionBaked ? Baked.Playing : Player.IsPlaying && Player.IsAdaptive;

    /// <summary>Sets an audition value: kept with the tab, and sent to what plays.</summary>
    public void SetAudition(string name, float value)
    {
        Auditions[name] = value;
        Player.SetParameter(name, value);
        Baked.SetParameter(name, value);
    }

    public void StopAdaptive()
    {
        Baked.Stop();
        if (Player.IsAdaptive)
            Player.Stop();
    }

    /// <summary>The Curves pane's state and gestures.</summary>
    public SongCurves Curves { get; }

    public CurvesCanvas CurvesCanvas { get; }

    /// <summary>The curve the Curves pane edits (null: none).</summary>
    public Audio.Music.MusicCurveInfo? SelectedCurve { get; private set; }

    public void SelectCurve(Audio.Music.MusicCurveInfo? curve)
    {
        if (ReferenceEquals(curve, SelectedCurve))
            return;
        SelectedCurve = curve;
        ViewVersion++;
    }

    /// <summary>
    /// A parameter's value now: the music's while it plays adaptively (live or baked), else the Adaptive panel's audition
    /// value, else its default. No allocation (the Curves pane draws it every frame).
    /// </summary>
    public float ParameterValue(string name)
    {
        if (Baked.Instance is { Playing: true } baked)
            return baked.GetParameter(name);
        if (Player.IsAdaptive && Player.Plan is { } plan)
        {
            for (var i = 0; i < plan.Parameters.Count && i < SongEngine.MaxPublishedParameters; i++)
            {
                if (plan.Parameters[i].Name == name)
                    return Player.Engine.ParameterValue(i);
            }
        }

        if (Auditions.TryGetValue(name, out var value))
            return value;
        return Document.Song.Adaptive?.FindParameter(name)?.Default ?? 0;
    }

    public string FilePath => Document.FilePath;

    public string DisplayName => Path.GetFileName(Document.FilePath);

    public bool IsDirty => Document.IsDirty;

    // ── View state ───────────────────────────────────────────────────────────────────────────────────────────────

    public SongSnap Snap { get; set; } = SongSnap.Sixteenth;

    public SongBottomPanel Panel { get; set; } = SongBottomPanel.PianoRoll;

    public SongArea Focus { get; set; } = SongArea.Arrangement;

    /// <summary>Arrangement zoom: dp per tick (default: a 4/4 bar at 960 PPQ is 75 dp).</summary>
    public double ArrangePixelsPerTick { get; set; } = 75.0 / (Song.DefaultPpq * 4);

    /// <summary>The tick at the arrangement's left edge.</summary>
    public double ArrangeScrollTick { get; set; }

    /// <summary>The arrangement's vertical scroll (dp from the first lane).</summary>
    public float ArrangeScrollY { get; set; }

    /// <summary>Piano-roll zoom: dp per tick (default: a beat is 92 dp).</summary>
    public double RollPixelsPerTick { get; set; } = 92.0 / Song.DefaultPpq;

    /// <summary>The clip-relative tick at the piano roll's left edge (after the keyboard).</summary>
    public double RollScrollTick { get; set; }

    /// <summary>The piano roll's vertical scroll (dp from pitch 127's row); defaults around C4.</summary>
    public float RollScrollY { get; set; } = (127 - 84) * SongCanvasController.RowHeight;

    public SongTrack? SelectedTrack { get; private set; }

    public SongClip? SelectedClip { get; private set; }

    /// <summary>The selected section of the Sections lane (adaptive songs), or null.</summary>
    public SongSection? SelectedSection { get; private set; }

    /// <summary>The adaptive parameters' audition values (by name): what the Adaptive panel's controls are set to, kept with
    /// the tab and not in the song.</summary>
    public Dictionary<string, float> Auditions { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Shift+Space: plays the song adaptively from its start section (<paramref name="fromPlayhead"/>: from the section under
    /// the playhead) with the Adaptive panel's parameter values; while it plays, stops it. False when the song has no
    /// playable section.
    /// </summary>
    public bool PlayAdaptive(bool fromPlayhead)
    {
        if (IsPlayingAdaptive)
        {
            StopAdaptive();
            return true;
        }

        return PlayAdaptive(fromPlayhead ? Document.Song.Adaptive?.SectionAt((long)Player.PositionTicks)?.Id : null);
    }

    /// <summary>Plays it adaptively from a section, or from its start section.</summary>
    /// <returns>False when the song has no playable section.</returns>
    public bool PlayAdaptive(string? section)
    {
        if (Player.IsPlaying)
            Player.Stop();
        if (AuditionBaked)
            return Baked.Play(Document, section, Auditions);
        return Player.PlayAdaptive(section, Auditions);
    }

    /// <summary>Fires stinger <paramref name="id"/> on what plays (live or baked).</summary>
    public void TriggerStinger(string id)
    {
        if (AuditionBaked)
            Baked.TriggerStinger(id);
        else
            Player.TriggerStinger(id);
    }

    /// <summary>Goes to a section at the next bar, whatever the transitions say.</summary>
    public void GoToSection(string id)
    {
        if (AuditionBaked)
            Baked.Instance?.GoToSection(id);
        else
            Player.GoToSection(id);
    }

    /// <summary>T: fires the selected stinger (else the song's first) at its quantum while the song plays adaptively.</summary>
    public void FireStinger()
    {
        if (!IsPlayingAdaptive || Document.Song.Adaptive is not { } adaptive)
            return;
        var stinger = SelectedSection is { Kind: Audio.Music.MusicSectionKind.Stinger } selected
            ? selected
            : adaptive.Sections.Find(static s => s.Kind == Audio.Music.MusicSectionKind.Stinger);
        if (stinger is not null)
            TriggerStinger(stinger.Id);
    }

    public void SelectSection(SongSection? section)
    {
        if (ReferenceEquals(section, SelectedSection))
            return;
        SelectedSection = section;
        ViewVersion++;
    }

    /// <summary>The selected notes of <see cref="SelectedClip"/>.</summary>
    public List<MidiNote> SelectedNotes { get; } = [];

    /// <summary>The length of a note added by a click: the last note clicked or resized (default a sixteenth).</summary>
    public long LastNoteLength { get; set; } = Song.DefaultPpq / 4;

    /// <summary>Bumped when the selection or the panel changes (the chrome refreshes).</summary>
    public int ViewVersion { get; private set; }

    /// <summary>The selected clip when it is a MIDI clip (what the piano roll shows).</summary>
    public MidiClip? RollClip => SelectedClip as MidiClip;

    // Scrolls the piano roll to the clip's highest notes, unless all of its notes are in view.
    private void ShowRollNotes()
    {
        const int Rows = 14; // that fit a pane of the default height
        if (RollClip is not { Notes.Count: > 0 } clip)
            return;
        var (lowest, highest) = (127, 0);
        foreach (var note in clip.Notes)
            (lowest, highest) = (Math.Min(lowest, note.Pitch), Math.Max(highest, note.Pitch));
        var top = 127 - RollScrollY / SongCanvasController.RowHeight;
        if (highest > top || lowest < top - Rows)
            RollScrollY = Math.Max(0, 127 - highest - 2) * SongCanvasController.RowHeight;
    }

    public void SelectTrack(SongTrack? track)
    {
        if (ReferenceEquals(track, SelectedTrack))
            return;
        SelectedTrack = track;
        ViewVersion++;
    }

    /// <summary>Selects <paramref name="clip"/> on <paramref name="track"/> (null: none); a new clip clears the note selection.</summary>
    public void SelectClip(SongTrack? track, SongClip? clip)
    {
        if (track is not null)
            SelectedTrack = track;
        if (!ReferenceEquals(clip, SelectedClip))
        {
            SelectedClip = clip;
            SelectedNotes.Clear();
            RollScrollTick = 0;
            ShowRollNotes();
        }

        ViewVersion++;
    }

    public void SetPanel(SongBottomPanel panel)
    {
        if (Panel == panel)
            return;
        Panel = panel;
        ViewVersion++;
    }

    public void Touch() => ViewVersion++;

    /// <summary>The track holding <paramref name="clip"/>, or null.</summary>
    public SongTrack? TrackOf(SongClip clip)
    {
        foreach (var track in Document.Song.Tracks)
            if (track.Clips.Contains(clip))
                return track;
        return null;
    }

    // Undo/redo can remove what is selected: keep only what still exists.
    private void OnDocumentChanged()
    {
        var song = Document.Song;
        if (SelectedTrack is not null && !song.Tracks.Contains(SelectedTrack))
        {
            // A change from outside replaces tracks: the one with the same id, and its clip at the same place, are the same to the user.
            var next = song.FindTrack(SelectedTrack.Id);
            SelectedClip = SelectedClip is null ? null : next?.Clips.Find(clip => clip.Start == SelectedClip.Start && clip.GetType() == SelectedClip.GetType());
            SelectedTrack = next ?? (song.Tracks.Count > 0 ? song.Tracks[0] : null);
            SelectedNotes.Clear();
            ViewVersion++;
        }

        if (SelectedClip is not null && TrackOf(SelectedClip) is null)
        {
            SelectedClip = null;
            SelectedNotes.Clear();
            ViewVersion++;
        }
        else if (SelectedClip is not null && TrackOf(SelectedClip) is { } track && !ReferenceEquals(track, SelectedTrack))
        {
            SelectedTrack = track;
            ViewVersion++;
        }

        if (SelectedSection is not null && song.Adaptive?.Sections.Contains(SelectedSection) != true)
        {
            SelectedSection = song.Adaptive?.FindSection(SelectedSection.Id);
            ViewVersion++;
        }

        if (RollClip is { } clip)
            SelectedNotes.RemoveAll(n => !clip.Notes.Contains(n));
    }

    /// <summary>The window is not on the screen any more: playback and previews stop.</summary>
    internal void Deactivate()
    {
        Midi.ReleaseAll();
        Player.Stop();
        Baked.Stop();
        Controller.CancelGesture();
    }

    // ── New songs ────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Writes a new song to <paramref name="path"/> (adding <c>.mfsong</c> when missing): 120 BPM, 4/4, one instrument track
    /// with the wavetable synth. Throws when the file exists. Returns the full path.
    /// </summary>
    public static string CreateFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        if (!full.EndsWith(".mfsong", StringComparison.OrdinalIgnoreCase))
            full += ".mfsong";
        if (File.Exists(full))
            throw new IOException($"'{Path.GetFileName(full)}' already exists.");
        var song = Song.CreateNew();
        song.Tracks.Add(new SongTrack
        {
            Id = song.NextTrackId(),
            Name = "Lead",
            Kind = SongTrackKind.Instrument,
            Color = "#22d3ee",
            Instrument = InstrumentDescriptor.Wavetable(),
        });
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        using var document = new SongDocument(song, full);
        document.Save();
        return full;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Document.Changed -= OnDocumentChanged;
        Midi.ReleaseAll();
        Baked.Dispose();
        Player.Dispose();
        Document.Dispose();
    }
}
