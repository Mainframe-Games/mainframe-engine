using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// What a game of systems starts from: <see cref="GameHost.Run(string[], Action{GameSetup}, System.Reflection.Assembly[])"/> hands it over once, after the input
/// map, the player's settings, the autoloads and a start scene of entities are in place, and before anything of the game runs. The game adds its systems and fills its
/// world (docs/engine/project-and-gamehost.md#a-game-of-systems).
/// </summary>
public sealed class GameSetup
{
    internal GameSetup(SceneTree tree, ProjectSettings settings)
    {
        Tree = tree;
        Settings = settings;
    }

    /// <summary>The world the game's entities live in.</summary>
    public World World => Tree.World;

    /// <summary>The game's systems: <c>GameSystems.AddSystems(game.Schedules)</c>.</summary>
    public Schedules Schedules => Tree.Schedules;

    /// <summary>The project's settings.</summary>
    public ProjectSettings Settings { get; }

    /// <summary>The scene tree the world stands beside, for what is still a node (UI, 2D drawing).</summary>
    public SceneTree Tree { get; }
}

/// <summary>
/// The world resource a system stops the game with, and lets it go on: <see cref="SceneTree.Paused"/>. While it is paused, <see cref="Ecs.Schedule.FixedUpdate"/> and
/// <see cref="Ecs.Schedule.Update"/> do not run. <see cref="Ecs.Schedule.PostUpdate"/> does, so a pause menu's system belongs there.
/// </summary>
public struct GamePause
{
    /// <summary>The game stands still.</summary>
    public bool Paused;
}

/// <summary>
/// The world resource a system ends the game with: <c>static void Leave(Res&lt;InputState&gt; input, ResMut&lt;GameExit&gt; exit)</c> calls
/// <see cref="Quit"/>, and the game quits as with <see cref="SceneTree.Quit"/>.
/// </summary>
public struct GameExit
{
    /// <summary>The process's exit code; null while the game goes on.</summary>
    public int? Code;

    /// <summary>Ends the game after this frame.</summary>
    /// <param name="code">The process's exit code.</param>
    public void Quit(int code = 0) => Code = code;
}

/// <summary>
/// The world resource a system opens the engine's <see cref="SettingsMenu"/> with, and closes it: <see cref="Open"/> also says whether the menu is open, since the player closes
/// it too. While it is, the game is paused if <see cref="Options"/> say so.
/// </summary>
public struct SettingsScreen
{
    /// <summary>The menu is open.</summary>
    public bool Open;

    /// <summary>How the menu is built, from the next time it opens; null for all of it, over a paused game. A game's setup sets it.</summary>
    public SettingsMenuOptions? Options;
}

/// <summary>
/// The world resource a system goes to another scene with: <c>static void Play(EventReader&lt;UiAction&gt; actions, ResMut&lt;NextScene&gt; next)</c> sets
/// <see cref="Path"/>, and the tree changes to it as with <see cref="SceneTree.ChangeSceneToFile"/>, once the process callbacks of the frame, or of the next one, are done.
/// </summary>
public struct NextScene
{
    /// <summary>The path or UID of the scene to go to, of entities or of nodes; null for staying in this one.</summary>
    public string? Path;

    /// <summary>
    /// Read it on a worker, behind the project's loading screen, as <see cref="SceneTree.ChangeSceneToFileAsync"/> does: for a scene that takes longer than a frame. Without it the
    /// scene is read at once.
    /// </summary>
    public bool WithLoadingScreen;
}
