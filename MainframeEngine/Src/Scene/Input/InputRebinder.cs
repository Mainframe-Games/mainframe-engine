using Silk.NET.Input;

namespace MainframeEngine;

/// <summary>
/// "Press a key" capture for a rebinding menu: <see cref="Begin"/> waits for the next key or mouse button
/// (<see cref="InputDeviceClass.KeyboardMouse"/>) or gamepad button or axis direction (<see cref="InputDeviceClass.Gamepad"/>)
/// and reports it through <see cref="Captured"/>; the menu then calls <see cref="InputMap.Rebind"/>. The node sees input
/// before the game UI (<see cref="Node.InputBeforeUi"/>, ADR 0138) and handles every event it takes, so neither the UI nor
/// the game reacts to the key being bound.
/// </summary>
/// <remarks>
/// <para>Capture rules:</para>
/// <list type="bullet">
/// <item>Capture starts on the next frame. Inputs held when <see cref="Begin"/> runs (the click or button that opened it) are
/// ignored until released, and their release goes on to the UI, which saw their press. Key repeats are ignored.</item>
/// <item>Gamepad axes count past <see cref="AxisThreshold"/> (the UI's own press threshold); a trigger becomes
/// <c>axis:RightTrigger+</c>. Captured gamepad bindings match any pad (<see cref="InputBinding.Device"/> -1).</item>
/// <item><see cref="ReservedInputs"/> never bind. Escape and gamepad Back cancel (<see cref="Cancelled"/>), Backspace and
/// Delete clear (<see cref="Cleared"/>); the others (F8, the RmlUi debugger; F12, the dev overlay; whatever a game adds)
/// pass through untouched.</item>
/// <item>No input for <see cref="TimeoutSeconds"/> cancels.</item>
/// <item>While capturing, every key, button, axis, wheel and text event is handled (mouse motion is not); afterwards the
/// captured input's repeats and release are handled too.</item>
/// </list>
/// <para>The node processes while the tree is paused (<see cref="ProcessMode.Always"/>), since settings menus usually pause
/// the game. <see cref="Node.OnInput"/> allocates nothing.</para>
/// </remarks>
[EditorIcon("keyboard", Family = EditorIconFamily.Logic)]
public sealed class InputRebinder : Node
{
    /// <summary>How far (0..1) an axis must move along a direction to be captured.</summary>
    public const float AxisThreshold = 0.6f;

    private readonly InputCapture _capture = new();

    /// <summary>A node that captures input before the UI and keeps working while the tree is paused.</summary>
    public InputRebinder()
    {
        InputBeforeUi = true;
        ProcessMode = ProcessMode.Always;
        _capture.Captured = binding => Captured?.Invoke(binding);
        _capture.Cleared = () => Cleared?.Invoke();
        _capture.Cancelled = () => Cancelled?.Invoke();
    }

    /// <summary>True from <see cref="Begin"/> until a capture, clear, cancel or timeout.</summary>
    public bool IsCapturing => _capture.IsCapturing;

    /// <summary>The device class the current (or last) capture listens to.</summary>
    public InputDeviceClass DeviceClass => _capture.DeviceClass;

    /// <summary>Seconds without a captured input before the capture cancels itself; 0 or less waits forever.</summary>
    [Export(Range = "0,60,0.5")]
    public float TimeoutSeconds
    {
        get => _capture.TimeoutSeconds;
        set => _capture.TimeoutSeconds = value;
    }

    /// <summary>
    /// Inputs that never bind (matched like <see cref="InputMap.FindConflicts"/>: <c>pad:Back</c> covers every pad). By
    /// default Escape and gamepad Back (cancel), Backspace and Delete (clear), F8 and F12. Games add their own (they pass
    /// through like F8) or remove one to make it bindable.
    /// </summary>
    public List<InputBinding> ReservedInputs => _capture.ReservedInputs;

    /// <summary>The input pressed during a capture, as a binding of the capture's <see cref="DeviceClass"/>.</summary>
    [Signal]
    public event Action<InputBinding>? Captured;

    /// <summary>Backspace or Delete was pressed: the menu clears the slot.</summary>
    [Signal]
    public event Action? Cleared;

    /// <summary>Escape, gamepad Back, <see cref="Cancel"/> or the timeout ended the capture.</summary>
    [Signal]
    public event Action? Cancelled;

    /// <summary>
    /// Starts capturing an input of <paramref name="deviceClass"/> (restarting a capture in progress). Inputs held now are
    /// ignored until released, and capture begins on the next frame.
    /// </summary>
    /// <exception cref="InvalidOperationException">The node is not in a tree.</exception>
    public void Begin(InputDeviceClass deviceClass)
    {
        var input = (Tree ?? throw new InvalidOperationException($"'{Name}' must be inside the tree to capture input.")).Input;
        _capture.Begin(input, deviceClass);
        SetProcess(true);
    }

    /// <summary>Stops a capture in progress and raises <see cref="Cancelled"/>; does nothing when idle.</summary>
    public void Cancel()
    {
        _capture.Cancel();
        SetProcess(IsCapturing);
    }

    protected override void OnReady()
    {
        if (!IsCapturing)
            SetProcess(false);
    }

    // A capture does not survive leaving the tree (nothing would see the inputs' releases).
    protected override void OnExitTree()
    {
        _capture.Reset();
        SetProcess(false);
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        _capture.Process(gameTime.DeltaTime);
        SetProcess(IsCapturing);
    }

    protected override void OnInput(InputEvent inputEvent)
    {
        if (_capture.Handle(inputEvent))
            Tree!.Root.SetInputAsHandled();
        SetProcess(IsCapturing);
    }
}
