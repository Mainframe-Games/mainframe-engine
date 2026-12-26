using System.Numerics;

namespace MainframeEngine.Tests.Water;

public class BuoyancyTests
{
    private const float Step = 1f / 60f;
    private const float Gravity = 9.81f;

    private static readonly Quaternion s_lying = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f);
    private static readonly WaterSample s_still = new(0f, 5f, Vector3.Zero);

    [Theory]
    [InlineData(300f)]
    [InlineData(560f)]
    [InlineData(900f)]
    public void ALogComesToRestAsDeepAsItIsHeavy(float density)
    {
        var (place, _, _) = Run(density, new Vector3(0f, 1f, 0f), s_lying, s_still, 20f);
        Assert.Equal(density / Buoyancy.WaterDensity, Buoyancy.Submerged((0.2f - place.Y) / 0.4f), 0.02f);
    }

    [Fact]
    public void ALogHeavierThanWaterSinks()
    {
        var (place, _, _) = Run(1400f, Vector3.Zero, s_lying, s_still, 5f);
        Assert.True(place.Y < -2f);
    }

    [Fact]
    public void ALogThatStandsUpFallsOver()
    {
        var (_, rotation, _) = Run(560f, Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f), s_still, 30f);
        Assert.True(MathF.Abs(Vector3.Transform(Vector3.UnitY, rotation).Y) < 0.1f);
    }

    [Fact]
    public void TheFlowTakesItAlongButNeverFasterThanItRuns()
    {
        var (_, _, speed) = Run(560f, Vector3.Zero, s_lying, s_still with { Flow = new Vector3(-2f, 0f, 0f) }, 10f);
        Assert.InRange(speed.X, -2.001f, -1.5f);
    }

    [Theory]
    [InlineData(2f)]
    [InlineData(20f)]
    public void WaterStopsAFastFallWithoutThrowingItBack(float drag)
    {
        var body = LogAt(560f, new Vector3(0f, -1f, 0f), s_lying);
        var (linear, angular) = (new Vector3(0f, -30f, 0f), Vector3.Zero);
        Buoyancy.Push(body, Everywhere(s_still), Gravity, drag, Step, ref linear, ref angular);
        Assert.InRange(linear.Y, -30f, 1f);
        Assert.InRange(angular.Length(), 0f, 1e-4f);
    }

    [Fact]
    public void WithoutWaterNothingHappens()
    {
        var (linear, angular) = (new Vector3(1f, 2f, 3f), Vector3.One);
        var under = Buoyancy.Push(LogAt(560f, Vector3.Zero, s_lying), Everywhere(default), Gravity, 1f, Step, ref linear, ref angular);
        Assert.Equal((0f, new Vector3(1f, 2f, 3f), Vector3.One), (under, linear, angular));
    }

    [Fact]
    public void TheAxesOfASquareTurnPlacesAndSpeedsAlike()
    {
        var body = new SurfPress(new Vector3(11f, 2f, 20f), 0.3f, new Vector3(12f, 2f, 20f), Vector3.UnitX, Vector3.UnitY);
        var within = body.Within(new Vector3(10f, 1f, 20f), new Vector2(0f, 1f)); // its x runs along the world's z
        Assert.Equal(new Vector3(0f, 1f, -1f), within.From);
        Assert.Equal(new Vector3(0f, 1f, -2f), within.To);
        Assert.Equal(-Vector3.UnitZ, within.Speed);
        Assert.Equal(Vector3.UnitY, within.Spin);
    }

    private static WaterSample[] Everywhere(WaterSample water) => [.. Enumerable.Repeat(water, Buoyancy.Points)];

    private static Buoyancy.Body LogAt(float density, Vector3 place, Quaternion rotation)
    {
        var half = Vector3.Transform(new Vector3(0f, 1.5f, 0f), rotation);
        return new Buoyancy.Body(place - half, place + half, 0.2f, density * MathF.PI * 0.2f * 0.2f * 3f, place);
    }

    private static (Vector3 Place, Quaternion Rotation, Vector3 Speed) Run(float density, Vector3 place, Quaternion rotation, WaterSample water, float seconds)
    {
        var (linear, angular) = (Vector3.Zero, Vector3.Zero);
        for (var t = 0f; t < seconds; t += Step)
        {
            linear.Y -= Gravity * Step;
            Buoyancy.Push(LogAt(density, place, rotation), Everywhere(water), Gravity, 1f, Step, ref linear, ref angular);
            place += linear * Step;
            rotation = Quaternion.Normalize(rotation + new Quaternion(angular, 0f) * rotation * (0.5f * Step));
        }

        return (place, rotation, linear);
    }
}
