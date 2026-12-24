using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace UpgradeSample;

/// <summary>Walks towards the player.</summary>
[Component]
public struct Enemy()
{
    public float Speed = 70f;

    /// <summary>Counted from 0 in the order they came.</summary>
    public int Number;
}

/// <summary>Spawns an enemy on each timeout of its <see cref="Countdown"/>, at a random spot on the arena's right side.</summary>
[Component]
public struct EnemySpawner()
{
    public ResourceHandle<EntityScene> EnemyScene;

    public int Max = 4;

    internal int Spawned;
}

public static partial class EnemySystems
{
    [System(Schedule.FixedUpdate)]
    private static void Chase(ref BodyVelocity2D velocity, in LocalTransform2D place, in Enemy enemy, Lookup<LocalTransform2D> places, Res<SceneEntities> scene)
    {
        var to = places[scene.Value["player"]].Translation - place.Translation;
        velocity.Linear = to.LengthSquared() > 1f ? Vector2.Normalize(to) * enemy.Speed : Vector2.Zero;
    }

    [System]
    [After(typeof(Countdowns), "Count")]
    private static void Spawn(in Countdown countdown, ref EnemySpawner spawner, Commands commands)
    {
        if (!countdown.TimedOut || spawner.Spawned >= spawner.Max || spawner.EnemyScene.Value is not { } scene)
            return;
        var enemy = commands.Spawn(scene.Prefab, new LocalTransform2D(new Vector2(260f + GameRandom.NextSingle() * 120f, GameRandom.NextSingle() * 360f - 180f)));
        commands.Add(enemy, new Enemy { Number = spawner.Spawned++ });
        commands.Add(enemy, default(WithScene));
    }
}
