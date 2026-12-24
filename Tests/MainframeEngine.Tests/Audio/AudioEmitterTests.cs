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
    public void APausedGameHoldsWhatDoesNotPlayOn()
    {
        // Its level is where it is: 0.1 for each second.
        var samples = new float[AudioTestUtil.Rate * 4];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = 0.1f * i / AudioTestUtil.Rate;
        var clock = ResourceHandle.Of(AudioStream.FromSamples(samples, 1, AudioTestUtil.Rate, "clock"));
        const int half = AudioTestUtil.Rate / 2;
        var entity = World.Spawn(new AudioEmitter(clock) { From = 1f });
        Assert.Equal(0.15f, Render(half)[^1], 3);
        _tree.Paused = true;
        Render(half);
        Assert.Equal(0f, Render(half)[^1]);
        World.Get<AudioEmitter>(entity).PlaysWhilePaused = true;
        Render(half);
        Assert.InRange(Render(half)[^1], 0.248f, 0.253f); // on from where it was held
        World.Get<AudioEmitter>(entity).Paused = true; // its own pause counts always
        Render(half);
        Assert.Equal(0f, Render(half)[^1]);

        World.Despawn(entity);
        Spawn(new Vector3(0, 0, -1), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 10f))) { PlaysWhilePaused = true });
        World.Spawn(new LocalTransform2D(Vector2.Zero), new AudioEmitter2D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 10f))));
        Render(half);
        var with3D = Render()[^1];
        Assert.True(with3D > 0.3f);
        _tree.Paused = false;
        Render(half);
        Assert.True(Render()[^1] > with3D + 0.1f, "the one in 2D started with the game");
    }

    [Fact]
    public void ASceneThatIsEditedIsSilent()
    {
        _tree.EditMode = true;
        World.Spawn(new AudioEmitter(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 5f))) { PlaysWhilePaused = true });
        Spawn(default, new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 5f))));
        Assert.Equal(0f, AudioTestUtil.Peak(Render(), 0));
        Assert.Equal(0, _server.Stats.ActiveVoices);
    }

    [Fact]
    public void ThePitchFollowsWhileItPlays()
    {
        var entity = World.Spawn(new AudioEmitter(ResourceHandle.Of(AudioTestUtil.Sine(1000f, 2f, rate: 22050))));
        Assert.InRange(AudioTestUtil.Frequency(Render(AudioTestUtil.Rate / 2), 2, 0, AudioTestUtil.Rate), 998f, 1002f);
        World.Get<AudioEmitter>(entity).PitchScale = 2f;
        Render(4096); // it changes over one block
        var output = Render(AudioTestUtil.Rate / 4);
        Assert.InRange(AudioTestUtil.Frequency(output, 2, 0, AudioTestUtil.Rate), 1995f, 2005f);
        Assert.Equal(0.5f, AudioTestUtil.Peak(output, 0), 2);
    }

    [Fact]
    public void AJumpToTheOtherSideMakesNoClick()
    {
        var ear = World.Spawn(LocalTransform.Identity, new AudioListener());
        var entity = Spawn(new Vector3(0, 0, -2), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 10f))) { UnitSize = 1f });
        var output = Render(4800);
        Assert.Equal(0.25f, output[^2], 3);
        World.Get<LocalTransform>(entity).Translation = new Vector3(-1, 0, 0);
        output = Render(4800);
        var largest = 0f;
        for (var i = 2; i < output.Length; i++)
            largest = Math.Max(largest, Math.Abs(output[i] - output[i - 2]));
        Assert.True(largest < 0.005f, $"largest change between samples {largest}");
        Assert.Equal((0.5f, 0f), (MathF.Round(output[^2], 3), MathF.Round(output[^1], 3)));

        World.Get<LocalTransform>(ear).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        output = Render(4800);
        Assert.Equal((0f, 0.5f), (MathF.Round(output[^2], 3), MathF.Round(output[^1], 3)));
    }

    [Fact]
    public void FarSoundsAreMuffled()
    {
        var entity = Spawn(new Vector3(0, 0, -0.5f), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Sine(6000f, 5f)))
        {
            AttenuationModel = AttenuationModel.Disabled,
            UnitSize = 1f,
            MaxDistance = 100f,
            LowPassAtMaxDistance = 300f,
        });
        var near = AudioTestUtil.Rms(Render(4800), 0);
        World.Get<LocalTransform>(entity).Translation.Z = -99f;
        Render(4800);
        var far = AudioTestUtil.Rms(Render(4800), 0);
        Assert.Equal(0.3536f, near, 2);
        Assert.True(far < near * 0.15f, $"far {far}, near {near}");
    }

    [Fact]
    public void AStreamedSoundGoesRoundAndEnds()
    {
        var stream = new AudioStream { File = AudioTestUtil.Asset("stereo440_660.ogg"), LoadMode = AudioLoadMode.Stream }; // 0.5 s
        var entity = World.Spawn(new AudioEmitter(ResourceHandle.Of(stream)) { Loop = true });
        const int block = AudioTestUtil.Rate / 20;
        void Ready(int frames) => Assert.True(_server.WaitForStreams(frames, TimeSpan.FromSeconds(5)));
        _tree.Tick(AudioTestUtil.Frame);
        _server.Flush();
        Ready(4096);
        var capture = new List<float>();
        for (var i = 0; i < 30; i++)
        {
            Ready(block + 64);
            capture.AddRange(Render(block));
        }

        var samples = capture.ToArray();
        Assert.InRange(AudioTestUtil.Frequency(samples, 2, 0, AudioTestUtil.Rate), 431f, 449f);
        Assert.InRange(AudioTestUtil.Frequency(samples, 2, 1, AudioTestUtil.Rate), 646f, 674f);
        for (var i = block * 2; i < samples.Length; i += 960)
            Assert.True(AudioTestUtil.Rms(samples.AsSpan(i, 960), 0) > 0.2f, $"a gap at {i / 2}");
        Assert.Equal(0, _server.Stats.Underruns);

        ref var emitter = ref World.Get<AudioEmitter>(entity);
        emitter.Loop = false;
        emitter.Play();
        _tree.Tick(AudioTestUtil.Frame);
        _server.Flush();
        Ready(4096);
        Assert.True(World.Read<AudioEmitter>(entity).Playing);
        for (var i = 0; i < 12; i++)
        {
            _server.WaitForStreams(block + 64, TimeSpan.FromSeconds(5));
            Render(block);
        }

        Assert.False(World.Read<AudioEmitter>(entity).Playing);
        Assert.Equal(0, _server.Stats.ActiveVoices);
    }

    [Fact]
    public void OtherBusesStopItAndItPlaysOnThem()
    {
        var entity = World.Spawn(new AudioEmitter(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 5f))) { Bus = "SFX" });
        Render();
        _server.ApplyBusLayout(AudioBusLayout.CreateDefault());
        Assert.Equal(0f, Render()[^1]);
        Assert.False(World.Read<AudioEmitter>(entity).Playing);
        World.Get<AudioEmitter>(entity).Play();
        Assert.Equal(0.5f, Render()[^1], 3);
    }

    [Fact]
    public void In2DTheSidesAndTheDistanceAreInPixels()
    {
        _tree.Root.SetSize(new Vector2(1000, 600)); // heard from the middle
        var entity = World.Spawn(new LocalTransform2D(new Vector2(500, 300)), new AudioEmitter2D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 20f))) { MaxDistance = 1000f });
        Render();
        var middle = Render(24000)[^2..];
        Assert.Equal(middle[0], middle[1], 4);
        World.Get<LocalTransform2D>(entity).Translation.X = 900f;
        Render(4800);
        var right = Render(4800)[^2..];
        Assert.True(right[1] > right[0] + 0.05f, "to the right");
        World.Get<LocalTransform2D>(entity).Translation.X = 100f;
        Render(4800);
        var left = Render(4800)[^2..];
        Assert.Equal(right[1], left[0], 5);
        Assert.Equal(right[0], left[1], 5);
        World.Get<LocalTransform2D>(entity).Translation.X = 1600f;
        Render(4800);
        Assert.Equal(0f, AudioTestUtil.Peak(Render(4800), 1), 4);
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
