namespace MainframeEngine;

/// <summary>
/// What a game adds to its run report (<c>--report</c>, docs/tools/run-reports.md#checks-and-values). Without a report the
/// calls do nothing, so they can stay in the game. Any thread.
/// </summary>
public static class RunReport
{
    /// <summary>Whether this run is watched (<c>--report</c>, <c>--fail-on</c>, <c>--timeout</c>, <c>--budget</c> or <c>--log-json</c>).</summary>
    public static bool IsActive => RunSession.Current is not null;

    /// <summary>
    /// Records that <paramref name="passed"/> should be true now: <c>RunReport.Check("reached exit", player.Z &gt; 40)</c>. A
    /// check called again fails when any call failed. With <c>--fail-on check</c> the first failure ends the run with exit code 3.
    /// </summary>
    public static void Check(string name, bool passed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RunSession.Current?.Check(name, passed);
    }

    /// <summary>Records a number under <paramref name="name"/>; the last call wins.</summary>
    public static void Value(string name, double value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        RunSession.Current?.Value(name, value);
    }
}
