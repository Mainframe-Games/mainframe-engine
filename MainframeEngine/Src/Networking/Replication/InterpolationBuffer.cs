namespace MainframeEngine.Networking;

/// <summary>
/// The last <see cref="Capacity"/> received values of one interpolated member, by server tick (a ring buffer;
/// allocation-free after construction). <see cref="Sample"/> returns the two values bracketing the render tick and the
/// blend factor; generated code blends them with <see cref="NetLerp"/>.
/// </summary>
/// <remarks>
/// Snapshots only carry changed members, so a member absent from a snapshot kept its value through that tick.
/// <see cref="Push"/> therefore inserts a "hold" sample at the previous snapshot tick before a new value that follows
/// a pause, so motion resuming after standing still blends from the right moment instead of from when it stopped.
/// </remarks>
public sealed class InterpolationBuffer<T>
{
    /// <summary>Samples kept (about one second at 30 Hz).</summary>
    public const int Capacity = 32;

    private readonly InterpolationSample<T>[] _samples = new InterpolationSample<T>[Capacity];
    private InterpolationRing _ring;

    /// <summary>Samples currently buffered.</summary>
    public int Count => _ring.Count;

    /// <summary>The newest sample's tick (0 when empty).</summary>
    public uint NewestTick => _ring.NewestTick<T>(_samples);

    public void Clear()
    {
        _ring = default;
        Array.Clear(_samples);
    }

    /// <summary>Adds the value received for <paramref name="tick"/>; older or duplicate ticks are ignored.</summary>
    /// <param name="tick">Server tick of the snapshot.</param>
    /// <param name="value">The member's value at that tick.</param>
    /// <param name="previousTick">The previous snapshot applied by the client (the member was unchanged through it).</param>
    public void Push(uint tick, T value, uint previousTick) => _ring.Push(_samples, tick, in value, previousTick);

    /// <summary>
    /// The values to blend at <paramref name="time"/>: <c>Lerp(from, to, t)</c>. <paramref name="t"/> is in [0, 1]
    /// between samples and above 1 when extrapolating past the newest sample (at most
    /// <see cref="InterpolationTime.MaxExtrapolationTicks"/>). False when the buffer is empty.
    /// </summary>
    public bool Sample(in InterpolationTime time, out T from, out T to, out float t) => _ring.Sample(_samples, in time, out from, out to, out t);
}

/// <summary>A received value.</summary>
internal struct InterpolationSample<T>
{
    public uint Tick;
    public T Value;
}

/// <summary>Which of a span of samples are in use: a ring, oldest first. <see cref="InterpolationBuffer{T}"/> has an array of its own for it, networked entities share theirs.</summary>
internal struct InterpolationRing
{
    private int _start;

    public int Count { get; private set; }

    public readonly uint NewestTick<T>(ReadOnlySpan<InterpolationSample<T>> samples) => Count == 0 ? 0 : samples[Index(samples.Length, Count - 1)].Tick;

    /// <inheritdoc cref="InterpolationBuffer{T}.Push"/>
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

    /// <inheritdoc cref="InterpolationBuffer{T}.Sample"/>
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
