using System.Numerics;
using System.Text;
using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>AU1 (#401): textures of grains, their parameters and their curves (docs/audio/granular.md).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class GranularSoundTests : IDisposable
{
    private const int Block = 480;

    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;

    public GranularSoundTests() => _server = AudioTestUtil.CreateServer(_tree, randomSeed: 5);

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
    }

    [Fact]
    public void TheSameSeedPlaysTheSameGrains()
    {
        var first = Play(Wind(seed: 7), seconds: 2);
        Assert.Equal(first, Play(Wind(seed: 7), seconds: 2));
        Assert.NotEqual(first, Play(Wind(seed: 8), seconds: 2));

        var sound = Wind(seed: 0); // another one for each play
        Assert.NotEqual(Play(sound, seconds: 1), Play(sound, seconds: 1));
    }

    [Fact]
    public void TheSizeOfTheBlocksDoesNotChangeTheSound()
    {
        var program = (GranularProgram)Wind(seed: 3).GetSource()!;
        var whole = Render(program, 48000, block: 480);
        Assert.True(AudioTestUtil.Rms(whole, 0) > 0.001f);
        Assert.Equal(whole, Render(program, 48000, block: 777));
        Assert.Equal(whole, Render(program, 48000, block: 1));

        static float[] Render(GranularProgram program, int frames, int block)
        {
            var source = new GranularSource(AudioTestUtil.Rate);
            source.Start(program, program.Seed, endless: true);
            var output = new float[frames * 2];
            for (var at = 0; at < frames; at += block)
            {
                var n = Math.Min(block, frames - at);
                source.Render(output.AsSpan(at * 2, n * 2), n, 1f, 1f);
            }

            return output;
        }
    }

    /// <summary>
    /// The scenario of the proposal. Exact bytes are compared within the run; against the recorded values only the loudness of each half second is,
    /// because the operating systems' maths libraries differ in the last bit.
    /// </summary>
    [Fact]
    public void GranularSweepIsDeterministic()
    {
        var first = Sweep(out _);
        var again = Sweep(out var allocated);
        Assert.Equal(first, again);
        Assert.Equal(0, allocated);

        var loudness = new float[20];
        for (var i = 0; i < loudness.Length; i++)
            loudness[i] = AudioTestUtil.Rms(first.AsSpan(i * 48000, 48000), 0);
        float[] recorded =
        [
            0.00359f, 0.00394f, 0.00323f, 0.00489f, 0.00593f, 0.00623f, 0.00715f, 0.00761f, 0.01251f, 0.01641f,
            0.01704f, 0.02227f, 0.03108f, 0.03523f, 0.04499f, 0.04547f, 0.05674f, 0.06983f, 0.07381f, 0.07955f,
        ];
        Assert.True(recorded.Length == loudness.Length && recorded.Zip(loudness).All(p => MathF.Abs(p.First - p.Second) < 0.01f * p.First),
            "Now: " + string.Join(", ", loudness.Select(l => FormattableString.Invariant($"{l:0.00000}f"))));
        Assert.True(loudness[^1] > 4f * loudness[0], "the wind rose");

        float[] Sweep(out long allocated)
        {
            var output = new float[1000 * Block * 2];
            var voice = _server.PlayOneShot(Wind(seed: 11), "SFX");
            var next = 0;
            allocated = AllocationGate.SmallestWindow(() =>
            {
                for (var end = next + 300; next < end; next++) // at most 900 in its three windows
                    RenderBlock(next);
            });
            for (; next < 1000; next++)
                RenderBlock(next);
            _server.Stop(voice);
            Frames(4800);
            return output;

            void RenderBlock(int i)
            {
                _server.SetParameter(voice, "speed", i / 1000f);
                _server.Process(AudioTestUtil.Frame);
                _server.RenderNullDevice(Block, output.AsSpan(i * Block * 2, Block * 2));
            }
        }
    }

    [Fact]
    public void AVolumeCurveFollowsItsParameterAtItsSpeed()
    {
        // Full grains of a constant, one after the other in even steps, are that constant.
        var sound = Flat(new GranularCurve { Parameter = "level", Target = GranularTarget.Volume, Points = [new(0, -80), new(1, 0)] }, seekSpeed: 2f);
        var voice = _server.PlayOneShot(sound, "SFX");
        Assert.True(AudioTestUtil.Peak(Frames(4800), 0) < 1e-3f, "starts at the default");

        Assert.True(_server.SetParameter(voice, "level", 5f)); // kept at 1
        Frames(12000);
        var half = AudioTestUtil.Rms(Frames(480), 0);
        Assert.InRange(half, 0.001f, 0.02f); // a quarter of a second at 2 a second: −40 dB
        Frames(14400);
        var full = AudioTestUtil.Rms(Frames(4800), 0);
        Assert.InRange(full / half, 60f, 130f);

        Assert.False(_server.SetParameter(voice, "nothing", 1f));
        _server.Stop(voice);
        Assert.False(_server.SetParameter(voice, "level", 1f));
    }

    [Fact]
    public void AParameterSetWithThePlayIsThereFromTheStart()
    {
        var sound = Flat(new GranularCurve { Parameter = "level", Target = GranularTarget.Volume, Points = [new(0, -80), new(1, 0)] }, seekSpeed: 0.01f);
        var voice = _server.PlayOneShot(sound, "SFX");
        _server.SetParameter(voice, "level", 1f);
        Assert.True(AudioTestUtil.Rms(Frames(4800), 0) > 0.1f);
    }

    [Fact]
    public void PitchMovesTheRecordingAndNotTheTiming()
    {
        var sound = new GranularSound
        {
            Seed = 2,
            Layers = [new GranularLayer { Clips = [AudioTestUtil.Sine(300f, 2f)], Density = 1f, TimingRandomness = 0f, LengthMs = 900f, LengthRandomness = 0f, Fade = 0.1f, Pitch = 12f }],
        };
        _server.PlayOneShot(sound, "SFX");
        Frames(4800);
        Assert.InRange(AudioTestUtil.Frequency(Frames(24000), 2, 0, AudioTestUtil.Rate), 598f, 602f);
        Frames(20000);
    }

    [Fact]
    public void ACutoffCurveTakesTheHighsAway()
    {
        var sound = new GranularSound
        {
            Seed = 2,
            Parameters = [new GranularParameter { Name = "open", Default = 1f }],
            Layers =
            [
                new GranularLayer
                {
                    Clips = [AudioTestUtil.Sine(6000f, 2f)], Density = 10f, LengthMs = 300f,
                    Curves = [new GranularCurve { Parameter = "open", Target = GranularTarget.Cutoff, Points = [new(0, 200), new(1, 20000)] }],
                },
            ],
        };
        var voice = _server.PlayOneShot(sound, "SFX");
        Frames(9600);
        var open = AudioTestUtil.Rms(Frames(24000), 0);
        _server.SetParameter(voice, "open", 0f);
        Frames(9600);
        Assert.True(AudioTestUtil.Rms(Frames(24000), 0) < 0.01f * open);
    }

    [Fact]
    public void MoreGrainsAreDenserAndNotLouder()
    {
        float Level(float density) => AudioTestUtil.Rms(Play(new GranularSound
        {
            Seed = 9,
            Layers = [new GranularLayer { Clips = [Noise(4f)], Density = density, LengthMs = 200f }],
        }, seconds: 4).AsSpan(48000), 0);

        var (some, many) = (Level(20f), Level(150f));
        Assert.InRange(many / some, 0.8f, 1.25f);
    }

    [Fact]
    public void GrainsStayInTheirRegion()
    {
        var samples = new float[48000];
        samples.AsSpan(24000, 12000).Fill(0.5f);
        GranularSound Cut(float from, float to) => new()
        {
            Seed = 4,
            Layers = [new GranularLayer { Clips = [AudioStream.FromSamples(samples, 1, 48000)], RegionStart = from, RegionEnd = to, Density = 50f, LengthMs = 60f }],
        };
        Assert.Equal(0f, AudioTestUtil.Peak(Play(Cut(0f, 0.5f), 1), 0));
        Assert.True(AudioTestUtil.Peak(Play(Cut(0.5f, 0.75f), 1), 0) > 0.2f);
        Assert.Equal(0f, AudioTestUtil.Peak(Play(Cut(0.75f, 0f), 1), 0));
    }

    [Fact]
    public void ASoundWithADurationEndsAfterItsLastGrain()
    {
        var sound = Wind(seed: 6);
        sound.Duration = 0.2f;
        var voice = _server.PlayOneShot(sound, "SFX");
        Assert.True(AudioTestUtil.Rms(Frames(4800), 0) > 0.001f);
        Frames(4800);
        Assert.True(_server.IsPlaying(voice), "grains that started go on");
        for (var i = 0; i < 6; i++)
            Frames(4800);
        Assert.False(_server.IsPlaying(voice));

        sound = Wind(seed: 6);
        sound.Duration = 0.2f;
        sound.Loop = true;
        voice = _server.PlayOneShot(sound, "SFX");
        for (var i = 0; i < 12; i++)
            Frames(4800);
        Assert.True(_server.IsPlaying(voice));
        Assert.InRange(_server.GetPlaybackPosition(voice), 1.15, 1.25);
    }

    [Fact]
    public void ThereAreNeverMoreGrainsThanThePoolHas()
    {
        var sound = new GranularSound { Seed = 1, Layers = [new GranularLayer { Clips = [Noise(3f)], Density = 1000f, LengthMs = 2000f }] };
        var source = new GranularSource(AudioTestUtil.Rate);
        source.Start((GranularProgram)sound.GetSource()!, 1, endless: true);
        var output = new float[960];
        for (var i = 0; i < 300; i++)
        {
            source.Render(output, 480, 1f, 4f); // four times as fast as they were cut for
            Assert.InRange(source.ActiveGrains, 1, GranularSound.MaxGrains);
            Assert.All(output, v => Assert.InRange(v, -2f, 2f));
        }
    }

    [Fact]
    public void AnEntitySetsTheParametersOfItsSound()
    {
        var sound = Flat(new GranularCurve { Parameter = "level", Target = GranularTarget.Volume, Points = [new(0, -80), new(1, 0)] });
        var world = _tree.World;
        var entity = world.Spawn(new AudioEmitter(ResourceHandle.Of<AudioStream>(sound)) { Bus = "SFX" }, new GranularParams("level", 1f));
        Assert.True(AudioTestUtil.Rms(Frames(4800), 0) > 0.1f, "from the start");
        world.Get<GranularParams>(entity).Set("level", 0f);
        Frames(4800);
        Assert.True(AudioTestUtil.Rms(Frames(4800), 0) < 1e-3f);

        world.Get<GranularParams>(entity).Set("level", 1f);
        world.Get<AudioEmitter>(entity).Play(); // its new voice has them too
        Assert.True(AudioTestUtil.Rms(Frames(4800), 0) > 0.1f);

        var four = new GranularParams("a", 1f);
        four.Set("b", 1f);
        four.Set("c", 1f);
        four.Set("d", 1f);
        four.Set("b", 2f);
        Assert.Equal(2f, four.Second.Value);
        Assert.Throws<InvalidOperationException>(() => four.Set("e", 1f));
    }

    [Fact]
    public void ChangesWaitWhileTheRingIsFull()
    {
        using var server = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null, CommandQueueCapacity = 64 });
        var voice = server.PlayOneShot(Wind(seed: 1), "SFX");
        for (var i = 0; i < 500; i++)
        {
            server.SetParameter(voice, "speed", i / 500f);
            server.Process(AudioTestUtil.Frame); // nothing takes the commands
        }

        Assert.InRange(server.UnsentCommandCount, 0, 8);
        var output = new float[9600];
        for (var i = 0; i < 40; i++)
        {
            server.Process(AudioTestUtil.Frame);
            server.RenderNullDevice(4800, output);
        }

        var loud = AudioTestUtil.Rms(output, 0);
        Assert.True(loud > 0.05f, $"the last value came through ({loud})");
    }

    [Fact]
    public void WhatCannotPlayIsLeftOut()
    {
        Assert.False(new GranularSound().Preload());
        Assert.False(new GranularSound { Layers = [new GranularLayer { Clips = [new AudioStreamGenerator()] }] }.Preload());

        var sound = Wind(seed: 1);
        sound.Layers.Add(new GranularLayer());
        sound.Layers[0].Curves.Add(new GranularCurve { Parameter = "typo", Points = [new(0, 0)] });
        sound.Layers[0].Curves.Add(new GranularCurve { Parameter = "speed" });
        sound.Parameters.Add(new GranularParameter { Name = "speed" });
        sound.Layers[0].RegionStart = 99f;
        var program = GranularProgram.Compile(sound, out var problems)!;
        Assert.Single(program.Layers);
        Assert.Equal(1, program.Parameters.Count);
        Assert.Equal(6, problems.Count); // the region in both recordings, the empty layer, two curves and a parameter
    }

    [Fact]
    public void AStreamedFileIsDecodedAndASoundIsSavedAndLoaded()
    {
        var sound = Wind(seed: 12);
        sound.ResourceName = "Wind";
        sound.Layers[0].Clips = [new AudioStream { File = AudioTestUtil.Asset("stereo440_660.ogg"), LoadMode = AudioLoadMode.Stream }];
        Assert.True(sound.Preload());

        var folder = Directory.CreateTempSubdirectory("mf-granular");
        try
        {
            var path = Path.Combine(folder.FullName, "wind.mfres");
            ResourceSaver.Save(sound, path);
            Assert.Contains("GranularLayer", File.ReadAllText(path, Encoding.UTF8), StringComparison.Ordinal);
            var loaded = (GranularSound)ResourceLoader.Load<AudioStream>(path);
            Assert.Equal((12, "speed", 2f), (loaded.Seed, loaded.Parameters[0].Name, loaded.Parameters[0].SeekSpeed));
            Assert.Equal(sound.Layers[0].Curves[0].Points, loaded.Layers[0].Curves[0].Points);
            Assert.Equal(Play(sound, seconds: 1), Play(loaded, seconds: 1));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void SteadyFramesDoNotAllocate()
    {
        var world = _tree.World;
        var shortOne = Wind(seed: 0);
        shortOne.Duration = 0.05f;
        var wind = world.Spawn(new AudioEmitter(ResourceHandle.Of<AudioStream>(Wind(seed: 0))) { Bus = "SFX" }, new GranularParams("speed", 0f));
        var fire = world.Spawn(new LocalTransform(new Vector3(3, 0, 0)), new AudioEmitter3D(ResourceHandle.Of<AudioStream>(Wind(seed: 0))) { Bus = "SFX" }, new GranularParams("speed", 1f));
        var buffer = new float[1600];
        var frame = 0;
        void Frame()
        {
            frame++;
            world.Get<GranularParams>(wind).Set("speed", 0.5f + 0.5f * MathF.Sin(frame * 0.05f));
            world.Get<LocalTransform>(fire).Translation = new Vector3(3f * MathF.Cos(frame * 0.1f), 0, 1);
            if (frame % 10 == 0)
                _server.PlayOneShot(shortOne, "UI"); // eight voices, so some are taken over
            _tree.Tick(AudioTestUtil.Frame);
            _server.RenderNullDevice(800, buffer);
        }

        for (var i = 0; i < 300; i++)
            Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 200; i++)
                Frame();
        }));
        Assert.False(_server.Stats.Faulted);
        Assert.True(world.Read<AudioEmitter>(wind).Playing);
    }

    private float[] Frames(int frames) => AudioTestUtil.Render(_server, frames, _tree);

    private float[] Play(GranularSound sound, int seconds)
    {
        var voice = _server.PlayOneShot(sound, "SFX");
        Assert.True(voice.IsValid);
        var output = Frames(seconds * AudioTestUtil.Rate);
        _server.Stop(voice);
        Frames(4800);
        return output;
    }

    /// <summary>Wind of noise: louder, denser, higher and brighter with <c>speed</c>.</summary>
    private static GranularSound Wind(int seed) => new()
    {
        Seed = seed,
        Parameters = [new GranularParameter { Name = "speed", SeekSpeed = 2f }],
        Layers =
        [
            new GranularLayer
            {
                Clips = [Noise(2f), Noise(1.5f)],
                Density = 30f,
                LengthMs = 180f,
                PitchSpread = 3f,
                StereoSpread = 0.8f,
                Curves =
                [
                    new GranularCurve { Parameter = "speed", Target = GranularTarget.Volume, Shape = MusicCurveShape.Smooth, Points = [new(0, -18), new(1, 0)] },
                    new GranularCurve { Parameter = "speed", Target = GranularTarget.Density, Points = [new(0, 0.5f), new(1, 2)] },
                    new GranularCurve { Parameter = "speed", Target = GranularTarget.Length, Points = [new(0, 1.5f), new(1, 0.75f)] },
                    new GranularCurve { Parameter = "speed", Target = GranularTarget.Pitch, Points = [new(0, -4), new(1, 3)] },
                    new GranularCurve { Parameter = "speed", Target = GranularTarget.Cutoff, Points = [new(0, 500), new(1, 9000)] },
                ],
            },
        ],
    };

    private static GranularSound Flat(GranularCurve curve, float seekSpeed = 0f) => new()
    {
        Seed = 1,
        Parameters = [new GranularParameter { Name = "level", SeekSpeed = seekSpeed }],
        Layers = [new GranularLayer { Clips = [AudioTestUtil.Constant(0.5f, 2f)], Density = 20f, TimingRandomness = 0f, LengthMs = 100f, LengthRandomness = 0f, Curves = [curve] }],
    };

    private static AudioStream Noise(float seconds)
    {
        var samples = new float[(int)(seconds * AudioTestUtil.Rate)];
        var random = new Random(samples.Length);
        foreach (ref var sample in samples.AsSpan())
            sample = 0.6f * random.NextSingle() - 0.3f;
        return AudioStream.FromSamples(samples, 1, AudioTestUtil.Rate, "noise");
    }
}
