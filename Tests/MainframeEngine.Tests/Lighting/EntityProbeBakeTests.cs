using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>Light probes baked from entities (docs/rendering/lights-of-entities.md#baking-probes, ADR 0397). The bake itself has its tests with the node: it is the same code.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class EntityProbeBakeTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly ResourceHandle<Mesh> _box = ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(1f, 2f, 1f) });

    private World World => _tree.World;

    private LightProbeBakes Bakes => World.Resource<LightProbeBakes>();

    public void Dispose() => _tree.Shutdown();

    private static LightProbeBakeSettings Settings() => new() { ProbeSpacing = new Vector3(2f), RaysPerProbe = 64, Bounces = 1, RebakeProbesPerFrame = 8 };

    private Entity Volume(LightProbeBakeSettings? settings = null, bool whenStale = false) => World.Spawn(
        new LocalTransform(new Vector3(0f, 2.5f, 0f)),
        new LightProbeBake(ResourceHandle.Of(settings ?? Settings())) { Size = new Vector3(12f, 4f, 12f), WhenStale = whenStale });

    private Entity Floor() => World.Spawn(LocalTransform.Identity, new MeshInstance(ResourceHandle.Of<Mesh>(new PlaneMesh { Size = new Vector2(40f, 40f) })));

    private Entity Box(Vector3 at) => World.Spawn(new LocalTransform(at), new MeshInstance(_box));

    private void Tick() => _tree.Tick(new GameTime { DeltaTime = 1f / 60f });

    private void Run(int frames)
    {
        for (var i = 0; i < frames; i++)
            Tick();
    }

    private void TickUntil(Func<bool> done)
    {
        for (var i = 0; i < 20_000 && !done(); i++) // a hang guard
        {
            Thread.Sleep(1);
            Tick();
        }

        Assert.True(done());
    }

    private static float Visibility(LightProbeData data, int probe) => data.Coefficients[probe * LightProbeData.CoefficientsPerProbe];

    [Fact]
    public void EntitiesBakeTheProbesOfTheirNodes()
    {
        var cancel = TestContext.Current.CancellationToken;
        var ground = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16);
        ground.SetHeightsFrom(static (x, z) => 0.3f * MathF.Sin(x * 0.3f) * MathF.Cos(z * 0.2f));
        var box = new BoxMesh { Size = new Vector3(1f, 2f, 1f) };
        var red = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.Red };
        var leaves = new StandardMaterial3D { AlbedoColor = System.Drawing.Color.Green }; // a Tree3D without materials of its own is baked grey
        var copies = new MultiMesh { Mesh = box, Transforms = [new Transform3D(Basis.Identity, new Vector3(3f, 1f, 3f)), new Transform3D(Basis.Identity, new Vector3(-3f, 1f, 3f))] };
        TreeSpecies[] species = [new() { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = [1, 2] }];
        TreePlacement[] trees = [new(new Vector3(-4f, 0f, -4f), 0.5f, 1f, 0), new(new Vector3(4f, 0f, -4f), 1f, 1.2f, 0)];

        var nodes = new SceneTree { EditMode = true };
        var root = new Node3D();
        root.AddChild(new Terrain3D { Data = ground, Position = new Vector3(-32f, 0f, -32f) });
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-50f, 30f, 0f), Energy = 2f };
        root.AddChild(sun);
        root.AddChild(new WorldEnvironment { AmbientColor = new Vector3(0.4f, 0.5f, 0.6f) });
        root.AddChild(new MeshInstance3D { Mesh = box, MaterialOverride = red, Position = new Vector3(1f, 1f, 0f) });
        root.AddChild(new MultiMeshInstance3D { Multimesh = copies });
        root.AddChild(new Tree3D { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seed = 5, BarkMaterial = red, LeafMaterial = leaves, Position = new Vector3(0f, 0f, 4f) });
        var scatter = new TreeScatter { Species = species };
        scatter.SetPlacements(trees);
        root.AddChild(scatter);
        var node = new LightProbeVolume
        {
            Position = new Vector3(0f, 2.5f, 0f),
            Size = new Vector3(12f, 4f, 12f),
            ProbeSpacing = new Vector3(2f),
            RaysPerProbe = 64,
            Bounces = 1,
        };
        root.AddChild(node);
        nodes.Root.AddChild(root);
        var expected = node.Bake(cancellation: cancel);

        World.Spawn(new LocalTransform(new Vector3(-32f, 0f, -32f)), new MainframeEngine.Ecs.Terrain(ResourceHandle.Of(ground)));
        World.Spawn(new LocalTransform(Vector3.Zero, sun.Transform.Basis.GetRotation()), DirectionalLightSource.From(sun));
        World.SetResource(new SceneEnvironment { AmbientColor = new Vector3(0.4f, 0.5f, 0.6f) });
        World.Spawn(new LocalTransform(new Vector3(1f, 1f, 0f)), new MeshInstance(ResourceHandle.Of<Mesh>(box), ResourceHandle.Of<Material>(red)));
        World.Spawn(LocalTransform.Identity, new MultiMeshInstance(ResourceHandle.Of(copies)));
        World.Spawn(new LocalTransform(new Vector3(0f, 0f, 4f)), new TreeInstance(ResourceHandle.Of(new TreeSpecies { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = [5], BarkMaterial = red, LeafMaterial = leaves })));
        World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(new TreePlacements(species, trees))));
        // Not in a bake: what moves, what is hidden, and what the engine spawns to show the ground and the trees.
        World.Spawn(new LocalTransform(new Vector3(0f, 1f, -2f)), new MeshInstance(_box) { GIMode = GIMode.Dynamic });
        World.Spawn(new LocalTransform(new Vector3(0f, 1f, -2f)), new MeshInstance(_box) { Visible = false });
        var volume = Volume();
        Tick();
        var actual = Bakes.Bake(volume, cancellation: cancel);

        Assert.Equal((expected.Probes, expected.InvalidProbes), (actual.Probes, actual.InvalidProbes));
        var a = expected.Data.Coefficients;
        var b = actual.Data.Coefficients;
        Assert.Equal(a.Length, b.Length);
        for (var i = 0; i < a.Length; i++)
            Assert.True(MathF.Abs(a[i] - b[i]) < 0.0001f, $"Coefficient {i}: {b[i]}, of the nodes {a[i]}.");
        Assert.Same(actual.Data, World.Read<LightProbes>(volume).Data.Value);
        nodes.Shutdown();
    }

    [Fact]
    public void ABakeBeforeTheFirstFrameSeesTheWorld()
    {
        var cancel = TestContext.Current.CancellationToken;
        Floor();
        World.Spawn(new LocalTransform(new Vector3(2f, 1f, 0f)), default(GlobalTransform), new MeshInstance(_box));
        var volume = Volume();
        World.Add(volume, default(GlobalTransform));
        var first = Bakes.Bake(volume, cancellation: cancel).Data.Coefficients.ToArray();
        Tick();
        Assert.Equal(first, Bakes.Bake(volume, cancellation: cancel).Data.Coefficients.ToArray());
    }

    [Fact]
    public void AStaleBakeIsMadeAgainInTheBackground()
    {
        using var baked = World.ReadEvents<LightProbesBaked>();
        Floor();
        Box(new Vector3(2f, 1f, 0f));
        var box = Box(new Vector3(-2f, 1f, 1f));
        var volume = Volume(whenStale: true);
        TickUntil(() => World.Has<LightProbes>(volume));
        var data = World.Read<LightProbes>(volume).Data.Value!;
        Assert.True(data.HasData);
        Assert.Same(data, _tree.Root.World3D.EntityProbes!.RenderData);
        Assert.False(Bakes.IsBaking(volume));
        Assert.Equal([new LightProbesBaked(volume)], baked.Read().ToArray());

        // Where an entity is in memory does not matter, but where it stands does.
        Assert.True(Bakes.IsCurrent(volume));
        World.Add(box, new VisibilityRange(0f, 100f));
        Assert.True(Bakes.IsCurrent(volume));
        World.Get<LocalTransform>(box).Translation.X = -3f;
        Assert.False(Bakes.IsCurrent(volume));

        // Data from elsewhere is looked at once more.
        World.Get<LightProbes>(volume).Data = ResourceHandle.Of(new LightProbeData());
        TickUntil(() => World.Read<LightProbes>(volume).Data.Value is { HasData: true });
        Assert.NotSame(data, World.Read<LightProbes>(volume).Data.Value);
        Assert.True(Bakes.IsCurrent(volume));
    }

    [Fact]
    public void WhatWasBuiltIsBakedAroundIt()
    {
        using var rebaked = World.ReadEvents<LightProbesRebaked>();
        Floor();
        var volume = Volume();
        var data = Bakes.Bake(volume, cancellation: TestContext.Current.CancellationToken).Data;
        var beside = data.Grid.Index(4, 0, 3); // (2, 0.5, 0)
        var before = Visibility(data, beside);

        World.Spawn(new LocalTransform(new Vector3(0f, 2f, 0f)), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(2f, 4f, 2f) })));
        Bakes.Invalidate(new Aabb(new Vector3(-1f, 0f, -1f), new Vector3(1f, 4f, 1f)));
        Assert.True(Bakes.IsRebaking(volume));
        var uploaded = false;
        TickUntil(() =>
        {
            uploaded |= _tree.Root.World3D.EntityProbes?.TakeDirtySlices(out _, out _, out var visibility) == true && visibility;
            return !Bakes.IsRebaking(volume);
        });

        Assert.True(uploaded);
        Assert.Same(data, World.Read<LightProbes>(volume).Data.Value);
        Assert.True(Visibility(data, beside) < before - 0.05f, $"Beside the tower {Visibility(data, beside)}, before {before}.");
        Assert.Equal([new LightProbesRebaked(volume)], rebaked.Read().ToArray());

        // Another one reads only what is new.
        var cache = Bakes.BakingOf(volume).RebakeCache!;
        Box(new Vector3(4f, 1f, 4f));
        Bakes.Invalidate(volume, new Aabb(new Vector3(3.5f, 0f, 3.5f), new Vector3(4.5f, 2f, 4.5f)));
        TickUntil(() => !Bakes.IsRebaking(volume));
        Assert.Equal((3, 1), (cache.NodeCount, cache.NodesRead));
    }

    [Fact]
    public void TheBounceFollowsTheDay()
    {
        Floor();
        World.Spawn(new LocalTransform(new Vector3(5f, 2f, 0f)), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(0.4f, 4f, 10f) })));
        var sun = World.Spawn(LocalTransform.Identity, new DirectionalLightSource());
        World.SetResource(new SceneEnvironment());
        var day = World.Spawn(new DayCycle(sun, default) { TimeOfDay = 12f });
        var settings = Settings();
        (settings.Relight, settings.RelightRays) = (true, 16);
        var volume = Volume(settings);
        Tick();
        var data = Bakes.Bake(volume, cancellation: TestContext.Current.CancellationToken).Data;
        Assert.NotNull(data.Relight);
        var baking = Bakes.BakingOf(volume);
        TickUntil(() => baking.Relighter is { IsIdle: true, Hour: 12f });
        var noon = data.Coefficients.ToArray();
        Assert.True(Bakes.IsCurrent(volume));

        World.Get<DayCycle>(day).TimeOfDay = 17f;
        TickUntil(() => baking.Relighter is { IsIdle: true, Hour: 17f });
        Assert.NotEqual(noon, data.Coefficients.ToArray());
        Assert.True(Bakes.IsCurrent(volume)); // at any hour
    }

    [Fact]
    public void ProbesFollowTheTerrainOfAnEntity()
    {
        static ResourceHandle<TerrainData> Flat(float height)
        {
            var data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16);
            data.SetHeightsFrom((_, _) => height);
            return ResourceHandle.Of(data);
        }

        var corner = new LocalTransform(new Vector3(-32f, 1f, -32f));
        World.Spawn(corner, new MainframeEngine.Ecs.Terrain(Flat(0f)));
        var high = World.Spawn(corner, new MainframeEngine.Ecs.Terrain(Flat(4f)));
        var settings = Settings();
        (settings.Layout, settings.LayerHeights) = (ProbeLayout.TerrainFollowing, [0.5f, 2f]);
        var volume = Volume(settings);
        Assert.Equal(1f, Bakes.Bake(volume, cancellation: TestContext.Current.CancellationToken).Data.Ground[0], 2);
        World.Get<LightProbeBake>(volume).Terrain = high;
        Assert.Equal(5f, Bakes.Bake(volume, cancellation: TestContext.Current.CancellationToken).Data.Ground[0], 2);
    }

    [Fact]
    public void AVolumeThatGoesStopsItsBake()
    {
        Floor();
        var volume = Volume();
        Bakes.BakeInBackground(volume);
        var baking = Bakes.BakingOf(volume);
        World.Despawn(volume);
        Tick();
        Assert.Null(baking.PendingBake);
        Assert.False(Bakes.IsBaking(volume));
        Assert.Throws<ArgumentException>(() => Bakes.BakeInBackground(volume));

        var other = Volume(); // which may have its place
        Tick();
        Assert.NotSame(baking, Bakes.BakingOf(other));
        Assert.False(Bakes.IsBaking(other));
    }

    [Fact]
    public void AVolumeOfANodeSeesTheEntitiesOfItsWorld()
    {
        Floor();
        var node = new LightProbeVolume { Position = new Vector3(0f, 2.5f, 0f), Size = new Vector3(4f), ProbeSpacing = new Vector3(2f), RaysPerProbe = 32, Bounces = 0 };
        _tree.Root.AddChild(node);
        var hash = node.CurrentBakeHash();
        Box(new Vector3(0f, 1f, 0f));
        Assert.NotEqual(hash, node.CurrentBakeHash());
    }

    [Fact]
    public void AVolumeWithNothingToDoAllocatesNothing()
    {
        Floor();
        var volume = Volume(whenStale: true);
        TickUntil(() => World.Has<LightProbes>(volume));
        Run(10);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Run(60)));
    }

    [Fact]
    public void ASceneOfNodesBecomesOneThatBakes()
    {
        var root = new Node3D { Name = "Level" };
        root.AddChild(new LightProbeVolume
        {
            Name = "Probes",
            Position = new Vector3(1f, 2f, 3f),
            Size = new Vector3(8f, 4f, 8f),
            Bounces = 2,
            Layout = ProbeLayout.TerrainFollowing,
            LayerHeights = [1f, 3f],
            Terrain = "../Ground",
            BakeWhenStale = true,
            Energy = 0.5f,
            OcclusionTint = System.Drawing.Color.FromArgb(255, 0, 255, 0),
        });
        root.AddChild(new Terrain3D { Name = "Ground", Data = TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16) });
        root.AddChild(new MeshInstance3D { Name = "Door", Mesh = new BoxMesh(), GIMode = GIMode.Dynamic });
        var converted = NodeTwins.Convert(root, out var problems)!;
        Assert.Empty(problems);

        var loaded = EntityScene.Parse(converted.ToJson(), "Level").Spawn(World);
        var volume = loaded["Probes"];
        var bake = World.Read<LightProbeBake>(volume);
        Assert.Equal((new Vector3(8f, 4f, 8f), true, loaded["Ground"]), (bake.Size, bake.WhenStale, bake.Terrain));
        var settings = bake.Settings.Value!;
        Assert.Equal((2, ProbeLayout.TerrainFollowing), (settings.Bounces, settings.Layout));
        Assert.Equal([1f, 3f], settings.LayerHeights);
        Assert.Equal((0.5f, new Color(0f, 1f, 0f)), (World.Read<LightProbes>(volume).Energy, World.Read<LightProbes>(volume).OcclusionTint));
        Assert.Equal(GIMode.Dynamic, World.Read<MeshInstance>(loaded["Door"]).GIMode);
    }
}
