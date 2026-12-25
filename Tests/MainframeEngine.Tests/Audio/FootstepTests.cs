using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.Terrain;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Audio;

/// <summary>#406: steps sound as the ground under them (docs/audio/impacts.md#footsteps).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class FootstepTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();
    private readonly AudioServer _server;
    private readonly List<string> _heard = [];
    private readonly ResourceHandle<StepSounds> _boots = ResourceHandle.Of(new StepSounds
    {
        Surfaces = [Of("dirt", ImpactMaterial.Flesh), Of("wood", ImpactMaterial.Wood), Of("grass", ImpactMaterial.Stone), Of("water", ImpactMaterial.Glass)],
    });

    public FootstepTests()
    {
        _server = AudioTestUtil.CreateServer(_h.Tree);
        _server.PlayStarted += stream => _heard.Add(stream.ResourceName);
    }

    public void Dispose() => _h.Dispose();

    private static StepSurface Of(string tag, ImpactMaterial material) => new(tag, new ImpactSound { Material = material, ResourceName = tag });

    private Entity Walker(Vector3 at) => _h.World.Spawn(new LocalTransform(at), new Footsteps(_boots));

    [Fact]
    public void AStepSoundsAsTheGroundUnderIt()
    {
        var plain = _h.AddFloor();
        var bridge = _h.AddStaticBox(new Vector3(10, 0.5f, 0), new Vector3(2, 1, 2));
        _h.World.Add(bridge, new SurfaceTag("wood"));
        var walker = Walker(Vector3.Zero);
        _h.Run(1);

        Assert.True(_server.PlayStep(walker, Vector3.Zero, 1.4f).IsValid);
        _server.PlayStep(walker, new Vector3(10, 1, 0), 1.4f);
        _server.PlayStep(walker, new Vector3(10, 5, 0), 1.4f); // nothing there
        _h.World.Add(plain, new SurfaceTag("lava"));
        _server.PlayStep(walker, Vector3.Zero, 1.4f);
        Assert.Equal(["dirt", "wood", "dirt", "dirt"], _heard);

        _h.World.Remove<Footsteps>(walker);
        Assert.False(_server.PlayStep(walker, Vector3.Zero, 1.4f).IsValid);
    }

    [Fact]
    public void ATerrainSaysItByItsLayers()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 32, 1f, 16);
        var look = new MainframeEngine.Ecs.Terrain { Material = ResourceHandle.Of<Material>(new TerrainSplatMaterial3D { Layers = [new TerrainLayer { Tag = "grass" }, new TerrainLayer { Tag = "wood" }] }) };
        _h.AddTerrain(data, look: look);
        data.SetWeights(new Rect2I(20, 12, 8, 8), [.. Enumerable.Repeat((float[])[0f, 1f], 64).SelectMany(static it => it)]);
        var walker = Walker(new Vector3(8, 0, 16));
        _h.Run(2);
        _server.PlayStep(walker, new Vector3(8, 0, 16), 1.4f);
        _server.PlayStep(walker, new Vector3(24, 0, 16), 1.4f);
        Assert.Equal(["grass", "wood"], _heard);
    }

    [Fact]
    public void AFasterAndHeavierWalkerTreadsHarder()
    {
        _h.AddFloor();
        var walker = Walker(Vector3.Zero);
        _h.Run(1);
        var walks = Peak(1.4f);
        var runs = Peak(5f);
        _h.World.Get<Footsteps>(walker).Weight = 200f;
        Assert.True(walks * 1.5f < runs, $"{walks} and {runs}");
        Assert.True(runs * 1.2f < Peak(5f));

        // A recording gets louder, and grains are told how fast it goes.
        _boots.Value!.Surfaces[0].Sound = AudioTestUtil.Constant(0.1f, 1f);
        _h.World.Get<Footsteps>(walker).Weight = 75f;
        Assert.Equal(0.1f, Peak(1.4f), 2);
        Assert.InRange(Peak(5f), 0.13f, 0.3f);

        float Peak(float speed)
        {
            var step = _server.PlayStep(walker, Vector3.Zero, speed);
            var peak = AudioTestUtil.Peak(AudioTestUtil.Render(_server, 4800), 0);
            _server.Stop(step);
            AudioTestUtil.Render(_server, 4800);
            return peak;
        }
    }

    [Fact]
    public void AWalkerIsHeardWhenItsFeetComeDown()
    {
        _h.AddFloor(size: 100f);
        var body = _h.World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }, new Vector3(0, 0.9f, 0)),
            default(BodyVelocity3D));
        var rig = SyntheticHumanoid.Build(RigFamily.Mixamo);
        var skeleton = _h.World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(body), new MainframeEngine.Ecs.Skeleton(ResourceHandle.Of(rig)));
        _h.World.Add(body, new Character3D());
        _h.World.Add(body, new Walker(skeleton) { Direction = Vector3.UnitZ });
        _h.World.Add(body, new Footsteps(_boots));
        using var steps = _h.World.ReadEvents<FootPlanted>();
        _h.Run(180);
        Assert.InRange(_heard.Count, 4, 12);
        Assert.Equal(steps.Read().Length, _heard.Count);
    }
}
