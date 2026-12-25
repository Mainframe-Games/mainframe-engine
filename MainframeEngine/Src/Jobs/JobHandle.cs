namespace MainframeEngine;

/// <summary>
/// A scheduled job (<see cref="Jobs.Schedule(int, Action{int}, JobHandle, ProfilerMarker)"/>). A value type: keeping or
/// copying it allocates nothing. <c>default</c> is a completed job, so a field starts completed. A handle stays valid after
/// its job finished: <see cref="IsCompleted"/> is then true and <see cref="Complete"/> returns at once.
/// </summary>
public readonly struct JobHandle : IEquatable<JobHandle>
{
    internal JobHandle(JobScheduler owner, int slot, int generation)
    {
        Owner = owner;
        Slot = slot;
        Generation = generation;
    }

    internal JobScheduler? Owner { get; }

    internal int Slot { get; }

    internal int Generation { get; }

    /// <summary>True once every chunk ran (or the job failed); also true for <c>default</c>.</summary>
    public bool IsCompleted => Owner is null || Owner.IsCompleted(this);

    /// <summary>
    /// Waits for the job and the jobs it depends on; the calling thread runs their chunks that no worker took yet. Rethrows
    /// the exception of a chunk that failed (or of a job this one depends on). Not from inside a job.
    /// </summary>
    public void Complete() => Owner?.Complete(this, rethrow: true);

    /// <summary>
    /// A handle that completes when all of <paramref name="handles"/> have, for a job that has to wait on several:
    /// <c>Jobs.Schedule(n, job, JobHandle.Combine(a, b, c))</c>. It fails when one of them fails, once all have
    /// stopped. Allocates nothing; the handles must come from the same job system. Not from inside a job.
    /// </summary>
    /// <param name="handles">The handles to wait for; completed ones and <c>default</c> count as done.</param>
    public static JobHandle Combine(params ReadOnlySpan<JobHandle> handles)
    {
        foreach (var handle in handles)
        {
            if (handle.Owner is { } owner)
                return owner.Combine(handles);
        }

        return default;
    }

    public bool Equals(JobHandle other) => Owner == other.Owner && Slot == other.Slot && Generation == other.Generation;

    public override bool Equals(object? obj) => obj is JobHandle other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Slot, Generation);

    public static bool operator ==(JobHandle left, JobHandle right) => left.Equals(right);

    public static bool operator !=(JobHandle left, JobHandle right) => !left.Equals(right);
}

/// <summary>Which jobs the workers take first.</summary>
public enum JobLane
{
    /// <summary>Work a frame waits for: systems, culling, recording. Workers always take the oldest ready frame job first.</summary>
    Frame,

    /// <summary>
    /// Work that takes longer than a frame: decoding, building, baking. A worker runs it only when no frame job is
    /// ready, and leaves it between two chunks when one becomes ready, so split long work into chunks of well under a
    /// millisecond.
    /// </summary>
    Background,
}

/// <summary>
/// A job body that needs to know which thread runs it, to keep scratch per thread without locks. Keep the object in a
/// field and schedule the same one every frame: scheduling it allocates nothing.
/// </summary>
public interface IJobChunk
{
    /// <summary>
    /// Runs chunk <paramref name="chunk"/>. <paramref name="thread"/> is in [0, <see cref="Jobs.ThreadSlots"/>): 0 for the
    /// thread completing the job, 1 to <see cref="Jobs.WorkerCount"/> for the workers, and the last for the render thread. No two threads run with the same
    /// index at once.
    /// </summary>
    void Execute(int chunk, int thread);
}
