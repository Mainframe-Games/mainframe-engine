using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Scene;

/// <summary><see cref="InputRebinding"/> with synthetic events: what it captures, ignores, passes on and handles.</summary>
public sealed class InputCaptureTests : IDisposable
{
    private readonly InputEventKey _key = new();
    private readonly InputEventMouseButton _mouse = new();
    private readonly InputEventGamepadButton _pad = new();
    private readonly InputEventGamepadAxis _axis = new();
    private readonly SceneTree _tree = new();
    private readonly RecordingUi _ui = new();
    private readonly EventCursor<ActionInput> _game;
    private readonly List<string> _answers = [];

    public InputCaptureTests()
    {
        _tree.Servers.Register(_ui);
        _tree.Input.Map = new InputMap().Bind("jump", "key:F");
        _game = _tree.World.ReadEvents<ActionInput>();
    }

    private InputRebinding Rebinding => _tree.World.Resource<InputRebinding>();

    // What it answered since the last time, and one more that was not taken before the next question.
    private List<string> Answers()
    {
        if (Rebinding.TryTake(out var result, out var binding))
            _answers.Add(result == InputRebindingResult.Captured ? $"captured {binding}" : result.ToString().ToLowerInvariant());
        return _answers;
    }

    public void Dispose() => _tree.Shutdown();

    private bool Key(Key key, bool pressed)
    {
        _key.Key = key;
        _key.Pressed = pressed;
        return _tree.PushInput(_key);
    }

    private bool Mouse(MouseButton button, bool pressed)
    {
        _mouse.Button = button;
        _mouse.Pressed = pressed;
        return _tree.PushInput(_mouse);
    }

    private bool Pad(ButtonName button, bool pressed, int device = 0)
    {
        _pad.Device = device;
        _pad.Button = button;
        _pad.Pressed = pressed;
        return _tree.PushInput(_pad);
    }

    private bool Axis(GamepadAxis axis, Vector2 value, int device = 0)
    {
        _axis.Device = device;
        _axis.Axis = axis;
        _axis.Value = value;
        return _tree.PushInput(_axis);
    }

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
    }

    // Begin, then the frame that starts the capture.
    private void Start(InputDeviceClass deviceClass)
    {
        Answers();
        Rebinding.Begin(deviceClass);
        Tick();
    }

    [Fact]
    public void AKeyIsCapturedAndHandledSoTheUiAndTheGameNeverSeeIt()
    {
        Start(InputDeviceClass.KeyboardMouse);
        Assert.True(Rebinding.IsCapturing);

        Assert.True(Key(Silk.NET.Input.Key.F, true));
        Assert.Equal(["captured key:F"], Answers());
        Assert.False(Rebinding.IsCapturing);
        Assert.True(Key(Silk.NET.Input.Key.F, true));  // a repeat after the capture: still handled
        Assert.True(Key(Silk.NET.Input.Key.F, false)); // and the release
        Assert.Equal(0, _ui.Events);
        Assert.Equal(0, _game.Read().Length);

        Assert.False(Key(Silk.NET.Input.Key.F, true)); // idle again: everything goes on
        Assert.Equal(1, _ui.Events);
        Assert.Equal(1, _game.Read().Length);
    }

    [Fact]
    public void CaptureStartsOnTheNextFrameAndTheOpeningClickIsIgnored()
    {
        // The menu opens the capture on the press (the worst case): its release must not bind "Mouse Left".
        Assert.False(Mouse(MouseButton.Left, true));
        Rebinding.Begin(InputDeviceClass.KeyboardMouse);
        Assert.True(Key(Silk.NET.Input.Key.G, true)); // before the next frame: taken, not captured
        Assert.True(Key(Silk.NET.Input.Key.G, false));
        Tick();
        Assert.False(Mouse(MouseButton.Left, false)); // the release goes where the press went (the UI)
        Assert.Empty(Answers());
        Assert.True(Rebinding.IsCapturing);

        Assert.True(Mouse(MouseButton.Left, true)); // a new click binds
        Assert.Equal(["captured mouse:Left"], Answers());
    }

    [Fact]
    public void AClickThatOpenedTheCaptureOnReleaseIsNotCaptured()
    {
        Mouse(MouseButton.Left, true);
        Mouse(MouseButton.Left, false); // RmlUi's click fires here
        Start(InputDeviceClass.KeyboardMouse);
        Tick(10);

        Assert.Empty(Answers());
        Assert.True(Mouse(MouseButton.Right, true));
        Assert.Equal(["captured mouse:Right"], Answers());
    }

    [Fact]
    public void KeyRepeatsAreIgnored()
    {
        Assert.False(Key(Silk.NET.Input.Key.Enter, true)); // Enter on the focused button opens the capture…
        Start(InputDeviceClass.KeyboardMouse);

        Assert.True(Key(Silk.NET.Input.Key.Enter, true));  // …and keeps repeating: handled (no second click), not captured
        Assert.True(Key(Silk.NET.Input.Key.Enter, true));
        Assert.False(Key(Silk.NET.Input.Key.Enter, false));
        Assert.Empty(Answers());

        Assert.True(Key(Silk.NET.Input.Key.Enter, true)); // pressed again: a real press
        Assert.Equal(["captured key:Enter"], Answers());
    }

    [Fact]
    public void EscapeCancelsAndBackspaceOrDeleteClear()
    {
        Start(InputDeviceClass.KeyboardMouse);
        Assert.True(Key(Silk.NET.Input.Key.Escape, true));
        Assert.True(Key(Silk.NET.Input.Key.Escape, false)); // the menu does not close on the release either
        Start(InputDeviceClass.KeyboardMouse);
        Assert.True(Key(Silk.NET.Input.Key.Backspace, true));
        Start(InputDeviceClass.Gamepad);
        Assert.True(Key(Silk.NET.Input.Key.Delete, true));

        Assert.Equal(["cancelled", "cleared", "cleared"], Answers());
        Assert.Equal(0, _ui.Events);
    }

    [Fact]
    public void GamepadBackCancels()
    {
        Start(InputDeviceClass.Gamepad);
        Assert.True(Pad(ButtonName.Back, true, device: 3));

        Assert.Equal(["cancelled"], Answers());
    }

    [Fact]
    public void TheDebuggerAndOverlayKeysPassThroughAndNeverBind()
    {
        Start(InputDeviceClass.KeyboardMouse);

        Assert.False(Key(Silk.NET.Input.Key.F8, true));
        Assert.False(Key(Silk.NET.Input.Key.F8, false));
        Assert.False(Key(Silk.NET.Input.Key.F12, true));
        Assert.False(Key(Silk.NET.Input.Key.F12, false));
        Assert.Equal(4, _ui.Events);
        Assert.Empty(Answers());
        Assert.True(Rebinding.IsCapturing);
    }

    [Fact]
    public void GamesExtendOrShrinkTheReservedList()
    {
        Rebinding.ReservedInputs.Add(InputBinding.Key(Silk.NET.Input.Key.F1));
        Rebinding.ReservedInputs.Remove(InputBinding.Key(Silk.NET.Input.Key.Delete));
        Start(InputDeviceClass.KeyboardMouse);

        Assert.False(Key(Silk.NET.Input.Key.F1, true)); // the game's help key keeps working
        Assert.Empty(Answers());
        Assert.True(Key(Silk.NET.Input.Key.Delete, true)); // no longer reserved: binds
        Assert.Equal(["captured key:Delete"], Answers());
    }

    [Fact]
    public void EachCaptureTakesOnlyItsDeviceClass()
    {
        Start(InputDeviceClass.KeyboardMouse);
        Assert.True(Pad(ButtonName.A, true));                         // handled, ignored
        Assert.True(Axis(GamepadAxis.RightTrigger, new Vector2(1f, 0f)));
        Assert.Empty(Answers());
        Assert.True(Key(Silk.NET.Input.Key.Space, true));
        Assert.True(Pad(ButtonName.A, false));
        Key(Silk.NET.Input.Key.Space, false);
        Axis(GamepadAxis.RightTrigger, Vector2.Zero);

        Start(InputDeviceClass.Gamepad);
        Assert.True(Key(Silk.NET.Input.Key.Q, true));
        Assert.True(Mouse(MouseButton.Left, true));
        Assert.Single(Answers());
        Assert.True(Pad(ButtonName.Y, true, device: 2)); // any pad's press binds every pad

        Assert.Equal(["captured key:Space", "captured pad:Y"], Answers());
    }

    [Fact]
    public void AxesBindPastTheThresholdAndTriggersBecomePositiveAxes()
    {
        Start(InputDeviceClass.Gamepad);
        Assert.True(Axis(GamepadAxis.LeftStick, new Vector2(0.1f, -0.55f))); // under 0.6: nothing (still handled)
        Assert.Empty(Answers());
        Assert.True(Axis(GamepadAxis.LeftStick, new Vector2(0.65f, -0.8f))); // the stronger direction wins
        Assert.Equal(["captured axis:LeftY-"], Answers());
        Assert.True(Axis(GamepadAxis.LeftStick, new Vector2(0f, -0.9f)));     // still held: handled
        Assert.True(Axis(GamepadAxis.LeftStick, Vector2.Zero));               // back: handled once
        Assert.False(Axis(GamepadAxis.LeftStick, Vector2.Zero));

        Start(InputDeviceClass.Gamepad);
        Assert.True(Axis(GamepadAxis.RightTrigger, new Vector2(0.9f, 0f), device: 1));
        Assert.Equal(["captured axis:LeftY-", "captured axis:RightTrigger+"], Answers());
        Assert.Equal("RT", InputBinding.Parse("axis:RightTrigger+").DisplayName());
    }

    [Fact]
    public void AnAxisHeldWhenTheCaptureOpensIsIgnoredUntilItReturns()
    {
        Assert.False(Axis(GamepadAxis.LeftStick, new Vector2(0f, 1f))); // pushed down to reach the button
        Start(InputDeviceClass.Gamepad);

        Assert.True(Axis(GamepadAxis.LeftStick, new Vector2(0f, 0.95f)));
        Assert.Empty(Answers());
        Assert.True(Axis(GamepadAxis.LeftStick, Vector2.Zero));
        Assert.True(Axis(GamepadAxis.LeftStick, new Vector2(0f, 0.9f))); // pushed again: binds
        Assert.Equal(["captured axis:LeftY+"], Answers());
    }

    [Fact]
    public void TheCaptureTimesOut()
    {
        Rebinding.TimeoutSeconds = 0.5f;
        Start(InputDeviceClass.KeyboardMouse);

        Tick(29); // 0.48 s
        Assert.True(Rebinding.IsCapturing);
        Tick(2);
        Assert.False(Rebinding.IsCapturing);
        Assert.Equal(["cancelled"], Answers());

        Rebinding.TimeoutSeconds = 0f; // waits forever
        Start(InputDeviceClass.KeyboardMouse);
        Tick(600);
        Assert.True(Rebinding.IsCapturing);
    }

    [Fact]
    public void CancelStopsTheCaptureAndCapturingWorksWhilePaused()
    {
        _tree.Paused = true;
        Start(InputDeviceClass.KeyboardMouse);
        Rebinding.Cancel();
        Rebinding.Cancel(); // idle: nothing

        Start(InputDeviceClass.KeyboardMouse);
        Assert.True(Key(Silk.NET.Input.Key.P, true));
        Assert.Equal(["cancelled", "captured key:P"], Answers());
    }

    [Fact]
    public void TextAndWheelEventsAreHandledWhileCapturingButMouseMotionIsNot()
    {
        Start(InputDeviceClass.KeyboardMouse);

        Assert.True(_tree.PushInput(new InputEventText { Character = 'a' })); // a focused text field must not type
        Assert.True(_tree.PushInput(new InputEventMouseWheel { Delta = new Vector2(0, 1) }));
        Assert.False(_tree.PushInput(new InputEventMouseMotion { Position = new Vector2(3, 4) }));
    }

    [Fact]
    public void OnInputDoesNotAllocate()
    {
        var captured = 0;
        void Window()
        {
            for (var i = 0; i < 50; i++)
            {
                Begin(InputDeviceClass.KeyboardMouse);
                Key(Silk.NET.Input.Key.F8, true);
                Key(Silk.NET.Input.Key.F8, false);
                Key(Silk.NET.Input.Key.Unknown, true);
                Pad(ButtonName.A, true);
                Pad(ButtonName.A, false);
                Key(Silk.NET.Input.Key.E, true);
                Key(Silk.NET.Input.Key.E, true);
                Key(Silk.NET.Input.Key.E, false);
                Begin(InputDeviceClass.Gamepad);
                Axis(GamepadAxis.LeftStick, new Vector2(0.2f, 0.1f));
                Mouse(MouseButton.Left, true);
                Mouse(MouseButton.Left, false);
                Axis(GamepadAxis.RightTrigger, new Vector2(1f, 0f));
                Axis(GamepadAxis.RightTrigger, Vector2.Zero);
                Begin(InputDeviceClass.KeyboardMouse);
                Key(Silk.NET.Input.Key.Escape, true);
                Key(Silk.NET.Input.Key.Escape, false);
            }
        }

        void Begin(InputDeviceClass deviceClass)
        {
            if (Rebinding.TryTake(out var result, out _) && result == InputRebindingResult.Captured)
                captured++; // (Start formats a string)
            Rebinding.Begin(deviceClass);
            Tick();
        }

        Window();
        Assert.Equal(0, AllocationGate.SmallestWindow(Window));
        Assert.True(captured > 0);
    }

    private sealed class RecordingUi : IInputServer
    {
        public int Events { get; private set; }

        public bool HandleInput(InputEvent inputEvent)
        {
            Events++;
            return false;
        }

        public void Dispose()
        {
        }
    }
}
