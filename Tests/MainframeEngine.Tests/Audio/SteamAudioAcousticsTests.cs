using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;
using MainframeEngine.SteamAudio;

namespace MainframeEngine.Tests.Audio;

/// <summary>#404: the reverb of a place from its surfaces (docs/audio/steam-audio.md#the-reverb-of-a-place). As <see cref="SteamAudioTests"/>, they need Steam Audio's library.</summary>
public sealed class SteamAudioAcousticsTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;

    public SteamAudioAcousticsTests()
    {
        var there = NativeLibrary.TryLoad("phonon", typeof(SteamAudioAcoustics).Assembly, null, out _);
        Assert.SkipUnless(there || Environment.GetEnvironmentVariable("CI") == "true", "Run build/fetch-steam-audio.sh for this one.");
        PhysicsServer3D.For(_tree);
        _server = AudioTestUtil.CreateServer(_tree);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _server?.Dispose();
    }

    private void Room(Vector3 size, SoundReflection surface)
    {
        foreach (var axis in (ReadOnlySpan<Vector3>)[Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ])
        {
            foreach (var side in (ReadOnlySpan<float>)[-0.5f, 0.5f])
            {
                var thick = Vector3.One * 0.4f;
                _tree.World.Spawn(new LocalTransform(axis * side * (size + thick)), new Body3D { Mode = BodyMode.Static },
                    new Collider3D(new BoxShape3D { Size = (size + thick * 2) * (Vector3.One - axis) + axis * 0.4f }), surface);
            }
        }
    }

    // A click two metres ahead: what is heard after the click itself.
    private float[] Reverb()
    {
        for (var i = 0; i < 20; i++)
            AudioTestUtil.Render(_server, 800, _tree);
        var click = new float[480];
        var random = new Random(5);
        for (var i = 0; i < click.Length; i++)
            click[i] = random.NextSingle() - 0.5f;
        _server.PlayOneShot(AudioStream.FromSamples(click, 1, AudioTestUtil.Rate, "click"), position: new Vector3(0, 0, -2));
        var all = new List<float>();
        while (all.Count < 2 * 48000)
            all.AddRange(AudioTestUtil.Render(_server, 800, _tree));
        return [.. all.Skip(2 * 1000)];
    }

    // How long it takes to lose 60 dB, from what is left between 5 and 25 dB below the start (T20).
    private static float Seconds(float[] reverb)
    {
        var left = new double[reverb.Length / 2 + 1];
        for (var i = left.Length - 2; i >= 0; i--)
            left[i] = left[i + 1] + reverb[2 * i] * reverb[2 * i] + reverb[2 * i + 1] * reverb[2 * i + 1];
        int At(double db) => Array.FindIndex(left, it => it < left[0] * Math.Pow(10, db / 10));
        return (At(-25) - At(-5)) * 3f / 48000;
    }

    [Theory]
    [InlineData(0.1f, 1.4f)] // by Eyring's formula, without what the air swallows
    [InlineData(0.5f, 0.21f)]
    public void ARoomRingsAsLongAsItsWallsSay(float absorption, float seconds)
    {
        _server.Acoustics = new SteamAudioAcoustics();
        Room(new Vector3(8, 4, 6), new SoundReflection(absorption, absorption, absorption) { Scattering = 0.5f });
        var reverb = Reverb();
        var rings = Seconds(reverb);
        Assert.Equal(6 * 12, _server.Stats.AcousticsTriangles);
        Assert.InRange(rings, seconds * 0.6f, seconds * 1.6f);
    }

    // 1 m from a sound the reverb has 16π/A of its energy, where A is what the walls swallow in m².
    [Theory]
    [InlineData(0.1f, false)]
    [InlineData(0.6f, false)]
    [InlineData(0.1f, true)]
    [InlineData(0.6f, true)]
    public void ItIsAsLoudAsTheWallsSay(float absorption, bool headphones)
    {
        var size = new Vector3(8, 4, 6);
        Room(size, new SoundReflection(absorption, absorption, absorption) { Scattering = 0.5f });
        double Energy()
        {
            for (var i = 0; i < 20; i++)
                AudioTestUtil.Render(_server, 800, _tree);
            var random = new Random(5);
            var thud = new float[480];
            for (var i = 1; i < thud.Length; i++)
                thud[i] = thud[i - 1] * 0.8f + (random.NextSingle() - 0.5f) * 0.2f; // low, as the air swallows the high tones
            _server.PlayOneShot(AudioStream.FromSamples(thud, 1, AudioTestUtil.Rate, "thud"), position: new Vector3(0, 0, -1));
            var energy = 0.0;
            for (var i = 0; i < 150; i++)
                energy += AudioTestUtil.Render(_server, 800, _tree).Sum(static it => (double)it * it);
            return energy;
        }

        var alone = Energy();
        _server.Acoustics = new SteamAudioAcoustics { Headphones = headphones };
        var reverb = Energy() - alone;
        var swallowed = -2f * (size.X * size.Y + size.Y * size.Z + size.Z * size.X) * MathF.Log(1f - absorption);
        Assert.Equal(10 * Math.Log10(16 * Math.PI / swallowed), 10 * Math.Log10(reverb / alone), 3.0);
    }

    [Fact]
    public void AnOpenFieldHasNone()
    {
        _server.Acoustics = new SteamAudioAcoustics();
        var nothing = AudioTestUtil.Rms(Reverb(), 0);
        Room(new Vector3(8, 4, 6), new SoundReflection());
        Assert.Equal(0f, nothing, 1e-6f);
        Assert.True(AudioTestUtil.Rms(Reverb(), 0) > 1e-3f);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ItDoesNotAllocate(bool headphones)
    {
        _server.Acoustics = new SteamAudioAcoustics { Headphones = headphones, Rays = 256, Bounces = 4 };
        Room(new Vector3(8, 4, 6), new SoundReflection());
        var buffer = new float[1600];
        _server.PlayOneShot(AudioTestUtil.Sine(440f, 60f), position: new Vector3(0, 0, -2));
        void Frame()
        {
            _tree.Tick(AudioTestUtil.Frame);
            _server.RenderNullDevice(800, buffer);
        }

        for (var i = 0; i < 100; i++)
            Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 60; i++)
                Frame();
        }));
        Assert.Equal(1, _server.Stats.ActiveVoices);
    }
}
