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
    public void LightsAreWhatTheNodesAre()
    {
        var node = new SpotLight3D
        {
            Position = new Vector3(1, 2, 3),
            RotationDegrees = new Vector3(30, 40, 0),
            Color = new Vector3(1f, 0.5f, 0.2f),
            Energy = 3f,
            Range = 7f,
            InnerConeAngle = 10f,
            OuterConeAngle = 20f,
            CastsShadows = true,
            ShadowResolution = 256,
            ShadowBias = 2f,
            ShadowNormalBias = 3f,
            ShadowOpacity = 0.4f,
        };
        _tree.Root.AddChild(node);
        _tree.World.Spawn(new LocalTransform(node.Position, Quaternion.CreateFromRotationMatrix(node.ModelMatrix)), SpotLightSource.From(node));
        _tree.World.Spawn(new LocalTransform(Vector3.One), new OmniLightSource { Range = 4f });
        _tree.World.Spawn(LocalTransform.Identity, new DirectionalLightSource { ShadowCascades = 2 });
        Tick();

        Assert.Equal(2, Lights.SpotLights.Count);
        var (expected, actual) = (Lights.SpotLights[0], Lights.SpotLights[1]);
        Assert.Equal(expected.Position, actual.Position);
        Assert.True(Vector3.Distance(expected.Direction, actual.Direction) < 1e-5f);
        Assert.Equal(
            (expected.LinearColor, expected.Intensity, expected.Range, expected.InnerConeAngle, expected.OuterConeAngle, expected.CastsShadows),
            (actual.LinearColor, actual.Intensity, actual.Range, actual.InnerConeAngle, actual.OuterConeAngle, actual.CastsShadows));
        Assert.Equal(
            (expected.ShadowResolution, expected.ShadowBias, expected.ShadowNormalBias, expected.ShadowOpacity),
            (actual.ShadowResolution, actual.ShadowBias, actual.ShadowNormalBias, actual.ShadowOpacity));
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
        var copy = world.Spawn(new LocalTransform(Vector3.One), world.Read<OmniLightSource>(lamp));
        Tick();
        Assert.Equal([new Vector3(5, 0, 0), Vector3.One], Lights.PointLights.Select(l => l.Position));
        Assert.All(Lights.PointLights, l => Assert.Equal(0.5f, l.Intensity));
        world.Despawn(lamp);
        Tick();
        Assert.Equal(Vector3.One, Assert.Single(Lights.PointLights).Position);
        world.Remove<OmniLightSource>(copy);
        Tick();
        Assert.Empty(Lights.PointLights);
    }

    [Fact]
    public void AViewPicksFromTheDecalsOfNodesAndEntities()
    {
        var node = new Decal { TextureAlbedo = Pixel, Size = new Vector3(4, 2, 1), Position = new Vector3(1, 2, 3), Modulate = System.Drawing.Color.FromArgb(128, 255, 0, 51) };
        _tree.Root.AddChild(node);
        var settings = ResourceHandle.Of(DecalSettings.From(node));
        _tree.World.Spawn(new LocalTransform(node.Position), new DecalProjector(settings) { Size = node.Size, Modulate = new Color(1f, 0f, 0.2f, 128 / 255f) });
        _tree.World.Spawn(new LocalTransform(node.Position), new DecalProjector(settings) { Modulate = new Color(1f, 1f, 1f, 0f) }); // not to be seen
        Tick();

        var world = _tree.Root.World3D;
        Assert.Single(world.EntityDecals!.Settings);
        var selection = new DecalSelection();
        selection.Select(world.DecalList, new Frustum(Matrix4x4.CreateOrthographic(100, 100, -100, 100)), Vector3.Zero, null, world.EntityDecals.Rows);
        Assert.Equal(2, selection.Count);
        Assert.Same(settings.Value, selection.Selected(1));
        Assert.Equal(selection.Pack(0), selection.Pack(1));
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
