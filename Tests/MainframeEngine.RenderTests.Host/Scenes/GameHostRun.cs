using System.Numerics;
using MainframeEngine.EditorLink;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// The <c>gamehost</c> run: a real <see cref="GameHost"/> (not an <see cref="Engine"/> subclass that resembles one) set up
/// the way a shipped game runs: settings from a <see cref="ProjectSettings"/>, the default audio device (the null device
/// where there is none, as on CI), real-time deltas under a frame cap, SDL input, the dev overlay registered but hidden,
/// a rotating log file, a game UI layer and a streamed looping sound. Measures the managed bytes the main thread allocates
/// over <c>--alloc warmup:count</c> frames, like <see cref="RenderTestGame"/>, while real SDL events arrive every frame
/// (mouse motion as in mouse look, key presses, window events): they take the whole path, Silk's event pump included.
/// </summary>
public sealed class GameHostRun : GameHost
{
    private HostOptions _host; // its allocation window is shortened on a CPU device (OnLoad)
    private readonly List<string> _checkFailures = [];
    private long _allocationStart;
    private long? _allocatedBytes;
    private Ecs.Entity _ambience;
    private Ecs.Entity _hud;
    private readonly InputCounter _input = new();
    private readonly EditorLinkServer? _editor; // G10 --stream: an editor that asks for profiler frames
    private bool _profilerRequested;
    private int _streamedFrames;

    private GameHostRun(HostOptions host, ProjectSettings settings, GameHostOptions options, EditorLinkServer? editor) : base(settings, options)
    {
        _host = host;
        _editor = editor;
    }

    /// <summary>Set once the host has shut down.</summary>
    public HostResult? Result { get; private set; }

    /// <summary>Runs the game host with a log file in the output folder; returns the result (null if it did not finish).</summary>
    public static (ExitCode Exit, HostResult? Result) Run(HostOptions host)
    {
        var settings = new ProjectSettings { Name = "GameHost allocation gate" };
        settings.Window.Width = host.Width;
        settings.Window.Height = host.Height;
        settings.Window.VSync = false;
        settings.Window.MaxFps = 240; // Silk's frame limiter, as a project with "maxFps" runs
        settings.Localization.DefaultLocale = "en";
        settings.Rendering.PipelinedFrames = RenderTestGame.Pipelined;

        List<string> args = ["--no-vsync"];
        if (host.Hidden)
            args.Add("--hidden");
        if (!host.NoValidation)
            args.Add("--validation");

        // G10 --stream: a loopback editor link that streams profiler frames from the game while the gate measures.
        using var editor = host.Stream ? new EditorLinkServer() : null;
        if (editor is not null)
            args.AddRange(["--editor-port", editor.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)]);

        // GameHost.Run logs to a rotating file in the user data folder; here it goes to the output folder.
        var fileLog = new FileLogSink(Path.Combine(host.OutputDirectory, "logs"), "gamehost");
        Log.AddSink(fileLog);
        try
        {
            using var game = new GameHostRun(host, settings, GameHostOptions.Parse(args), editor);
            var exit = game.Run();
            return (exit, game.Result);
        }
        finally
        {
            Log.RemoveSink(fileLog);
            fileLog.Dispose();
        }
    }

    protected override void OnLoad()
    {
        base.OnLoad();
        _host = _host with
        {
            AllocationMeasuredFrames = RenderTests.Host.HostOptions.AllocationMeasuredFramesOn(
                RenderTestGame.DescribeDevice((IVulkanContext)Renderer).DeviceType, _host.AllocationMeasuredFrames),
        };
        // No main scene (the session starts none); the scene is built in code: a lit mesh, a streamed looping sound on
        // the master bus and the HUD layer, whose bindings are dirtied every frame.
        var scene = new Node3D { Name = "GameHostRun" };
        scene.AddChild(new Camera3D { Name = "Camera", Position = new Vector3(0, 1, 4), Current = true });
        scene.AddChild(new DirectionalLight3D { Name = "Sun", Rotation = Quaternion.CreateFromYawPitchRoll(0.4f, -0.8f, 0f) });
        scene.AddChild(new MeshInstance3D { Name = "Box", Mesh = new BoxMesh() });
        var ambience = new AudioPlayer
        {
            Name = "Ambience",
            Stream = new AudioStream { File = "Assets/Audio/ambient_hum.ogg", LoadMode = AudioLoadMode.Stream, Loop = true, LoopEnd = 6f },
            VolumeDb = -30f,
            Autoplay = true,
        };
        scene.AddChild(ambience);
        _ambience = new ShownScene(Tree.World, scene)[ambience];
        var hud = UiHudScene.CreateHudLayer(this);
        _hud = new ShownScene(Tree.World, hud)[hud.Children[0]];
    }

    private protected override void OnHostUpdate(in GameTime gameTime)
    {
        base.OnHostUpdate(gameTime); // starts the session on the first update, then GameSession.Update
        var frame = gameTime.FrameCount;

        // Self-check before the measured window: the sound really plays, so the gate measures live audio.
        if (frame == 60)
        {
            if (Servers.Get<AudioServer>() is not { } audio)
                Fail("No AudioServer registered.");
            else if (!Tree.World.Read<Ecs.AudioEmitter>(_ambience).Playing || audio.Stats.StreamErrors > 0 || audio.Stats.Faulted)
                Fail($"Expected the ambience to play on '{audio.DeviceName}'; {audio.Stats.ActiveVoices} active voices.");
            if (DevOverlay is null)
                Fail("No dev overlay registered.");
        }

        UiHudScene.UpdateHud(Tree.World, _hud, frame);
        _input.Count(Tree.Input);
        PushInput(frame);
        DrainEditor();

        if (frame == (uint)_host.AllocationWarmupFrames + 1)
        {
            var workers = Jobs.WorkerAllocatedBytes; // first: its first read initialises the Jobs type
            _allocationStart = GC.GetAllocatedBytesForCurrentThread() + workers;
            _input.Counting = true;
        }
        else if (frame == (uint)(_host.AllocationWarmupFrames + _host.AllocationMeasuredFrames + 1))
        {
            _allocatedBytes = GC.GetAllocatedBytesForCurrentThread() + Jobs.WorkerAllocatedBytes - _allocationStart;
            _input.Counting = false;
            CheckInputArrived();
            if (_editor is not null && _streamedFrames < _host.AllocationMeasuredFrames / 2)
                Fail($"Only {_streamedFrames} profiler frames reached the editor link while {_host.AllocationMeasuredFrames} were measured.");
            Quit(ExitCode.Ok);
        }
    }

    // From before the measured window to its end, every frame: mouse motion (hovering the HUD, no button), and in turn a
    // press or release of an unbound key and an Exposed window event. They are polled at the next frame's start.
    private void PushInput(uint frame)
    {
        if (frame < (uint)_host.AllocationWarmupFrames - 10)
            return;
        _windowId ??= QaSdl.WindowId(Window);
        var id = _windowId.Value;
        QaSdl.PushMouse(Window, Silk.NET.SDL.EventType.Mousemotion, 100 + (int)(frame % 200), 120, 1, 0, buttons: 0);
        switch (frame % 3)
        {
            case 0:
                QaSdl.PushKey(id, Silk.NET.SDL.KeyCode.KL, Silk.NET.SDL.Scancode.ScancodeL, pressed: frame % 2 == 0);
                break;
            case 1:
                QaSdl.PushWindowEvent(id, Silk.NET.SDL.WindowEventID.Exposed);
                break;
        }
    }

    private uint? _windowId;

    // The in-process "editor": asks for profiler frames once the game said hello, then counts the frames that arrive.
    private void DrainEditor()
    {
        if (_editor is null)
            return;
        while (_editor.TryRead(out var message))
        {
            if (message.Type == EditorLinkMessageType.Hello && !_profilerRequested)
                _profilerRequested = _editor.SendCommand(message.GameId, new EditorLinkCommand(EditorCommandKind.ProfilerStart, "gpu=1;spike=0;freeze=0"));
            else if (message.Type == EditorLinkMessageType.ProfileFrame && _input.Counting)
                _streamedFrames++;
        }
    }

    // Every pushed event reached the tree (a frame's events are polled at the start of the next one): the gate measured
    // the input path, not a pump that dropped events.
    private void CheckInputArrived()
    {
        var frames = _host.AllocationMeasuredFrames;
        if (Math.Abs(_input.Motions - frames) > 1)
            Fail($"{_input.Motions} mouse motions reached the tree over {frames} frames; expected one per frame.");
        if (Math.Abs(_input.KeyEvents - frames / 3) > 1)
            Fail($"{_input.KeyEvents} L key events reached the tree over {frames} frames; expected one every 3 frames.");
    }

    // Counts what the input of a frame shows of the pushed events: each motion has another position, and each key event changes the key.
    private sealed class InputCounter
    {
        private Vector2 _mouse;
        private bool _key;

        public bool Counting { get; set; }
        public int Motions { get; private set; }
        public int KeyEvents { get; private set; }

        public void Count(InputState input)
        {
            var (mouse, key) = (input.MousePosition, input.IsKeyPressed(Silk.NET.Input.Key.L));
            if (Counting)
            {
                Motions += mouse != _mouse ? 1 : 0;
                KeyEvents += key != _key ? 1 : 0;
            }

            (_mouse, _key) = (mouse, key);
        }
    }

    private void Fail(string message) => _checkFailures.Add(message);

    protected override void OnClose()
    {
        var vulkan = (IVulkanContext)Renderer;
        var (deviceName, driver, tag, deviceType) = RenderTestGame.DescribeDevice(vulkan);
        var validation = vulkan.Validation;
        var audioDevice = Servers.Get<AudioServer>() is { } audio ? audio.DeviceName : "none";
        var earlyJoins = EarlyJoinCount;
        base.OnClose();

        Log.Info($"[GameHostRun] Audio device: {audioDevice}");
        Result = new HostResult
        {
            Scene = _host.Scene,
            DeviceName = deviceName,
            DeviceType = deviceType,
            Driver = driver,
            PlatformTag = tag,
            ValidationEnabled = validation.IsEnabled,
            ValidationWarnings = validation.WarningCount,
            ValidationErrors = validation.ErrorCount,
            ValidationMessages = validation.Messages,
            RenderedFrames = RenderedFrameCount,
            AllocatedBytes = _allocatedBytes,
            MeasuredFrames = _allocatedBytes is null ? 0 : _host.AllocationMeasuredFrames,
            OverlappedFrames = OverlappedFrameCount,
            EarlyJoins = earlyJoins,
            Captures = [],
            SceneCheckFailures = _checkFailures,
            StreamedFrames = _streamedFrames,
        };
    }
}
