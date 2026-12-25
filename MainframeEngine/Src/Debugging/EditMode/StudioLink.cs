using System.Diagnostics.CodeAnalysis;

namespace MainframeEngine;

/// <summary>
/// Studio, where songs are made (docs/audio/daw.md). It is in <c>MainframeEngine.Studio.Daw</c>, which comes with the package <c>MainframeEngine.Studio</c>, to Debug builds of the games
/// that have it.
/// </summary>
internal interface IStudio : IEngineTool
{
    /// <summary>Opens a song, with Studio if it is closed.</summary>
    /// <param name="path">The file, or its path in the project.</param>
    /// <param name="view">What of it to show, as <c>--music-view</c> has it; null for its start.</param>
    void OpenSong(string path, string? view = null);
}

/// <summary>Finds Studio.</summary>
internal static class StudioLink
{
    private const string ToolType = "MainframeEngine.Studio.Daw.StudioTool, MainframeEngine.Studio.Daw";

    /// <summary>What a build without it says.</summary>
    public const string Missing = "--music needs a Debug build of a game with the package MainframeEngine.Studio, which `mfe add studio` adds (docs/audio/daw.md).";

    /// <summary>Whether this build of the game carries it.</summary>
    public static bool IsAvailable => Find() is not null;

    /// <summary>Makes it, closed; null in a build without.</summary>
    public static IStudio? Create(SceneTree tree) => Find() is { } type ? (IStudio)Activator.CreateInstance(type, tree)! : null;

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)]
    private static Type? Find() => Type.GetType(ToolType);
}
