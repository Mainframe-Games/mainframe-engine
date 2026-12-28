using System.Diagnostics.CodeAnalysis;

namespace MainframeEngine;

/// <summary>
/// A tool that takes over the picture and the devices of a running game while it is open: edit mode (docs/tools/edit-mode.md). It is in
/// <c>MainframeEngine.DevTools</c>, an assembly that only Debug builds of a game carry, so the engine knows it by name.
/// </summary>
internal interface IEngineTool : IDisposable
{
    /// <summary>It has the devices: the game gets nothing from them.</summary>
    bool IsOpen { get; }

    /// <summary>It is closed, and has to finish something: it gets its <see cref="Update"/> until then.</summary>
    bool IsBusy => false;

    void Open();

    void Close();

    /// <summary>Once a frame while it is open or <see cref="IsBusy"/>, before the tree's tick, also when the game stands still.</summary>
    /// <param name="delta">Real seconds.</param>
    void Update(double delta);

    /// <summary>What a device sent, instead of the game.</summary>
    void HandleInput(InputEvent inputEvent);

    /// <summary>The game is about to end. False keeps it running, because there is something to decide first; the tool ends it itself then.</summary>
    bool MayQuit();
}

/// <summary>Finds edit mode.</summary>
internal static class EditModeLink
{
    private const string ToolType = "MainframeEngine.DevTools.EditMode, MainframeEngine.DevTools";

    /// <summary>Whether this build of the game carries it.</summary>
    public static bool IsAvailable => Find() is not null;

    /// <summary>Makes it, closed; null in a build without.</summary>
    public static IEngineTool? Create(SceneTree tree) => Find() is { } type ? (IEngineTool)Activator.CreateInstance(type, tree)! : null;

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
    private static Type? Find() => Type.GetType(ToolType);
}
