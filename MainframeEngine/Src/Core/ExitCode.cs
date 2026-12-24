namespace MainframeEngine;

/// <summary>
/// What a run of <see cref="GameHost"/> ended with (docs/tools/run-reports.md#exit-codes). A game's own
/// <see cref="SceneTree.Quit(int)"/> code passes through unchanged, so prefer codes that are not in this list.
/// </summary>
public enum ExitCode
{
    /// <summary>The run reached <c>--max-frames</c>, or the game quit with 0.</summary>
    Ok = 0,

    /// <summary>The run could not start: no project, or the start scene does not load.</summary>
    Error = 1,

    /// <summary>A <c>--fail-on</c> condition was met.</summary>
    ConditionFailed = 2,

    /// <summary>A <see cref="RunReport.Check"/> failed under <c>--fail-on check</c>.</summary>
    CheckFailed = 3,

    /// <summary><c>--timeout</c> ran out.</summary>
    TimedOut = 4,

    /// <summary>A replay's state hash was not the recorded one, under <c>--fail-on divergence</c>.</summary>
    Diverged = 5,

    /// <summary>The command line is wrong (BSD's <c>EX_USAGE</c>).</summary>
    BadCommandLine = 64,

    /// <summary>An unhandled exception (BSD's <c>EX_SOFTWARE</c>). A native fault ends the process with its signal instead.</summary>
    Crashed = 70,
}
