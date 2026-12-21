using System.Reflection;
using JitterPool = Jitter2.Parallelization.ThreadPool;

namespace MainframeEngine.Tests.Physics;

/// <summary>
/// The 3D step's first blocked lock entry (the render gates' 120 B in <c>PhysicsServer3D.FixedStep</c> on a slow frame):
/// Jitter2's pool resumes its workers with <c>ManualResetEventSlim.Set</c>, which takes the event's lock while workers
/// wait on it, and a lock's first blocked entry allocates its wait event. <see cref="JitterPoolWarmUp"/> blocks on it
/// once at the first multi-threaded step.
/// </summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class JitterPoolWarmUpTests
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public void AnEventsFirstBlockedSetAllocatesUntilItIsWarmed()
    {
        // Each scenario has an event of its own, so every run is that lock's first blocked entry. Cold, it allocates: the
        // bug. Should this start to fail, the runtime no longer allocates there and the warm-up can go.
        Assert.True(BlockedSet(warm: false) > 0, "a cold event's first blocked Set allocated nothing");
        Assert.Equal(0, AllocationGate.SmallestScenario(static () => BlockedSet(warm: true)));
    }

    [Fact]
    public void TheFirstMultiThreadedStepWarmsThePoolsLocks()
    {
        using var h = new PhysicsHarness3D(new PhysicsSettings3D { MultiThreaded = true });
        h.AddFloor();
        h.AddBox(new System.Numerics.Vector3(0, 2, 0));
        h.Run(2);
        var pool = JitterPool.Instance;
        if (pool.ThreadCount < 2)
            return; // one processor: no workers, so nothing else holds the pool's locks

        Assert.True(JitterPoolWarmUp.Warmed, "Jitter2's pool locks were not found: see JitterPoolWarmUp");

        // A worker still going to sleep holds the event's lock when the next step resumes the pool: the step blocks.
        var gate = EventLock((ManualResetEventSlim)typeof(JitterPool).GetField("mainResetEvent", Private)!.GetValue(pool)!);
        Assert.Equal(0, AllocationGate.SmallestScenario(() =>
        {
            using var held = new HeldLock(gate);
            var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: the step is made to block on the held lock
            h.Run(1);
            return GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: the same single event
        }));
    }

    [Fact]
    public void AnEventNoThreadWaitedOnYetIsWarmedByALaterAttempt()
    {
        // The pool's workers have not gone to sleep at the first step: the event has no lock yet.
        using var gate = new ManualResetEventSlim();
        var state = JitterPoolWarmUp.First;
        Assert.False(JitterPoolWarmUp.Event(ref state, gate, firstWaitMs: 20));
        Assert.Equal(JitterPoolWarmUp.Retrying, state);

        // A later step, still nobody: it looks once and does not wait, whatever the first attempt's wait is.
        var started = Environment.TickCount64;
        Assert.False(JitterPoolWarmUp.Event(ref state, gate, firstWaitMs: 60_000));
        Assert.True(Environment.TickCount64 - started < 5_000, "a retry waited for the lock");
        Assert.Equal(JitterPoolWarmUp.Retrying, state);

        // The workers sleep; the next step warms the lock, and a Set that blocks on it allocates nothing.
        var waiter = new Thread(() => gate.Wait()) { IsBackground = true };
        waiter.Start();
        var deadline = Environment.TickCount64 + (long)Timeout.TotalMilliseconds;
        while (EventLockOrNull(gate) is null || (waiter.ThreadState & ThreadState.WaitSleepJoin) == 0)
        {
            Assert.True(Environment.TickCount64 < deadline, "the waiter never waited");
            Thread.Sleep(1);
        }

        Assert.True(JitterPoolWarmUp.Event(ref state, gate, firstWaitMs: 60_000));
        Assert.Equal(JitterPoolWarmUp.Done, state);
        long allocated;
        using (new HeldLock(EventLock(gate)))
        {
            var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a lock's first blocked entry happens once
            gate.Set();
            allocated = GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: the same single event
        }

        Assert.True(waiter.Join(Timeout));
        Assert.Equal(0, allocated);
    }

    // The bytes this thread allocates in a Set that blocks on the event's lock, as the stepping thread's does.
    private static long BlockedSet(bool warm)
    {
        using var gate = new ManualResetEventSlim();
        var waiter = new Thread(() => gate.Wait()) { IsBackground = true }; // a paused pool worker: creates the lock
        waiter.Start();
        var deadline = Environment.TickCount64 + (long)Timeout.TotalMilliseconds;
        while (EventLockOrNull(gate) is null || (waiter.ThreadState & ThreadState.WaitSleepJoin) == 0)
        {
            Assert.True(Environment.TickCount64 < deadline, "the waiter never waited");
            Thread.Sleep(1);
        }

        if (warm)
            Assert.True(JitterPoolWarmUp.Event(gate));

        long allocated;
        using (new HeldLock(EventLock(gate)))
        {
            var before = GC.GetAllocatedBytesForCurrentThread(); // alloc-direct: a lock's first blocked entry happens once
            gate.Set(); // a thread waits, so Set takes the lock: held, it blocks
            allocated = GC.GetAllocatedBytesForCurrentThread() - before; // alloc-direct: the same single event
        }

        Assert.True(waiter.Join(Timeout));
        return allocated;
    }

    private static Lock? EventLockOrNull(ManualResetEventSlim gate) =>
        (Lock?)typeof(ManualResetEventSlim).GetField("m_lock", Private)!.GetValue(gate);

    private static Lock EventLock(ManualResetEventSlim gate) => EventLockOrNull(gate)!;

    // Another thread holds the lock for 100 ms from construction: long enough that an entry stops spinning and blocks.
    private sealed class HeldLock : IDisposable
    {
        private readonly Thread _holder;

        public HeldLock(Lock gate)
        {
            using var holding = new ManualResetEventSlim();
            _holder = new Thread(() =>
            {
                lock (gate)
                {
                    holding.Set();
                    Thread.Sleep(100);
                }
            });
            _holder.Start();
            Assert.True(holding.Wait(Timeout));
        }

        public void Dispose() => Assert.True(_holder.Join(Timeout));
    }
}
