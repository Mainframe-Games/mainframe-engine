using MainframeEngine;
using MainframeEngine.UI.Rml;

namespace UpgradeSample;

/// <summary>The HUD: an RmlUi document bound to the game's coins, the player's health and the enemy count.</summary>
public sealed class Hud : UiDocument
{
    private RmlDataModel? _model;
    private Game? _game;

    public Hud()
    {
        Source = "Assets/UI/hud.rml";
        AutoFocus = false;
    }

    protected override void OnReady()
    {
        _game = (Game)Parent!.Parent!;
        _model = CreateDataModel("hud")
            .Bind("coins", this, static h => h._game!.Coins)
            .Bind("total", this, static h => h._game!.TotalCoins)
            .Bind("health", this, static h => h._game!.Player.Health)
            .Bind("enemies", this, static h => h.Tree?.GetNodesInGroup(Enemy.Group).Count ?? 0);
    }

    /// <summary>A bound value changed.</summary>
    public void Refresh(string name) => _model?.Dirty(name);

    protected override void OnProcess(in GameTime gameTime) => _model?.Dirty("enemies");

    protected override void OnExitTree()
    {
        _game = null;
        base.OnExitTree();
    }
}
