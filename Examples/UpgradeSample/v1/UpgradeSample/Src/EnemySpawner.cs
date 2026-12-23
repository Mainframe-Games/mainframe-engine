using System.Numerics;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>Instantiates <see cref="EnemyScene"/> on each timeout of its Timer child, at a random spot on the arena's right side.</summary>
public sealed class EnemySpawner : Node2D
{
    private int _spawned;

    [Export] public PackedScene? EnemyScene { get; set; }

    [Export] public int Max { get; set; } = 4;

    protected override void OnReady() => GetNode<MainframeEngine.Timer>("Timer").Timeout += Spawn;

    private void Spawn()
    {
        if (EnemyScene is null || _spawned >= Max)
            return;
        var enemy = (Enemy)EnemyScene.Instantiate();
        enemy.Name = $"Enemy{_spawned++}";
        enemy.Position = new Vector2(260f + GameRandom.NextSingle() * 120f, GameRandom.NextSingle() * 360f - 180f);
        AddChild(enemy);
    }
}
