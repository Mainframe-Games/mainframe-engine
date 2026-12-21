using System.Numerics;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>The character controller: moves with the four move actions, and loses health when an enemy reaches its hurtbox.</summary>
public sealed class Player : CharacterBody2D
{
    [Export] public float Speed { get; set; } = 220f;

    [Export] public int Health { get; set; } = 3;

    /// <summary>An enemy touched the player; the value is the health left.</summary>
    [Signal] public event Action<int>? Hurt;

    protected override void OnReady()
    {
        MotionMode = CharacterMotionMode2D.Floating; // top-down: no floor
        AddToGroup("player");
        GetNode<Area2D>("Hurtbox").BodyEntered += OnHurtboxEntered;
    }

    protected override void OnPhysicsProcess(float delta)
    {
        Velocity = Input.GetVector("move_left", "move_right", "move_up", "move_down") * Speed;
        MoveAndSlide();
    }

    private void OnHurtboxEntered(Node2D body)
    {
        if (body is not Enemy enemy || Health <= 0)
            return;
        enemy.QueueFree();
        Health--;
        Tree!.Servers.Get<AudioServer>()?.PlayOneShot(Sounds.Hit);
        Hurt?.Invoke(Health);
    }
}
