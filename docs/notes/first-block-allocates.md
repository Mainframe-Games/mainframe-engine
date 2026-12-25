---
type: gotcha
summary: On .NET 11 a thread's first Monitor.Wait and a lock's first blocked entry allocate; gated frames see it at random.
---

# A first block allocates

On .NET 11, `Monitor` runs on the managed `System.Threading.Lock` and its `Condition`, which create their wait objects
on first use:

- a thread's first blocking `Monitor.Wait` allocates its waiter (an `AutoResetEvent`; 120 to 192 B), once per thread;
- a lock's first entry that stops spinning and blocks allocates the lock's wait event (120 B), once per lock object,
  on the thread that blocked. A `Monitor.Wait` on the lock before does not create it.

Both depend on timing: a thread blocks only when another is slow. So the bytes land in whichever allocation-gated frame
was slow, and the gate flakes (CI's slow lavapipe frames most). A re-run passes.

Warm both before a gate measures: `Monitor.Wait(gate, 0)` once per thread, and one forced blocked entry per lock (hold
it until the other thread's `ThreadState` shows `WaitSleepJoin`; `JobScheduler.WarmLock`). `JobScheduler` does both
([[jobs]]), and `RenderLane` for its thread and the profiler's lock. A
`ManualResetEventSlim` takes a lock in `Set` while threads wait on it, so it counts as one. A lock that the
main thread and a worker share per frame needs the same. To tell which thread allocated, the render host's report
gives each allocating frame's job-worker share, which includes the render thread ([[testing]]).
