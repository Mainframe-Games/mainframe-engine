namespace MainframeEngine;

/// <summary>How an <see cref="InputRebinding"/> ended.</summary>
public enum InputRebindingResult : byte
{
    /// <summary>The player pressed an input, which is the one to bind.</summary>
    Captured,

    /// <summary>The player pressed Backspace or Delete: the action is to have no input there.</summary>
    Cleared,

    /// <summary>The player pressed Escape or gamepad Back, or nothing for <see cref="InputRebinding.TimeoutSeconds"/>, or <see cref="InputRebinding.Cancel"/> was called.</summary>
    Cancelled,
}

/// <summary>
/// "Press a key" for a menu of systems, a resource of the tree's world (docs/engine/ecs.md#input).
/// A system that asks for <c>ResMut&lt;InputRebinding&gt;</c> calls <see cref="Begin"/>, then <see cref="TryTake"/> every frame until it has an answer, and gives that to
/// <see cref="InputMap.Rebind"/>. Neither the UI nor the game sees the input that was pressed. It goes on while the game is paused, as <see cref="Ecs.Schedule.PostUpdate"/> does.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Capture starts on the next frame. Inputs held when <see cref="Begin"/> runs (the click or button that opened it) are
/// ignored until released, and their release goes on to the UI, which saw their press. Key repeats are ignored.</item>
/// <item>Gamepad axes count past 0.6 (the UI's own press threshold); a trigger becomes <c>axis:RightTrigger+</c>. Captured
/// gamepad bindings match any pad (<see cref="InputBinding.Device"/> -1).</item>
/// <item><see cref="ReservedInputs"/> never bind. Escape and gamepad Back cancel, Backspace and Delete clear; the others (F8,
/// the RmlUi debugger; F12, the dev overlay; whatever a game adds) pass through untouched.</item>
/// <item>While capturing, every key, button, axis, wheel and text event is taken (mouse motion is not); afterwards the
/// captured input's repeats and release are taken too.</item>
/// </list>
/// </remarks>
public sealed class InputRebinding
{
    private readonly InputCapture _capture = new();
    private readonly InputState _input;
    private (InputRebindingResult Result, InputBinding Binding)? _answer;

    internal InputRebinding(InputState input)
    {
        _input = input;
        _capture.Captured = binding => _answer = (InputRebindingResult.Captured, binding);
        _capture.Cleared = () => _answer = (InputRebindingResult.Cleared, default);
        _capture.Cancelled = () => _answer = (InputRebindingResult.Cancelled, default);
    }

    /// <summary>It waits for the player.</summary>
    public bool IsCapturing => _capture.IsCapturing;

    /// <summary>The devices that the current or last capture listens to.</summary>
    public InputDeviceClass DeviceClass => _capture.DeviceClass;

    /// <summary>Seconds without a captured input before the capture cancels itself; 0 or less waits forever.</summary>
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

    /// <summary>Waits for an input from the next frame on. What is held now counts only once it is released and pressed again.</summary>
    /// <param name="deviceClass">The devices to listen to.</param>
    public void Begin(InputDeviceClass deviceClass)
    {
        _answer = null;
        _capture.Begin(_input, deviceClass);
    }

    /// <summary>Stops waiting; does nothing when it does not wait.</summary>
    public void Cancel() => _capture.Cancel();

    /// <summary>The answer, once.</summary>
    /// <param name="result">How it ended.</param>
    /// <param name="binding">The input when it is <see cref="InputRebindingResult.Captured"/>.</param>
    /// <returns>False while it waits, and after the answer was taken.</returns>
    public bool TryTake(out InputRebindingResult result, out InputBinding binding)
    {
        (result, binding) = _answer.GetValueOrDefault();
        var has = _answer is not null;
        _answer = null;
        return has;
    }

    internal bool Handle(InputEvent inputEvent) => _capture.Handle(inputEvent);

    internal void Process(double delta) => _capture.Process(delta);
}
