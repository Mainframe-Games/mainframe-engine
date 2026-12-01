namespace MainframeEngine.Editor.Tests.Projects;

/// <summary>
/// #222: opening a project in the editor writes nothing to it — no <c>.mfmeta</c> sidecars for its assets or for files that
/// appear while it is open, and an older <c>project.mfproj</c> is migrated in memory only (its pack key unsaved).
/// </summary>
[Collection(nameof(SerialEditor))]
public sealed class OpenWritesNothingTests : IDisposable
{
    private readonly TestProject _project = new();
    private HeadlessEditor? _editor;

    public void Dispose()
    {
        _editor?.Dispose();
        _project.Dispose();
    }

    [Fact]
    public void OpeningAnOlderCodeFirstProjectLeavesItsFilesAsTheyWere()
    {
        const string older = """{ "format": 5, "name": "Workflow", "mainScene": "Assets/Scenes/Main.mfscene" }""";
        File.WriteAllText(_project.Abs(ProjectSettings.FileName), older);
        _project.Write("Assets/UI/hud.rml", "<rml><body/></rml>");
        File.WriteAllBytes(_project.Abs("Assets/UI/logo.png"), [0x89, 0x50, 0x4E, 0x47]);
        var before = Snapshot();

        _editor = new HeadlessEditor(configure: o => o with { InitialProject = _project.Root });
        _editor.Tick(3);

        Assert.Equal(_project.Root, _editor.Workspace.Session.ProjectRoot);
        Assert.True(_editor.Workspace.Session.Project!.PackKeyUnsaved); // migrated and keyed in memory only
        Assert.Equal(before, Snapshot());

        // A file that appears while the editor is open (the game or a script wrote it) is indexed without a sidecar.
        File.WriteAllBytes(_project.Abs("Assets/UI/new.png"), [0x89, 0x50, 0x4E, 0x47]);
        Assert.True(WaitUntil(() => _editor.Workspace.FileSystem.Files?.Find("Assets/UI/new.png") is not null), "The watcher never saw the file.");
        Assert.Equal(before, Snapshot().Where(p => !p.StartsWith("Assets/UI/new.png#", StringComparison.Ordinal)));
    }

    // Every file under the project (except the editor's own .mainframe state), with a hash of its bytes.
    private List<string> Snapshot() =>
    [
        .. Directory.EnumerateFiles(_project.Root, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(_project.Root, f).Replace('\\', '/'))
            .Where(p => !p.StartsWith(".mainframe/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(p => $"{p}#{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(_project.Abs(p))))}"),
    ];

    private bool WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                return false;
            _editor!.Tick();
            Thread.Sleep(10);
        }

        return true;
    }
}
