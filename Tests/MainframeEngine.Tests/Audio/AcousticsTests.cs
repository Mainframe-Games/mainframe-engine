using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Audio;

/// <summary>#404: sounds in 3D go to the reverb of the place, which gets the surfaces around the listener (docs/audio/audio.md#the-reverb-of-a-place).</summary>
public sealed class AcousticsTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;
    private readonly Fake _fake = new();
    private readonly Entity _ear;

    public AcousticsTests()
    {
        PhysicsServer3D.For(_tree);
        _server = AudioTestUtil.CreateServer(_tree);
        _server.Acoustics = _fake;
        _ear = _tree.World.Spawn(new LocalTransform(Vector3.Zero), new AudioListener());
        Listen(4800);
    }

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
    }

    // The reverb of a sound is the sound itself, on the left side only.
    private sealed class Fake : AudioAcoustics
    {
        public readonly List<Vector3> Corners = [];
        public readonly List<SoundReflection> Surfaces = [];
        public volatile int Asked;
        public volatile int Updates;
        public Vector3 Listener;
        public Quaternion Turned;
        public int Starts;
        public bool Gone;

        public override float Reach => 20f;

        public override void Prepare(int sampleRate) => Assert.Equal(AudioTestUtil.Rate, sampleRate);

        public override void SetSurfaces(ReadOnlySpan<Vector3> corners, ReadOnlySpan<int> kinds, ReadOnlySpan<SoundReflection> surfaces)
        {
            Assert.Equal(corners.Length, kinds.Length * 3);
            Corners.Clear();
            Surfaces.Clear();
            Corners.AddRange(corners);
            foreach (var kind in kinds)
                Surfaces.Add(surfaces[kind]);
            Asked++;
        }

        public override void Update(Vector3 listener)
        {
            Listener = listener;
            Updates++;
        }

        public override void Start() => Starts++;

        public override void Process(ReadOnlySpan<float> mono, Span<float> stereo, Quaternion listener)
        {
            Assert.InRange(mono.Length, 1, MaxFrames);
            Turned = listener;
            for (var i = 0; i < mono.Length; i++)
                (stereo[2 * i], stereo[2 * i + 1]) = (mono[i], 0f);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            Gone = true;
        }
    }

    private float[] Listen(int frames) => AudioTestUtil.Render(_server, frames, _tree);

    private void AWhile()
    {
        for (var i = 0; i < 30; i++)
            Listen(800);
    }

    // Of both sides once it is steady.
    private (float Left, float Right) Level()
    {
        Listen(4800);
        var heard = Listen(700);
        return (AudioTestUtil.Peak(heard, 0), AudioTestUtil.Peak(heard, 1));
    }

    private Entity Wall(Vector3 place, SoundReflection? surface = null, BodyMode mode = BodyMode.Static)
    {
        var wall = _tree.World.Spawn(new LocalTransform(place), new Body3D { Mode = mode, GravityScale = 0f }, new Collider3D(new BoxShape3D { Size = Vector3.One }));
        if (surface is { } own)
            _tree.World.Add(wall, own);
        return wall;
    }

    [Fact]
    public void SoundsIn3DHaveAReverbAndNoOthers()
    {
        _server.PlayOneShot(AudioTestUtil.Constant(0.1f, 60f)); // from nowhere
        Assert.Equal(0.1f, Level().Left, 0.002f);

        var ahead = _server.PlayOneShot(AudioTestUtil.Constant(0.1f, 60f), position: new Vector3(0, 0, -1));
        var level = Level();
        Assert.Equal(0.3f, level.Left, 0.004f);
        Assert.Equal(0.2f, level.Right, 0.004f);
        _server.Stop(ahead);

        // Four times quieter where it is, and twice in the reverb.
        _server.PlayOneShot(AudioTestUtil.Constant(0.1f, 60f), position: new Vector3(0, 0, -4));
        level = Level();
        Assert.Equal(0.1f + 0.025f + 0.05f, level.Left, 0.004f);
        Assert.Equal(0.1f + 0.025f, level.Right, 0.004f);

        // The volume of its bus counts once, and so does the master's.
        _server.GetBus("SFX")!.VolumeDb = -6.0206f;
        level = Level();
        Assert.Equal((0.1f + 0.025f + 0.05f) / 2f, level.Left, 0.004f);
        _server.GetBus("SFX")!.VolumeDb = 0f;
        _server.Master.VolumeDb = -6.0206f;
        Assert.Equal((0.1f + 0.025f + 0.05f) / 2f, Level().Left, 0.004f);
    }

    [Fact]
    public void ItCanBeTurnedOnAndOff()
    {
        _server.PlayOneShot(AudioTestUtil.Constant(0.1f, 60f), position: new Vector3(0, 0, -1));
        Assert.Equal(0.2f, Level().Left, 0.002f);
        _server.Acoustics = null;
        var fades = Listen(4800);
        for (var i = 2; i < fades.Length; i += 2)
            Assert.True(Math.Abs(fades[i] - fades[i - 2]) < 0.002f, $"A step from {fades[i - 2]} to {fades[i]}");
        Assert.Equal(0.1f, Level().Left, 0.002f);
        _server.Acoustics = _fake;
        Assert.Equal(0.2f, Level().Left, 0.002f);
        Assert.Equal(2, _fake.Starts);

        _server.Acoustics = null;
        Listen(800);
        _server.Dispose();
        Assert.True(_fake.Gone);
    }

    [Fact]
    public void ItGetsTheStaticBodiesAround()
    {
        var wall = Wall(new Vector3(5, 0, 0), SoundReflection.Brick);
        Wall(new Vector3(0, 0, 5), mode: BodyMode.Dynamic);
        Wall(new Vector3(100, 0, 0));
        AWhile();
        Assert.Equal(12 * 3, _fake.Corners.Count);
        Assert.Equal(12, _server.Stats.AcousticsTriangles);
        Assert.All(_fake.Surfaces, static it => Assert.Equal(SoundReflection.Brick, it));
        Assert.Equal(new Vector3(4.5f, -0.5f, -0.5f), _fake.Corners.Aggregate(Vector3.Min) + _tree.World.Read<LocalTransform>(_ear).Translation - _fake.Listener);

        // As long as nothing changes nearby, and the listener stays about there, it is not asked again.
        var asked = _fake.Asked;
        _tree.World.Get<LocalTransform>(_ear).Translation = new Vector3(3, 0, 0);
        AWhile();
        Assert.Equal(asked, _fake.Asked);
        Assert.Equal(new Vector3(3, 0, 0), _fake.Listener);
        var updates = _fake.Updates;
        AWhile();
        Assert.Equal(updates, _fake.Updates);

        _tree.World.Get<LocalTransform>(wall).Translation = new Vector3(5, 1, 0);
        AWhile();
        Assert.Equal(asked + 1, _fake.Asked);
        _tree.World.Get<SoundReflection>(wall) = SoundReflection.Carpet;
        AWhile();
        Assert.Equal(asked + 2, _fake.Asked);
        Assert.All(_fake.Surfaces, static it => Assert.Equal(SoundReflection.Carpet, it));

        _tree.World.Get<LocalTransform>(_ear).Translation = new Vector3(100, 0, 3);
        AWhile();
        Assert.Equal(12 * 3, _fake.Corners.Count);
        Assert.Equal(new Vector3(0, 0, -3), (_fake.Corners.Aggregate(Vector3.Min) + _fake.Corners.Aggregate(Vector3.Max)) / 2f - _fake.Listener);
        Assert.Equal(new SoundReflection(), _fake.Surfaces[0]);

        _server.AcousticsLayers = 0;
        AWhile();
        Assert.Empty(_fake.Corners);
    }

    [Fact]
    public void ItKnowsHowTheListenerIsTurned()
    {
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 2.5f);
        _tree.World.Get<LocalTransform>(_ear).Rotation = turned;
        Listen(1600);
        Assert.True(MathF.Abs(Quaternion.Dot(turned, _fake.Turned)) > 0.9999f, $"{_fake.Turned}");
    }

    [Fact]
    public void WithASoundDeviceItHasAThreadOfItsOwn()
    {
        using var server = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.Null, SampleRate = AudioTestUtil.Rate }, _tree);
        var fake = new Fake();
        server.Acoustics = fake;
        server.Process(AudioTestUtil.Frame);
        Assert.True(SpinWait.SpinUntil(() => fake.Updates > 0, 10_000));
        server.Dispose();
        Assert.True(fake.Gone);
    }
}
