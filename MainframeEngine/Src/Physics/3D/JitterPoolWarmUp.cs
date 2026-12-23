using System.Runtime.CompilerServices;
using JitterPool = Jitter2.Parallelization.ThreadPool;

namespace MainframeEngine;

/// <summary>
/// Blocks once, at the first multi-threaded step that finds them, on every lock of Jitter2's worker pool that the stepping
/// thread enters.
/// </summary>
/// <remarks>
/// A lock's first blocked entry allocates its wait event (120 B for a <see cref="Lock"/>, 160 B for a monitor) on the
/// thread that blocks. The pool pauses its workers after each step and resumes them at the next
/// (<c>ManualResetEventSlim.Set</c>, which takes the event's lock while workers wait on it). The stepping thread finds
/// that lock held only when a step follows another at once and a worker is still going to sleep, which is a slow frame
/// with several fixed steps: the first such frame showed 120 B in <c>PhysicsServer3D.FixedStep</c> (the render gates'
/// flake on the forest fly-through, whose only bodies are static). The job system warms its own lock the same way
/// (<c>JobScheduler.HoldUntilBlocked</c>).
/// <para>The fields are private to Jitter2 (pinned exactly) and to the runtime, so they are reached with
/// <see cref="UnsafeAccessorAttribute"/>, which trimming and NativeAOT keep; a field that is gone leaves that lock
/// cold, and <c>JitterPoolWarmUpTests</c> fails.</para>
/// <para>The event's lock exists only once a worker has waited on it. The first step waits up to a second for that (a
/// scene is loading); when no worker has slept by then, every later step looks again without waiting, until the lock is
/// there.</para>
/// </remarks>
internal static class JitterPoolWarmUp
{
    /// <summary>The first attempt is due: it warms the monitors and waits for the pool's workers to sleep.</summary>
    internal const int First = 0;

    /// <summary>The event's lock was not there yet: later steps look again, without waiting.</summary>
    internal const int Retrying = 1;

    /// <summary>Warmed, or there is nothing to warm.</summary>
    internal const int Done = 2;

    private const int FirstWaitMs = 1000;

    private static int s_state;
    private static int s_busy;

    /// <summary>Whether the pool's locks were found and warmed (false before the first multi-threaded step).</summary>
    internal static bool Warmed { get; private set; }

    /// <summary>Warms the pool's locks until that succeeded; later calls cost one read.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Once()
    {
        if (Volatile.Read(ref s_state) != Done)
            Attempt();
    }

    private static void Attempt()
    {
        if (Interlocked.Exchange(ref s_busy, 1) != 0)
            return; // another space's step is at it

        try
        {
            var pool = JitterPool.Instance;
            if (pool.ThreadCount < 2)
            {
                Volatile.Write(ref s_state, Done); // no workers: nothing else ever holds these locks
                return;
            }

            pool.PauseWorkers(); // the workers wait on the event, which creates its lock; the step resumes them
            if (s_state == First)
            {
                Monitor(ParkLock(pool));
                Monitor(PauseLock(pool));
            }

            if (Event(ref s_state, PoolEvent(pool), FirstWaitMs))
            {
                Warmed = true;
                Log.Debug("Physics 3D: Jitter2's pool locks are warmed.");
            }
        }
        catch (MissingFieldException)
        {
            Volatile.Write(ref s_state, Done); // another Jitter2 or runtime: the locks stay cold (JitterPoolWarmUpTests says so)
        }
        finally
        {
            Volatile.Write(ref s_busy, 0);
        }
    }

    /// <summary>
    /// One attempt on <paramref name="gate"/>: the first waits up to <paramref name="firstWaitMs"/> for a thread to wait
    /// on it, a retry does not wait. True when this attempt warmed it (<paramref name="state"/> is then
    /// <see cref="Done"/>, otherwise <see cref="Retrying"/>).
    /// </summary>
    internal static bool Event(ref int state, ManualResetEventSlim gate, int firstWaitMs)
    {
        var warmed = Event(gate, state == First ? firstWaitMs : 0);
        Volatile.Write(ref state, warmed ? Done : Retrying);
        return warmed;
    }

    /// <summary>
    /// Warms the lock <paramref name="gate"/>'s <c>Set</c> takes while threads wait on it. False when no thread started
    /// to wait on it within <paramref name="waitMs"/>, so the lock does not exist yet.
    /// </summary>
    internal static bool Event(ManualResetEventSlim gate, int waitMs = FirstWaitMs)
    {
        var deadline = Environment.TickCount64 + waitMs;
        while (EventLock(gate) is null)
        {
            if (Environment.TickCount64 >= deadline)
                return false;
            Thread.Sleep(1);
        }

        var inner = EventLock(gate)!;
        var blocked = new Thread(() =>
        {
            lock (inner)
            {
            }
        });
        lock (inner)
            HoldUntilBlocked(blocked);
        blocked.Join();
        return true;
    }

    /// <summary>Warms a monitor lock.</summary>
    internal static void Monitor(object gate)
    {
        var blocked = new Thread(() =>
        {
            lock (gate)
            {
            }
        });
        lock (gate)
            HoldUntilBlocked(blocked);
        blocked.Join();
    }

    // The caller holds the lock until the new thread blocks on it: the lock's wait event exists from then on.
    private static void HoldUntilBlocked(Thread thread)
    {
        thread.IsBackground = true;
        thread.Start();
        var deadline = Environment.TickCount64 + 1000;
        for (var seen = 0; seen < 2 && Environment.TickCount64 < deadline;)
        {
            Thread.Sleep(1);
            seen = (thread.ThreadState & ThreadState.WaitSleepJoin) != 0 ? seen + 1 : 0;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "mainResetEvent")]
    private static extern ref ManualResetEventSlim PoolEvent(JitterPool pool);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "parkLock")]
    private static extern ref object ParkLock(JitterPool pool);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "pauseWorkersLock")]
    private static extern ref object PauseLock(JitterPool pool);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_lock")]
    private static extern ref Lock? EventLock(ManualResetEventSlim gate);
}
