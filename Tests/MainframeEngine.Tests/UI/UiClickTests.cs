using System.Numerics;
using Silk.NET.Input;

namespace MainframeEngine.Tests.UI;

/// <summary>
/// Clicks on the game UI through the engine's real input path (<see cref="InputRouter"/> over a Silk mouse) as SDL
/// delivers them: every event of a frame is pumped first, then dispatched.
/// </summary>
[Collection(nameof(SerialRmlUi))]
public sealed class UiClickTests
{
    [Fact]
    public void AClickLandsWhereItHappenedNotWhereThePointerEndedTheFrame()
    {
        var mouse = new FakeMouse();
        using var ui = new UiTestTree(input: new FakeInputContext(mouse));
        var (doc, x, y) = AddButton(ui);
        using var router = new InputRouter(new FakeInputContext(mouse), ui.Tree);

        // One frame's events: onto the button, click, then away. Silk's IMouse.Position (SDL_GetMouseState) is already
        // where the pointer ended up when the frame dispatches them.
        mouse.Position = new Vector2(700, 550);
        mouse.Move(new Vector2(x, y));
        mouse.Press(MouseButton.Left);
        mouse.Release(MouseButton.Left);
        mouse.Move(new Vector2(700, 550));

        Assert.Equal(1, doc.Clicks);
        Assert.DoesNotContain(ui.Game.Seen, e => e is InputEventMouseButton);
    }

    [Fact]
    public void AGameDragReleasedWhileTheMouseIsCapturedGivesTheMouseBackToTheUi()
    {
        var mouse = new FakeMouse();
        using var ui = new UiTestTree(input: new FakeInputContext(mouse));
        var (doc, x, y) = AddButton(ui);

        Assert.False(ui.Button(MouseButton.Left, true, 700, 550)); // a press on the world: the game's (camera look)
        mouse.Cursor.CursorMode = CursorMode.Raw;                   // the game captures the mouse while it is held
        Assert.False(ui.Button(MouseButton.Left, false, 700, 550));
        mouse.Cursor.CursorMode = CursorMode.Normal;                // and lets it go

        Assert.True(ui.Move(x, y)); // the UI has the mouse again
        Assert.True(ui.Button(MouseButton.Left, true, x, y));
        Assert.True(ui.Button(MouseButton.Left, false, x, y));
        Assert.Equal(1, doc.Clicks);
    }

    private static (HudTestDocument Doc, float X, float Y) AddButton(UiTestTree ui)
    {
        var doc = new HudTestDocument
        {
            Name = "Hud",
            Source = ui.Write("UI/click.rml", UiTestTree.Page("<button id='btn'>Go</button>", "data-model='hud' style='pointer-events: none;'")),
        };
        ui.AddLayer(0, doc);
        ui.Tick();
        var b = doc.GetElementById("btn")!.Bounds;
        return (doc, b.X + 5, b.Y + 5);
    }

    private sealed class FakeInputContext(IMouse mouse) : IInputContext
    {
        public nint Handle => 0;
        public IReadOnlyList<IGamepad> Gamepads => [];
        public IReadOnlyList<IJoystick> Joysticks => [];
        public IReadOnlyList<IKeyboard> Keyboards => [];
        public IReadOnlyList<IMouse> Mice { get; } = [mouse];
        public IReadOnlyList<IInputDevice> OtherDevices => [];

        public event Action<IInputDevice, bool>? ConnectionChanged
        {
            add { }
            remove { }
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeMouse : IMouse
    {
        public string Name => "Fake mouse";
        public int Index => 0;
        public bool IsConnected => true;
        public IReadOnlyList<MouseButton> SupportedButtons => [MouseButton.Left];
        public IReadOnlyList<ScrollWheel> ScrollWheels => [];
        public Vector2 Position { get; set; } // SDL_GetMouseState in Silk's SDL backend
        public ICursor Cursor { get; } = new FakeCursor();
        public int DoubleClickTime { get; set; }
        public int DoubleClickRange { get; set; }

        public event Action<IMouse, MouseButton>? MouseDown;
        public event Action<IMouse, MouseButton>? MouseUp;
        public event Action<IMouse, MouseButton, Vector2>? Click;
        public event Action<IMouse, MouseButton, Vector2>? DoubleClick;
        public event Action<IMouse, Vector2>? MouseMove;
        public event Action<IMouse, ScrollWheel>? Scroll;

        public bool IsButtonPressed(MouseButton btn) => false;

        public void Move(Vector2 position) => MouseMove?.Invoke(this, position);

        public void Press(MouseButton button) => MouseDown?.Invoke(this, button);

        public void Release(MouseButton button) => MouseUp?.Invoke(this, button);

        // Unused by the engine; raised only to keep the analyzers quiet about unused events.
        public void Unused()
        {
            Click?.Invoke(this, MouseButton.Left, default);
            DoubleClick?.Invoke(this, MouseButton.Left, default);
            Scroll?.Invoke(this, default);
        }
    }

    private sealed class FakeCursor : ICursor
    {
        public CursorType Type { get; set; }
        public StandardCursor StandardCursor { get; set; }
        public CursorMode CursorMode { get; set; } = CursorMode.Normal;
        public bool IsConfined { get; set; }
        public int HotspotX { get; set; }
        public int HotspotY { get; set; }
        public Silk.NET.Core.RawImage Image { get; set; }

        public bool IsSupported(CursorMode mode) => true;

        public bool IsSupported(StandardCursor standardCursor) => true;
    }
}
