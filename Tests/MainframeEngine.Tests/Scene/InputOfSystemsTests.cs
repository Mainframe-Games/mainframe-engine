using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Scene;

public sealed class Picked
{
    public List<ActionInput> Inputs { get; } = [];
    public List<Entity> Hits { get; } = [];
}

public static partial class PickSystems
{
    [System]
    private static void Pick(EventReader<ActionInput> input, Res<SceneView> view, ResMut<PhysicsDirectSpaceState3D> space, ResMut<Picked> picked)
    {
        foreach (ref readonly var it in input)
        {
            picked.Value.Inputs.Add(it);
            var (from, direction) = view.Value.RayThrough(it.Position);
            if (it.Pressed && space.Value.RayCast(from, from + direction * 100f, out var hit))
                picked.Value.Hits.Add(hit.Entity);
        }
    }
}

/// <summary>What the player does, as systems see it (ADR 0373).</summary>
public sealed class InputOfSystemsTests : IDisposable
{
    private readonly PhysicsHarness3D _harness = new();
    private readonly Picked _picked = new();

    public InputOfSystemsTests()
    {
        Tree.Input.Map = new InputMap().Bind("fire", "mouse:Left", "key:F").Bind("aim", "mouse:Left");
        Tree.Root.SetSize(new Vector2(800f, 400f));
        Tree.World.SetResource(_picked);
        PickSystems.AddSystems(Tree.Schedules);
    }

    private SceneTree Tree => _harness.Tree;

    public void Dispose() => _harness.Dispose();

    private void Click(Vector2 at, bool pressed = true) => Tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = pressed, Position = at });

    private void Press(Key key, bool pressed = true) => Tree.PushInput(new InputEventKey { Key = key, Pressed = pressed });

    private string Seen()
    {
        _harness.Run(1);
        var seen = string.Join(" ", _picked.Inputs.Select(it => (it.Pressed ? "+" : "-") + it.Action.Value + (it.ByMouse ? "*" : "")));
        _picked.Inputs.Clear();
        return seen;
    }

    [Fact]
    public void AClickGoesToWhatIsUnderTheMouse()
    {
        var box = new Collider3D(new BoxShape3D { Size = Vector3.One });
        var left = Tree.World.Spawn(new LocalTransform(new Vector3(-2f, 0f, 0f)), new Body3D(BodyMode.Static), box);
        var right = Tree.World.Spawn(new LocalTransform(new Vector3(2f, 0f, 0f)), new Body3D(BodyMode.Static), box);
        Tree.World.Spawn(new LocalTransform(new Vector3(0f, 0f, 10f)), new CameraView());
        Tree.Root.PointScale = 2f; // the window has half as many points as the view has pixels
        _harness.Run(2);

        // 45° high, 10 m away: the view is 8.28 m high there, so a metre is 24.1 points.
        foreach (var x in new[] { 200f + 48.3f, 200f - 48.3f, 200f })
        {
            Click(new Vector2(x, 100f));
            Click(new Vector2(x, 100f), pressed: false);
        }

        _harness.Run(1);

        Assert.Equal([right, right, left, left], _picked.Hits); // both actions of the button; the last click is between the two
    }

    [Fact]
    public void ActionsComeOnceWithTheirPressAndTheirRelease()
    {
        Click(new Vector2(3f, 4f));
        Assert.Equal("+fire* +aim*", Seen()); // the star is for the mouse
        Press(Key.F); // held already
        Press(Key.G);
        Click(default, pressed: false);
        Assert.Equal("-aim*", Seen());
        Press(Key.F, pressed: false);
        Assert.Equal("-fire", Seen());
        Assert.Equal("", Seen());
    }

    [Fact]
    public void WhatAUiTookDoesNotCome()
    {
        var taker = new Taker { Tree = Tree };
        Tree.Servers.Register(taker);
        Seen();
        Press(Key.F);
        Assert.Equal("", Seen());
        Assert.True(Tree.Input.IsActionPressed("fire")); // the state has it all the same
        taker.Takes = false;
        Press(Key.F, pressed: false);
        Assert.Equal("-fire", Seen());

        // One that is pushed while another is handled comes before it.
        taker.Pushes = new InputEventAction { Action = "aim", Pressed = true };
        Press(Key.F);
        Assert.Equal("+aim +fire", Seen());
    }

    [Fact]
    public void APausedGameGetsNone()
    {
        Seen();
        Tree.Paused = true;
        Press(Key.F);
        Seen();
        Tree.Paused = false;
        Assert.Equal("", Seen());
    }

    [Fact]
    public void InputAllocatesNothing()
    {
        Tree.World.Spawn(new LocalTransform(new Vector3(0f, 0f, 10f)), new CameraView());
        var down = new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = new Vector2(10f) };
        var up = new InputEventMouseButton { Button = MouseButton.Left, Position = new Vector2(10f) };
        _picked.Inputs.Capacity = 4096;
        void Window()
        {
            for (var i = 0; i < 60; i++)
            {
                Tree.PushInput(down);
                Tree.PushInput(up);
                _harness.Run(1);
            }

            _picked.Inputs.Clear();
        }

        Window();
        Assert.Equal(0, AllocationGate.SmallestWindow(Window));
    }

    private sealed class Taker : IInputServer
    {
        public bool Takes = true;
        public InputEvent? Pushes;
        public required SceneTree Tree;

        public bool HandleInput(InputEvent inputEvent)
        {
            if (Pushes is not { } next)
                return Takes;
            Pushes = null;
            Tree.PushInput(next);
            return Takes;
        }

        public void Dispose()
        {
        }
    }
}
