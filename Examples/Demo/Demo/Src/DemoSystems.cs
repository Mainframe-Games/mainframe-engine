using MainframeEngine;

namespace Demo;

/// <summary>The systems of the scenes that are made of entities. Each does something only while its scene is open.</summary>
public static class DemoSystems
{
    /// <summary>What Demo.Desktop hands to <see cref="GameHost"/>.</summary>
    public static void Setup(GameSetup game) => AddTo(game.Tree);

    public static void AddTo(SceneTree tree)
    {
        AnimationSystems.AddTo(tree);
        RagdollSystems.AddTo(tree);
        SpineSystems.AddTo(tree);
        WalkSystems.AddTo(tree);
        UiShowcase.AddTo(tree);
        WorldUiSystems.AddTo(tree);
    }
}
