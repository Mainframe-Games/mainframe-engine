using MainframeEngine;

namespace Beach;

public static class Game
{
    public static void Setup(GameSetup game)
    {
        WaterSystems.AddSystems(game.Schedules);
        if (game.World.Resource<SceneEntities>().Find("water") is not { IsNull: false } entity)
            return;
        var render = game.Tree.Servers.Render ?? throw new InvalidOperationException("The water needs the GPU: run without --headless.");
        var patch = game.World.Get<WaterPatch>(entity);
        if (patch.Trial && render.Vulkan is { } vulkan)
        {
            // Nobody looks closely, and on a software renderer the picture would take most of the time.
            vulkan.AntiAliasing = AntiAliasing.None;
            vulkan.Scaling3DScale = 0.5f;
        }

        var water = new Water(game.World, patch, render);
        game.World.SetResource(water);
        game.Tree.Servers.Register(water); // freed with the servers, before the renderer
    }
}
