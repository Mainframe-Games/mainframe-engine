extern alias DevTools;

using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Tests.TestAssets;
using MainframeEngine.Tests.UI;
using MainframeEngine.UI.Rml;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Debugging;

/// <summary>What developer tools with a window are built on (docs/tools/tool-shell.md, issue #386).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed partial class ToolShellTests : IDisposable
{
    private readonly UiTestTree _ui = new();
    private readonly TestTool _tool;

    public ToolShellTests()
    {
        _tool = new TestTool(_ui.Tree);
        _ui.Tick(2);
    }

    public void Dispose() => _ui.Dispose();

    // A panel at the left with buttons, one of them at the right edge of the window.
    private sealed class TestTool : ToolShell
    {
        public TestTool(SceneTree tree)
            : base("TestTool", "", "mf-test", 100)
        {
            View.Rml = """
                <rml><head>
                <link type="text/rcss" href="/mf-tools/icons.rcss"/><link type="text/rcss" href="/mf-tools/theme.rcss"/>
                <style>
                body { width: 100%; height: 100%; }
                button { position: absolute; top: 40dp; width: 60dp; }
                </style></head>
                <body>
                <button id="play" style="left: 20dp;" data-tooltip="Play (Ctrl+P) — from the start"><span class="icon icon-player-play"></span></button>
                <button id="stop" style="left: 100dp;" data-tooltip="Stop">Stop</button>
                <button id="edge" style="left: 730dp;" data-tooltip="Edge — at the right side of the window, with much to say about it">Edge</button>
                <input type="text" id="name" class="text" style="position: absolute; top: 200dp;"/>
                </body></rml>
                """;
            Present(tree);
        }

        public List<string> Done { get; } = [];

        public ToolPanel Panel { get; private set; } = null!;

        protected override void OnOpened() => Panel = Add(new ToolPanel(this));

        public override void Execute(string command) => Done.Add(command);

        public void Close() => End();
    }

    private sealed class ToolPanel : ToolDocument
    {
        public ToolPanel(ToolShell shell)
            : base(shell, "") => View.Rml = """
                <rml><head><link type="text/rcss" href="/mf-tools/theme.rcss"/></head>
                <body class="panel-doc"><button id="save" data-command="song.save">Save</button><div id="other" style="height: 20dp;">x</div><div class="splitter" id="split"></div></body></rml>
                """;

        public int Loads { get; private set; }

        public int Clicks { get; private set; }

        public List<float> Moves { get; } = [];

        protected override void OnLoaded(RmlDocument document)
        {
            Loads++;
            Place(document.GetElementById("split"), new ToolRect(190, 0, 6, 100));
            ListenToSplitter("split", (x, _) => Moves.Add(x), () => Moves.Add(-1));
            Listen("other", "click", _ => Clicks++);
        }
    }

    private static Vector2 CenterOf(RmlElement element) => new(element.Bounds.X + (element.Bounds.Width / 2), element.Bounds.Y + (element.Bounds.Height / 2));

    private RmlElement Find(string id) => _tool.View.Document.GetElementById(id);

    private void MoveTo(RmlElement element)
    {
        var at = CenterOf(element);
        _ui.Move(at.X, at.Y);
        _ui.Tick();
    }

    private void Click(RmlElement element)
    {
        MoveTo(element);
        var at = CenterOf(element);
        _ui.Button(MouseButton.Left, true, at.X, at.Y);
        _ui.Button(MouseButton.Left, false, at.X, at.Y);
        _ui.Tick();
    }

    private void Press(Key key)
    {
        _ui.Key(key, true);
        _ui.Key(key, false);
        _ui.Tick();
    }

    private void Rest() => _ui.Tick(35); // over half a second

    [Fact]
    public void ATooltipShowsUnderItsElementOnceTheMouseHasRestedAndGoesWithAClick()
    {
        var play = Find("play");
        MoveTo(play);
        _ui.Tick(20);
        Assert.Null(_tool.Tips.Text);

        _ui.Tick(15);
        Assert.Equal("Play (Ctrl+P) — from the start", _tool.Tips.Text);
        Assert.True(_tool.Tips.IsShown);
        var tip = _tool.Tips.Placement;
        Assert.True(tip.Y >= play.Bounds.Y + play.Bounds.Height && tip is { Width: > 40, Height: > 20 }, $"it is at {tip}");

        Click(play);
        _ui.Tick(60);
        Assert.False(_tool.Tips.IsShown); // until the mouse goes elsewhere

        MoveTo(Find("stop"));
        Rest();
        Assert.Equal("Stop", _tool.Tips.Text);
        _ui.Move(400, 500);
        Rest();
        Assert.Null(_tool.Tips.Text);
    }

    [Fact]
    public void ATooltipStaysInTheWindowAndAlsoShowsForTheFocusOfTheKeyboard()
    {
        MoveTo(Find("edge"));
        Rest();
        Assert.True(_tool.Tips.IsShown);
        Assert.True(_tool.Tips.Placement.Right <= _tool.WindowSize.X - ToolTips.Gap + 0.5f, $"it is at {_tool.Tips.Placement}");

        _ui.Move(400, 500);
        _ui.Tick(2);
        Find("name").SetAttribute("data-tooltip", "Name");
        Find("name").Focus(focusVisible: true);
        Rest();
        Assert.Equal("Name", _tool.Tips.Text);
    }

    [Fact]
    public void TheTextOfATooltipHasATitleAKeyAndLines()
    {
        var rml = ToolTips.ToRml("Save (Ctrl+S) — write the song\nSecond line");

        Assert.Contains("<span class=\"tip-title\">Save</span>", rml, StringComparison.Ordinal);
        Assert.Contains(OperatingSystem.IsMacOS() ? ">Cmd+S<" : ">Ctrl+S<", rml, StringComparison.Ordinal);
        Assert.Contains("<div class=\"tip-desc\">write the song</div><div class=\"tip-line\">Second line</div>", rml, StringComparison.Ordinal);
        Assert.Equal("<div class=\"tip-line\">Just text &amp; more</div>", ToolTips.ToRml("Just text & more"));
    }

    [Fact]
    public void FramesWithATooltipAllocateNothing()
    {
        MoveTo(Find("play"));
        _ui.Tick(120);
        Assert.True(_tool.Tips.IsShown);

        Assert.Equal(0, AllocationGate.SmallestWindow(() => _ui.Tick(20)));
    }

    [Fact]
    public void AMenuDoesWhatIsChosenAndClosesOtherwise()
    {
        var closed = 0;
        MenuItem[] items = [MenuItem.Header("Track"), new("Mute", "mute", Icon: "volume-off"), MenuItem.Separator, new("Delete", "delete", "Ctrl+D", Enabled: false)];
        void Open() => _tool.Popup.Show(items, 700, 590, onClose: () => closed++);

        Open();
        _ui.Tick(2);
        Assert.True(_tool.IsDialogOpen);
        var menu = _tool.RectOf(_tool.Popup.Document.GetElementById("menu"));
        Assert.True(menu.Bottom <= 600.5f && menu.Right <= 800.5f, $"it is at {menu}");

        // One that is disabled, and the header, leave it open.
        Click(_tool.Popup.Document.QuerySelector(".disabled"));
        Click(_tool.Popup.Document.QuerySelector(".menu-header"));
        Assert.True(_tool.Popup.Visible);
        Click(_tool.Popup.Document.QuerySelector(".menu-item"));
        Assert.Equal(["mute"], _tool.Done);
        Assert.False(_tool.IsDialogOpen);

        Open();
        _ui.Tick(2);
        _ui.Move(100, 300);
        _ui.Button(MouseButton.Left, true, 100, 300);
        _ui.Button(MouseButton.Left, false, 100, 300);
        Assert.False(_tool.Popup.Visible);

        Open();
        _ui.Tick(2);
        Press(Key.Escape);
        Assert.False(_tool.Popup.Visible);
        Assert.Equal(3, closed);
        Assert.Single(_tool.Done);
    }

    [Fact]
    public void MessagesWaitForEachOtherAndTakeTheKeys()
    {
        var answers = new List<string>();
        void Note(int button, string text) => answers.Add($"{button}:{text}");
        _tool.Message.Show(new MessageRequest { Title = "Rename", Input = "Bass", Buttons = ["Rename", "Cancel"], Callback = Note });
        _tool.Message.Show(new MessageRequest { Title = "Close?", Buttons = ["Save", "Discard", "Cancel"], Callback = Note });
        _ui.Tick(2);

        Assert.Equal("Rename", _tool.Message.Current!.Title);
        _ui.Text('!');
        Press(Key.Enter);
        Assert.Equal("Close?", _tool.Message.Current!.Title);
        Press(Key.Escape);
        Assert.Null(_tool.Message.Current);
        Assert.False(_tool.IsDialogOpen);
        Assert.Equal(["0:!Bass", "2:"], answers);

        _tool.Message.Show(MessageRequest.Error("It did not work."));
        _ui.Tick(2);
        Click(_tool.Message.Document.QuerySelector("button"));
        Assert.Null(_tool.Message.Current);
    }

    [Fact]
    public void AFileIsChosenAndReplacedOnlyWhenThatIsWanted()
    {
        var folder = Path.Combine(_ui.ContentDirectory, "Audio");
        Directory.CreateDirectory(Path.Combine(folder, "Drums"));
        File.WriteAllText(Path.Combine(folder, "Drums", "kick.wav"), "x");
        var chosen = new List<string>();

        _tool.Files.Show(new FilePickerModel(FilePickerMode.Open, folder, ["*.wav"]), "Add a clip", "Add", chosen.Add);
        _ui.Tick(2);
        var rows = _tool.Files.Document.GetElementById("entries").QuerySelectorAll(".list-item");
        Assert.Equal("Drums", Assert.Single(rows).QuerySelector(".entry-name").InnerRml);
        _tool.Files.Activate(0);
        _tool.Files.Select(0);
        _ui.Tick(2);
        Click(_tool.Files.Document.GetElementById("ok"));
        var kick = Path.Combine(folder, "Drums", "kick.wav");
        Assert.Equal([kick], chosen);
        Assert.False(_tool.IsDialogOpen);

        var cancelled = 0;
        _tool.Files.Show(new FilePickerModel(FilePickerMode.Save, Path.Combine(folder, "Drums"), ["*.wav"], "kick"), "Save", "Save", chosen.Add, () => cancelled++);
        _tool.Files.Accept();
        Assert.Single(chosen);
        _tool.Message.Answer(0);
        Assert.Equal([kick, kick], chosen);

        _tool.Files.Show(new FilePickerModel(FilePickerMode.Folder, folder), "Folder", "Choose", chosen.Add, () => cancelled++);
        _ui.Tick(2);
        Press(Key.Escape);
        Assert.Equal((1, 2), (cancelled, chosen.Count));
    }

    [Fact]
    public void ADocumentIsPlacedSaysWhatWasClickedAndListensOnceAfterAReload()
    {
        _tool.Panel.SetRect(new ToolRect(200, 150, 300, 200));
        _ui.Tick(2);
        var body = _tool.Panel.Document.AsElement();
        Assert.Equal(new ToolRect(200, 150, 300, 200), _tool.RectOf(body));

        _tool.Panel.View.Reload();
        _ui.Tick(2);
        Assert.Equal(new ToolRect(200, 150, 300, 200), _tool.RectOf(_tool.Panel.Document.AsElement()));
        Click(_tool.Panel.Document.GetElementById("save"));
        Click(_tool.Panel.Document.GetElementById("other"));
        Assert.Equal(["song.save"], _tool.Done);
        Assert.Equal(1, _tool.Panel.Clicks);
        Assert.True(_tool.Panel.Loads >= 2);

        // The splitter follows the mouse for as long as the button is down.
        var splitter = CenterOf(_tool.Panel.Document.GetElementById("split"));
        _ui.Move(splitter.X, splitter.Y);
        _ui.Button(MouseButton.Left, true, splitter.X, splitter.Y);
        _ui.Move(splitter.X + 30, splitter.Y);
        _ui.Button(MouseButton.Left, false, splitter.X + 30, splitter.Y);
        Assert.Equal([splitter.X + 30, -1f], _tool.Panel.Moves);
    }

    [Fact]
    public void TheKeysThatAreDownAreForgottenWhenTheWindowLosesTheFocus()
    {
        _ui.Key(Key.ControlLeft, true);
        _ui.Key(Key.ShiftRight, true);
        Assert.Equal(ToolModifiers.Command | ToolModifiers.Shift, _tool.Modifiers);
        _ui.Key(Key.ShiftRight, false);
        Assert.Equal(ToolModifiers.Command, _tool.Modifiers);

        _ui.Tree.NotifyWindowFocusChanged(false);
        Assert.Equal(ToolModifiers.None, _tool.Modifiers);
    }

    [Fact]
    public void ClosingTakesEverythingOfItAway()
    {
        _tool.Message.Show(MessageRequest.Error("x"));
        MoveTo(Find("play"));
        _ui.Tick(40);

        _tool.Close();
        _ui.Tick(2);

        Assert.Null(_tool.Screen.Context);
        Assert.Null(_tool.DialogScreen!.Context);
        Assert.False(_ui.Key(Key.Enter, true)); // the game's again
    }

    // A name that is not in the atlas shows nothing, and says so nowhere.
    [Fact]
    public void EveryIconOfTheToolsIsInTheAtlas()
    {
        var assembly = typeof(ToolShell).Assembly;
        string Read(string name)
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
            return reader.ReadToEnd();
        }

        var theme = Defined().Matches(Read("mf-tools/theme.rcss")).Concat(Defined().Matches(Read("mf-tools/icons.rcss"))).Select(static m => m.Groups[1].Value).ToHashSet();
        var folder = Path.Combine(TestPaths.RepositoryRoot(), "MainframeEngine.DevTools");
        var used = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories).Where(static f => Path.GetExtension(f) is ".rml" or ".cs" && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            foreach (Match match in Used().Matches(File.ReadAllText(file)))
            {
                foreach (var name in match.Value.Split(' ').Where(static n => n.StartsWith("icon-", StringComparison.Ordinal)))
                {
                    used++;
                    Assert.True(theme.Contains(name), string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(file)} has {name}, which neither the atlas nor the theme has."));
                }
            }
        }

        Assert.True(used > 10);
    }

    [GeneratedRegex(@"\.(icon-[a-z0-9-]+)")]
    private static partial Regex Defined();

    [GeneratedRegex(@"\bicon icon-[a-z0-9-]+( icon-[a-z0-9-]+)*")]
    private static partial Regex Used();
}
