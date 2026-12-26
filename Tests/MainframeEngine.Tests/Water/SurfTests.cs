using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Water;

/// <summary>ADR 0447: what of <see cref="Surf"/> needs no GPU. The water itself is tested by the scenarios of <c>Examples/Beach</c>.</summary>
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
}
