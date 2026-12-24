using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>#402: more emitters than voices (docs/audio/audio.md#virtual-voices).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class VirtualVoiceTests : IDisposable
{
    private static readonly Vector3 Far = new(0, 0, -500);

    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;

    public VirtualVoiceTests() => _server = AudioTestUtil.CreateServer(_tree);

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
    }

    private World World => _tree.World;

    private float[] Frames(int count)
    {
        var all = new List<float>();
        for (var i = 0; i < count; i++)
            all.AddRange(AudioTestUtil.Render(_server, 800, _tree));
        return [.. all];
    }

    private void SetVoices(int count)
    {
        var layout = AudioBusLayout.CreateDefault();
        layout.Buses[2].MaxVoices = count; // SFX
        _server.ApplyBusLayout(layout);
    }

    private Entity Spawn(Vector3 at, AudioStream sound, VirtualMode mode = default, bool loop = false, int priority = 0) =>
        World.Spawn(new LocalTransform(at), new AudioEmitter3D(ResourceHandle.Of(sound))
        {
            Bus = "SFX",
            MaxDistance = 100f,
            VirtualMode = mode,
            Loop = loop,
            Priority = priority,
        });

    private void Move(Entity entity, Vector3 to) => World.Get<LocalTransform>(entity).Translation = to;

    private bool IsPlaying(Entity entity) => World.Read<AudioEmitter3D>(entity).Playing;

    // Its level says where it is: 0.1 for each second.
    private static AudioStream Clock(float seconds)
    {
        var samples = new float[(int)(AudioTestUtil.Rate * seconds)];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = 0.1f * i / AudioTestUtil.Rate;
        return AudioStream.FromSamples(samples, 1, AudioTestUtil.Rate, "clock");
    }

    private static float LargestStep(float[] stereo)
    {
        var largest = 0f;
        for (var i = 2; i < stereo.Length; i++)
            largest = Math.Max(largest, Math.Abs(stereo[i] - stereo[i - 2]));
        return largest;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AVirtualVoiceResumesAtItsVirtualPosition(bool loop)
    {
        var entity = Spawn(default, Clock(4f), loop: loop);
        Assert.Equal(0.2f, Frames(120)[^1], 3);
        Move(entity, Far);
        var output = Frames(30);
        Assert.Equal(0f, output[^1]);
        Assert.Equal((0, 1), (_server.Stats.ActiveVoices, _server.Stats.VirtualVoices));
        Assert.True(IsPlaying(entity));
        Move(entity, default);
        output = [.. output, .. Frames(30)];
        Assert.InRange(output[^1], 0.298f, 0.302f); // 3 s
        Assert.True(LargestStep(output) < 0.005f, $"a step of {LargestStep(output)}");
        Assert.Equal(1, _server.Stats.Promotions);

        Move(entity, Far);
        Frames(90); // to 4.5 s
        Assert.Equal(loop, IsPlaying(entity));
        Move(entity, default);
        Assert.InRange(Frames(12)[^1], loop ? 0.068f : 0f, loop ? 0.072f : 0f);
    }

    [Fact]
    public void AStreamedSoundResumesToo()
    {
        var stream = new AudioStream { File = AudioTestUtil.Asset("stereo440_660.ogg"), LoadMode = AudioLoadMode.Stream }; // 0.5 s
        var entity = Spawn(Far, stream, loop: true);
        Frames(20);
        Assert.Equal((0, 1), (_server.Stats.ActiveVoices, _server.Stats.VirtualVoices));
        Move(entity, default);
        for (var i = 0; i < 5; i++)
        {
            _tree.Tick(AudioTestUtil.Frame);
            _server.Flush();
        }

        Assert.Equal(1, _server.Stats.ActiveVoices);
        var output = new List<float>();
        for (var i = 0; i < 20; i++)
        {
            Assert.True(_server.WaitForStreams(2048, TimeSpan.FromSeconds(5)));
            output.AddRange(AudioTestUtil.Render(_server, 800, _tree));
        }

        var samples = output.ToArray();
        for (var i = 9600; i + 960 <= samples.Length; i += 960)
            Assert.True(AudioTestUtil.Rms(samples.AsSpan(i, 960), 0) > 0.1f, $"a gap at {i / 2}");
        Assert.Equal(0, _server.Stats.Underruns);
    }

    [Fact]
    public void TheLoudestAreHeardAndDoNotTakeTurns()
    {
        SetVoices(2);
        var hum = AudioTestUtil.Constant(0.1f, 1f);
        var entities = new Entity[20];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = Spawn(new Vector3(0, 0, -20 - i), hum, loop: true);
        Frames(10);
        Assert.Equal((2, 18), (_server.Stats.ActiveVoices, _server.Stats.VirtualVoices));
        Assert.Equal(0.1f * (10f / 20f + 10f / 21f), Frames(10)[^1], 4);

        Move(entities[5], new Vector3(0, 0, -18)); // louder, though less than 3 dB
        Frames(20);
        Assert.Equal(0, _server.Stats.Promotions);
        Move(entities[5], new Vector3(0, 0, -10));
        var output = Frames(10);
        Assert.Equal(1, _server.Stats.Promotions);
        Assert.Equal(0.1f * (1f + 10f / 20f), output[^1], 4);
        Assert.True(LargestStep(output) < 0.005f, $"a step of {LargestStep(output)}");

        World.Get<AudioEmitter3D>(entities[19]).Priority = 1; // matters more, however quiet
        Assert.Equal(0.1f * (1f + 10f / 39f), Frames(15)[^1], 4);
        World.Despawn(entities[19]);
        World.Despawn(entities[5]);
        Assert.Equal(0.1f * (10f / 20f + 10f / 21f), Frames(15)[^1], 4);
        Assert.All(entities[..5], e => Assert.True(IsPlaying(e)));
    }

    [Fact]
    public void AOneShotTakesAVoiceOnlyForItsTime()
    {
        SetVoices(1);
        var loop = Spawn(default, AudioTestUtil.Constant(0.1f, 1f), loop: true);
        Frames(10);
        _server.PlayOneShot(AudioTestUtil.Constant(0.3f, 0.2f));
        var output = Frames(6);
        Assert.Equal(0.3f, output[^1], 3);
        Assert.Equal((1, 1), (_server.Stats.Steals, _server.Stats.VirtualVoices));
        Assert.True(IsPlaying(loop));
        Assert.Equal(0.1f, Frames(20)[^1], 3);
    }

    [Fact]
    public void AShortSoundIsNotHeardFromItsMiddle()
    {
        var heard = Spawn(default, AudioTestUtil.Constant(0.1f, 1f));
        var missed = Spawn(Far, AudioTestUtil.Constant(0.1f, 1f));
        var asked = Spawn(Far, AudioTestUtil.Constant(0.4f, 1f), VirtualMode.Resume);
        Frames(12);
        Move(missed, default);
        Assert.Equal(0.1f, Frames(12)[^1], 3);
        Assert.Equal(1, _server.Stats.Rejected);
        Move(asked, default);
        Assert.Equal(0.5f, Frames(12)[^1], 3);
        Assert.True(IsPlaying(missed), "it plays, unheard, for as long as it would");
        Frames(30);
        Assert.All(new[] { heard, missed, asked }, e => Assert.False(IsPlaying(e)));
    }

    [Fact]
    public void ALineWaitsUntilItIsHeard()
    {
        var line = Spawn(Far, Clock(1f), VirtualMode.Restart);
        Frames(120);
        Assert.True(IsPlaying(line));
        Move(line, default);
        Assert.InRange(Frames(30)[^1], 0.043f, 0.051f);
        Move(line, Far);
        Frames(30);
        Move(line, default);
        Assert.InRange(Frames(30)[^1], 0.043f, 0.051f); // from the start again
        Frames(40);
        Assert.False(IsPlaying(line));
    }

    [Fact]
    public void APauseHoldsWhatIsNotHeard()
    {
        var entity = Spawn(Far, Clock(3f));
        Frames(60);
        _tree.Paused = true;
        Frames(60);
        _tree.Paused = false;
        Move(entity, default);
        Assert.InRange(Frames(30)[^1], 0.147f, 0.151f);
    }

    [Fact]
    public void AMutedBusNeedsNoVoices()
    {
        var entity = Spawn(default, Clock(4f));
        Frames(30);
        _server.GetBus("SFX")!.Mute = true;
        Frames(30);
        Assert.Equal((0, 1), (_server.Stats.ActiveVoices, _server.Stats.VirtualVoices));
        _server.GetBus("SFX")!.Mute = false;
        Assert.InRange(Frames(30)[^1], 0.147f, 0.151f);
        Assert.True(IsPlaying(entity));
    }

    [Fact]
    public void ThousandsThatComeAndGoAllocateNothing()
    {
        var loop = AudioTestUtil.Sine(220f, 1f, 0.01f);
        for (var i = 0; i < 3000; i++)
            Spawn(new Vector3((i % 60) * 20 - 600, 0, (i / 60) * 20 - 500), loop, loop: true);
        var ear = World.Spawn(LocalTransform.Identity, new AudioListener());
        var buffer = new float[1600];
        var frame = 0;
        void Window()
        {
            for (var i = 0; i < 60; i++)
            {
                frame++;
                World.Get<LocalTransform>(ear).Translation.X = 300f * MathF.Sin(frame * 0.05f);
                _tree.Tick(AudioTestUtil.Frame);
                _server.RenderNullDevice(800, buffer);
            }
        }

        Window();
        Window();
        var before = _server.Stats.Promotions;
        Assert.Equal(0, AllocationGate.SmallestWindow(Window));
        Assert.True(_server.Stats.Promotions > before + 50);
        Assert.False(_server.Stats.Faulted);
    }
}
