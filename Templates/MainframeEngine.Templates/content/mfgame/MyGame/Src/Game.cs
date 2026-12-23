using MainframeEngine;

namespace MyGame;

/// <summary>Where the game starts: MyGame.Desktop hands <see cref="Setup"/> to GameHost, which calls it once before the first frame.</summary>
public static class Game
{
    public static void Setup(GameSetup game)
    {
        // The systems: every class with [System] methods has an AddSystems.
        GameSystems.AddSystems(game.Schedules);
        SpinSystems.AddSystems(game.Schedules);
        CrateSystems.AddSystems(game.Schedules);

        // World resources: one value each, which systems take as Res<T> or ResMut<T>.
        game.World.SetResource(new SaveGame(game.Tree));

        // The level, Assets/Scenes/Main.mfscene, is in the world by now: project.mfproj names it as the main scene.
        // World.Resource<SceneEntities>()["spinner"] finds one of its entities. Other scenes are loaded here, to spawn copies of later.
        game.World.SetResource(new CrateSupply { Crate = ResourceLoader.Load<EntityScene>("Assets/Scenes/Crate.mfscene").Prefab });
    }
}
