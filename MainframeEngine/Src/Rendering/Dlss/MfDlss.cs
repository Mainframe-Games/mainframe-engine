using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The C functions of <c>mfdlss</c> (<c>Tools/MainframeEngine.Cli/Dlss/mfdlss.h</c>), found by name in the library that
/// <c>mfe add dlss</c> compiled. Every result is NGX's: 1 is success.
/// </summary>
internal sealed unsafe class MfDlss
{
    /// <summary><c>MFDLSS_ABI</c>: raised with every change of the functions or structs below.</summary>
    public const int Abi = 1;

    public const uint Success = 1;

    public readonly delegate* unmanaged[Cdecl]<App*, byte**, uint, uint*, uint> InstanceExtensions;
    public readonly delegate* unmanaged[Cdecl]<App*, nint, nint, byte**, uint, uint*, uint> DeviceExtensions;
    public readonly delegate* unmanaged[Cdecl]<App*, nint, nint, uint*, uint> Support;
    public readonly delegate* unmanaged[Cdecl]<App*, nint, nint, nint, nint, nint, uint> Init;
    public readonly delegate* unmanaged[Cdecl]<uint, uint, int, uint*, uint> Optimal;
    public readonly delegate* unmanaged[Cdecl]<nint, nint, CreateDesc*, nint*, uint> Create;
    public readonly delegate* unmanaged[Cdecl]<nint, nint, EvaluateDesc*, uint> Evaluate;
    public readonly delegate* unmanaged[Cdecl]<nint, uint> Release;
    public readonly delegate* unmanaged[Cdecl]<nint, uint> Shutdown;

    private MfDlss(nint library)
    {
        InstanceExtensions = (delegate* unmanaged[Cdecl]<App*, byte**, uint, uint*, uint>)Export("instance_extensions");
        DeviceExtensions = (delegate* unmanaged[Cdecl]<App*, nint, nint, byte**, uint, uint*, uint>)Export("device_extensions");
        Support = (delegate* unmanaged[Cdecl]<App*, nint, nint, uint*, uint>)Export("support");
        Init = (delegate* unmanaged[Cdecl]<App*, nint, nint, nint, nint, nint, uint>)Export("init");
        Optimal = (delegate* unmanaged[Cdecl]<uint, uint, int, uint*, uint>)Export("optimal");
        Create = (delegate* unmanaged[Cdecl]<nint, nint, CreateDesc*, nint*, uint>)Export("create");
        Evaluate = (delegate* unmanaged[Cdecl]<nint, nint, EvaluateDesc*, uint>)Export("evaluate");
        Release = (delegate* unmanaged[Cdecl]<nint, uint>)Export("release");
        Shutdown = (delegate* unmanaged[Cdecl]<nint, uint>)Export("shutdown");

        nint Export(string name) => NativeLibrary.GetExport(library, "mfdlss_" + name);
    }

    /// <summary>Loads the shim, or null with the reason. It stays loaded: NGX keeps threads and pointers of its own.</summary>
    public static MfDlss? TryLoad(string path, out string? reason)
    {
        reason = null;
        if (!NativeLibrary.TryLoad(path, out var library) || !NativeLibrary.TryGetExport(library, "mfdlss_abi", out var abi))
        {
            reason = $"{path} does not load, run mfe add dlss again";
            return null;
        }

        var version = ((delegate* unmanaged[Cdecl]<int>)abi)();
        if (version == Abi)
            return new MfDlss(library);
        reason = $"{path} is of another engine version (interface {version}, expected {Abi}), run mfe add dlss again";
        return null;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct App
    {
        public nint ProjectId, EngineVersion, DataPath, LibraryPath; // UTF-8
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct CreateDesc
    {
        public uint RenderWidth, RenderHeight, OutputWidth, OutputHeight;
        public int Quality;
        public uint Preset;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ImageDesc
    {
        public ulong Image, View;
        public Format Format;
        public ImageAspectFlags Aspect;
        public uint Width, Height;

        public static ImageDesc Of(GpuImage image) => new()
        {
            Image = image.Handle.Handle,
            View = image.View.Handle,
            Format = image.Format,
            Aspect = image.Aspect,
            Width = image.Width,
            Height = image.Height,
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EvaluateDesc
    {
        public ImageDesc Color, Depth, Motion, Output;
        public float JitterX, JitterY, MotionScaleX, MotionScaleY;
        public uint RenderWidth, RenderHeight;
        public float FrameMilliseconds;
        public int Reset;
    }
}
