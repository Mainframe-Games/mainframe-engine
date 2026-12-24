using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Which bones the points of a polygon follow, for a <see cref="Polygon2D"/> and for a <see cref="PolygonDrawing"/>: the four heaviest of each point, with their weights
/// normalised, as Godot has it. Godot moves the points on the GPU with the same maths.
/// </summary>
internal sealed class PolygonSkin
{
    private const int Influences = 4;

    private readonly int[] _bones; // Influences per point; −1 = none
    private readonly float[] _weights;

    /// <param name="count">How many points there are.</param>
    /// <param name="weights">For each bone a weight per point; one that is null or of another length is left out.</param>
    public PolygonSkin(int count, ReadOnlySpan<float[]?> weights)
    {
        _bones = new int[count * Influences];
        _weights = new float[count * Influences];
        Array.Fill(_bones, -1);
        for (var bone = 0; bone < weights.Length; bone++)
        {
            if (weights[bone] is not { } of || of.Length != count)
                continue;
            for (var i = 0; i < count; i++)
            {
                if (of[i] > 0f)
                    Insert(i * Influences, bone, of[i]);
            }
        }

        for (var first = 0; first < _bones.Length; first += Influences)
        {
            var total = 0f;
            for (var k = first; k < first + Influences && _bones[k] >= 0; k++)
                total += _weights[k];
            for (var k = first; k < first + Influences && _bones[k] >= 0; k++)
                _weights[k] /= total;
        }
    }

    /// <summary>How many points it is for.</summary>
    public int Count => _bones.Length / Influences;

    private void Insert(int first, int bone, float weight)
    {
        for (var k = 0; k < Influences; k++)
        {
            if (_bones[first + k] >= 0 && weight <= _weights[first + k])
                continue;
            for (var m = Influences - 1; m > k; m--)
                (_bones[first + m], _weights[first + m]) = (_bones[first + m - 1], _weights[first + m - 1]);
            (_bones[first + k], _weights[first + k]) = (bone, weight);
            return;
        }
    }

    /// <summary>Moves a point; one without weights stays.</summary>
    /// <param name="index">The number of the point.</param>
    /// <param name="point">Where it is at rest.</param>
    /// <param name="moves">How each bone has moved from its rest, in the coordinates of the points. A bone beyond the end has not.</param>
    public Vector2 Move(int index, Vector2 point, ReadOnlySpan<Transform2D> moves)
    {
        var first = index * Influences;
        if (_bones[first] < 0)
            return point;
        var moved = Vector2.Zero;
        for (var k = first; k < first + Influences && _bones[k] >= 0; k++)
            moved += (_bones[k] < moves.Length ? moves[_bones[k]].TransformPoint(point) : point) * _weights[k];
        return moved;
    }
}
