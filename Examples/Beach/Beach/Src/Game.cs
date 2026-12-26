using MainframeEngine;

namespace Beach;

public static class Game
{
    public static void Setup(GameSetup game)
    {
        // The coast and the island have the water of the engine alone.
        if (game.World.Resource<SceneEntities>().Find("camera") is { IsNull: false } camera && game.World.TryGet<CoastWalk>(camera, out var walk))
        {
            CoastSystems.AddSystems(game.Schedules);
            if (walk.Trial)
            {
                game.World.SetResource(new CoastTrial(game.World));
                CoastTrialSystems.AddSystems(game.Schedules);
            }

            if (game.World.Has<Footprints>(camera))
                FootprintSystems.AddSystems(game.Schedules);
            if (game.World.Resource<SceneEntities>().Find("driftwood") is { IsNull: false })
            {
                game.World.SetResource(new DriftwoodStore());
                DriftwoodSystems.AddSystems(game.Schedules);
            }
        }

        if (game.World.Resource<SceneEntities>().Find("water") is not { IsNull: false } entity)
            return;
        WaterSystems.AddSystems(game.Schedules);
        FloatingSystems.AddSystems(game.Schedules);
        var render = game.Tree.Servers.Render ?? throw new InvalidOperationException("The water needs the GPU: run without --headless.");
        var patch = game.World.Get<WaterPatch>(entity);
        // More physics steps in a frame, each as long as ever.
        game.Tree.TimeScale *= patch.Speed;
        game.Tree.PhysicsTicksPerSecond *= patch.Speed;
        game.Tree.MaxPhysicsStepsPerFrame *= patch.Speed;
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
