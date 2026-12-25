using System.Numerics;
using BenchmarkDotNet.Attributes;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;

namespace MainframeEngine.Benchmarks;

/// <summary>
/// Audio costs (M7): the game → audio command ring, attenuation curves and listener-space projection, the audio
/// server's per-frame update for 32 moving positional voices, and mixing one device block of 32 voices.
/// </summary>
[MemoryDiagnoser]
public class AudioBenchmarks : IDisposable
{
    private readonly SoundPaths _paths = new();
    private readonly Vector3[] _walls = new Vector3[2400];
    private const int Emitters = 32;

    private readonly SpscRing<AudioCommand> _ring = new(4096);
    private readonly AudioCommand[] _batch = new AudioCommand[64];
    private readonly Vector3[] _positions = new Vector3[Emitters];
    private Transform3D _listener;
    private SceneTree _tree = null!;
    private AudioServer _server = null!;
    private readonly Entity[] _emitters = new Entity[Emitters];
    private readonly GameTime _time = new() { DeltaTime = 1f / 60f, FrameCount = 1 };
    private readonly float _maxDistance = 40f;
    private float _phase;
    private SceneTree _entityTree = null!;
    private AudioServer _entityServer = null!;
    private readonly Entity[] _entities = new Entity[Emitters];
    private AudioServer _granularServer = null!;
    private AudioServer _impactServer = null!;
    private AudioServer _slideServer = null!;
    private readonly ImpactSound _impact = new() { Seed = 1, Click = 0f, Modes = [.. Enumerable.Range(1, 32).Select(static i => new ImpactMode(100f * i, 60f, 1f))] };
    private SceneTree _crowdTree = null!;
    private AudioServer _crowdServer = null!;
    private Entity _crowdEar;
    private SceneTree _walledTree = null!;
    private AudioServer _walledServer = null!;

    [GlobalSetup]
    public void Setup()
    {
        for (var i = 0; i < _batch.Length; i++)
            _batch[i] = new AudioCommand { Type = AudioCommandType.SetVoiceParams, Index = i, Generation = 1, Params = VoiceParams.Default };
        for (var i = 0; i < Emitters; i++)
            _positions[i] = new Vector3(MathF.Cos(i) * (2 + i), 0.5f * i, MathF.Sin(i) * (2 + i));
        _listener = new Transform3D(Basis.FromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f)), new Vector3(1, 2, 3));

        // 32 looping positional voices, on the manual null device.
        _tree = new SceneTree();
        _server = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null }, _tree);
        _tree.Servers.Register(_server);
        var tone = new float[48000];
        for (var i = 0; i < tone.Length; i++)
            tone[i] = 0.1f * MathF.Sin(2 * MathF.PI * 220 * i / 48000f);
        var stream = AudioStream.FromSamples(tone, 1, 48000, "bench tone");
        var sound = ResourceHandle.Of(stream);
        for (var i = 0; i < Emitters; i++)
            _emitters[i] = _tree.World.Spawn(new LocalTransform(_positions[i]), new AudioEmitter3D(sound) { Bus = "SFX", Loop = true, UnitSize = 1f, MaxDistance = 100f, LowPassAtMaxDistance = i % 2 == 0 ? 2000f : 0f });

        // The same voices among 10,000 that are silent.
        _entityTree = new SceneTree();
        _entityServer = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null }, _entityTree);
        _entityTree.Servers.Register(_entityServer);
        for (var i = 0; i < 10_000; i++)
        {
            var emitter = new AudioEmitter3D(sound) { Bus = "SFX", Loop = true, UnitSize = 1f, MaxDistance = 100f, LowPassAtMaxDistance = i % 2 == 0 ? 2000f : 0f, Playing = i < Emitters };
            var entity = _entityTree.World.Spawn(new LocalTransform(_positions[i % Emitters]), emitter);
            if (i < Emitters)
                _entities[i] = entity;
        }

        // 10,000 that all play, over a square kilometre that the listener walks through.
        _crowdTree = new SceneTree();
        _crowdServer = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null }, _crowdTree);
        _crowdTree.Servers.Register(_crowdServer);
        for (var i = 0; i < 10_000; i++)
            _crowdTree.World.Spawn(new LocalTransform(new Vector3(i % 100 * 10 - 500, 0, i / 100 * 10 - 500)), new AudioEmitter3D(sound) { Bus = "SFX", Loop = true, MaxDistance = 100f });
        _crowdEar = _crowdTree.World.Spawn(LocalTransform.Identity, new AudioListener());

        // 64 emitters among 400 walls.
        _walledTree = new SceneTree();
        _walledTree.Servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        _walledServer = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null, OccluderLayers = 1 }, _walledTree);
        _walledTree.Servers.Register(_walledServer);
        var wall = new BoxShape3D { Size = new Vector3(6f, 4f, 0.3f) };
        for (var i = 0; i < 400; i++)
            _walledTree.World.Spawn(new LocalTransform(new Vector3(i % 20 * 10 - 95, 0, i / 20 * 10 - 95)), new Body3D(BodyMode.Static), new Collider3D(wall));
        for (var i = 0; i < 64; i++)
            _walledTree.World.Spawn(new LocalTransform(new Vector3(i % 8 * 20 - 71, 0, i / 8 * 20 - 71)), new AudioEmitter3D(sound) { Bus = "SFX", Loop = true });

        for (var i = 0; i < 400; i++)
        {
            var middle = new Vector3(i % 20 * 10 - 95, 0, i / 20 * 10 - 95);
            var (left, right, up) = (middle - new Vector3(3, 2, 0), middle + new Vector3(3, -2, 0), new Vector3(0, 4, 0));
            Vector3[] quad = [left, right, right + up, left, right + up, left + up];
            quad.CopyTo(_walls, i * 6);
        }

        // One texture with about 24 grains at a time, alone on its server.
        _granularServer = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null });
        _granularServer.PlayOneShot(new GranularSound
        {
            Seed = 1,
            Parameters = [new GranularParameter { Name = "speed", Default = 0.5f }],
            Layers =
            [
                new GranularLayer
                {
                    Clips = [stream],
                    Density = 120f,
                    LengthMs = 200f,
                    PitchSpread = 3f,
                    Curves = [new GranularCurve { Parameter = "speed", Target = GranularTarget.Cutoff, Points = [new(0, 500), new(1, 9000)] }],
                },
            ],
        }, "SFX");
        _granularServer.RenderNullDevice(48000);

        _impactServer = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null });
        _impactServer.PlayImpact(_impact, new ImpactHit(10f));
        _impactServer.RenderNullDevice(480);

        _slideServer = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null });
        _slideServer.PlaySlide(_impact, new SlideMotion(1f, 200f) { Roll = 1f });
        _slideServer.RenderNullDevice(480);

        for (var i = 0; i < 30; i++)
        {
            ServerFrame32PositionalVoices();
            ServerFrame10kEmitterEntities();
            VirtualVoices10k();
            SoundOcclusion64Emitters();
        }
    }

    /// <summary>One frame's batch: 64 commands published to the ring at once, then drained by the consumer.</summary>
    [Benchmark]
    public int CommandBatchEnqueueAndDrain64()
    {
        _ring.EnqueueBatch(_batch);
        var count = 0;
        while (_ring.TryDequeue(out _))
            count++;
        return count;
    }

    /// <summary>Every attenuation model at 64 distances.</summary>
    [Benchmark]
    public float AttenuationCurvesAllModels()
    {
        var sum = 0f;
        for (var model = AttenuationModel.Disabled; model <= AttenuationModel.Exponential; model++)
        {
            for (var d = 0; d < 64; d++)
                sum += AudioMath.Attenuation(model, d * 0.75f, 2f, _maxDistance, 1f);
        }

        return sum;
    }

    /// <summary>Listener-space projection, attenuation and pan gains for 32 emitters (the per-frame spatial math).</summary>
    [Benchmark]
    public float SpatialProjection32Emitters()
    {
        var sum = 0f;
        for (var i = 0; i < _positions.Length; i++)
        {
            AudioMath.ProjectToListener(_listener, _positions[i], 1f, out var distance, out var pan);
            var gain = AudioMath.Attenuation(AttenuationModel.Inverse, distance, 1f, 100f);
            AudioMath.PanGains(pan, out var left, out var right);
            sum += gain * (left + right);
        }

        return sum;
    }

    /// <summary>
    /// The game thread's audio work per frame with 32 moving positional voices: the tree tick (transform sync +
    /// <see cref="AudioServer.Process"/>: listener, attenuation, panning, low-pass, command batch) plus draining the
    /// batch on a one-frame null-device render.
    /// </summary>
    [Benchmark]
    public void ServerFrame32PositionalVoices()
    {
        _phase += 0.01f;
        for (var i = 0; i < _emitters.Length; i++)
            _tree.World.Get<LocalTransform>(_emitters[i]).Translation = _positions[i] + new Vector3(MathF.Sin(_phase + i), 0, 0);
        _tree.Tick(_time);
        _server.RenderNullDevice(1);
    }

    /// <summary>The same for 10,000 entities with a sound, of which 32 are heard and move (#370).</summary>
    [Benchmark]
    public void ServerFrame10kEmitterEntities()
    {
        _phase += 0.01f;
        for (var i = 0; i < _entities.Length; i++)
            _entityTree.World.Get<LocalTransform>(_entities[i]).Translation = _positions[i] + new Vector3(MathF.Sin(_phase + i), 0, 0);
        _entityTree.Tick(_time);
        _entityServer.RenderNullDevice(1);
    }

    /// <summary>10,000 emitters that all play, on the 64 voices of their bus, around a listener who walks (#402).</summary>
    [Benchmark]
    public void VirtualVoices10k()
    {
        _phase += 0.01f;
        _crowdTree.World.Get<LocalTransform>(_crowdEar).Translation.X = 300f * MathF.Sin(_phase * 0.02f);
        _crowdTree.Tick(_time);
        _crowdServer.RenderNullDevice(1);
    }

    /// <summary>64 emitters that are looked at for walls in turn (#403).</summary>
    [Benchmark]
    public void SoundOcclusion64Emitters()
    {
        _walledTree.Tick(_time);
        _walledServer.RenderNullDevice(1);
    }

    /// <summary>The ways of sound around corners from one place among 400 walls, on the thread of the acoustics (ADR 0424).</summary>
    [Benchmark]
    public void SoundPathsAmong400Walls() => _paths.Build(_walls, new Vector3(3f, 1f, 3f));

    /// <summary>The audio thread mixing one device block (480 frames = 10 ms at 48 kHz) of 32 voices through the bus graph.</summary>
    [Benchmark]
    public void MixBlock480Frames32Voices() => _server.RenderNullDevice(480);

    /// <summary>The audio thread making one device block of a <see cref="GranularSound"/> with about 24 grains and a low-pass (#401).</summary>
    [Benchmark]
    public void MixBlock480FramesGranular() => _granularServer.RenderNullDevice(480);

    /// <summary>The audio thread making one device block of an <see cref="ImpactSound"/> of 32 tones (#405). It is struck again before they are gone.</summary>
    [Benchmark]
    public void MixBlock480FramesImpact()
    {
        if (_impactServer.Stats.ActiveVoices == 0)
            _impactServer.PlayImpact(_impact, new ImpactHit(10f));
        _impactServer.RenderNullDevice(480);
    }

    /// <summary>The same object while it scrapes and rolls (#405).</summary>
    [Benchmark]
    public void MixBlock480FramesSlide() => _slideServer.RenderNullDevice(480);

    [GlobalCleanup]
    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
        _entityTree.Shutdown();
        _entityServer.Dispose();
        _granularServer.Dispose();
        _impactServer.Dispose();
        _slideServer.Dispose();
        _crowdTree.Shutdown();
        _crowdServer.Dispose();
        _walledTree.Shutdown();
        _walledTree.Servers.Dispose();
    }
}
