extern alias DevTools;

using System.Numerics;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Debugging;

/// <summary>The components of an entity as rows to change (docs/tools/edit-mode.md, issues #412 and #415).</summary>
public sealed class InspectorTests : IDisposable
{
    private readonly ServerRegistry _servers = new();
    private readonly SceneTree _tree;
    private readonly Inspector _inspector;

    public InspectorTests()
    {
        _tree = new SceneTree(_servers);
        _inspector = new Inspector(_tree);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _servers.Dispose();
    }

    private World World => _tree.World;

    private void Look(Entity entity) => _inspector.Update(entity, 1f);

    private int IndexOf(string path)
    {
        var index = _inspector.Rows.FindIndex(row => row.Path == path);
        Assert.True(index >= 0, $"no row '{path}' in: {string.Join(", ", _inspector.Rows.Select(static row => row.Path))}");
        return index;
    }

    private InspectorRow Row(string path) => _inspector.Rows[IndexOf(path)];

    private void Open(Entity entity, string path)
    {
        _inspector.Open(IndexOf(path));
        Look(entity);
    }

    private void Type(string path, int cell, string text)
    {
        _inspector.Press(IndexOf(path), cell, 0f);
        _inspector.Release();
        Assert.True(_inspector.IsTyping);
        foreach (var letter in text)
            _inspector.Type(letter);
        _inspector.TypeKey(Key.Enter);
    }

    [Fact]
    public void EveryComponentIsListed()
    {
        var entity = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new MeshInstance());
        Look(entity);
        Assert.Equal(["LocalTransform", "MeshInstance"], _inspector.Rows.Where(static row => row is { Kind: RowKind.Head, Action: "Remove" }).Select(static row => row.Label));
        Assert.Equal(
            WorldInspector.Describe(World, entity).Select(static c => c.Name),
            _inspector.Rows.Where(static row => row.Kind == RowKind.Head).Select(static row => row.Label).Order(StringComparer.Ordinal));
        Assert.Equal(["1", "2", "3"], Row("LocalTransform.Translation").Cells[..3]);
    }

    [Fact]
    public void EveryComponentThatFilesHoldCanBeShown()
    {
        foreach (var schema in MainframeEngine.Serialization.ComponentSchemas.All)
        {
            var entity = World.Spawn(new LocalTransform());
            new ComponentSwitch(World, entity, schema).New();
            Look(entity);
            for (var i = 0; i < _inspector.Rows.Count && i < 200; i++) // with what is in it
            {
                if (_inspector.Rows[i] is { CanOpen: true, IsOpen: false })
                {
                    _inspector.Open(i);
                    Look(entity);
                }
            }

            Assert.True(_inspector.Rows.Exists(row => row.Kind == RowKind.Head && (row.Label == schema.Name || row.Label == schema.Type.Name)), schema.Name);
        }
    }

    [Fact]
    public void ANumberIsTyped()
    {
        var entity = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)));
        Look(entity);
        Type("LocalTransform.Translation", 1, "-7,5");
        Assert.Equal(new Vector3(1, -7.5f, 3), World.Read<LocalTransform>(entity).Translation);

        Type("LocalTransform.Translation", 0, "abc");
        Assert.Equal(1f, World.Read<LocalTransform>(entity).Translation.X);
        Assert.NotEmpty(_inspector.Problem);

        _inspector.Undo();
        Assert.Equal(new Vector3(1, 2, 3), World.Read<LocalTransform>(entity).Translation);
        _inspector.Redo();
        Assert.Equal(-7.5f, World.Read<LocalTransform>(entity).Translation.Y);
    }

    [Fact]
    public void ADragIsOneChangeToUndo()
    {
        var entity = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)));
        Look(entity);
        _inspector.Press(IndexOf("LocalTransform.Translation"), 0, 100f);
        for (var x = 101f; x <= 200f; x++)
            _inspector.Drag(x, 1f);
        _inspector.Release();
        Assert.False(_inspector.IsTyping);
        Assert.Equal(2f, World.Read<LocalTransform>(entity).Translation.X, 0.001f);

        _inspector.Undo();
        Assert.Equal(new Vector3(1, 2, 3), World.Read<LocalTransform>(entity).Translation);
        Assert.False(_inspector.History.CanUndo);
    }

    [Fact]
    public void AnEditIsSeenAsAChange()
    {
        var entity = World.Spawn(new LocalTransform());
        var changes = 0;
        var since = 0ul;
        _tree.Schedules.Add(new CallSystem(Schedule.Update, world =>
        {
            foreach (var chunk in world.Query<LocalTransform>())
            {
                if (chunk.HasChanged<LocalTransform>(since))
                    changes++;
            }

            since = world.ChangeTick;
        }));
        Frame();
        Frame();
        changes = 0;
        Frame();
        Assert.Equal(0, changes);
        Look(entity);
        Type("LocalTransform.Scale", 0, "2");
        Frame();
        Assert.Equal(1, changes);

        void Frame() => _tree.Tick(new GameTime { DeltaTime = 1f / 60f, FrameCount = 1 });
    }

    [Fact]
    public void WhatTheGameChangesIsKeptAndShown()
    {
        var entity = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)));
        Look(entity);
        World.Get<LocalTransform>(entity).Translation.Z = 9f;
        Look(entity);
        Assert.Equal("9", Row("LocalTransform.Translation").Cells[2]);

        // A drag of X leaves Scale to the game, and so does undoing it.
        _inspector.Press(IndexOf("LocalTransform.Translation"), 0, 0f);
        _inspector.Drag(50f, 1f);
        World.Get<LocalTransform>(entity).Scale = new Vector3(4);
        _inspector.Release();
        _inspector.Undo();
        Assert.Equal((new Vector3(1, 2, 9), new Vector3(4)), (World.Read<LocalTransform>(entity).Translation, World.Read<LocalTransform>(entity).Scale));
    }

    [Fact]
    public void ARotationIsInDegrees()
    {
        var entity = World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 6f), Vector3.One));
        Look(entity);
        Assert.Equal(["0", "30", "0"], Row("LocalTransform.Rotation").Cells[..3]);
        Type("LocalTransform.Rotation", 1, "0");
        Type("LocalTransform.Rotation", 0, "90");
        Assert.Equal(Vector3.UnitZ, Vector3.Transform(Vector3.UnitY, World.Read<LocalTransform>(entity).Rotation), Near);
    }

    [Fact]
    public void AColourIsPickedByHueAndHex()
    {
        var entity = World.Spawn(new LocalTransform(), new OmniLightSource());
        Look(entity);
        Assert.Equal("#ffffff", Row("OmniLightSource.Color").Swatch);
        Open(entity, "OmniLightSource.Color");
        Type("OmniLightSource.Color.Hue", 0, "120"); // white has none: it is kept until there is saturation
        Type("OmniLightSource.Color.Saturation", 0, "1");
        Assert.Equal(new Vector3(0, 1, 0), World.Read<OmniLightSource>(entity).Color, Near);

        Type("OmniLightSource.Color.Hex", 0, "ff8000");
        Assert.Equal(new Vector3(1, 0.502f, 0), World.Read<OmniLightSource>(entity).Color, Near);
        Assert.Equal("30.118", Row("OmniLightSource.Color.Hue").Cells[0]);
        Type("OmniLightSource.Color.Hex", 0, "orange");
        Assert.NotEmpty(_inspector.Problem);
    }

    [Fact]
    public void TogglesChoicesAndNestedStructsAreClicked()
    {
        var entity = World.Spawn(new LocalTransform(), new OmniLightSource(), new MeshInstance());
        Look(entity);
        Open(entity, "OmniLightSource.Shadow");
        _inspector.Click(IndexOf("OmniLightSource.Shadow.Casts"));
        Assert.True(World.Read<OmniLightSource>(entity).Shadow.Casts);
        Assert.True(Row("OmniLightSource.Shadow.Casts").IsOn);

        Open(entity, "MeshInstance.GIMode");
        var options = _inspector.Rows.Where(static row => row.Kind == RowKind.Option).ToArray();
        Assert.True(options.Length > 1);
        var other = options.First(static row => !row.IsOn);
        _inspector.Click(_inspector.Rows.IndexOf(other));
        Assert.Equal(other.Choice, World.Read<MeshInstance>(entity).GIMode);
        Look(entity);
        Assert.DoesNotContain(_inspector.Rows, static row => row.Kind == RowKind.Option); // closed again
    }

    [Fact]
    public void AUniqueMaterialChangesOneMeshOnly()
    {
        var shared = new StandardMaterial3D { Roughness = 0.5f };
        var mesh = new BoxMesh { Material = shared };
        var a = World.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(mesh)));
        var b = World.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(mesh)));
        Look(a);
        Open(a, "MeshInstance.Material");
        Assert.Equal("Shared by 2 meshes", Row("MeshInstance.Material.shared").Label);

        _inspector.Act(IndexOf("MeshInstance.Material"));
        Look(a);
        Assert.Empty(Row("MeshInstance.Material").Action);
        Type("MeshInstance.Material.Roughness", 0, "0.9");
        var own = Assert.IsType<StandardMaterial3D>(World.Read<MeshInstance>(a).Material.Value);
        Assert.Equal((0.9f, 0.5f), (own.Roughness, shared.Roughness));
        Assert.Null(World.Read<MeshInstance>(b).Material.Value);

        _inspector.Undo();
        _inspector.Undo();
        Assert.Null(World.Read<MeshInstance>(a).Material.Value); // that of the mesh again
    }

    [Fact]
    public void AComponentIsAddedAndRemoved()
    {
        var entity = World.Spawn(new LocalTransform());
        Look(entity);
        _inspector.ToggleAdding();
        foreach (var letter in "omnil")
            _inspector.Type(letter);
        Assert.Equal("OmniLightSource", Assert.Single(_inspector.Rows, static row => row.Kind == RowKind.Option).Label);
        _inspector.TypeKey(Key.Enter);
        Assert.Equal(1f, World.Read<OmniLightSource>(entity).Energy); // the values of a new one
        Look(entity);
        Type("OmniLightSource.Energy", 0, "5");

        _inspector.Act(IndexOf("OmniLightSource"));
        Assert.False(World.Has<OmniLightSource>(entity));
        _inspector.Undo();
        Assert.Equal(5f, World.Read<OmniLightSource>(entity).Energy);
        _inspector.Undo();
        _inspector.Undo();
        Assert.False(World.Has<OmniLightSource>(entity));
        _inspector.Redo();
        Assert.True(World.Has<OmniLightSource>(entity));
    }

    [Fact]
    public void UndoPassesOverWhatIsGone()
    {
        var (a, b) = (World.Spawn(new LocalTransform()), World.Spawn(new LocalTransform()));
        Look(a);
        Type("LocalTransform.Translation", 0, "5");
        Look(b);
        Type("LocalTransform.Translation", 0, "6");
        World.Despawn(b);
        _inspector.Undo();
        Assert.Equal(0f, World.Read<LocalTransform>(a).Translation.X);
        Look(b); // nothing to show, and no harm
        Assert.Empty(_inspector.Rows);
    }

    [Fact]
    public void LookingAtAnEntityThatStaysTheSameAllocatesNothing()
    {
        var entity = World.Spawn(new LocalTransform(), new MeshInstance(), new OmniLightSource());
        for (var i = 0; i < 100; i++)
            Look(entity);
        var version = _inspector.Version;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 600; i++)
                Look(entity);
        }));
        Assert.Equal(version, _inspector.Version);
    }

    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 0.01f;
}
