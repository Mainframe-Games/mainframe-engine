using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Trees;

namespace MainframeEngine.Tests.Lighting;

/// <summary>Light probes baked from entities (docs/rendering/lights-of-entities.md#baking-probes, ADR 0397). <see cref="LightProbeTests"/> has those of the bake itself.</summary>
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
    public void ABakeSeesTheGroundTreesAndMeshesThatStandStill()
    {
        var cancel = TestContext.Current.CancellationToken;
        TreeSpecies[] species = [new() { Preset = "Bush 2", Style = TreeStyle.LowPoly, Seeds = [1, 2] }];
        World.SetResource(new SceneEnvironment { AmbientColor = new Vector3(0.4f, 0.5f, 0.6f) });
        var volume = Volume();
        var seen = Coefficients();

        World.Spawn(LocalTransform.Identity, new DirectionalLightSource { Energy = 0f });
        World.Spawn(new LocalTransform(new Vector3(0f, 1f, -2f)), new MeshInstance(_box) { GIMode = GIMode.Dynamic });
        World.Spawn(new LocalTransform(new Vector3(0f, 1f, -2f)), new MeshInstance(_box) { Visible = false });
        Assert.Equal(seen, Coefficients()); // no light, what moves, what is hidden

        Changes(() => World.Spawn(new LocalTransform(new Vector3(-32f, 0f, -32f)), new MainframeEngine.Ecs.Terrain(ResourceHandle.Of(TerrainData.Create(TerrainProfile.Realistic, 64, 1f, 16)))));
        Changes(() => World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -1f)), new DirectionalLightSource { Energy = 2f }));
        Changes(() => Box(new Vector3(1f, 1f, 0f)));
        Changes(() => World.Spawn(LocalTransform.Identity, new MultiMeshInstance(ResourceHandle.Of(new MultiMesh { Mesh = _box.Value, Transforms = [new Transform3D(Basis.Identity, new Vector3(3f, 1f, 3f))] }))));
        Changes(() => World.Spawn(new LocalTransform(new Vector3(0f, 0f, 4f)), new TreeInstance(ResourceHandle.Of(species[0]))));
        Changes(() => World.Spawn(LocalTransform.Identity, new Forest(ResourceHandle.Of(new TreePlacements(species, [new TreePlacement(new Vector3(-4f, 0f, -4f), 0.5f, 1f, 0)])))));

        float[] Coefficients()
        {
            Tick();
            return Bakes.Bake(volume, cancellation: cancel).Data.Coefficients.ToArray();
        }

        void Changes(Func<Entity> spawn)
        {
            spawn();
            var now = Coefficients();
            Assert.NotEqual(seen, now);
            seen = now;
        }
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
        Assert.Equal((3, 1), (cache.InputCount, cache.InputsRead));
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
    public void AVolumeWithNothingToDoAllocatesNothing()
    {
        Floor();
        var volume = Volume(whenStale: true);
        TickUntil(() => World.Has<LightProbes>(volume));
        Run(10);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Run(60)));
    }
}
