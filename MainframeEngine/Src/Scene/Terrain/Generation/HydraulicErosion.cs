using System.Runtime.CompilerServices;
using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>
/// Rain that runs down the land, a drop at a time: it digs where it is fast and much, carries the soil along, and drops it where it slows down. It makes rivers that wind, fans where a
/// valley opens and flat valley floors. Afterwards all of the land drains.
/// </summary>
/// <remarks>
/// <para>The method is that of Nicholas McDonald's SimpleHydrology (https://github.com/weigert/SimpleHydrology, MIT): the drops leave behind how much water passed a place and which way,
/// and later drops are pulled along by it.</para>
/// <para>The drops of one round all see the land as it was before the round, and add what they change up in whole numbers. So any number of workers gives the same land.</para>
/// <para>It needs the whole map, so tiles made one by one do not fit each other: a <see cref="TerrainWorld"/> runs it once for all of them.</para>
/// </remarks>
public sealed class HydraulicErosion : TerrainStep
{
    private const float HeightUnits = 1 << 18, WaterUnits = 1 << 10;

    /// <summary>How much rain falls: drops for each point of its grid.</summary>
    [ExportGroup("Water")]
    [Export(Range = "0,8,0.05")]
    public float Rain { get; set; } = 1f;

    /// <summary>How fast the water digs and drops soil.</summary>
    [Export(Range = "0,1,0.01")]
    public float Strength { get; set; } = 0.4f;

    /// <summary>How much more soil a river carries than a trickle: more digs the valleys deeper.</summary>
    [Export(Range = "0,20,0.1")]
    public float Rivers { get; set; } = 6f;

    /// <summary>How strongly the water keeps to where water ran before, which makes rivers wind.</summary>
    [Export(Range = "0,2,0.01")]
    public float Winding { get; set; } = 0.8f;

    /// <summary>The steepest that the banks stay, in degrees.</summary>
    [Export(Range = "5,80,1")]
    public float SteepestSlope { get; set; } = 46f;

    /// <summary>How round the land gets: 0 leaves sharp crests, 1 soft hills.</summary>
    [Export(Range = "0,4,0.01")]
    public float Softness { get; set; } = 0.6f;

    /// <summary>Metres between two points of the grid that the water runs on. Finer takes much longer.</summary>
    [Export(Range = "0.25,16,0.25")]
    public float CellMeters { get; set; } = 2f;

    /// <summary>How many sizes of rivers there are: each size runs on a grid twice as coarse as the next, and before it.</summary>
    [Export(Range = "1,6,1")]
    public int Sizes { get; set; } = 3;

    /// <summary>The height of the sea: drops end there.</summary>
    [Export]
    public float SeaMeters { get; set; } = -10_000f;

    /// <inheritdoc/>
    public override bool NeedsWholeMap => true;

    /// <inheritdoc/>
    protected internal override void Apply(TerrainField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var length = (field.Side - 1) * field.Spacing;
        var finest = Math.Clamp((int)MathF.Round(length / Math.Max(CellMeters, field.Spacing)) + 1, 3, field.Side);
        // Large rivers on a coarse grid first, then the small ones between them.
        var coarser = Math.Clamp(Sizes, 1, 6) - 1;
        while (coarser > 0 && (finest - 1) >> coarser < 64)
            coarser--;
        float[] change = [];
        TerrainDrainage drainage = null!;
        var (side, cell) = (0, 0f);
        for (; coarser >= 0; coarser--)
        {
            var last = side;
            side = ((finest - 1) >> coarser) + 1;
            cell = length / (side - 1);
            var start = TerrainGrids.Resample(field, field.Heights, field.Side, side);
            var ground = (float[])start.Clone();
            if (last > 0)
            {
                change = TerrainGrids.Resample(field, change, last, side);
                for (var i = 0; i < ground.Length; i++)
                    ground[i] += change[i];
            }

            drainage = new TerrainDrainage(side);
            var water = new Water(field, ground, drainage, side, cell, this);
            water.Run();
            ground = water.Heights;
            for (var i = 0; i < ground.Length; i++)
                ground[i] *= cell;
            drainage.Flood(ground, SeaMeters, field.Cancel, field.Seed | 1u);
            drainage.Breach(ground);
            for (var i = 0; i < ground.Length; i++)
                start[i] = ground[i] - start[i];
            change = start;
        }

        var before = (float[])field.Heights.Clone();
        var washed = TerrainGrids.Resample(field, field.Heights, field.Side, side);
        for (var i = 0; i < washed.Length; i++)
            washed[i] += change[i];
        washed = TerrainGrids.Resample(field, washed, side, field.Side);
        if (field.Side != side)
        {
            // What is finer than the water's grid was there before the water. It stays on the slopes, but not where the water laid down a floor.
            var seen = TerrainGrids.Resample(field, TerrainGrids.Resample(field, before, field.Side, side), side, field.Side);
            var most = 0.3f * cell;
            var across = field.Side;
            field.ForRows(row =>
            {
                var (above, below) = (Math.Max(row - 1, 0) * across, Math.Min(row + 1, across - 1) * across);
                for (var column = 0; column < across; column++)
                {
                    var i = row * across + column;
                    var slopeX = washed[row * across + Math.Min(column + 1, across - 1)] - washed[row * across + Math.Max(column - 1, 0)];
                    var slopeZ = washed[below + column] - washed[above + column];
                    var slope = MathF.Sqrt(slopeX * slopeX + slopeZ * slopeZ) / (2f * field.Spacing);
                    field.Heights[i] = washed[i] + Math.Clamp(before[i] - seen[i], -most, most) * Smooth(0.2f, 0.7f, slope);
                }
            });
            drainage = new TerrainDrainage(across);
        }
        else
        {
            washed.CopyTo(field.Heights, 0);
        }

        drainage.Flood(field.Heights, SeaMeters, field.Cancel);
        var (heights, deposit, flow) = (field.Heights, field.Deposit, field.Flow);
        field.ForRows(row =>
        {
            for (var i = row * field.Side; i < (row + 1) * field.Side; i++)
            {
                heights[i] = drainage.Filled[i];
                deposit[i] = Math.Max(deposit[i] + heights[i] - before[i], 0f);
                flow[i] = drainage.Area[i] * field.Spacing * field.Spacing;
            }
        });
    }

    // Heights and distances are in cells of the grid.
    private sealed class Water
    {
        private readonly TerrainField _rows;
        private readonly HydraulicErosion _step;
        private readonly int _side;
        private readonly float _cell, _sea;
        private readonly float[] _area, _pullX, _pullZ;
        private readonly int[] _dug, _passed, _passedX, _passedZ;
        private readonly TerrainDrainage _drainage;
        private float[] _next;

        public Water(TerrainField rows, float[] metres, TerrainDrainage drainage, int side, float cell, HydraulicErosion step)
        {
            (_rows, _step, _side, _cell, _sea) = (rows, step, side, cell, step.SeaMeters / cell);
            var points = side * side;
            Heights = new float[points];
            for (var i = 0; i < points; i++)
                Heights[i] = metres[i] / cell;
            _drainage = drainage;
            _area = new float[points];
            (_next, _pullX, _pullZ) = (new float[points], new float[points], new float[points]);
            (_dug, _passed, _passedX, _passedZ) = (new int[points], new int[points], new int[points], new int[points]);
        }

        public float[] Heights { get; private set; }

        public void Run()
        {
            const int perRound = 32; // one drop for so many points
            var rounds = (int)MathF.Round(Math.Max(_step.Rain, 0f) * perRound);
            var steepest = Tangent(_step.SteepestSlope);
            var blocks = Math.Max(_side / 8, 1);
            var perBlock = Math.Max(_side * _side / perRound / blocks, 1);
            for (var round = 0; round < rounds; round++)
            {
                if (round % 6 == 0)
                {
                    // Rivers keep their way out open: what they would dam it with, they take along.
                    _drainage.Flood(Heights, _sea, _rows.Cancel, _rows.Seed | 1u);
                    if (round == 0)
                        _drainage.Area.CopyTo(_area, 0);
                    _drainage.Breach(Heights);
                }

                var seed = _rows.Seed + (uint)round * 7919u;
                _rows.For(blocks, block =>
                {
                    for (var drop = 0; drop < perBlock; drop++)
                        Drop(Hash(block, drop, seed));
                });
                Settle(perRound);
                for (var slide = 0; slide < 2; slide++)
                {
                    ThermalErosion.Slide(_rows, Heights, _next, _side, steepest, 0.8f, slide == 0 ? 0.12f * _step.Softness : 0f);
                    (Heights, _next) = (_next, Heights);
                }
            }
        }

        private void Drop(uint random)
        {
            var (jitterX, jitterZ) = Pair(random);
            var last = _side - 1.001f;
            var (x, z) = (jitterX * last, jitterZ * last);
            var (speedX, speedZ, soil, volume) = (0f, 0f, 0f, 1f);
            // Some rock gives way sooner than other.
            var strength = _step.Strength * 0.25f * Math.Clamp(1f + 1.3f * Noise(x * _cell * (1f / 140f), z * _cell * (1f / 140f), _rows.Seed), 0.15f, 2f);
            for (var age = 0; age < 400; age++)
            {
                var (cx, cz) = ((int)x, (int)z);
                var i = cz * _side + cx;
                var (fx, fz) = (x - cx, z - cz);
                var (a, b, c, d) = (Heights[i], Heights[i + 1], Heights[i + _side], Heights[i + _side + 1]);
                var height = Lerp(Lerp(a, b, fx), Lerp(c, d, fx), fz);
                if (height <= _sea)
                    break;
                // Down the slope, on with the speed it has, and along with the water that ran here before.
                speedX = 0.6f * speedX - Lerp(b - a, d - c, fz);
                speedZ = 0.6f * speedZ - Lerp(c - a, d - b, fx);
                var near = i + (fx > 0.5f ? 1 : 0) + (fz > 0.5f ? _side : 0);
                var along = speedX * _pullX[near] + speedZ * _pullZ[near];
                if (along > 0f)
                    (speedX, speedZ) = (speedX + _step.Winding * along * _pullX[near], speedZ + _step.Winding * along * _pullZ[near]);
                var speed = MathF.Sqrt(speedX * speedX + speedZ * speedZ);
                if (speed < 1e-5f)
                    break;
                var (goX, goZ) = (speedX / speed, speedZ / speed);
                Interlocked.Add(ref _passed[near], (int)(volume * WaterUnits));
                Interlocked.Add(ref _passedX[near], (int)(volume * goX * WaterUnits));
                Interlocked.Add(ref _passedZ[near], (int)(volume * goZ * WaterUnits));

                var (toX, toZ) = (x + goX, z + goZ);
                var outside = !(toX >= 0f && toZ >= 0f && toX < last && toZ < last);
                var fall = outside ? 0f : height - HeightAt(toX, toZ);
                var river = _area[near] / (_area[near] + 400f);
                var carries = Math.Max(fall, 0f) * (0.4f + _step.Rivers * river);
                // Uphill it can only fill the hollow it is in.
                var taken = fall < 0f ? -Math.Min(soil, -fall) : strength * (carries - soil);
                soil += taken;
                Dig(i, fx, fz, taken * volume);
                if (outside)
                    return;
                volume *= 0.99f;
                (x, z) = (toX, toZ);
            }
        }

        private float HeightAt(float x, float z)
        {
            var (cx, cz) = ((int)x, (int)z);
            var i = cz * _side + cx;
            return Lerp(Lerp(Heights[i], Heights[i + 1], x - cx), Lerp(Heights[i + _side], Heights[i + _side + 1], x - cx), z - cz);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void Dig(int i, float fx, float fz, float amount)
        {
            amount *= HeightUnits;
            Interlocked.Add(ref _dug[i], (int)(amount * (1f - fx) * (1f - fz)));
            Interlocked.Add(ref _dug[i + 1], (int)(amount * fx * (1f - fz)));
            Interlocked.Add(ref _dug[i + _side], (int)(amount * (1f - fx) * fz));
            Interlocked.Add(ref _dug[i + _side + 1], (int)(amount * fx * fz));
        }

        private void Settle(int perRound)
        {
            _rows.For(_side, z =>
            {
                for (var i = z * _side; i < (z + 1) * _side; i++)
                {
                    // Many drops through one place all saw the same land: together they may not dig or fill more than a step.
                    Heights[i] -= Math.Clamp(_dug[i] / HeightUnits, -0.25f, 0.25f);
                    var passed = _passed[i] / WaterUnits;
                    _area[i] += 0.05f * (passed * perRound - _area[i]);
                    var (x, y) = (_passedX[i] / WaterUnits, _passedZ[i] / WaterUnits);
                    _pullX[i] += 0.1f * (x / (passed + 1f) - _pullX[i]);
                    _pullZ[i] += 0.1f * (y / (passed + 1f) - _pullZ[i]);
                    (_dug[i], _passed[i], _passedX[i], _passedZ[i]) = (0, 0, 0, 0);
                }
            });
        }
    }
}
