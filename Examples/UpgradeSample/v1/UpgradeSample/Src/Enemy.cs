using System.Numerics;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>An enemy body. It has no behaviour of its own: <see cref="Game"/> steers every node of the "enemies" group.</summary>
public sealed class Enemy : CharacterBody2D
{
    public const string Group = "enemies";

    [Export] public float Speed { get; set; } = 70f;

    protected override void OnReady()
    {
        MotionMode = CharacterMotionMode2D.Floating;
        AddToGroup(Group);
    }

    public void Chase(Vector2 target)
    {
        var to = target - GlobalPosition;
        Velocity = to.LengthSquared() > 1f ? Vector2.Normalize(to) * Speed : Vector2.Zero;
        MoveAndSlide();
    }
}
