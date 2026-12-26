using System.Numerics;
using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>Works out the splat weights of a generated terrain from its <see cref="SurfaceRule"/>s. Like the heights, they are the same on every machine and in every tile.</summary>
internal sealed class TerrainSurfaces
{
    private const float SlopeReach = 1f; // metres beyond a cell that its slope is measured over: what one gully of the smallest size does is no change of ground
    private const float HollowReach = 4f;
    private const float FlowReach = 2f;
    private const float WalkStep = 6f; // metres between two looks up the hill

    private readonly Rule[] _rules;
    private readonly int _slopeReach;
    private readonly int _hollowReach;
    private readonly int _flowReach;
    private readonly int _walkStep;
    private readonly float _spacing;
    private readonly uint _seed;

    public TerrainSurfaces(TerrainRecipe recipe, float spacing)
    {
        (_spacing, _seed) = (spacing, Hash(recipe.Seed, 7919, 0x51AB1E5u));
        _slopeReach = (int)MathF.Round(SlopeReach / spacing);
        _hollowReach = (int)MathF.Round(HollowReach / spacing);
        _flowReach = (int)MathF.Round(FlowReach / spacing);
        _walkStep = Math.Max((int)MathF.Round(WalkStep / spacing), 1);
        var rules = new List<Rule>();
        for (var i = 0; i < recipe.Surfaces.Count; i++)
            if (recipe.Surfaces[i] is { Amount: > 0f } rule)
                rules.Add(new Rule(rule, (uint)i, _walkStep * spacing));
        _rules = [.. rules];
        Apron = Math.Max(Math.Max(_slopeReach, _hollowReach), _flowReach) + 1;
        foreach (var rule in _rules)
            Apron = Math.Max(Apron, rule.Looks * _walkStep + _slopeReach + 1);
        foreach (var rule in _rules)
            Images = Math.Max(Images, rule.Layer / 4 + 1);
    }

    /// <summary>How many points around the terrain the rules read.</summary>
    public int Apron { get; }

    /// <summary>Splat images that the rules need: four layers each.</summary>
    public int Images { get; } = 1;

    /// <summary>The weights for the cells of a terrain in the middle of <paramref name="field"/>, packed as in the splat images. A field smaller than the apron gives its edge again.</summary>
    /// <param name="field">The heights and ridges.</param>
    /// <param name="apron">How many points the field has around the terrain.</param>
    /// <param name="cells">Cells along each side of the terrain.</param>
    public uint[][] Weights(TerrainField field, int apron, int cells)
    {
        var images = new uint[Images][];
        for (var i = 0; i < images.Length; i++)
            images[i] = new uint[cells * cells];
        field.ForRows(row =>
        {
            row -= apron;
            if ((uint)row >= (uint)cells)
                return;
            Span<float> weights = stackalloc float[TerrainData.MaxLayers];
            Span<byte> bytes = stackalloc byte[TerrainData.MaxLayers];
            for (var column = 0; column < cells; column++)
            {
                Cell(field, column + apron, row + apron, weights);
                TerrainData.NormalizeWeights(weights, bytes);
                for (var i = 0; i < images.Length; i++)
                    images[i][row * cells + column] = bytes[i * 4] | (uint)bytes[i * 4 + 1] << 8 | (uint)bytes[i * 4 + 2] << 16 | (uint)bytes[i * 4 + 3] << 24;
            }
        });
        return images;
    }

    private void Cell(TerrainField field, int column, int row, Span<float> weights)
    {
        weights.Clear();
        var (x, z) = (field.X(column) + 0.5f * _spacing, field.Z(row) + 0.5f * _spacing);
        var height = Center(field, column, row);
        var slope = Steepness(field, column, row, _slopeReach, out _, out _);
        var arm = _hollowReach;
        var around = 0.25f * (Center(field, column - arm, row) + Center(field, column + arm, row) + Center(field, column, row - arm) + Center(field, column, row + arm));
        var hollow = arm > 0 ? (around - height) / (arm * _spacing) : 0f;
        var ridge = field.Ridges[Clamp(field, row) * field.Side + Clamp(field, column)];
        var deposit = field.DepositOrNull is { } deposits ? deposits[Clamp(field, row) * field.Side + Clamp(field, column)] : 0f;
        foreach (var rule in _rules)
        {
            var cover = rule.Slope.At(slope) * rule.SlopeLimit.At(slope) * rule.Height.At(height) * rule.HeightLimit.At(height) * rule.Hollow.At(hollow) * rule.Ridge.At(ridge);
            cover *= rule.Deposit.At(deposit);
            if (cover > 0f && rule.LooksForWater)
                cover *= rule.Flow.At(FlowNear(field, column, row));
            if (cover > 0f && rule.BelowCliffs > 0f)
                cover *= 1f - rule.BelowCliffs + rule.BelowCliffs * CliffAbove(field, column, row, rule.Looks);
            if (cover > 0f && rule.PatchScale > 0f)
                cover *= Smooth(rule.PatchEdge - 0.25f, rule.PatchEdge + 0.25f,
                    1.5f * Noise(x * rule.PatchScale, z * rule.PatchScale, _seed + rule.Seed) + 0.4f * Noise(x * rule.PatchScale * 3.7f, z * rule.PatchScale * 3.7f, _seed + rule.Seed + 1));
            if (cover <= 0f)
                continue;
            if (cover < 1f && rule.Ragged > 0f)
            {
                var noise = 0.9f * Noise(x * (1f / 26f), z * (1f / 26f), _seed + rule.Seed + 2) + 0.9f * Noise(x * (1f / 7f), z * (1f / 7f), _seed + rule.Seed + 3);
                var broken = Smooth(0.35f, 0.65f, cover + noise * 0.8f);
                cover = Lerp(cover, cover * (1f - cover) * 4f * (broken - cover) + cover, rule.Ragged);
            }

            cover = Math.Clamp(cover * rule.Amount, 0f, 1f);
            for (var layer = 0; layer < weights.Length; layer++)
                weights[layer] *= 1f - cover;
            weights[rule.Layer] += cover;
        }
    }

    // The bed of a river is wider than the one line of points that its water is counted in.
    private float FlowNear(TerrainField field, int column, int row)
    {
        if (field.FlowOrNull is not { } flow)
            return 0f;
        var most = 0f;
        for (var z = row - _flowReach; z <= row + _flowReach + 1; z++)
            for (var x = column - _flowReach; x <= column + _flowReach + 1; x++)
                most = Math.Max(most, flow[Clamp(field, z) * field.Side + Clamp(field, x)]);
        return most;
    }

    // Goes up the hill from a cell, a few metres at a time, and says how much of a cliff it comes to, and how near.
    private float CliffAbove(TerrainField field, int column, int row, int looks)
    {
        var found = 0f;
        for (var look = 0; look < looks; look++)
        {
            var slope = Steepness(field, column, row, _slopeReach, out var dx, out var dz);
            if (slope < 0.02f)
                break;
            (column, row) = (column + (int)MathF.Round(dx / slope * _walkStep), row + (int)MathF.Round(dz / slope * _walkStep));
            var steep = Smooth(0.75f, 1.1f, Steepness(field, column, row, _slopeReach, out _, out _)); // 37° to 48°
            found = Math.Max(found, steep * (1f - 0.7f * look / looks));
        }

        return found;
    }

    private float Steepness(TerrainField field, int column, int row, int reach, out float dx, out float dz)
    {
        var (left, right, up, down) = (Clamp(field, column - reach), Clamp(field, column + 1 + reach), Clamp(field, row - reach) * field.Side, Clamp(field, row + 1 + reach) * field.Side);
        var (h, side) = (field.Heights, field.Side);
        var (here, below) = (Clamp(field, row) * side, Clamp(field, row + 1) * side);
        var (at, next) = (Clamp(field, column), Clamp(field, column + 1));
        var over = 0.5f / ((1 + 2 * reach) * _spacing);
        dx = (h[here + right] - h[here + left] + h[below + right] - h[below + left]) * over;
        dz = (h[down + at] - h[up + at] + h[down + next] - h[up + next]) * over;
        return MathF.Sqrt(dx * dx + dz * dz);
    }

    private static float Center(TerrainField field, int column, int row)
    {
        var (here, below) = (Clamp(field, row) * field.Side, Clamp(field, row + 1) * field.Side);
        var (at, next) = (Clamp(field, column), Clamp(field, column + 1));
        return 0.25f * (field.Heights[here + at] + field.Heights[here + next] + field.Heights[below + at] + field.Heights[below + next]);
    }

    private static int Clamp(TerrainField field, int index) => Math.Clamp(index, 0, field.Side - 1);

    /// <summary>A range of a rule, as <see cref="Smooth"/> takes it.</summary>
    private readonly struct Limit(float from, float to, bool any)
    {
        private readonly float _from = from;
        private readonly float _to = to == from ? from + 1e-3f : to;
        private readonly bool _any = any;

        public float At(float value) => _any ? 1f : Smooth(_from, _to, value);

        public static Limit Of(Vector2 range) => new(range.X, range.Y, range == Vector2.Zero);

        // Degrees become height over distance once, so that no angle is needed at a point.
        public static Limit OfDegrees(Vector2 range) => new(Tangent(range.X), Tangent(range.Y), range == Vector2.Zero);
    }

    private readonly struct Rule(SurfaceRule rule, uint index, float stepMeters)
    {
        public readonly int Layer = Math.Clamp(rule.Layer, 0, TerrainData.MaxLayers - 1);
        public readonly float Amount = Math.Clamp(rule.Amount, 0f, 1f);
        public readonly Limit Slope = Limit.OfDegrees(rule.Slope);
        public readonly Limit SlopeLimit = Limit.OfDegrees(rule.SlopeLimit);
        public readonly Limit Height = Limit.Of(rule.Height);
        public readonly Limit HeightLimit = Limit.Of(rule.HeightLimit);
        public readonly Limit Hollow = Limit.Of(rule.Hollow);
        public readonly Limit Ridge = Limit.Of(rule.Ridge);
        public readonly Limit Deposit = Limit.Of(rule.Deposit);
        public readonly Limit Flow = Limit.Of(rule.Flow);
        public readonly bool LooksForWater = rule.Flow != Vector2.Zero;
        public readonly float BelowCliffs = Math.Clamp(rule.BelowCliffs, 0f, 1f);
        public readonly int Looks = rule.BelowCliffs > 0f ? Math.Max((int)MathF.Round(rule.CliffMeters / stepMeters), 1) : 0;
        public readonly float PatchScale = rule.PatchMeters > 0f ? 1f / rule.PatchMeters : 0f;
        public readonly float PatchEdge = 0.9f * (1f - 2f * Math.Clamp(rule.PatchShare, 0f, 1f));
        public readonly float Ragged = Math.Clamp(rule.Ragged, 0f, 1f);
        public readonly uint Seed = index * 101u;
    }
}
