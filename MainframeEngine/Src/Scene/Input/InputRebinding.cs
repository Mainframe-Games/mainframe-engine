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
/// "Press a key" for a menu of systems, a resource of the tree's world: what <see cref="InputRebinder"/> is as a node, with the same rules (docs/engine/ecs.md#input).
/// A system that asks for <c>ResMut&lt;InputRebinding&gt;</c> calls <see cref="Begin"/>, then <see cref="TryTake"/> every frame until it has an answer, and gives that to
/// <see cref="InputMap.Rebind"/>. Neither the UI nor the game sees the input that was pressed. It goes on while the game is paused, as <see cref="Ecs.Schedule.PostUpdate"/> does.
/// </summary>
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

    /// <inheritdoc cref="InputRebinder.TimeoutSeconds"/>
    public float TimeoutSeconds
    {
        get => _capture.TimeoutSeconds;
        set => _capture.TimeoutSeconds = value;
    }

    /// <inheritdoc cref="InputRebinder.ReservedInputs"/>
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

    internal void Process(float delta) => _capture.Process(delta);
}
