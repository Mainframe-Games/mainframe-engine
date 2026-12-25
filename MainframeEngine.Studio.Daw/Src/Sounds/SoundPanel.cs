using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using System.Globalization;
using System.Numerics;
using System.Text;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.Studio.Daw;

/// <summary>
/// An impact or a granular sound in place of the song (docs/audio/daw.md#sounds). At the top, what it is made of: the tones, or a recording with the region of its grains. Below, its knobs, and what it is tried on: a pad that is hit, or the
/// curves over what the game sets. Everything done to it is a step of its <see cref="SoundDocument"/>.
/// </summary>
internal sealed partial class SoundPanel : DawDocument
{
    private const string MainTexture = "sound-main";
    private const string PadTexture = "sound-pad";
    private const string Bus = "Master"; // without the effects of the game's buses
    private const double RestartSeconds = 0.12;

    private readonly SoundKnobs _knobs;
    private readonly Picture _main;
    private readonly Picture _pad;
    private SoundDocument? _sound;
    private string _built = ""; // what the rows and knobs are of
    private int _version = -1;
    private bool _isStale;
    private bool _isDirtyShown;
    private bool _isPlayingShown;
    private AudioVoiceHandle _voice;
    private long _playedAt;
    private int _playedVersion;
    private Picture? _pressed; // the mouse is down in it
    private int _drags; // one key each

    public SoundPanel(DawWindow daw)
        : base(daw, "sound.rml")
    {
        Visible = false;
        _knobs = new SoundKnobs(daw, "sk");
        _main = new Picture(daw, MainTexture);
        _pad = new Picture(daw, PadTexture);
    }

    internal SoundKnobs Knobs => _knobs;

    private AudioServer? Audio => Daw.Tree?.Servers.Get<AudioServer>();

    /// <summary>Shows another sound, or none.</summary>
    public void Show(SoundDocument? sound)
    {
        Stop();
        _sound = sound;
        (_built, _version, _pressed) = ("", -1, null);
        (_layer, _clip, _curve, _point, _tone) = (0, 0, 0, -1, -1);
        _values.Clear();
        _hits.Last = null;
        (_hitImpulse, _hitEdge) = (sound?.Impact?.FullImpulse ?? 10f, 0.7f);
        if (sound is null)
            HideAndReleaseFocus();
        else
            Visible = true;
    }

    /// <summary>Something other than the sound changed that is on the screen.</summary>
    private void Touch() => _isStale = true;

    protected override void OnLoaded(RmlDocument document)
    {
        (_built, _version) = ("", -1);
        _main.Attach(document);
        _pad.Attach(document);
        var body = document.AsElement();
        Listen(body, "mousedown", OnMouseDown);
        Listen(body, "drag", OnDrag);
        Listen(body, "dragstart", e => _knobs.Begin(e));
        Listen(body, "dragend", _ => Release());
        Listen(body, "mouseup", _ => Release());
        Listen(body, "dblclick", OnDoubleClick);
        Listen(body, "mousescroll", OnWheel);
    }

    /// <summary>Once a frame while Studio is shown.</summary>
    public void Tick()
    {
        if (_sound is not { } sound || !EnsureLoaded())
            return;
        if (_version != sound.Version || _isStale)
        {
            (_version, _isStale) = (sound.Version, false);
            Fill(sound);
            (_main.IsDirty, _pad.IsDirty) = (true, true);
        }

        if (_isDirtyShown != sound.History.IsDirty)
        {
            _isDirtyShown = sound.History.IsDirty;
            SetText("sound-name", _isDirtyShown ? sound.Name + "*" : sound.Name);
        }

        _knobs.Tick(Document);
        TickPlaying(sound);
        _main.Draw(sound.Impact is null ? _region : _tones);
        _pad.Draw(sound.Impact is null ? _grainCurve : _hits);
    }

    private void Fill(SoundDocument sound)
    {
        var (rowRml, tryRml, structure) = sound.Impact is { } impact ? FillImpact(impact) : FillGranular(sound.Granular!);
        var all = $"{sound.FilePath}\n{rowRml}\n{tryRml}\n{structure}";
        if (all == _built)
            return;
        _built = all;
        _isDirtyShown = sound.History.IsDirty;
        SetText("sound-name", _isDirtyShown ? sound.Name + "*" : sound.Name);
        SetText("sound-info", Path.GetRelativePath(Daw.ProjectRoot, sound.FilePath));
        SetText("sound-play-label", sound.Impact is null ? "Play" : "Hit");
        Document.GetElementById("sound-row").SetInnerRml(rowRml);
        Document.GetElementById("sound-try-row").SetInnerRml(tryRml);
        _knobs.All.Clear();
        if (sound.Impact is not null)
            ImpactKnobs();
        else
            GranularKnobs();
        Document.GetElementById("sound-knobs").SetInnerRml(_knobs.Build());
    }

    private static void Button(StringBuilder sb, string command, string label, bool isActive = false, string? tip = null)
    {
        sb.Append("<button class=\"small").Append(isActive ? " active" : "").Append("\" data-command=\"").Append(command).Append('"');
        if (tip is not null)
            sb.Append(" data-tooltip=\"").Append(RmlText.Escape(tip)).Append('"');
        sb.Append('>').Append(RmlText.Escape(label)).Append("</button>");
    }

    // ── Listening ──────────────────────────────────────────────────────────────

    /// <summary>Hits it as the last time, or starts and stops it.</summary>
    public void Play()
    {
        if (_sound is not { } sound)
            return;
        if (sound.Impact is { } impact)
            Hit(impact, _hits.Last ?? (impact.Size, _hitImpulse / impact.FullImpulse));
        else if (Audio?.IsPlaying(_voice) == true)
            Stop();
        else
            Start(sound);
    }

    public void Stop()
    {
        Audio?.Stop(_voice);
        _voice = default;
    }

    private void Start(SoundDocument sound)
    {
        if (Audio is not { } audio)
            return;
        audio.Stop(_voice);
        _voice = audio.PlayOneShot(sound.Sound, Bus, whilePaused: true);
        (_playedAt, _playedVersion) = (System.Diagnostics.Stopwatch.GetTimestamp(), sound.Version);
        SendValues(audio, sound.Granular);
    }

    // What plays goes on as it was when it began: after a change it begins anew, but not with every pixel of a drag.
    private void TickPlaying(SoundDocument sound)
    {
        var isPlaying = sound.Granular is not null && Audio?.IsPlaying(_voice) == true;
        if (isPlaying && _playedVersion != sound.Version && System.Diagnostics.Stopwatch.GetElapsedTime(_playedAt).TotalSeconds > RestartSeconds)
            Start(sound);
        if (isPlaying == _isPlayingShown)
            return;
        _isPlayingShown = isPlaying;
        SetElementClass("sound-play", "active", isPlaying);
        SetText("sound-play-label", sound.Impact is not null ? "Hit" : isPlaying ? "Stop" : "Play");
    }

    // ── The mouse ──────────────────────────────────────────────────────────────

    private Picture? PictureAt(RmlElement element) => _main.Has(element) ? _main : _pad.Has(element) ? _pad : null;

    private void OnMouseDown(RmlEvent e)
    {
        if (_sound is null || e.GetParameter("button", 0) != 0 || PictureAt(e.Target) is not { } picture)
            return;
        _pressed = picture;
        _drags++;
        Press(picture == _main, picture.PointOf(e));
    }

    private void OnDrag(RmlEvent e)
    {
        if (_knobs.IsTurning)
            _knobs.Turn(e);
        else if (_pressed is { } picture)
            Move(picture == _main, picture.PointOf(e));
    }

    private void Release()
    {
        if (_knobs.End() && _sound?.Impact is not null)
            Play(); // how it is now
        if (_pressed is null)
            return;
        _pressed = null;
        EndMove();
    }

    private void OnDoubleClick(RmlEvent e)
    {
        if (_sound is not null && !_knobs.Reset(e) && PictureAt(e.Target) is { } picture)
            DoubleClick(picture == _main, picture.PointOf(e));
    }

    private void OnWheel(RmlEvent e)
    {
        if (_sound is not null)
            _knobs.Wheel(e);
    }

    private string DragKey => "sound-drag-" + _drags.ToString(CultureInfo.InvariantCulture);

    /// <summary>The button went down in the upper picture, or in the one it is tried on.</summary>
    internal void Press(bool isMain, Vector2 point)
    {
        if (_sound?.Impact is { } impact)
            PressImpact(impact, isMain, point);
        else if (_sound?.Granular is not null)
            PressGranular(isMain, point);
    }

    internal void Move(bool isMain, Vector2 point)
    {
        if (_sound?.Impact is not null)
            MoveTone(isMain, point);
        else if (_sound?.Granular is not null)
            MoveGranular(isMain, point);
    }

    internal void EndMove()
    {
        _sound?.History.EndMerge();
        (_edge, _point) = (0, -1);
        if (_sound?.Impact is { } impact && _isToneMoved)
            Hit(impact, _hits.Last ?? (impact.Size, 1f));
        _isToneMoved = false;
    }

    internal void DoubleClick(bool isMain, Vector2 point)
    {
        if (_sound?.Impact is { } impact)
        {
            if (isMain)
                ToggleTone(impact, point);
        }
        else if (!isMain)
        {
            TogglePoint(point);
        }
    }

    /// <summary>What a <c>sound.</c> button or menu says.</summary>
    public void Run(string command)
    {
        if (_sound is null)
            return;
        var split = command.IndexOf(':', StringComparison.Ordinal);
        var (name, argument) = split < 0 ? (command, "") : (command[..split], command[(split + 1)..]);
        switch (name)
        {
            case "sound.play": Play(); break;
            case "sound.delete": DeleteSelected(); break;
            default:
                if (_sound.Impact is { } impact)
                    RunImpact(impact, name, argument);
                else
                    RunGranular(_sound.Granular!, name, argument);
                break;
        }
    }

    private void DeleteSelected()
    {
        if (_sound?.Impact is { } impact)
            DeleteTone(impact);
    }

    /// <summary>One of the two pictures.</summary>
    private sealed class Picture(DawWindow daw, string id)
    {
        private ToolView? _view;
        private RmlElement _element;
        private bool _isLinked;
        private SoundCanvas? _drawn;

        public bool IsDirty { get; set; }

        public void Attach(RmlDocument document) => (_element, _isLinked, IsDirty) = (document.GetElementById(id), false, true);

        public void Draw(SoundCanvas canvas)
        {
            if (daw.RectOf(_element) is not { Width: >= 4f, Height: >= 4f } rect)
                return;
            var size = new Vector2(rect.Width, rect.Height);
            if (!IsDirty && _drawn == canvas && size == canvas.ViewSize)
            {
                _view?.Pause();
                return;
            }

            (IsDirty, _drawn) = (false, canvas);
            _view ??= daw.AddView(id);
            _view.Show(canvas, size);
            if (_isLinked)
                return;
            _element.QuerySelector("img").SetAttribute("src", "engine://" + id);
            _isLinked = true;
        }

        public bool Has(RmlElement element)
        {
            for (var e = element; !e.IsNull && e.TagName != "body"; e = e.Parent)
            {
                if (e.Id == id)
                    return true;
            }

            return false;
        }

        public Vector2 PointOf(RmlEvent e)
        {
            var ((x, y), rect) = (daw.MouseOf(e), daw.RectOf(_element));
            return new Vector2(x - rect.X, y - rect.Y);
        }
    }
}
