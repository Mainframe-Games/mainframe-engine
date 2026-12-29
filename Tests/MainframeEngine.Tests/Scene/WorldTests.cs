using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Maths;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Scene;

/// <summary>What the root shows, and the servers (no GPU: a non-Vulkan renderer).</summary>
public sealed class WorldTests : IDisposable
{
    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    [Fact]
    public void AViewIsTheSameAsThatOfACameraLookingAtThePoint()
    {
        var from = new Vector3(0, 5, 10);
        Assert.True(Matrix4x4.Invert(Matrix4x4.CreateLookAt(from, Vector3.Zero, Vector3.UnitY), out var at));
        _tree.World.Spawn(new LocalTransform(from, Quaternion.CreateFromRotationMatrix(at)), new CameraView { Fov = 60, Near = 0.5f, Far = 50 });
        _tree.Tick(new GameTime { DeltaTime = 1f / 60f });

        var math = (PerspectiveCamera)RenderServer.GetRenderCamera(_tree.Root, new Extent2D(200, 100))!;
        Assert.Equal((2f, 60f, 0.5f, 50f), (math.AspectRatio, math.FieldOfView, math.Near, math.Far));
        var same = new PerspectiveCamera { Position = from, AspectRatio = 2, FieldOfView = 60, Near = 0.5f, Far = 50 };
        same.LookAt(Vector3.Zero);
        for (var r = 0; r < 4; r++)
            for (var c = 0; c < 4; c++)
                Assert.Equal(same.ViewMatrix[r, c], math.ViewMatrix[r, c], 4);
    }

    [Fact]
    public void TheRenderServerReleasesWhatIsStillThereAtShutdown()
    {
        using var servers = new ServerRegistry();
        var render = new RenderServer(new HeadlessRenderer());
        servers.Register(render);
        Assert.Same(render, servers.Render);
        Assert.Same(render, servers.Get<RenderServer>());
        Assert.Throws<InvalidOperationException>(() => servers.Register(new RenderServer(new HeadlessRenderer())));

        Owner gone = new(), left = new();
        render.Track(gone);
        render.Track(left);
        Assert.Equal(2, render.ResourceOwnerCount);
        Assert.Null(render.Shadows); // no Vulkan: no shadow system

        render.Untrack(gone);
        servers.Dispose();
        Assert.Equal(0, render.ResourceOwnerCount);
        Assert.Equal((false, true), (gone.Released, left.Released));
        Assert.Null(servers.Render);
    }

    private sealed class Owner : IRenderResourceOwner
    {
        public bool Released { get; private set; }

        public void ReleaseRenderResourcesForShutdown() => Released = true;
    }

    [Fact]
    public void ServerRegistryTicksFrameAndFixedStepServers()
    {
        using var servers = new ServerRegistry();
        var probe = new ProbeServer();
        servers.Register(probe);
        var tree = new SceneTree(servers);

        tree.Tick(new GameTime { DeltaTime = 2f / 60f });
        Assert.Equal(1, probe.Frames);
        Assert.Equal(2, probe.Steps);

        tree.Paused = true; // physics servers freeze with the tree
        tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        Assert.Equal(2, probe.Frames);
        Assert.Equal(2, probe.Steps);

        Assert.True(servers.Unregister(probe));
        tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        Assert.Equal(2, probe.Frames);
        tree.Shutdown();
        Assert.False(probe.Disposed); // unregistered servers are not disposed by the registry
    }

    private sealed class ProbeServer : IFrameServer, IFixedStepServer
    {
        public int Frames { get; private set; }
        public int Steps { get; private set; }
        public bool Disposed { get; private set; }

        public void Process(in GameTime gameTime) => Frames++;
        public void FixedStep(double delta) => Steps++;
        public void Dispose() => Disposed = true;
    }
}
