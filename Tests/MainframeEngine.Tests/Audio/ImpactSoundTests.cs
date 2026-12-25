using System.Numerics;
using System.Text;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Audio;

/// <summary>#405: what is hit rings with the tones of its material (docs/audio/impacts.md).</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class ImpactSoundTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();
    private readonly AudioServer _server;

    public ImpactSoundTests() => _server = AudioTestUtil.CreateServer(_h.Tree);

    public void Dispose() => _h.Dispose();

    // The left side of a hit, from its start to its end.
    private float[] Hit(ImpactSound sound, in ImpactHit hit, int block = 4800)
    {
        var voice = _server.PlayImpact(sound, hit);
        Assert.True(voice.IsValid);
        var all = new List<float>();
        while (_server.IsPlaying(voice))
        {
            all.AddRange(AudioTestUtil.Render(_server, block));
            Assert.True(all.Count < 40 * AudioTestUtil.Rate * 2, "It does not end.");
        }

        return [.. all.Where(static (_, i) => i % 2 == 0)];
    }

    // The energy of a signal, and of what is above some Hz in it (two one-pole high-passes).
    private static (double All, double High) Energy(float[] signal, float hz)
    {
        var keep = MathF.Exp(-2f * MathF.PI * hz / AudioTestUtil.Rate);
        var (all, high) = (0.0, 0.0);
        var (a, b) = (0f, 0f);
        foreach (var x in signal)
        {
            a += (x - a) * (1f - keep);
            var once = x - a;
            b += (once - b) * (1f - keep);
            all += x * x;
            high += (once - b) * (once - b);
        }

        return (all, high);
    }

    [Theory]
    [InlineData(ImpactMaterial.Wood)]
    [InlineData(ImpactMaterial.Metal)]
    [InlineData(ImpactMaterial.Glass)]
    [InlineData(ImpactMaterial.Stone)]
    [InlineData(ImpactMaterial.Plastic)]
    [InlineData(ImpactMaterial.Ceramic)]
    [InlineData(ImpactMaterial.Flesh)]
    public void ModalImpactFollowsImpulse(ImpactMaterial material)
    {
        var sound = ImpactSound.Of(material, size: 0.4f, fullImpulse: 10f);
        sound.Seed = 5;
        var soft = Hit(sound, new ImpactHit(4f));
        var hard = Hit(sound, new ImpactHit(8f));
        var (softAll, softHigh) = Energy(soft, 2000f);
        var (hardAll, hardHigh) = Energy(hard, 2000f);

        Assert.InRange(10 * Math.Log10(hardAll / softAll), 4, 8); // louder
        Assert.True(hardHigh / hardAll > softHigh / softAll * 1.05, $"{hardHigh / hardAll} above 2 kHz after {softHigh / softAll}"); // and brighter
        Assert.InRange(hard.Max(MathF.Abs), 0.1f, 1f);
        Assert.Equal(hard, Hit(sound, new ImpactHit(8f)));

        sound.Seed = 0;
        sound.Rebuild();
        Assert.NotEqual(Hit(sound, new ImpactHit(8f)), Hit(sound, new ImpactHit(8f)));
    }

    [Fact]
    public void ALargerObjectIsLowerAndRingsForLonger()
    {
        var sound = new ImpactSound { Modes = [new ImpactMode(400f, 0.5f, 1f)], ModesSize = 0.5f, Click = 0f, BrightnessHz = 20000f, Seed = 1 };
        var asMeasured = Hit(sound, new ImpactHit(10f) { Size = 0.5f }, block: 480);
        var twice = Hit(sound, new ImpactHit(10f) { Size = 1f }, block: 480);
        Assert.Equal(400f, AudioTestUtil.Frequency(asMeasured.AsSpan(0, 9600), 1, 0, AudioTestUtil.Rate), 10f);
        Assert.Equal(200f, AudioTestUtil.Frequency(twice.AsSpan(0, 9600), 1, 0, AudioTestUtil.Rate), 6f);
        Assert.InRange((float)twice.Length / asMeasured.Length, 1.8f, 2.2f);

        // -60 dB after half a second, and nothing left out that could be heard.
        var (start, late) = (asMeasured.AsSpan(0, 480).ToArray().Max(MathF.Abs), asMeasured.AsSpan(24000, 480).ToArray().Max(MathF.Abs));
        Assert.InRange(late / start, 0.0008f, 0.0012f);
        Assert.True(asMeasured.AsSpan(^480).ToArray().Max(MathF.Abs) < 6e-4f);
    }

    [Fact]
    public void WhereItIsHitChangesWhichTonesRing()
    {
        var sound = new ImpactSound { Modes = [new ImpactMode(300f, 1f, 0.2f), new ImpactMode(3000f, 1f, 1f)], Click = 0f, BrightnessHz = 20000f, Seed = 1 };
        var (all, high) = Energy(Hit(sound, new ImpactHit(10f) { Edge = 1f }), 1500f);
        var (allInTheMiddle, highInTheMiddle) = Energy(Hit(sound, new ImpactHit(10f) { Edge = 0f }), 1500f);
        Assert.True(highInTheMiddle / allInTheMiddle < 0.8 * (high / all), $"{highInTheMiddle / allInTheMiddle} and {high / all}");
    }

    [Fact]
    public void ItDoesNotDependOnTheBlocksOfTheDevice()
    {
        var sound = ImpactSound.Of(ImpactMaterial.Glass, 0.3f);
        sound.Seed = 3;
        var large = Hit(sound, new ImpactHit(10f), block: 4800);
        var small = Hit(sound, new ImpactHit(10f), block: 480);
        Assert.Equal(large.AsSpan(0, 9600).ToArray(), small.AsSpan(0, 9600).ToArray());
    }

    [Fact]
    public void HitsThatNobodyHearsTakeNoVoice()
    {
        var sound = ImpactSound.Of(ImpactMaterial.Metal);
        Assert.False(_server.PlayImpact(sound, new ImpactHit(0f)).IsValid);
        Assert.False(_server.PlayImpact(sound, new ImpactHit(1f), position: new Vector3(2000, 0, 0)).IsValid);
        Assert.True(_server.PlayImpact(sound, new ImpactHit(float.NaN)).IsValid);
        Assert.True(_server.PlayOneShot(sound).IsValid); // as any other sound
        Assert.False(_server.PlayImpact(new ImpactSound { Modes = [new ImpactMode(0f, 1f, 1f)] }, new ImpactHit(10f)).IsValid);
    }

    [Fact]
    public void ItIsSavedWithItsModes()
    {
        var sound = new ImpactSound { Modes = [new ImpactMode(400f, 0.5f, 1f), new ImpactMode(1130f, 0.2f, 0.4f)], ModesSize = 0.3f, FullImpulse = 2f, Seed = 9 };
        var folder = Directory.CreateTempSubdirectory("mf-impact");
        try
        {
            var path = Path.Combine(folder.FullName, "pan.mfres");
            ResourceSaver.Save(sound, path);
            Assert.Contains("ImpactMode", File.ReadAllText(path, Encoding.UTF8), StringComparison.Ordinal);
            var loaded = (ImpactSound)ResourceLoader.Load<AudioStream>(path);
            Assert.Equal(Hit(sound, new ImpactHit(2f)), Hit(loaded, new ImpactHit(2f)));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private Entity Ground(bool reports) =>
        _h.World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static) { ReportsContacts = reports }, new Collider3D(new BoxShape3D { Size = new Vector3(50, 1, 50) }));

    private Entity Crate(float y, bool reports) => _h.World.Spawn(new LocalTransform(new Vector3(0, y, -2)), new Body3D(5f) { ReportsContacts = reports }, new Collider3D(new BoxShape3D()),
        default(BodyVelocity3D), new ImpactSounds(ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Wood))));

    // The most voices at once, and the loudest sample.
    private (int Voices, float Peak) Run(int frames)
    {
        var (voices, peak) = (0, 0f);
        for (var i = 0; i < frames; i++)
        {
            peak = Math.Max(peak, AudioTestUtil.Peak(AudioTestUtil.Render(_server, 800, _h.Tree), 0));
            voices = Math.Max(voices, _server.Stats.ActiveVoices);
        }

        return (voices, peak);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ABodySoundsWhenItLands(bool crateReports, bool groundReports)
    {
        Ground(groundReports);
        Crate(1.5f, crateReports);
        Assert.Equal((0, 0f), Run(15));
        var (voices, peak) = Run(60);
        Assert.Equal(1, voices);
        Assert.InRange(peak, 0.05f, 1f);
        Run(60);
        Assert.Equal((0, 0f), Run(30)); // it lies still
    }

    [Fact]
    public void BothOfThemSoundAndOneThatIsLaidDownDoesNot()
    {
        var ground = Ground(reports: false);
        Crate(0.501f, reports: true);
        Assert.Equal((0, 0f), Run(30));

        _h.World.Add(ground, new ImpactSounds(ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Metal, size: 2f))));
        _h.World.Spawn(new LocalTransform(new Vector3(-5, 2, 0)), new Body3D(5f) { ReportsContacts = true }, new Collider3D(new SphereShape3D()), default(BodyVelocity3D),
            new ImpactSounds(ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Stone))));
        Assert.Equal(2, Run(60).Voices);
    }

    [Fact]
    public void HitsDoNotAllocate()
    {
        var sound = ImpactSound.Of(ImpactMaterial.Metal, 0.3f);
        var buffer = new float[1600];
        var frame = 0;
        void Frame()
        {
            if (frame++ % 3 == 0)
                _server.PlayImpact(sound, new ImpactHit(5f), position: new Vector3(2, 0, 0));
            _h.Tree.Tick(AudioTestUtil.Frame);
            _server.RenderNullDevice(800, buffer);
        }

        for (var i = 0; i < 600; i++) // until every voice of the bus has had one
            Frame();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 200; i++)
                Frame();
        }));
        Assert.False(_server.Stats.Faulted);
        Assert.True(_server.Stats.ActiveVoices > 5);
    }

    // A metre a second of 20 kg unless told otherwise; the loudness of its second half second and the share of it above 2 kHz.
    private (double Rms, double High) Slid(ImpactSound sound, in SlideMotion motion)
    {
        var voice = _server.PlaySlide(sound, motion);
        AudioTestUtil.Render(_server, AudioTestUtil.Rate / 2);
        var left = AudioTestUtil.Render(_server, AudioTestUtil.Rate / 2).Where(static (_, i) => i % 2 == 0).ToArray();
        Assert.True(_server.SetSlide(voice, default));
        AudioTestUtil.Render(_server, AudioTestUtil.Rate * 3);
        Assert.InRange(AudioTestUtil.Peak(AudioTestUtil.Render(_server, 4800), 0), 0f, 1e-4f); // at rest
        Assert.True(_server.IsPlaying(voice));
        _server.Stop(voice);
        AudioTestUtil.Render(_server, 4800);
        Assert.False(_server.SetSlide(voice, motion));
        var (all, high) = Energy(left, 2000f);
        return (Math.Sqrt(all / left.Length), high / all);
    }

    [Theory]
    [InlineData(ImpactMaterial.Wood)]
    [InlineData(ImpactMaterial.Metal)]
    [InlineData(ImpactMaterial.Glass)]
    [InlineData(ImpactMaterial.Stone)]
    [InlineData(ImpactMaterial.Plastic)]
    [InlineData(ImpactMaterial.Ceramic)]
    [InlineData(ImpactMaterial.Flesh)]
    public void AScrapeFollowsItsSpeedAndARollIsQuieter(ImpactMaterial material)
    {
        var sound = ImpactSound.Of(material, size: 0.5f);
        sound.Seed = 4;
        var slow = Slid(sound, new SlideMotion(0.5f, load: 200f));
        var fast = Slid(sound, new SlideMotion(2f, load: 200f));
        var roll = Slid(sound, new SlideMotion(0f, load: 200f) { Roll = 2f });
        Assert.InRange(20 * Math.Log10(fast.Rms / slow.Rms), 6, 15);
        Assert.True(fast.High > slow.High, $"{fast.High} above 2 kHz after {slow.High}");
        Assert.InRange(20 * Math.Log10(fast.Rms / roll.Rms), 4, 25);
        Assert.True(roll.High < fast.High);
        Assert.InRange(fast.Rms, 0.02, 0.3);
    }

    [Fact]
    public void ABodyIsHeardWhileItSlidesAndWhileItRolls()
    {
        Ground(reports: false);
        var crate = Crate(0.5f, reports: true);
        Run(20);
        _h.World.Get<BodyVelocity3D>(crate).Linear = new Vector3(5, 0, 0);
        Run(5);
        var (voices, peak) = Run(15);
        Assert.Equal(1, voices);
        Assert.InRange(peak, 0.005f, 0.5f);
        Run(90); // it stops
        Assert.Equal((0, 0f), Run(20));

        var ball = _h.World.Spawn(new LocalTransform(new Vector3(0, 0.5f, 3)), new Body3D(5f) { ReportsContacts = true, AngularDamping = 0f }, new Collider3D(new SphereShape3D()),
            new BodyVelocity3D(new Vector3(3, 0, 0), new Vector3(0, 0, -6)), new ImpactSounds(ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Stone))));
        Run(20);
        (voices, peak) = Run(20);
        Assert.Equal(1, voices);
        Assert.InRange(peak, 0.0005f, 0.1f);

        _h.World.Get<ImpactSounds>(ball).SlideVolumeDb = -80f;
        Run(20);
        Assert.Equal((0, 0f), Run(10));
        _h.World.Get<ImpactSounds>(ball).SlideVolumeDb = 0f;
        Assert.Equal(1, Run(10).Voices);
        _h.World.Despawn(ball);
        Run(20);
        Assert.Equal((0, 0f), Run(10));
    }

    [Fact]
    public void SlidesDoNotAllocate()
    {
        Ground(reports: false);
        var crates = new Entity[20];
        for (var i = 0; i < crates.Length; i++)
        {
            crates[i] = _h.World.Spawn(new LocalTransform(new Vector3(i - 10, 0.25f, -2 - i % 3 * 2)), new Body3D(5f) { ReportsContacts = true },
                new Collider3D(new BoxShape3D { Size = new Vector3(0.5f) }), default(BodyVelocity3D), new ImpactSounds(ResourceHandle.Of(ImpactSound.Of(ImpactMaterial.Metal))));
        }

        var buffer = new float[1600];
        void Frame()
        {
            foreach (var crate in crates)
                _h.World.Get<BodyVelocity3D>(crate).Linear.Z = 1f;
            _h.Tree.Tick(AudioTestUtil.Frame);
            _server.RenderNullDevice(800, buffer);
        }

        for (var i = 0; i < 200; i++)
            Frame();
        Assert.Equal(crates.Length, _server.Stats.ActiveVoices);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 100; i++)
                Frame();
        }));
        Assert.False(_server.Stats.Faulted);
    }
}
