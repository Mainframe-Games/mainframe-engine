namespace MainframeEngine;

public sealed partial class SceneTree
{
    private bool _held;
    private int _heldSteps;
    private double _realDelta;

    /// <summary>
    /// Whether the debug link holds the game. Unlike <see cref="Paused"/> the game does not know: no time passes and no system runs but those of
    /// <see cref="Ecs.Schedule.Extract"/>, which show the world, so a run that was held does the same as one that was not.
    /// </summary>
    internal bool IsHeld => _held;

    /// <summary>The fixed steps that a held game still has to take, one a frame.</summary>
    internal int HeldSteps => _heldSteps;

    /// <summary>Edit mode; null until it was opened. While it <see cref="IEngineTool.IsOpen"/>, the devices are its own.</summary>
    internal IEngineTool? Tool { get; set; }

    /// <summary>Studio, once it was opened.</summary>
    internal IStudio? Studio { get; set; }

    /// <summary>What is over the game now. There is one at a time: a tool that opens closes the other.</summary>
    internal IEngineTool? OpenTool => Tool is { IsOpen: true } ? Tool : Studio is { IsOpen: true } ? Studio : null;

    /// <summary>No tool has something to decide before the game ends.</summary>
    internal bool ToolsMayQuit() => Tool?.MayQuit() != false && Studio?.MayQuit() != false;

    /// <summary>The seconds of this frame before <see cref="HeldDelta"/>: for what goes on while the game stands still.</summary>
    internal double RealDelta => _realDelta;

    /// <summary>Whether the next <see cref="Tick"/> moves nothing.</summary>
    internal bool StandsStill => _held && _heldSteps == 0;

    /// <summary>Holds the game from the next frame on, and lets it take <paramref name="steps"/> fixed steps first.</summary>
    internal void Hold(int steps = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        (_held, _heldSteps) = (true, steps);
    }

    /// <summary>Lets a held game go on.</summary>
    internal void Release() => (_held, _heldSteps) = (false, 0);

    /// <summary>The time that a frame of <paramref name="delta"/> seconds has for the game: none, or one fixed step, while it is held.</summary>
    internal double HeldDelta(double delta)
    {
        _realDelta = delta;
        return !_held ? delta : _heldSteps > 0 ? 1.0 / PhysicsTicksPerSecond : 0f;
    }

    // A frame that shows the world as it is, with what the debug link changed in it.
    private void ShowHeldFrame(GameTime gameTime)
    {
        gameTime.DeltaTime = 0f;
        if (_world is not null)
        {
            SyncScenery(_world);
            _world.PropagateTransforms();
        }

        RunSchedule(Ecs.Schedule.Extract, 0f);
        MoveCanvas(0f);
        GatherLighting(0f);
        ProcessViews(0f);
        _world?.UiPages.Show(this);
        ShowWorldToServers();
        foreach (var server in Servers.FrameServers)
            server.Process(gameTime);
    }
}
