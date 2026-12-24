namespace MainframeEngine;

/// <summary>
/// The debug server of a running game (<c>--debug-port</c>, docs/tools/debug-link.md). It is in <c>MainframeEngine.DevTools</c>, an assembly
/// that only Debug builds of a game carry, so the engine knows it by name.
/// </summary>
internal interface IDebugServer : IDisposable
{
    /// <summary>Answers what clients asked, on the main thread, before the frame that this update is of.</summary>
    void Update();

    /// <summary>Hands the frame's fixed step the input that clients sent; not called for a frame in which the game stands still.</summary>
    void BeforeStep();
}

/// <summary>
/// Hot reload of the game's files (docs/assets/hot-reload.md). It is in <c>MainframeEngine.DevTools</c> as well.
/// </summary>
internal interface IAssetHotReload : IDisposable
{
    /// <summary>Applies what changed on disk, on the main thread, before the frame that this update is of.</summary>
    void Update(float delta);
}

/// <summary>What the host gives the debug server.</summary>
/// <param name="Tree">The running tree.</param>
/// <param name="Settings">The project.</param>
/// <param name="Options">The command line.</param>
/// <param name="Quit">Ends the run after the current frame.</param>
/// <param name="Capture">Saves the next frame to a path, then calls back with its size, or with why it was not saved. Null without a renderer.</param>
/// <param name="Assets">Hot reload; null when nothing is watched.</param>
internal sealed record DebugTarget(
    SceneTree Tree, ProjectSettings Settings, GameHostOptions Options, Action<ExitCode> Quit, Action<string, Action<int, int, string?>>? Capture, IAssetHotReload? Assets);

/// <summary>Finds the debug server.</summary>
internal static class DebugLink
{
    private const string ServerType = "MainframeEngine.DevTools.DebugServer, MainframeEngine.DevTools";

    private const string ReloadType = "MainframeEngine.DevTools.AssetHotReload, MainframeEngine.DevTools";

    /// <summary>
    /// Watches the source folders of the game's files, which Debug builds of its assemblies name (<see cref="UiServerOptions.SourceDirectoriesOf"/>); null for a build
    /// without them or without the DevTools assembly.
    /// </summary>
    public static IAssetHotReload? Watch(SceneTree tree)
    {
        if (Type.GetType(ReloadType) is not { } type)
            return null;
        var folders = UiServerOptions.SourceDirectoriesOf([.. AppDomain.CurrentDomain.GetAssemblies().Where(static a => a != typeof(DebugLink).Assembly)]);
        return folders.Count == 0 ? null : (IAssetHotReload)Activator.CreateInstance(type, tree, folders)!;
    }

    /// <summary>Whether this build of the game carries the debug server.</summary>
    public static bool IsAvailable => Type.GetType(ServerType) is not null;

    /// <summary>Starts to listen when the command line says so.</summary>
    /// <exception cref="System.Net.Sockets.SocketException">The port is taken.</exception>
    public static IDebugServer? Open(DebugTarget target)
    {
        if (target.Options.DebugPort is null)
            return null;
        var type = Type.GetType(ServerType) ?? throw new InvalidOperationException(Missing);
        return (IDebugServer)Activator.CreateInstance(type, target)!;
    }

    /// <summary>What a build without the server says.</summary>
    public const string Missing = "--debug-port needs a Debug build of the game: this one has no MainframeEngine.DevTools (exports never do; -p:MainframeDevTools=true puts it in a Release build).";
}
