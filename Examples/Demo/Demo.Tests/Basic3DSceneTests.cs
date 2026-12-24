using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class Basic3DSceneTests() : SceneTest("basic_3d")
{
    [Fact]
    public void TheSwitchesTurnTheSunAndTheLampsOffAndOn()
    {
        Assert.Equal((1.8f, 2.5f, 18f, 15f), Energies());
        Panel.Set("sun", false);
        Tick();
        Assert.Equal((0f, 2.5f, 18f, 15f), Energies());
        Panel.Set("sun", true);
        Panel.Set("lamps", false);
        Tick();
        Assert.Equal((1.8f, 0f, 0f, 0f), Energies());
    }

    [Fact]
    public void TheCameraCirclesUnlessItIsHeld()
    {
        var start = Read<LocalTransform>("camera").Translation;
        Tick(10);
        var there = Read<LocalTransform>("camera").Translation;
        Assert.NotEqual(start, there);
        Panel.Set("paused", true);
        Tick(10);
        Assert.InRange((Read<LocalTransform>("camera").Translation - there).Length(), 0f, 0.05f);
    }

    [Fact]
    public void TheModelStaysAReferenceInTheFile() =>
        Assert.Contains("Assets/Models/TestModel/test_model.gltf", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, DemoScenes.ById("basic_3d")!.Path)));

    private (float Sun, float Blue, float Warm, float Mint) Energies() =>
        (Read<DirectionalLightSource>("sun").Energy, Read<OmniLightSource>("blue").Energy, Read<SpotLightSource>("warm spot").Energy, Read<SpotLightSource>("mint spot").Energy);
}
