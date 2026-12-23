using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using MainframeEngine.UI.Rml;
using Silk.NET.Input;

namespace MainframeEngine.Tests.UI;

/// <summary>Pages of entities (docs/ui/ui-of-entities.md): documents that components open and close, values from systems, actions as events, 0 B.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class UiPageTests : IDisposable
{
    private readonly UiTestTree _ui = new();
    private int _files;

    private World World => _ui.Tree.World;

    public void Dispose() => _ui.Dispose();

    private Entity Page(string body, UiPage? page = null)
    {
        var source = _ui.Write($"UI/page{_files++}.rml", UiTestTree.Page(body, "data-model=\"page\""));
        return World.Spawn((page ?? new UiPage()) with { Source = source });
    }

    private string Text(Entity page, string id) => World.UiPages.ViewOf(page)!.GetElementById(id)!.InnerRml;

    [Fact]
    public void APageShowsItsValuesFromItsFirstFrame()
    {
        var hud = Page("<p id=\"hp\">{{ health }} of {{ most }}</p>");
        World.UiPages[hud].Set("health", 72);
        World.UiPages[hud].Set("most", 100f);
        _ui.Tick();
        Assert.Equal("72 of 100", Text(hud, "hp"));
        World.UiPages[hud].Set("health", 30);
        _ui.Tick();
        Assert.Equal("30 of 100", Text(hud, "hp"));
        Assert.Equal(30, World.UiPages[hud].Get<int>("health"));
        Assert.Throws<InvalidOperationException>(() => World.UiPages[hud].Set("health", "much"));
        Assert.Throws<NotSupportedException>(() => World.UiPages[hud].Set("place", Vector3.One));
    }

    [Fact]
    public void AValueThatComesLaterIsShownToo()
    {
        var hud = Page("<p id=\"n\">{{ name }}</p>");
        _ui.Tick();
        Assert.Null(World.UiPages.ViewOf(hud)); // waits a frame for values
        _ui.Tick();
        Assert.True(World.UiPages.ViewOf(hud)!.IsLoaded);
        World.UiPages[hud].Set("name", "Ann");
        _ui.Tick(2);
        Assert.Equal("Ann", Text(hud, "n"));
    }

    [Fact]
    public void RowsFollowTheirList()
    {
        var shop = Page("<div id=\"rows\"><p data-for=\"row : goods\">{{ row.name }}: {{ row.price }}</p></div><p id=\"n\">{{ codes.size }}</p>");
        var goods = World.UiPages[shop].List("goods", new RmlStructType<(string Name, int Price)>().Member("name", static g => g.Name).Member("price", static g => g.Price));
        goods.AddRange([("oil", 5), ("rope", 3)]);
        World.UiPages[shop].List<int>("codes").AddRange([1, 2, 3]);
        _ui.Tick(2);
        Assert.Equal(("rope: 3", "3"), (World.UiPages.ViewOf(shop)!.Document.AsElement().QuerySelectorAll("#rows p")[1].InnerRml, Text(shop, "n")));
        goods.Add(("lamp", 9));
        World.UiPages[shop].Changed("goods");
        _ui.Tick(2);
        Assert.Contains("lamp: 9", World.UiPages.ViewOf(shop)!.Document.AsElement().QuerySelectorAll("#rows p").Select(static p => p.InnerRml));
    }

    [Fact]
    public void WhatThePlayerUsesComesAsActions()
    {
        var menu = Page("""
            <button id="buy" action="buy" value="rope"><span id="label">Buy</span></button>
            <button id="plain">Nothing</button>
            <input id="volume" type="range" min="0" max="10" step="1" data-value="volume" action="volume"/>
            <form action="named"><input id="name" type="text" name="name"/><button id="ok">Ok</button></form>
            """);
        World.UiPages[menu].Set("volume", 4f);
        var actions = World.ReadEvents<UiAction>();
        _ui.Tick(2);
        actions.Read();
        var view = World.UiPages.ViewOf(menu)!;
        view.Document.GetElementById("label").Click(); // bubbles to the button
        view.GetElementById("plain")!.PerformClick();
        Assert.Equal([new UiAction(menu, "buy", "rope")], actions.Read().ToArray());

        view.GetElementById("volume")!.Value = "7";
        _ui.Tick(2);
        Assert.Equal(new UiAction(menu, "volume", "7"), actions.Read()[^1]);
        Assert.Equal(7f, World.UiPages[menu].Get<float>("volume")); // the control wrote the value

        view.Reload();
        _ui.Tick();
        actions.Read();
        view.GetElementById("buy")!.PerformClick();
        Assert.Equal(1, actions.Read().Length); // once, also after a reload
    }

    [Fact]
    public void TheComponentSaysWhereAndWhetherItShows()
    {
        var low = Page("<button action=\"low\">Low</button>");
        var high = Page("<button action=\"high\">High</button>", new UiPage { Layer = 10 });
        var actions = World.ReadEvents<UiAction>();
        _ui.Tick(3);
        Assert.Equal([0, 10], _ui.Server.Screens.Select(static s => s.Layer));
        Press();
        World.Get<UiPage>(high).Visible = false;
        _ui.Tick(2);
        Press();
        World.Get<UiPage>(low).Layer = 20;
        World.Get<UiPage>(high).Visible = true;
        _ui.Tick(2);
        Press();
        Assert.Equal(["high", "low", "low"], actions.Read().ToArray().Select(static a => a.Action.Value));

        World.Get<UiPage>(high) = World.Read<UiPage>(high) with { Layer = 30, Modal = true };
        _ui.Tick(2);
        Assert.True(_ui.Key(Key.W, true)); // nothing below gets a key
        World.Despawn(high);
        _ui.Tick();
        Assert.Null(World.UiPages.ViewOf(high));
        Assert.Single(_ui.Server.Screens);
        World.Remove<UiPage>(low);
        _ui.Tick();
        Assert.Empty(_ui.Server.Screens);
        Assert.Equal(0, World.UiPages.Count);

        void Press()
        {
            _ui.Move(20, 15);
            _ui.Tick();
            _ui.Button(MouseButton.Left, true, 20, 15);
            _ui.Button(MouseButton.Left, false, 20, 15);
        }
    }

    [Fact]
    public void AnotherSourceKeepsTheValues()
    {
        var page = Page("<p id=\"a\">{{ n }}</p>");
        World.UiPages[page].Set("n", 3);
        _ui.Tick();
        World.Get<UiPage>(page).Source = _ui.Write("UI/other.rml", UiTestTree.Page("<p id=\"b\">now {{ n }}</p>", "data-model=\"page\""));
        _ui.Tick();
        Assert.Equal("now 3", Text(page, "b"));
    }

    [Fact]
    public void SystemsFillPagesAndPauseTheGame()
    {
        var menu = Page("<p id=\"t\">{{ ticks }}</p><button id=\"go\" action=\"resume\">Go</button>");
        World.SetResource(new PauseMenu.State(menu));
        _ui.Tree.Schedules.Add(new PauseMenu.CountSystem());
        _ui.Tree.Schedules.Add(new PauseMenu.PauseSystem());
        _ui.Tick(3);
        Assert.Equal("3", Text(menu, "t"));
        Assert.True(_ui.Tree.Paused); // since the third
        _ui.Tick(5);
        Assert.Equal("3", Text(menu, "t"));
        World.UiPages.ViewOf(menu)!.GetElementById("go")!.PerformClick();
        _ui.Tick();
        Assert.False(_ui.Tree.Paused);
        _ui.Tick(2);
        Assert.Equal("5", Text(menu, "t"));
    }

    [Fact]
    public void WithoutAUiServerNothingHappens()
    {
        using var servers = new ServerRegistry();
        var tree = new SceneTree(servers);
        var page = tree.World.Spawn(new UiPage("Assets/UI/none.rml"));
        tree.World.UiPages[page].Set("n", 1);
        tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        Assert.Null(tree.World.UiPages.ViewOf(page));
        Assert.Equal(1, tree.World.UiPages[page].Get<int>("n"));
        tree.Shutdown();
    }

    [Fact]
    public void ShowingAllocatesNothing()
    {
        var hud = Page("<p>{{ health }}</p>");
        World.UiPages[hud].Set("health", 0);
        _ui.Tick(3);
        StringName health = "health";
        var n = 0;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                World.UiPages[hud].Set(health, n++);
                World.UiPages.Show(_ui.Tree);
            }
        }));
    }
}

/// <summary>What a game of systems writes for its pause menu.</summary>
internal static partial class PauseMenu
{
    public sealed class State(Entity page)
    {
        public Entity Page { get; } = page;

        public int Ticks { get; set; }
    }

    [System]
    private static void Count(Res<State> state, ResMut<UiPages> pages, ResMut<GamePause> pause)
    {
        pages.Value[state.Value.Page].Set("ticks", ++state.Value.Ticks);
        pause.Value.Paused = state.Value.Ticks == 3;
    }

    [System(Schedule.PostUpdate)]
    private static void Pause(EventReader<UiAction> actions, ResMut<GamePause> pause)
    {
        foreach (ref readonly var action in actions)
            pause.Value.Paused &= action.Action != "resume";
    }
}
