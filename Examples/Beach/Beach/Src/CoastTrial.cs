using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>Reads the water of a <see cref="Surf"/> back while it follows the camera, and checks that a move leaves each place of the coast the water it had, and that <see cref="WaterQueries"/> knows it.</summary>
public sealed class CoastTrial
{
    /// <summary>Metres from the sides in which the waves of the ocean come in.</summary>
    private const float Band = 14f;

    private readonly World _world;
    private readonly ReadbackCallback<Vector4> _read;
    private readonly Queue<Transform3D> _places = [];
    private float[] _before = [];
    private Vector3 _middleBefore;
    private bool _asked;
    private int _moves;
    private double _still; // the change of a frame without a move
    private double _moved;
    private int _stillFrames;
    private int _questions;
    private double _error;
    private double _same = 1.0;

    public CoastTrial(World world)
    {
        _world = world;
        _read = Read;
    }

    /// <summary>Once a frame.</summary>
    public void Watch()
    {
        var (surfs, surf) = (_world.Resource<Surfs>(), _world.Resource<SceneEntities>().Find("surf"));
        if (surfs.Of(surf) is not { Steps: > 0 } water)
            return;
        // The last request was answered with the state after the move that the end of that frame made, so its place is known only now.
        if (_asked && surfs.TryGetPlace(surf, out var place))
            _places.Enqueue(place);
        water.State.ReadbackAsync(0, water.State.Count, _read);
        _asked = true;
        (Cells, CellSize) = (water.Settings.Cells, water.CellSize);
    }

    private int Cells { get; set; }

    private float CellSize { get; set; }

    // What systems are told is of this frame or one beside it.
    private void Ask(ReadOnlySpan<Vector4> water, in Transform3D place)
    {
        const int Apart = 16; // cells
        const float Wet = 0.1f;
        var queries = _world.Resource<WaterQueries>();
        var band = (int)(Band / CellSize);
        var (error, wet, same, count) = (0.0, 0, 0, 0);
        for (var z = band; z < Cells - band; z += Apart)
            for (var x = band; x < Cells - band; x += Apart)
            {
                var at = new Vector3((x + 0.5f) * CellSize - Cells * CellSize / 2f, 0f, (z + 0.5f) * CellSize - Cells * CellSize / 2f);
                var depth = water[z * Cells + x].X;
                var told = queries.WaterDepthAt(Vector3.Transform(at, place.ToMatrix4x4()));
                count++;
                same += depth > Wet == told > Wet ? 1 : 0;
                if (depth <= Wet)
                    continue;
                error += MathF.Abs(told - depth);
                wet++;
            }

        // The first questions have the GPU begin to answer.
        if (++_questions < 10 || wet == 0)
            return;
        _error = Math.Max(_error, error / wet);
        _same = Math.Min(_same, same / (double)count);
        RunReport.Value("largest mean error of the depth that systems are told, in m", _error);
        RunReport.Value("least share of places that systems are told right to be wet or dry", _same);
        RunReport.Check("systems are told the depth of the simulated water", _error < 0.1 && _same > 0.93);
    }

    private void Read(ReadOnlySpan<Vector4> water)
    {
        var place = _places.Dequeue();
        var middle = place.Origin;
        var (movedX, movedZ) = ((int)MathF.Round((middle.X - _middleBefore.X) / CellSize), (int)MathF.Round((middle.Z - _middleBefore.Z) / CellSize));
        var finite = true;
        foreach (var column in water)
            finite &= float.IsFinite(column.X + column.Y + column.Z + column.W) && column.X >= 0f;
        RunReport.Check("no value is infinite and no depth is below zero", finite);

        if (_before.Length == water.Length)
        {
            var band = (int)(Band / CellSize);
            var (change, count) = (0.0, 0);
            for (var z = band; z < Cells - band; z++)
                for (var x = band; x < Cells - band; x++)
                {
                    var (oldX, oldZ) = (x + movedX, z + movedZ);
                    if (oldX < band || oldZ < band || oldX >= Cells - band || oldZ >= Cells - band)
                        continue;
                    change += MathF.Abs(water[z * Cells + x].X - _before[oldZ * Cells + oldX]);
                    count++;
                }

            change /= Math.Max(count, 1);
            if (movedX == 0 && movedZ == 0)
            {
                _still = Math.Max(_still, change);
                _stillFrames++;
            }
            else
            {
                _moves++;
                _moved = Math.Max(_moved, change);
            }

            RunReport.Value("moves", _moves);
            RunReport.Value("largest mean change of depth in a frame without a move", _still);
            RunReport.Value("largest mean change of depth in a frame with a move", _moved);
            if (_moves >= 10 && _stillFrames >= 10)
                RunReport.Check("a move leaves the water where it was", _moved < _still * 1.5);
        }
        else
        {
            _before = new float[water.Length];
        }

        Ask(water, place);
        for (var i = 0; i < water.Length; i++)
            _before[i] = water[i].X;
        _middleBefore = middle;
    }
}

public static partial class CoastTrialSystems
{
    [System]
    private static void Watch(ResMut<CoastTrial> trial) => trial.Value.Watch();
}
