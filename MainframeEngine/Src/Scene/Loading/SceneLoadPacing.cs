namespace MainframeEngine;

/// <summary>
/// While a scene load warms up (<see cref="SceneLoadStage.WarmingUp"/>), the renderer spreads the creation of GPU resources
/// for what it sees the first time over several frames (<see cref="MeshRenderer"/>: a per-frame time budget), so no single
/// frame of a large scene's first frames stalls the main loop for seconds; the load waits until a frame created everything.
/// Main thread only.
/// </summary>
internal static class SceneLoadPacing
{
    private static int s_warming, s_streaming;

    /// <summary>A load is warming up, or cells of a streamed world come in: the renderer paces its creations.</summary>
    public static bool IsActive => IsLoading || s_streaming > 0;

    /// <summary>A load is warming up, so nobody plays: a frame may take long, and what is made now is not made in one that somebody sees.</summary>
    public static bool IsLoading => s_warming > 0;

    /// <summary>Meshes whose GPU resources the last prepared frame left for later (0 when it created everything it met).</summary>
    public static int DeferredLastFrame { get; private set; }

    internal static void Begin() => s_warming++;

    internal static void End()
    {
        s_warming = Math.Max(0, s_warming - 1);
        ForgetDeferred();
    }

    /// <summary>Cells of a streamed world come in while the game goes on.</summary>
    internal static void BeginStreaming() => s_streaming++;

    internal static void EndStreaming()
    {
        s_streaming = Math.Max(0, s_streaming - 1);
        ForgetDeferred();
    }

    private static void ForgetDeferred()
    {
        if (!IsActive)
            DeferredLastFrame = 0;
    }

    /// <summary>The renderer's count for the frame it finished preparing.</summary>
    internal static void ReportDeferred(int count) => DeferredLastFrame = count;
}
