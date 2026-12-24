using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>#371: lights, decals and probes of entities in the world of the tree's root. The pictures are compared in the render tests.</summary>
public sealed class EntityLightingTests : IDisposable
{
    private static readonly Texture2D Pixel = Texture2D.FromPixels(1, 1, [255, 255, 255, 255]);
    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    private LightEnvironment Lights => _tree.Root.World3D.Lights;

    private void Tick() => _tree.Tick(new GameTime { DeltaTime = 1f / 60f });

    [Fact]
    public void ALightHasWhatItsEntitySays()
    {
        _tree.World.Spawn(
            new LocalTransform(new Vector3(1, 2, 3), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f)),
            new SpotLightSource
            {
                Color = new Vector3(1f, 0.5f, 0.2f),
                Energy = 3f,
                Range = 7f,
                InnerConeAngle = 10f,
                OuterConeAngle = 20f,
                Shadow = new LightShadow { Casts = true, Resolution = 256, Bias = 2f, NormalBias = 3f, Opacity = 0.4f },
            });
        _tree.World.Spawn(new LocalTransform(Vector3.One), new OmniLightSource { Range = 4f });
        _tree.World.Spawn(LocalTransform.Identity, new DirectionalLightSource { ShadowCascades = 2 });
        Tick();

        Assert.Equal(3, Lights.Count);
        var spot = Assert.Single(Lights.SpotLights);
        Assert.Equal(new Vector3(1, 2, 3), spot.Position);
        Assert.True(Vector3.Distance(-Vector3.UnitY, spot.Direction) < 1e-5f); // -Z points down
        Assert.Equal((ColorSpace.SrgbToLinear(new Vector3(1f, 0.5f, 0.2f)), 3f, 7f, 10f, 20f), (spot.LinearColor, spot.Intensity, spot.Range, spot.InnerConeAngle, spot.OuterConeAngle));
        Assert.Equal((true, 256, 2f, 3f, 0.4f), (spot.CastsShadows, spot.ShadowResolution, spot.ShadowBias, spot.ShadowNormalBias, spot.ShadowOpacity));
        var omni = Assert.Single(Lights.PointLights);
        Assert.Equal((Vector3.One, 4f, false, PointLight.DefaultShadowResolution), (omni.Position, omni.Range, omni.CastsShadows, omni.ShadowResolution));
        var sun = Assert.Single(Lights.DirectionalLights);
        Assert.Equal((-Vector3.UnitZ, true, 2), (sun.Direction, sun.CastsShadows, sun.CascadeCount));
    }

    [Fact]
    public void ALightFollowsItsEntityAndGoesWithIt()
    {
        var world = _tree.World;
        var lamp = world.Spawn(new LocalTransform(Vector3.Zero), new OmniLightSource());
        Tick();
        world.Get<LocalTransform>(lamp).Translation = new Vector3(5, 0, 0);
        world.Get<OmniLightSource>(lamp).Energy = 0.5f;
        var car = world.Spawn(new LocalTransform(new Vector3(0, 10, 0)), default(GlobalTransform));
        var beam = world.Spawn(new LocalTransform(Vector3.UnitX), default(GlobalTransform), new SpotLightSource(), new Parent(car));
        var copy = world.Spawn(new LocalTransform(Vector3.One), world.Read<OmniLightSource>(lamp));
        Tick();
        Assert.Equal([new Vector3(5, 0, 0), Vector3.One], Lights.PointLights.Select(l => l.Position));
        Assert.All(Lights.PointLights, l => Assert.Equal(0.5f, l.Intensity));
        Assert.Equal(new Vector3(1, 10, 0), Assert.Single(Lights.SpotLights).Position); // with its parent
        world.Despawn(beam);
        world.Despawn(lamp);
        Tick();
        Assert.Empty(Lights.SpotLights);
        Assert.Equal(Vector3.One, Assert.Single(Lights.PointLights).Position);
        world.Remove<OmniLightSource>(copy);
        Tick();
        Assert.Empty(Lights.PointLights);
    }

    [Fact]
    public void ProbesAreInTheWorldWhileTheirEntityIs()
    {
        var world3D = _tree.Root.World3D;
        var probe = _tree.World.Spawn(new LocalTransform(new Vector3(1, 2, 3)), new ReflectionProbe { Extents = new Vector3(4), BoxProjection = true });
        Tick();
        var entry = Assert.Single(world3D.ReflectionProbeList);
        Assert.Empty(world3D.ReflectionProbes); // the nodes
        Assert.Equal((new Vector3(1, 2, 3), new Vector3(4), true, true), (entry.Center, entry.Extents, entry.BoxProjection, entry.CapturePending));

        (entry.CapturePending, entry.CaptureCount) = (false, 1); // as the renderer does
        Tick();
        Assert.Equal(1, _tree.World.Read<ReflectionProbe>(probe).CaptureCount);
        Assert.False(entry.CapturePending);
        _tree.World.Get<ReflectionProbe>(probe).Update();
        Tick();
        Assert.True(entry.CapturePending);
        _tree.World.Despawn(probe);
        Tick();
        Assert.Empty(world3D.ReflectionProbeList);
        Assert.False(entry.Placed);
    }

    [Fact]
    public void ManyMovingLightsAndDecalsAllocateNothing()
    {
        var world = _tree.World;
        var settings = ResourceHandle.Of(new DecalSettings { TextureAlbedo = Pixel });
        for (var i = 0; i < 500; i++)
        {
            world.Spawn(new LocalTransform(new Vector3(i, 0, 0)), new OmniLightSource());
            world.Spawn(new LocalTransform(new Vector3(i, 0, 0)), new DecalProjector(settings));
        }

        var places = world.Query<LocalTransform>();
        void Frames()
        {
            for (var i = 0; i < 20; i++)
            {
                foreach (var chunk in places)
                {
                    foreach (ref var place in chunk.Column<LocalTransform>())
                        place.Translation.Y += 0.1f;
                }

                Tick();
            }
        }

        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames, static () => 0));
        Assert.Equal(500, Lights.PointLights.Count);
    }
}
