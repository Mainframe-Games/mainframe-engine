using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// NVIDIA DLSS Super Resolution, and DLAA at a render scale of 1 (docs/rendering/post-processing.md#dlss), through NVIDIA's
/// NGX library and <see cref="MfDlss"/>. It asks the driver at start whether the card can run it, and starts NGX (a quarter
/// of a second) only when a game first turns DLSS on.
/// </summary>
internal sealed unsafe class DlssUpscaler : TemporalUpscaler
{
    // NVSDK_NGX_DLSS_Feature_Flags: linear HDR colour, motion at the render size, reversed depth. Not AutoExposure (1 << 6):
    // in a dark frame it makes thin bright lines dimmer (taa-edges-drift at 0.75: 23.9 dB with it, 35.3 dB without).
    private const int Flags = 1 << 0 | 1 << 1 | 1 << 3;

    /// <summary>
    /// NVSDK_NGX_DLSS_Hint_Render_Preset_K at every scale. On an RTX 3070 Ti it takes 1.8 ms at 1440p, and the newer networks
    /// up to five times that for at most 1.4 dB (docs/proposals/dlss.md#what-the-spike-showed).
    /// </summary>
    private const uint Preset = 11;

    // NVSDK_NGX_PerfQuality_Value: quality, balanced, performance, ultra performance, DLAA.
    private static ReadOnlySpan<int> Qualities => [2, 1, 0, 3, 5];

    private readonly MfDlss _ngx;
    private MfDlss.App _app; // its strings live as long as the process, as NGX keeps them
    private Instance _instance;
    private PhysicalDevice _gpu;
    private Device _device;
    private bool _started;
    private nint _feature;
    private bool _failed; // for this size: tried again after a resize

    private DlssUpscaler(MfDlss ngx, string folder, string game)
    {
        _ngx = ngx;
        var data = Path.Combine(Path.GetDirectoryName(DlssFiles.UserFolder)!, "ngx");
        Directory.CreateDirectory(data); // disk-io: NGX writes there itself
        _app = new MfDlss.App
        {
            ProjectId = Marshal.StringToCoTaskMemUTF8(ProjectId(game)),
            EngineVersion = Marshal.StringToCoTaskMemUTF8(EngineInfo.Version),
            DataPath = Marshal.StringToCoTaskMemUTF8(data),
            LibraryPath = Marshal.StringToCoTaskMemUTF8(folder),
        };
    }

    public override string Name => "DLSS " + DlssFiles.Version;

    /// <summary>DLSS when its files are on this machine, or null with the reason.</summary>
    public static DlssUpscaler? TryCreate(string game, out string? reason)
    {
        if (!DlssFiles.IsPlatformSupported)
        {
            reason = "it runs on Linux only so far";
            return null;
        }

        if (DlssFiles.Find() is not { } folder)
        {
            reason = "NVIDIA's files are not on this machine (mfe add dlss)";
            return null;
        }

        try
        {
            return MfDlss.TryLoad(Path.Combine(folder, DlssFiles.Shim), out reason) is { } ngx ? new DlssUpscaler(ngx, folder, game) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            reason = e.Message;
            return null;
        }
    }

    /// <summary>The GUID by which NVIDIA's driver tells games apart: always the same for a name.</summary>
    internal static string ProjectId(string game) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("MainframeEngine/" + game)).AsSpan(0, 16)).ToString();

    public override void AddInstanceExtensions(ICollection<string> extensions)
    {
        var names = stackalloc byte*[16];
        uint count;
        fixed (MfDlss.App* app = &_app)
            _ngx.InstanceExtensions(app, names, 16, &count);
        Add(extensions, names, Math.Min(count, 16));
    }

    public override void AddDeviceExtensions(ICollection<string> extensions)
    {
        var names = stackalloc byte*[16];
        uint count;
        fixed (MfDlss.App* app = &_app)
            _ngx.DeviceExtensions(app, _instance.Handle, _gpu.Handle, names, 16, &count);
        Add(extensions, names, Math.Min(count, 16));
    }

    private static void Add(ICollection<string> extensions, byte** names, uint count)
    {
        for (var i = 0; i < count; i++)
            extensions.Add(Marshal.PtrToStringUTF8((nint)names[i])!);
    }

    public override bool IsSupported(Instance instance, PhysicalDevice device, out string? reason)
    {
        _instance = instance;
        _gpu = device;
        uint support;
        uint result;
        fixed (MfDlss.App* app = &_app)
            result = _ngx.Support(app, instance.Handle, device.Handle, &support);
        // NVSDK_NGX_Feature_Support_Result: bits.
        reason = result != MfDlss.Success ? $"it needs an NVIDIA RTX card and its driver (NGX says 0x{result:X8})"
            : (support & 2) != 0 ? "the NVIDIA driver is too old for it"
            : (support & 4) != 0 ? "it needs an NVIDIA RTX card"
            : support != 0 ? $"NVIDIA's library refuses to run (0x{support:X})"
            : null;
        return reason is null;
    }

    public override bool TryInitialize(IVulkanContext context, out string? reason)
    {
        _device = context.Device;
        var gipa = context.Vk.Context.GetProcAddress("vkGetInstanceProcAddr");
        var gdpa = (nint)context.Vk.GetInstanceProcAddr(_instance, "vkGetDeviceProcAddr").Handle;
        uint result;
        fixed (MfDlss.App* app = &_app)
            result = _ngx.Init(app, _instance.Handle, _gpu.Handle, _device.Handle, gipa, gdpa);
        _started = result == MfDlss.Success;
        reason = _started ? null : $"NGX did not start (0x{result:X8})";
        return _started;
    }

    public override void Resize()
    {
        if (_feature != 0)
            _ngx.Release(_feature);
        _feature = 0;
        _failed = false;
    }

    public override bool Record(in UpscalerFrame frame)
    {
        if (_feature == 0 && !CreateFeature(frame))
            return false;
        var desc = new MfDlss.EvaluateDesc
        {
            Color = MfDlss.ImageDesc.Of(frame.Color),
            Depth = MfDlss.ImageDesc.Of(frame.Depth),
            Motion = MfDlss.ImageDesc.Of(frame.Motion),
            Output = MfDlss.ImageDesc.Of(frame.Output),
            JitterX = frame.JitterPixels.X,
            JitterY = frame.JitterPixels.Y,
            MotionScaleX = frame.MotionScale.X,
            MotionScaleY = frame.MotionScale.Y,
            RenderWidth = frame.RenderExtent.Width,
            RenderHeight = frame.RenderExtent.Height,
            FrameMilliseconds = frame.DeltaTime * 1000f,
            Reset = frame.Reset ? 1 : 0,
        };
        var result = _ngx.Evaluate(_feature, frame.Commands.Handle, &desc);
        return result == MfDlss.Success || Failed("draw a frame", frame, result);
    }

    private bool CreateFeature(in UpscalerFrame frame)
    {
        if (_failed)
            return false;
        var desc = new MfDlss.CreateDesc
        {
            RenderWidth = frame.RenderExtent.Width,
            RenderHeight = frame.RenderExtent.Height,
            OutputWidth = frame.OutputExtent.Width,
            OutputHeight = frame.OutputExtent.Height,
            Quality = QualityFor(frame.RenderExtent, frame.OutputExtent),
            Preset = Preset,
            Flags = Flags,
        };
        nint feature;
        var result = _ngx.Create(_device.Handle, frame.Commands.Handle, &desc, &feature);
        _feature = result == MfDlss.Success ? feature : 0;
        return _feature != 0 || Failed("start", frame, result);
    }

    // The mode whose best render size is nearest, among those that take this one.
    private int QualityFor(Extent2D render, Extent2D output)
    {
        var sizes = stackalloc uint[6]; // best, smallest, largest
        var best = 0;
        var distance = long.MaxValue;
        foreach (var quality in Qualities)
        {
            if (_ngx.Optimal(output.Width, output.Height, quality, sizes) != MfDlss.Success || sizes[0] == 0)
                continue;
            var fits = render.Width >= sizes[2] && render.Height >= sizes[3] && render.Width <= sizes[4] && render.Height <= sizes[5];
            var away = Math.Abs((long)render.Width - sizes[0]) + (fits ? 0 : output.Width);
            if (away < distance)
                (best, distance) = (quality, away);
        }

        return best;
    }

    private bool Failed(string what, in UpscalerFrame frame, uint result)
    {
        if (!_failed)
            Log.Warning($"[Vulkan] DLSS cannot {what} for {frame.RenderExtent.Width}x{frame.RenderExtent.Height} -> {frame.OutputExtent.Width}x{frame.OutputExtent.Height} " +
                        $"(NGX says 0x{result:X8}); the image is upscaled bilinearly.");
        _failed = true;
        return false;
    }

    public override void Dispose()
    {
        Resize();
        if (_started)
            _ngx.Shutdown(_device.Handle);
        _started = false;
    }
}
