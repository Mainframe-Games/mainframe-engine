using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;
using MainframeEngine.SteamAudio;

namespace MainframeEngine.Tests.Audio;

/// <summary>#404: sounds in 3D for headphones (docs/audio/steam-audio.md). They need the library of build/fetch-steam-audio.sh, which CI gets.</summary>
public sealed class SteamAudioTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;

    public SteamAudioTests()
    {
        var there = NativeLibrary.TryLoad("phonon", typeof(SteamAudioSpatializer).Assembly, null, out _);
        Assert.SkipUnless(there || Environment.GetEnvironmentVariable("CI") == "true", "Run build/fetch-steam-audio.sh for this one.");
        _server = AudioTestUtil.CreateServer(_tree);
        _server.Spatializer = new SteamAudioSpatializer();
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _server?.Dispose();
    }

    // Noise from a place, once it is steady.
    private float[] Heard(Vector3 place, int block = 480)
    {
        var random = new Random(3);
        var samples = new float[48000];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = random.NextSingle() * 0.5f - 0.25f;
        var voice = _server.PlayOneShot(AudioStream.FromSamples(samples, 1, AudioTestUtil.Rate, "noise"), position: place);
        var all = new List<float>();
        while (all.Count < 24000)
            all.AddRange(AudioTestUtil.Render(_server, block, _tree));
        _server.Stop(voice);
        AudioTestUtil.Render(_server, 4800, _tree);
        return [.. all.Take(24000)];
    }

    // How many samples later the right ear hears it.
    private static int Delay(float[] heard)
    {
        var (best, delay) = (0.0, 0);
        for (var lag = -48; lag <= 48; lag++)
        {
            var sum = 0.0;
            for (var i = 9600; i < 19200; i += 2)
                sum += heard[i] * heard[i + 1 + 2 * lag];
            if (sum > best)
                (best, delay) = (sum, lag);
        }

        return delay;
    }

    [Fact]
    public void TheNearEarHearsItLouderAndFirst()
    {
        var left = Heard(new Vector3(-1, 0, 0));
        var right = Heard(new Vector3(1, 0, 0));
        var ahead = Heard(new Vector3(0, 0, -1));
        Assert.True(AudioTestUtil.Rms(left, 0) > 1.5f * AudioTestUtil.Rms(left, 1));
        Assert.True(AudioTestUtil.Rms(right, 1) > 1.5f * AudioTestUtil.Rms(right, 0));
        Assert.InRange(Delay(left), 15, 45); // up to 0.9 ms around the head
        Assert.InRange(Delay(right), -45, -15);
        Assert.InRange(Delay(ahead), -3, 3);
        Assert.InRange(AudioTestUtil.Rms(ahead, 0), 0.03f, 0.3f); // about as loud as it is panned: 0.14
    }

    [Fact]
    public void AheadBehindAndAboveSoundDifferent()
    {
        var ahead = Heard(new Vector3(0, 0, -1));
        var behind = Heard(new Vector3(0, 0, 1));
        var above = Heard(new Vector3(0, 1, 0));
        static double Difference(float[] a, float[] b) => a.Zip(b, static (x, y) => (double)(x - y) * (x - y)).Sum() / a.Sum(static x => (double)x * x);
        Assert.True(Difference(ahead, behind) > 0.05);
        Assert.True(Difference(ahead, above) > 0.05);
        Assert.Equal(0, Difference(ahead, Heard(new Vector3(0, 0, -1))), 6); // nothing is left of the sound before
    }

    // Also from one measured direction to the next, which is all there is on a Mac.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASoundThatMovesPastDoesNotClick(bool interpolate)
    {
        _server.Spatializer = new SteamAudioSpatializer { Interpolate = interpolate };
        var emitter = _tree.World.Spawn(new LocalTransform(new Vector3(-4, 0, -1)), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Sine(200f, 5f))));
        var heard = new List<float>();
        for (var i = 0; i < 240; i++)
        {
            _tree.World.Get<LocalTransform>(emitter).Translation = new Vector3(-4 + i / 30f, 0, -1);
            heard.AddRange(AudioTestUtil.Render(_server, 800, _tree));
        }

        // A sine bends little from one sample to the next; a click bends a lot.
        var (bend, loudest) = (0f, 0f);
        for (var i = 9600; i < heard.Count; i++)
            (bend, loudest) = (Math.Max(bend, MathF.Abs(heard[i] - 2 * heard[i - 2] + heard[i - 4])), Math.Max(loudest, MathF.Abs(heard[i])));
        Assert.True(loudest > 0.1f, $"{loudest}");
        Assert.True(bend < 0.01f * loudest, $"{bend} of {loudest}");
    }

    [Fact]
    public void ItDoesNotAllocate()
    {
        var buffer = new float[1600];
        var noise = AudioTestUtil.Sine(440f, 60f);
        for (var i = 0; i < 16; i++)
            _server.PlayOneShot(noise, position: new Vector3(i - 8, 0, -2));
        void Frame()
        {
            _tree.Tick(AudioTestUtil.Frame);
            _server.RenderNullDevice(800, buffer);
        }

        for (var i = 0; i < 100; i++)
            Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                Frame();
        }));
        Assert.Equal(16, _server.Stats.ActiveVoices);
    }
}
