extern alias DevTools;

using System.Reflection;
using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Project;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Debugging;

/// <summary>A new build of a game's code takes over in the running game (issue #435): the world, and what the game made, go on.</summary>
[Collection(nameof(SerialResources))]
public sealed class CodeSwapTests : IDisposable
{
    private const string Usings = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using MainframeEngine;
        using MainframeEngine.Ecs;
        using MainframeEngine.Networking;
        using MainframeEngine.Serialization;

        namespace Swapped;

        """;

    private const string Game = Usings + """
        public enum Mood { Calm, Angry }

        [Component]
        public struct Hiker : IEntityReferences
        {
            public float Speed;
            public int Steps;
            public Mood Mood;
            public ResourceHandle<Boots> Boots;
            public Entity Friend;
            public Mood? Before;

            public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Friend);
        }

        public struct Asleep : ITag;

        public struct Stepped { public Entity Who; }

        public sealed class Boots : Resource { [Export] public int Grip { get; set; } }

        public sealed class Score
        {
            public int Total;
            public readonly List<Mood> Moods = [];
            public readonly Dictionary<(Mood, int), string> Names = [];
            public Action<int>? Changed;
            public Score? Best;
        }

        public static class Tuning
        {
            public static float Factor = 2f;
            public static int Runs;
            public static readonly List<string> Seen = [];
        }

        public static partial class Walks
        {
            [System]
            static void Walk(Entity entity, ref Hiker hiker, ResMut<Score> score, EventWriter<Stepped> stepped)
            {
                hiker.Steps += 1;
                score.Value.Total += 1;
                stepped.Send(new Stepped { Who = entity });
            }

            [System, After(typeof(Walks), nameof(Walk))]
            static void Count(EventReader<Stepped> stepped, ResMut<Score> score)
            {
                foreach (ref readonly var step in stepped)
                    score.Value.Changed?.Invoke(1);
            }
        }

        public static class Setup
        {
            public static void Run(SceneTree tree)
            {
                Walks.AddSystems(tree.Schedules);
                var score = new Score { Moods = { Mood.Angry }, Names = { [(Mood.Angry, 1)] = "one" } };
                score.Best = score;
                var counted = 0;
                score.Changed = by => { counted += by; Tuning.Runs = counted; };
                tree.World.SetResource(score);
                Tuning.Seen.Add("setup");
                var boots = new Boots { Grip = 4 };
                var friend = tree.World.Spawn(new Hiker { Speed = 1 });
                tree.World.Spawn(new Hiker { Speed = 3, Mood = Mood.Angry, Boots = ResourceHandle.Of(boots), Friend = friend, Before = Mood.Angry }, new Asleep());
            }
        }

        public static class Tell
        {
            public static string About(World world)
            {
                var text = "";
                foreach (var chunk in world.Query<Hiker>())
                {
                    foreach (ref readonly var hiker in chunk.ReadColumn<Hiker>())
                        text += $"{hiker.Speed:0} {hiker.Steps} {hiker.Mood} {hiker.Boots.Value?.Grip} {(hiker.Friend.IsNull ? "" : world.Get<Hiker>(hiker.Friend).Speed)} {hiker.Before}; ";
                }

                var score = world.Resource<Score>();
                return $"{text}{score.Total} {score.Moods[0]} {score.Names[(Mood.Angry, 1)]} {ReferenceEquals(score.Best, score)} {Tuning.Factor} {Tuning.Runs} {string.Join(",", Tuning.Seen)}";
            }
        }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("mf-swap").FullName;
    private readonly SceneTree _tree = new();
    private Assembly? _code;
    private int _builds;

    public void Dispose()
    {
        if (_code is not null)
        {
            TypeRegistry.UnregisterAssembly(_code);
            ReplicationRegistry.UnregisterAssembly(_code);
        }

        _tree.Shutdown();
        Directory.Delete(_root, recursive: true);
    }

    private Assembly Build(string source)
    {
        var path = GameCompiler.Compile(source, "SwappedGame", Path.Combine(_root, $"{++_builds}"));
        return new CodeContext(new Dictionary<string, string> { ["SwappedGame"] = path }, _builds).LoadGame("SwappedGame");
    }

    private void Start(string source = Game)
    {
        _code = Build(source);
        TypeRegistry.EnsureRegistered(_code);
        Call("Setup", "Run", _tree);
    }

    private object? Call(string type, string method, params object[] arguments) => _code!.GetType($"Swapped.{type}")!.GetMethod(method)!.Invoke(null, arguments);

    private string About() => (string)Call("Tell", "About", _tree.World)!;

    private CodeSwapResult Swap(string source)
    {
        Assembly next = null!;
        var result = CodeSwap.Apply(_tree, [_code!], _ => next = Build(source));
        _code = next;
        return result;
    }

    private void Tick() => _tree.Tick(new GameTime { DeltaTime = 1f / 60f });

    private static string Edit(string text, string now, string source = Game)
    {
        Assert.Contains(text, source, StringComparison.Ordinal);
        return source.Replace(text, now, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEditedSystemRunsAndEverythingElseGoesOn()
    {
        Start();
        Tick();
        Assert.Equal("1 1 Calm   ; 3 1 Angry 4 1 Angry; 2 Angry one True 2 2 setup", About());

        var result = Swap(Edit("hiker.Steps += 1;", "hiker.Steps += 10;"));

        Assert.Equal((2, 2), (result.Systems, result.Entities));
        Assert.Empty(result.Notes);
        Assert.Equal("1 1 Calm   ; 3 1 Angry 4 1 Angry; 2 Angry one True 2 2 setup", About());
        Tick();
        Assert.Equal("1 11 Calm   ; 3 11 Angry 4 1 Angry; 4 Angry one True 2 4 setup", About());
    }

    [Fact]
    public void AComponentWithAnotherLayoutKeepsItsValues()
    {
        Start();
        Tick();
        var next = Edit("    public float Speed;\n    public int Steps;", "    public byte Lead = 7;\n    public long Steps;\n    public double Speed;\n    public Hiker() { }");
        next = Edit("public enum Mood { Calm, Angry }", "public enum Mood { Asleep, Calm, Angry }", next);
        next = Edit("{hiker.Before}; ", "{hiker.Before} {hiker.Lead}; ", next);

        Swap(next);

        Tick();
        Assert.Equal("1 2 Calm    7; 3 2 Angry 4 1 Angry 7; 4 Angry one True 2 4 setup", About());
    }

    [Theory]
    [InlineData("public int Steps;", "public int Steps; public System.Numerics.Vector4 More;")] // fewer to a chunk
    [InlineData("public Mood? Before;", "public Mood Before;")] // more to a chunk
    [InlineData("public int Steps;", "public int Steps; ")]
    public void ManyEntitiesStayWhoTheyAreInTheirOrder(string text, string now)
    {
        const string Crowd = """

            public static class Crowd
            {
                public static void Come(World world)
                {
                    for (var i = 0; i < 20000; i++)
                        world.Spawn(new Hiker { Speed = i, Steps = -i });
                }

                public static string Sum(World world)
                {
                    var (count, previous) = (0, -1f);
                    foreach (var chunk in world.Query<Hiker>())
                    {
                        var hikers = chunk.ReadColumn<Hiker>();
                        for (var i = 0; i < chunk.Count; i++, count++)
                        {
                            if (world.Get<Hiker>(chunk.Entities[i]).Speed != hikers[i].Speed || (count >= 2 && (hikers[i].Speed != count - 2 || hikers[i].Steps != 2 - count)))
                                return $"{count}: {hikers[i].Speed}";
                        }
                    }

                    return $"{count}";
                }
            }
            """;
        Start(Game + Crowd);
        Call("Crowd", "Come", _tree.World);
        var before = (string)Call("Crowd", "Sum", _tree.World)!;
        Swap(Edit(text, now, Game + Crowd));
        Assert.Equal(before, Call("Crowd", "Sum", _tree.World));
        Tick();
        Tick();
    }

    // What .NET Hot Reload itself does cannot be done here: it takes `dotnet watch` or a debugger.
    [Fact]
    public void ASystemThatNetHotReloadUpdatedIsMadeAgainInItsPlace()
    {
        Start();
        Tick();
        var before = _tree.Schedules.Systems.ToArray();
        using var updates = new CodeUpdates(_tree);

        CodeUpdates.UpdateApplication([_code!.GetType("Swapped.Walks")!, before[0].GetType()]);
        updates.Apply();

        var after = _tree.Schedules.Systems.ToArray();
        Assert.True(updates.HasChanged);
        Assert.NotSame(before[0], after[0]);
        Assert.Equal(before.Select(static system => system.Name), after.Select(static system => system.Name));
        Assert.Same(before[1], after[1]);
        Tick();
        Assert.Equal("1 2 Calm   ; 3 2 Angry 4 1 Angry; 4 Angry one True 2 4 setup", About());
    }

    [Fact]
    public void AResourceOfTheGameCanStillTakeItsHandlesBack()
    {
        var game = Edit("var boots = new Boots { Grip = 4 };", "var boots = Feet.Worn = new Boots { Grip = 4 };") + "\npublic static class Feet { public static Boots Worn; public static Resource Get() => Worn; }";
        Start(game);
        Tick();
        Swap(game);

        ((Resource)Call("Feet", "Get")!).ReleaseHandles();

        Assert.Equal("1 1 Calm   ; 3 1 Angry  1 Angry; 2 Angry one True 2 2 setup", About());
    }

    [Fact]
    public void ChildrenGoOnFollowingTheirParent()
    {
        const string Family = """

            public static partial class Family
            {
                [System]
                static void Lead(ref LocalTransform place, in Hiker hiker) => place.Translation.X += 1;

                public static void Come(SceneTree tree)
                {
                    Family.AddSystems(tree.Schedules);
                    var parent = tree.World.Spawn(new Hiker(), new LocalTransform(), new GlobalTransform());
                    tree.World.Spawn(new LocalTransform(), new GlobalTransform(), new Parent(parent), new Asleep());
                }

                public static float Child(World world)
                {
                    foreach (var chunk in world.Query<GlobalTransform, Parent>())
                        return chunk.ReadColumn<GlobalTransform>()[0].Translation.X;
                    return -1;
                }
            }
            """;
        Start(Game + Family);
        Call("Family", "Come", _tree);
        Tick();
        Assert.Equal(1f, Call("Family", "Child", _tree.World));
        Swap(Edit("public int Steps;", "public int Steps; public System.Numerics.Vector4 More;", Game + Family));
        Tick();
        Assert.Equal(2f, Call("Family", "Child", _tree.World));
        Swap(Game + Family);
        Tick();
        Assert.Equal(3f, Call("Family", "Child", _tree.World));
    }

    [Fact]
    public void TheSwapCanBeRepeated()
    {
        Start();
        for (var i = 0; i < 4; i++)
        {
            Tick();
            Swap(Edit("hiker.Steps += 1;", $"hiker.Steps += {i};"));
        }

        Tick();
        Assert.Equal("1 7 Calm   ; 3 7 Angry 4 1 Angry; 10 Angry one True 2 10 setup", About()); // 1 + 0 + 1 + 2 + 3
    }

    [Fact]
    public void SystemsAndResourcesThatAreNewStartAndThoseThatAreGoneStop()
    {
        Start();
        var next = Edit("[System, After(typeof(Walks), nameof(Walk))]", """
            [System]
                static void Watch(in Hiker hiker, ResMut<Clock> clock) => clock.Value.Ticks++;

                [System, After(typeof(Walks), nameof(Walk))]
            """.Replace("\r", "", StringComparison.Ordinal));
        next = Edit("static void Count(", "static void CountAll(", next) + "\npublic sealed class Clock { public int Ticks = 5; public static int Of(World world) => world.Resource<Clock>().Ticks; }";

        var result = Swap(next);

        Tick();
        Assert.Equal(7, Call("Clock", "Of", _tree.World));
        Assert.Equal(["resource Clock is new, and was made with its default values", "system Swapped.Walks.Count is gone", "system Swapped.Walks.CountAll is new", "system Swapped.Walks.Watch is new"], result.Notes);
        Assert.EndsWith("2 2 setup", About(), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatCannotTakeOverLeavesTheGameAsItWas()
    {
        Start();
        Tick();
        var needs = Edit("static void Count(EventReader<Stepped> stepped,", "static void Count(EventReader<Stepped> stepped, Res<Needed> needed,") + "\npublic sealed class Needed(int value) { public int Value = value; }";
        Assert.Contains("uses the resource Needed", Assert.Throws<InvalidOperationException>(() => Swap(needs)).Message, StringComparison.Ordinal);
        var cycle = Edit("    [System]\n    static void Walk(", "    [System, After(typeof(Walks), nameof(Count))]\n    static void Walk(");
        Assert.Throws<InvalidOperationException>(() => Swap(cycle));

        Assert.Same(_code, ComponentSchemas.Find("Hiker")!.Type.Assembly);
        Assert.Same(_code, TypeRegistry.Get("Boots")!.Type.Assembly);
        Tick();
        Assert.Equal("1 2 Calm   ; 3 2 Angry 4 1 Angry; 4 Angry one True 2 4 setup", About());
        Swap(Game);
        Tick();
        Assert.Equal("1 3 Calm   ; 3 3 Angry 4 1 Angry; 6 Angry one True 2 6 setup", About());
    }

    [Fact]
    public void StaticsTakeTheNewValuesAndKeepWhatTheGameGathered()
    {
        Start();
        Tick();
        Swap(Edit("Factor = 2f", "Factor = 3f"));
        Assert.EndsWith("3 2 setup", About(), StringComparison.Ordinal);
    }

    [Fact]
    public void AMovedVersionGoesThroughItsMigration()
    {
        Start();
        var next = Edit("[Component]\npublic struct Hiker : IEntityReferences\n{\n    public float Speed;", """
            [Component, SerializedVersion(2)]
            public struct Hiker : IEntityReferences
            {
                [SerializedMigration(1)]
                internal static void ToMetres(PropertyBag bag) => bag.SetNumber("Speed", bag.GetSingle("Speed") * 100);

                public float Speed;
            """.Replace("\r", "", StringComparison.Ordinal));
        Swap(next);
        Tick();
        Assert.Equal("100 1 Calm   ; 300 1 Angry 4 100 Angry; 2 Angry one True 2 2 setup", About());
    }

    [Fact]
    public void PrefabsAndQueriesFollow()
    {
        Start(Game + """

            public sealed class Spawner
            {
                public Prefab Prefab = null!;
                public Query Query = null!;
                public static void Make(World world)
                {
                    Entity first = default;
                    foreach (var chunk in world.Query<Hiker>())
                        first = chunk.Entities[0];
                    world.SetResource(new Spawner { Prefab = Prefab.Capture(world, first), Query = world.Query<Hiker>() });
                }

                public static int Spawn(World world)
                {
                    world.Spawn(world.Resource<Spawner>().Prefab);
                    return world.Resource<Spawner>().Query.EntityCount;
                }
            }
            """);
        Call("Spawner", "Make", _tree.World);
        var source = Game + """

            public sealed class Spawner
            {
                public Prefab Prefab = null!;
                public Query Query = null!;
                public static int Spawn(World world)
                {
                    world.Spawn(world.Resource<Spawner>().Prefab);
                    return world.Resource<Spawner>().Query.EntityCount;
                }
            }
            """;
        Swap(Edit("public int Steps;", "public double Extra; public int Steps;", source));
        Assert.Equal(3, Call("Spawner", "Spawn", _tree.World));
    }
}
