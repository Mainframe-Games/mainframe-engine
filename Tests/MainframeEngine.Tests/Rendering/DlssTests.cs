using System.Runtime.CompilerServices;
using MainframeEngine.Cli;

namespace MainframeEngine.Tests.Rendering;

/// <summary>DLSS without an NVIDIA card (docs/rendering/post-processing.md#dlss): where its files are looked for, and how they get there.</summary>
public sealed class DlssTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mf-dlss-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Folder(string name, bool complete)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        File.WriteAllText(Path.Combine(folder, DlssFiles.Library), "");
        if (complete)
            File.WriteAllText(Path.Combine(folder, DlssFiles.Shim), "");
        return folder;
    }

    [Fact]
    public void AGamesOwnFilesComeBeforeTheMachines()
    {
        var user = Folder("user", complete: true);
        Assert.Equal(user, DlssFiles.Find(null, _root, user));
        Folder("dlss", complete: false); // the library without the shim
        Assert.Equal(user, DlssFiles.Find("", _root, user));
        var shipped = Folder("dlss", complete: true);
        Assert.Equal(shipped, DlssFiles.Find(null, _root, user));

        var other = Folder("other", complete: true);
        Assert.Equal(other, DlssFiles.Find(other, _root, user));
        Assert.Null(DlssFiles.Find("off", _root, user));
        Assert.Null(DlssFiles.Find(Path.Combine(_root, "nowhere"), _root, user));
    }

    [Fact]
    public void WithoutTheLicenceNothingIsDownloaded()
    {
        var output = new StringWriter();
        Assert.Equal(2, AddDlss.Install(Path.Combine(_root, "in"), accepted: false, again: false, _ => throw new InvalidOperationException("a download"), output));
        Assert.Contains("--accept-license", output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(_root, "in")));
    }

    [Fact]
    public void AWrongFileInstallsNothing()
    {
        var target = Folder("in", complete: true); // an older one
        var before = Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories);
        var error = Assert.Throws<InputException>(() => AddDlss.Install(target, accepted: true, again: true, _ => [1, 2, 3], new StringWriter()));
        Assert.Contains("SHA-256", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, Directory.GetFileSystemEntries(_root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void TheStructsAreTheShims()
    {
        Assert.Equal(28, Unsafe.SizeOf<MfDlss.CreateDesc>());
        Assert.Equal(32, Unsafe.SizeOf<MfDlss.ImageDesc>());
        Assert.Equal(160, Unsafe.SizeOf<MfDlss.EvaluateDesc>());
    }

    [Fact]
    public void AGameHasOneIdForNvidia()
    {
        Assert.Equal(DlssUpscaler.ProjectId("Forest"), DlssUpscaler.ProjectId("Forest"));
        Assert.NotEqual(DlssUpscaler.ProjectId("Forest"), DlssUpscaler.ProjectId("Neon"));
        Assert.True(Guid.TryParse(DlssUpscaler.ProjectId("Forest"), out _));
    }
}
