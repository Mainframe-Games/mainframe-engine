using System.Numerics;
using MainframeEngine.DevTools;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>A tool with a window of its own (issue #386): a panel with a picture that the tool draws itself, and a menu over it. The picture grows on <see cref="GrowFrame"/>.</summary>
public sealed class ToolShellScene(HostOptions host) : RenderTestGame(host)
{
    public const uint CheckFrame = 10, GrowFrame = 20, GrownFrame = 28;

    /// <summary>Where the picture is in the panel, in dp.</summary>
    public const int Left = 40, Top = 60;

    private Tool? _tool;

    protected override void LoadScene()
    {
        Show(new Node3D { Name = "Root" });
        _tool = new Tool(Tree);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount == 2)
        {
            _tool!.Popup.Show([MenuItem.Header("Track"), new MenuItem("Play", "play", "Space", Icon: "player-play"), MenuItem.Separator, new MenuItem("Delete", "delete", Enabled: false, Icon: "trash")], 420, 60);
        }

        _tool!.Draw(gameTime.FrameCount < GrowFrame ? new Vector2(200, 100) : new Vector2(300, 200));
    }

    protected override void DisposeScene()
    {
    }

    private sealed class Tool : ToolShell
    {
        private readonly ToolView _view;
        private readonly Blocks _blocks = new();

        public Tool(SceneTree tree)
            : base("ToolShellScene", "", "mf-tools", 100)
        {
            _view = AddView("tool-blocks");
            Screen.ScaleMode = UiScaleMode.Dpi;
            View.Rml = $$"""
                <rml><head><link type="text/rcss" href="/mf-tools/icons.rcss"/><link type="text/rcss" href="/mf-tools/theme.rcss"/></head>
                <body class="panel-doc" style="left: 0dp; top: 0dp; width: 100%; height: 100%;">
                <div class="panel-header"><span class="icon icon-music icon-audio"></span><span class="panel-title">Blocks</span><button class="primary">Bake</button></div>
                <img id="blocks" src="engine://tool-blocks" style="position: absolute; left: {{Left}}dp; top: {{Top}}dp;"/>
                </body></rml>
                """;
            Present(tree);
        }

        protected override void OnOpened() => Draw(new Vector2(200, 100));

        public void Draw(Vector2 size)
        {
            _view.Show(_blocks, size);
            if (View.FindLive("blocks") is not { IsNull: false } image)
                return;
            image.SetProperty("width", RmlText.Dp(size.X)); // it has no size of its own before it was drawn
            image.SetProperty("height", RmlText.Dp(size.Y));
        }
    }

    // A red one at the left, a green outline at the right, and text between.
    private sealed class Blocks : ToolCanvas
    {
        protected override void OnDraw()
        {
            var (w, h) = (ViewSize.X, ViewSize.Y);
            Box(0, 0, 20, h, Rgb(255, 0, 0));
            Outline(w - 21, 1, 20, h - 2, Rgb(0, 255, 0), 2);
            Line(20, h / 2, w - 22, h / 2, Rgb(0, 0, 255), 2);
            Text("Sharp text", 40, 30, 14, Rgb(255, 255, 255));
        }
    }
}
