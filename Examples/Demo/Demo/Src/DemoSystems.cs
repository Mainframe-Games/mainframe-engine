using MainframeEngine;

namespace Demo;

/// <summary>The systems of the scenes that are made of entities. Each does something only while its scene is open.</summary>
public static class DemoSystems
{
    /// <summary>What Demo.Desktop hands to <see cref="GameHost"/>.</summary>
    public static void Setup(GameSetup game) => AddTo(game.Tree);

    public static void AddTo(SceneTree tree)
    {
        WalkSystems.AddTo(tree);
        OrbitViews.AddSystems(tree.Schedules);
        ParticlesSystems.AddSystems(tree.Schedules);
        ShaderShowSystems.AddTo(tree);
        SkyClouds.AddSystems(tree.Schedules);
        Basic2D.AddSystems(tree.Schedules);
        Audio3D.AddSystems(tree.Schedules);
        Soundtracks.AddSystems(tree.Schedules);
        UiShowcase.AddTo(tree);
        WorldUiSystems.AddTo(tree);
    }
}
