using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Water;

/// <summary>Rivers, seas and spray of entities (docs/worlds/water.md#water-of-entities, ADR 0395). The meshes and the answers are those of the nodes' tests: it is the same code.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class EntityWaterTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    private World World => _h.Tree.World;

    private Rivers Rivers => World.Resource<Rivers>();

    private WaterQueries Water => World.Resource<WaterQueries>();

    public void Dispose() => _h.Dispose();

    private static Curve3D Straight() => RiverBuilderTests.StraightCurve(length: 24f, width: 4f, depth: 0.6f);

    private Entity Spawn(Curve3D curve, Vector3 at) => World.Spawn(new LocalTransform(at), new River(ResourceHandle.Of(curve)));

    [Fact]
    public void ARiverAnswersLikeTheNodeAndFollowsItsCurveAndPlace()
    {
        var at = new Vector3(16, 1.8f, 28);
        var node = _h.Add(new River3D { Curve = Straight(), Position = at });
        Assert.True(node.TrySample(new Vector3(16.5f, 0, 15), out var expected));
        node.Free();

        var curve = Straight();
        var river = Spawn(curve, at);
        Assert.Null(Rivers.Of(river));
        _h.Run(1);
        Assert.True(Water.TrySample(new Vector3(16.5f, 0, 15), out var sample));
        Assert.Equal(expected, sample);
        Assert.Equal(24f, Rivers.Of(river)!.Length, 1);
        var (ribbon, falls, _) = Rivers.PartsOf(river);
        Assert.IsType<WaterMaterial3D>(World.Get<MeshInstance>(ribbon).Material.Value);
        Assert.True(falls.IsNull);

        World.Get<LocalTransform>(river).Translation += new Vector3(100, 1, 0);
        curve.SetPointWidth(0, 10f);
        curve.SetPointWidth(1, 10f);
        _h.Run(1);
        Assert.Equal(0f, Water.WaterDepthAt(new Vector3(16.5f, 0, 15)));
        Assert.Equal(2.8f, Water.SurfaceHeightAt(new Vector3(120, 0, 15)), 2);
        Assert.Equal(new Vector3(116, 2.8f, 28), World.Get<GlobalTransform>(ribbon).Translation);

        World.Remove<River>(river);
        _h.Run(1);
        Assert.False(World.IsAlive(ribbon));
        Assert.Empty(Water.Bodies);
    }

    [Fact]
    public void FallsHaveAJetAndSpray()
    {
        var river = Spawn(WaterSceneTests.StepCurve(), default);
        _h.Run(1);
        var (_, falls, sprays) = Rivers.PartsOf(river);
        Assert.IsType<WaterfallMaterial3D>(World.Get<MeshInstance>(falls).Material.Value);
        var spray = Assert.Single(sprays);
        Assert.IsType<SprayMaterial3D>(World.Get<MeshInstance>(spray).Material.Value);
        Assert.Equal(1f, World.Get<GlobalTransform>(spray).Translation.Y, 0);

        World.Get<River>(river).Spray = false;
        World.Get<River>(river).Visible = false;
        _h.Run(1);
        Assert.False(World.IsAlive(spray));
        Assert.False(World.Get<MeshInstance>(falls).Visible);
        World.Get<River>(river).FallSlope = 0f;
        _h.Run(1);
        Assert.True(Rivers.PartsOf(river).Falls.IsNull);
    }

    [Fact]
    public void ARiverCarvesTheTerrainOfAnEntityRightAfterBothWereSpawned()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 0.5f, 16);
        data.SetHeightsFrom(static (_, _) => 2f);
        World.Spawn(new LocalTransform(new Vector3(100, 0, 0)), new MainframeEngine.Ecs.Terrain(ResourceHandle.Of(data)));
        var river = Spawn(Straight(), new Vector3(116, 5, 28));

        Assert.True(Rivers.FitToTerrain(river, 0.2f));
        Assert.True(Rivers.Carve(river));
        var ground = World.Resource<Terrains>().At(116, 15)!;
        Assert.Equal(1.2f, ground.HeightAt(116, 15), 1); // 0.6 m under the surface, which is 0.2 m in the ground
        Assert.Equal(2f, ground.HeightAt(105, 15), 2);
        var id = World.Get<River>(river).CarveId;
        Assert.False(id.IsEmpty);
        Assert.True(Rivers.Carve(river)); // the same again, and not deeper
        Assert.Equal((id, 1.2f), (World.Get<River>(river).CarveId, MathF.Round(ground.HeightAt(116, 15), 1)));

        Assert.True(Rivers.Uncarve(river));
        Assert.Equal(2f, ground.HeightAt(116, 15), 2);
        Assert.True(World.Get<River>(river).CarveId.IsEmpty);
        Assert.False(Rivers.Uncarve(river));
        Assert.False(Rivers.Carve(Spawn(Straight(), new Vector3(500, 0, 0))));
    }

    [Fact]
    public void TheSeaFollowsTheCameraAndItsWavesAnswer()
    {
        var sea = World.Spawn(new LocalTransform(new Vector3(0, 2, 0)), new Ocean());
        var eye = World.Spawn(new LocalTransform(new Vector3(1000, 10, -500)), default(GlobalTransform), new CameraView());
        _h.Run(1);
        var node = _h.Add(new Ocean3D { Position = new Vector3(0, 2, 0) });
        _h.Run(1);
        var (surface, parts) = World.Oceans.Of(sea);
        Assert.Equal((node.FirstDrawnLevel, node.LevelCount), (surface.FirstLevel, surface.LevelCount));
        for (var v = 0; v < parts.Length; v++)
        {
            Assert.Equal(surface.IsUsed(v), World.Get<MultiMeshInstance>(parts[v]).Visible);
            Assert.Equal(((MultiMeshInstance3D)node.Children[v]).Multimesh!.VisibleInstanceCount, surface.Part(v).VisibleInstanceCount);
        }

        Assert.Equal(1000f, surface.WaterBounds.Center.X, 10f);
        Assert.Equal(node.SurfaceHeightAt(new Vector2(990, -510)), Water.SurfaceHeightAt(new Vector3(990, 0, -510)));

        World.Get<Ocean>(sea).Visible = false;
        _h.Run(1);
        Assert.All(parts, part => Assert.False(World.Get<MultiMeshInstance>(part).Visible));
        World.Despawn(sea);
        _h.Run(1);
        Assert.DoesNotContain(surface, Water.Bodies);
        Assert.True(World.IsAlive(eye));
    }

    [Fact]
    public void SprayIsMadeFromItsComponent()
    {
        var entity = World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new SprayCards { Count = 5, Seed = 3 });
        _h.Run(1);
        var part = World.Sprays.Of(entity);
        var mesh = World.Get<MeshInstance>(part).Mesh.Value!;
        var node = new SprayCards3D { Count = 5, Seed = 3 }.CardMesh!;
        Assert.Equal(node.Surfaces[0].Positions, mesh.GetSurface(0).Positions);
        Assert.Equal(node.Bounds, mesh.Bounds);
        World.Get<SprayCards>(entity).Count = 7;
        _h.Run(1);
        Assert.Equal(28, mesh.VertexCount);
        World.Despawn(entity);
        _h.Run(1);
        Assert.False(World.IsAlive(part));
    }

    [Fact]
    public void ConvertedNodesAreTheSameWater()
    {
        var root = new Node3D { Name = "Level" };
        root.AddChild(new River3D { Name = "Stream", Curve = Straight(), MaxSpeed = 3f, CarveId = "abc" });
        root.AddChild(new Ocean3D { Name = "Sea", Extent = 500f });
        root.AddChild(new SprayCards3D { Name = "Mist", Count = 3 });
        var scene = NodeTwins.Convert(root, out var problems)!;
        Assert.Empty(problems);
        var there = scene.Spawn(World);
        Assert.Equal((3f, "abc"), (World.Get<River>(there["Stream"]).MaxSpeed, World.Get<River>(there["Stream"]).CarveId.ToString()));
        Assert.Equal(500f, World.Get<Ocean>(there["Sea"]).Extent);
        Assert.Equal(3, World.Get<SprayCards>(there["Mist"]).Count);
    }

    [Fact]
    public void SteadyFramesAllocateNothing()
    {
        Spawn(WaterSceneTests.StepCurve(), default);
        World.Spawn(new LocalTransform(Vector3.Zero), new Ocean());
        World.Spawn(new LocalTransform(Vector3.One), new SprayCards());
        var eye = World.Spawn(new LocalTransform(new Vector3(0, 10, 0)), default(GlobalTransform), new CameraView());
        var frame = 0;
        void Frames()
        {
            for (var i = 0; i < 60; i++, frame++)
            {
                World.Get<LocalTransform>(eye).Translation = new Vector3(frame % 60 * 3f, 10, 0);
                _h.Run(1);
            }
        }

        Frames();
        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
    }
}
