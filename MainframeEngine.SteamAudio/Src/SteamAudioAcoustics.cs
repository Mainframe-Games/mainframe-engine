using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.SteamAudio;

/// <summary>
/// The reverb of the place where the listener is, from rays that go from surface to surface, with Steam Audio (docs/audio/steam-audio.md#the-reverb-of-a-place):
/// <c>audio.Acoustics = new SteamAudioAcoustics();</c>. A tunnel rings, a room with a carpet does not, and a field has hardly any.
/// </summary>
public sealed unsafe class SteamAudioAcoustics : AudioAcoustics
{
    // Steam Audio takes blocks of one size. The reverb is one of them late, which is less than the way to a wall two metres off and back.
    private const int Frames = 512;
    private const int Order = 1; // of the ambisonics: four channels, which tell where the reverb comes from
    private const int Channels = (Order + 1) * (Order + 1);

    private nint _context, _hrtf, _simulator, _source, _scene, _reflections, _decode;
    private float* _input; // then the channels, then left and right
    private int _at;
    private int _samples; // of the reverb at its longest
    private nint _response; // of the place, once there is one

    /// <summary>Loads Steam Audio.</summary>
    /// <exception cref="InvalidOperationException">Its library is not there for this platform, or does not start.</exception>
    public SteamAudioAcoustics() => _context = Phonon.Start();

    /// <summary>Rays from the listener, each time. More is steadier, and takes longer on the thread that works it out.</summary>
    public int Rays { get; init; } = 1024;

    /// <summary>How many surfaces a ray goes to. In a room of 8 by 6 m sound meets one every 11 ms, so 128 are 1.4 s.</summary>
    public int Bounces { get; init; } = 128;

    /// <summary>The longest reverb, in seconds. What it costs on the audio thread grows with it.</summary>
    public float MaxSeconds { get; init; } = 2f;

    /// <summary>For headphones: the reverb comes from around the head, as sounds do with a <see cref="SteamAudioSpatializer"/>. Without, it is spread between left and right.</summary>
    public bool Headphones { get; init; }

    /// <summary>How loud the reverb is: 1 is as the surfaces have it.</summary>
    public float Volume { get; set; } = 1f;

    /// <inheritdoc/>
    public override float Reach => 40f;

    /// <inheritdoc/>
    public override void Prepare(int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_context == 0, this);
        if (_simulator != 0)
            throw new InvalidOperationException("It belongs to an AudioServer already.");
        var seconds = Math.Clamp(MaxSeconds, 0.1f, 10f);
        var audio = new Phonon.AudioSettings { SampleRate = sampleRate, FrameSize = Frames };
        _samples = (int)(seconds * sampleRate);

        nint made;
        if (Headphones)
        {
            var hrtf = new Phonon.HrtfSettings { Volume = 1f };
            Phonon.Check(Phonon.HrtfCreate(_context, &audio, &hrtf, &made), "load its HRTF");
            _hrtf = made;
        }

        var simulation = new Phonon.SimulationSettings
        {
            Flags = Phonon.Reflections,
            MaxOcclusionSamples = 1,
            MaxRays = Math.Clamp(Rays, 64, 65536),
            DiffuseSamples = 32,
            MaxDuration = seconds,
            MaxOrder = Order,
            MaxSources = 1,
            Threads = 1,
            RayBatchSize = 1,
            VisibilitySamples = 1,
            SampleRate = sampleRate,
            FrameSize = Frames,
        };
        Phonon.Check(Phonon.SimulatorCreate(_context, &simulation, &made), "make a simulator");
        _simulator = made;
        var flags = Phonon.Reflections;
        Phonon.Check(Phonon.SourceCreate(_simulator, &flags, &made), "make a source");
        _source = made;
        Phonon.SourceAdd(_source, _simulator);

        var reflections = new Phonon.ReflectionEffectSettings { Samples = _samples, Channels = Channels };
        Phonon.Check(Phonon.ReflectionEffectCreate(_context, &audio, &reflections, &made), "make a reverb");
        _reflections = made;
        var decode = new Phonon.AmbisonicsDecodeEffectSettings { Layout = new Phonon.SpeakerLayout { Type = 1 }, Hrtf = _hrtf, MaxOrder = Order };
        Phonon.Check(Phonon.AmbisonicsDecodeEffectCreate(_context, &audio, &decode, &made), "make a decoder");
        _decode = made;
        _input = (float*)NativeMemory.AlignedAlloc((1 + Channels + 2) * Frames * sizeof(float), 64);
        Clear();
    }

    /// <inheritdoc/>
    public override void SetSurfaces(ReadOnlySpan<Vector3> corners, ReadOnlySpan<int> kinds, ReadOnlySpan<SoundReflection> surfaces)
    {
        nint scene, mesh = 0;
        var settings = default(Phonon.SceneSettings);
        Phonon.Check(Phonon.SceneCreate(_context, &settings, &scene), "make a scene");
        if (!kinds.IsEmpty)
        {
            var materials = new Phonon.Material[surfaces.Length];
            for (var i = 0; i < materials.Length; i++)
            {
                materials[i] = new Phonon.Material
                {
                    Absorption = Vector3.Clamp(new Vector3(surfaces[i].Low, surfaces[i].Middle, surfaces[i].High), Vector3.Zero, Vector3.One),
                    Scattering = Math.Clamp(surfaces[i].Scattering, 0f, 1f),
                };
            }

            var indices = new int[corners.Length];
            for (var i = 0; i < indices.Length; i++)
                indices[i] = i;
            fixed (Vector3* vertices = corners)
            fixed (int* triangles = indices, of = kinds)
            fixed (Phonon.Material* material = materials)
            {
                var walls = new Phonon.StaticMeshSettings
                {
                    Vertices = corners.Length,
                    Triangles = kinds.Length,
                    Materials = materials.Length,
                    VertexData = vertices,
                    TriangleData = triangles,
                    MaterialIndices = of,
                    MaterialData = material,
                };
                var error = Phonon.StaticMeshCreate(scene, &walls, &mesh);
                if (error != 0)
                    Phonon.SceneRelease(&scene);
                Phonon.Check(error, "take the surfaces");
            }

            Phonon.StaticMeshAdd(mesh, scene);
            Phonon.StaticMeshRelease(&mesh); // the scene has it
        }

        Phonon.SceneCommit(scene);
        Phonon.SimulatorSetScene(_simulator, scene);
        Phonon.SimulatorCommit(_simulator);
        var old = _scene;
        _scene = scene;
        if (old != 0)
            Phonon.SceneRelease(&old);
    }

    /// <inheritdoc/>
    public override void Update(Vector3 listener)
    {
        if (_scene == 0)
            return;

        // The reverb of a sound at the listener is that of the place. The sounds bring their own distance.
        var at = Phonon.Space.At(listener);
        var source = new Phonon.SimulationInputs { Flags = Phonon.Reflections, Source = at, ReverbScale = Vector3.One };
        Phonon.SourceSetInputs(_source, Phonon.Reflections, &source);
        var shared = new Phonon.SimulationSharedInputs
        {
            Listener = at,
            Rays = Math.Clamp(Rays, 64, 65536),
            Bounces = Math.Clamp(Bounces, 1, 256),
            Duration = Math.Clamp(MaxSeconds, 0.1f, 10f),
            Order = Order,
            IrradianceMinDistance = 1f,
        };
        Phonon.SimulatorSetSharedInputs(_simulator, Phonon.Reflections, &shared);
        Phonon.SimulatorRunReflections(_simulator);
        Phonon.SimulationOutputs outputs;
        Phonon.SourceGetOutputs(_source, Phonon.Reflections, &outputs);
        Volatile.Write(ref _response, outputs.Reflections.Response);
    }

    /// <inheritdoc/>
    public override void Start()
    {
        Phonon.ReflectionEffectReset(_reflections);
        Phonon.AmbisonicsDecodeEffectReset(_decode);
        Clear();
    }

    /// <inheritdoc/>
    public override void Process(ReadOnlySpan<float> mono, Span<float> stereo, Quaternion listener)
    {
        var left = _input + (1 + Channels) * Frames;
        var right = left + Frames;
        var volume = Volume;
        for (var i = 0; i < mono.Length; i++)
        {
            stereo[2 * i] = left[_at] * volume;
            stereo[2 * i + 1] = right[_at] * volume;
            _input[_at] = mono[i];
            if (++_at < Frames)
                continue;
            _at = 0;
            Apply(left, right, listener);
        }
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        Release(ref _decode, &Phonon.AmbisonicsDecodeEffectRelease);
        Release(ref _reflections, &Phonon.ReflectionEffectRelease);
        Release(ref _source, &Phonon.SourceRelease);
        Release(ref _simulator, &Phonon.SimulatorRelease);
        Release(ref _scene, &Phonon.SceneRelease);
        Release(ref _hrtf, &Phonon.HrtfRelease);
        Release(ref _context, &Phonon.ContextRelease);
        NativeMemory.AlignedFree(_input);
        _input = null;
        base.Dispose(disposing);
    }

    private static void Release(ref nint handle, delegate*<nint*, void> release)
    {
        var held = handle;
        handle = 0;
        if (held != 0)
            release(&held);
    }

    private void Apply(float* left, float* right, Quaternion listener)
    {
        var response = Volatile.Read(ref _response);
        if (response == 0)
        {
            new Span<float>(left, 2 * Frames).Clear();
            return;
        }

        var input = _input;
        var channels = stackalloc float*[Channels];
        for (var i = 0; i < Channels; i++)
            channels[i] = _input + (1 + i) * Frames;
        var sides = stackalloc float*[2] { left, right };
        var from = new Phonon.AudioBuffer { Channels = 1, Samples = Frames, Data = &input };
        var around = new Phonon.AudioBuffer { Channels = Channels, Samples = Frames, Data = channels };
        var to = new Phonon.AudioBuffer { Channels = 2, Samples = Frames, Data = sides };
        var reflections = new Phonon.ReflectionEffectParams { Response = response, Channels = Channels, Samples = _samples };
        _ = Phonon.ReflectionEffectApply(_reflections, &reflections, &from, &around, 0);
        var decode = new Phonon.AmbisonicsDecodeEffectParams
        {
            Order = Order,
            Hrtf = _hrtf,
            Listener = new Phonon.Space
            {
                Right = Vector3.Transform(Vector3.UnitX, listener),
                Up = Vector3.Transform(Vector3.UnitY, listener),
                Ahead = Vector3.Transform(-Vector3.UnitZ, listener),
            },
            Binaural = _hrtf != 0 ? 1 : 0,
        };
        _ = Phonon.AmbisonicsDecodeEffectApply(_decode, &decode, &around, &to);
    }

    private void Clear()
    {
        new Span<float>(_input, (1 + Channels + 2) * Frames).Clear();
        _at = 0;
    }
}
