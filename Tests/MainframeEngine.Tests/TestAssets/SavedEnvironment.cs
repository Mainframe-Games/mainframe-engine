using System.Text;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.TestAssets;

/// <summary>A <see cref="SceneEnvironment"/> written to the text of a scene of entities, and read back.</summary>
internal static class SavedEnvironment
{
    public static string ToJson(SceneEnvironment environment)
    {
        using var world = new World();
        return Encoding.UTF8.GetString(EntityScene.FromWorld(world, environment: environment).ToJson());
    }

    public static SceneEnvironment Parse(string json) => EntityScene.Parse(Encoding.UTF8.GetBytes(json)).Environment!;

    public static SceneEnvironment Copy(SceneEnvironment environment) => Parse(ToJson(environment));
}
