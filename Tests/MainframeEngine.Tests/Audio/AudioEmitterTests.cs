using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>#370: entities with an <see cref="AudioEmitter3D"/> or <see cref="AudioEmitter2D"/> sound as the player nodes do.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class AudioEmitterTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;

    public AudioEmitterTests() => _server = AudioTestUtil.CreateServer(_tree);

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
    }

    private World World => _tree.World;

    private float[] Render(int frames = 800) => AudioTestUtil.Render(_server, frames, _tree);

    private Entity Spawn(Vector3 at, AudioEmitter3D emitter) => World.Spawn(new LocalTransform(at), emitter);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEntityIsHeardAsTheNodeIs(bool entity)
    {
        // The same expectations for both, frame by frame.
        var stream = AudioTestUtil.Constant(0.5f, 10f);
        var node = new AudioPlayer3D { Stream = stream, UnitSize = 1f, Position = new Vector3(5, 0, 0), Autoplay = true };
        Entity e = default;
        if (entity)
            e = Spawn(new Vector3(5, 0, 0), new AudioEmitter3D(ResourceHandle.Of(stream)) { UnitSize = 1f });
        else
            _tree.Root.AddChild(node);
        var output = Render(2048);
        Assert.Equal(0f, output[2000], 3);
        Assert.Equal(0.1f, output[2001], 3); // to the right, 5 m: 0.5 × 0.2

        if (entity)
            World.Get<LocalTransform>(e).Translation = new Vector3(0, 0, -2);
        else
            node.Position = new Vector3(0, 0, -2);
        output = Render(4800);
        Assert.Equal(0.25f, output[^2], 3);
        Assert.Equal(0.25f, output[^1], 3);
    }

    [Fact]
    public void WithoutAPlaceItIsHeardOnBothSides()
    {
        var stream = ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 10f));
        var entity = World.Spawn(new AudioEmitter(stream) { VolumeDb = -6f, Bus = "SFX" });
        var output = Render(4800);
        Assert.Equal(0.5f * MathF.Pow(10f, -0.3f), output[^1], 3);
        Assert.Equal(output[^2], output[^1]);
        World.Get<AudioEmitter>(entity).Playing = false;
        Render();
        Assert.Equal(0, _server.Stats.ActiveVoices);

        World.Get<AudioEmitter>(entity) = new AudioEmitter(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 0.05f)));
        Render();
        Assert.True(World.Read<AudioEmitter>(entity).Playing);
        for (var i = 0; i < 8; i++)
            Render();
        Assert.False(World.Read<AudioEmitter>(entity).Playing);
    }

    [Fact]
    public void In2DItFadesAndGoesToTheSideAsTheNode()
    {
        var stream = AudioTestUtil.Constant(0.5f, 10f);
        var place = new Vector2(300, 40);
        _tree.Root.SetSize(new Vector2(1920, 1080));
        var node = new AudioPlayer2D { Stream = stream, Position = place, VolumeDb = -3f, Autoplay = true };
        _tree.Root.AddChild(node);
        Render(); // plays before the first frame has placed the listener: let it settle
        var expected = Render(24000)[^2..];
        node.Free();
        Render(4800);
        World.Spawn(new LocalTransform2D(place), new AudioEmitter2D(ResourceHandle.Of(stream)) { VolumeDb = -3f });
        Render();
        var output = Render(24000)[^2..];
        Assert.Equal(expected[0], output[0], 5);
        Assert.Equal(expected[1], output[1], 5);
        Assert.True(expected[1] > expected[0] + 0.01f || expected[0] > expected[1] + 0.01f, "to one side");
    }

    [Fact]
    public void PlayingClearsWhenTheSoundEndsAndPlayStartsItAgain()
    {
        var entity = Spawn(default, new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 0.05f))));
        Render();
        Assert.True(World.Read<AudioEmitter3D>(entity).Playing);
        for (var i = 0; i < 8; i++)
            Render();
        Assert.False(World.Read<AudioEmitter3D>(entity).Playing);
        Assert.Equal(0, _server.Stats.ActiveVoices);

        World.Get<AudioEmitter3D>(entity).Play();
        Assert.True(AudioTestUtil.Peak(Render(), 0) > 0.3f);
        World.Get<AudioEmitter3D>(entity).Playing = false;
        Render();
        Assert.Equal(0, _server.Stats.ActiveVoices);
    }

    [Fact]
    public void ASoundStopsWithItsEntityAndACopyHasItsOwn()
    {
        var loop = new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Sine(440f, 1f))) { Loop = true, Bus = "SFX" };
        var entity = Spawn(default, loop);
        Render();
        Spawn(new Vector3(1, 0, 0), World.Read<AudioEmitter3D>(entity));
        Render();
        Assert.Equal(2, _server.GetBus("SFX")!.ActiveVoices);
        World.Despawn(entity);
        Render();
        Assert.Equal(1, _server.Stats.ActiveVoices);
    }

    [Fact]
    public void ItPausesWithTheTreeAndOnItsOwn()
    {
        var entity = Spawn(default, new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 10f))));
        Assert.True(AudioTestUtil.Peak(Render(), 0) > 0.3f);
        World.Get<AudioEmitter3D>(entity).Paused = true;
        Render();
        Assert.Equal(0f, Render()[^1]);
        World.Get<AudioEmitter3D>(entity).Paused = false;
        Render();
        Assert.True(Render()[^1] > 0.3f);
        _tree.Paused = true;
        Render();
        Assert.Equal(0f, Render()[^1]);
        Assert.True(World.Read<AudioEmitter3D>(entity).Playing);
    }

    [Fact]
    public void WithoutAVoiceOrAStreamItIsNotPlaying()
    {
        var max = _server.GetBus("SFX")!.MaxVoices;
        var stream = ResourceHandle.Of(AudioTestUtil.Sine(440f, 5f));
        for (var i = 0; i < max; i++)
            Spawn(default, new AudioEmitter3D(stream) { Bus = "SFX", Priority = 1 });
        var late = Spawn(default, new AudioEmitter3D(stream) { Bus = "SFX" });
        var silent = Spawn(default, new AudioEmitter3D(default));
        Render();
        Assert.Equal(max, _server.GetBus("SFX")!.ActiveVoices);
        Assert.False(World.Read<AudioEmitter3D>(late).Playing);
        Assert.False(World.Read<AudioEmitter3D>(silent).Playing);
    }

    [Fact]
    public void AMovingApproachShiftsThePitch()
    {
        var entity = Spawn(new Vector3(0, 0, -100), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Sine(1000f, 5f)))
        {
            AttenuationModel = AttenuationModel.Disabled,
            DopplerTracking = true,
        });
        var capture = new List<float>();
        for (var frame = 0; frame < 40; frame++)
        {
            World.Get<LocalTransform>(entity).Translation.Z += 34.3f / 60f;
            var block = Render();
            if (frame >= 10)
                capture.AddRange(block);
        }

        Assert.InRange(AudioTestUtil.Frequency(capture.ToArray(), 2, 0, AudioTestUtil.Rate), 1100f, 1122f);
    }

    [Fact]
    public void SoundsThatStartMoveAndEndAllocateNothing()
    {
        var loop = ResourceHandle.Of(AudioTestUtil.Sine(220f, 1f));
        var tick = ResourceHandle.Of(AudioTestUtil.Sine(880f, 0.05f));
        var entities = new List<Entity>();
        for (var i = 0; i < 500; i++)
            entities.Add(Spawn(new Vector3(i % 20, 0, i / 20), new AudioEmitter3D(i < 8 ? loop : tick) { Loop = i < 8, Playing = i < 8, Bus = "SFX" }));
        var buffer = new float[1600];
        var frame = 0;
        void Window()
        {
            for (var i = 0; i < 100; i++)
            {
                frame++;
                World.Get<LocalTransform>(entities[frame % 8]).Translation.X += 0.1f;
                World.Get<AudioEmitter3D>(entities[8 + frame % 400]).Play();
                _tree.Tick(AudioTestUtil.Frame);
                _server.RenderNullDevice(800, buffer);
            }
        }

        Window();
        Window();
        Assert.Equal(0, AllocationGate.SmallestWindow(Window));
        Assert.False(_server.Stats.Faulted);
    }
}
