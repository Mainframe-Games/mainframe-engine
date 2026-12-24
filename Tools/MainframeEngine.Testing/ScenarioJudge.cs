using System.Globalization;

namespace MainframeEngine.Testing;

/// <summary>What to do with pictures (docs/tools/scenario-tests.md#goldens).</summary>
public enum GoldenMode
{
    /// <summary>Compare; a picture without a golden is a note.</summary>
    Compare,

    /// <summary>Compare; a picture without a golden fails.</summary>
    Require,

    /// <summary>Make the run's pictures the goldens.</summary>
    Update,
}

/// <summary>Holds a run's report and pictures against its scenario.</summary>
public static class ScenarioJudge
{
    /// <summary>The golden's path: <c>Goldens/&lt;driver&gt;/&lt;scenario&gt;/frame-000060.png</c> beside the scenario.</summary>
    public static string GoldenPath(Scenario scenario, string driver, int frame)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        return Path.Combine(Path.GetDirectoryName(scenario.FilePath)!, "Goldens", driver, scenario.Name, FileName(frame));
    }

    public static ScenarioResult Judge(Scenario scenario, RunReportFile report, string folder, GoldenMode mode)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(report);
        var result = new ScenarioResult { Name = scenario.Name, Seconds = report.Seconds, ExitCode = report.Exit.Code, Folder = folder };
        if (report.Exit.Code != 0)
            result.Failures.Add(Ending(report.Exit));

        foreach (var name in scenario.Checks)
        {
            // A failed one ends the run with the default fail-on; without it, it is judged here.
            if (report.Checks.Find(c => c.Name == name) is not { } check)
                result.Failures.Add($"The game never checked '{name}'.");
            else if (!check.Passed && report.Exit.Code != (int)ExitCode.CheckFailed)
                result.Failures.Add(string.Create(CultureInfo.InvariantCulture, $"The check '{name}' failed in frame {check.Frame}."));
        }

        foreach (var (name, limit) in scenario.Counters)
        {
            var max = report.Counters.TryGetValue(name, out var counter) ? counter.Max : (long?)null;
            result.Counters.Add(new CounterResult { Name = name, Max = max, Limit = limit, Passed = max <= limit });
            if (max is null)
                result.Failures.Add($"The run has no counter '{name}'. It has: {string.Join(", ", report.Counters.Keys.Order(StringComparer.Ordinal))}.");
            else if (max > limit)
                result.Failures.Add(string.Create(CultureInfo.InvariantCulture, $"{name}: {max}, over the limit of {limit}."));
        }

        foreach (var frame in scenario.Screenshots)
            result.Pictures.Add(Picture(scenario, report, frame, mode, result));
        if (mode == GoldenMode.Update && result.Passed && report.Device is { } device)
            RemoveUnused(scenario, device.Driver, result);
        return result;
    }

    private static PictureResult Picture(Scenario scenario, RunReportFile report, int frame, GoldenMode mode, ScenarioResult result)
    {
        var picture = new PictureResult { Frame = frame, Status = "missing" };
        if (report.Device is not { } device || report.Screenshots.Find(s => s.Frame == frame) is not { } shot || !File.Exists(shot.Path))
        {
            result.Failures.Add(string.Create(CultureInfo.InvariantCulture, $"The run saved no picture of frame {frame}."));
            return picture;
        }

        picture.Actual = shot.Path;
        picture.Golden = GoldenPath(scenario, device.Driver, frame);
        var exists = File.Exists(picture.Golden);
        if (exists)
        {
            var comparison = GoldenImage.Compare(picture.Golden, shot.Path, scenario.Tolerance.Channel, scenario.Tolerance.Percent);
            picture.DifferingPercent = Math.Round(comparison.DifferingPercent, 3);
            picture.Diff = comparison.DiffPath;
            picture.Status = comparison.Failure is null ? "same" : "different";
            if (comparison.Failure is null)
                return picture;
            if (mode != GoldenMode.Update)
            {
                result.Failures.Add($"{FileName(frame)}: {comparison.Failure}");
                return picture;
            }
        }

        // The picture of a run that went wrong does not become what the next ones are held against.
        if (mode == GoldenMode.Update && report.Exit.Code == 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(picture.Golden)!);
            File.Copy(shot.Path, picture.Golden, overwrite: true);
            picture.Status = "recorded";
            result.Notes.Add($"{(exists ? "Changed" : "New")} golden, look at it: {picture.Golden}");
        }
        else if (!exists)
        {
            picture.Status = "noGolden";
            var text = $"{FileName(frame)} has no {device.Driver} golden ({device.Name}): look at {shot.Path}, and record it with --update.";
            (mode == GoldenMode.Require ? result.Failures : result.Notes).Add(text);
        }

        return picture;
    }

    private static void RemoveUnused(Scenario scenario, string driver, ScenarioResult result)
    {
        var folder = Path.GetDirectoryName(GoldenPath(scenario, driver, 0))!;
        if (!Directory.Exists(folder))
            return;
        var used = scenario.Screenshots.Select(FileName).ToHashSet(StringComparer.Ordinal);
        foreach (var path in Directory.GetFiles(folder, "frame-*.png").Where(p => !used.Contains(Path.GetFileName(p))))
        {
            File.Delete(path);
            result.Notes.Add($"Removed the golden of a frame that the scenario no longer has: {path}");
        }
    }

    private static string Ending(RunExit exit)
    {
        var where = exit.File is { Length: > 0 } file ? $" ({file}:{exit.Line})" : "";
        return string.Create(CultureInfo.InvariantCulture,
            $"The run ended with {exit.Reason}{(exit.Condition is { } condition ? " " + condition : "")} (exit code {exit.Code}) in frame {exit.Frame}: {exit.Detail}{where}");
    }

    private static string FileName(int frame) => string.Create(CultureInfo.InvariantCulture, $"frame-{frame:000000}.png");
}
