using System.Text;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// Names the profiler scopes that allocated in the last recorded frames (an allocation window records with
/// <see cref="ProfilerOptions.TrackAllocations"/>): the innermost first, so a gate that fails on CI alone says where.
/// </summary>
internal static class AllocatingScopes
{
    private const int FramesSearched = 2, ScopesShown = 6;

    public static string Describe()
    {
        var snapshot = Profiler.Snapshot;
        var text = new StringBuilder();
        for (var i = Math.Max(0, snapshot.FrameCount - FramesSearched); i < snapshot.FrameCount; i++)
        {
            var frame = snapshot.GetFrame(i);
            var events = snapshot.GetEvents(frame);
            var scopes = new List<ProfilerEvent>();
            for (var e = 0; e < events.Length; e++)
                if (events[e].AllocatedBytes != 0)
                    scopes.Add(events[e]);
            if (scopes.Count == 0)
                continue;
            scopes.Sort(static (a, b) => b.Depth.CompareTo(a.Depth));
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $" [profiler frame {frame.Number}:");
            foreach (var scope in scopes.Take(ScopesShown))
            {
                var marker = Profiler.MarkerAt(scope.Marker);
                var thread = scope.Thread == 0 ? "" : $" on {Profiler.ThreadName(scope.Thread) ?? scope.Thread.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                text.Append(System.Globalization.CultureInfo.InvariantCulture, $" {marker.Name} {scope.AllocatedBytes} B{thread};");
            }

            text.Append(']');
        }

        return text.Length > 0 ? text.ToString() : " [no profiler scope allocated: outside the frame's scopes]";
    }
}
