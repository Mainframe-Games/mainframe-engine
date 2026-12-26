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
        var water = new Water(game.World, game.World.Get<WaterPatch>(entity), render);
        game.World.SetResource(water);
        game.Tree.Servers.Register(water); // freed with the servers, before the renderer
    }
}
