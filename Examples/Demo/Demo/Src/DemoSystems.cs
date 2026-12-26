using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>The systems of the game.</summary>
public static class DemoSystems
{
    /// <summary>What Demo.Desktop hands to <see cref="GameHost"/>.</summary>
    public static void Setup(GameSetup game)
    {
        AddTo(game.Tree);
        DemoNav.AddTo(game.Tree, GameHost.UserArgs);
        DemoQa.AddTo(game.Tree); // `++ --qa …` (just qa-settings)
    }

    /// <summary>Those of the scenes. Each does something only while its scene is open.</summary>
    public static void AddTo(SceneTree tree)
    {
        BorrowedSettings.AddTo(tree);
        Pace.AddSystems(tree.Schedules);
        PathFollowers.AddSystems(tree.Schedules);
        AnimationSystems.AddTo(tree);
        RagdollSystems.AddTo(tree);
        Figures.AddSystems(tree.Schedules);
        SpineSystems.AddTo(tree);
        WalkSystems.AddTo(tree);
        OrbitViews.AddSystems(tree.Schedules);
        ParticlesSystems.AddSystems(tree.Schedules);
        CampfireSound.AddSystems(tree.Schedules);
        ShaderShowSystems.AddTo(tree);
        SkyClouds.AddSystems(tree.Schedules);
        Basic2D.AddSystems(tree.Schedules);
        Basic3D.AddSystems(tree.Schedules);
        Sprites2D.AddSystems(tree.Schedules);
        Tiles2D.AddSystems(tree.Schedules);
        Chase2D.AddSystems(tree.Schedules);
        Chase3D.AddSystems(tree.Schedules);
        Physics2D.AddSystems(tree.Schedules);
        Physics3D.AddSystems(tree.Schedules);
        CrateSaves.AddTo(tree);
        Paths2D.AddSystems(tree.Schedules);
        Paths3D.AddSystems(tree.Schedules);
        Audio2D.AddSystems(tree.Schedules);
        Audio3D.AddSystems(tree.Schedules);
        Soundtracks.AddSystems(tree.Schedules);
        UiShowcase.AddTo(tree);
        WorldUiSystems.AddTo(tree);
    }
}
