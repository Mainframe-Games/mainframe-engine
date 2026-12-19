using MainframeEngine;

namespace Demo.Tests;

/// <summary>Every recording the Demo ships has a licence row in <c>Assets/Audio/SOURCES.md</c>.</summary>
public sealed class DemoAudioSourcesTests
{
    [Fact]
    public void EveryRecordingHasALicenceRow()
    {
        var folder = ContentPaths.Resolve("Assets/Audio");
        var sources = File.ReadAllText(Path.Combine(folder, "SOURCES.md"));
        string[] audio = [".ogg", ".wav", ".mp3", ".flac"];
        var recordings = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(file => audio.Contains(Path.GetExtension(file).ToLowerInvariant()))
            .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'))
            .ToList();

        Assert.NotEmpty(recordings);
        var missing = recordings.Where(file => !sources.Contains($"| `{file}` |", StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, "Add a row to Assets/Audio/SOURCES.md for: " + string.Join(", ", missing));
    }
}
