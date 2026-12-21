using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// G1g.1: clip-free walking rendered. The skinned character climbs a 15° ramp, a robot of node joints walks the flat and
/// (G1g.2b) a second character climbs stairs, all driven by <see cref="ProceduralLocomotion3D"/>, under a shadowing sun;
/// planted feet sit on their surfaces, a climber's whole sole on its tread.
/// </summary>
public class ProceduralWalkTests
{
    [Fact]
    public void ProceduralWalkersOnFlatAndRampMatchGolden()
    {
        var result = HostRunner.Run("procedural-walk", Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "procedural-walk"),
            "--capture", ProceduralWalkScene.WalkFrame.ToString(System.Globalization.CultureInfo.InvariantCulture), "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, ProceduralWalkScene.WalkFrame);
    }
}
