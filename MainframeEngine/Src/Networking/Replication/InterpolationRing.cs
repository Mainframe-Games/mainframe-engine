using System.Runtime.InteropServices;

namespace MainframeEngine.Networking;

/// <summary>What a client knows when it reads replicated values.</summary>
/// <param name="Tick">Server tick the values belong to.</param>
/// <param name="PreviousTick">
/// The previous snapshot the client applied: whatever is absent from this one was unchanged through it, so its last value holds up to that tick before it is
/// blended to the new one.
/// </param>
/// <param name="ApplyDirectly">Set interpolated fields immediately too (spawns, or interpolation disabled).</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ReplicationReadContext(uint Tick, uint PreviousTick, bool ApplyDirectly);

/// <summary>The client's interpolation clock for one frame, in server ticks.</summary>
/// <param name="RenderTick">The (fractional) server tick being shown: the estimated server tick minus the interpolation delay.</param>
/// <param name="LatestTick">The newest snapshot applied; values are known unchanged up to it.</param>
/// <param name="MaxExtrapolationTicks">How far past the newest sample a moving value may be extrapolated.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct InterpolationTime(double RenderTick, uint LatestTick, double MaxExtrapolationTicks);

/// <summary>A received value.</summary>
internal struct InterpolationSample<T>
{
    public uint Tick;
    public T Value;
}

/// <summary>
/// The last values that a client got for a component of an entity, by server tick: which of a span of samples are in use, as a ring, oldest first. The entities of a
/// component type share one array.
/// </summary>
/// <remarks>
/// Snapshots only have what changed, so a component that is absent from one kept its value through that tick. <see cref="Push"/> therefore inserts a "hold" sample
/// at the previous snapshot's tick before a new value that follows a pause, so that motion that begins again blends from the right moment instead of from when it
/// stopped.
/// </remarks>
internal struct InterpolationRing
{
    private int _start;

    public int Count { get; private set; }

    public readonly uint NewestTick<T>(ReadOnlySpan<InterpolationSample<T>> samples) => Count == 0 ? 0 : samples[Index(samples.Length, Count - 1)].Tick;

    /// <summary>Adds the value received for <paramref name="tick"/>; older ticks are ignored.</summary>
    /// <param name="samples">The span.</param>
    /// <param name="tick">Server tick of the snapshot.</param>
    /// <param name="value">The value at that tick.</param>
    /// <param name="previousTick">The previous snapshot that the client applied (the value was the same through it).</param>
    public void Push<T>(Span<InterpolationSample<T>> samples, uint tick, in T value, uint previousTick)
    {
        if (Count > 0)
        {
            ref var newest = ref samples[Index(samples.Length, Count - 1)];
            if (tick <= newest.Tick)
            {
                if (tick == newest.Tick)
                    newest.Value = value;
                return;
            }

            if (newest.Tick < previousTick && previousTick < tick)
                Add(samples, previousTick, in newest.Value);
        }

        Add(samples, tick, in value);
    }

    /// <summary>
    /// The values to blend at <paramref name="time"/>. <paramref name="t"/> is in [0, 1] between samples and above 1 when extrapolating past the newest one (at most
    /// <see cref="InterpolationTime.MaxExtrapolationTicks"/>). False when there is none.
    /// </summary>
    public readonly bool Sample<T>(ReadOnlySpan<InterpolationSample<T>> samples, in InterpolationTime time, out T from, out T to, out float t)
    {
        if (Count == 0)
        {
            from = default!;
            to = default!;
            t = 0;
            return false;
        }

        var render = time.RenderTick;
        var last = Count - 1;
        ref readonly var newest = ref samples[Index(samples.Length, last)];
        if (render >= newest.Tick)
        {
            // Past the newest sample. If a later snapshot was applied without this member, it is known to be still:
            // hold. Otherwise the data is late: keep moving along the last velocity, briefly.
            if (Count < 2 || time.LatestTick > newest.Tick)
            {
                from = to = newest.Value;
                t = 0;
                return true;
            }

            ref readonly var previous = ref samples[Index(samples.Length, last - 1)];
            var span = (double)(newest.Tick - previous.Tick);
            var ahead = Math.Min(render - newest.Tick, Math.Max(0, time.MaxExtrapolationTicks));
            from = previous.Value;
            to = newest.Value;
            t = (float)(1 + ahead / span);
            return true;
        }

        // Newest first: the render tick is usually within the last couple of samples.
        for (var i = last - 1; i >= 0; i--)
        {
            ref readonly var a = ref samples[Index(samples.Length, i)];
            if (a.Tick > render)
                continue;
            ref readonly var b = ref samples[Index(samples.Length, i + 1)];
            from = a.Value;
            to = b.Value;
            t = (float)((render - a.Tick) / (b.Tick - a.Tick));
            return true;
        }

        from = to = samples[Index(samples.Length, 0)].Value; // before the oldest
        t = 0;
        return true;
    }

    /// <summary>Changes the values of the samples before <paramref name="tick"/>.</summary>
    public readonly void Change<T, TState>(Span<InterpolationSample<T>> samples, uint tick, TState state, Func<T, TState, T> change)
    {
        for (var i = 0; i < Count; i++)
        {
            ref var sample = ref samples[Index(samples.Length, i)];
            if (sample.Tick >= tick)
                return;
            sample.Value = change(sample.Value, state);
        }
    }

    private void Add<T>(Span<InterpolationSample<T>> samples, uint tick, in T value)
    {
        if (Count == samples.Length)
        {
            _start = Index(samples.Length, 1);
            Count--;
        }

        ref var sample = ref samples[Index(samples.Length, Count)];
        (sample.Tick, sample.Value) = (tick, value);
        Count++;
    }

    private readonly int Index(int capacity, int i)
    {
        var index = _start + i;
        return index < capacity ? index : index - capacity;
    }
}
