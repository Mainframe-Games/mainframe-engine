using System.Numerics;

namespace Beach.Tests;

public class FloatingTests
{
    private const float Step = 1f / 60;
    private const float Gravity = 9.81f;

    private static readonly Quaternion s_lying = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f);

    private static Floater Log(float density) => new() { Radius = 0.2f, Length = 3f, Mass = density * MathF.PI * 0.2f * 0.2f * 3f };

    [Theory]
    [InlineData(300f)]
    [InlineData(560f)]
    [InlineData(900f)]
    public void ALogComesToRestAsDeepAsItIsHeavy(float density)
    {
        var log = Log(density);
        var (place, _, _) = Run(log, new Vector3(0f, 1f, 0f), s_lying, new Vector4(0f, 5f, 0f, 0f), 20f);
        Assert.Equal(density / 1025f, Floating.Submerged((0.2f - place.Y) / 0.4f), 0.02f);
    }

    [Fact]
    public void ALogThatStandsUpFallsOver()
    {
        var tilted = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f);
        var (_, rotation, _) = Run(Log(560f), Vector3.Zero, tilted, new Vector4(0f, 5f, 0f, 0f), 30f);
        Assert.True(MathF.Abs(Vector3.Transform(Vector3.UnitY, rotation).Y) < 0.1f);
    }

    [Fact]
    public void TheFlowTakesItAlongButNeverFasterThanItRuns()
    {
        var (_, _, speed) = Run(Log(560f), Vector3.Zero, s_lying, new Vector4(0f, 5f, -2f, 0f), 10f);
        Assert.InRange(speed.X, -2f, -1.5f);
    }

    [Fact]
    public void WithoutWaterNothingHappens()
    {
        var (linear, angular) = (new Vector3(1f, 2f, 3f), Vector3.One);
        var under = Floating.Push(Log(560f), Vector3.Zero, s_lying, new Vector4[Floating.Points], Step, ref linear, ref angular);
        Assert.Equal((0f, new Vector3(1f, 2f, 3f), Vector3.One), (under, linear, angular));
    }

    private static (Vector3 Place, Quaternion Rotation, Vector3 Speed) Run(Floater log, Vector3 place, Quaternion rotation, Vector4 water, float seconds)
    {
        var probes = new Vector4[Floating.Points];
        Array.Fill(probes, water);
        var (linear, angular) = (Vector3.Zero, Vector3.Zero);
        for (var t = 0f; t < seconds; t += Step)
        {
            linear.Y -= Gravity * Step;
            Floating.Push(log, place, rotation, probes, Step, ref linear, ref angular);
            place += linear * Step;
            rotation = Quaternion.Normalize(rotation + new Quaternion(angular, 0f) * rotation * (0.5f * Step));
        }

        return (place, rotation, linear);
    }
}
