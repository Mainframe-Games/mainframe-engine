extern alias DevTools;

using System.Numerics;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Debugging;

/// <summary>Moving, turning and scaling with the mouse, and the signs of lights and cameras (docs/tools/edit-mode.md, issue #413).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class TransformHandlesTests : IDisposable
{
    private const float Length = 84f;

    private readonly UiTestTree _ui = new(viewport: new Vector2(1600, 900)); // the panels leave the middle free
    private readonly EditMode _mode;

    public TransformHandlesTests()
    {
        _ui.Tree.Root.SetSize(new Vector2(1600, 900));
        _mode = new EditMode(_ui.Tree);
        _ui.Tree.Tool = _mode;
    }

    public void Dispose()
    {
        _mode.Dispose();
        _ui.Dispose();
    }

    private World World => _ui.Tree.World;

    private HandleView View => new(_mode.Camera.View, _ui.Tree.Root.Size / _ui.Tree.Root.PointScale);

    private void Frame(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
        {
            _mode.Update(1f / 60f);
            _ui.Tree.Tick(new GameTime { DeltaTime = _ui.Tree.HeldDelta(1f / 60f), FrameCount = 1 });
        }
    }

    // Looks at the entity from the front, a little from the right and from above.
    private Entity Show(Entity entity)
    {
        _ui.Tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
        _mode.Open();
        _mode.Select(entity);
        Frame(2);
        _mode.Camera.View.Position = At(entity) + new Vector3(3, 4, 10);
        _mode.Camera.View.LookAt(At(entity));
        Frame();
        return entity;
    }

    private Vector3 At(Entity entity)
    {
        Assert.True(EntityPlace.TryModel(World, entity, _ui.Tree.Root.World3D.OriginCell, out var place));
        return place.Translation;
    }

    private LocalTransform Local(Entity entity) => World.Read<LocalTransform>(entity);

    // Where a place is in the window that is a part of the handles' length from the entity.
    private Vector2 Spot(Entity entity, Vector3 way)
    {
        var at = At(entity);
        Assert.True(View.TryProject(at + (way * Length * View.MetresPerPoint(at)), out var point));
        return point;
    }

    private void Move(Vector2 to) => _mode.HandleInput(new InputEventMouseMotion { Position = to });

    private void Button(bool pressed, Vector2 at) => _mode.HandleInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = pressed, Position = at });

    private void Drag(Vector2 from, Vector2 to, bool release = true)
    {
        Move(from);
        Frame();
        Button(true, from);
        Assert.True(_mode.Handles.IsDragging);
        for (var i = 1; i <= 5; i++)
        {
            Move(Vector2.Lerp(from, to, i / 5f));
            Frame();
        }

        if (release)
            Button(false, to);
    }

    private void Tap(Key key)
    {
        _mode.HandleInput(new InputEventKey { Key = key, Pressed = true });
        _mode.HandleInput(new InputEventKey { Key = key, Pressed = false });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AnArrowMovesAlongItsAxisOnly(int axis)
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        var way = Vector3.Zero;
        way[axis] = 1f;
        var before = At(entity);
        Drag(Spot(entity, way * 0.7f), Spot(entity, way * 1.4f) + new Vector2(5, -5)); // not quite along it

        var moved = Local(entity).Translation - before;
        Assert.InRange(moved[axis], 0.1f, 5f);
        moved[axis] = 0f;
        Assert.Equal(Vector3.Zero, moved, Near);

        _mode.Inspector.Undo(); // the whole drag
        Assert.Equal(new Vector3(1, 2, 3), Local(entity).Translation);
        Assert.False(_mode.Inspector.History.CanUndo);
    }

    [Fact]
    public void ThePointThatIsHeldStaysUnderTheMouse()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        var from = Spot(entity, new Vector3(0.7f, 0, 0));
        var held = At(entity) + (Vector3.UnitX * 0.7f * Length * View.MetresPerPoint(At(entity)));
        Assert.True(View.TryProject(held + (Vector3.UnitX * 2f), out var to));
        Drag(from, to);
        Assert.Equal(new Vector3(3, 2, 3), Local(entity).Translation, Near);
    }

    [Fact]
    public void ASquareMovesAlongTwoAxes()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        Drag(Spot(entity, new Vector3(0.38f, 0.38f, 0)), Spot(entity, new Vector3(1.5f, 1f, 0)));
        var moved = Local(entity).Translation - new Vector3(1, 2, 3);
        Assert.Equal(1.12f / 0.62f, moved.X / moved.Y, 0.01f);
        Assert.Equal(0f, moved.Z, 0.001f);
    }

    [Fact]
    public void WhatIsAttachedMovesInTheWorldToo()
    {
        var turned = World.Spawn(new LocalTransform(new Vector3(5, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f), new Vector3(2f)));
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(0, 0, 1)), new Parent(turned)));
        var before = At(entity);
        Drag(Spot(entity, new Vector3(0.7f, 0, 0)), Spot(entity, new Vector3(1.4f, 0, 0)));
        Frame(2);
        var moved = At(entity) - before;
        Assert.True(moved.X > 0.1f);
        Assert.Equal(Vector3.Zero, moved with { X = 0f }, Near);
    }

    [Fact]
    public void ACircleTurnsAroundItsAxis()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        Tap(Key.E);
        // The front of the circle around Y goes to the right: against the clock from above.
        var from = Spot(entity, new Vector3(0.5f, 0, 0.866f));
        Drag(from, from + new Vector2(60, 0));
        var angles = EulerAngles.FromQuaternion(Local(entity).Rotation);
        Assert.InRange(angles.Y, 20f, 80f);
        Assert.Equal((0f, 0f), (angles.X, angles.Z));
        Assert.Equal(new Vector3(1, 2, 3), Local(entity).Translation);
    }

    [Fact]
    public void SnappingGoesInSteps()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        _mode.Snaps = true;
        Drag(Spot(entity, new Vector3(0.7f, 0, 0)), Spot(entity, new Vector3(1.33f, 0, 0)));
        var moved = (Local(entity).Translation.X - 1f) / 0.25f;
        Assert.True(moved >= 1f);
        Assert.Equal(MathF.Round(moved), moved, 0.001f);

        Tap(Key.E);
        Frame(2);
        var from = Spot(entity, new Vector3(0.5f, 0, 0.866f));
        Drag(from, from + new Vector2(60, 0));
        var angle = EulerAngles.FromQuaternion(Local(entity).Rotation).Y / 15f;
        Assert.True(angle >= 1f);
        Assert.Equal(MathF.Round(angle), angle, 0.001f);
    }

    [Fact]
    public void ScalingIsAlongOneAxisOrAll()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(1, 2, 3))));
        Tap(Key.R);
        Drag(Spot(entity, new Vector3(0.6f, 0, 0)), Spot(entity, new Vector3(1.6f, 0, 0)));
        Assert.Equal(new Vector3(2, 2, 3), Local(entity).Scale, Near);

        var middle = Spot(entity, Vector3.Zero);
        Drag(middle, middle + new Vector2(Length / 2f, 0));
        Assert.Equal(new Vector3(3, 3, 4.5f), Local(entity).Scale, Near);

        Drag(middle, middle - new Vector2(Length * 5f, 0)); // never to nothing or inside out
        Assert.True(Local(entity).Scale.X > 0f);
    }

    [Fact]
    public void ABoxThatIsDraggedStaysWithTheMouse()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        Tap(Key.R);
        Drag(Spot(entity, new Vector3(1f, 0, 0)), Spot(entity, new Vector3(1.6f, 0, 0)), release: false);
        Assert.Equal(1.6f, _mode.Handles.Reaches(0), 0.01f);
        Assert.Equal(1f, _mode.Handles.Reaches(1));
        Button(false, Spot(entity, new Vector3(1.6f, 0, 0)));
        Assert.Equal(1f, _mode.Handles.Reaches(0));

        var middle = Spot(entity, Vector3.Zero);
        Drag(middle, middle + new Vector2(Length / 2f, 0), release: false);
        Assert.Equal(1.5f, _mode.Handles.Reaches(1), 0.01f);
    }

    [Fact]
    public void KeysWithCtrlLeaveTheHandlesAlone()
    {
        Show(World.Spawn(new LocalTransform(Vector3.Zero)));
        _mode.HandleInput(new InputEventKey { Key = Key.ControlLeft, Pressed = true });
        _mode.HandleInput(new InputEventKey { Key = Key.ShiftLeft, Pressed = true });
        Tap(Key.E); // closes edit mode, one level up
        Tap(Key.R);
        Assert.Equal(HandleMode.Move, _mode.Handles.Mode);
    }

    [Fact]
    public void OwnAxesTurnWithTheEntity()
    {
        var entity = Show(World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f))));
        Tap(Key.X);
        var way = Vector3.Normalize(new Vector3(1, 1, 0));
        Drag(Spot(entity, way * 0.7f), Spot(entity, way * 1.4f));
        var moved = Local(entity).Translation;
        Assert.True(moved.X > 0.1f);
        Assert.Equal(new Vector3(moved.X, moved.X, 0), moved, Near);
    }

    [Fact]
    public void EscapePutsItBack()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        Drag(Spot(entity, new Vector3(0.7f, 0, 0)), Spot(entity, new Vector3(1.4f, 0, 0)), release: false);
        Assert.NotEqual(1f, Local(entity).Translation.X);
        Tap(Key.Escape);
        Assert.Equal(new Vector3(1, 2, 3), Local(entity).Translation);
        Assert.False(_mode.Handles.IsDragging);
        Assert.Equal(entity, _mode.Selected);
    }

    [Fact]
    public void ADragEndsWithItsEntity()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3))));
        Drag(Spot(entity, new Vector3(0.7f, 0, 0)), Spot(entity, new Vector3(1.4f, 0, 0)), release: false);
        World.Despawn(entity);
        Frame(2);
        Button(false, Vector2.Zero);
        Assert.False(_mode.Handles.IsDragging);
        Assert.False(_mode.Inspector.History.CanUndo);
    }

    [Fact]
    public void AFallingBodyIsHeldInTheHand()
    {
        var entity = Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new BodyVelocity3D(new Vector3(0, -20, 0))));
        Drag(Spot(entity, new Vector3(0.7f, 0, 0)), Spot(entity, new Vector3(1.4f, 0, 0)));
        Assert.Equal(Vector3.Zero, World.Read<BodyVelocity3D>(entity).Linear);
    }

    [Fact]
    public void ALightACameraAndASoundAreClickedByTheirSigns()
    {
        var lamp = World.Spawn(new LocalTransform(new Vector3(0, 0, 0)), new OmniLightSource());
        var spot = World.Spawn(new LocalTransform(new Vector3(2, 0, 0)), new SpotLightSource());
        var sun = World.Spawn(new LocalTransform(new Vector3(-2, 0, 0)), new DirectionalLightSource());
        var camera = World.Spawn(new LocalTransform(new Vector3(0, 2, 0)), new CameraView());
        var sound = World.Spawn(new LocalTransform(new Vector3(0, -2, 0)), new AudioEmitter3D());
        Show(lamp);
        foreach (var entity in new[] { lamp, spot, sun, camera, sound })
        {
            _mode.Select(Entity.Null);
            Frame();
            var at = Spot(entity, Vector3.Zero);
            Button(true, at);
            Button(false, at);
            Assert.Equal(entity, _mode.Selected);
            Frame(); // with its shape
        }

        _mode.Icons.Visible = false;
        Frame();
        Assert.True(_mode.Icons.At(Spot(lamp, Vector3.Zero)).IsNull);
    }

    [Theory]
    [InlineData(HandleMode.Move)]
    [InlineData(HandleMode.Turn)]
    [InlineData(HandleMode.Scale)]
    internal void HandlesAndSignsAllocateNothing(HandleMode mode)
    {
        World.Spawn(new LocalTransform(), new SpotLightSource());
        Show(World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new OmniLightSource(), new CameraView()));
        _mode.SetMode(mode);
        Frame(60);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                _mode.Update(1f / 60f);
        }));
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 0.01f;
}
