using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.SteamAudio;

/// <summary>One voice of a <see cref="SteamAudioSpatializer"/>. Steam Audio takes blocks of one size and the device any, so what is heard is one block late (2.7 ms).</summary>
internal sealed unsafe class BinauralVoice : AudioSpatialVoice
{
    /// <summary>In one block.</summary>
    public const int Frames = 128;

    private readonly nint _hrtf;
    private readonly int _interpolation;
    private readonly float* _input; // then left and right
    private nint _effect;
    private int _at;

    public BinauralVoice(nint effect, nint hrtf, bool interpolate)
    {
        (_effect, _hrtf, _interpolation) = (effect, hrtf, interpolate ? 1 : 0);
        _input = (float*)NativeMemory.AlignedAlloc(3 * Frames * sizeof(float), 64);
        Clear();
    }

    public override void Start()
    {
        Phonon.BinauralEffectReset(_effect);
        Clear();
    }

    public override void Process(ReadOnlySpan<float> mono, Span<float> stereo, Vector3 direction, float amount)
    {
        var left = _input + Frames;
        var right = _input + 2 * Frames;
        for (var i = 0; i < mono.Length; i++)
        {
            stereo[2 * i] = left[_at];
            stereo[2 * i + 1] = right[_at];
            _input[_at] = mono[i];
            if (++_at < Frames)
                continue;
            _at = 0;
            Apply(left, right, direction, amount);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (_effect != 0)
        {
            var effect = _effect;
            _effect = 0;
            Phonon.BinauralEffectRelease(&effect);
            NativeMemory.AlignedFree(_input);
        }

        base.Dispose(disposing);
    }

    private void Apply(float* left, float* right, Vector3 direction, float amount)
    {
        var parameters = new Phonon.BinauralEffectParams { Direction = direction, Interpolation = _interpolation, SpatialBlend = amount, Hrtf = _hrtf };
        var input = _input;
        var sides = stackalloc float*[2] { left, right };
        var from = new Phonon.AudioBuffer { Channels = 1, Samples = Frames, Data = &input };
        var to = new Phonon.AudioBuffer { Channels = 2, Samples = Frames, Data = sides };
        _ = Phonon.BinauralEffectApply(_effect, &parameters, &from, &to);
    }

    private void Clear()
    {
        new Span<float>(_input, 3 * Frames).Clear();
        _at = 0;
    }
}
