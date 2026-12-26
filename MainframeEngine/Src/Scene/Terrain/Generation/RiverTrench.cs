using System.Numerics;

namespace MainframeEngine;

/// <summary>Cuts the channel of a generated river into heights. A point gets the same height whatever part of the land is cut, so tiles fit together.</summary>
internal sealed class RiverTrench
{
    private const float Bank = 2.5f;
    private const int Piece = 48; // sections: the box around a whole river can be the whole map

    private readonly Vector3[] _centres;
    private readonly float[] _halves;
    private readonly float[] _depths;
    private readonly (Vector2 From, Vector2 To)[] _boxes;

    /// <param name="river">Its course.</param>
    public RiverTrench(Curve3D river)
    {
        var sections = Math.Max((int)MathF.Ceiling(river.GetBakedLength()), 1);
        (_centres, _halves, _depths) = (new Vector3[sections + 1], new float[sections + 1], new float[sections + 1]);
        for (var s = 0; s <= sections; s++)
        {
            var offset = river.GetBakedLength() * s / sections;
            (_centres[s], _halves[s], _depths[s]) = (river.SampleBaked(offset), 0.5f * river.SampleBakedWidth(offset), river.SampleBakedDepth(offset));
        }

        foreach (var half in _halves)
            Widest = Math.Max(Widest, half);
        _boxes = new (Vector2, Vector2)[(sections + Piece - 1) / Piece];
        for (var p = 0; p < _boxes.Length; p++)
        {
            var (from, to) = (new Vector2(float.PositiveInfinity), new Vector2(float.NegativeInfinity));
            foreach (var centre in _centres.AsSpan(p * Piece, Count(p)))
            {
                from = Vector2.Min(from, new Vector2(centre.X, centre.Z));
                to = Vector2.Max(to, new Vector2(centre.X, centre.Z));
            }

            _boxes[p] = (from, to);
        }
    }

    /// <summary>Half of the river's width where it is widest.</summary>
    public float Widest { get; }

    /// <summary>Digs it. Nothing is raised: the closed ends of a channel would dam the lakes.</summary>
    /// <param name="field">The ground, with the water and the flow.</param>
    /// <param name="column">The first point of the field, counted from where the river's coordinates begin.</param>
    /// <param name="row">As <paramref name="column"/>.</param>
    /// <param name="drains">Square metres of land that drain through the river.</param>
    public void Cut(TerrainField field, int column, int row, float drains)
    {
        var (side, spacing) = (field.Side, field.Spacing);
        var reach = (int)MathF.Ceiling((Widest + Bank) / spacing) + 1;
        for (var p = 0; p < _boxes.Length; p++)
        {
            var (from, to) = _boxes[p];
            var x0 = Math.Max((int)MathF.Floor(from.X / spacing) - reach, column);
            var z0 = Math.Max((int)MathF.Floor(from.Y / spacing) - reach, row);
            var x1 = Math.Min((int)MathF.Floor(to.X / spacing) + reach, column + side - 1);
            var z1 = Math.Min((int)MathF.Floor(to.Y / spacing) + reach, row + side - 1);
            if (x1 < x0 || z1 < z0)
                continue;
            var rect = new Rect2I(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
            var (ground, cut) = (new float[rect.Area], new float[rect.Area]);
            for (var z = 0; z < rect.Size.Y; z++)
                field.Heights.AsSpan((z0 - row + z) * side + x0 - column, rect.Size.X).CopyTo(ground.AsSpan(z * rect.Size.X));
            var (first, count) = (p * Piece, Count(p));
            RiverCarver.Carve(spacing, rect, ground, cut, _centres.AsSpan(first, count), _halves.AsSpan(first, count), _depths.AsSpan(first, count), Bank, 0.05f);
            for (var i = 0; i < cut.Length; i++)
            {
                if (cut[i] >= ground[i])
                    continue;
                var at = (z0 - row + i / rect.Size.X) * side + x0 - column + i % rect.Size.X;
                field.Heights[at] = cut[i];
                field.Flow[at] = Math.Max(field.Flow[at], drains);
                field.InRiver[at] = true;
                if (field.Water[at] > 0f)
                    field.Water[at] += ground[i] - cut[i];
            }
        }
    }

    private int Count(int piece) => Math.Min(Piece + 1, _centres.Length - piece * Piece);
}
