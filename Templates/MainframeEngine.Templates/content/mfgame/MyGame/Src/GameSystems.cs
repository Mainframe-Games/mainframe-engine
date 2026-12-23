using MainframeEngine;
using MainframeEngine.Ecs;

namespace MyGame;

public static partial class GameSystems
{
    /// <summary>The "quit" action (project.mfproj "input") ends the game.</summary>
    [System]
    private static void Quit(Res<InputState> input, ResMut<GameExit> exit, Res<SaveGame> save)
    {
        if (!input.Value.IsActionJustPressed("quit"))
            return;
        save.Value.SaveNow();
        exit.Value.Quit();
    }
}
