using System.Numerics;
using Silk.NET.Input;

namespace MainframeEngine.Studio.Daw;

/// <summary>
/// The window that songs are made in (docs/audio/daw.md): a bar with the transport, the tracks with their clips, and under them the piano roll, the mixer or the curves. It has one song
/// at a time. The audio is that of the game it runs in; nothing else of the game is needed, not even a scene.
/// </summary>
internal sealed partial class DawWindow : ToolShell, IDisposable
{
    /// <summary>The folder of what is embedded in this assembly.</summary>
    public const string AssetFolder = "mf-daw";

    /// <summary>Over the game and edit mode, under the dev overlay.</summary>
    public const int LayerOrder = DevOverlay.LayerOrder - Layers;

    private readonly string? _settingsPath;
    private readonly SceneTree _tree;
    private AssetDatabase? _gameFiles;

    /// <param name="tree">The game's tree.</param>
    /// <param name="projectRoot">The folder of the project, where its songs are written.</param>
    /// <param name="settingsPath">See <see cref="DawSettings"/>; null keeps them in memory.</param>
    /// <param name="midiHost">Starts the helper that MIDI keyboards are read with; tests have their own.</param>
    public DawWindow(SceneTree tree, string projectRoot, string? settingsPath = null, Func<IPluginHost?>? midiHost = null)
        : base("Studio", AssetFolder + "/daw.rml", AssetFolder, LayerOrder)
    {
        (_tree, _settingsPath) = (tree, settingsPath);
        ProjectRoot = Path.GetFullPath(projectRoot);
        Settings = settingsPath is null ? new DawSettings() : DawSettings.Load(settingsPath);
        Midi = new MidiInputService(midiHost ?? (static () => PluginHostClient.TryCreate()));
        Midi.SetEnabled(Settings.MidiInputs);
        SongView = new SongView(this);
        Present(tree);
        Screen.Visible = false;
    }

    /// <summary>The folder with <c>project.mfproj</c>, and not that of the build.</summary>
    public string ProjectRoot { get; }

    public DawSettings Settings { get; private set; }

    /// <summary>The song that is open, or null.</summary>
    public SongTab? Tab { get; private set; }

    /// <summary>The keyboards that are plugged in.</summary>
    public MidiInputService Midi { get; }

    /// <summary>What is drawn of the song, and what the mouse does to it.</summary>
    public SongView SongView { get; }

    public DawBar Bar { get; private set; } = null!;

    public SongPanel SongPanel { get; private set; } = null!;

    public SynthWindow SynthWindow { get; private set; } = null!;

    public PluginWindow PluginWindow { get; private set; } = null!;

    /// <summary>It is what is on the screen.</summary>
    public bool IsShown => Screen.Visible;

    /// <summary>What is under the bar, in dp.</summary>
    public ToolRect ViewArea => new(0f, DawBar.Height, WindowSize.X, MathF.Max(0f, WindowSize.Y - DawBar.Height));

    /// <summary>It is to be closed, at a time when nothing of it is running.</summary>
    public bool WantsToClose { get; set; }

    protected override void OnOpened()
    {
        Bar = Add(new DawBar(this));
        SongPanel = Add(new SongPanel(this));
        SoundPanel = Add(new SoundPanel(this));
        PluginWindow = Add(new PluginWindow(this));
        SynthWindow = Add(new SynthWindow(this));
    }

    /// <summary>Puts it on the screen. Paths are those of the project from now on, not of the files that the build copied for the game.</summary>
    public void Show()
    {
        if (IsShown)
            return;
        WantsToClose = false;
        _gameFiles = AssetDatabase.Current;
        if (!IsSamePath(_gameFiles.ProjectRoot, ProjectRoot))
            AssetDatabase.Current = new AssetDatabase(ProjectRoot);
        Screen.Visible = true;
        SongPanel.InvalidateRecent();
        if (_tree.Servers.Get<UiServer>() is { } ui)
            ui.ToolLayer = LayerOrder;
    }

    /// <summary>Takes it off the screen. The song stays open, with what is not saved, and stops.</summary>
    public void Hide()
    {
        if (!IsShown)
            return;
        Tab?.Deactivate();
        ClosePluginWindows();
        SoundPanel.Stop();
        Popup.Close();
        Screen.Visible = false;
        if (_tree.Servers.Get<UiServer>() is { } ui)
            ui.ToolLayer = null;
        if (_gameFiles is not null)
            AssetDatabase.Current = _gameFiles;
        _gameFiles = null;
    }

    // Edit mode and this do not get their frames from the tree, whose time stands still meanwhile.
    internal override void Process(double delta)
    {
    }

    /// <summary>Once a frame while it is shown.</summary>
    /// <param name="delta">Real seconds.</param>
    public void Update(float delta)
    {
        Tips.Update(delta);
        Bar.SetRect(new ToolRect(0f, 0f, WindowSize.X, DawBar.Height));
        SongPanel.SetRect(ViewArea);
        SoundPanel.SetRect(ViewArea);
        Midi.Update();
        UpdateFile();
        UpdatePlugins();
        SongView.Update(delta);
        SongPanel.Tick(Tab);
        SynthWindow.Tick(Tab);
        PluginWindow.Tick(Tab);
        ApplyView();
        SongView.Draw();
        UpdateSound();
        Bar.Tick(Sound is null ? Tab : null, delta);
    }

    /// <summary>What a device sent. It is for nobody else while this is shown.</summary>
    internal override bool HandleInput(InputEvent inputEvent)
    {
        switch (inputEvent)
        {
            case InputEventMouseMotion motion:
                Mouse = ToDp(motion.Position);
                break;
            case InputEventMouseButton button:
                Mouse = ToDp(button.Position);
                if (button.Button == MouseButton.Left)
                    IsMouseDown = button.Pressed;
                break;
        }

        if (base.HandleInput(inputEvent))
            return true;
        var ui = _tree.Servers.Get<UiServer>();
        if (Sound is null && SongView.HandleDrag(inputEvent))
        {
            if (inputEvent is InputEventMouseButton)
                ui?.HandleInput(inputEvent); // it had the press: without the release it would miss the next click on a button
            return true;
        }

        if (ui?.HandleInput(inputEvent) == true)
            return true;
        if (IsDialogOpen)
            return true;
        if (inputEvent is InputEventKey { Pressed: true } key)
            Press(key.Key);
        else if (Sound is null)
            SongView.HandleInput(inputEvent);
        return true;
    }

    /// <summary>Where the mouse is, in dp.</summary>
    public Vector2 Mouse { get; private set; }

    /// <summary>The left button is held.</summary>
    public bool IsMouseDown { get; private set; }

    // ── What it remembers ──────────────────────────────────────────────────────

    /// <summary>The bottom pane's height as shown.</summary>
    public float PaneHeight => DawSettings.ClampPane(Settings.PaneHeight, ViewArea.Height);

    /// <summary>The right column's width as shown.</summary>
    public float BrowserWidth => DawSettings.ClampBrowser(Settings.BrowserWidth, ViewArea.Width);

    /// <summary>For something that is still being dragged: <see cref="SaveSettings"/> comes at its end.</summary>
    public void Change(DawSettings settings) => Settings = settings;

    public void SaveSettings()
    {
        if (_settingsPath is not null)
            Settings.Save(_settingsPath);
    }

    /// <summary>What is under the tracks.</summary>
    public void SetPane(SongBottomPanel pane)
    {
        Settings = Settings with { Pane = pane };
        Tab?.SetPanel(pane);
        SaveSettings();
    }

    // The key of the pane that is open closes it.
    private void TogglePane(SongBottomPanel pane) => SetPane((Tab?.Panel ?? Settings.Pane) == pane ? SongBottomPanel.None : pane);

    /// <summary>Opens the right column.</summary>
    /// <param name="adaptive">At the song's adaptive music, not the browser.</param>
    public void ShowRightTab(bool adaptive)
    {
        Settings = Settings with { ShowBrowser = true, AdaptiveTab = adaptive };
        SaveSettings();
    }

    private void ToggleRightTab(bool adaptive)
    {
        if (Settings.ShowBrowser && Settings.AdaptiveTab == adaptive)
        {
            Settings = Settings with { ShowBrowser = false };
            SaveSettings();
        }
        else
        {
            ShowRightTab(adaptive);
        }
    }

    // ── What it says ───────────────────────────────────────────────────────────

    /// <summary>Tells how something went: in the bar for a while, and in the log.</summary>
    public void Say(string text)
    {
        Log.Info($"[Studio] {text}");
        Bar.Say(text);
    }

    /// <summary>All but what a process does not survive.</summary>
    public static bool IsRecoverable(Exception e) => e is not (OutOfMemoryException or StackOverflowException or AccessViolationException);

    public void ReportError(string what, Exception e)
    {
        Log.Error($"[Studio] {what}: {e.Message}\n{e.StackTrace}");
        Message.Show(MessageRequest.Error($"{what}:\n{e.Message}"));
    }

    /// <summary>Does something that a song can refuse, and says so if it does.</summary>
    public void Guard(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            ReportError(what, e);
        }
    }

    private protected override void Release()
    {
        Hide();
        SongView.Dispose();
        Show(null);
        CloseSong();
        Midi.Dispose();
        base.Release();
    }

    /// <summary>Ends it, with the tool.</summary>
    public void Dispose() => End();
}
