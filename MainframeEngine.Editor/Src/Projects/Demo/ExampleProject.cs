namespace MainframeEngine.Editor;

/// <summary>
/// A downloadable example project, zipped per release by <c>build/package-example.sh</c>: the Demo (one scene per feature)
/// or the Forest and Neon showcases. <see cref="AssetName"/> is both the release asset's name and the folder it is saved to.
/// <see cref="Repository"/> is the GitHub repository whose releases carry it: the Demo's is the engine's, the showcases'
/// is <c>mainframe-engine-showcase</c>, whose releases are tagged with the engine release they run on (ADR 0289).
/// </summary>
public sealed record ExampleProject(string Id, string Title, string Icon, string Repository)
{
    public const string EngineRepository = "Mainframe-Games/mainframe-engine";
    public const string ShowcaseRepository = "Mainframe-Games/mainframe-engine-showcase";

    public static ExampleProject Demo { get; } = new("Demo", "Mainframe Demo", "device-gamepad-2", EngineRepository);

    public static ExampleProject Forest { get; } = new("Forest", "Forest Demo", "mountain", ShowcaseRepository);

    public static ExampleProject Neon { get; } = new("Neon", "Neon Demo", "building-skyscraper", ShowcaseRepository);

    /// <summary>The examples in the Project Manager's download menu, in order.</summary>
    public static IReadOnlyList<ExampleProject> All { get; } = [Demo, Forest, Neon];

    /// <summary><c>MainframeEngine.Demo</c>: the release asset (<c>MainframeEngine.Demo-v1.2.3.zip</c>) and the saved folder.</summary>
    public string AssetName => "MainframeEngine." + Id;

    public static ExampleProject? Find(string id) => All.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));
}
