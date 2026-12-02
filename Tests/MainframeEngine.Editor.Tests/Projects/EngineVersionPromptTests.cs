namespace MainframeEngine.Editor.Tests.Projects;

/// <summary>
/// Opening a project whose <c>MainframeEngine</c> package differs from the editor asks first, showing both versions; only
/// Update writes to the project.
/// </summary>
[Collection(nameof(SerialEditor))]
public sealed class EngineVersionPromptTests : IDisposable
{
    private const string Props = "Directory.Build.props";
    private readonly TestProject _project = new();
    private readonly HeadlessEditor _editor = new();

    public EngineVersionPromptTests() => W.Commands.EngineVersion = "1.1.5";

    private EditorWorkspace W => _editor.Workspace;

    public void Dispose()
    {
        _editor.Dispose();
        _project.Dispose();
    }

    [Theory]
    [InlineData(0, "1.1.5", true)] // Update and Open
    [InlineData(1, "1.1.4", true)] // Open Without Updating
    [InlineData(2, "1.1.4", false)] // Cancel
    public void AnOlderProjectAsksWhetherToUpdate(int button, string expectedVersion, bool opens)
    {
        WriteEngineVersion("1.1.4");

        W.Commands.OpenProject(_project.Root);
        _editor.Tick();

        var message = W.Message.Current!;
        Assert.Equal("Update the Engine Package", message.Title);
        Assert.Contains("Project: MainframeEngine 1.1.4", message.Message, StringComparison.Ordinal);
        Assert.Contains("Editor: MainframeEngine 1.1.5", message.Message, StringComparison.Ordinal);
        Assert.Null(W.Session.ProjectRoot); // nothing opens before the answer
        W.Message.Answer(button);
        _editor.Tick(3);

        Assert.Equal(opens ? _project.Root : null, W.Session.ProjectRoot);
        Assert.Equal(expectedVersion, ProjectEngineVersion.Read(_project.Root).Version);
    }

    [Theory]
    [InlineData(0, true)] // Open Anyway
    [InlineData(1, false)] // Cancel
    public void ANewerProjectAsksAndIsNeverDowngraded(int button, bool opens)
    {
        WriteEngineVersion("1.2.0");

        W.Commands.OpenProject(_project.Root);
        _editor.Tick();

        Assert.Equal("Newer Engine Package", W.Message.Current!.Title);
        Assert.Equal(["Open Anyway", "Cancel"], W.Message.Current.Buttons);
        W.Message.Answer(button);
        _editor.Tick(3);

        Assert.Equal(opens ? _project.Root : null, W.Session.ProjectRoot);
        Assert.Equal("1.2.0", ProjectEngineVersion.Read(_project.Root).Version);
    }

    [Fact]
    public void AProjectOnTheEditorsVersionOpensWithoutAsking()
    {
        WriteEngineVersion("1.1.5");

        W.Commands.OpenProject(_project.Root);
        _editor.Tick(3);

        Assert.Null(W.Message.Current);
        Assert.Equal(_project.Root, W.Session.ProjectRoot);
    }

    private void WriteEngineVersion(string version) =>
        _project.Write(Props, $"<Project><PropertyGroup><MainframeEngineVersion>{version}</MainframeEngineVersion></PropertyGroup></Project>\n");
}
