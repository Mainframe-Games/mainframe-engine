using MainframeEngine;
using MainframeEngine.Ecs;

namespace UpgradeSample;

/// <summary>A coin: the player's body in its trigger collects it.</summary>
[Component]
public struct Pickup()
{
    public int Value = 1;
}

/// <summary>What the run has come to.</summary>
[Component]
public struct Score
{
    /// <summary>Coins collected.</summary>
    public int Coins;

    /// <summary>Coins that the level has.</summary>
    public int TotalCoins;
}

/// <summary>Where the game starts: UpgradeSample.Desktop hands <see cref="Setup"/> to GameHost, which calls it once before the first frame.</summary>
public static partial class Game
{
    private static readonly StringName s_coins = "coins", s_total = "total", s_health = "health", s_enemies = "enemies";

    public static void Setup(GameSetup game)
    {
        Countdowns.AddSystems(game.Schedules);
        PlayerSystems.AddSystems(game.Schedules);
        EnemySystems.AddSystems(game.Schedules);
        AddSystems(game.Schedules);
        game.World.SetResource(new SaveGame(game.Tree)); // what was an autoload

        // An Animator shows where its clip starts first; the AnimationPlayer had gone one step on by then (docs/upgrade/2.0/sameness.md#pitfalls).
        game.World.Get<Animator>(game.World.Resource<SceneEntities>()["beacon"]).Seek(1.0 / game.Tree.PhysicsTicksPerSecond);
    }

    /// <summary>What was the Collected signal of the pickups: counts the coins, and saves when the last one is collected.</summary>
    [System]
    private static void Collect(
        ref Score score, EventReader<TriggerEntered> entered, Lookup<Pickup> pickups, Lookup<Player> players, ResMut<ServerRegistry> servers, ResMut<SaveGame> save, Commands commands)
    {
        foreach (ref readonly var it in entered)
        {
            if (!pickups.TryGet(it.Trigger, out var pickup) || !players.Has(it.Other))
                continue;
            servers.Value.Get<AudioServer>()?.PlayOneShot(Sounds.Coin);
            commands.Despawn(it.Trigger);
            score.Coins += pickup.Value;
            if (score.Coins >= score.TotalCoins)
                _ = save.Value.Save(score.Coins);
        }
    }

    /// <summary>The HUD shows the coins, the player's health and how many enemies there are.</summary>
    [System(Schedule.PostUpdate)]
    private static void ShowHud(World world, Res<SceneEntities> scene, ResMut<UiPages> pages)
    {
        if (scene.Value.Find("hud") is not { IsNull: false } hud)
            return;
        var values = pages.Value[hud];
        ref readonly var score = ref world.Read<Score>(scene.Value["game"]);
        values.Set(s_coins, score.Coins);
        values.Set(s_total, score.TotalCoins);
        values.Set(s_health, world.Read<Player>(scene.Value["player"]).Health);
        values.Set(s_enemies, world.Query<Enemy>().EntityCount);
    }
}
