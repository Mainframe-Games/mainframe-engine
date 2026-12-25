using System.Runtime.InteropServices;

namespace MainframeEngine.SteamAudio;

/// <summary>What is used of Steam Audio's C API (phonon.h 4.8.1).</summary>
internal static unsafe partial class Phonon
{
    private const string Library = "phonon";

    public const uint Version = 4 << 16 | 8 << 8 | 1;
    public const int SimdNeon = 0; // the same number as SSE2
    public const int SimdAvx2 = 3;

    [LibraryImport(Library, EntryPoint = "iplContextCreate")]
    public static partial int ContextCreate(ContextSettings* settings, nint* context);

    [LibraryImport(Library, EntryPoint = "iplContextRelease")]
    public static partial void ContextRelease(nint* context);

    [LibraryImport(Library, EntryPoint = "iplHRTFCreate")]
    public static partial int HrtfCreate(nint context, AudioSettings* audio, HrtfSettings* settings, nint* hrtf);

    [LibraryImport(Library, EntryPoint = "iplHRTFRelease")]
    public static partial void HrtfRelease(nint* hrtf);

    [LibraryImport(Library, EntryPoint = "iplBinauralEffectCreate")]
    public static partial int BinauralEffectCreate(nint context, AudioSettings* audio, nint* hrtf, nint* effect); // its settings are the HRTF alone

    [LibraryImport(Library, EntryPoint = "iplBinauralEffectRelease")]
    public static partial void BinauralEffectRelease(nint* effect);

    [LibraryImport(Library, EntryPoint = "iplBinauralEffectReset")]
    public static partial void BinauralEffectReset(nint effect);

    [LibraryImport(Library, EntryPoint = "iplBinauralEffectApply")]
    public static partial int BinauralEffectApply(nint effect, BinauralEffectParams* parameters, AudioBuffer* input, AudioBuffer* output);

    [StructLayout(LayoutKind.Sequential)]
    public struct ContextSettings
    {
        public uint Version;
        public nint Log;
        public nint Allocate;
        public nint Free;
        public int Simd;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioSettings
    {
        public int SampleRate;
        public int FrameSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HrtfSettings
    {
        public int Type; // 0: the one in the library
        public nint SofaFileName;
        public nint SofaData;
        public int SofaDataSize;
        public float Volume;
        public int Normalization;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BinauralEffectParams
    {
        public System.Numerics.Vector3 Direction;
        public int Interpolation; // 0: the nearest measurement, 1: between them
        public float SpatialBlend;
        public nint Hrtf;
        public nint PeakDelays;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBuffer
    {
        public int Channels;
        public int Samples;
        public float** Data;
    }
}
