using System.Diagnostics;
using System.Numerics;
using Silk.NET.Input;

namespace MainframeEngine.Studio.Daw;

/// <summary>
/// Draws the open song's canvases at the places that the <see cref="SongPanel"/> has for them, gives the mouse over them to the song's <see cref="SongCanvasController"/>, keeps the playhead in view, and has
/// songs rendered and baked.
/// </summary>
internal sealed class SongView(DawWindow daw) : IDisposable
{
    /// <summary>The arrangement in documents: <c>engine://daw-arrange</c>.</summary>
    public const string ArrangeTexture = "daw-arrange";

    /// <summary>The piano roll, or the curves.</summary>
    public const string RollTexture = "daw-roll";

    private const double DoubleClickSeconds = 0.35;

    private const float DoubleClickReach = 5f;

    private ToolView? _arrange;
    private ToolView? _roll;
    private PluginHostClient? _encoder;
    private bool _isEncoderLocated;
    private SongTab? _tab;
    private SongArea _dragArea;
    private long _lastClick;
    private Vector2 _lastClickAt;

    /// <summary>The render that is running.</summary>
    public SongRenderJob? RenderJob { get; private set; }

    /// <summary>The bake that is running.</summary>
    public SongBakeJob? BakeJob { get; private set; }

    /// <summary>Another number whenever a bake has ended, so that what shows its state reads it again.</summary>
    public int BakeVersion { get; private set; }

    /// <summary>Shows a song, or none.</summary>
    public void Attach(SongTab? tab)
    {
        _tab = tab;
        _dragArea = SongArea.None;
        daw.Midi.Sink = tab?.Midi;
        if (tab is null)
            return;
        tab.Controller.AudioLength = file => LengthOf(tab, file);
        tab.Controller.RequestAudioClip = (track, tick) => PickAudioClip(tab, track, tick);
        SongSections.Attach(daw, tab);
    }

    /// <summary>What goes on by itself: playing, recording, and what is being written.</summary>
    /// <param name="delta">Real seconds.</param>
    public void Update(float delta)
    {
        TakeRender();
        TakeBake();
        if (_tab is not { } tab)
            return;
        tab.Player.Update(tab.Document);
        tab.Midi.Update();
        tab.Controller.Tick(delta);
        if (tab.Panel != daw.Settings.Pane)
            daw.SetPane(tab.Panel); // a double-click on a clip opens the piano roll
    }

    /// <summary>Has the canvases drawn, once the panel knows where they are.</summary>
    public void Draw()
    {
        if (_tab is not { } tab)
        {
            _arrange?.Pause();
            _roll?.Pause();
            return;
        }

        _arrange ??= daw.AddView(ArrangeTexture);
        _roll ??= daw.AddView(RollTexture);
        var (arrange, roll) = (daw.SongPanel.ArrangeRect, daw.SongPanel.RollRect);
        tab.Controller.ArrangeSize = new Vector2(arrange.Width, arrange.Height);
        tab.Controller.RollSize = new Vector2(roll.Width, roll.Height);
        tab.Curves.Size = tab.Controller.RollSize;
        Follow(tab);
        _arrange.Show(tab.Arrangement, tab.Controller.ArrangeSize);
        _roll.Show(tab.Panel == SongBottomPanel.Curves ? tab.CurvesCanvas : tab.PianoRoll, tab.Controller.RollSize);
        daw.SongPanel.SetImages(_arrange.IsShown, _roll.IsShown);
    }

    private static long? LengthOf(SongTab tab, string file) =>
        SongWaveforms.GetNow(file) is { Seconds: > 0 } wave ? (long)Math.Round(tab.Document.Song.SecondsToTicks(wave.Seconds)) : null;

    private void PickAudioClip(SongTab tab, SongTrack track, long tick) =>
        daw.Files.Show(new FilePickerModel(FilePickerMode.Open, daw.ProjectRoot, ["*.wav", "*.ogg", "*.mp3", "*.flac"]), "Add Audio Clip", "Add", path =>
        {
            if (ReferenceEquals(tab, _tab) && tab.Document.Song.Tracks.Contains(track))
                daw.Guard("Could not add the audio clip", () => tab.Controller.AddAudioClip(track, AssetDatabase.Current.ToProjectPath(path), tick));
        });

    // While it plays, the views turn a page when the playhead leaves them.
    private static void Follow(SongTab tab)
    {
        if (!tab.Player.IsPlaying)
            return;
        var c = tab.Controller;
        var tick = tab.Player.PositionTicks;
        var x = c.ArrangeX(tick);
        if (x < 0 || x > c.ArrangeSize.X - 8)
            tab.ArrangeScrollTick = Math.Max(0, tick - 8 / tab.ArrangePixelsPerTick);
        if (tab.RollClip is not { } clip || tab.Panel != SongBottomPanel.PianoRoll || tick < clip.Start || tick >= clip.End)
            return;
        x = c.RollX(tick - clip.Start);
        if (x < SongCanvasController.KeyboardWidth || x > c.RollSize.X - 8)
            tab.RollScrollTick = tick - clip.Start - 8 / tab.RollPixelsPerTick;
    }

    // ── The mouse ──────────────────────────────────────────────────────────────

    /// <summary>What was begun on a canvas goes on outside of it: this sees events before the documents. True when it took one.</summary>
    public bool HandleDrag(InputEvent inputEvent)
    {
        if (_tab is not { } tab || _dragArea == SongArea.None)
            return false;
        switch (inputEvent)
        {
            case InputEventMouseMotion:
                daw.Guard("Song edit failed", () => tab.Controller.Drag(Local(_dragArea, daw.Mouse), daw.Modifiers));
                return true;
            case InputEventMouseButton { Button: MouseButton.Left, Pressed: false }:
                var area = _dragArea;
                _dragArea = SongArea.None;
                daw.Guard("Song edit failed", () => tab.Controller.Release(Local(area, daw.Mouse)));
                return true;
            default:
                return false;
        }
    }

    /// <summary>The mouse where no document has it.</summary>
    public void HandleInput(InputEvent inputEvent)
    {
        if (_tab is not { } tab)
            return;
        switch (inputEvent)
        {
            case InputEventMouseButton { Pressed: false } when daw.SongPanel.Browser.Drag is not null:
                DropPlugin(tab);
                break;
            case InputEventMouseButton { Button: MouseButton.Right, Pressed: true }:
                if (AreaAt(daw.Mouse) == SongArea.Arrangement)
                    tab.Controller.ContextMenu(Local(SongArea.Arrangement, daw.Mouse));
                else if (AreaAt(daw.Mouse) == SongArea.Curves)
                    tab.Curves.ContextMenu(Local(SongArea.Curves, daw.Mouse));
                break;
            case InputEventMouseButton { Button: MouseButton.Left, Pressed: true }:
                Press(tab, AreaAt(daw.Mouse));
                break;
            case InputEventMouseWheel wheel when AreaAt(daw.Mouse) is not SongArea.None and var area:
                tab.Controller.Wheel(area, Local(area, daw.Mouse), wheel.Delta, daw.Modifiers);
                break;
        }
    }

    private void Press(SongTab tab, SongArea area)
    {
        if (area == SongArea.None)
            return;
        daw.SongPanel.ReleaseFocus(); // a text field would keep the keys
        var now = Stopwatch.GetTimestamp();
        var isSecond = Stopwatch.GetElapsedTime(_lastClick, now).TotalSeconds < DoubleClickSeconds && Vector2.Distance(daw.Mouse, _lastClickAt) < DoubleClickReach;
        (_lastClick, _lastClickAt, _dragArea) = (isSecond ? 0 : now, daw.Mouse, area);
        daw.Guard("Song edit failed", () => tab.Controller.Press(area, Local(area, daw.Mouse), daw.Modifiers, isSecond));
    }

    // On a lane, it goes to the lane's track.
    private void DropPlugin(SongTab tab)
    {
        var browser = daw.SongPanel.Browser;
        var lane = AreaAt(daw.Mouse) == SongArea.Arrangement ? tab.Controller.LaneAt(Local(SongArea.Arrangement, daw.Mouse).Y) : -1;
        if ((uint)lane < (uint)tab.Document.Song.Tracks.Count)
            browser.Drop("track:" + lane.ToString(System.Globalization.CultureInfo.InvariantCulture));
        else
            browser.CancelDrag();
    }

    private SongArea AreaAt(Vector2 at)
    {
        if (daw.SongPanel.ArrangeRect.Contains(at.X, at.Y))
            return SongArea.Arrangement;
        if (!daw.SongPanel.RollRect.Contains(at.X, at.Y))
            return SongArea.None;
        return _tab?.Panel switch
        {
            SongBottomPanel.PianoRoll => SongArea.PianoRoll,
            SongBottomPanel.Curves => SongArea.Curves,
            _ => SongArea.None,
        };
    }

    private Vector2 Local(SongArea area, Vector2 at)
    {
        var rect = area == SongArea.Arrangement ? daw.SongPanel.ArrangeRect : daw.SongPanel.RollRect;
        return new Vector2(at.X - rect.X, at.Y - rect.Y);
    }

    // ── Render and bake ────────────────────────────────────────────────────────

    /// <summary>Writes the song to one audio file, as it is now; while it does, this stops it.</summary>
    public void Render(SongTab tab)
    {
        if (RenderJob is { } running)
        {
            running.Cancel();
            return;
        }

        daw.CapturePlugins(onlyShown: false);
        RenderJob = SongRenderJob.Start(tab.Document.Song, tab.FilePath, AssetDatabase.Current, Encoder());
        daw.Say($"Rendering {RenderJob.Name}…");
    }

    /// <summary>Writes the stems and the manifest of an adaptive song, as it is now; while it does, this stops it.</summary>
    public void Bake(SongTab tab)
    {
        if (BakeJob is { } running)
        {
            running.Cancel();
            return;
        }

        if (tab.Document.Song.Adaptive is null)
            return;
        daw.CapturePlugins(onlyShown: false);
        BakeJob = SongBakeJob.Start(tab.Document.Song, tab.FilePath, AssetDatabase.Current, Encoder());
        daw.Say($"Baking {BakeJob.Name}…");
    }

    // The helper that writes .ogg, from the first time that one is to be written.
    private PluginHostClient? Encoder()
    {
        if (_isEncoderLocated)
            return _encoder;
        _isEncoderLocated = true;
        _encoder = PluginHostClient.TryCreate();
        if (_encoder is null)
            Log.Info("[Studio] No mfplughost for this platform: songs are written as .wav.");
        return _encoder;
    }

    private void TakeRender()
    {
        if (RenderJob is not { IsDone: true } job)
            return;
        RenderJob = null;
        job.Dispose();
        if (Report(job.Task, "render", job.Name))
            daw.Say($"Rendered {job.Task.Result.OutputPath}");
    }

    private void TakeBake()
    {
        if (BakeJob is not { IsDone: true } job)
            return;
        BakeJob = null;
        job.Dispose();
        BakeVersion++;
        if (Report(job.Task, "bake", job.Name) && job.Task.Result is { } result)
            daw.Say($"Baked {result.ManifestPath} ({result.Summary})");
    }

    // False when there is nothing written.
    private bool Report(Task task, string verb, string name)
    {
        if (task.IsCompletedSuccessfully)
            return true;
        if (task.IsCanceled || task.Exception?.InnerException is OperationCanceledException)
            daw.Say($"The {verb} of {name} was stopped. What was written before is as it was.");
        else
            daw.ReportError($"Could not {verb} {name}", task.Exception!.InnerException!);
        return false;
    }

    public void Dispose()
    {
        RenderJob?.Cancel();
        BakeJob?.Cancel();
        _encoder?.Dispose();
        _encoder = null;
        _isEncoderLocated = false;
    }
}
