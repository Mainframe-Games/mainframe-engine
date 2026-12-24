using MainframeEngine;

namespace Scale;

public static class Game
{
    /// <summary><c>++ --gpu-culling</c>: the GPU culls the pieces (docs/rendering/gpu-scene.md).</summary>
    private const string GpuCulling = "--gpu-culling";

    public static void Setup(GameSetup game)
    {
        CitySystems.AddSystems(game.Schedules);
        if (GameHost.UserArgs.Contains(GpuCulling) && game.Tree.Servers.Render is { } render)
            render.GpuCulling = true;
        City.Build(game.World);
    }
}
