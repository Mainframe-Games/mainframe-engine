using System.Numerics;
using System.Runtime.InteropServices;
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

    // What each ear gets of a click, for when that is not as it should be.
    private string Clicks()
    {
        var text = new System.Text.StringBuilder($"rms {AudioTestUtil.Rms(Heard(new Vector3(-1, 0, 0)), 0)} {AudioTestUtil.Rms(Heard(new Vector3(-1, 0, 0)), 1)}");
        foreach (var smooth in (ReadOnlySpan<bool>)[true, false])
        {
            _server.Spatializer = new SteamAudioSpatializer { Interpolate = smooth };
            foreach (var x in (ReadOnlySpan<float>)[-1f, 1f])
            {
                var samples = new float[9600];
                samples[4800] = 1f;
                var voice = _server.PlayOneShot(AudioStream.FromSamples(samples, 1, AudioTestUtil.Rate, "click"), position: new Vector3(x, 0, 0));
                var all = new List<float>();
                while (all.Count < 19200)
                    all.AddRange(AudioTestUtil.Render(_server, 480, _tree));
                _server.Stop(voice);
                AudioTestUtil.Render(_server, 4800, _tree);
                for (var ear = 0; ear < 2; ear++)
                {
                    var heard = Enumerable.Range(0, all.Count / 2).Select(i => all[2 * i + ear]).ToArray();
                    var loudest = heard.Max(MathF.Abs);
                    var top = heard.Select(static (v, i) => (v, i)).OrderByDescending(static it => MathF.Abs(it.v)).Take(6).Select(static it => $"{it.i - 4800}:{it.v:F3}");
                    text.Append(System.Globalization.CultureInfo.InvariantCulture, $"; interpolate {smooth} x {x} ear {ear}: first {Array.FindIndex(heard, it => MathF.Abs(it) > loudest * 0.1f) - 4800}, {string.Join(' ', top)}");
                }
            }
        }

        return text.ToString();
    }

    [Fact]
    public void TheNearEarHearsItLouderAndFirst()
    {
        var left = Heard(new Vector3(-1, 0, 0));
        var right = Heard(new Vector3(1, 0, 0));
        var ahead = Heard(new Vector3(0, 0, -1));
        Assert.True(AudioTestUtil.Rms(left, 0) > 1.5f * AudioTestUtil.Rms(left, 1));
        Assert.True(AudioTestUtil.Rms(right, 1) > 1.5f * AudioTestUtil.Rms(right, 0));
        Assert.True(Delay(left) is >= 15 and <= 45, $"{Delay(left)} {Delay(right)} {Delay(ahead)}; {Clicks()}"); // up to 0.9 ms around the head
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
