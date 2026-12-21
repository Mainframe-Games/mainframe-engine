namespace MainframeEngine.Tests;

/// <summary>Measures how much a steady-state window allocates on the calling thread, for the 0-byte gates.</summary>
/// <remarks>
/// When many other test threads run in the same process, a window occasionally reports a few kilobytes (always less
/// than one 8 KB allocation quantum) although the code under test allocates nothing: instrumenting the networking gates
/// placed the bytes in code that cannot allocate (loop bookkeeping between two rounds), the same test never shows it
/// when run alone, and forcing collections from another thread does not reproduce it. A real steady-state allocation
/// repeats in every window, so the gate runs up to <see cref="MaxWindows"/> windows and keeps the smallest result.
/// The limit stays 0 bytes: a byte threshold wide enough for that noise would also pass a real leak of a few bytes a
/// frame. Every 0-byte gate measures through this class (<see cref="AllocationGateTests"/> fails a test that reads the
/// counters itself): the gates that still failed in CI in 2026-12 were the ones that measured a single window.
/// </remarks>
internal static class AllocationGate
{
    /// <summary>Most windows run before the smallest allocation is reported.</summary>
    public const int MaxWindows = 3;

    /// <summary>
    /// Runs <paramref name="window"/> until it allocates nothing on this thread, at most <see cref="MaxWindows"/> times,
    /// and returns the fewest bytes one run allocated (0 on success). Two running totals can be read around each window.
    /// </summary>
    /// <param name="window">The steady-state work.</param>
    /// <param name="elsewhere">Bytes allocated on other threads that count too (a scheduler's job workers).</param>
    /// <param name="excluded">Bytes in this thread's count that are not the engine's (a library's own step).</param>
    public static long SmallestWindow(Action window, Func<long>? elsewhere = null, Func<long>? excluded = null)
    {
        ArgumentNullException.ThrowIfNull(window);
        var smallest = long.MaxValue;
        for (var attempt = 0; attempt < MaxWindows && smallest != 0; attempt++)
        {
            var before = Counted(elsewhere, excluded);
            window();
            smallest = Math.Min(smallest, Counted(elsewhere, excluded) - before);
        }

        return smallest;
    }

    /// <summary>
    /// For an event that happens once (a thread's first blocking wait): runs <paramref name="scenario"/>, which sets the
    /// event up afresh and returns the bytes it measured around it, until one run reports 0, at most
    /// <see cref="MaxWindows"/> times, and returns the smallest.
    /// </summary>
    public static long SmallestScenario(Func<long> scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var smallest = long.MaxValue;
        for (var attempt = 0; attempt < MaxWindows && smallest != 0; attempt++)
            smallest = Math.Min(smallest, scenario());
        return smallest;
    }

    private static long Counted(Func<long>? elsewhere, Func<long>? excluded) =>
        GC.GetAllocatedBytesForCurrentThread() + (elsewhere?.Invoke() ?? 0) - (excluded?.Invoke() ?? 0);
}
