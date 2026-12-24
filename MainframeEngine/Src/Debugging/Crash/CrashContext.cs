using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// What a crash report knows beyond the exception: the system an exception left (recorded by an exception filter of the
/// schedules before the stack unwinds), and providers read only at crash time (scene, frames, the GPU, the
/// settings snapshot). Nothing here runs per frame.
/// </summary>
public static class CrashContext
{
    // The names of systems, as text: the game's types may be unloaded by the time the report is written. Weak on the exception:
    // one that was caught after all keeps nothing alive.
    private static readonly ConditionalWeakTable<Exception, SystemNote> Notes = new();

    /// <summary>The system an exception left.</summary>
    internal sealed record SystemNote(string System, string Schedule);

    /// <summary>
    /// Records that <paramref name="exception"/> left <paramref name="system"/>. Always returns false, so as an exception filter
    /// (<c>catch (Exception e) when (CrashContext.NoteSystem(system, e))</c>) it never catches: the exception propagates
    /// unchanged, and the note is taken before the stack unwinds. Costs nothing while no exception leaves a system.
    /// </summary>
    internal static bool NoteSystem(EcsSystem system, Exception exception)
    {
        try
        {
            Notes.TryAdd(exception, new SystemNote(system.Name, system.Schedule.ToString()));
        }
        catch (Exception)
        {
            // Out of memory while noting: the report goes without the system.
        }

        return false;
    }

    /// <summary>The system noted for <paramref name="exception"/> or one of its inner exceptions, or null.</summary>
    internal static SystemNote? SystemOf(Exception exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (Notes.TryGetValue(e, out var note))
                return note;
            if (e is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions)
                    if (Notes.TryGetValue(inner, out var innerNote))
                        return innerNote;
        }

        return null;
    }

    /// <summary>The GPU of the running renderer (set when the renderer starts; null headless).</summary>
    public static GpuInfo? Gpu
    {
        get;
        set
        {
            field = value;
            if (value is not null)
                CrashReporter.OnGpuKnown(value);
        }
    }

    /// <summary>The current scene's path (<see cref="GameHost"/> sets it; read only at crash time).</summary>
    public static Func<string?>? Scene { get; set; }

    /// <summary>Frames rendered so far (read only at crash time).</summary>
    public static Func<long>? RenderedFrames { get; set; }

    /// <summary>Scene-tree process frames so far (read only at crash time).</summary>
    public static Func<long>? ProcessFrames { get; set; }

    /// <summary>The bundle's <c>settings.json</c>: the effective project settings and live render state (read only at crash time).</summary>
    public static Func<byte[]?>? Settings { get; set; }

    /// <summary>The renderer's report on a lost device: breadcrumbs and fault info (set by the Vulkan renderer).</summary>
    internal static Func<CrashGpuLoss?>? DeviceLoss { get; set; }

    internal static void Reset()
    {
        Notes.Clear();
        Scene = null;
        RenderedFrames = null;
        ProcessFrames = null;
        Settings = null;
        DeviceLoss = null;
    }
}
