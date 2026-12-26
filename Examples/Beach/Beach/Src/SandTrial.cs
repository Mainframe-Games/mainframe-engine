using System.Numerics;
using MainframeEngine;

namespace Beach;

/// <summary>Reads the sand back and checks that prints stay where it is dry, that waves take them, and that waves move sand without making or losing any.</summary>
internal sealed class SandTrial
{
    /// <summary>Frames between two readings; even, as every other frame the tracks lie in the other buffer.</summary>
    private const int Interval = 10;

    /// <summary>Seconds after which there is something to see.</summary>
    private const float Settled = 45f;

    /// <summary>As dry sand in sand_tracks.comp.</summary>
    private const float DrySlope = 0.6f;

    /// <summary>Seconds a foot stands and its print then takes to slide.</summary>
    private const float SlideTime = 5f;

    /// <summary>Metres: a print this near to a new one is no longer looked at.</summary>
    private const float Trodden = 0.4f;

    private record struct Print(Vector2 Place, float Pressed, float Deepest, float Now);

    private readonly Water _water;
    private readonly Sand _sand;
    private readonly ReadbackCallback<float> _readBed;
    private readonly ReadbackCallback<float> _readTracks;
    private readonly Queue<float> _read = [];
    private readonly List<Print> _prints = [];
    private float _seconds;
    private int _frame;
    private int _step = -1;

    public SandTrial(Water water, Sand sand)
    {
        (_water, _sand) = (water, sand);
        (_readBed, _readTracks) = (ReadBed, ReadTracks);
    }

    public void Watch(Stroll stroll, float seconds)
    {
        if (stroll.Steps != _step)
        {
            _step = stroll.Steps;
            _prints.RemoveAll(print => Vector2.Distance(print.Place, stroll.Print) < Trodden);
            _prints.Add(new Print(stroll.Print, seconds, 0f, 0f));
        }

        if (++_frame % Interval != 0)
            return;
        _read.Enqueue(seconds);
        _water.BedNow.ReadbackAsync(0, _water.BedNow.Count, _readBed);
        _sand.Tracks.ReadbackAsync(0, _sand.Tracks.Count, _readTracks);
    }

    private void ReadBed(ReadOnlySpan<float> bed)
    {
        _seconds = _read.Dequeue();
        var (sum, moved, most, finite) = (0.0, 0.0, 0f, true);
        for (var i = 0; i < bed.Length; i++)
        {
            var change = bed[i] - _water.Bed[i];
            finite &= float.IsFinite(change);
            sum += change;
            moved += MathF.Abs(change) / 2f;
            most = MathF.Max(most, MathF.Abs(change));
        }

        var area = _water.CellSize * _water.CellSize;
        RunReport.Value("sand moved in m3", moved * area);
        RunReport.Value("sand made or lost in m3", sum * area);
        RunReport.Value("largest change of the bed in m", most);
        RunReport.Check("the bed is finite", finite);
        RunReport.Check("no sand is made or lost", Math.Abs(sum) * area < 0.01);
        RunReport.Check("the beach keeps its shape", most < 0.4f);
        if (_seconds > Settled)
            RunReport.Check("waves move sand", moved * area > 0.1);
    }

    // Comes right after the bed of the same frame.
    private void ReadTracks(ReadOnlySpan<float> tracks)
    {
        const float DryFrom = 17.5f;
        const float Clear = 0.015f;
        var (dry, kept, washed, steepest) = (0, 0, 0, 0f);
        for (var i = 0; i < _prints.Count; i++)
        {
            var print = _prints[i];
            if (_seconds < print.Pressed + 1f)
                break;
            var now = 0f;
            for (var x = -1; x <= 1; x++)
                for (var z = -1; z <= 1; z++)
                    if (Sand.TrackCell(print.Place.X + x * 0.04f, print.Place.Y + z * 0.04f) is >= 0 and var cell)
                        now = MathF.Min(now, tracks[cell]);
            print = _prints[i] = print with { Deepest = MathF.Min(print.Deepest, now), Now = now };
            if (print.Place.X > DryFrom)
            {
                dry++;
                kept += now < -Clear ? 1 : 0;
                if (_seconds > print.Pressed + SlideTime)
                    steepest = MathF.Max(steepest, Steepest(tracks, print.Place));
            }
            else if (print.Deepest < -Clear && now > 0.2f * print.Deepest)
                washed++;
        }

        RunReport.Value("prints on dry sand", dry);
        RunReport.Value("of these still there", kept);
        RunReport.Value("prints a wave took", washed);
        RunReport.Value("steepest side of a dry print", steepest);
        RunReport.Check("the sides of dry prints slide down", steepest < DrySlope * 1.15f);
        RunReport.Check("prints on dry sand stay", kept == dry);
        if (_seconds > Settled)
        {
            RunReport.Check("feet leave prints", dry > 10);
            RunReport.Check("waves take prints", washed > 2);
        }
    }
    private static float Steepest(ReadOnlySpan<float> tracks, Vector2 print)
    {
        const float Around = 0.2f;
        var steepest = 0f;
        for (var x = -Around; x <= Around; x += Sand.TrackSize)
            for (var z = -Around; z <= Around; z += Sand.TrackSize)
            {
                var here = Sand.TrackCell(print.X + x, print.Y + z);
                var (right, down) = (Sand.TrackCell(print.X + x + Sand.TrackSize, print.Y + z), Sand.TrackCell(print.X + x, print.Y + z + Sand.TrackSize));
                if (here < 0 || right < 0 || down < 0)
                    continue;
                steepest = MathF.Max(steepest, MathF.Max(MathF.Abs(tracks[here] - tracks[right]), MathF.Abs(tracks[here] - tracks[down])) / Sand.TrackSize);
            }

        return steepest;
    }
}
