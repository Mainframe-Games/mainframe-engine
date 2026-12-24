using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Ecs;
using MainframeEngine.Tests.Rendering;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Scene;

/// <summary>What a game without nodes gets from its world (#374): a camera, an environment, input, and a way out.</summary>
public sealed class GameOfSystemsTests : IDisposable
{
    private readonly SceneTree _tree = new();

    public GameOfSystemsTests() => _tree.Root.SetSize(new Vector2(800f, 400f));

    public void Dispose() => _tree.Shutdown();

    private void Tick() => _tree.Tick(new GameTime { DeltaTime = 1f / 60f });

    [Fact]
    public void TheRootIsSeenThroughAnEntitysCamera()
    {
        var at = new LocalTransform(new Vector3(3f, 2f, 5f), Quaternion.CreateFromYawPitchRoll(0.4f, -0.2f, 0f), Vector3.One);
        Assert.Null(RenderServer.GetRenderCamera(_tree.Root, new(800, 400)));

        var camera = _tree.World.Spawn(at, new CameraView { Fov = 60f, Near = 0.5f, Far = 200f });
        Tick();
        var render = RenderServer.GetRenderCamera(_tree.Root, new(800, 400))!;
        var forward = Vector3.Transform(-Vector3.UnitZ, at.Rotation);
        Near(Matrix4x4.CreateLookAt(at.Translation, at.Translation + forward, Vector3.UnitY), render.ViewMatrix);
        Near(new PerspectiveCamera { FieldOfView = 60f, Near = 0.5f, Far = 200f, AspectRatio = 2f }.ProjectionMatrix, render.ProjectionMatrix);
        Assert.Equal((at.Translation, 0f), (render.Position, Vector3.Distance(forward, render.Forward)), Close);

        _tree.World.Despawn(camera);
        Tick();
        Assert.Null(_tree.Root.ViewCamera);

        static bool Close((Vector3 At, float Off) a, (Vector3 At, float Off) b) => a.At == b.At && MathF.Abs(a.Off - b.Off) < 1e-5f;

        static void Near(in Matrix4x4 a, in Matrix4x4 b)
        {
            for (var i = 0; i < 16; i++)
                Assert.Equal(a[i / 4, i % 4], b[i / 4, i % 4], 1e-4f);
        }
    }

    [Fact]
    public void TheHighestPriorityIsUsed()
    {
        var world = _tree.World;
        var first = world.Spawn(new LocalTransform(new Vector3(1f, 0f, 0f)), new CameraView());
        Tick();
        world.Spawn(new LocalTransform(new Vector3(2f, 0f, 0f)), new CameraView());
        Tick();
        Assert.Equal(1f, _tree.Root.ViewCamera!.Eye.X); // among equals the one in use stays

        var high = world.Spawn(new LocalTransform(new Vector3(3f, 0f, 0f)), new CameraView { Priority = 1 });
        Tick();
        Assert.Equal(3f, _tree.Root.ViewCamera!.Eye.X);

        world.Get<CameraView>(high).Enabled = false;
        world.Despawn(first);
        Tick();
        Assert.Equal(2f, _tree.Root.ViewCamera!.Eye.X);
    }

    [Fact]
    public void AnotherCameraIsACutForTheRenderer()
    {
        var world = _tree.World;
        world.Spawn(new LocalTransform(new Vector3(1f, 0f, 0f)), new CameraView());
        var second = world.Spawn(new LocalTransform(new Vector3(3f, 0f, 0f)), new CameraView { Priority = -1 });
        Tick();
        var before = RenderServer.GetRenderCamera(_tree.Root, new(800, 400));
        Tick();
        Assert.Same(before, RenderServer.GetRenderCamera(_tree.Root, new(800, 400)));

        world.Get<CameraView>(second).Priority = 1;
        Tick();
        Assert.NotSame(before, RenderServer.GetRenderCamera(_tree.Root, new(800, 400))); // the motion history of the first is dropped
    }

    [Fact]
    public void ACameraFollowsItsParentAndTheOriginsCell()
    {
        var world = _tree.World;
        var car = world.Spawn(new LocalTransform(new Vector3(10f, 0f, 0f)), default(GlobalTransform));
        world.Spawn(new LocalTransform(new Vector3(0f, 2f, 0f)), default(GlobalTransform), new Parent { Value = car }, new CameraView());
        Tick();
        Assert.Equal(new Vector3(10f, 2f, 0f), _tree.Root.ViewCamera!.Eye);

        world.Set(car, new LocalTransform(new Vector3(20f, 0f, 0f)));
        Tick();
        Assert.Equal(new Vector3(20f, 2f, 0f), _tree.Root.ViewCamera!.Eye);
    }

    [Fact]
    public void ARayGoesThroughThePixel()
    {
        var at = new LocalTransform(new Vector3(3f, 2f, 5f), Quaternion.CreateFromYawPitchRoll(0.4f, -0.2f, 0.1f), Vector3.One);
        var view = new CameraView { Fov = 60f };
        _tree.World.Spawn(at, view);
        Tick();
        var pixel = new Vector2(130f, 310f);

        var (origin, direction) = view.RayThrough(GlobalTransform.From(at), pixel, _tree.Root.Size);

        var seen = _tree.Root.ViewCamera!.RayThrough(pixel); // from the matrices
        Assert.True(Vector3.Distance(seen.Origin, origin) < 1e-5f);
        Assert.True(Vector3.Distance(seen.Direction, direction) < 1e-4f);
        var camera = RenderServer.GetRenderCamera(_tree.Root, new(800, 400))!;
        Assert.True(Vector2.Distance(pixel, CameraProjection.UnprojectPosition(camera, origin + direction * 7f, _tree.Root.Size)) < 0.05f);
    }

    [Fact]
    public void TheWorldsEnvironmentIsAResource()
    {
        var settings = new SceneEnvironment { AmbientColor = new Vector3(0.1f, 0.2f, 0.3f), WindStrength = 2f, Sky = new Sky() };
        var world3D = _tree.Root.World3D;
        _tree.World.SetResource(settings);
        Tick();
        Assert.Same(settings, world3D.ActiveEnvironment);
        Assert.Equal(settings.AmbientColor, world3D.Lights.AmbientColor);
        Assert.Equal(2f, world3D.GetFrameEnvironment().Wind.W);

        _tree.World.Resource<SceneEnvironment>().AmbientColor = new Vector3(0.5f);
        Assert.Equal(new Vector3(0.5f), world3D.Lights.AmbientColor);

        _tree.World.SetResource<SceneEnvironment>(null!);
        Tick();
        Assert.Null(world3D.ActiveEnvironment);
    }

    [Fact]
    public void TheCloudsOfAnEnvironmentResourceDriftWhileTheGameRuns()
    {
        var sky = new Sky { Mode = SkyEnvironmentType.Physical, CloudsEnabled = true, CloudWindSpeed = 60f };
        _tree.World.SetResource(new SceneEnvironment { Sky = sky, WindDirection = Vector3.UnitX });
        Tick();
        Assert.Equal(1f, sky.CloudOffset.X, 1e-4f);
        _tree.Paused = true;
        Tick();
        Assert.Equal(1f, sky.CloudOffset.X, 1e-4f);
    }

    [Fact]
    public void ASystemReadsTheInputAndEndsTheGame()
    {
        _tree.Input.Map.Bind("jump", InputBinding.Key(Key.Space));
        _tree.Input.Map.Bind("leave", InputBinding.Key(Key.Escape));
        _tree.World.SetResource(new Jumps());
        InputSystems.AddSystems(_tree.Schedules);
        int? quit = null;
        _tree.QuitRequested += code => quit = code;
        var modes = new List<MouseMode>();
        _tree.Input.MouseModeChanged = modes.Add;

        Tick();
        _tree.PushInput(new InputEventKey { Key = Key.Space, Pressed = true });
        Tick();
        Tick();
        var jumps = _tree.World.Resource<Jumps>();
        Assert.Equal((1, 2), (jumps.Pressed, jumps.Held));
        Assert.Null(quit);
        Assert.Equal([MouseMode.Captured], modes); // from the main thread, once

        _tree.PushInput(new InputEventKey { Key = Key.Escape, Pressed = true });
        Tick();
        Assert.Equal(3, quit);
    }

    [Fact]
    public void AGameSessionSetsTheWorldUpBeforeTheFirstFrame()
    {
        var settings = new ProjectSettings { Name = "Systems" };
        settings.Input.AddAction("jump");
        using var session = new GameSession(_tree, settings);
        var calls = 0;
        session.Setup = game =>
        {
            calls++;
            Assert.Same(settings, game.Settings);
            Assert.Same(settings.Input, game.World.Resource<InputState>().Map);
            game.World.SetResource(new Jumps());
            InputSystems.AddSystems(game.Schedules);
        };

        Assert.True(session.Start());

        Assert.Equal(1, calls);
        Assert.Equal(2, _tree.Schedules.Count(Schedule.Update));
    }

    [Fact]
    public void ACameraAndAnEnvironmentCostNoAllocation()
    {
        _tree.World.Spawn(new LocalTransform(Vector3.One), new CameraView());
        _tree.World.SetResource(new SceneEnvironment { Sky = new Sky() });
        for (var i = 0; i < 10; i++)
            Tick();
        Assert.Equal(0, AllocationGate.SmallestWindow(Tick));
    }

    public struct Jumps
    {
        public int Pressed;
        public int Held;
    }
}

internal static partial class InputSystems
{
    [System]
    private static void Count(Res<InputState> input, ResMut<GameOfSystemsTests.Jumps> jumps)
    {
        if (input.Value.IsActionJustPressed("jump"))
            jumps.Value.Pressed++;
        if (input.Value.IsActionPressed("jump"))
            jumps.Value.Held++;
    }

    [System]
    private static void Leave(ResMut<InputState> input, ResMut<GameExit> exit)
    {
        input.Value.MouseMode = MouseMode.Captured;
        if (input.Value.IsActionPressed("leave"))
            exit.Value.Quit(3);
    }
}
