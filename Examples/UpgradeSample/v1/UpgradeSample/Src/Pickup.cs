using MainframeEngine;

namespace UpgradeSample;

/// <summary>A coin: an area that raises <see cref="Collected"/> and frees itself when the player enters it.</summary>
public sealed class Pickup : Area2D
{
    [Export] public int Value { get; set; } = 1;

    [Signal] public event Action<int>? Collected;

    protected override void OnReady() => BodyEntered += OnBodyEntered;

    private void OnBodyEntered(Node2D body)
    {
        if (body is not Player)
            return;
        Tree!.Servers.Get<AudioServer>()?.PlayOneShot(Sounds.Coin);
        Collected?.Invoke(Value);
        QueueFree();
    }
}
