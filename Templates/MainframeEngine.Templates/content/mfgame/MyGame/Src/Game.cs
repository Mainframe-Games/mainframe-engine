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

        Level.Spawn(game.World);
    }
}
