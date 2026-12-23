using MainframeEngine;

namespace UpgradeSample;

/// <summary>The game's sounds: placeholders rendered with <c>mfe sfx render</c>.</summary>
internal static class Sounds
{
    public static AudioStream Coin { get; } = new() { ResourceName = "Coin", File = "Assets/Audio/coin.wav" };

    public static AudioStream Hit { get; } = new() { ResourceName = "Hit", File = "Assets/Audio/hit.wav" };
}
