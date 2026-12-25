extern alias DevTools;

using System.Numerics;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Debugging;

/// <summary>A developer edits a running game (docs/tools/edit-mode.md, issue #411).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class EditModeTests : IDisposable
{
    private readonly UiTestTree _ui = new();
    private readonly EditMode _mode;
    private readonly Entity _house;
    private readonly Entity _door;
    private readonly Entity _tree;
    private int _steps;

    public EditModeTests()
    {
        var world = _ui.Tree.World;
        _house = world.Spawn(new LocalTransform(new Vector3(1, 2, 3)));
        _door = world.Spawn(new LocalTransform(new Vector3(0, 0, 1)), new Parent(_house));
        _tree = world.Spawn(new LocalTransform(new Vector3(9, 0, 0)));
        var scene = EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["House"] = _house, ["Door"] = _door, ["Tree"] = _tree });
        world.Despawn(_door);
        world.Despawn(_house);
        world.Despawn(_tree);
        var entities = scene.Spawn(world);
        world.SetResource(entities);
        (_house, _door, _tree) = (entities["House"], entities["Door"], entities["Tree"]);
        _ui.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, _ => _steps++));
        _mode = new EditMode(_ui.Tree);
        _ui.Tree.Tool = _mode;
    }

    public void Dispose()
    {
        _mode.Dispose();
        _ui.Dispose();
    }

    // What the engine does with a frame.
    private void Frame(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
        {
            if (_mode.IsOpen)
                _mode.Update(1f / 60f);
            _ui.Tree.Tick(new GameTime { DeltaTime = _ui.Tree.HeldDelta(1f / 60f), FrameCount = 1 });
        }
    }

    private void Open()
    {
        Frame();
        _mode.Open();
        Frame(3); // the document is laid out, and then says how many rows fit
    }

    private void Key(Key key, bool pressed = true) => _mode.HandleInput(new InputEventKey { Key = key, Pressed = pressed });

    private void Tap(Key key)
    {
        Key(key);
        Key(key, false);
    }

    private void Mouse(MouseButton button, bool pressed, Vector2 at) => _mode.HandleInput(new InputEventMouseButton { Button = button, Pressed = pressed, Position = at });

    private void ClickOn(UiElement? element)
    {
        Assert.NotNull(element);
        var bounds = element.Bounds;
        var at = new Vector2(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
        _mode.HandleInput(new InputEventMouseMotion { Position = at });
        Mouse(MouseButton.Left, true, at);
        Mouse(MouseButton.Left, false, at);
    }

    private string[] Names => [.. _mode.Entities.Shown.Select(static row => row.Name)];

    [Fact]
    public void TheGameStandsStillWhileItIsOpenAndGoesOnAfterwards()
    {
        Frame(3);
        var before = _steps;
        Assert.True(before > 0);

        Open();
        before = _steps;
        Frame(10);
        Assert.Equal(before, _steps);

        _mode.Close();
        Frame(3);
        Assert.True(_steps > before);
        Assert.False(_ui.Tree.IsHeld);
    }

    [Fact]
    public void SpacePlaysAndPeriodTakesOneStep()
    {
        Open();
        var before = _steps;
        Tap(Silk.NET.Input.Key.Period);
        Frame(5);
        Assert.Equal(before + 1, _steps);

        Tap(Silk.NET.Input.Key.Space);
        Assert.True(_mode.IsPlaying);
        Frame(5);
        Assert.InRange(_steps, before + 4, before + 7);

        Tap(Silk.NET.Input.Key.Space);
        Assert.False(_mode.IsPlaying);
    }

    [Fact]
    public void WhatTheGameHadComesBack()
    {
        var root = _ui.Tree.Root;
        var own = new PerspectiveCamera();
        root.CameraOverride = own;
        _ui.Tree.TimeScale = 0.75f;
        _ui.Tree.Hold();
        _ui.Tree.Input.MouseMode = MouseMode.Captured;

        Open();
        Assert.Same(_mode.Camera.View, root.CameraOverride);
        Assert.Equal(MouseMode.Visible, _ui.Tree.Input.AppliedMouseMode);
        Assert.Equal(MouseMode.Captured, _ui.Tree.Input.MouseMode); // the game sees no difference
        _mode.SetTimeScale(2f);
        _mode.TogglePlay();

        _mode.Close();
        Assert.Same(own, root.CameraOverride);
        Assert.Equal(0.75f, _ui.Tree.TimeScale);
        Assert.True(_ui.Tree.IsHeld);
        Assert.Equal(MouseMode.Captured, _ui.Tree.Input.AppliedMouseMode);
    }

    [Fact]
    public void TheCameraFliesOnlyWhileTheRightButtonIsHeld()
    {
        Open();
        var start = _mode.Camera.View.Position;
        Key(Silk.NET.Input.Key.W);
        Frame(5);
        Assert.Equal(start, _mode.Camera.View.Position);

        var empty = new Vector2(600, 500);
        Mouse(MouseButton.Right, true, empty);
        Assert.Equal(MouseMode.Captured, _ui.Tree.Input.AppliedMouseMode);
        var forward = _mode.Camera.View.Forward;
        Frame(60);
        Assert.Equal(6f, Vector3.Dot(_mode.Camera.View.Position - start, forward), 0.01f); // one second

        _mode.HandleInput(new InputEventMouseMotion { Relative = new Vector2(100, 0), Position = empty });
        Assert.NotEqual(forward, _mode.Camera.View.Forward);

        Mouse(MouseButton.Right, false, empty);
        start = _mode.Camera.View.Position;
        Frame(5);
        Assert.Equal(start, _mode.Camera.View.Position);
        Assert.Equal(MouseMode.Visible, _ui.Tree.Input.AppliedMouseMode);
    }

    [Fact]
    public void AKeyReleasedInAnotherWindowDoesNotFlyOn()
    {
        Open();
        Mouse(MouseButton.Right, true, new Vector2(600, 500));
        Key(Silk.NET.Input.Key.W);
        _ui.Tree.NotifyWindowFocusChanged(false);
        Assert.False(_mode.IsLooking);
        Mouse(MouseButton.Right, true, new Vector2(600, 500));
        var start = _mode.Camera.View.Position;
        Frame(5);
        Assert.Equal(start, _mode.Camera.View.Position);
    }

    [Fact]
    public void ScreensOfTheGameAreHiddenAndGetNoInput()
    {
        var hud = new HudTestDocument { Source = _ui.Write("UI/hud.rml", UiTestTree.Page("<button id='btn'>Go</button>", "data-model='hud'")) };
        _ui.AddScreen(0, hud);
        Open();
        ClickOn(hud.GetElementById("btn"));
        Assert.Equal(0, hud.Clicks);

        _mode.Close();
        Frame();
        var bounds = hud.GetElementById("btn")!.Bounds;
        _ui.Move(bounds.X + 5, bounds.Y + 5);
        _ui.Button(MouseButton.Left, true, bounds.X + 5, bounds.Y + 5);
        _ui.Button(MouseButton.Left, false, bounds.X + 5, bounds.Y + 5);
        Assert.Equal(1, hud.Clicks);
    }

    [Fact]
    public void TheListIsTheSceneInTheOrderOfItsFileThenTheRest()
    {
        var world = _ui.Tree.World;
        var spawned = world.Spawn(new LocalTransform());
        Open();
        Assert.Equal(["House", "Tree", spawned.ToString()], Names);
        Assert.True(_mode.Entities.Shown[0].HasChildren);

        _mode.Entities.ToggleRow(0);
        Frame();
        Assert.Equal(["House", "Door", "Tree", spawned.ToString()], Names);
        Assert.Equal(1, _mode.Entities.Shown[1].Depth);

        world.Despawn(_tree);
        Frame(60);
        Assert.Equal(["House", "Door", spawned.ToString()], Names);
    }

    [Fact]
    public void AFilterLooksAtNamesAndComponents()
    {
        Open();
        _mode.Entities.Filter = "door";
        Frame();
        Assert.Equal(["Door"], Names);

        var lit = _ui.Tree.World.Spawn(new CameraView());
        _mode.Entities.Filter = "camerav";
        Frame();
        Assert.Equal([lit.ToString()], Names);
    }

    [Fact]
    public void AnEntitySelectedInTheViewIsShownInTheList()
    {
        Open();
        _mode.SelectHit(_door, new Vector2(400, 300));
        Frame();
        var row = Assert.Single(_mode.Entities.Shown, static row => row.IsSelected);
        Assert.Equal("Door", row.Name);

        // Again in the same place is what it is attached to, and then the thing itself.
        _mode.SelectHit(_door, new Vector2(401, 300));
        Assert.Equal(_house, _mode.Selected);
        _mode.SelectHit(_door, new Vector2(400, 300));
        Assert.Equal(_door, _mode.Selected);

        _ui.Tree.World.Despawn(_door);
        Frame();
        Assert.True(_mode.Selected.IsNull);
    }

    [Fact]
    public void ButtonsAndRowsOfTheDocumentWork()
    {
        Open();
        Frame(2);
        ClickOn(_mode.View!.GetElementById("play"));
        Assert.True(_mode.IsPlaying);
        Tap(Silk.NET.Input.Key.Space); // the button does not keep the keys
        Assert.False(_mode.IsPlaying);

        var row = _mode.View.GetElementById("rows")!.Bounds;
        var at = new Vector2(row.X + 60, row.Y + 33); // the second
        _mode.HandleInput(new InputEventMouseMotion { Position = at });
        Mouse(MouseButton.Left, true, at);
        Mouse(MouseButton.Left, false, at);
        Assert.Equal(_tree, _mode.Selected);

        ClickOn(_mode.View.GetElementById("leave"));
        Assert.True(_mode.IsOpen); // not in the middle of the click
        Frame();
        Assert.False(_mode.IsOpen);
    }

    [Fact]
    public void LettersTypedInTheFilterAreNoShortcuts()
    {
        Open();
        ClickOn(_mode.View!.GetElementById("filter"));
        Key(Silk.NET.Input.Key.Space);
        _mode.HandleInput(new InputEventText { Character = 'd' });
        Key(Silk.NET.Input.Key.Space, false);
        Frame(2);
        Assert.False(_mode.IsPlaying);
        Assert.Equal("d", _mode.Entities.Filter);
    }

    [Fact]
    public void ManyEntitiesScrollInAWindowOfRows()
    {
        var world = _ui.Tree.World;
        for (var i = 0; i < EntityList.MostRows + 10; i++)
            world.Spawn(new LocalTransform());
        Open();
        var list = _mode.Entities;
        Assert.InRange(list.Shown.Count, 5, 60);
        Assert.Equal(EntityList.MostRows, list.Count);
        Assert.Equal(12, list.Left); // with House and Tree

        var at = _mode.View!.GetElementById("rows")!.Bounds;
        _mode.HandleInput(new InputEventMouseMotion { Position = new Vector2(at.X + 50, at.Y + 50) });
        _mode.HandleInput(new InputEventMouseWheel { Delta = new Vector2(0, -2) });
        Assert.Equal(6, list.First);
        Assert.Equal(6f, _mode.Camera.Speed); // the wheel was the list's
        _mode.HandleInput(new InputEventMouseMotion { Position = new Vector2(600, 500) });
        _mode.HandleInput(new InputEventMouseWheel { Delta = new Vector2(0, 1) });
        Assert.Equal(6, list.First);
        Assert.True(_mode.Camera.Speed > 6f);
        list.First = int.MaxValue;
        Assert.Equal(list.Count - list.Capacity, list.First);
    }

    [Fact]
    public void AFrameOfAnOpenEditModeAllocatesNothing()
    {
        Open();
        _mode.Select(_door);
        Frame(120);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Frame(60)));
    }

    [Fact]
    public void WithoutASceneThereIsStillAnEditMode()
    {
        _ui.Tree.World.Despawn(_tree);
        Open();
        _mode.FrameSelection(); // of nothing
        _mode.Close();
        _mode.Open();
        Frame(2);
        Assert.True(_mode.IsOpen);
    }

    [Fact]
    public void AButtonSaysWhatItIsForUntilItIsClicked()
    {
        Open();
        Frame(2);
        var bounds = _mode.View!.Document.GetElementById("play").Bounds;
        var at = new Vector2(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
        _mode.HandleInput(new InputEventMouseMotion { Position = at });
        Frame(40);
        Assert.StartsWith("Play or hold (Space)", _mode.Tips!.Text, StringComparison.Ordinal);

        _mode.HandleInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = at });
        _mode.HandleInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = false, Position = at });
        Frame(40);
        Assert.Null(_mode.Tips.Text);
        Assert.True(_mode.IsPlaying);
    }
}
