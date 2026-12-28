using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>#445: worlds in cells that load near a source and go again (docs/engine/world-streaming.md). Serial with the other tests of the resource cache.</summary>
[Collection(nameof(SerialResources))]
public sealed partial class WorldStreamingTests : IDisposable
{
    private const string Cells = "Assets/Worlds/town.mfres";
    private const string Level = "Assets/Scenes/town.mfscene";

    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-streaming", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;
    private SceneTree? _tree;

    public WorldStreamingTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, AssetDatabase.ContentFolder));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        _tree?.Shutdown();
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        Directory.Delete(_project, recursive: true);
    }

    [Component]
    internal struct House
    {
        public int Number;
    }

    [Component]
    internal struct Guards : IEntityReferences
    {
        public Entity What;

        public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref What);
    }

    private World World => _tree!.World;

    private WorldStreaming Streaming => World.Resource<WorldStreaming>();

    // Houses 10 m apart along X from -size to size, each with something attached, and a player at the origin. Saved as cells of 50 m and a level.
    private static void MakeTown(int size, Action<World>? more = null, float far = 0f)
    {
        using var world = new World();
        var mesh = new BoxMesh { Size = new Vector3(8f, 6f, 8f) };
        for (var i = -size / 10; i <= size / 10; i++)
        {
            var house = world.Spawn(new LocalTransform(new Vector3(i * 10f, 0f, 0f)), new House { Number = i }, new MeshInstance(ResourceHandle.Of<Mesh>(mesh)));
            world.Spawn(new LocalTransform(Vector3.UnitY * 6f), new Parent(house));
        }

        world.Spawn(new LocalTransform(Vector3.Zero), new StreamingSource { Radius = 60f, Ahead = 20f, Far = far });
        more?.Invoke(world);
        StreamedCells.Split(world, Cells, cellSize: 50f, farDetail: far > 0f ? 0.5f : 0f);
        EntityScene.FromWorld(world).Save(Level);
        ResourceLoader.ClearCache();
        ResourceHandle.Release<Mesh>(mesh);
    }

    private void Start(bool here = true)
    {
        _tree = new SceneTree { LoadsCellsHere = here };
        _tree.ChangeSceneToFile(Level);
    }

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            _tree!.Tick(new GameTime { DeltaTime = 1f / 60f });
    }

    private int[] Houses()
    {
        var numbers = new List<int>();
        foreach (var chunk in World.Query<House>())
        {
            foreach (ref readonly var house in chunk.ReadColumn<House>())
                numbers.Add(house.Number);
        }

        numbers.Sort();
        return [.. numbers];
    }

    private Entity Source()
    {
        foreach (var chunk in World.Query<StreamingSource>())
            return chunk.Entities[0];
        return default;
    }

    private void MoveTo(float x) => World.Get<LocalTransform>(Source()).Translation.X = x;

    [Fact]
    public void ALevelIsSplitIntoFilesThatShareTheirMesh()
    {
        MakeTown(200);

        var cells = ResourceLoader.Load<StreamedCells>(Cells);
        Assert.Equal(50f, cells.CellSize);
        Assert.Equal(Enumerable.Range(-4, 9).Select(static x => new Vector2I(x, 0)), cells.Cells);
        Assert.Equal("Assets/Worlds/town.cells/-4_0.mfscene", cells.PathOf(new Vector2I(-4, 0)));
        Assert.All(cells.Cells, cell => Assert.True(ResourceLoader.Exists(cells.PathOf(cell))));
        Assert.Single(Directory.GetFiles(Path.Combine(_project, "Assets/Worlds/town.cells/shared")));

        // The level keeps the player and gets an entity that brings the cells.
        Assert.Equal(2, ResourceLoader.Load<EntityScene>(Level).Prefab.Count);
    }

    [Fact]
    public void WhatIsNearIsThereInTheFirstFrameAndGoesWhenTheSourceLeaves()
    {
        MakeTown(400);
        Start();
        Tick();

        // Cells whose edge is within 60 + 20 m: those up to 2 away, which reach to 125 m.
        Assert.True(Streaming.IsSettled);
        Assert.Equal(5, Streaming.LoadedCells);
        Assert.Equal(Enumerable.Range(-12, 25), Houses());

        MoveTo(300f);
        Tick(3);
        Assert.Equal(Enumerable.Range(18, 23), Houses());
        Assert.Equal((23 * 2) + 2, World.EntityCount);
    }

    [Fact]
    public void ACellStaysAWhileBeyondWhereItLoads()
    {
        MakeTown(400);
        Start();
        Tick();

        MoveTo(20f); // cell -2 ends at -75: 95 m away, more than the 80 it loads at and less than the 100 it goes at
        Tick(3);
        Assert.Contains(-12, Houses());
        MoveTo(30f);
        Tick(3);
        Assert.DoesNotContain(-12, Houses());
    }

    [Fact]
    public void WorkersLoadWhatIsNear()
    {
        MakeTown(400);
        Start(here: false);
        for (var i = 0; i < 5000 && (i == 0 || Streaming.LoadedCells < 5); i++)
        {
            Tick();
            Assert.True(!Streaming.IsSettled || Streaming.LoadedCells >= 3, $"settled in frame {i} with {Streaming.LoadedCells} cells");
            Thread.Sleep(1);
        }

        Assert.True(Streaming.IsSettled);
        Assert.Equal(25, Houses().Length);
    }

    // A source that leaves and comes back while the worker still reads: the cell must not stay away for good.
    [Fact]
    public void ACellThatWasToldToStopAndIsWantedAgainIsRead()
    {
        MakeTown(400);
        Start(here: false);
        for (var i = 0; i < 40; i++)
        {
            MoveTo(0f);
            Tick();
            MoveTo(5000f);
            Tick();
        }

        MoveTo(0f);
        for (var i = 0; i < 5000 && (i == 0 || Streaming.LoadedCells < 5); i++) // settled is what is within the radius: the fifth is only ahead
        {
            Tick();
            Thread.Sleep(1);
        }

        Assert.True(Streaming.IsSettled);
        Assert.Equal(25, Houses().Length);
    }

    [Fact]
    public void AWorldWhoseGroundIsStillLeavingIsNotSettled()
    {
        MakeTown(20, static world =>
        {
            for (var i = 0; i < 2000; i++)
                world.Spawn(new LocalTransform(new Vector3(1f, i * 0.001f, 0f)), new House { Number = 1000 + i });
        });
        Start();
        Tick(3);
        var all = Houses().Length;
        Assert.True(Streaming.IsSettled);
        Streaming.EntitiesPerFrame = 500;
        MoveTo(5000f);
        Tick(2);
        MoveTo(0f);
        Tick();
        Assert.InRange(Houses().Length, 1, all - 1);
        Assert.False(Streaming.IsSettled);
        for (var i = 0; i < 5000 && !Streaming.IsSettled; i++)
        {
            Tick();
            Thread.Sleep(1);
        }

        Assert.InRange(Houses().Length, 2001, all);
    }

    [Fact]
    public void WhatIsNotNeededYetComesInParts()
    {
        MakeTown(20, static world =>
        {
            for (var i = 0; i < 2000; i++)
                world.Spawn(new LocalTransform(new Vector3(120f, i, 0f)), new House { Number = 1000 + i });
        });
        Start();
        Streaming.EntitiesPerFrame = 500;
        Tick(); // cell 2 begins at 75 m: within what loads, but beyond what must be there
        Assert.InRange(Houses().Length, 500, 800);
        Tick(4);
        Assert.Equal(2005, Houses().Length);

        MoveTo(-300f);
        Tick(2);
        Assert.InRange(Houses().Length, 1000, 1600);
        Tick(5);
        Assert.Empty(Houses());
    }

    [Fact]
    public void WhatRefersToEachOtherComesTogether()
    {
        MakeTown(20, static world =>
        {
            for (var i = 0; i < 1000; i++)
            {
                var chest = world.Spawn(new LocalTransform(new Vector3(0f, i, 5f)), new House { Number = i });
                world.Spawn(new LocalTransform(new Vector3(200f, 0f, 0f)), new Guards { What = chest }); // stands in another cell, but goes with the chest
            }
        });
        Start();
        Tick();

        var guards = 0;
        foreach (var chunk in World.Query<Guards>())
        {
            foreach (ref readonly var it in chunk.ReadColumn<Guards>())
            {
                Assert.True(World.Has<House>(it.What));
                guards++;
            }
        }

        Assert.Equal(1000, guards);
    }

    [Fact]
    public void ACellThatGoesTakesItsMeshesAlong()
    {
        MakeTown(400);
        Start();
        MoveTo(5000f);
        Tick(); // the engine makes a mesh of its own
        var before = ResourceTable<Mesh>.Count;
        for (var i = 0; i < 3; i++)
        {
            MoveTo(0f);
            Tick(3);
            Assert.Equal(before + 1, ResourceTable<Mesh>.Count); // one for all cells
            Assert.Equal(25, Houses().Length);
            foreach (var chunk in World.Query<MeshInstance>())
                Assert.NotNull(chunk.ReadColumn<MeshInstance>()[0].Mesh.Value);

            MoveTo(5000f);
            Tick(5);
            Assert.Equal(before, ResourceTable<Mesh>.Count);
            Assert.False(ResourceLoader.IsCached("Assets/Worlds/town.cells/0_0.mfscene"));
        }
    }

    [Fact]
    public void TheGameHearsWhatComesAndGoes()
    {
        MakeTown(20);
        Start();
        var events = World.ReadEvents<CellStreamed>();
        Tick();
        Assert.Equal([(new Vector2I(0, 0), true)], Read());

        MoveTo(1000f);
        Tick();
        Assert.Equal([(new Vector2I(0, 0), false)], Read());
        Assert.NotEmpty(Houses()); // still there, to save what the player did
        Tick();
        Assert.Empty(Houses());

        (Vector2I, bool)[] Read()
        {
            var read = new List<(Vector2I, bool)>();
            foreach (ref readonly var it in events.Read())
                read.Add((it.Cell, it.IsLoaded));
            return [.. read];
        }
    }

    [Fact]
    public void AnotherLevelBeginsWithoutTheCells()
    {
        MakeTown(400);
        Start();
        Tick();
        _tree!.UnloadCurrentScene();
        Assert.Equal(0, World.EntityCount);
        Tick(2);
        Assert.Equal(0, Streaming.LoadedCells);
    }

    [Fact]
    public void ACellThatCannotBeReadDoesNotKeepTheOthersAway()
    {
        MakeTown(400);
        File.WriteAllText(Path.Combine(_project, "Assets/Worlds/town.cells/1_0.mfscene"), "{");
        Start();
        Tick(5);
        Assert.Equal(4, Streaming.LoadedCells);
        Assert.False(Streaming.IsLoaded(new WorldPosition(default, new Vector3(50f, 0f, 0f))));
        Assert.True(Streaming.IsLoaded(new WorldPosition(default, new Vector3(0f, 0f, 500f)))); // there is no cell
    }

    [Fact]
    public void ASourceFarFromTheOriginHasItsOwnCells()
    {
        MakeTown(20, static world => world.Spawn(new WorldCell(10_000, 0, 0), new LocalTransform(Vector3.Zero), new House { Number = 77 }));
        Start();
        World.Add(Source(), new WorldCell(10_000, 0, 0));
        Tick();
        Assert.Equal([77], Houses());
    }

    // The far cells, by where they are along X, and whether they are drawn.
    private Dictionary<int, bool> Stands()
    {
        var stands = new Dictionary<int, bool>();
        foreach (var chunk in World.Query<MeshInstance>())
        {
            for (var row = 0; row < chunk.Count; row++)
            {
                var instance = chunk.ReadColumn<MeshInstance>()[row];
                if (instance.ShadowCasterLod != ShadowCasterLod.Coarse)
                    continue;
                var cell = World.TryGet<WorldCell>(chunk.Entities[row], out var at) ? at : default;
                stands.Add((int)MathF.Round((World.Read<LocalTransform>(chunk.Entities[row]).Translation.X + (cell.X * WorldCell.Size)) / 50f), instance.Visible);
            }
        }

        return stands;
    }

    [Fact]
    public void ACellThatIsNotThereHasAStandIn()
    {
        MakeTown(400, far: 200f);
        Start();
        Tick();

        // Within 200 + 20 m of the source, and hidden where the cell itself is.
        Assert.True(Streaming.IsSettled);
        Assert.Equal(5, Streaming.LoadedCells);
        Assert.Equal(Enumerable.Range(-4, 9), Stands().Keys.Order());
        Assert.All(Stands(), static it => Assert.Equal(Math.Abs(it.Key) > 2, it.Value));

        // Nowhere is there neither, in any frame of a walk.
        for (var x = 0f; x <= 150f; x += 5f)
        {
            MoveTo(x);
            Tick();
            var houses = Houses().ToHashSet();
            foreach (var (cell, visible) in Stands())
                Assert.True(visible || houses.Contains(cell * 5), $"nothing in cell {cell} with the source at {x}");
        }

        Assert.False(Stands()[3]);
        Assert.True(Stands()[-1]);
    }

    [Fact]
    public void AStandInIsOneSimpleMesh()
    {
        const int size = 20;
        MakeTown(size, static world =>
        {
            var paint = new[] { System.Drawing.Color.Red, System.Drawing.Color.Blue }
                .Select(static color => ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = color })).ToArray();
            var wall = ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(4f, 3f, 0.3f) });
            var lamp = ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(0.1f, 0.1f, 0.1f) });
            for (var i = 0; i < 200; i++) // a wall of 40 x 60 m
                world.Spawn(new LocalTransform(new Vector3(500f + (4f * (i % 10)) - 18f, 1.5f + (3f * (i / 10)), 7f)), new MeshInstance(wall, paint[i / 100]));
            for (var i = 0; i < 50; i++)
                world.Spawn(new LocalTransform(new Vector3(500f, i, 0f)), new MeshInstance(lamp, paint[0]));
        }, far: 1000f);

        var cells = ResourceLoader.Load<StreamedCells>(Cells);
        var prefab = ResourceLoader.Load<EntityScene>(cells.FarPathOf(new Vector2I(10, 0))).Prefab;
        Assert.Equal(1, prefab.Count);
        using var world = new World();
        var mesh = world.Read<MeshInstance>(world.Spawn(prefab)).Mesh.Value!;
        Assert.Equal(1, mesh.SurfaceCount); // both colours are in the vertices
        var surface = mesh.GetSurface(0);
        surface.Validate();
        Assert.InRange(surface.IndexCount / 3, 4, MeshSimplifier.IsAvailable ? 200 : 900); // of 3,000
        Assert.Contains(surface.Colors, static it => it is { X: 1f, Z: 0f });
        Assert.Contains(surface.Colors, static it => it is { X: 0f, Z: 1f });
        Assert.InRange(mesh.Bounds.Size.X, 39f, 41f);
        Assert.InRange(mesh.Bounds.Size.Y, 59f, 61f);
        Assert.InRange(mesh.Bounds.Center.Z, 6.5f, 7.5f);
        var triangles = surface.Indices.Chunk(3).Select(it => Vector3.Cross(surface.Positions[it[1]] - surface.Positions[it[0]], surface.Positions[it[2]] - surface.Positions[it[0]]) / 2f);
        Assert.InRange(triangles.Where(static it => it.Z > 0f).Sum(static it => it.Z), 2300f, 2500f); // faces the same way as before
    }

    [Fact]
    public void TheGroundToWalkOnIsStreamedInTiles()
    {
        // 450 × 50 m of floor; each cell gets its own piece of the ground.
        using (var world = new World())
        {
            world.Spawn(new LocalTransform(new Vector3(0f, -0.5f, 0f)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(450f, 1f, 50f) }));
            var tiles = GroundBaker.SpawnTiles(world, new NavigationMesh { TileSize = 50f }, world.Query<Body3D>(), out var error);
            Assert.True(tiles.Count == 9, error ?? $"{tiles.Count} tiles");
            world.Spawn(new LocalTransform(Vector3.Zero), new StreamingSource { Radius = 60f, Ahead = 20f });
            StreamedCells.Split(world, Cells, cellSize: 50f, stays: static (it, entity) => it.Has<Body3D>(entity), farDetail: 0f);
            EntityScene.FromWorld(world).Save(Level);
        }

        ResourceLoader.ClearCache();
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        var navigation = new NavigationServer3D();
        servers.Register(navigation);
        _tree = new SceneTree(servers) { LoadsCellsHere = true };
        _tree.ChangeSceneToFile(Level);
        Tick(10);
        var walker = World.Spawn(new LocalTransform(Vector3.Zero), new PathAgent3D(new Vector3(200f, 0f, 10f)), new StreamingSource { Radius = 60f, Ahead = 20f });
        Tick(2);
        var map = navigation.GetMap(_tree.Root.World3D);
        Assert.InRange(map.Meshes.Count, 2, 6);
        Assert.Equal(GridPathStatus.Partial, navigation.PathOf(World.Read<PathAgent3D>(walker))!.Status);
        for (var i = 0; i < 900 && World.Read<PathAgent3D>(walker).State != PathAgentState.Arrived; i++)
        {
            ref var place = ref World.Get<LocalTransform>(walker);
            var by = World.Read<PathAgent3D>(walker).Next - place.Translation;
            place.Translation += by / MathF.Max(by.Length(), 1f) * 0.3f;
            Tick();
        }

        Assert.Equal(PathAgentState.Arrived, World.Read<PathAgent3D>(walker).State);
    }

    private static float HeightOfTheHills(float x, float z) => 10f + (8f * MathF.Sin(x / 30f) * MathF.Cos(z / 40f));

    [Fact]
    public void TheGroundIsStreamedInTiles()
    {
        // Nine terrains of 64 m in a row, each the ground of a cell.
        var palette = new TerrainMaterial3D { Surfaces = [new TerrainSurface { Color = System.Drawing.Color.Lime }] };
        using (var world = new World())
        {
            for (var i = -4; i <= 4; i++)
            {
                var data = TerrainData.Create(TerrainProfile.Faceted, 64, 2f);
                var corner = new Vector3((i * 64f) - 32f, 0f, -32f);
                data.SetHeightsFrom((x, z) => HeightOfTheHills(corner.X + x, corner.Z + z));
                world.Spawn(new LocalTransform(corner), new MainframeEngine.Ecs.Terrain(ResourceHandle.Of(data), ResourceHandle.Of<Material>(palette)));
            }

            world.Spawn(new LocalTransform(Vector3.Zero), new StreamingSource { Radius = 60f, Ahead = 20f, Far = 1000f });
            StreamedCells.Split(world, Cells, cellSize: 64f);
            EntityScene.FromWorld(world).Save(Level);
        }

        ResourceLoader.ClearCache();
        var cells = ResourceLoader.Load<StreamedCells>(Cells);
        Assert.Equal(Enumerable.Range(-4, 9).Select(static x => new Vector2I(x, 0)), cells.Cells);
        Assert.Equal(cells.Cells, cells.FarCells);

        // A stand-in follows the hills, is painted, and faces up and outwards.
        using (var far = new World())
        {
            var surface = far.Read<MeshInstance>(far.Spawn(ResourceLoader.Load<EntityScene>(cells.FarPathOf(new Vector2I(2, 0))).Prefab)).Mesh.Value!.GetSurface(0);
            surface.Validate();
            foreach (var position in surface.Positions.Take(17 * 17))
                Assert.InRange(position.Y - HeightOfTheHills(128f + position.X, position.Z), -0.01f, 0.01f);
            Assert.All(surface.Colors, static it => Assert.Equal(new Vector4(0f, 1f, 0f, 1f), it));
            for (var i = 0; i < surface.IndexCount; i += 3)
            {
                var (a, b, c) = (surface.Positions[surface.Indices[i]], surface.Positions[surface.Indices[i + 1]], surface.Positions[surface.Indices[i + 2]]);
                var facing = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                Assert.True(facing.Y > 0.5f || Vector3.Dot(facing, a with { Y = 0f }) > 20f, $"{a} {b} {c}");
            }
        }

        Start();
        Tick(2);
        var ground = World.Resource<Terrains>();
        Assert.Equal(3, ground.Count);
        var loaded = ResourceTable<TerrainData>.Count;
        var meshes = ResourceTable<Mesh>.Count;
        for (var x = 0f; x <= 190f; x += 4f)
        {
            MoveTo(x);
            Tick();
            Assert.True(ground.TryGetHeight(x, 0f, out var height), $"no ground at {x}");
            Assert.InRange(height - HeightOfTheHills(x, 0f), -0.1f, 0.1f);
        }

        Assert.NotNull(ground.At(190f, 0f)!.NeighborNegativeX);
        Assert.False(ground.TryGetHeight(0f, 0f, out _));
        MoveTo(700f); // no cells near: only the stand-ins stay
        Tick(10);
        Assert.Equal(0, ground.Count);
        MoveTo(0f);
        Tick(10);
        Assert.Equal(3, ground.Count);
        Assert.Equal(loaded, ResourceTable<TerrainData>.Count);
        Assert.Equal(meshes, ResourceTable<Mesh>.Count);
    }

    [Fact]
    public void AnExportedGameReadsItsCellsFromThePack()
    {
        MakeTown(400);
        var pack = Path.Combine(_project, PackFormat.FileName);
        PackWriter.Write(pack, PackWriter.GameFiles(_project));
        Directory.Delete(Path.Combine(_project, AssetDatabase.ContentFolder), recursive: true);
        using var source = new PackContentSource(PackReader.Open(pack), _project);
        using (ContentFiles.Mount(source))
        {
            Start();
            Tick();
            Assert.Equal(25, Houses().Length);
            _tree!.Shutdown();
            _tree = null;
        }
    }

    [Fact]
    public void NothingIsAllocatedWhileTheSourceStaysWhereItIs()
    {
        MakeTown(400);
        Start();
        Tick(20);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                Streaming.Advance();
        }));
    }
}
