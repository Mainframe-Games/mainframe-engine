using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.UI;
using MainframeEngine.UI;

namespace MainframeEngine.Tests.Ecs;

/// <summary>A world in words, and the dev overlay's Entities panel over it (docs/tools/dev-overlay.md#entities).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class WorldInspectorTests
{
    private enum Mood { Calm, Angry }

    private struct Inner
    {
        public float Near, Far;
    }

    private struct Guard
    {
        public Mood Mood;
        public Entity Target;
        public Vector2 Way;
        public Inner Sight;
        public ResourceHandle<EntityScene> Drops;
        private int _shots;

        public bool Awake { get; set; }

        public Guard Shoot()
        {
            _shots++;
            return this;
        }
    }

    private struct Sleeping : ITag;

    [Fact]
    public void ArchetypesAreCountedOverTheirGroups()
    {
        using var world = new World();
        var guards = new Entity[3000];
        for (var i = 0; i < guards.Length; i++)
            guards[i] = world.Spawn(new Guard(), new LocalTransform(Vector3.Zero));
        world.Spawn(new Inner());
        var gone = world.Spawn(new Countdown());
        world.Despawn(gone);
        foreach (var guard in guards)
            world.SetGroup(guard, guard.Index % 3);

        var found = WorldInspector.Archetypes(world);
        Assert.Equal([3000, 1], found.Select(static a => a.Entities));
        Assert.Equal(world.ChunkCount, found.Sum(static a => a.Chunks));
        Assert.True(found[0].Bytes >= 3000 * 40);

        var page = new Entity[700];
        var all = new HashSet<Entity>();
        for (var skip = 0; WorldInspector.Entities(world, found[0].Id, skip, page) is > 0 and var count; skip += count)
            all.UnionWith(page.AsSpan(0, count).ToArray());
        Assert.Equal(guards.ToHashSet(), all);
        Assert.Equal(1, WorldInspector.Entities(world, -1, 3000, page));
        Assert.Equal(0, WorldInspector.Entities(world, 999, 0, page));
    }

    [Fact]
    public void AnEntityIsDescribedWithTheValuesOfItsFields()
    {
        using var world = new World();
        var target = world.Spawn(new Inner());
        var guard = world.Spawn(new Guard { Mood = Mood.Angry, Target = target, Way = new Vector2(1.5f, -2), Sight = new Inner { Far = 0.25f }, Drops = default, Awake = true }.Shoot());
        world.Add<Sleeping>(guard);
        world.Add(guard, new Parent(target));

        var components = WorldInspector.Describe(world, guard);
        Assert.Equal(["Guard", "Parent", "Sleeping"], components.Select(static c => c.Name));
        Assert.Equal(
        [
            ("Mood", "Angry"), ("Target", target.ToString()), ("Way", "1.5, -2"), ("Sight", "{ Near: 0, Far: 0.25 }"), ("Drops", "none"), ("shots", "1"), ("Awake", "true"),
        ], components[0].Fields.Select(static f => (f.Name, f.Value)));
        Assert.Equal(target, components[0].Fields[1].Entity);
        Assert.Equal(target, components[1].Fields[0].Entity);
        Assert.Empty(components[2].Fields);
        world.Despawn(guard);
        Assert.Empty(WorldInspector.Describe(world, guard));
    }

    [Fact]
    public void ThePanelGoesFromArchetypesToTheValuesOfAnEntity()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        ui.Servers.Register(overlay);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        var world = ui.Tree.World;
        var target = world.Spawn(new Inner { Near = 0.125f });
        var guard = world.Spawn(new Guard { Target = target, Way = Vector2.One });
        overlay.Visible = true;
        ui.Tick(5);
        var panel = overlay.Panels.Single(static p => p.Id == "entities");
        Assert.False(panel.Expanded);
        var document = (UiDocument)ui.Tree.Root.GetNode<UiLayer>("DevOverlay").GetChild(0);
        var body = document.Document.AsElement().QuerySelector("[data-model=dev_entities]")!;
        Assert.DoesNotContain("Guard", body.InnerRml, StringComparison.Ordinal);

        panel.Expanded = true;
        ui.Tick(3);
        Click("Guard");
        Click(guard.ToString());
        Assert.Contains("1, 1", body.InnerRml, StringComparison.Ordinal);
        world.Get<Guard>(guard).Way.X = 7.5f;
        ui.Tick(30);
        Assert.Contains("7.5, 1", body.InnerRml, StringComparison.Ordinal);
        Click("Target");
        Assert.Contains("0.125", body.InnerRml, StringComparison.Ordinal);
        world.Despawn(target);
        ui.Tick(30);
        Assert.Contains("(gone)", body.InnerRml, StringComparison.Ordinal);
        body.QuerySelectorAll("button").Last(static b => b.InnerRml.Contains("Back", StringComparison.Ordinal)).Click(); // the one of the entity
        ui.Tick(3);
        Assert.Contains("7.5, 1", body.InnerRml, StringComparison.Ordinal);

        void Click(string text)
        {
            body.QuerySelectorAll(".dev-link").First(row => row.InnerRml.Contains(text, StringComparison.Ordinal)).Click();
            ui.Tick(3);
        }
    }

    [Fact]
    public void AClosedPanelAllocatesNothing()
    {
        using var ui = new UiTestTree();
        var stats = 0;
        var overlay = new DevOverlay(ui.Tree);
        DevOverlayEntities.Add(overlay);
        for (var i = 0; i < 100; i++)
            ui.Tree.World.Spawn(new Inner());
        overlay.Refreshed += () => stats++;
        overlay.Visible = true;
        Assert.Equal(0, AllocationGate.SmallestWindow(() => overlay.Process(new GameTime { DeltaTime = 1f })));
        Assert.True(stats > 0);
    }
}
