using System.Diagnostics;

namespace MainframeEngine;

/// <summary>Which of the profiler's frames were a run's loaded frames, and their summary for the run report.</summary>
internal sealed class RunFrames
{
    private const int MaxMarkers = 24;
    private const int SlowestFrames = 5;

    /// <summary>Scopes this deep are listed: the frame, its update and render, and the parts of those.</summary>
    private const int MaxMarkerDepth = 2;

    // A stretch without loading: its first profiler frame, the run's number of that frame, and the profiler frame it ended before.
    private readonly record struct Stretch(long First, long Frame, long End);

    private readonly List<Stretch> _stretches = new(8);
    private bool _loaded;

    /// <summary>The timings of the last frames of <paramref name="snapshot"/>, as the report's JSON; null without any.</summary>
    public static string? SummarizeLast(ProfilerSnapshot snapshot, int count)
    {
        if (snapshot.FrameCount == 0)
            return null;
        var frames = new RunFrames();
        frames.Update(loading: false, snapshot.GetFrame(Math.Max(0, snapshot.FrameCount - count)).Number, 1);
        return frames.Summarize(snapshot) is { } timings ? System.Text.Json.JsonSerializer.Serialize(timings, RunReportJsonContext.Default.RunTimings) : null;
    }

    /// <summary>Once per update, with the profiler's number of the frame that is running and the run's.</summary>
    public void Update(bool loading, long number, long frame)
    {
        if (loading == !_loaded)
            return;
        _loaded = !loading;
        if (_loaded)
            _stretches.Add(new Stretch(number, frame, long.MaxValue));
        else
            _stretches[^1] = _stretches[^1] with { End = number };
    }

    /// <summary>The run's number of a profiler frame; 0 for a loading frame.</summary>
    internal long FrameOf(long number)
    {
        foreach (var stretch in _stretches)
            if (number >= stretch.First && number < stretch.End)
                return stretch.Frame + (number - stretch.First);
        return 0;
    }

    /// <summary>Null when the history holds no loaded frame.</summary>
    public RunTimings? Summarize(ProfilerSnapshot snapshot)
    {
        var cpu = new List<double>();
        var gpu = new List<double>();
        var frames = new List<(long Frame, ProfilerFrame Record)>();
        var markers = new Dictionary<ushort, List<double>>();
        var passes = new Dictionary<ushort, List<double>>();
        var totals = new Dictionary<ushort, long>();
        for (var i = 0; i < snapshot.FrameCount; i++)
        {
            var record = snapshot.GetFrame(i);
            if (FrameOf(record.Number) is not (> 0 and var frame))
                continue;
            frames.Add((frame, record));
            cpu.Add(record.CpuMs);
            if (!float.IsNaN(record.GpuMs))
                gpu.Add(record.GpuMs);
            AddMarkers(snapshot.GetEvents(record), thread: 0, totals, markers);
            AddMarkers(snapshot.GetGpuZones(record), ProfilerEvent.GpuThread, totals, passes);
        }

        if (frames.Count == 0)
            return null;
        var timings = new RunTimings
        {
            Frames = frames.Count,
            Cpu = Percentiles(cpu, new RunPercentiles()),
            Gpu = gpu.Count > 0 ? Percentiles(gpu, new RunPercentiles()) : null,
            Markers = Named(markers),
            GpuPasses = Named(passes),
        };
        frames.Sort(static (a, b) => b.Record.CpuMs.CompareTo(a.Record.CpuMs));
        var statistics = new ProfilerStatistics();
        foreach (var (frame, record) in frames.Take(SlowestFrames))
            timings.Slowest.Add(Spike(snapshot, frame, record, statistics));
        return timings;
    }

    /// <summary>The last value and the maximum of every counter over the loaded frames.</summary>
    public void ReadCounters(ProfilerSnapshot snapshot, Dictionary<string, RunCounter> into)
    {
        for (var i = 0; i < snapshot.FrameCount; i++)
        {
            var record = snapshot.GetFrame(i);
            if (FrameOf(record.Number) == 0)
                continue;
            for (ushort id = 0; id < Profiler.CounterCount; id++)
            {
                var name = Profiler.CounterAt(id).Name;
                if (!into.TryGetValue(name, out var counter))
                    into[name] = counter = new RunCounter { Max = long.MinValue };
                counter.Last = snapshot.GetCounter(record, id);
                counter.Max = Math.Max(counter.Max, counter.Last);
            }
        }
    }

    /// <summary>The scopes that allocated in the run's frame <paramref name="frame"/>, by their own bytes (<see cref="ProfilerOptions.TrackAllocations"/>).</summary>
    public List<RunAllocatingScope> AllocatingScopes(ProfilerSnapshot snapshot, long frame)
    {
        var own = new Dictionary<ushort, long>();
        for (var i = 0; i < snapshot.FrameCount; i++)
        {
            var record = snapshot.GetFrame(i);
            if (FrameOf(record.Number) != frame)
                continue;
            var open = new List<ProfilerEvent>(); // the scopes around the current event
            var events = snapshot.GetEvents(record);
            for (var e = 0; e < events.Length; e++)
            {
                var scope = events[e];
                if (scope.Thread != 0)
                    continue;
                while (open.Count > 0 && open[^1].Depth >= scope.Depth)
                    open.RemoveAt(open.Count - 1);
                own[scope.Marker] = own.GetValueOrDefault(scope.Marker) + scope.AllocatedBytes;
                if (open.Count > 0)
                    own[open[^1].Marker] -= scope.AllocatedBytes;
                open.Add(scope);
            }
        }

        return [.. own.Where(static s => s.Value > 0).OrderByDescending(static s => s.Value).Take(SlowestFrames)
            .Select(static s => new RunAllocatingScope { Name = Profiler.MarkerAt(s.Key).Name, Bytes = s.Value })];
    }

    // Each marker's time in one frame, all of its calls together.
    private static void AddMarkers(ProfilerEventSpans events, byte thread, Dictionary<ushort, long> totals, Dictionary<ushort, List<double>> into)
    {
        totals.Clear();
        for (var i = 0; i < events.Length; i++)
        {
            var e = events[i];
            if (e.Thread == thread && e.Depth <= MaxMarkerDepth)
                totals[e.Marker] = totals.GetValueOrDefault(e.Marker) + e.DurationTicks;
        }

        foreach (var (marker, ticks) in totals)
        {
            if (!into.TryGetValue(marker, out var times))
                into[marker] = times = [];
            times.Add(Milliseconds(ticks));
        }
    }

    private static List<RunMarker> Named(Dictionary<ushort, List<double>> times)
    {
        var markers = new List<RunMarker>();
        foreach (var (id, values) in times)
        {
            var marker = new RunMarker { Name = Profiler.MarkerAt(id).Name, Frames = values.Count };
            Percentiles(values, marker);
            markers.Add(marker);
        }

        markers.Sort(static (a, b) => b.P95 != a.P95 ? b.P95.CompareTo(a.P95) : string.CompareOrdinal(a.Name, b.Name));
        if (markers.Count > MaxMarkers)
            markers.RemoveRange(MaxMarkers, markers.Count - MaxMarkers);
        return markers;
    }

    private static RunSpike Spike(ProfilerSnapshot snapshot, long frame, in ProfilerFrame record, ProfilerStatistics statistics)
    {
        var spike = new RunSpike { Frame = frame, CpuMs = Round(record.CpuMs), GpuMs = float.IsNaN(record.GpuMs) ? null : Round(record.GpuMs) };
        var events = snapshot.GetEvents(record);
        var main = new List<ProfilerEvent>(events.Length);
        for (var i = 0; i < events.Length; i++)
            if (events[i].Thread == 0 && !IsWait(events[i].Marker)) // cpuMs leaves waiting out too
                main.Add(events[i]);
        statistics.Clear();
        statistics.Add(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(main));
        Span<ushort> top = stackalloc ushort[1];
        if (statistics.Top(statistics.SelfTicks, top) == 1)
        {
            spike.Scope = Profiler.MarkerAt(top[0]).Name;
            spike.ScopeMs = Milliseconds(statistics.SelfTicks[top[0]]);
        }

        return spike;
    }

    /// <summary>Fills <paramref name="into"/> by nearest rank. Sorts <paramref name="values"/>, which has at least one.</summary>
    internal static RunPercentiles Percentiles(List<double> values, RunPercentiles into)
    {
        values.Sort();
        into.P50 = Rank(0.50);
        into.P95 = Rank(0.95);
        into.P99 = Rank(0.99);
        into.Max = Round(values[^1]);
        return into;

        double Rank(double p) => Round(values[Math.Clamp((int)Math.Ceiling(p * values.Count) - 1, 0, values.Count - 1)]);
    }

    private static bool IsWait(ushort marker) =>
        marker == EngineMarkers.WaitFence.Id || marker == EngineMarkers.Acquire.Id || marker == EngineMarkers.Present.Id
        || (VulkanRenderer.SubmitWaits && marker == EngineMarkers.Submit.Id);

    private static double Milliseconds(long ticks) => Round(ticks * 1000.0 / Stopwatch.Frequency);

    private static double Round(double value) => Math.Round(value, 4);
}
