using System.Globalization;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.Studio.Daw;

/// <summary>The bar at the top: menus, the transport, what the song is set to, and which panels are open. Only what is another than the last time is written, so a frame allocates nothing.</summary>
internal sealed class DawBar(DawWindow daw) : DawDocument(daw, "bar.rml")
{
    /// <summary>In dp, as in bar.rml.</summary>
    public const float Height = 36f;

    // How long a message stays, in seconds.
    private const float MessageTime = 8f;

    // They do nothing without a song.
    private static readonly string[] s_songButtons =
    [
        "song-rewind", "song-play", "song-stop", "song-record", "song-loop", "song-sig", "song-snap", "song-quantize", "song-render", "song-render-menu", "song-view-roll", "song-view-mixer",
    ];

    private Shown _shown = Shown.Nothing;
    private SongTab? _tab;
    private bool _isTypingTempo;
    private float _messageLeft;
    private bool _wasPlaying;
    private int _gapsBefore;
    private int _gaps; // since it was last played

    // What the document says; other values than any song's when it is new.
    private struct Shown
    {
        public bool? HasSong, Playing, Recording, Loop, ReadOnly, Editable, Roll, Mixer, Right, Dirty;
        public string? File;
        public double Tempo;
        public int Beats, Unit, Snap, Quantize, Underruns, Render;
        public long Position;

        public static Shown Nothing => new() { Tempo = double.NaN, Beats = -1, Unit = -1, Snap = -1, Quantize = -1, Position = -2, Underruns = -1, Render = -3 };
    }

    protected override void OnLoaded(RmlDocument document)
    {
        _shown = Shown.Nothing;
        _isTypingTempo = false;
        Listen("song-tempo", "change", OnTempo);
        Listen("song-tempo", "focus", _ => _isTypingTempo = true);
        Listen("song-tempo", "blur", _ =>
        {
            _isTypingTempo = false;
            _tab?.Document.History.EndMerge();
            _shown.Tempo = double.NaN; // as the song has it
        });
    }

    /// <summary>Under one of its buttons.</summary>
    public (float X, float Y) Below(string id) => Below(View.FindLive(id));

    /// <summary>Shows a message for a while.</summary>
    public void Say(string text)
    {
        SetText("daw-message", text);
        _messageLeft = MessageTime;
    }

    // One step to undo until the field is left.
    private void OnTempo(RmlEvent e)
    {
        if (_isTypingTempo && _tab is { Document.IsReadOnly: false } tab && double.TryParse(e.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var tempo) && tempo is >= 20 and <= 999 &&
            Math.Abs(tempo - tab.Document.Song.Tempo) > 1e-6)
        {
            Guard("Could not set the tempo", () => tab.Document.SetTempo(tempo, "song-tempo"));
            _shown.Tempo = tempo;
        }
    }

    /// <summary>Once a frame.</summary>
    /// <param name="tab">The open song.</param>
    /// <param name="delta">Seconds.</param>
    public void Tick(SongTab? tab, float delta)
    {
        if (!EnsureLoaded())
            return;
        if (_messageLeft > 0f && (_messageLeft -= delta) <= 0f)
            SetText("daw-message", "");
        if (!ReferenceEquals(tab, _tab))
        {
            _tab = tab;
            (_wasPlaying, _gaps) = (false, 0);
            _shown = Shown.Nothing with { Render = _shown.Render };
        }

        if (Differs(ref _shown.HasSong, tab is not null))
        {
            foreach (var id in s_songButtons)
                SetElementClass(id, "disabled", tab is null);
        }

        SetActive("song-view-browser", Daw.Settings.ShowBrowser, ref _shown.Right);
        SetActive("song-play", tab?.Player.IsPlaying == true || tab?.IsPlayingAdaptive == true, ref _shown.Playing);
        SetActive("song-record", tab?.Midi.IsRecording == true, ref _shown.Recording);
        SetActive("song-loop", tab?.Document.Song.Loop.Enabled == true, ref _shown.Loop);
        SetActive("song-view-roll", tab?.Panel == SongBottomPanel.PianoRoll, ref _shown.Roll);
        SetActive("song-view-mixer", tab?.Panel == SongBottomPanel.Mixer, ref _shown.Mixer);
        ShowName(tab);
        ShowEditable(tab);
        ShowTime(tab);
        ShowPosition(tab);
        ShowUnderruns(tab);
        if (tab is not null)
            ShowRender(tab);
    }

    private static bool Differs(ref bool? shown, bool value)
    {
        if (shown == value)
            return false;
        shown = value;
        return true;
    }

    private void SetActive(string id, bool active, ref bool? shown)
    {
        if (Differs(ref shown, active))
            SetElementClass(id, "active", active);
    }

    private void ShowName(SongTab? tab)
    {
        var file = tab?.FilePath ?? "";
        if (ReferenceEquals(file, _shown.File) && _shown.Dirty == (tab?.IsDirty == true))
            return;
        (_shown.File, _shown.Dirty) = (file, tab?.IsDirty == true);
        var name = tab?.Document.Name ?? "";
        SetText("song-name", _shown.Dirty == true ? name + "*" : name);
    }

    private void ShowEditable(SongTab? tab)
    {
        if (Differs(ref _shown.Editable, tab is { Document.IsReadOnly: false }))
        {
            var tempo = Document.GetElementById("song-tempo");
            if (_shown.Editable == true)
                tempo.RemoveAttribute("disabled");
            else
                tempo.SetAttribute("disabled", "");
        }

        if (!Differs(ref _shown.ReadOnly, tab?.Document.IsReadOnly == true))
            return;
        SetElementClass("song-readonly", "hidden", _shown.ReadOnly != true);
        Document.GetElementById("song-readonly").SetAttribute("data-tooltip", tab?.Document.ReadOnlyNotice ?? "This song is read-only");
    }

    private void ShowTime(SongTab? tab)
    {
        if (tab is null)
        {
            if (_shown.Tempo == 0)
                return;
            _shown.Tempo = 0;
            Document.GetElementById("song-tempo").SetValue("");
            return;
        }

        var song = tab.Document.Song;
        if (!_isTypingTempo && song.Tempo != _shown.Tempo)
        {
            _shown.Tempo = song.Tempo;
            Document.GetElementById("song-tempo").SetValue(song.Tempo.ToString("0.##", CultureInfo.InvariantCulture));
        }

        var (beats, unit) = song.TimeSignature is [var b, var u, ..] ? (b, u) : (4, 4);
        if (beats != _shown.Beats || unit != _shown.Unit)
        {
            (_shown.Beats, _shown.Unit) = (beats, unit);
            SetText("song-sig", string.Create(CultureInfo.InvariantCulture, $"{beats} / {unit}"));
        }

        if ((int)tab.Snap != _shown.Snap)
        {
            _shown.Snap = (int)tab.Snap;
            SetText("song-snap-label", SongGrid.Label(tab.Snap));
        }

        if ((int)tab.Midi.Quantize != _shown.Quantize)
        {
            _shown.Quantize = (int)tab.Midi.Quantize;
            SetText("song-quantize-label", SongPanel.QuantizeLabel(tab.Midi.Quantize));
        }
    }

    private void ShowPosition(SongTab? tab)
    {
        var position = -1L;
        if (tab is not null)
        {
            position = (long)tab.PlayheadTicks;
            position -= position % Math.Max(1, tab.Document.Song.Ppq / 64);
        }

        if (position == _shown.Position)
            return;
        _shown.Position = position;
        var element = Document.GetElementById("song-pos");
        element.SetClass("empty", tab is null);
        Span<char> text = stackalloc char[24];
        element.SetInnerRml(tab is null ? "" : text[..SongGrid.FormatPosition(text, position, tab.Document.Song)]);
    }

    // How often its thread was late while it played, which is heard as gaps.
    private void ShowUnderruns(SongTab? tab)
    {
        var isPlaying = tab?.Player.IsPlaying == true || tab?.IsPlayingAdaptive == true;
        var total = tab is null ? 0 : tab.Player.Underruns + tab.Player.PluginXruns;
        if (isPlaying && !_wasPlaying)
            _gapsBefore = total; // nobody hears those of a song that stands still, such as when it is opened
        _wasPlaying = isPlaying;
        if (isPlaying)
            _gaps = total - _gapsBefore;
        var count = _gaps;
        if (count == _shown.Underruns)
            return;
        _shown.Underruns = count;
        var element = Document.GetElementById("song-xruns");
        element.SetClass("hidden", count == 0);
        Span<char> text = stackalloc char[24];
        count.TryFormat(text, out var length, provider: CultureInfo.InvariantCulture);
        var word = count == 1 ? " gap" : " gaps";
        word.CopyTo(text[length..]);
        element.SetInnerRml(text[..(length + word.Length)]);
    }

    // The button bakes an adaptive song and renders any other, and stops either while it runs.
    private void ShowRender(SongTab tab)
    {
        var isAdaptive = tab.Document.Song.Adaptive is not null;
        var (render, bake) = (Daw.SongView.RenderJob, Daw.SongView.BakeJob);
        var percent = bake is not null ? (int)(bake.Progress * 100) : render is not null ? (int)(render.Progress * 100) : -1;
        var shown = (isAdaptive ? 1000 : 0) + (bake is not null ? 500 : 0) + percent;
        if (shown == _shown.Render)
            return;
        _shown.Render = shown;
        var isBake = bake is not null || (isAdaptive && render is null);
        var button = Document.GetElementById("song-render");
        button.SetAttribute("data-command", isBake ? "song.bake" : "song.render");
        Document.GetElementById("song-render-icon").SetClassNames("icon icon-sm icon-" + (isBake ? "package" : "download"));
        SetText("song-render-label", percent >= 0 ? string.Create(CultureInfo.InvariantCulture, $"Cancel {percent} %") : isBake ? "Bake" : "Render");
        button.SetAttribute("data-tooltip", percent >= 0
            ? $"Cancel — {bake?.Status ?? "rendering"}; what was written before stays"
            : isBake
                ? "Bake (Ctrl+B) — writes the stems and the .mfmusic that the game plays"
                : SongPanel.RenderTooltip(tab));
    }
}
