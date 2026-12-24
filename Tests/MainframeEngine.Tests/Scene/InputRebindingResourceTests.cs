using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Scene;

/// <summary><see cref="InputRebinding"/>, "press a key" for systems. What counts as a press is <see cref="InputCapture"/>'s, which <see cref="InputRebinderTests"/> has.</summary>
public sealed class InputRebindingResourceTests : IDisposable
{
    private readonly InputEventKey _key = new();
    private readonly SceneTree _tree = new();

    private InputRebinding Rebinding => _tree.World.Resource<InputRebinding>();

    public void Dispose() => _tree.Shutdown();

    private bool Key(Key key, bool pressed)
    {
        (_key.Key, _key.Pressed) = (key, pressed);
        return _tree.PushInput(_key);
    }

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
    }

    [Fact]
    public void ASystemAsksAndGetsTheKeyOnceAlsoWhilePaused()
    {
        var menu = new RebindingMenu();
        _tree.World.SetResource(menu);
        _tree.Schedules.Add(new RebindingMenuSystems.RebindSystem());
        _tree.Paused = true;
        Tick(2);
        Assert.True(Rebinding.IsCapturing);
        Assert.True(Key(Silk.NET.Input.Key.F, true)); // the game does not see it
        Assert.True(Key(Silk.NET.Input.Key.F, false));
        Tick(3);
        Assert.Equal("Captured key:F ", menu.Answer);
        Assert.False(Rebinding.IsCapturing);
        Assert.False(Key(Silk.NET.Input.Key.F, true));
    }

    [Fact]
    public void ItEndsWithoutAKeyByEscapeBackspaceTimeAndCancel()
    {
        var results = new List<InputRebindingResult>();
        void Ask(Action answer)
        {
            Rebinding.Begin(InputDeviceClass.KeyboardMouse);
            Tick();
            Assert.False(Rebinding.TryTake(out _, out _));
            answer();
            Assert.True(Rebinding.TryTake(out var result, out _));
            Assert.False(Rebinding.TryTake(out _, out _));
            results.Add(result);
        }

        Ask(() => Key(Silk.NET.Input.Key.Escape, true));
        Key(Silk.NET.Input.Key.Escape, false);
        Ask(() => Key(Silk.NET.Input.Key.Backspace, true));
        Key(Silk.NET.Input.Key.Backspace, false);
        Rebinding.TimeoutSeconds = 0.1f;
        Ask(() => Tick(10));
        Ask(() => Rebinding.Cancel());
        Assert.Equal([InputRebindingResult.Cancelled, InputRebindingResult.Cleared, InputRebindingResult.Cancelled, InputRebindingResult.Cancelled], results);
        Rebinding.Cancel(); // does not wait: no answer
        Assert.False(Rebinding.TryTake(out _, out _));
    }

    [Fact]
    public void AnAnswerNobodyTookIsForgottenByTheNextQuestion()
    {
        Rebinding.Begin(InputDeviceClass.KeyboardMouse);
        Rebinding.Cancel();
        Rebinding.Begin(InputDeviceClass.KeyboardMouse);
        Assert.False(Rebinding.TryTake(out _, out _));
        Assert.True(Rebinding.IsCapturing);
    }
}

// What a settings menu would do.
internal sealed class RebindingMenu
{
    public bool Asks = true;
    public string Answer = "";
}

internal static partial class RebindingMenuSystems
{
    [System(Schedule.PostUpdate)]
    private static void Rebind(ResMut<InputRebinding> rebinding, ResMut<RebindingMenu> menu)
    {
        if (menu.Value.Asks)
            rebinding.Value.Begin(InputDeviceClass.KeyboardMouse);
        menu.Value.Asks = false;
        if (rebinding.Value.TryTake(out var result, out var binding))
            menu.Value.Answer += $"{result} {binding} ";
    }
}
