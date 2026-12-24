extern alias DevTools;

using System.Numerics;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Debugging;

/// <summary>Copying, pasting and deleting entities (docs/tools/edit-mode.md, issue #414).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class EntityCopyTests : IDisposable
{
    private readonly UiTestTree _ui = new();
    private readonly EditMode _mode;
    private readonly Entity _crate;
    private readonly Entity _lid;

    private struct Durability // not for files: it has no [Component]
    {
        public int Hits;
    }

    private struct Opens(Entity lid) : IEntityReferences
    {
        public Entity Lid = lid;

        public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Lid);
    }

    public EntityCopyTests()
    {
        _mode = new EditMode(_ui.Tree);
        _ui.Tree.Tool = _mode;
        _crate = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh())), new Durability { Hits = 7 });
        _lid = World.Spawn(new LocalTransform(Vector3.UnitY), new Parent(_crate), new OmniLightSource { Energy = 4 });
        World.Add(_crate, new Opens(_lid));
        _ui.Tick();
        _mode.Open();
        _mode.Select(_crate);
        Frame();
    }

    public void Dispose()
    {
        _mode.Dispose();
        _ui.Dispose();
    }

    private World World => _ui.Tree.World;

    private void Frame(int frames = 2)
    {
        for (var i = 0; i < frames; i++)
        {
            _mode.Update(1f / 60f);
            _ui.Tree.Tick(new GameTime { DeltaTime = _ui.Tree.HeldDelta(1f / 60f), FrameCount = 1 });
        }
    }

    private void Press(params Key[] keys)
    {
        foreach (var key in keys)
            _mode.HandleInput(new InputEventKey { Key = key, Pressed = true });
        foreach (var key in keys)
            _mode.HandleInput(new InputEventKey { Key = key, Pressed = false });
        Frame();
    }

    [Fact]
    public void APasteIsBesideTheOriginalWithWhatIsAttached()
    {
        Press(Key.ControlLeft, Key.C);
        Press(Key.ControlLeft, Key.V);
        var copy = _mode.Selected;
        Assert.NotEqual(_crate, copy);
        var (at, original) = (World.Read<LocalTransform>(copy).Translation, World.Read<LocalTransform>(_crate).Translation);
        Assert.True(at.X > original.X);
        Assert.Equal((original.Y, original.Z), (at.Y, at.Z));
        Assert.Equal(7, World.Read<Durability>(copy).Hits);
        Assert.Equal(World.Read<MeshInstance>(_crate).Mesh, World.Read<MeshInstance>(copy).Mesh);

        var lid = Assert.Single(World.Hierarchy.ChildrenOf(copy).ToArray());
        Assert.NotEqual(_lid, lid);
        Assert.Equal(4f, World.Read<OmniLightSource>(lid).Energy);
        Assert.Equal(lid, World.Read<Opens>(copy).Lid); // its own, not that of the original
        Assert.Equal(_lid, World.Read<Opens>(_crate).Lid);

        Press(Key.ControlLeft, Key.V);
        Assert.True(World.Read<LocalTransform>(_mode.Selected).Translation.X > at.X); // not in the first
    }

    [Fact]
    public void WhatIsDeletedComesBackAsItWas()
    {
        var count = World.EntityCount;
        Press(Key.Delete);
        Assert.True(_mode.Selected.IsNull);
        Assert.False(World.Has<MeshInstance>(_crate));
        Assert.False(World.Has<OmniLightSource>(_lid));
        Assert.DoesNotContain(_mode.Entities.Shown, row => row.Entity == _crate || row.Entity == _lid);

        Press(Key.ControlLeft, Key.Z);
        Assert.Equal(7, World.Read<Durability>(_crate).Hits);
        Assert.Equal(_crate, World.Read<Parent>(_lid).Value);
        Assert.Equal(_lid, World.Read<Opens>(_crate).Lid);
        Assert.Equal(4f, World.Read<OmniLightSource>(_lid).Energy);
        Assert.Equal(new Vector3(1, 2, 3), World.Read<LocalTransform>(_crate).Translation);
        Assert.Equal(count, World.EntityCount);

        Press(Key.ControlLeft, Key.Y);
        Assert.False(World.Has<MeshInstance>(_crate));
        _mode.Inspector.History.Clear(); // now it is for good
        Assert.False(World.IsAlive(_crate));
        Assert.False(World.IsAlive(_lid));
    }

    [Fact]
    public void AnUndonePasteIsGoneOnceSomethingElseIsDone()
    {
        Press(Key.ControlLeft, Key.D);
        var copy = _mode.Selected;
        Press(Key.ControlLeft, Key.Z);
        Assert.True(_mode.Selected.IsNull);
        Assert.False(World.Has<MeshInstance>(copy));
        Press(Key.ControlLeft, Key.Y);
        Assert.True(World.Has<MeshInstance>(copy));

        Press(Key.ControlLeft, Key.Z);
        _mode.Select(_lid);
        Press(Key.Backspace);
        Assert.False(World.IsAlive(copy));
    }

    [Fact]
    public void EditsBeforeAndAfterADeletionAreUndoneInTurn()
    {
        _mode.Inspector.RememberTransform(_crate, nameof(LocalTransform.Translation), new Vector3(9, 9, 9));
        Press(Key.Delete);
        Press(Key.ControlLeft, Key.Z);
        Press(Key.ControlLeft, Key.Z);
        Assert.Equal(new Vector3(9, 9, 9), World.Read<LocalTransform>(_crate).Translation);
    }

    [Fact]
    public void CopiesGetNamesOfTheirOwn()
    {
        Press(Key.ControlLeft, Key.D);
        var first = EntityList.NameOf(World, _mode.Selected);
        Press(Key.ControlLeft, Key.D);
        var second = EntityList.NameOf(World, _mode.Selected);
        Assert.EndsWith(" 2", first, StringComparison.Ordinal);
        Assert.Equal(first[..^1] + "3", second);
    }
}
