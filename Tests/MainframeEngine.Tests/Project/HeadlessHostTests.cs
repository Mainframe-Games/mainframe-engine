using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Project;

/// <summary><c>--headless</c> (E13 of the Crash Site Defense port): the project's tree with no window, renderer or audio device.</summary>
[Collection(nameof(MainframeEngine.Tests.Localization.LocalizationState))] // the host configures the catalogs, like Engine's constructor
public sealed class HeadlessHostTests
{
    // No main scene (the session warns and runs the empty tree): the tests add their systems.
    private static ProjectSettings Settings()
    {
        var settings = new ProjectSettings { Name = "HeadlessTest" };
        settings.Audio.Enabled = false;
        return settings;
    }

    [Fact]
    public void HeadlessParses()
    {
        Assert.True(GameHostOptions.Parse(["--headless", "++", "--server"]).Headless);
        Assert.False(GameHostOptions.Parse(["++", "--headless"]).Headless); // the game's own flag after ++
    }

    [Fact]
    public void RunsForMaxFramesAtTheFixedStep()
    {
        using var host = new HeadlessHost(Settings(), new GameHostOptions { MaxFrames = 30, FixedFps = 60 });
        var (frames, steps) = (0, 0);
        host.Tree.Schedules.Add(new CallSystem(Schedule.Update, _ => frames++));
        host.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, _ => steps++));

        Assert.Equal(ExitCode.Ok, host.Run());

        Assert.Equal(30u, host.Frames);
        Assert.Equal(30, frames);
        Assert.Equal(30, steps); // 60 Hz physics at a fixed 1/60 s step: one step per update
    }

    [Fact]
    public void RegistersNetworkingPhysicsAndSavesButNoRenderingOrUi()
    {
        using var host = new HeadlessHost(Settings());

        Assert.NotNull(host.Tree.Servers.Get<PhysicsServer2D>());
        Assert.NotNull(host.Tree.Servers.Get<PhysicsServer3D>());
        Assert.NotNull(host.Tree.Servers.Get<MainframeEngine.Networking.MultiplayerApi>());
        var saves = host.Tree.Servers.Get<SaveServer>();
        Assert.NotNull(saves);
        Assert.EndsWith(Path.Combine("HeadlessTest", "saves"), Assert.IsType<LocalSaveStorage>(saves.Storage).Root, StringComparison.Ordinal); // {user data}/saves
        Assert.Null(host.Tree.Servers.Get<CanvasServer>());
        Assert.Null(host.Tree.Servers.Get<UiServer>());
        Assert.Null(host.Tree.Servers.Render);
        Assert.Null(host.Tree.Window);
        Assert.Equal(60, host.FrameRate); // no maxFps: the physics rate
    }

    [Fact]
    public void TheRootViewportHasTheProjectWindowSize()
    {
        var settings = Settings();
        settings.Window.Width = 1920;
        settings.Window.Height = 1080;
        using var host = new HeadlessHost(settings, new GameHostOptions { MaxFrames = 1, FixedFps = 60 });
        host.Tree.World.Spawn(new LocalTransform(new Vector3(0, 0, 5)), new CameraView());

        Assert.Equal(ExitCode.Ok, host.Run());

        Assert.Equal(new Vector2(1920, 1080), host.Tree.Root.Size);
        Assert.Equal(new Vector2(1920, 1080), host.Tree.Root.GetVisibleRect().Size);
        Assert.True(host.Tree.World.Resource<SceneView>().TryPointAt(Vector3.Zero, out var centre));
        Assert.Equal(960f, centre.X, 0.01f);
        Assert.Equal(540f, centre.Y, 0.01f);
    }

    [Fact]
    public void HeadlessRunsJobs()
    {
        using var host = new HeadlessHost(Settings(), new GameHostOptions { MaxFrames = 120, FixedFps = 60 });
        var sim = new JobSim();
        host.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, _ => sim.Start()));
        host.Tree.Schedules.Add(new CallSystem(Schedule.Update, _ => sim.Complete()));

        Assert.Equal(ExitCode.Ok, host.Run());

        Assert.Equal(120, sim.Completed);
        Assert.Equal(0, sim.Wrong);
    }

    [Fact]
    public void TheTreesQuitCodeEndsTheRun()
    {
        using var host = new HeadlessHost(Settings(), new GameHostOptions { FixedFps = 60 });
        var frames = 0;
        host.Tree.Schedules.Add(new CallSystem(Schedule.Update, _ =>
        {
            if (++frames == 3)
                host.Tree.Quit(3);
        }));

        Assert.Equal((ExitCode)3, host.Run());
        Assert.Equal(3u, host.Frames);
    }
}

/// <summary>
/// The Crowd's pattern on the shared <see cref="Jobs"/>: a two-job chain started in the physics step, completed in the
/// frame, each frame adding 1 to every value twice.
/// </summary>
internal sealed class JobSim
{
    private readonly float[] _values = new float[16 * 256];
    private readonly Action<int> _add;
    private JobHandle _sim;
    private float _expected;

    public JobSim() => _add = Add;

    public int Completed { get; private set; }

    public int Wrong { get; private set; }

    public void Start()
    {
        var first = Jobs.Schedule(16, _add);
        _sim = Jobs.Schedule(16, _add, first);
    }

    public void Complete()
    {
        _sim.Complete();
        _expected += 2f;
        Completed++;
        if (_values[0] != _expected || _values[^1] != _expected)
            Wrong++;
    }

    private void Add(int chunk)
    {
        foreach (ref var value in _values.AsSpan(chunk * 256, 256))
            value += 1f;
    }
}
