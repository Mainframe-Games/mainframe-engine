using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Water;

/// <summary>ADR 0449: what of <see cref="Surf"/> needs no GPU. The water itself is tested by the scenarios of <c>Examples/Beach</c>.</summary>
public class SurfTests
{
    [Fact]
    public void WithoutAGpuThereIsNoWaterAndNoError()
    {
        using var h = new PhysicsHarness3D();
        var tree = h.Tree;
        var surf = tree.World.Spawn(new LocalTransform(), new Surf());

        h.Run(1);

        Assert.Null(tree.World.Resource<Surfs>().Of(surf));
    }

    [Fact]
    public void SettingsThatCannotRunAreBroughtIntoRange()
    {
        var settings = new Surf { Size = 0f, Cells = 0, StepsPerTick = 0, WaveHeight = -1f, Roughness = -1f, DryTime = 0f }.Settings;

        Assert.Equal((1f, 8, 1, 0f, 0f, 0.1f), (settings.Size, settings.Cells, settings.StepsPerTick, settings.WaveHeight, settings.Roughness, settings.DryTime));
    }

    [Fact]
    public void WavesStayBelowTheHeightThatWasAskedFor()
    {
        var highest = 0f;
        for (var i = 0; i < 4000; i++)
        {
            var waves = SurfWaves.At(0.6f, 3f, i * 0.05);
            var height = 0f;
            for (var w = 0; w < SurfWaves.Count; w++)
                height += waves[w].Z * MathF.Sin(waves[w].W);
            highest = MathF.Max(highest, MathF.Abs(height));
        }

        Assert.InRange(highest, 0.1f, 0.6f);
    }

    [Fact]
    public void AnOceanSendsItsOwnWavesInTheAxesOfThePatch()
    {
        const double Time = 1234.5;
        var ocean = new OceanWaves(0.8f, 30f, choppiness: 0f, spreadDegrees: 60f, new Vector3(0.6f, 0f, 0.8f));
        var middle = new Vector2(410f, -95f);
        var across = new Vector2(0.8f, -0.6f);
        Span<Vector4> waves = stackalloc Vector4[OceanWaves.Count];

        ocean.CopyTo(waves, middle, across, Time);

        foreach (var place in new Vector2[] { new(0f, 0f), new(31f, -7f), new(-20f, 28f) })
        {
            var height = 0f;
            foreach (var wave in waves)
                height += wave.Z * MathF.Sin(wave.X * place.X + wave.Y * place.Y + wave.W); // as seaWave in sea_waves.slang
            var inWorld = middle + place.X * across + place.Y * new Vector2(-across.Y, across.X);
            Assert.Equal(ocean.HeightAt(inWorld, Time), height, 0.002f);
        }
    }

    [Fact]
    public void SendingAnOceansWavesAllocatesNothing()
    {
        var ocean = new OceanWaves(0.8f, 30f, choppiness: 0.5f, spreadDegrees: 60f, Vector3.UnitX, macroVariation: 0.3f);
        var waves = new Vector4[OceanWaves.Count];

        var allocated = AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                ocean.CopyTo(waves, Vector2.One, Vector2.UnitX, i);
        });

        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData(3, 0)]
    [InlineData(-3, 0)]
    [InlineData(0, 5)]
    [InlineData(2, -4)]
    [InlineData(-7, 6)]
    [InlineData(40, 40)]
    public void AMoveKeepsTheGroundOfTheCellsThatStay(int x, int z)
    {
        const int Cells = 16;
        var before = new float[Cells * Cells];
        for (var i = 0; i < before.Length; i++)
            before[i] = i;
        var after = (float[])before.Clone();

        Surfs.Shift(after, Cells, x, z);

        for (var toZ = 0; toZ < Cells; toZ++)
            for (var toX = 0; toX < Cells; toX++)
            {
                var (fromX, fromZ) = (toX + x, toZ + z);
                if (fromX is >= 0 and < Cells && fromZ is >= 0 and < Cells)
                    Assert.Equal(before[fromZ * Cells + fromX], after[toZ * Cells + toX]);
            }
    }

    // A slope down along x under a still sea, and a flow along z, as report.comp.slang would send it from a square that has moved.
    private static SurfBody Told(Vector3 place, Vector2 axis, int movedX)
    {
        var report = new SurfReport(cells: 256, cellSize: 0.25f);
        var entries = new Vector4[report.Count];
        entries[0] = new Vector4(movedX, 0f, 0f, 0f);
        for (var i = 1; i < entries.Length; i++)
        {
            var x = ((i - 1) % report.Side * report.Stride + report.Stride / 2 + 0.5f) * 0.25f - 32f;
            entries[i] = new Vector4(0.1f, x * 0.1f, 0f, 1.5f);
        }

        var body = new SurfBody { Report = report };
        body.Put(place, axis, new Vector2(place.X, place.Z) + movedX * 0.25f * axis, 64f);
        report.Take(entries);
        return body;
    }

    [Fact]
    public void AnswersWithTheWaterThatTheGpuTold()
    {
        var place = new Vector3(100f, 3f, -40f);
        var axis = new Vector2(0.6f, 0.8f);
        var body = Told(place, axis, movedX: 16); // 4 m

        var across = new Vector2(-axis.Y, axis.X);
        Vector3 At(float x, float z) => place + new Vector3(x * axis.X + z * across.X, 0f, x * axis.Y + z * across.Y);

        Assert.True(body.TrySample(At(4f + 20f, 7f), out var water));
        Assert.Equal(3.1f, water.SurfaceHeight, 0.001f);
        Assert.Equal(2f, water.ColumnDepth, 0.001f);
        Assert.Equal(1.5f * across.X, water.Flow.X, 0.001f);
        Assert.Equal(1.5f * across.Y, water.Flow.Z, 0.001f);
        Assert.False(body.TrySample(At(4f - 5f, 7f), out _)); // dry
        Assert.False(body.TrySample(At(4f + 33f, 7f), out _)); // outside
        Assert.True(body.IsAsked);
    }

    [Fact]
    public void AnOceanAnswersWithTheSimulatedWaterInsideIt()
    {
        var ocean = new OceanSurface
        {
            Material = new WaterMaterial3D { WaveHeight = 0f },
            Settings = new OceanSettings(0.5f, 16, 2000f, 40f, 1f),
            Surf = Told(Vector3.Zero, Vector2.UnitX, movedX: 0),
        };

        Assert.True(ocean.TrySample(new Vector3(20f, 0f, 0f), out var shallow));
        Assert.Equal((0.1f, 2f), (shallow.SurfaceHeight, MathF.Round(shallow.ColumnDepth, 3)));
        Assert.False(ocean.TrySample(new Vector3(-10f, 0f, 0f), out _)); // dry sand
        Assert.True(ocean.TrySample(new Vector3(500f, 0f, 0f), out var open));
        Assert.Equal((0f, 40f), (open.SurfaceHeight, open.ColumnDepth));
        Assert.True(ocean.TrySample(new Vector3(32f, 0f, 0f), out var side)); // where the simulation begins, it is still the ocean
        Assert.Equal(40f, side.ColumnDepth, 0.01f);
    }
}
