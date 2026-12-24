using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Water;

/// <summary>G8c.11, ADR 0298: the CPU replica of the ocean's 12 Gerstner waves (<c>include/ocean_waves.slang</c>).</summary>
public sealed partial class OceanWavesTests
{
    private static OceanWaves Sea(Vector3 wind) => new(1.5f, 60f, 0.6f, 60f, wind);

    [Fact]
    public void OceanWavesMatchSignificantHeight()
    {
        var waves = OceanWaves.Under(new WaterMaterial3D { WaveHeight = 1.5f, WindResponse = 1f },
            new SceneEnvironment { WindStrength = 1f });
        double sum = 0, squares = 0;
        const int samples = 10_000;
        var random = new Random(7);
        for (var i = 0; i < samples; i++)
        {
            var p = new Vector2((float)random.NextDouble() * 2000f, (float)random.NextDouble() * 2000f);
            double h = waves.Displacement(p, random.NextDouble() * 60.0).Y;
            sum += h;
            squares += h * h;
        }

        var mean = sum / samples;
        var deviation = Math.Sqrt(squares / samples - mean * mean);
        Assert.InRange(4.0 * deviation, 1.35, 1.65);
    }

    [Fact]
    public void OceanWavesLoopAtShaderClockWrap()
    {
        var waves = Sea(Vector3.UnitX);
        var p = new Vector2(13f, -41f);
        var acrossWrap = MathF.Abs(waves.HeightAt(p, 0.01) - waves.HeightAt(p, SceneTree.ShaderTimePeriod - 0.01));
        var largest = 0f;
        for (var t = 0.0; t < 20.0; t += 0.02)
            largest = MathF.Max(largest, MathF.Abs(waves.HeightAt(p, t + 0.02) - waves.HeightAt(p, t)));
        Assert.True(acrossWrap <= largest, $"the wrap steps {acrossWrap} m, other 20 ms steps at most {largest} m");
    }

    [Fact]
    public void OceanWavesFollowWind()
    {
        static float MeanAngle(OceanWaves w)
        {
            var sum = Vector2.Zero;
            for (var i = 0; i < OceanWaves.Count; i++)
                sum += w.WaveDirection(i);
            return MathF.Atan2(sum.Y, sum.X);
        }

        var towardsX = MeanAngle(Sea(new Vector3(1f, 0f, 0f)));
        var towardsZ = MeanAngle(Sea(new Vector3(0f, 0f, 1f)));
        Assert.Equal(MathF.PI / 2f, towardsZ - towardsX, 3);
    }

    [Fact]
    public void OceanWavesTableMatchesShader()
    {
        var source = File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(), "MainframeEngine", "Assets", "Shaders", "include", "ocean_waves.slang"));
        Assert.Equal(OceanWaves.LengthRatio.ToArray(), Table(source, "kOceanLengthRatio"));
        Assert.Equal(OceanWaves.Direction.ToArray(), Table(source, "kOceanDirection"));
        Assert.Equal(OceanWaves.Phase.ToArray(), Table(source, "kOceanPhase"));
        Assert.Equal(OceanWaves.AmplitudeScale, Constant(source, "kOceanAmplitude"));
        Assert.Equal(OceanWaves.Gravity, Constant(source, "kOceanGravity"));
        Assert.Equal((float)SceneTree.ShaderTimePeriod, Constant(source, "kOceanClockPeriod"));
        Assert.Equal(OceanWaves.Count, OceanWaves.LengthRatio.Length);

        // The amplitude scale is 1 / (4 √(Σ ratioᵢ² / 2)), and the ratios are 0.72ⁱ.
        var squares = 0.0;
        for (var i = 0; i < OceanWaves.Count; i++)
        {
            Assert.Equal(Math.Pow(0.72, i), OceanWaves.LengthRatio[i], 6);
            squares += OceanWaves.LengthRatio[i] * (double)OceanWaves.LengthRatio[i];
        }

        Assert.InRange(Math.Abs(OceanWaves.AmplitudeScale - 1.0 / (4.0 * Math.Sqrt(squares / 2.0))), 0.0, 1e-4);
    }

    [Fact]
    public void FrequenciesAreWholeTurnsPerClockPeriodAndCrestsNeverLoop()
    {
        var waves = new OceanWaves(4f, 60f, 1f, 60f, Vector3.UnitX);
        for (var i = 0; i < OceanWaves.Count; i++)
        {
            var k = 2f * MathF.PI / (60f * OceanWaves.LengthRatio[i]);
            var turns = OceanWaves.Turns(k);
            Assert.Equal(MathF.Round(turns), turns);
            var omega = turns * 2.0 * Math.PI / SceneTree.ShaderTimePeriod;
            Assert.InRange(omega / Math.Sqrt(OceanWaves.Gravity * k), 0.998, 1.002);
        }

        // Choppiness 1: the horizontal map never folds (its Jacobian stays positive along a line through the waves).
        for (var x = 0f; x < 60f; x += 0.01f)
        {
            var a = waves.Displacement(new Vector2(x, 0f), 3.0).X + x;
            var b = waves.Displacement(new Vector2(x + 0.01f, 0f), 3.0).X + x + 0.01f;
            Assert.True(b > a, $"the surface folds at x = {x}");
        }
    }

    [Fact]
    public void HeightInvertsTheHorizontalShift()
    {
        var waves = Sea(new Vector3(1f, 0f, 0.4f));
        var worst = 0f;
        for (var i = 0; i < 400; i++)
        {
            var x0 = new Vector2(i % 20 * 3.7f, i / 20 * 4.1f);
            var d = waves.Displacement(x0, 12.5 + i * 0.1);
            var above = x0 + new Vector2(d.X, d.Z);
            worst = MathF.Max(worst, MathF.Abs(d.Y - waves.HeightAt(above, 12.5 + i * 0.1)));
        }

        Assert.InRange(worst, 0f, 0.005f); // eight fixed-point steps: a few mm, well inside the queries' 5 cm
    }

    [Fact]
    public void ClockPeriodsDivideTheHour()
    {
        Assert.Equal(0f, OceanWaves.ClockPeriodDivisor(0f));
        Assert.Equal(8f, OceanWaves.ClockPeriodDivisor(8f));
        var p = OceanWaves.ClockPeriodDivisor(7.7f);
        Assert.Equal(Math.Round(3600.0 / p), 3600.0 / p, 4);
    }

    [Fact]
    public void ShaderTimeAdvancesAndWraps()
    {
        var tree = new SceneTree(new ServerRegistry());
        try
        {
            tree.AdvanceShaderTime(SceneTree.ShaderTimePeriod - 0.5);
            Assert.Equal(SceneTree.ShaderTimePeriod - 0.5, tree.ShaderTime, 6);
            tree.AdvanceShaderTime(1.0);
            Assert.Equal(0.5, tree.ShaderTime, 6);
        }
        finally
        {
            tree.Shutdown();
            tree.Servers.Dispose();
        }
    }

    private static float[] Table(string source, string name)
    {
        var match = Regex.Match(source, $@"{name}\[\d+\] = \{{([^}}]*)\}}");
        Assert.True(match.Success, $"{name} not found in the shader");
        return [.. match.Groups[1].Value.Split(',').Select(v => float.Parse(v.Trim(), CultureInfo.InvariantCulture))];
    }

    private static float Constant(string source, string name)
    {
        var match = Regex.Match(source, $@"{name} = ([0-9.]+);");
        Assert.True(match.Success, $"{name} not found in the shader");
        return float.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
    }
}
