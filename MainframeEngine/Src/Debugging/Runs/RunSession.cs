using System.Diagnostics;
using System.Globalization;

namespace MainframeEngine;

/// <summary>What ends a run with a non-zero exit code (<c>--fail-on</c>).</summary>
[Flags]
public enum RunConditions
{
    None = 0,

    /// <summary>An error or fatal log entry.</summary>
    Error = 1 << 0,

    /// <summary>A warning log entry.</summary>
    Warning = 1 << 1,

    /// <summary>A message of the Vulkan validation layers (turns them on).</summary>
    Validation = 1 << 2,

    /// <summary>A frame that allocated on the main thread after the warm-up.</summary>
    Alloc = 1 << 3,

    /// <summary>A p95 over its <c>--budget</c>, measured at the end.</summary>
    Budget = 1 << 4,

    /// <summary>A failed <see cref="RunReport.Check"/>.</summary>
    Check = 1 << 5,

    /// <summary>A replay whose state hash is not the recorded one, or that compared none.</summary>
    Divergence = 1 << 6,
}

/// <summary>
/// One watched run of <see cref="GameHost"/> (docs/tools/run-reports.md): counts what is logged, ends the run at the first
/// <c>--fail-on</c> condition or at <c>--timeout</c>, and writes the report. <see cref="Begin"/> before the project loads,
/// <see cref="Attach"/> once there is a tree, <see cref="Update"/> every update, <see cref="Collect"/> while the tree still lives
/// and <see cref="End"/> last.
/// </summary>
/// <remarks>Frames that log nothing allocate nothing here (<c>RunReportTests</c>).</remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "End and Abandon dispose the timer and the log.")]
internal sealed class RunSession : ILogSink
{
    /// <summary>Loaded frames before allocations count: scenes fill their pools and caches first.</summary>
    internal const int AllocationWarmupFrames = 120;

    private const int MaxLogEntries = 20;
    private const int FramesAroundScreenshot = 4; // the capture is read back a few frames after it was asked for

    /// <summary>How long a run past its timeout may take to close before the process is ended from outside the main thread.</summary>
    private static readonly TimeSpan HangGrace = TimeSpan.FromSeconds(5);

    private static RunSession? s_current;

    private readonly GameHostOptions _options;
    private readonly RunReportFile _report;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly JsonLinesLogSink? _log;
    private readonly System.Threading.Timer? _timeout;
    private readonly Lock _gate = new(); // the report's lists; never held while the main thread only counts frames
    private readonly RunFrames _frames = new();
    private readonly bool _measures;
    private SceneTree? _tree;
    private VulkanValidationLog? _validation;
    private Ending? _ending; // the first condition met
    private long _frame;
    private long _skipAllocationsTo;
    private bool _measuredLastFrame;
    private int _errors;
    private int _warnings;
    private int _timeouts;
    private int _collected;
    private int _ended;

    private sealed record Ending(ExitCode Code, string Reason, string? Condition, string Detail, long Frame, string? File = null, int? Line = null);

    private RunSession(GameHostOptions options, IReadOnlyList<string> arguments, JsonLinesLogSink? log)
    {
        _options = options;
        _log = log;
        _measures = options.MeasuresFrames;
        _report = new RunReportFile
        {
            Engine = EngineInfo.Version,
            Commit = EngineInfo.Commit,
            Arguments = arguments,
            Started = DateTime.UtcNow,
            LogFile = options.LogJsonPath is { } path && path != "-" ? Path.GetFullPath(path) : null,
        };
        _report.Allocations.WarmupFrames = AllocationWarmupFrames;
        if (options.TimeoutSeconds > 0f)
            _timeout = new System.Threading.Timer(static run => ((RunSession)run!).OnTimeout(), this, TimeSpan.FromSeconds(options.TimeoutSeconds), HangGrace);
    }

    /// <summary>What is written at the end.</summary>
    internal RunReportFile Report => _report;

    /// <summary>The run being watched, or null.</summary>
    public static RunSession? Current => Volatile.Read(ref s_current);

    /// <summary>The frame and tick a log entry written now belongs to: 0 and -1 before the start scene is on screen.</summary>
    public static (long Frame, long Tick) Now => Current is { } run ? (Volatile.Read(ref run._frame), run.Tick) : (0, -1);

    private long Tick => _tree?.Input.InputTick ?? -1;

    // Not Enum.HasFlag: it boxes in Debug builds, and a frame must not allocate there either.
    private bool FailsOn(RunConditions condition) => (_options.FailOn & condition) != 0;

    /// <summary>
    /// Starts watching when <paramref name="options"/> ask for it, and removes the report of an earlier run so that nobody reads it as
    /// this one's. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when a file cannot be written.
    /// </summary>
    public static RunSession? Begin(GameHostOptions options, IReadOnlyList<string> arguments)
    {
        if (!options.IsWatched)
            return null;
        if (options.ReportPath is { } report)
            File.Delete(report);
        var log = options.LogJsonPath is { } path ? JsonLinesLogSink.Open(path) : null;
        var run = new RunSession(options, arguments, log);
        Volatile.Write(ref s_current, run);
        if (log is not null)
        {
            Log.ConsoleSink.ToStandardError = options.LogJsonPath == "-";
            Log.AddSink(log);
        }

        Log.AddSink(run);
        return run;
    }

    /// <summary>Reports exceptions of other threads, which end the process. After the crash reporter, so its folder is known.</summary>
    public void WatchThreads() => AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;

    /// <summary>The project and its tree exist.</summary>
    public void Attach(SceneTree tree, string project, VulkanValidationLog? validation, GpuInfo? gpu = null)
    {
        if (gpu is not null)
            _report.Device = new RunDevice { Name = gpu.Name, Type = gpu.Type, Driver = gpu.DriverTag };
        _tree = tree;
        _validation = validation;
        _report.Project = project;
        if (FailsOn(RunConditions.Validation) && validation is not { IsEnabled: true })
            Met(ExitCode.ConditionFailed, "failOn", "validation", "The Vulkan validation layers are not installed, so nothing would be checked.");
    }

    /// <summary>Once per update, before the tree ticks; the code to quit with once a condition was met.</summary>
    public ExitCode? Update(bool loading)
    {
        if (_measures)
            MeasureLastFrame();
        _measuredLastFrame = !loading;
        if (!loading)
        {
            _tree?.Input.StartInputClock();
            Volatile.Write(ref _frame, _frame + 1);
        }

        if (_measures)
            _frames.Update(loading, Profiler.FrameNumber, _frame);
        if (_validation is { } validation && FailsOn(RunConditions.Validation) && validation.ErrorCount + validation.WarningCount > 0)
            Met(ExitCode.ConditionFailed, "failOn", "validation", validation.Messages is [var first, ..] ? first : "A validation message.");
        return Volatile.Read(ref _ending)?.Code;
    }

    /// <summary>The report as it would be if the run ended now, without an ending.</summary>
    public string Snapshot()
    {
        var report = new RunReportFile
        {
            Engine = _report.Engine,
            Commit = _report.Commit,
            Project = _report.Project,
            Scene = _tree?.CurrentScenePath,
            Arguments = _report.Arguments,
            Started = _report.Started,
            Seconds = Math.Round(Stopwatch.GetElapsedTime(_started).TotalSeconds, 3),
            Exit = new RunExit { Reason = "running" },
            Frames = _frame,
            Ticks = Math.Max(0, Tick),
            Seed = GameRandom.Seed,
            Device = _report.Device,
            Replay = _report.Replay,
            Allocations = _report.Allocations,
            LogFile = _report.LogFile,
        };
        if (_measures)
        {
            var snapshot = Profiler.Snapshot;
            report.Timings = _frames.Summarize(snapshot);
            _frames.ReadCounters(snapshot, report.Counters);
        }

        if (_validation is { } validation)
            report.Validation = new RunValidation { Enabled = validation.IsEnabled, Errors = validation.ErrorCount, Warnings = validation.WarningCount };
        lock (_gate)
        {
            report.Log = new RunLog { ErrorCount = _errors, WarningCount = _warnings, Errors = [.. _report.Log.Errors], Warnings = [.. _report.Log.Warnings] };
            report.Screenshots = [.. _report.Screenshots];
            report.Reloads = [.. _report.Reloads];
            report.Checks = [.. _report.Checks];
            report.Values = new Dictionary<string, double>(_report.Values);
            return report.ToJson();
        }
    }

    private void MeasureLastFrame()
    {
        if (!_measuredLastFrame || _frame <= AllocationWarmupFrames || _frame <= _skipAllocationsTo || !Profiler.IsRecording)
            return;
        var bytes = Profiler.CounterValue(EngineCounters.ManagedAllocated.Id);
        var allocations = _report.Allocations;
        allocations.Frames++;
        if (bytes <= 0)
            return;
        allocations.Bytes += bytes;
        if (bytes > allocations.WorstBytes)
            (allocations.WorstBytes, allocations.WorstFrame) = (bytes, _frame);
        if (FailsOn(RunConditions.Alloc) && _ending is null)
            Met(ExitCode.ConditionFailed, "failOn", "alloc", $"The main thread allocated {bytes} bytes in frame {_frame}.");
    }

    /// <summary>A frame is about to be captured: the frames that read it back allocate.</summary>
    public void SkipAllocations() => _skipAllocationsTo = _frame + FramesAroundScreenshot;

    public void AddScreenshot(string path, long frame)
    {
        lock (_gate)
            _report.Screenshots.Add(new RunScreenshot { Frame = frame, Path = Path.GetFullPath(path) });
    }

    public void AddReload(string path)
    {
        lock (_gate)
            _report.Reloads.Add(new RunReload { Frame = _frame, Tick = Math.Max(0, Tick), Path = path });
    }

    public void Check(string name, bool passed)
    {
        lock (_gate)
        {
            var check = Find(name);
            if (check is null)
                _report.Checks.Add(check = new RunCheck { Name = name, Passed = true, Frame = Volatile.Read(ref _frame) });
            check.Calls++;
            if (passed || !check.Passed)
                return;
            check.Passed = false;
            check.Frame = Volatile.Read(ref _frame);
        }

        if (FailsOn(RunConditions.Check))
            Met(ExitCode.CheckFailed, "check", null, $"The check '{name}' failed.");
        Log.Info($"[Run] The check '{name}' failed.");
    }

    private RunCheck? Find(string name)
    {
        foreach (var check in _report.Checks)
            if (check.Name == name)
                return check;
        return null;
    }

    /// <summary>The run replays <paramref name="replay"/>, which the caller keeps up to date.</summary>
    public void Replays(RunReplay replay) => _report.Replay = replay;

    /// <summary>The replay's state is not the recorded one for the first time.</summary>
    public void Diverged(string detail)
    {
        if (FailsOn(RunConditions.Divergence))
            Met(ExitCode.Diverged, "failOn", "divergence", detail);
    }

    public void Value(string name, double value)
    {
        lock (_gate)
            _report.Values[name] = value;
    }

    void ILogSink.Write(in LogEntry entry)
    {
        var error = entry.Level >= Log.Level.Error;
        if (!error && entry.Level != Log.Level.Warning)
            return;
        var (frame, tick) = Now;
        if ((error ? Interlocked.Increment(ref _errors) : Interlocked.Increment(ref _warnings)) <= MaxLogEntries)
        {
            var line = new RunLogEntry
            {
                Frame = frame,
                Tick = tick,
                Level = entry.Level.ToString(),
                Source = entry.Source.ToString(),
                Category = entry.Category,
                Text = entry.Message,
                File = entry.CallerFile,
                Line = entry.CallerLine,
            };
            lock (_gate)
                (error ? _report.Log.Errors : _report.Log.Warnings).Add(line);
        }

        if (FailsOn(error ? RunConditions.Error : RunConditions.Warning))
            Met(new Ending(ExitCode.ConditionFailed, "failOn", error ? "error" : "warning", entry.Message, frame, entry.CallerFile, entry.CallerLine));
    }

    private void Met(ExitCode code, string reason, string? condition, string detail) =>
        Met(new Ending(code, reason, condition, detail, Volatile.Read(ref _frame)));

    private void Met(Ending ending) => Interlocked.CompareExchange(ref _ending, ending, null);

    // The first tick asks the main thread to quit; the second finds it still running, so it hangs or is slow to close.
    private void OnTimeout()
    {
        var detail = string.Create(CultureInfo.InvariantCulture, $"The run took longer than --timeout {_options.TimeoutSeconds} seconds.");
        if (Interlocked.Increment(ref _timeouts) == 1)
        {
            // Over any other condition (that one had its chance to end the run), but not over a crash.
            var before = Volatile.Read(ref _ending);
            if (before is not { Reason: "crash" })
                Interlocked.CompareExchange(ref _ending, new Ending(ExitCode.TimedOut, "timeout", null, detail, Volatile.Read(ref _frame)), before);
            return;
        }

        if (Volatile.Read(ref _ended) == 0)
            Environment.Exit(End((int)ExitCode.TimedOut));
    }

    private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is not Exception exception)
            return;
        SetCrash(exception);
        End((int)ExitCode.Crashed);
    }

    /// <summary>The run ends with <paramref name="exception"/>. On the main thread, before anything shuts down.</summary>
    public void Crashed(Exception exception)
    {
        SetCrash(exception);
        try
        {
            Collect();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The crash is what the report is about; timings of a broken run are a bonus.
        }
    }

    private void SetCrash(Exception exception)
    {
        Volatile.Write(ref _ending, new Ending(ExitCode.Crashed, "crash", null, $"{exception.GetType().FullName}: {exception.Message}", Volatile.Read(ref _frame)));
        _report.CrashReport = CrashReporter.LastFatalFolder;
    }

    /// <summary>Reads timings, counters and the tree. On the main thread, while they live; later calls do nothing.</summary>
    public void Collect()
    {
        if (Interlocked.Exchange(ref _collected, 1) == 1)
            return;
        if (_tree is { } tree)
        {
            _report.Scene = tree.CurrentScenePath;
            _report.Ticks = Math.Max(0, tree.Input.InputTick);
        }

        if (_validation is { } validation)
            _report.Validation = new RunValidation { Enabled = validation.IsEnabled, Errors = validation.ErrorCount, Warnings = validation.WarningCount };
        if (_measures)
        {
            _report.Timings = _frames.Summarize(Profiler.Snapshot);
            if (FailsOn(RunConditions.Alloc) && _report.Allocations is { WorstBytes: > 0 } allocations)
                allocations.Scopes = _frames.AllocatingScopes(Profiler.Snapshot, allocations.WorstFrame);
            _frames.ReadCounters(Profiler.Snapshot, _report.Counters);
        }

        if (_tree?.WorldOrNull is { } world)
        {
            _report.Counters["Entities"] = new RunCounter { Last = world.EntityCount, Max = world.EntityCount };
            _report.Counters["Archetypes"] = new RunCounter { Last = world.ArchetypeCount, Max = world.ArchetypeCount };
        }

        AddBudget("cpu", _options.BudgetCpuMs, _report.Timings?.Cpu);
        AddBudget("gpu", _options.BudgetGpuMs, _report.Timings?.Gpu);
        if (FailsOn(RunConditions.Divergence) && _report.Replay is not { Hashes: > 0 })
            Met(ExitCode.Diverged, "failOn", "divergence", "No state hash was compared: the file has none for the ticks that ran (record it with --fixed-fps).");
        if (FailsOn(RunConditions.Alloc) && _report.Allocations.Frames == 0)
            Met(ExitCode.ConditionFailed, "failOn", "alloc", $"No frame was measured: the run ended within the {AllocationWarmupFrames} warm-up frames, or the profiler was off.");
    }

    private void AddBudget(string name, float limit, RunPercentiles? measured)
    {
        if (limit <= 0f)
            return;
        var budget = new RunBudget { Name = name, LimitMs = limit, P95 = measured?.P95, Passed = measured is not null && measured.P95 <= limit };
        _report.Budgets.Add(budget);
        if (!budget.Passed && FailsOn(RunConditions.Budget))
            Met(ExitCode.ConditionFailed, "failOn", "budget", budget.P95 is { } p95
                ? string.Create(CultureInfo.InvariantCulture, $"The {name} time's p95 is {p95:0.00} ms; the budget is {limit:0.##} ms.")
                : $"The {name} time was not measured, so its budget cannot hold.");
    }

    /// <summary>
    /// Writes the report and stops watching; returns the exit code. A condition decides it unless the run already ends with a
    /// non-zero code of its own; a crash and the timeout always do. Later calls return <paramref name="exit"/>.
    /// </summary>
    public int End(int exit)
    {
        if (Interlocked.Exchange(ref _ended, 1) == 1)
            return exit;
        _timeout?.Dispose();
        AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
        var ending = Volatile.Read(ref _ending);
        if (ending is not null && (exit == 0 || exit == (int)ending.Code || ending.Reason is "crash" or "timeout"))
        {
            exit = (int)ending.Code;
            _report.Exit = new RunExit
            {
                Code = exit,
                Reason = ending.Reason,
                Condition = ending.Condition,
                Detail = ending.Detail,
                Frame = ending.Frame,
                File = ending.File,
                Line = ending.Line,
            };
        }
        else
        {
            var reason = exit == (int)ExitCode.Error && _frame == 0 ? "startFailed"
                : exit == 0 && _options.MaxFrames > 0 && _frame >= _options.MaxFrames ? "maxFrames"
                : "quit";
            _report.Exit = new RunExit { Code = exit, Reason = reason, Frame = _frame, Detail = reason == "startFailed" ? FirstError() : null };
        }

        lock (_gate)
        {
            _report.Frames = _frame;
            _report.Seed = GameRandom.Seed;
            _report.Seconds = Math.Round(Stopwatch.GetElapsedTime(_started).TotalSeconds, 3);
            _report.Log.ErrorCount = _errors;
            _report.Log.WarningCount = _warnings;
            WriteReport();
        }

        Stop();
        return exit;
    }

    private string? FirstError()
    {
        lock (_gate)
            return _report.Log.Errors is [var first, ..] ? first.Text : null;
    }

    private void WriteReport()
    {
        if (_options.ReportPath is not { } path)
            return;
        try
        {
            _report.Save(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"[Run] Could not write the report '{path}': {e.Message}");
        }
    }

    /// <summary>Stops watching without a report: another process runs the game (<see cref="CrashSupervisor"/>).</summary>
    public void Abandon()
    {
        if (Interlocked.Exchange(ref _ended, 1) == 1)
            return;
        _timeout?.Dispose();
        Stop();
    }

    private void Stop()
    {
        Log.RemoveSink(this);
        if (_log is not null)
        {
            Log.RemoveSink(_log);
            _log.Dispose();
            Log.ConsoleSink.ToStandardError = false;
        }

        Interlocked.CompareExchange(ref s_current, null, this);
    }
}
