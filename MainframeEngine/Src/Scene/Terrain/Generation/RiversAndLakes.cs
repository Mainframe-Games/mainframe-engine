using System.Numerics;
using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>
/// Water that stays: lakes in the wide parts of valleys, and rivers from the hills to a lake, the sea or the edge of the map. The lakes become the water layer of the terrain. The rivers
/// become curves (<see cref="TerrainData.Rivers"/>) for a game to make <see cref="Ecs.River"/>s of, and their channels are cut into the ground. Put it last, after
/// <see cref="HydraulicErosion"/>.
/// </summary>
/// <remarks>It needs the whole map, so tiles made one by one do not fit each other: a <see cref="TerrainWorld"/> runs it once for all of them.</remarks>
public sealed class RiversAndLakes : TerrainStep
{
    /// <summary>How many lakes there may be. The widest places of the valleys get them.</summary>
    [ExportGroup("Lakes")]
    [Export(Range = "0,32,1")]
    public int Lakes { get; set; } = 1;

    /// <summary>How deep a lake is dug, in metres. Deeper also makes it larger.</summary>
    [Export(Range = "0.5,60,0.5")]
    public float LakeMeters { get; set; } = 10f;

    /// <summary>
    /// Where the game wants lakes: X and Z in metres from the corner of the land, and Y how deep it is dug, in place of <see cref="LakeMeters"/>. The place is where the water leaves the
    /// lake, which lies up the valley from there: the largest stream within <see cref="PlaceMeters"/> is dammed. They come before the <see cref="Lakes"/> that find a place by themselves.
    /// </summary>
    [Export]
    public List<Vector3> LakesAt { get; set => field = value ?? []; } = [];

    /// <summary>How far from a place of <see cref="LakesAt"/> the stream may be.</summary>
    public const float PlaceMeters = 120f;

    /// <summary>How many rivers there may be, a tributary counted as one. The largest are taken.</summary>
    [ExportGroup("Rivers")]
    [Export(Range = "0,64,1")]
    public int Rivers { get; set; } = 6;

    /// <summary>A river starts where this much land drains through one place, in square metres.</summary>
    [Export(Range = "1000,10000000,1000")]
    public float SourceArea { get; set; } = 200_000f;

    /// <summary>How wide the rivers are: at 1, 6 m where a square kilometre drains.</summary>
    [Export(Range = "0.1,10,0.1")]
    public float Width { get; set; } = 1f;

    /// <summary>The height of the sea: rivers end there.</summary>
    [ExportGroup("Sea")]
    [Export]
    public float SeaMeters { get; set; } = -10_000f;

    /// <inheritdoc/>
    public override bool NeedsWholeMap => true;

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        KeepLandAboveTheSea(field);
        var inLake = DigLakes(field, out var wanted);
        var drainage = new TerrainDrainage(field.Side);
        drainage.Flood(field.Heights, SeaMeters, field.Cancel);
        FillLakes(field, drainage, inLake, wanted);
        new Courses(field, drainage, this).Lay();
    }

    // Inland ground as low as the sea is land all the same when the sea does not reach it from the edge of the map. Without this, a river would end there.
    private void KeepLandAboveTheSea(TerrainField field)
    {
        var (side, heights) = (field.Side, field.Heights);
        if (!Array.Exists(heights, height => height <= SeaMeters))
            return;
        var sea = new bool[heights.Length];
        var open = new Stack<int>();
        for (var i = 0; i < side; i++)
        {
            Reach(i);
            Reach((side - 1) * side + i);
            Reach(i * side);
            Reach(i * side + side - 1);
        }

        while (open.TryPop(out var i))
        {
            var (x, z) = (i % side, i / side);
            if (x > 0)
                Reach(i - 1);
            if (x < side - 1)
                Reach(i + 1);
            if (z > 0)
                Reach(i - side);
            if (z < side - 1)
                Reach(i + side);
        }

        for (var i = 0; i < heights.Length; i++)
            if (!sea[i] && heights[i] < SeaMeters + 0.1f)
                heights[i] = SeaMeters + 0.1f;

        void Reach(int i)
        {
            if (sea[i] || heights[i] > SeaMeters)
                return;
            sea[i] = true;
            open.Push(i);
        }
    }

    // Lowers the ground above a place in a valley, so that what was a gentle floor becomes a basin. All heights up there go through one rising curve, which leaves no step at the shore.
    private bool[] DigLakes(TerrainField field, out HashSet<int> wantedAt)
    {
        wantedAt = [];
        var chosen = new bool[field.Side * field.Side];
        if (Lakes <= 0 && LakesAt.Count == 0)
            return chosen;
        var length = (field.Side - 1) * field.Spacing;
        var side = Math.Clamp((int)MathF.Round(length / Math.Max(4f, field.Spacing)) + 1, 3, field.Side);
        var cell = length / (side - 1);
        var ground = TerrainGrids.Resample(field, field.Heights, field.Side, side);
        var drainage = new TerrainDrainage(side);
        drainage.Flood(ground, SeaMeters, field.Cancel);
        var filled = drainage.Filled;
        var (first, next) = Donors(drainage);

        var candidates = new List<(int Size, int Place, float Depth)>();
        var margin = Math.Max(side / 12, 2);
        var stack = new Stack<int>();
        var usual = Math.Max(LakeMeters, 0.1f);
        var number = 0;
        foreach (var place in drainage.Order)
        {
            var (x, z) = (place % side, place / side);
            if (drainage.Area[place] * cell * cell < 0.5f * SourceArea || ground[place] <= SeaMeters + 2f || x < margin || z < margin || x >= side - margin || z >= side - margin ||
                number++ % 6 != 0)
                continue;
            var size = 0;
            Above(place, filled[place] + usual, _ => size++);
            candidates.Add((size, place, usual));
        }

        candidates.Sort(static (a, b) => a.Size != b.Size ? b.Size.CompareTo(a.Size) : a.Place.CompareTo(b.Place));
        var wanted = LakesAt.Select(at => (int.MaxValue, LargestStream(at), Math.Max(at.Y, 0.1f))).ToArray();
        candidates.InsertRange(0, wanted);
        var taken = new bool[side * side];
        var change = new float[side * side];
        var made = 0;
        foreach (var (size, place, depth) in candidates)
        {
            if (made >= Lakes + wanted.Length || size * cell * cell < 400f)
                break;
            var free = true;
            Above(place, filled[place] + 3f * depth, i => free &= !taken[i]);
            if (!free)
                continue;
            if (made++ < wanted.Length)
                wantedAt.Add((int)(place / side * cell / field.Spacing + 0.5f) * field.Side + (int)(place % side * cell / field.Spacing + 0.5f));
            var level = filled[place];
            Above(place, level + 3f * depth, i =>
            {
                taken[i] = true;
                var above = filled[i] - level;
                change[i] = (above < depth ? above - depth : 1.5f * (above - depth)) - above;
            });
        }

        // The line across the valley at the lower end is the one place where the ground would jump.
        var blurred = new float[change.Length];
        for (var pass = 0; pass < 4; pass++)
        {
            var from = change;
            var to = blurred;
            field.For(side, z =>
            {
                for (var x = 0; x < side; x++)
                {
                    var sum = 0f;
                    for (var dz = -1; dz <= 1; dz++)
                        for (var dx = -1; dx <= 1; dx++)
                            sum += from[Math.Clamp(z + dz, 0, side - 1) * side + Math.Clamp(x + dx, 0, side - 1)];
                    to[z * side + x] = sum * (1f / 9f);
                }
            });
            (change, blurred) = (blurred, change);
        }

        var added = TerrainGrids.Resample(field, change, side, field.Side);
        field.ForRows(row =>
        {
            var z = Math.Min((int)(row * field.Spacing / cell + 0.5f), side - 1);
            for (var column = 0; column < field.Side; column++)
            {
                var i = row * field.Side + column;
                // No bed at the height of the sea: the water would run away there.
                field.Heights[i] = Math.Max(field.Heights[i] + added[i], Math.Min(field.Heights[i], SeaMeters + 0.5f));
                chosen[i] = taken[z * side + Math.Min((int)(column * field.Spacing / cell + 0.5f), side - 1)];
            }
        });
        return chosen;

        int LargestStream(Vector3 at)
        {
            var (centerX, centerZ, reach) = ((int)(at.X / cell + 0.5f), (int)(at.Z / cell + 0.5f), (int)(PlaceMeters / cell));
            var best = Math.Clamp(centerZ, 0, side - 1) * side + Math.Clamp(centerX, 0, side - 1);
            for (var z = Math.Max(centerZ - reach, 0); z <= Math.Min(centerZ + reach, side - 1); z++)
                for (var x = Math.Max(centerX - reach, 0); x <= Math.Min(centerX + reach, side - 1); x++)
                    if (drainage.Area[z * side + x] > drainage.Area[best])
                        best = z * side + x;
            return best;
        }

        void Above(int place, float below, Action<int> visit)
        {
            stack.Push(place);
            while (stack.TryPop(out var i))
            {
                visit(i);
                for (var donor = first[i]; donor >= 0; donor = next[donor])
                    if (filled[donor] < below)
                        stack.Push(donor);
            }
        }
    }

    // A hollow that was dug holds water up to where it spills over. All others are filled with soil.
    private static void FillLakes(TerrainField field, TerrainDrainage drainage, bool[] inLake, HashSet<int> wanted)
    {
        var (side, heights, water, flow) = (field.Side, field.Heights, field.Water, field.Flow);
        var filled = drainage.Filled;
        for (var i = 0; i < flow.Length; i++)
            flow[i] = drainage.Area[i] * field.Spacing * field.Spacing;
        var seen = new bool[heights.Length];
        var lake = new List<int>();
        for (var start = 0; start < heights.Length; start++)
        {
            if (seen[start] || filled[start] <= heights[start])
                continue;
            lake.Clear();
            lake.Add(start);
            seen[start] = true;
            var (level, chosen, deepest, through) = (filled[start], 0, 0f, 0f);
            var isWanted = false;
            for (var n = 0; n < lake.Count; n++)
            {
                var i = lake[n];
                (level, deepest, through) = (Math.Min(level, filled[i]), Math.Max(deepest, filled[i] - heights[i]), Math.Max(through, flow[i]));
                chosen += inLake[i] ? 1 : 0;
                isWanted |= wanted.Contains(i);
                var (x, z) = (i % side, i / side);
                Visit(x > 0, i - 1);
                Visit(x < side - 1, i + 1);
                Visit(z > 0, i - side);
                Visit(z < side - 1, i + side);
            }

            var holds = (isWanted || chosen * 2 > lake.Count) && deepest > 0.5f && lake.Count * field.Spacing * field.Spacing > 300f;
            foreach (var i in lake)
            {
                if (holds && heights[i] < level - 0.02f)
                    (water[i], flow[i]) = (level - heights[i], through);
                else
                    heights[i] = filled[i];
            }

            void Visit(bool inside, int i)
            {
                if (!inside || seen[i] || filled[i] <= heights[i])
                    return;
                seen[i] = true;
                lake.Add(i);
            }
        }
    }

    private static (int[] First, int[] Next) Donors(TerrainDrainage drainage)
    {
        var (first, next) = (new int[drainage.Order.Length], new int[drainage.Order.Length]);
        Array.Fill(first, -1);
        for (var i = 0; i < next.Length; i++)
        {
            next[i] = -1;
            if (drainage.Receiver[i] is var to && to != i)
                (next[i], first[to]) = (first[to], i);
        }

        return (first, next);
    }

    /// <summary>Follows the water from the mouths upwards, and makes curves and channels of the largest courses.</summary>
    private sealed class Courses(TerrainField field, TerrainDrainage drainage, RiversAndLakes step)
    {
        private readonly int _side = field.Side;
        private readonly float[] _surface = new float[field.Heights.Length]; // of the rivers laid so far
        private readonly int[] _above = new int[field.Heights.Length]; // the largest donor

        public void Lay()
        {
            Array.Fill(_above, -1);
            Array.Fill(_surface, float.NaN);
            var area = drainage.Area;
            foreach (var i in drainage.Order)
                if (drainage.Receiver[i] is var to && to != i && (_above[to] < 0 || area[i] > area[_above[to]]))
                    _above[to] = i;

            var mouths = new List<int>();
            for (var i = 0; i < area.Length; i++)
                if (Runs(i) && drainage.Receiver[i] is var to && (to == i || !Runs(to) || _above[to] != i))
                    mouths.Add(i);
            mouths.Sort((a, b) => area[a] != area[b] ? area[b].CompareTo(area[a]) : a.CompareTo(b));
            var laid = 0;
            foreach (var mouth in mouths)
            {
                if (laid >= step.Rivers)
                    break;
                field.Cancel.ThrowIfCancellationRequested();
                if (Course(mouth) is not { } river)
                    continue;
                field.Rivers.Add(river);
                laid++;
            }
        }

        private bool Runs(int i) => drainage.Area[i] * field.Spacing * field.Spacing >= step.SourceArea && field.Water[i] <= 0f && field.Heights[i] > step.SeaMeters;

        private Curve3D? Course(int mouth)
        {
            var line = new List<int>();
            for (var i = mouth; i >= 0 && Runs(i); i = _above[i])
                line.Add(i);
            var spacing = field.Spacing;
            if (line.Count * spacing < 60f)
                return null;
            var into = (int)MathF.Ceiling(10f / spacing);
            // It reaches a little into the lake it comes from, and into what it ends in.
            var start = float.PositiveInfinity;
            var above = _above[line[^1]];
            if (above >= 0 && field.Water[above] > 0f)
            {
                start = field.Heights[above] + field.Water[above];
                for (var n = 0; n < into && above >= 0 && field.Water[above] > 0f; n++, above = _above[above])
                    line.Add(above);
            }

            line.Reverse();
            var land = line.Count;
            var end = float.NegativeInfinity;
            var to = drainage.Receiver[mouth];
            if (to != mouth)
            {
                end = field.Water[to] > 0f ? field.Heights[to] + field.Water[to] : field.Heights[to] <= step.SeaMeters ? step.SeaMeters : float.IsNaN(_surface[to]) ? end : _surface[to];
                var still = field.Water[to] > 0f || field.Heights[to] <= step.SeaMeters;
                for (var n = 0; n < (still ? into : 1); n++)
                {
                    line.Add(to);
                    if (drainage.Receiver[to] == to)
                        break;
                    to = drainage.Receiver[to];
                }
            }

            var (x, z) = (new float[line.Count], new float[line.Count]);
            for (var n = 0; n < line.Count; n++)
                (x[n], z[n]) = (line[n] % _side, line[n] / _side);
            // The water went from point to point in eight directions. A river does not.
            var reach = Math.Max((int)MathF.Round(6f / spacing), 1);
            for (var pass = 0; pass < 3; pass++)
                (x, z) = (Even(x, reach), Even(z, reach));

            var (widths, y) = (new float[line.Count], new float[line.Count]);
            var lowest = start;
            for (var n = 0; n < line.Count; n++)
            {
                var drains = drainage.Area[line[n]] * spacing * spacing;
                widths[n] = Math.Clamp(step.Width * 0.006f * MathF.Sqrt(drains), 1.5f, 80f);
                var ground = float.PositiveInfinity;
                var half = (int)MathF.Ceiling((0.5f * widths[n] + 1f) / spacing);
                var (cx, cz) = ((int)MathF.Round(x[n]), (int)MathF.Round(z[n]));
                for (var dz = -half; dz <= half; dz++)
                    for (var dx = -half; dx <= half; dx++)
                        if (dx * dx + dz * dz <= half * half)
                            ground = Math.Min(ground, field.Heights[Math.Clamp(cz + dz, 0, _side - 1) * _side + Math.Clamp(cx + dx, 0, _side - 1)]);
                lowest = n >= land ? Math.Min(lowest, end) : Math.Min(lowest, start < float.PositiveInfinity && n < into ? start : ground - 0.1f);
                y[n] = lowest = Math.Max(lowest, end);
            }

            for (var n = 0; n < line.Count; n++)
                if (float.IsNaN(_surface[line[n]]))
                    _surface[line[n]] = y[n];
            return Cut(line, x, y, z, widths);
        }

        private Curve3D Cut(List<int> line, float[] x, float[] y, float[] z, float[] widths)
        {
            var spacing = field.Spacing;
            var apart = Math.Max((int)MathF.Round(10f / spacing), 1);
            var parts = Math.Max((line.Count - 1) / apart, 1);
            var places = new int[parts + 1];
            var points = new Vector3[parts + 1];
            for (var p = 0; p <= parts; p++)
            {
                var n = places[p] = (int)((long)p * (line.Count - 1) / parts);
                points[p] = new Vector3(x[n] * spacing, y[n], z[n] * spacing);
            }

            var curve = new Curve3D();
            curve.SetSmoothPoints(points, closed: false);
            for (var p = 0; p <= parts; p++)
            {
                // Handles that never point above the next point or below the last, so that the water never climbs between two points either.
                var before = p > 0 ? points[p - 1].Y - points[p].Y : 0f;
                var after = p < parts ? points[p].Y - points[p + 1].Y : 0f;
                var fall = Math.Min(before, after) * (1f / 3f);
                curve.SetPointIn(p, curve.GetPointIn(p) with { Y = fall });
                curve.SetPointOut(p, curve.GetPointOut(p) with { Y = -fall });
                curve.SetPointWidth(p, widths[places[p]]);
                curve.SetPointDepth(p, Depth(widths[places[p]]));
            }

            if (!field.IsMap)
                new RiverTrench(curve).Cut(field, 0, 0, drainage.Area[line[^1]] * spacing * spacing);
            return curve;
        }

        private static float Depth(float width) => Math.Clamp(0.14f * width, 0.35f, 3f);

        private static float[] Even(float[] values, int reach)
        {
            var even = new float[values.Length];
            for (var n = 0; n < values.Length; n++)
            {
                var around = Math.Min(reach, Math.Min(n, values.Length - 1 - n)); // the ends stay
                var sum = 0f;
                for (var other = n - around; other <= n + around; other++)
                    sum += values[other];
                even[n] = sum / (2 * around + 1);
            }

            return even;
        }
    }
}
