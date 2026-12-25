using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>#404: something else than panning places the voices (docs/audio/audio.md#spatializers).</summary>
public sealed class SpatializerTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;
    private readonly Fake _fake = new();

    public SpatializerTests()
    {
        _server = AudioTestUtil.CreateServer(_tree);
        _server.Spatializer = _fake;
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
    }

    // Both sides at a tenth, and what it was told.
    private sealed class Fake : AudioSpatializer
    {
        public List<Voice> Voices { get; } = [];
        public bool Gone { get; private set; }

        public override AudioSpatialVoice CreateVoice(int sampleRate)
        {
            Assert.Equal(AudioTestUtil.Rate, sampleRate);
            Voices.Add(new Voice());
            return Voices[^1];
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Assert.All(Voices, static it => Assert.True(it.Gone));
            Gone = true;
        }

        public sealed class Voice : AudioSpatialVoice
        {
            public int Starts;
            public Vector3 Direction;
            public float Amount;
            public bool Gone;

            public override void Start() => Starts++;

            public override void Process(ReadOnlySpan<float> mono, Span<float> stereo, Vector3 direction, float amount)
            {
                Assert.InRange(mono.Length, 1, MaxFrames);
                Assert.Equal(mono.Length * 2, stereo.Length);
                (Direction, Amount) = (direction, amount);
                for (var i = 0; i < mono.Length; i++)
                    stereo[2 * i] = stereo[2 * i + 1] = mono[i] * 0.1f;
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                Gone = true;
            }
        }
    }

    [Fact]
    public void ItPlacesSoundsIn3DAndNoOthers()
    {
        var sound = AudioTestUtil.Constant(0.5f, 10f);
        var left = _server.PlayOneShot(sound, position: new Vector3(-1, 0, 0));
        AudioTestUtil.Render(_server, 4800, _tree);
        var heard = AudioTestUtil.Render(_server, 700, _tree);
        Assert.Equal(0.05f, AudioTestUtil.Peak(heard, 0), 0.002f);
        Assert.Equal(0.05f, AudioTestUtil.Peak(heard, 1), 0.002f);
        var voice = Assert.Single(_fake.Voices);
        Assert.Equal((1, 1f), (voice.Starts, voice.Amount));
        Assert.True(Vector3.Distance(-Vector3.UnitX, voice.Direction) < 1e-4f, $"{voice.Direction}");
        _server.Stop(left);
        AudioTestUtil.Render(_server, 4800, _tree);

        _server.PlayOneShot(sound); // from nowhere
        AudioTestUtil.Render(_server, 4800, _tree);
        Assert.Equal(0.5f, AudioTestUtil.Peak(AudioTestUtil.Render(_server, 700, _tree), 0), 0.01f);
        Assert.Single(_fake.Voices);
    }

    [Fact]
    public void ItCanBeTurnedOnAndOffWhileASoundPlays()
    {
        _tree.World.Spawn(new LocalTransform(new Vector3(0, 0, -1)), new AudioEmitter3D(ResourceHandle.Of(AudioTestUtil.Constant(0.5f, 60f))) { Playing = true });
        float Level()
        {
            var before = 0f;
            for (var i = 0; i < 20; i++) // no step while it changes over
            {
                var block = AudioTestUtil.Render(_server, 480, _tree);
                for (var s = 2; s < block.Length; s += 2)
                    Assert.True(Math.Abs(block[s] - block[s - 2]) < 0.004f || i == 0, $"A step from {block[s - 2]} to {block[s]}");
                before = block[^2];
            }

            return before;
        }

        Assert.Equal(0.05f, Level(), 0.002f);
        _server.Spatializer = null;
        Assert.Equal(0.5f, Level(), 0.01f);
        _server.Spatializer = _fake;
        Assert.Equal(0.05f, Level(), 0.002f);
        Assert.Equal(2, Assert.Single(_fake.Voices).Starts);

        var other = new Fake();
        _server.Spatializer = other;
        Assert.Equal(0.05f, Level(), 0.002f);
        Assert.Single(other.Voices);
        Assert.False(_fake.Voices[0].Gone);

        _server.Dispose();
        Assert.True(_fake.Gone && other.Gone);
    }

    [Fact]
    public void NearTheHeadItIsFromEverywhere()
    {
        var listener = Transform3D.Identity;
        Assert.Equal(default, AudioMath.DirectionTo(listener, Vector3.Zero, 1f));
        Assert.Equal(0.5f, AudioMath.DirectionTo(listener, new Vector3(0, 0.15f, 0), 1f).Length(), 1e-4f);
        Assert.Equal(new Vector3(0, 0, -0.5f), AudioMath.DirectionTo(listener, new Vector3(0, 0, -20), 0.5f));
        Assert.Equal(default, AudioMath.DirectionTo(listener, new Vector3(0, 0, -20), 0f));
    }
}
