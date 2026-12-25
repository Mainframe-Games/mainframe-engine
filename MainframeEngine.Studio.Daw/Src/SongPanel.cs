using System.Globalization;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.Studio.Daw;

/// <summary>
/// The song under the bar (<c>song.rml</c>): the heads of the tracks above one pane at a time, which is the piano roll, the mixer with its strips or the curves, and the column on the right with the <see cref="Browser"/> or
/// the <see cref="Adaptive"/> music. Without a song: a new one, or one of the project's. The arrangement and the piano roll are pictures of <see cref="SongView"/>'s. A frame in which nothing changes writes only the
/// meters, and allocates nothing.
/// </summary>
internal sealed class SongPanel : DawDocument
{
    private static readonly string[] Percent = BuildPercent();

    private sealed class RecentSong
    {
        public required int Index { get; init; }
        public required string Name { get; init; }
        public required string Path { get; init; }
    }

    private static readonly RmlStructType<RecentSong> RecentType = new RmlStructType<RecentSong>()
        .Member("index", static r => r.Index)
        .Member("name", static r => r.Name)
        .Member("path", static r => r.Path);

    // One insert slot of a mixer strip (the strip's nested data-for).
    private sealed class SlotRow
    {
        public required int Index { get; init; }
        public required string Name { get; init; }
        public required bool Bypass { get; init; }
        public required bool Missing { get; init; }
        public required string Tooltip { get; init; }
    }

    private static readonly RmlStructType<SlotRow> SlotType = new RmlStructType<SlotRow>()
        .Member("index", static r => r.Index)
        .Member("name", static r => r.Name)
        .Member("bypass", static r => r.Bypass)
        .Member("missing", static r => r.Missing)
        .Member("tooltip", static r => r.Tooltip);

    private sealed class Row
    {
        public required int Index { get; init; }
        public required string Name { get; init; }
        public required string Color { get; init; }
        public required string Instrument { get; init; }
        public required List<SlotRow> Slots { get; init; }
        public required bool Audio { get; init; }
        public required bool Mute { get; init; }
        public required bool Solo { get; init; }
        public required bool Armed { get; init; }
        public required bool Selected { get; init; }
        public required string Status { get; init; }
        public required string Fader { get; init; }
        public required string Db { get; init; }
        public required string Pan { get; init; }
        public required string PanText { get; init; }
        public required string Tooltip { get; init; }
        public required string Layer { get; init; }
        public required string LayerColor { get; init; }
    }

    private static readonly RmlStructType<Row> RowType = new RmlStructType<Row>()
        .Member("index", static r => r.Index)
        .Member("name", static r => r.Name)
        .Member("color", static r => r.Color)
        .Member("instrument", static r => r.Instrument)
        .Member("audio", static r => r.Audio)
        .Member("mute", static r => r.Mute)
        .Member("solo", static r => r.Solo)
        .Member("armed", static r => r.Armed)
        .Member("selected", static r => r.Selected)
        .Member("status", static r => r.Status)
        .Member("fader", static r => r.Fader)
        .Member("db", static r => r.Db)
        .Member("pan", static r => r.Pan)
        .Member("pan_text", static r => r.PanText)
        .Member("tooltip", static r => r.Tooltip)
        .Member("layer", static r => r.Layer)
        .Member("layer_color", static r => r.LayerColor)
        .List("slots", static r => r.Slots, SlotType);

    // The Browser's drag starts once the mouse moved this far (dp) from the press.
    private const float DragThreshold = 4;

    private readonly List<Row> _rows = [];
    private readonly List<SlotRow> _masterSlots = [];
    private readonly List<string> _meterIds = [];
    private int[] _meterShown = [];
    private float[] _meterLevel = [];
    private float _masterLevel;
    private int _masterShown = -1;
    private RmlDataModel? _model;
    private SongTab? _tab;
    private int _docVersion = -1;
    private int _viewVersion = -1;
    private float _shownScroll = float.NaN;
    private bool _arrangeImage;
    private bool _rollImage;
    private float _appliedBrowserWidth = float.NaN;
    private bool _browserOpen;
    private int _pressedRow = -1;
    private (float X, float Y) _pressedAt;
    private int _dragUpFrames;
    private float _appliedPaneHeight = float.NaN;
    private readonly List<RecentSong> _recent = [];
    private bool _recentStale = true;

    // Bound values.
    private bool _hasTab;
    private bool _readOnly;
    private string _notice = "";
    private string _fileNotice = "";
    private int _midiVersion = -1;
    private bool _panelRoll = true;
    private bool _panelMixer;
    private bool _panelCurves;
    private bool _paneOpen = true;
    private string _clipInfo = "";
    private string _masterFader = "0";
    private string _masterDb = "0.0 dB";
    private bool _adaptive;
    private bool _adaptiveTab;

    public SongPanel(DawWindow daw)
        : base(daw, "song.rml")
    {
        Browser = new SongBrowser(daw);
        Adaptive = new AdaptivePanel(daw);
    }

    /// <summary>The browser (the right column): songs and plugins.</summary>
    public SongBrowser Browser { get; }

    /// <summary>The right column's Adaptive tab (A): the song's adaptive music.</summary>
    public AdaptivePanel Adaptive { get; }

    /// <summary>The arrangement canvas area in window dp (empty while hidden).</summary>
    public ToolRect ArrangeRect { get; private set; }

    /// <summary>The piano-roll canvas area in window dp (empty while the mixer or no pane shows).</summary>
    public ToolRect RollRect { get; private set; }

    protected override void OnOpened()
    {
        _model = View.CreateDataModel("song")
            .BindList("rows", _rows, RowType)
            .BindList("recent", _recent, RecentType)
            .Bind("has_tab", this, static p => p._hasTab)
            .Bind("readonly", this, static p => p._readOnly)
            .Bind("notice", this, static p => p._notice)
            .Bind("file_notice", this, static p => p._fileNotice)
            .Bind("panel_roll", this, static p => p._panelRoll)
            .Bind("panel_mixer", this, static p => p._panelMixer)
            .Bind("panel_curves", this, static p => p._panelCurves)
            .Bind("pane_open", this, static p => p._paneOpen)
            .Bind("clip_info", this, static p => p._clipInfo)
            .Bind("master_fader", this, static p => p._masterFader)
            .Bind("master_db", this, static p => p._masterDb)
            .BindList("master_slots", _masterSlots, SlotType)
            .BindList("browser", Browser.Rows, SongBrowser.RowType)
            .Bind("browser_open", this, static p => p._browserOpen)
            .Bind("adaptive", this, static p => p._adaptive)
            .Bind("adaptive_tab", this, static p => p._adaptiveTab)
            .Event("right_tab", e => Daw.ShowRightTab(e.GetArgument(0).GetInt32() == 1))
            .Event("layer", e => LayerMenu(e.GetArgument(0).GetInt32(), Below(e.Event.CurrentElement)))
            .Event("fx_open", e => OpenSlot(e.GetArgument(0).GetInt32(), e.GetArgument(1).GetInt32()))
            .Event("fx_bypass", e => Slot(e.GetArgument(0).GetInt32(), e.GetArgument(1).GetInt32(),
                (tab, _, insert) => tab.Document.SetInsertBypass(insert, !insert.Bypass)))
            .Event("fx_add", e => AddEffectMenu(e.GetArgument(0).GetInt32(), Below(e.Event.CurrentElement)))
            .Event("fx_menu", e =>
            {
                if (e.Event.GetParameter("button", 0) == 1) // right-click
                    SlotMenu(e.GetArgument(0).GetInt32(), e.GetArgument(1).GetInt32(), Below(e.Event.CurrentElement));
            })
            .Event("arm", e => Track(e.GetArgument(0).GetInt32(), (t, track) => t.Midi.ToggleArm(track)))
            .Event("add_track", e => AddTrackMenu(Below(e.Event.CurrentElement)))
            .Event("select", e => SelectTrack(e.GetArgument(0).GetInt32()))
            .Event("rename", e => Rename(e.GetArgument(0).GetInt32()))
            .Event("mute", e => Track(e.GetArgument(0).GetInt32(), (t, track) => t.Document.SetTrackMute(track, !track.Mute)))
            .Event("solo", e => Track(e.GetArgument(0).GetInt32(), (t, track) => t.Document.SetTrackSolo(track, !track.Solo)))
            .Event("color", e =>
            {
                var index = e.GetArgument(0).GetInt32();
                ColorMenu(index, Below(e.Event.CurrentElement));
            })
            .Event("remove", e => Track(e.GetArgument(0).GetInt32(), (t, track) => t.Document.RemoveTrack(track)))
            .Event("instrument", e =>
            {
                var index = e.GetArgument(0).GetInt32();
                InstrumentMenu(index, Below(e.Event.CurrentElement));
            })
            .Event("audition", e => Track(e.GetArgument(0).GetInt32(), (t, track) => t.Controller.AuditionBriefly(track)))
            .Event("panel", e => Daw.SetPane(e.GetArgument(0).GetInt32() switch
            {
                1 => SongBottomPanel.Mixer,
                2 => SongBottomPanel.Curves,
                _ => SongBottomPanel.PianoRoll,
            }));
    }

    protected override void OnLoaded(RmlDocument document)
    {
        var body = document.AsElement();
        Listen(body, "change", OnChange);
        Listen(body, "mouseup", _ => _tab?.Document.History.EndMerge());
        ListenToSplitter("song-split-pane", (_, y) => DragPaneSplitter(y), Daw.SaveSettings);
        ListenToSplitter("song-split-browser", (x, _) => DragBrowserSplitter(x), Daw.SaveSettings);
        Listen(body, "dblclick", OnBrowserDoubleClick);
        Listen(body, "mousedown", OnBrowserPress);
        Listen(body, "mousemove", OnBrowserMove);
        Listen(body, "mouseup", OnBrowserRelease);
        Listen("song-adaptive", "click", e => Adaptive.Click(e));
        Listen("song-adaptive", "change", e => Adaptive.Change(e));
        Listen("song-adaptive", "dblclick", e => Adaptive.DoubleClick(e));
        Adaptive.Attach(document);
        _appliedBrowserWidth = float.NaN;
        _appliedPaneHeight = float.NaN;
        _arrangeImage = false;
        _rollImage = false;
        _docVersion = -1;
        _shownScroll = float.NaN;
    }

    /// <summary>Shows the canvases' images once their textures are published.</summary>
    public void SetImages(bool arrange, bool roll)
    {
        if (!IsLoaded)
            return;
        if (arrange != _arrangeImage)
        {
            _arrangeImage = arrange;
            SetImage("song-arrange-image", arrange ? "engine://" + SongView.ArrangeTexture : null);
        }

        if (roll != _rollImage)
        {
            _rollImage = roll;
            SetImage("song-roll-image", roll ? "engine://" + SongView.RollTexture : null);
        }
    }

    private void SetImage(string id, string? source)
    {
        var image = Document.GetElementById(id);
        if (image.IsNull)
            return;
        if (source is null)
            image.RemoveAttribute("src");
        else
            image.SetAttribute("src", source);
    }

    /// <summary>The project's songs the empty state lists are read again the next time it shows (a song was created or saved).</summary>
    public void InvalidateRecent()
    {
        _recentStale = true;
        Browser.Invalidate();
    }

    /// <summary>The songs the empty state lists (newest first), for tests and the File menu.</summary>
    public IReadOnlyList<string> RecentSongs => [.. _recent.Select(static r => r.Path)];

    /// <summary>Every frame (from the <see cref="SongView"/>): follows the open song, else shows the empty state.</summary>
    public void Tick(SongTab? tab)
    {
        if (!ReferenceEquals(tab, _tab))
        {
            _tab = tab;
            _docVersion = -1;
            _viewVersion = -1;
            if (tab is null)
                _recentStale = true; // the last song may have just been saved or created
        }

        if (!IsLoaded)
            return;
        TickBrowser(tab);
        if (_hasTab != tab is not null)
        {
            _hasTab = tab is not null;
            _model?.Dirty("has_tab");
        }

        if (tab is null)
        {
            ArrangeRect = default;
            RollRect = default;
            UpdateEmpty();
            return;
        }

        ApplyPaneHeight();
        ArrangeRect = RectOf("song-arrange");
        RollRect = tab.Panel is SongBottomPanel.PianoRoll or SongBottomPanel.Curves ? RectOf("song-roll") : default;

        if (tab.Document.Version != _docVersion || tab.ViewVersion != _viewVersion || tab.Midi.Version != _midiVersion)
            Rebuild(tab);
        UpdateMeters(tab);
        UpdateHeaderScroll(tab);
    }

    /// <summary>The splitter over the bottom pane is at this height of the window.</summary>
    internal void DragPaneSplitter(float y)
    {
        if (!IsLoaded || _tab is null || RectOf("song-bottom") is not { Height: > 0f } bottom)
            return;
        var height = bottom.Bottom - y - DawSettings.SplitterSize * 0.5f - RectOf("song-switcher").Height;
        Daw.Change(Daw.Settings with { PaneHeight = DawSettings.ClampPane(height, Daw.ViewArea.Height) });
        ApplyPaneHeight();
    }

    private void ApplyPaneHeight()
    {
        var height = Daw.PaneHeight;
        if (height == _appliedPaneHeight || Document.GetElementById("song-bottom") is not { IsNull: false } pane)
            return;
        _appliedPaneHeight = height;
        pane.SetProperty("height", RmlText.Dp(height));
    }

    private ToolRect RectOf(string id) => Daw.RectOf(Document.GetElementById(id));

    /// <summary>A canvas was clicked: the text field that had the keys has them no more.</summary>
    public void ReleaseFocus()
    {
        if (View.Host?.Context is { IsDisposed: false, FocusElement: { IsNull: false } focus })
            focus.Blur();
    }

    private void Rebuild(SongTab tab)
    {
        _docVersion = tab.Document.Version;
        _viewVersion = tab.ViewVersion;
        _midiVersion = tab.Midi.Version;
        var armed = tab.Midi.ArmedTrackId;
        var song = tab.Document.Song;
        _rows.Clear();
        _meterIds.Clear();
        for (var i = 0; i < song.Tracks.Count; i++)
        {
            var track = song.Tracks[i];
            var status = tab.Player.GetTrackStatus(track.Id) ?? "";
            var layer = song.Adaptive?.FindLayer(track.Layer);
            var layerIndex = layer is null ? -1 : song.Adaptive!.Layers.IndexOf(layer);
            _rows.Add(new Row
            {
                Index = i,
                Name = track.Name,
                Color = track.Color ?? SongCanvas.Palette[i % SongCanvas.Palette.Length],
                Instrument = track.Kind == SongTrackKind.Audio ? "Audio" : track.Instrument?.DisplayName ?? "No instrument",
                Slots = Slots(tab, track.Inserts),
                Audio = track.Kind == SongTrackKind.Audio,
                Mute = track.Mute,
                Solo = track.Solo,
                Armed = track.Id == armed,
                Selected = ReferenceEquals(track, tab.SelectedTrack),
                Status = status,
                Fader = Number(-Math.Clamp(track.VolumeDb, -60f, 6f)),
                Db = DbText(track.VolumeDb),
                Pan = Number(track.Pan),
                PanText = PanText(track.Pan),
                Tooltip = $"{track.Name} — {(track.Kind == SongTrackKind.Audio ? "audio track" : "instrument track")}; click to select, double-click to rename",
                Layer = layer?.Name ?? "Main",
                LayerColor = layer is null ? "#8b93a5" : layer.Color ?? SongCanvas.Palette[layerIndex % SongCanvas.Palette.Length],
            });
            _meterIds.Add("meter-" + i.ToString(CultureInfo.InvariantCulture));
        }

        if (_meterShown.Length != _rows.Count)
        {
            _meterShown = new int[_rows.Count];
            _meterLevel = new float[_rows.Count];
        }

        Array.Fill(_meterShown, -1);
        _masterShown = -1;
        _readOnly = tab.Document.IsReadOnly;
        _adaptive = song.Adaptive is not null;
        _notice = tab.Document.ReadOnlyNotice ?? "";
        _fileNotice = Daw.FileNotice ?? "";
        _panelRoll = tab.Panel == SongBottomPanel.PianoRoll;
        _panelMixer = tab.Panel == SongBottomPanel.Mixer;
        _panelCurves = tab.Panel == SongBottomPanel.Curves;
        _paneOpen = tab.Panel != SongBottomPanel.None;
        _clipInfo = ClipInfo(tab);
        _masterFader = Number(-Math.Clamp(song.Master.VolumeDb, -60f, 6f));
        _masterDb = DbText(song.Master.VolumeDb);
        _masterSlots.Clear();
        _masterSlots.AddRange(Slots(tab, song.Master.Inserts));
        _model?.DirtyAll();
    }

    private static string ClipInfo(SongTab tab)
    {
        if (tab.Panel == SongBottomPanel.Curves)
            return tab.Curves.Curve is { } curve && tab.Document.Song.Adaptive is { } adaptive
                ? $"{adaptive.FindLayer(curve.Layer)?.Name ?? curve.Layer} · {(curve.Target == Audio.Music.MusicCurveTarget.Volume ? "volume" : "cutoff")} over {curve.Parameter} · {curve.Points.Count} points"
                : "";
        if (tab.SelectedClip is not { } clip || tab.SelectedTrack is not { } track)
            return tab.SelectedTrack is { } t ? t.Name : "";
        var bar = tab.Document.Song.TicksPerBar;
        var first = clip.Start / bar + 1;
        var last = (clip.End - 1) / bar + 1;
        var bars = first == last ? $"bar {first}" : $"bars {first}–{last}";
        return clip is MidiClip midi
            ? $"{track.Name} · {bars} · {midi.Notes.Count} notes{(tab.SelectedNotes.Count > 0 ? $" ({tab.SelectedNotes.Count} selected)" : "")}"
            : $"{track.Name} · {bars} · {Path.GetFileName(((AudioClip)clip).File)}";
    }

    // The project's songs, read again when one was made.
    private void UpdateEmpty()
    {
        if (!_recentStale)
            return;
        _recentStale = false;
        _recent.Clear();
        var songs = FindSongs(Daw.ProjectRoot, MaxRecentSongs);
        for (var i = 0; i < songs.Count; i++)
            _recent.Add(new RecentSong { Index = i, Name = Path.GetFileNameWithoutExtension(songs[i]), Path = songs[i] });
        _model?.Dirty("recent");
    }

    /// <summary>How many of the project's songs the empty state and File › Recent Songs list.</summary>
    public const int MaxRecentSongs = 8;

    /// <summary>
    /// The project's songs (<c>.mfsong</c> under <paramref name="projectRoot"/>'s <c>Assets/</c>), most recently changed
    /// first, at most <paramref name="max"/>; none without a project or when the folder cannot be read.
    /// </summary>
    public static List<string> FindSongs(string projectRoot, int max)
    {
        var content = Path.Combine(projectRoot, AssetDatabase.ContentFolder);
        if (!Directory.Exists(content))
            return [];
        try
        {
            return [.. Directory.EnumerateFiles(content, "*.mfsong", SearchOption.AllDirectories)
                .Select(static f => new FileInfo(f))
                .OrderByDescending(static f => f.LastWriteTimeUtc)
                .ThenBy(static f => f.FullName, StringComparer.Ordinal)
                .Take(max)
                .Select(static f => f.FullName)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Studio] Could not list the project's songs: {e.Message}");
            return [];
        }
    }

    // Peak meters: −60…+6 dB, falling back at about 24 dB/s; only changed heights touch the DOM.
    private void UpdateMeters(SongTab tab)
    {
        if (tab.Panel != SongBottomPanel.Mixer)
            return;
        var tracks = tab.Document.Song.Tracks;
        for (var i = 0; i < _meterIds.Count && i < tracks.Count && i < _meterLevel.Length; i++)
        {
            _meterLevel[i] = Fall(_meterLevel[i], tab.Player.TakeTrackPeak(tracks[i].Id));
            var pct = PercentOf(_meterLevel[i]);
            if (pct == _meterShown[i])
                continue;
            _meterShown[i] = pct;
            var element = Document.GetElementById(_meterIds[i]);
            if (!element.IsNull)
                element.SetProperty("height", Percent[pct]);
        }

        _masterLevel = Fall(_masterLevel, tab.Player.TakeMasterPeak());
        var master = PercentOf(_masterLevel);
        if (master != _masterShown)
        {
            _masterShown = master;
            var element = Document.GetElementById("meter-master");
            if (!element.IsNull)
                element.SetProperty("height", Percent[master]);
        }
    }

    private static float Fall(float shown, float peak) => MathF.Max(peak, shown * 0.92f);

    private static int PercentOf(float linear)
    {
        if (linear <= 1e-6f)
            return 0;
        var db = 20 * MathF.Log10(linear);
        return Math.Clamp((int)MathF.Round((db + 60) / 66 * 100), 0, 100);
    }

    private void UpdateHeaderScroll(SongTab tab)
    {
        if (tab.ArrangeScrollY == _shownScroll)
            return;
        _shownScroll = tab.ArrangeScrollY;
        var list = Document.GetElementById("song-header-list");
        if (!list.IsNull)
            list.SetProperty("top", (-tab.ArrangeScrollY).ToString("0.#", CultureInfo.InvariantCulture) + "dp");
    }

    // ── Edits ────────────────────────────────────────────────────────────────────────────────────────────────────

    private void OnChange(RmlEvent e)
    {
        if (e.Target.Id == "song-browser-search")
        {
            Browser.Search = e.Value;
            return;
        }

        if (_tab is not { } tab || tab.Document.IsReadOnly)
            return;
        var target = e.Target;
        var value = e.Value;
        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            return;
        var song = tab.Document.Song;
        if (target.HasAttribute("data-master"))
        {
            var db = -number;
            if (MathF.Abs(db - song.Master.VolumeDb) > 0.01f)
                Guard("Could not set the volume", () => tab.Document.SetMasterVolume(db <= -60 ? AudioMath.SilenceDb : db, "song-master"));
        }
        else if (target.GetAttribute("data-vol") is { } vol && TrackAt(tab, vol) is { } volTrack)
        {
            var db = -number;
            if (MathF.Abs(db - volTrack.VolumeDb) > 0.01f && !(db <= -60 && volTrack.VolumeDb <= -60))
                Guard("Could not set the volume", () => tab.Document.SetTrackVolume(volTrack, db <= -60 ? AudioMath.SilenceDb : db, "song-vol-" + volTrack.Id));
        }
        else if (target.GetAttribute("data-pan") is { } pan && TrackAt(tab, pan) is { } panTrack)
        {
            if (MathF.Abs(number - panTrack.Pan) > 0.001f)
                Guard("Could not set the pan", () => tab.Document.SetTrackPan(panTrack, Math.Clamp(number, -1, 1), "song-pan-" + panTrack.Id));
        }
    }

    private static SongTrack? TrackAt(SongTab tab, string index) =>
        int.TryParse(index, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && (uint)i < (uint)tab.Document.Song.Tracks.Count
            ? tab.Document.Song.Tracks[i]
            : null;

    private void Song(Action<SongTab> action)
    {
        if (_tab is { } tab)
            Guard("Song edit failed", () => action(tab));
    }

    /// <summary>Song › Add Instrument/Audio Track: a new track of <paramref name="kind"/>, selected.</summary>
    public void AddTrack(SongTrackKind kind) => Song(tab =>
    {
        if (tab.Document.IsReadOnly)
            return;
        var track = tab.Document.AddTrack(kind);
        tab.SelectClip(track, null);
    });

    private void Track(int index, Action<SongTab, SongTrack> action)
    {
        if (_tab is { } tab && (uint)index < (uint)tab.Document.Song.Tracks.Count)
        {
            var track = tab.Document.Song.Tracks[index];
            Guard("Song edit failed", () => action(tab, track));
        }
    }

    private void SelectTrack(int index) => Track(index, (tab, track) =>
    {
        if (ReferenceEquals(tab.SelectedTrack, track))
            return;
        tab.SelectClip(track, track.Clips.Count > 0 ? track.Clips[0] : null);
    });

    private void Rename(int index) => Track(index, (tab, track) => Daw.Message.Show(new MessageRequest
    {
        Title = "Rename Track",
        Message = $"New name for {track.Name}:",
        Input = track.Name,
        Buttons = ["Rename", "Cancel"],
        DefaultButton = 0,
        CancelButton = 1,
        Callback = (button, text) =>
        {
            if (button == 0 && !string.IsNullOrWhiteSpace(text) && tab.Document.Song.Tracks.Contains(track))
                Guard("Could not rename the track", () => tab.Document.RenameTrack(track, text.Trim()));
        },
    }));

    private static readonly (string Name, string Hex)[] Colors =
    [
        ("Cyan", "#22d3ee"), ("Violet", "#a78bfa"), ("Amber", "#f59e0b"), ("Teal", "#5eead4"),
        ("Pink", "#f472b6"), ("Lime", "#a3e635"), ("Blue", "#60a5fa"), ("Orange", "#fb923c"),
    ];

    private void ColorMenu(int index, (float X, float Y) at)
    {
        if (_tab is not { } tab || (uint)index >= (uint)tab.Document.Song.Tracks.Count)
            return;
        var track = tab.Document.Song.Tracks[index];
        var items = new List<MenuItem> { MenuItem.Header("Track colour") };
        foreach (var (name, hex) in Colors)
            items.Add(new MenuItem(name, "color:" + hex, Css: string.Equals(track.Color, hex, StringComparison.OrdinalIgnoreCase) ? "current" : null, Icon: "palette"));
        items.Add(new MenuItem("Automatic", "color:", Css: track.Color is null ? "current" : null, Icon: "refresh"));
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            var hex = command["color:".Length..];
            if (tab.Document.Song.Tracks.Contains(track))
                Guard("Could not set the colour", () => tab.Document.SetTrackColor(track, hex.Length == 0 ? null : hex));
        });
    }

    // A track's layer chip: Main, the song's layers, or a new one (made and assigned as two steps).
    private void LayerMenu(int index, (float X, float Y) at)
    {
        if (_tab is not { } tab || (uint)index >= (uint)tab.Document.Song.Tracks.Count || tab.Document.Song.Adaptive is not { } adaptive)
            return;
        var track = tab.Document.Song.Tracks[index];
        var editable = !tab.Document.IsReadOnly;
        var items = new List<MenuItem>
        {
            MenuItem.Header("Layer"),
            new("Main", "layer:", Enabled: editable, Css: adaptive.FindLayer(track.Layer) is null ? "current" : null, Icon: "stack-2"),
        };
        foreach (var layer in adaptive.Layers)
            items.Add(new MenuItem(layer.Name, "layer:" + layer.Id, Enabled: editable, Css: track.Layer == layer.Id ? "current" : null, Icon: "stack-2"));
        items.Add(MenuItem.Separator);
        items.Add(new MenuItem("New Layer…", "new", Enabled: editable, Icon: "plus"));
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            if (!tab.Document.Song.Tracks.Contains(track))
                return;
            if (command == "new")
            {
                Daw.Message.Show(new MessageRequest
                {
                    Title = "New Layer",
                    Message = $"A name for the layer {track.Name} goes in (its stems bake per section):",
                    Input = "Layer " + (adaptive.Layers.Count + 1).ToString(CultureInfo.InvariantCulture),
                    Buttons = ["Create", "Cancel"],
                    DefaultButton = 0,
                    CancelButton = 1,
                    Callback = (button, text) =>
                    {
                        if (button != 0 || string.IsNullOrWhiteSpace(text) || !tab.Document.Song.Tracks.Contains(track))
                            return;
                        Guard("Could not add the layer", () =>
                        {
                            var created = tab.Document.AddLayer(text.Trim());
                            tab.Document.SetTrackLayer(track, created.Id);
                        });
                    },
                });
                return;
            }

            if (command.StartsWith("layer:", StringComparison.Ordinal))
            {
                var id = command["layer:".Length..];
                Guard("Could not set the layer", () => tab.Document.SetTrackLayer(track, id.Length == 0 ? null : id));
            }
        });
    }

    // The synth's window right away for who has nothing else to choose from.
    private void InstrumentMenu(int index, (float X, float Y) at) => Track(index, (tab, track) =>
    {
        var instruments = Daw.Catalog().Instruments.ToList();
        var isSynth = track.Instrument?.IsWavetable == true;
        if (isSynth && instruments.Count == 0)
        {
            Daw.SynthWindow.Open(tab, track);
            return;
        }

        var editable = !tab.Document.IsReadOnly;
        var current = track.Instrument?.Plugin?.ClassId;
        List<MenuItem> items = [];
        if (isSynth || current is not null)
        {
            items.Add(new MenuItem($"Open {track.Instrument!.DisplayName}…", "open", Icon: "app-window"));
            items.Add(MenuItem.Separator);
        }

        items.Add(MenuItem.Header("Instrument"));
        items.Add(new MenuItem(SynthParams.ProductName, "inst:wavetable", Enabled: editable && !isSynth, Css: isSynth ? "current" : null, Icon: "wave-square"));
        foreach (var plugin in instruments)
        {
            var isCurrent = string.Equals(current, plugin.ClassId, StringComparison.OrdinalIgnoreCase);
            items.Add(new MenuItem(plugin.DisplayName, "vsti:" + plugin.ClassId, Enabled: editable && !isCurrent, Css: isCurrent ? "current" : null, Icon: "piano"));
        }

        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            if (!tab.Document.Song.Tracks.Contains(track))
                return;
            if (command != "open")
                Browser.Apply(tab, command, track, null);
            else if (track.Instrument is { IsWavetable: true })
                Daw.SynthWindow.Open(tab, track);
            else if (track.Instrument is { } instrument)
                Daw.OpenPlugin(tab, instrument);
        });
    });

    // A strip's insert slots: name (a missing plugin or unknown effect marked), bypass and a tooltip.
    private List<SlotRow> Slots(SongTab tab, List<PluginInsert> inserts)
    {
        var catalog = Daw.Catalog();
        var slots = new List<SlotRow>(inserts.Count);
        for (var i = 0; i < inserts.Count; i++)
        {
            var insert = inserts[i];
            var missing = insert.IsBuiltin ? BuiltinEffects.Find(insert.Builtin!) is null : catalog.Find(insert.Plugin?.ClassId) is null;
            var name = InsertName(insert);
            slots.Add(new SlotRow
            {
                Index = i,
                Name = name,
                Bypass = insert.Bypass,
                Missing = missing,
                Tooltip = (missing ? $"{name} — is not on this computer, and passes the sound through" : $"{name} — click to open its window") +
                          "; right-click: bypass, move, replace or remove",
            });
        }

        return slots;
    }

    // The insert at slot `slot` of track `index` (−1: the master).
    private void Slot(int index, int slot, Action<SongTab, SongTrack?, PluginInsert> action)
    {
        if (_tab is not { } tab || index >= tab.Document.Song.Tracks.Count)
            return;
        var track = index >= 0 ? tab.Document.Song.Tracks[index] : null;
        var inserts = track?.Inserts ?? tab.Document.Song.Master.Inserts;
        if ((uint)slot < (uint)inserts.Count)
            Guard("Could not change the insert", () => action(tab, track, inserts[slot]));
    }

    private void OpenSlot(int index, int slot) => Slot(index, slot, (tab, track, insert) =>
    {
        if (insert.IsBuiltin)
            Daw.PluginWindow.Open(tab, track, insert);
        else
            Daw.OpenPlugin(tab, insert);
    });

    // The empty slot: the effects by category, and the computer's.
    private void AddEffectMenu(int index, (float X, float Y) at)
    {
        if (_tab is not { } tab || index >= tab.Document.Song.Tracks.Count || tab.Document.IsReadOnly)
            return;
        var track = index >= 0 ? tab.Document.Song.Tracks[index] : null;
        var items = new List<MenuItem>();
        foreach (var category in Enum.GetValues<BuiltinCategory>())
        {
            items.Add(MenuItem.Header(BuiltinEffects.CategoryName(category)));
            foreach (var info in BuiltinEffects.InCategory(category))
                items.Add(new MenuItem(info.Name, "fx:" + info.Id, Icon: info.Icon));
        }

        AddPluginItems(items, editable: true);
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            if (command is not null && (track is null || tab.Document.Song.Tracks.Contains(track)))
                Browser.Apply(tab, command, track, null);
        });
    }

    private void AddPluginItems(List<MenuItem> items, bool editable)
    {
        var effects = Daw.Catalog().Effects.ToList();
        if (effects.Count > 0)
            items.Add(MenuItem.Header("VST3"));
        foreach (var plugin in effects)
            items.Add(new MenuItem(plugin.DisplayName, "vst:" + plugin.ClassId, Enabled: editable, Icon: "plug"));
    }

    // A slot's right-click menu: open, bypass, move, replace (the add menu's effects) or remove.
    private void SlotMenu(int index, int slot, (float X, float Y) at)
    {
        if (_tab is not { } tab || index >= tab.Document.Song.Tracks.Count)
            return;
        var track = index >= 0 ? tab.Document.Song.Tracks[index] : null;
        var inserts = track?.Inserts ?? tab.Document.Song.Master.Inserts;
        if ((uint)slot >= (uint)inserts.Count)
            return;
        var insert = inserts[slot];
        var editable = !tab.Document.IsReadOnly;
        var items = new List<MenuItem>
        {
            MenuItem.Header($"{slot + 1}. {InsertName(insert)}"),
            new("Open", "open", Icon: "app-window"),
            new(insert.Bypass ? "Enable" : "Bypass", "bypass", Enabled: editable, Icon: "power"),
            new("Move Up", "up", Enabled: editable && slot > 0, Icon: "arrow-up"),
            new("Move Down", "down", Enabled: editable && slot < inserts.Count - 1, Icon: "arrow-down"),
            new("Remove", "remove", Enabled: editable, Icon: "trash"),
            MenuItem.Header("Replace with"),
        };
        foreach (var info in BuiltinEffects.All)
            items.Add(new MenuItem(info.Name, "fx:" + info.Id, Enabled: editable, Icon: info.Icon));
        AddPluginItems(items, editable);
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            if (command is null || !inserts.Contains(insert) || (track is not null && !tab.Document.Song.Tracks.Contains(track)))
                return;
            var i = inserts.IndexOf(insert);
            switch (command)
            {
                case "open":
                    OpenSlot(index, i);
                    break;
                case "bypass":
                    Guard("Could not bypass the insert", () => tab.Document.SetInsertBypass(insert, !insert.Bypass));
                    break;
                case "up":
                    Guard("Could not move the insert", () => tab.Document.MoveInsert(track, insert, i - 1));
                    break;
                case "down":
                    Guard("Could not move the insert", () => tab.Document.MoveInsert(track, insert, i + 1));
                    break;
                case "remove":
                    Guard("Could not remove the insert", () => tab.Document.RemoveInsert(track, insert));
                    break;
                default:
                    Browser.Apply(tab, command, track, insert);
                    break;
            }
        });
    }

    // ── The Browser ──────────────────────────────────────────────────────────────────────────────────────────────

    // Every frame: shows or hides it, its width, its rows (rebuilt on change), and a plugin drag's ghost.
    private void TickBrowser(SongTab? tab)
    {
        var open = Daw.Settings.ShowBrowser;
        if (open != _browserOpen)
        {
            _browserOpen = open;
            _model?.Dirty("browser_open");
        }

        var adaptiveTab = Daw.Settings.AdaptiveTab;
        if (adaptiveTab != _adaptiveTab)
        {
            _adaptiveTab = adaptiveTab;
            _model?.Dirty("adaptive_tab");
        }

        if (open && adaptiveTab)
            Adaptive.Tick(tab);

        if (open)
        {
            var width = Daw.BrowserWidth;
            if (width != _appliedBrowserWidth && Document.GetElementById("song-browser") is { IsNull: false } browser)
            {
                _appliedBrowserWidth = width;
                browser.SetProperty("width", RmlText.Dp(width));
            }

            if (Browser.Update(tab))
                _model?.Dirty("browser");
        }

        // A drag ends with the button (a release over the song's canvases is the SongView's); the ghost follows the mouse.
        if (Browser.Drag is not { } drag)
            return;
        var ghost = Document.GetElementById("song-drag-ghost");
        if (!Daw.IsMouseDown && ++_dragUpFrames > 1)
        {
            Browser.CancelDrag();
            ghost.SetClass("hidden", true);
            return;
        }

        if (ghost.IsClassSet("hidden"))
        {
            ghost.SetClass("hidden", false);
            Document.GetElementById("song-drag-icon").SetClassNames(drag.Icon);
            Document.GetElementById("song-drag-label").SetInnerRml(RmlText.Escape(drag.Label));
        }

        var (mouse, origin) = (Daw.Mouse, Daw.ViewArea);
        ghost.SetProperty("left", RmlText.Dp(mouse.X - origin.X + 14));
        ghost.SetProperty("top", RmlText.Dp(mouse.Y - origin.Y + 10));
    }

    /// <summary>The Browser's splitter moved to <paramref name="x"/> (window dp, its centre): the Browser takes the width to its right.</summary>
    internal void DragBrowserSplitter(float x)
    {
        var area = Daw.ViewArea;
        Daw.Change(Daw.Settings with { BrowserWidth = DawSettings.ClampBrowser(area.Right - x - DawSettings.SplitterSize * 0.5f, area.Width) });
    }

    private static int BrowserRow(RmlEvent e) =>
        FindAttribute(e.Target, "data-b") is { } attr && int.TryParse(attr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ? index : -1;

    protected override void OnClick(RmlEvent e)
    {
        if (BrowserRow(e) is >= 0 and var index)
            Browser.Click(index);
    }

    private void OnBrowserDoubleClick(RmlEvent e)
    {
        if (BrowserRow(e) is >= 0 and var index)
            Browser.DoubleClick(index);
    }

    private void OnBrowserPress(RmlEvent e)
    {
        _pressedRow = e.GetParameter("button", 0) == 0 ? BrowserRow(e) : -1;
        _pressedAt = Daw.MouseOf(e);
    }

    private void OnBrowserMove(RmlEvent e)
    {
        if (_pressedRow < 0 || Browser.Drag is not null)
            return;
        var (x, y) = Daw.MouseOf(e);
        var (dx, dy) = (x - _pressedAt.X, y - _pressedAt.Y);
        if (dx * dx + dy * dy < DragThreshold * DragThreshold)
            return;
        if (Browser.BeginDrag(_pressedRow))
            _dragUpFrames = 0;
        _pressedRow = -1;
    }

    // A release over a track header, mixer strip or insert slot drops the dragged plugin there.
    private void OnBrowserRelease(RmlEvent e)
    {
        _pressedRow = -1;
        if (Browser.Drag is null)
            return;
        if (FindAttribute(e.Target, "data-drop") is { } target)
            Browser.Drop(target);
        else
            Browser.CancelDrag();
        Document.GetElementById("song-drag-ghost").SetClass("hidden", true);
    }

    private static string InsertName(PluginInsert insert) => insert.Plugin is { } p && !insert.IsBuiltin
        ? string.IsNullOrEmpty(p.Vendor) ? p.Name ?? p.ClassId ?? "plugin" : $"{p.Name} ({p.Vendor})"
        : insert.DisplayName;

    private void AddTrackMenu((float X, float Y) at)
    {
        if (_tab is not { } tab || tab.Document.IsReadOnly)
            return;
        Daw.Popup.Show(
        [
            new MenuItem("Instrument Track", "instrument", Icon: "music"),
            new MenuItem("Audio Track", "audio", Icon: "file-music"),
        ], at.X, at.Y, command => Guard("Could not add the track", () =>
        {
            var kind = command == "audio" ? SongTrackKind.Audio : SongTrackKind.Instrument;
            var track = tab.Document.AddTrack(kind);
            tab.SelectClip(track, null);
        }));
    }

    internal static string QuantizeLabel(MidiQuantize quantize) => quantize switch
    {
        MidiQuantize.Sixteenth => "1/16",
        MidiQuantize.Eighth => "1/8",
        _ => "Off",
    };

    /// <summary>The input quantize menu at <paramref name="at"/> (the toolbar's Input Quantize button).</summary>
    internal void QuantizeMenu((float X, float Y) at)
    {
        if (_tab is not { } tab)
            return;
        var items = new List<MenuItem> { MenuItem.Header("Input quantize") };
        foreach (var q in (ReadOnlySpan<MidiQuantize>)[MidiQuantize.Off, MidiQuantize.Sixteenth, MidiQuantize.Eighth])
            items.Add(new MenuItem(QuantizeLabel(q), "quantize:" + (int)q, Css: q == tab.Midi.Quantize ? "current" : null, Icon: q == MidiQuantize.Off ? "x" : "keyboard"));
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            if (int.TryParse(command.AsSpan(9), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                tab.Midi.Quantize = (MidiQuantize)value;
                _midiVersion = -1;
            }
        });
    }

    /// <summary>The snap menu at <paramref name="at"/> (the toolbar's Snap button).</summary>
    internal void SnapMenu((float X, float Y) at)
    {
        if (_tab is not { } tab)
            return;
        var items = new List<MenuItem> { MenuItem.Header("Snap") };
        foreach (var snap in SongGrid.All)
            items.Add(new MenuItem(SongGrid.Label(snap), "snap:" + (int)snap, Css: snap == tab.Snap ? "current" : null, Icon: snap == SongSnap.Off ? "x" : "magnet"));
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            if (int.TryParse(command.AsSpan(5), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                tab.Snap = (SongSnap)value;
                tab.Touch();
            }
        });
    }

    private static readonly (int Beats, int Unit)[] Signatures = [(2, 4), (3, 4), (4, 4), (5, 4), (6, 8), (7, 8), (12, 8)];

    /// <summary>The time signature menu at <paramref name="at"/> (the toolbar's Time Signature button).</summary>
    internal void SignatureMenu((float X, float Y) at)
    {
        if (_tab is not { } tab || tab.Document.IsReadOnly)
            return;
        var current = tab.Document.Song.TimeSignature;
        var items = new List<MenuItem> { MenuItem.Header("Time signature") };
        foreach (var (beats, unit) in Signatures)
            items.Add(new MenuItem($"{beats} / {unit}", $"sig:{beats}:{unit}",
                Css: current.Length == 2 && current[0] == beats && current[1] == unit ? "current" : null, Icon: "clock"));
        Daw.Popup.Show(items, at.X, at.Y, command =>
        {
            var parts = command.Split(':');
            if (parts.Length == 3 && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var b) && int.TryParse(parts[2], CultureInfo.InvariantCulture, out var u))
                Guard("Could not set the time signature", () => tab.Document.SetTimeSignature(b, u));
        });
    }

    private static string Number(float value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static readonly bool s_canEncode = PluginHostClient.IsAvailable;

    internal static string RenderTooltip(SongTab tab)
    {
        var output = SongRenderer.OutputPathFor(tab.Document.Song, tab.Document.Name, s_canEncode);
        var format = output.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            ? $"Ogg Vorbis, quality {tab.Document.Song.Render.Quality}"
            : tab.Document.Song.Render.SampleFormat == SongSampleFormat.Pcm16 ? "16-bit WAV" : "32-bit float WAV";
        return $"Render — write {output} ({format}) and its loop points";
    }

    private static string DbText(float db) => db <= -60 ? "−∞ dB" : db.ToString("0.0", CultureInfo.InvariantCulture) + " dB";

    private static string PanText(float pan) => MathF.Abs(pan) < 0.005f ? "C"
        : (pan < 0 ? "L" : "R") + MathF.Round(MathF.Abs(pan) * 100).ToString(CultureInfo.InvariantCulture);

    private static string[] BuildPercent()
    {
        var result = new string[101];
        for (var i = 0; i <= 100; i++)
            result[i] = i.ToString(CultureInfo.InvariantCulture) + "%";
        return result;
    }
}
