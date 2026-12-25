extern alias DevTools;

using DevTools::MainframeEngine.DevTools;

namespace MainframeEngine.Tests.Debugging;

/// <summary>What the file picker of the developer tools lists and takes (docs/tools/tool-shell.md).</summary>
public sealed class FilePickerModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mf-picker").FullName;

    public FilePickerModelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Songs"));
        Directory.CreateDirectory(Path.Combine(_root, "assets"));
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        File.WriteAllText(Path.Combine(_root, "b.wav"), "{}");
        File.WriteAllText(Path.Combine(_root, "A.WAV"), "{}");
        File.WriteAllText(Path.Combine(_root, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(_root, ".hidden.wav"), "{}");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ListsFoldersFirstThenMatchingFilesSortedAndSkipsHiddenEntries()
    {
        var model = new FilePickerModel(FilePickerMode.Open, _root, ["*.wav"]);

        Assert.Equal(["assets", "Songs", "A.WAV", "b.wav"], model.Entries.Select(e => e.Name));
        Assert.True(model.Entries[0].IsDirectory);

        model.ShowHidden = true;
        model.Refresh();
        Assert.Contains(model.Entries, e => e.Name == ".hidden.wav");

        model.Filter = [];
        Assert.Contains(model.Entries, e => e.Name == "notes.txt");
    }

    [Fact]
    public void NavigatesIntoFoldersAndUpAndRejectsMissingFolders()
    {
        var model = new FilePickerModel(FilePickerMode.Open, _root, ["*.wav"]);
        Assert.False(model.Activate(model.Entries.First(e => e.Name == "Songs")));
        Assert.Equal(Path.Combine(_root, "Songs"), model.CurrentDirectory);
        Assert.True(model.Up());
        Assert.Equal(_root, model.CurrentDirectory);

        Assert.False(model.Navigate(Path.Combine(_root, "nope")));
        Assert.Equal(_root, model.CurrentDirectory);
        Assert.Contains("not found", model.Error, StringComparison.Ordinal);

        var fallback = new FilePickerModel(FilePickerMode.Open, Path.Combine(_root, "nope"));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback.CurrentDirectory);
    }

    [Fact]
    public void OpenNeedsAnExistingMatchingFile()
    {
        var model = new FilePickerModel(FilePickerMode.Open, _root, ["*.wav"]);
        Assert.False(model.TryGetResult(out _, out _));
        Assert.Equal("Enter a file name.", model.Error);

        model.Select(model.Entries.First(e => e.Name == "b.wav"));
        Assert.True(model.TryGetResult(out var path, out var exists));
        Assert.Equal(Path.Combine(_root, "b.wav"), path);
        Assert.True(exists);

        model.FileName = "notes.txt";
        Assert.False(model.TryGetResult(out _, out _));
        model.FileName = "missing.wav";
        Assert.False(model.TryGetResult(out _, out _));
        model.FileName = "Songs";
        Assert.False(model.TryGetResult(out _, out _));
        Assert.Contains("folder", model.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveAddsTheDefaultExtensionAndReportsExistingFiles()
    {
        var model = new FilePickerModel(FilePickerMode.Save, _root, ["*.wav"], "Level1");
        Assert.Equal(".wav", model.DefaultExtension);

        Assert.True(model.TryGetResult(out var path, out var exists));
        Assert.Equal(Path.Combine(_root, "Level1.wav"), path);
        Assert.False(exists);

        model.FileName = "b";
        Assert.True(model.TryGetResult(out _, out exists));
        Assert.True(exists); // the dialog asks before replacing

        model.FileName = Path.Combine(_root, "nowhere", "x.wav");
        Assert.False(model.TryGetResult(out _, out _));
    }

    [Fact]
    public void FolderModeListsOnlyFoldersAndReturnsTheChosenOne()
    {
        var model = new FilePickerModel(FilePickerMode.Folder, _root);
        Assert.All(model.Entries, e => Assert.True(e.IsDirectory));
        Assert.True(model.TryGetResult(out var current, out _));
        Assert.Equal(_root, current);
        model.Select(model.Entries.First(e => e.Name == "Songs"));
        Assert.True(model.TryGetResult(out var chosen, out _));
        Assert.Equal(Path.Combine(_root, "Songs"), chosen);
    }

    [Theory]
    [InlineData("level.wav", "*.wav", true)]
    [InlineData("LEVEL.WAV", "*.wav", true)]
    [InlineData("level.mfres", "*.wav", false)]
    [InlineData("a1.png", "a?.png", true)]
    [InlineData("a12.png", "a?.png", false)]
    [InlineData("anything", "*", true)]
    public void GlobsMatchCaseInsensitively(string name, string pattern, bool expected) =>
        Assert.Equal(expected, FilePickerModel.Glob(name, pattern));
}
