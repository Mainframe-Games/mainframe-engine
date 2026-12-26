using System.Numerics;
using MainframeEngine;

namespace Beach;

/// <summary>
/// Reads the water back as it runs and checks what must hold for its <see cref="Shore"/>, for the scenarios in
/// <c>Tests/Scenarios</c> (docs/proposals/beach-simulation-demo.md#scenarios).
/// </summary>
internal sealed class WaterTrial
{
    /// <summary>Frames between two readings.</summary>
    private const int Interval = 5;

    /// <summary>Steps after which still water must still be still.</summary>
    private const long StillSteps = 1000;

    private readonly Water _water;
    private readonly ReadbackCallback<Vector4> _read;
    private readonly Queue<long> _stepsRead = [];
    private readonly double _total;
    private int _frame;
    private float _fastest;
    private float? _stillReach;
    private float _highest;
    private float _backwash;
    private float _parting;
    private float _foam;
    private readonly ReadbackCallback<float> _readWetness;
    private readonly float[] _covered;
    private float _seconds;

    public WaterTrial(Water water)
    {
        _water = water;
        _read = Read;
        _readWetness = ReadWetness;
        _covered = new float[water.Start.Length];
        Array.Fill(_covered, float.NegativeInfinity);
        foreach (var column in water.Start)
            _total += column.X;
    }

    public void Watch()
    {
        if (++_frame % Interval != 0)
            return;
        _stepsRead.Enqueue(_water.Steps);
        _water.State.ReadbackAsync(0, _water.State.Count, _read);
        if (_water.Patch.Shore == Shore.Beach)
            _water.Wetness.ReadbackAsync(0, _water.Wetness.Count, _readWetness);
    }

    private void Read(ReadOnlySpan<Vector4> water)
    {
        var steps = _stepsRead.Dequeue();
        _seconds = steps * _water.StepSeconds;
        var (total, lowest, speed, finite) = (0.0, float.MaxValue, 0f, true);
        foreach (var column in water)
        {
            total += column.X;
            lowest = MathF.Min(lowest, column.X);
            speed = MathF.Max(speed, MathF.Max(MathF.Abs(column.Y), MathF.Abs(column.Z)));
            finite &= float.IsFinite(column.X) && float.IsFinite(column.Y) && float.IsFinite(column.Z);
        }

        _fastest = MathF.Max(_fastest, speed);
        var lost = Math.Abs(total / _total - 1.0);
        RunReport.Value("seconds simulated", steps * (double)_water.StepSeconds);
        RunReport.Value("water lost or gained", lost);
        RunReport.Value("fastest flow", _fastest);
        RunReport.Check("no value is infinite", finite);
        RunReport.Check("no depth is below zero", lowest >= 0f);
        if (_water.Patch.WaveHeight == 0f)
            RunReport.Check("the water stays the same to 0.1 %", lost < 0.001);
        switch (_water.Patch.Shore)
        {
            case Shore.Beach:
                CheckSurf(water, steps * _water.StepSeconds, lost);
                break;
            case Shore.Uneven when steps >= StillSteps:
                RunReport.Check("still water stays still", _fastest < 1e-4f);
                break;
            case Shore.Dam:
                CheckFront(water, steps * _water.StepSeconds);
                break;
            case Shore.Slope or Shore.Basin when steps * _water.StepSeconds > 1f:
                RunReport.Check("the water moves", _fastest > 0.3f);
                break;
        }
    }

    // How far up the sand the water reaches in a strip without rocks, and what it does at the rock that stands alone.
    private void CheckSurf(ReadOnlySpan<Vector4> water, float seconds, double lost)
    {
        const float Wet = 0.01f;
        const float Settled = 40f;
        var (cells, row) = (_water.Patch.Cells, Cell(-7f));
        var reach = 0f;
        for (var x = 0; x < cells; x++)
            if (water[row * cells + x].X > Wet)
                reach = _water.Place(x);
        _stillReach ??= reach;
        _highest = MathF.Max(_highest, reach - _stillReach.Value);
        _backwash = MathF.Max(_backwash, _highest - (reach - _stillReach.Value));

        // On the side of the waves the water parts: towards +z on the one flank, towards -z on the other.
        var (middle, radius) = Shores.Rocks[0];
        var front = Cell(middle.X - 0.7f * radius);
        var parting = water[Cell(middle.Z + radius) * cells + front].Z - water[Cell(middle.Z - radius) * cells + front].Z;
        _parting = MathF.Max(_parting, parting);
        for (var i = 0; i < water.Length; i++)
        {
            _foam = MathF.Max(_foam, water[i].W);
            if (water[i].X > Wet)
                _covered[i] = seconds;
        }

        RunReport.Value("run-up in m", _highest);
        RunReport.Value("backwash in m", _backwash);
        RunReport.Value("parting at the rock in m/s", _parting);
        RunReport.Value("most foam", _foam);
        if (seconds < Settled)
            return;
        RunReport.Check("the sea stays as high as it was to 10 %", lost < 0.1);
        RunReport.Check("a wave runs up the sand", _highest > 1f);
        RunReport.Check("the water drains back", _backwash > 1f);
        RunReport.Check("the water goes around the rock", _parting > 0.3f);
        RunReport.Check("breakers foam", _foam > 0.5f);
    }

    // Comes right after the water of the same frame. Sand that is covered is wet, dries no faster than it should, and does get dry.
    private void ReadWetness(ReadOnlySpan<float> wetness)
    {
        const float Rounding = 0.01f;
        var (wet, slow, dried) = (true, true, 0);
        for (var i = 0; i < wetness.Length; i++)
        {
            if (_covered[i] == _seconds)
                wet &= wetness[i] > 1f - Rounding;
            else if (float.IsFinite(_covered[i]))
                slow &= wetness[i] >= 1f - (_seconds - _covered[i]) / _water.Patch.DryTime - Rounding;
            if (float.IsFinite(_covered[i]) && wetness[i] == 0f)
                dried++;
        }

        RunReport.Value("cells that dried", dried);
        RunReport.Check("covered sand is wet", wet);
        RunReport.Check("sand dries no faster than the scene says", slow);
        if (_seconds > 60f)
            RunReport.Check("sand gets dry again", dried > 0);
    }

    private int Cell(float place) => (int)((place + _water.Patch.Size / 2f) / _water.CellSize);

    // Ritter's solution for a dam that breaks on a dry bed without friction: the front runs at 2 sqrt(g depth).
    private void CheckFront(ReadOnlySpan<Vector4> water, float seconds)
    {
        const float Wet = 0.001f;
        var fastest = 2f * MathF.Sqrt(9.81f * Shores.DamDepth);
        var reach = _water.Patch.Size / 2f;
        if (fastest * seconds >= reach)
            return; // at the wall
        var cells = _water.Patch.Cells;
        var front = -reach;
        for (var z = 0; z < cells; z++)
            for (var x = cells - 1; x >= 0; x--)
            {
                if (water[z * cells + x].X < Wet)
                    continue;
                front = MathF.Max(front, _water.Place(x) + _water.CellSize / 2f);
                break;
            }

        RunReport.Value("front in m/s", front / seconds);
        RunReport.Check("the front is no faster than 2 sqrt(g depth)", front <= fastest * seconds + _water.CellSize);
        if (seconds > 2f)
            RunReport.Check("the front is no slower than 0.6 of that", front >= 0.6f * fastest * seconds);
    }
}
