using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine.SteamAudio;

/// <summary>What is used of Steam Audio's C API (phonon.h 4.8.1).</summary>
internal static unsafe partial class Phonon
{
    private const string Library = "phonon";

    public const uint Version = 4 << 16 | 8 << 8 | 1;
    public const int Reflections = 2; // of what is simulated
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

    [LibraryImport(Library, EntryPoint = "iplSceneCreate")]
    public static partial int SceneCreate(nint context, SceneSettings* settings, nint* scene);

    [LibraryImport(Library, EntryPoint = "iplSceneRelease")]
    public static partial void SceneRelease(nint* scene);

    [LibraryImport(Library, EntryPoint = "iplSceneCommit")]
    public static partial void SceneCommit(nint scene);

    [LibraryImport(Library, EntryPoint = "iplStaticMeshCreate")]
    public static partial int StaticMeshCreate(nint scene, StaticMeshSettings* settings, nint* mesh);

    [LibraryImport(Library, EntryPoint = "iplStaticMeshRelease")]
    public static partial void StaticMeshRelease(nint* mesh);

    [LibraryImport(Library, EntryPoint = "iplStaticMeshAdd")]
    public static partial void StaticMeshAdd(nint mesh, nint scene);

    [LibraryImport(Library, EntryPoint = "iplSimulatorCreate")]
    public static partial int SimulatorCreate(nint context, SimulationSettings* settings, nint* simulator);

    [LibraryImport(Library, EntryPoint = "iplSimulatorRelease")]
    public static partial void SimulatorRelease(nint* simulator);

    [LibraryImport(Library, EntryPoint = "iplSimulatorSetScene")]
    public static partial void SimulatorSetScene(nint simulator, nint scene);

    [LibraryImport(Library, EntryPoint = "iplSimulatorCommit")]
    public static partial void SimulatorCommit(nint simulator);

    [LibraryImport(Library, EntryPoint = "iplSimulatorSetSharedInputs")]
    public static partial void SimulatorSetSharedInputs(nint simulator, int flags, SimulationSharedInputs* inputs);

    [LibraryImport(Library, EntryPoint = "iplSimulatorRunReflections")]
    public static partial void SimulatorRunReflections(nint simulator);

    [LibraryImport(Library, EntryPoint = "iplSourceCreate")]
    public static partial int SourceCreate(nint simulator, int* flags, nint* source);

    [LibraryImport(Library, EntryPoint = "iplSourceRelease")]
    public static partial void SourceRelease(nint* source);

    [LibraryImport(Library, EntryPoint = "iplSourceAdd")]
    public static partial void SourceAdd(nint source, nint simulator);

    [LibraryImport(Library, EntryPoint = "iplSourceSetInputs")]
    public static partial void SourceSetInputs(nint source, int flags, SimulationInputs* inputs);

    [LibraryImport(Library, EntryPoint = "iplSourceGetOutputs")]
    public static partial void SourceGetOutputs(nint source, int flags, SimulationOutputs* outputs);

    [LibraryImport(Library, EntryPoint = "iplReflectionEffectCreate")]
    public static partial int ReflectionEffectCreate(nint context, AudioSettings* audio, ReflectionEffectSettings* settings, nint* effect);

    [LibraryImport(Library, EntryPoint = "iplReflectionEffectRelease")]
    public static partial void ReflectionEffectRelease(nint* effect);

    [LibraryImport(Library, EntryPoint = "iplReflectionEffectReset")]
    public static partial void ReflectionEffectReset(nint effect);

    [LibraryImport(Library, EntryPoint = "iplReflectionEffectApply")]
    public static partial int ReflectionEffectApply(nint effect, ReflectionEffectParams* parameters, AudioBuffer* input, AudioBuffer* output, nint mixer);

    [LibraryImport(Library, EntryPoint = "iplAmbisonicsDecodeEffectCreate")]
    public static partial int AmbisonicsDecodeEffectCreate(nint context, AudioSettings* audio, AmbisonicsDecodeEffectSettings* settings, nint* effect);

    [LibraryImport(Library, EntryPoint = "iplAmbisonicsDecodeEffectRelease")]
    public static partial void AmbisonicsDecodeEffectRelease(nint* effect);

    [LibraryImport(Library, EntryPoint = "iplAmbisonicsDecodeEffectReset")]
    public static partial void AmbisonicsDecodeEffectReset(nint effect);

    [LibraryImport(Library, EntryPoint = "iplAmbisonicsDecodeEffectApply")]
    public static partial int AmbisonicsDecodeEffectApply(nint effect, AmbisonicsDecodeEffectParams* parameters, AudioBuffer* input, AudioBuffer* output);

    /// <summary>Loads the library and starts it.</summary>
    /// <exception cref="InvalidOperationException">It is not there for this platform, or does not start.</exception>
    public static nint Start()
    {
        var settings = new ContextSettings
        {
            Version = Version,
            Simd = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? SimdNeon : SimdAvx2, // the most it may use
        };
        nint context;
        try
        {
            Check(ContextCreate(&settings, &context), "start");
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            throw new InvalidOperationException($"Steam Audio's library is not there for {RuntimeInformation.RuntimeIdentifier}: {e.Message}", e);
        }

        return context;
    }

    /// <summary>Throws when a function returned an error.</summary>
    public static void Check(int error, string what)
    {
        if (error != 0)
            throw new InvalidOperationException($"Steam Audio could not {what} (error {error}).");
    }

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
        public Vector3 Direction;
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

    /// <summary>Axes and a place.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Space
    {
        public Vector3 Right;
        public Vector3 Up;
        public Vector3 Ahead;
        public Vector3 Origin;

        public static Space At(Vector3 origin) => new() { Right = Vector3.UnitX, Up = Vector3.UnitY, Ahead = -Vector3.UnitZ, Origin = origin };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SceneSettings
    {
        public int Type; // 0: its own ray tracer
        public nint ClosestHit;
        public nint AnyHit;
        public nint ClosestHits;
        public nint AnyHits;
        public nint UserData;
        public nint Embree;
        public nint RadeonRays;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Material
    {
        public Vector3 Absorption; // low, middle and high
        public float Scattering;
        public Vector3 Transmission;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct StaticMeshSettings
    {
        public int Vertices;
        public int Triangles;
        public int Materials;
        public Vector3* VertexData;
        public int* TriangleData;
        public int* MaterialIndices;
        public Material* MaterialData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimulationSettings
    {
        public int Flags;
        public int SceneType;
        public int ReflectionType;
        public int MaxOcclusionSamples;
        public int MaxRays;
        public int DiffuseSamples;
        public float MaxDuration;
        public int MaxOrder;
        public int MaxSources;
        public int Threads;
        public int RayBatchSize;
        public int VisibilitySamples;
        public int SampleRate;
        public int FrameSize;
        public nint OpenCl;
        public nint RadeonRays;
        public nint TrueAudio;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimulationSharedInputs
    {
        public Space Listener;
        public int Rays;
        public int Bounces;
        public float Duration;
        public int Order;
        public float IrradianceMinDistance;
        public nint PathCallback;
        public nint PathUserData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DistanceModel
    {
        public int Type;
        public float MinDistance;
        public nint Callback;
        public nint UserData;
        public int Dirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AirModel
    {
        public int Type;
        public Vector3 Coefficients;
        public nint Callback;
        public nint UserData;
        public int Dirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Directivity
    {
        public float DipoleWeight;
        public float DipolePower;
        public nint Callback;
        public nint UserData;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimulationInputs
    {
        public int Flags;
        public int DirectFlags;
        public Space Source;
        public DistanceModel Distance;
        public AirModel Air;
        public Directivity Directivity;
        public int OcclusionType;
        public float OcclusionRadius;
        public int OcclusionSamples;
        public Vector3 ReverbScale;
        public float HybridTransitionTime;
        public float HybridOverlap;
        public int Baked;
        public int BakedType;
        public int BakedVariation;
        public Vector4 BakedInfluence;
        public nint PathProbes;
        public float VisibilityRadius;
        public float VisibilityThreshold;
        public float VisibilityRange;
        public int PathOrder;
        public int ValidatePaths;
        public int FindAlternatePaths;
        public int TransmissionRays;
        public nint DeviationModel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DirectEffectParams
    {
        public int Flags;
        public int TransmissionType;
        public float DistanceAttenuation;
        public Vector3 AirAbsorption;
        public float Directivity;
        public float Occlusion;
        public Vector3 Transmission;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ReflectionEffectSettings
    {
        public int Type; // 0: convolution
        public int Samples;
        public int Channels;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ReflectionEffectParams
    {
        public int Type;
        public nint Response;
        public Vector3 ReverbTimes;
        public Vector3 Equalizer;
        public int Delay;
        public int Channels;
        public int Samples;
        public nint TrueAudio;
        public int TrueAudioSlot;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PathEffectParams
    {
        public Vector3 Equalizer;
        public float* Coefficients;
        public int Order;
        public int Binaural;
        public nint Hrtf;
        public Space Listener;
        public int NormalizeEqualizer;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SimulationOutputs
    {
        public DirectEffectParams Direct;
        public ReflectionEffectParams Reflections;
        public PathEffectParams Paths;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SpeakerLayout
    {
        public int Type; // 1: stereo
        public int Speakers;
        public Vector3* Directions;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AmbisonicsDecodeEffectSettings
    {
        public SpeakerLayout Layout;
        public nint Hrtf;
        public int MaxOrder;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AmbisonicsDecodeEffectParams
    {
        public int Order;
        public nint Hrtf;
        public Space Listener;
        public int Binaural;
    }
}
