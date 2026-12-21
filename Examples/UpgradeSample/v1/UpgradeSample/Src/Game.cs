using MainframeEngine;

namespace UpgradeSample;

/// <summary>
/// The scene's root: counts the coins the pickups report, steers every enemy of the "enemies" group at the player, and
/// saves when the last coin is collected.
/// </summary>
public sealed class Game : Node2D
{
    private Hud? _hud;

    /// <summary>Coins collected in this run.</summary>
    [Export] public int Coins { get; set; }

    public int TotalCoins { get; private set; }

    public Player Player { get; private set; } = null!;

    protected override void OnReady()
    {
        Player = GetNode<Player>("Player");
        _hud = GetNode<Hud>("Ui/Hud");
        Player.Hurt += OnPlayerHurt;
        foreach (var child in GetNode("Pickups").Children)
        {
            if (child is not Pickup pickup)
                continue;
            TotalCoins += pickup.Value;
            pickup.Collected += OnCollected;
        }
    }

    protected override void OnPhysicsProcess(float delta)
    {
        var target = Player.GlobalPosition;
        Tree!.CallGroup(Enemy.Group, target, static (node, at) => ((Enemy)node).Chase(at));
    }

    private void OnCollected(int value)
    {
        Coins += value;
        _hud?.Refresh("coins");
        if (Coins >= TotalCoins)
            _ = GetNode<SaveGame>("/root/SaveGame").Save(Coins);
    }

    private void OnPlayerHurt(int health) => _hud?.Refresh("health");
}
