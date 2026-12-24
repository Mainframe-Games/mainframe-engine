using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Resources;

/// <summary>
/// A project made before ADR 0249 (<c>.mscene</c>, <c>.mres</c>, <c>x.png.meta</c>, …) does not load before <c>mfe upgrade</c>
/// renamed its files, and running it first breaks nothing. Process-wide loader state, so serial.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class LegacyExtensionTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-legacy-ext", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public LegacyExtensionTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        try
        {
            Directory.Delete(_project, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string ContentPath(string relative) => Path.Combine(_project, AssetDatabase.ContentFolder, relative);

    [Fact]
    public void AScanLeavesAnAssetWithAnOldSidecarAlone()
    {
        File.WriteAllBytes(ContentPath("logo.png"), [0x89, (byte)'P', (byte)'N', (byte)'G']);
        File.WriteAllText(ContentPath("logo.png.meta"), """{ "uid": "tex_0123456789ab" }""");
        File.WriteAllBytes(ContentPath("icon.png"), [0x89, (byte)'P', (byte)'N', (byte)'G']);

        var assets = new AssetDatabase(_project);
        assets.Scan(createMissingMeta: true);

        // A new UID in logo.png.mfmeta would break the references to it, and block the rename of the old sidecar.
        Assert.Equal(["icon.png", "icon.png.mfmeta", "logo.png", "logo.png.meta"],
            Directory.EnumerateFiles(ContentPath("")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.Null(assets.GetUid("Assets/logo.png"));
        Assert.NotNull(assets.GetUid("Assets/icon.png"));
    }

    [Fact]
    public void LoadingAnOldFileNamesTheUpgradeCommand()
    {
        File.WriteAllText(ContentPath("Main.mscene"), "{}");

        var e = Assert.Throws<NotSupportedException>(() => ResourceLoader.Load<EntityScene>("Assets/Main.mscene"));

        Assert.Contains("mfe upgrade", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderOutputsAndProbeDataAreBuildOutputs()
    {
        Assert.True(AssetDatabase.IsBuildOutput("wave.slang.mfspvlock"));
        Assert.True(AssetDatabase.IsBuildOutput("wave.slang.mflayout.json"));
        Assert.True(AssetDatabase.IsBuildOutput("lighting.mfprobes"));
        Assert.False(AssetDatabase.IsBuildOutput("editor_layout.json"));
    }
}
