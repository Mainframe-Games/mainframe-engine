using MainframeEngine;
using MainframeEngine.Ecs;

namespace UpgradeSample;

/// <summary>Moves with the four move actions, and loses health when an enemy reaches its <see cref="Hurtbox"/>.</summary>
[Component]
public struct Player()
{
    public float Speed = 220f;

    public int Health = 3;
}

/// <summary>On the trigger around the player, which is attached to it.</summary>
[Component]
public struct Hurtbox : ITag;

public static partial class PlayerSystems
{
    private const string Left = "move_left", Right = "move_right", Up = "move_up", Down = "move_down";

    [System(Schedule.FixedUpdate)]
    private static void Walk(ref BodyVelocity2D velocity, in Player player, Res<InputState> input) =>
        velocity.Linear = input.Value.GetVector(Left, Right, Up, Down) * player.Speed;

    /// <summary>What was a handler of the hurtbox's BodyEntered.</summary>
    [System]
    [With(typeof(Hurtbox))]
    private static void Hurt(
        Entity entity, in Parent parent, EventReader<TriggerEntered> entered, LookupMut<Player> players, Lookup<Enemy> enemies, ResMut<ServerRegistry> servers, Commands commands)
    {
        ref var player = ref players[parent.Value];
        foreach (ref readonly var it in entered)
        {
            if (it.Trigger != entity || !enemies.Has(it.Other) || player.Health <= 0)
                continue;
            commands.Despawn(it.Other);
            player.Health--;
            servers.Value.Get<AudioServer>()?.PlayOneShot(Sounds.Hit);
        }
    }
}
