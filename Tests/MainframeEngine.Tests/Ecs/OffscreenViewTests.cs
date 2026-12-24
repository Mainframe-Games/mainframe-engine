using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Views into a texture that entities have drawn (docs/rendering/camera-and-environment-of-entities.md#views-into-a-texture); their pictures are in the render tests.</summary>
[Collection(nameof(Physics.SerialBox2D))]
public sealed class OffscreenViewTests : IDisposable
{
    private static readonly GameTime s_frame = new() { DeltaTime = 1f / 60f };

    private readonly ServerRegistry _servers = new();
    private readonly RenderServer _render = new(new Nodes.SpineNodeTests.HeadlessRenderer());
    private readonly SceneTree _tree;
    private readonly CanvasServer _canvas;
    private readonly ResourceHandle<Texture2D> _dot = ResourceHandle.Of(Texture2D.FromPixels(10, 10, new byte[4 * 10 * 10]));

    public OffscreenViewTests()
    {
        _servers.Register(_render);
        _tree = new SceneTree(_servers);
        _canvas = new CanvasServer(_tree, static () => new Vector2(320, 180));
    }

    private World World => _tree.World;

    public void Dispose()
    {
        _canvas.Dispose();
        _tree.Shutdown();
        _servers.Dispose();
    }

    private CanvasFrame Tick()
    {
        _tree.Tick(s_frame);
        _canvas.Process(s_frame);
        return _canvas.Frame;
    }

    private static int VerticesOf(CanvasFrame frame, OffscreenView? view)
    {
        var count = 0;
        foreach (var pass in frame.Passes)
        {
            if (!ReferenceEquals(pass.Viewport, view?.Viewport) || pass.Group is not null)
                continue;
            for (var i = pass.FirstBatch; i < pass.FirstBatch + pass.BatchCount; i++)
                count += frame.Batches[i].IndexCount / 6;
        }

        return count;
    }

    [Fact]
    public void AViewIsDrawnForAsLongAsItsEntityLives()
    {
        var view = new OffscreenView(64, 32);
        var camera = World.Spawn(new LocalTransform(new Vector3(0, 0, 5)), new CameraView(), new RendersTo(ResourceHandle.Of(view)));
        Tick();
        Assert.Same(view.Viewport, Assert.Single(_render.SubViewports));
        Assert.Same(_tree.Root.World3D, view.Viewport.World3D);
        Assert.Equal(new Vector3(0, 0, 5), view.Viewport.ViewCamera!.Eye);
        Assert.Null(_tree.Root.ViewCamera); // it is no camera for the window

        World.Get<LocalTransform>(camera).Translation = new Vector3(1, 2, 3);
        Tick();
        Assert.Equal(new Vector3(1, 2, 3), view.Viewport.ViewCamera!.Eye);

        World.Despawn(camera);
        Tick();
        Assert.Empty(_render.SubViewports);
        Assert.Null(view.Viewport.EntityCamera);
    }

    [Fact]
    public void AViewGoesToOneEntityAtATime()
    {
        var view = new OffscreenView();
        var first = World.Spawn(new LocalTransform(Vector3.UnitX), new CameraView(), new RendersTo(ResourceHandle.Of(view)));
        World.Spawn(new LocalTransform(Vector3.UnitY), new CameraView(), new RendersTo(ResourceHandle.Of(view)));
        Tick();
        Assert.Equal(Vector3.UnitX, view.Viewport.ViewCamera!.Eye);
        World.Despawn(first);
        Tick();
        Tick();
        Assert.Equal(Vector3.UnitY, view.Viewport.ViewCamera!.Eye);
        Assert.Single(_render.SubViewports);
    }

    [Fact]
    public void AnEntityCanChangeItsView()
    {
        var (first, second) = (new OffscreenView(), new OffscreenView());
        var camera = World.Spawn(new LocalTransform(Vector3.UnitX), new CameraView(), new RendersTo(ResourceHandle.Of(first)));
        Tick();
        World.Get<RendersTo>(camera).View = ResourceHandle.Of(second);
        Tick();
        Assert.Same(second.Viewport, Assert.Single(_render.SubViewports));
    }

    [Fact]
    public void ACameraThatIsOffLeavesThePicture()
    {
        var view = new OffscreenView();
        var camera = World.Spawn(new LocalTransform(), new CameraView { Enabled = false }, new RendersTo(ResourceHandle.Of(view)));
        Tick();
        Assert.True(view.Viewport.HasNoCamera);
        Assert.Equal(SubViewportUpdateMode.Always, view.UpdateMode);
        World.Get<CameraView>(camera).Enabled = true;
        Tick();
        Assert.False(view.Viewport.HasNoCamera);
    }

    [Fact]
    public void AMapShowsTheWorldWithoutTheUiAndWithoutItself()
    {
        var map = new OffscreenView(100, 100);
        World.Spawn(new LocalTransform2D(), new Sprite(_dot));
        World.Spawn(new LocalTransform2D(new Vector2(1000, 0)), new Sprite(_dot)); // far off in the window, but not on the map
        World.Spawn(new LocalTransform2D(new Vector2(50, 50)), new Sprite(_dot), new DrawOrder { Layer = 1 });
        World.Spawn(new LocalTransform2D(), new Sprite(ResourceHandle.Of(map.Texture)));
        World.Spawn(new LocalTransform2D(), new CameraView2D { Zoom = new Vector2(0.04f) }, new RendersTo(ResourceHandle.Of(map)));
        var frame = Tick();
        Assert.Equal(2, VerticesOf(frame, map));
        Assert.Equal(3, VerticesOf(frame, null)); // the dot, the map and the UI
        Assert.True(frame.Passes.Single(pass => ReferenceEquals(pass.Viewport, map.Viewport)).ClearColor is { W: 1f });
    }

    [Fact]
    public void EveryViewHasItsOwnPictureOfAGroup()
    {
        var map = new OffscreenView(100, 100);
        var group = World.Spawn(new LocalTransform2D(new Vector2(20, 20)), new SpriteGroup());
        World.Spawn(new LocalTransform2D(), new Parent(group), new Sprite(_dot));
        World.Spawn(new LocalTransform2D(), new CameraView2D(), new RendersTo(ResourceHandle.Of(map)));
        var frame = Tick();
        var groups = frame.Passes.Where(static pass => pass.Group is not null).ToList();
        Assert.Equal(2, groups.Count);
        Assert.NotSame(groups[0].Group, groups[1].Group);
    }

    [Fact]
    public void AViewDrawnOnceStaysAsItIs()
    {
        var map = new OffscreenView(100, 100) { UpdateMode = SubViewportUpdateMode.Once };
        World.Spawn(new LocalTransform2D(), new CameraView2D(), new RendersTo(ResourceHandle.Of(map)));
        World.Spawn(new LocalTransform2D(), new Sprite(_dot));
        Assert.Equal(1, VerticesOf(Tick(), map));
        Assert.Equal(SubViewportUpdateMode.Disabled, map.UpdateMode);
        Assert.Equal(0, VerticesOf(Tick(), map));
        map.UpdateMode = SubViewportUpdateMode.Once;
        Assert.Equal(1, VerticesOf(Tick(), map));
    }

    [Fact]
    public void AWorldOfItsOwnIsSeenOnlyInTheView()
    {
        var view = new OffscreenView(64, 64);
        Assert.False(view.HasWorld);
        view.World.Spawn(new LocalTransform(new Vector3(0, 0, 3)), new CameraView());
        view.World.Spawn(new LocalTransform(), new OmniLightSource());
        view.World.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh())));
        var shown = World.Spawn(new RendersTo(ResourceHandle.Of(view)));
        Tick();
        var world3D = view.Viewport.World3D;
        Assert.NotSame(_tree.Root.World3D, world3D);
        Assert.Equal(new Vector3(0, 0, 3), view.Viewport.ViewCamera!.Eye);
        Assert.Single(world3D.Lights.PointLights);
        Assert.True(world3D.HasGeometry);
        Assert.False(_tree.Root.World3D.HasGeometry);
        Assert.Empty(_tree.Root.World3D.Lights.PointLights);

        World.Despawn(shown); // and shown again later, as an inventory is
        Tick();
        Assert.False(world3D.HasGeometry);
        Assert.Empty(world3D.Lights.PointLights);
        World.Spawn(new RendersTo(ResourceHandle.Of(view)));
        Tick();
        Assert.True(view.Viewport.World3D.HasGeometry);
        Assert.Single(view.Viewport.World3D.Lights.PointLights);
    }

    [Fact]
    public void AWorldOfItsOwnWithA2DCameraIsACanvas()
    {
        var view = new OffscreenView(64, 64) { TransparentBackground = true };
        view.World.Spawn(new LocalTransform2D(), new CameraView2D());
        var child = view.World.Spawn(new LocalTransform2D(new Vector2(5, 0)), new Sprite(_dot), new Parent(view.World.Spawn(new LocalTransform2D(new Vector2(1, 0)), default(GlobalTransform2D))), default(GlobalTransform2D));
        World.Spawn(new RendersTo(ResourceHandle.Of(view)));
        var frame = Tick();
        Assert.True(view.Is2D);
        Assert.Equal((1, 0), (VerticesOf(frame, view), VerticesOf(frame, null)));
        Assert.Equal(6f, view.World.Read<GlobalTransform2D>(child).Value.Origin.X); // it works its transforms out by itself
        Assert.Equal(Vector4.Zero, frame.Passes.Single(pass => ReferenceEquals(pass.Viewport, view.Viewport)).ClearColor);
    }

    [Fact]
    public void ParticlesOfAWorldOfItsOwnStandStillWhileTheGameIsPaused()
    {
        var view = new OffscreenView(64, 64);
        view.World.Spawn(new LocalTransform(new Vector3(0, 0, 3)), new CameraView());
        var effect = new ParticleEffect3D { Amount = 60, Lifetime = 1f, SimulationTarget = ParticleSimulationTarget.Cpu, ProcessMaterial = new ParticleProcessMaterial() };
        var emitter = view.World.Spawn(new LocalTransform(), new ParticleEmitter3D(ResourceHandle.Of(effect)));
        World.Spawn(new RendersTo(ResourceHandle.Of(view)));
        for (var i = 0; i < 10; i++)
            Tick();
        var live = view.World.Read<ParticleEmitter3D>(emitter).LiveCount;
        Assert.InRange(live, 5, 15);
        _tree.Paused = true;
        for (var i = 0; i < 10; i++)
            Tick();
        Assert.Equal(live, view.World.Read<ParticleEmitter3D>(emitter).LiveCount);
        Assert.NotNull(view.Viewport.World3D.EntityParticles);
    }

    [Fact]
    public void ViewsAllocateNothingPerFrame()
    {
        var (room, map, item) = (new OffscreenView(64, 64), new OffscreenView(64, 64), new OffscreenView(64, 64));
        World.Spawn(new LocalTransform(), new CameraView(), new RendersTo(ResourceHandle.Of(room)));
        World.Spawn(new LocalTransform2D(), new CameraView2D(), new RendersTo(ResourceHandle.Of(map)));
        World.Spawn(new LocalTransform2D(), new Sprite(_dot));
        item.World.Spawn(new LocalTransform(), new CameraView());
        item.World.Spawn(new LocalTransform(), new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh())));
        World.Spawn(new RendersTo(ResourceHandle.Of(item)));
        for (var i = 0; i < 20; i++)
            Tick();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 30; i++)
                Tick();
        }));
    }
}
