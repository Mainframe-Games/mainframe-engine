using MainframeEngine;

namespace Scale;

public static class Game
{
    /// <summary><c>++ --gpu-culling</c>: the GPU culls the pieces (docs/rendering/gpu-scene.md).</summary>
    private const string GpuCulling = "--gpu-culling";

    /// <summary><c>++ --occlusion-culling</c>: it also leaves out what is behind something else.</summary>
    private const string OcclusionCulling = "--occlusion-culling";

    public static void Setup(GameSetup game)
    {
        CitySystems.AddSystems(game.Schedules);
        if (game.Tree.Servers.Render is { } render)
        {
            render.OcclusionCulling = GameHost.UserArgs.Contains(OcclusionCulling);
            render.GpuCulling = render.OcclusionCulling || GameHost.UserArgs.Contains(GpuCulling);
        }

        City.Build(game.World);
        Land.Build(game.World);
    }
}
