using System.Text;
using MainframeEngine.Localization;
using MainframeEngine.Serialization;

namespace MainframeEngine.Tests.Localization;

/// <summary>
/// Text of the game's data: <c>[Export(Translatable = true)]</c> registration, when a tree says that the locale changed
/// (<see cref="SceneTree.LocaleChanged"/>), and the font fallback table.
/// </summary>
[Collection(nameof(LocalizationState))]
public sealed class TreeLocalizationTests : IDisposable
{
    private readonly LocaleFixture _fixture = new();

    public TreeLocalizationTests()
    {
        _fixture.AddCatalog("es", LocaleFixture.OneOther, """
            msgid "Back"
            msgstr "Volver"
            """);
        _fixture.Use("en");
    }

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public void TranslatableExportsAreRegistered()
    {
        var label = TypeRegistry.Get(typeof(LocalizedLabel))!;
        Assert.Equal(["Text", "Lines"], label.TranslatableProperties.Select(p => p.Name));
        Assert.True(label.FindProperty("Text")!.Hints.Translatable);
        Assert.False(label.FindProperty("Key")!.Hints.Translatable);
        Assert.Equal(["Text"], TypeRegistry.Get(typeof(DialogueLine))!.TranslatableProperties.Select(p => p.Name));
        Assert.Empty(TypeRegistry.Get(typeof(LocaleFontSet))!.TranslatableProperties);
    }

    [Fact]
    public void ATreeSaysThatTheLocaleChangedAtTheEndOfTheFrame()
    {
        var tree = new SceneTree();
        var shown = Tr._("Back");
        tree.LocaleChanged += () => shown = Tr._("Back");
        var duringTheFrame = "";
        tree.ProcessFrame += () =>
        {
            Tr.SetLocale("es");
            duringTheFrame = shown;
        };

        tree.Tick(new GameTime { DeltaTime = 1 / 60f });

        Assert.Equal(("Back", "Volver"), (duringTheFrame, shown));
        tree.Shutdown();
    }

    [Fact]
    public void AChangeFromAnotherThreadWaitsForTheNextTickAndAClosedTreeSaysNothing()
    {
        var tree = new SceneTree();
        var closed = new SceneTree();
        int events = 0, late = 0;
        tree.LocaleChanged += () => events++;
        closed.LocaleChanged += () => late++;
        closed.Shutdown();
        var thread = new Thread(() => Tr.SetLocale("es"));
        thread.Start();
        thread.Join();
        Assert.Equal(0, events);

        tree.Tick(new GameTime { DeltaTime = 1 / 60f });

        Assert.Equal((1, 0), (events, late));
        tree.Shutdown();
    }

    [Fact]
    public void FontFallbackTableResolvesTheLocaleChain()
    {
        var table = new FontFallbackTable
        {
            DefaultFonts = ["Assets/UI/fonts/Lato-Regular.ttf"],
            Locales =
            [
                new LocaleFontSet { Locale = "ja", Fonts = ["Assets/UI/fonts/NotoSansJP.otf"] },
                new LocaleFontSet { Locale = "zh-Hans", Fonts = ["Assets/UI/fonts/NotoSansSC.otf", "Assets/UI/fonts/Lato-Regular.ttf"] },
                new LocaleFontSet { Locale = "zh", Fonts = ["Assets/UI/fonts/NotoSansTC.otf"] },
            ],
        };

        Assert.Equal(["Assets/UI/fonts/NotoSansJP.otf", "Assets/UI/fonts/Lato-Regular.ttf"], table.Resolve(["ja_JP", "ja", "en"]));
        Assert.Equal(
            ["Assets/UI/fonts/NotoSansSC.otf", "Assets/UI/fonts/Lato-Regular.ttf", "Assets/UI/fonts/NotoSansTC.otf"],
            table.Resolve(LocaleId.Chain("zh_Hans_CN", "en")));
        Assert.Equal(["Assets/UI/fonts/Lato-Regular.ttf"], table.Resolve(["fr", "en"]));

        // It is an ordinary resource (a .mfres file edited in the inspector).
        var info = TypeRegistry.Get(typeof(FontFallbackTable))!;
        Assert.Equal(["ResourceName", "DefaultFonts", "Locales"], info.Properties.Select(p => p.Name));
        Assert.Equal("*.ttf,*.otf", info.FindProperty("DefaultFonts")!.Hints.File);
        Assert.Equal(["ResourceName", "Locale", "Fonts"], TypeRegistry.Get(typeof(LocaleFontSet))!.Properties.Select(p => p.Name));
        Assert.Null(FontFallbackTable.TryLoad(Path.Combine(_fixture.Directory, "missing.mfres")));
    }
}
