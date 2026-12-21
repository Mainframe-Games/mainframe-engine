namespace MainframeEngine;

/// <summary>
/// One streamed texture (or a terrain's layer arrays, streamed as one) as <see cref="TextureResidencyPlanner"/> sees it:
/// its chain, what is resident, what was asked for and whether a swap is under way. The streamer fills it every frame.
/// </summary>
internal class StreamedResidency
{
    /// <summary>Levels of the full chain.</summary>
    public int Levels;

    /// <summary>The first level of the tail (<see cref="TextureMipRequest.TailSize"/> px or smaller): always resident.</summary>
    public int TailLevel;

    /// <summary>The finest resident level (the resident image holds this level and every coarser one).</summary>
    public int Resident;

    /// <summary>The finest level asked for in <see cref="RequestFrame"/>.</summary>
    public int Requested;

    /// <summary>The frame (plain count) of <see cref="Requested"/>; 0: never requested.</summary>
    public ulong RequestFrame;

    /// <summary>A swap is under way to <see cref="Target"/>: the entry is not planned again until it lands.</summary>
    public bool InFlight;

    /// <summary>The level the planner chose this frame (== <see cref="Resident"/>: no swap), or the in-flight swap's.</summary>
    public int Target;

    /// <summary>Per level l (0 … <see cref="Levels"/>): the bytes of an image holding levels l and coarser ([Levels] = 0).</summary>
    public ulong[] BytesFrom = [];

    /// <summary>The bytes of the image that holds levels <paramref name="level"/> and coarser.</summary>
    public ulong ImageBytes(int level) => BytesFrom[Math.Clamp(level, 0, Levels)];
}

/// <summary>
/// The residency policy of texture streaming phase 2 (ADR 0302, docs/rendering/texture-streaming.md): pure CPU, unit-tested
/// without a device. Every frame it takes each streamed entry's request and residency and the memory figures, and picks
/// at most one one-level swap per entry:
/// <list type="number">
/// <item>The tail is always resident.</item>
/// <item>Within budget, entries move finer towards their request; resident levels stay (a coarser request drops
/// nothing while there is room).</item>
/// <item>Over budget, entries finer than they want drop, least recently requested first. An entry not requested for
/// <see cref="EvictAfterFrames"/> wants only its tail.</item>
/// <item>When the wanted levels still do not fit, <see cref="BudgetBias"/> rises one level a frame (every request one
/// level coarser); it falls when the requests one level finer fit in 90 % of the budget.</item>
/// <item>A gain needs the budget to hold what is resident, unstreamed, in flight and waiting to be freed, plus the new
/// image; gains start in order of the largest level gap, then the most recent request, up to
/// <see cref="UploadBytesPerFrame"/> of new levels a frame.</item>
/// </list>
/// </summary>
internal sealed class TextureResidencyPlanner
{
    /// <summary>A request older than this many frames (about 2 s) no longer holds levels: the entry wants its tail.</summary>
    public const ulong EvictAfterFrames = TextureMipRequest.RecentFrames;

    /// <summary>New level bytes whose swaps may start in one frame (at least one swap starts when any fits).</summary>
    public const ulong UploadBytesPerFrame = 16ul << 20;

    /// <summary>The bias falls when the requests one level finer fit in this share of the budget.</summary>
    public const double LowerBiasShare = 0.9;

    private const int MaxBias = 16;

    private long[] _keys = new long[64];
    private int[] _order = new int[64];

    /// <summary>Levels every request is made coarser by, to fit the budget.</summary>
    public int BudgetBias { get; private set; }

    /// <summary>The wanted levels did not fit last frame (the bias is up, or drops are still needed).</summary>
    public bool OverBudget { get; private set; }

    /// <summary>The steady-state bytes after this frame's plan: resident (in-flight entries at their target) plus unstreamed.</summary>
    public ulong PlannedBytes { get; private set; }

    /// <summary>Forgets the bias (streaming was turned off).</summary>
    public void Reset()
    {
        BudgetBias = 0;
        OverBudget = false;
        PlannedBytes = 0;
    }

    /// <summary>The level <paramref name="entry"/> wants at <paramref name="bias"/> in frame <paramref name="now"/>.</summary>
    public static int Want(StreamedResidency entry, ulong now, int bias)
    {
        if (entry.RequestFrame == 0 || now - entry.RequestFrame > EvictAfterFrames || entry.Requested < 0)
            return entry.TailLevel;
        return Math.Clamp(entry.Requested + bias, 0, entry.TailLevel);
    }

    /// <summary>
    /// Plans frame <paramref name="now"/>: sets every entry's <see cref="StreamedResidency.Target"/> (its resident level
    /// unless a swap starts; in-flight entries keep theirs). <paramref name="unstreamed"/> is what is resident whole,
    /// <paramref name="inFlight"/> the new images of swaps under way, <paramref name="pendingFree"/> old images the
    /// deletion queue has not freed yet. Allocation-free once its buffers cover the entries.
    /// </summary>
    public void Plan(IReadOnlyList<StreamedResidency> entries, ulong now, ulong budget, ulong unstreamed, ulong inFlight, ulong pendingFree)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var count = entries.Count;
        if (_keys.Length < count)
        {
            _keys = new long[Math.Max(count, _keys.Length * 2)];
            _order = new int[_keys.Length];
        }

        // What is resident when the swaps under way land, and what each bias would keep.
        ulong steady = unstreamed, resident = unstreamed;
        for (var i = 0; i < count; i++)
        {
            var e = entries[i];
            if (!e.InFlight)
                e.Target = e.Resident;
            steady += e.ImageBytes(e.InFlight ? e.Target : e.Resident);
            resident += e.ImageBytes(e.Resident);
        }

        var bias = BudgetBias;
        if (Need(entries, now, bias, unstreamed) > budget && bias < MaxBias)
            bias++;
        else if (bias > 0 && Need(entries, now, bias - 1, unstreamed) <= budget * LowerBiasShare)
            bias--;
        BudgetBias = bias;

        if (steady > budget)
        {
            // Drops: entries finer than they want, least recently requested first, one level each.
            var n = 0;
            for (var i = 0; i < count; i++)
            {
                var e = entries[i];
                if (!e.InFlight && e.Resident < Want(e, now, bias))
                {
                    _keys[n] = (long)Math.Min(e.RequestFrame, long.MaxValue);
                    _order[n++] = i;
                }
            }

            Array.Sort(_keys, _order, 0, n);
            for (var k = 0; k < n && steady > budget; k++)
            {
                var e = entries[_order[k]];
                e.Target = e.Resident + 1;
                steady -= e.ImageBytes(e.Resident) - e.ImageBytes(e.Target);
            }
        }
        else
        {
            // Gains: the largest gap first, then the most recent request; each new image must fit beside everything else.
            var n = 0;
            for (var i = 0; i < count; i++)
            {
                var e = entries[i];
                var want = Want(e, now, bias);
                if (!e.InFlight && e.Resident > want)
                {
                    var gap = e.Resident - want;
                    _keys[n] = -(((long)gap << 40) | (long)Math.Min(e.RequestFrame, (1ul << 40) - 1));
                    _order[n++] = i;
                }
            }

            Array.Sort(_keys, _order, 0, n);
            var used = resident + inFlight + pendingFree;
            ulong started = 0, shortfall = 0;
            for (var k = 0; k < n; k++)
            {
                var e = entries[_order[k]];
                var image = e.ImageBytes(e.Resident - 1);
                var added = image - e.ImageBytes(e.Resident);
                if (used + image > budget || steady + added > budget)
                {
                    if (shortfall == 0)
                        shortfall = Math.Max(used + image > budget ? used + image - budget : 0, steady + added > budget ? steady + added - budget : 0);
                    continue;
                }

                if (started > 0 && started + added > UploadBytesPerFrame)
                    break;
                e.Target = e.Resident - 1;
                used += image;
                steady += added;
                started += added;
            }

            // A gain waits for room: entries finer than they want (requests gone stale) make it, least recently requested
            // first, one level each. Without this a stale level 0 under the budget would block every new request.
            if (shortfall > 0)
            {
                n = 0;
                for (var i = 0; i < count; i++)
                {
                    var e = entries[i];
                    if (!e.InFlight && e.Target == e.Resident && e.Resident < Want(e, now, bias))
                    {
                        _keys[n] = (long)Math.Min(e.RequestFrame, long.MaxValue);
                        _order[n++] = i;
                    }
                }

                Array.Sort(_keys, _order, 0, n);
                ulong freed = 0;
                for (var k = 0; k < n && freed < shortfall; k++)
                {
                    var e = entries[_order[k]];
                    e.Target = e.Resident + 1;
                    var saved = e.ImageBytes(e.Resident) - e.ImageBytes(e.Target);
                    steady -= saved;
                    freed += saved;
                }
            }
        }

        PlannedBytes = steady;
        OverBudget = bias > 0 || steady > budget;
    }

    // Steady-state bytes if every entry sat at what it wants at `bias`.
    private static ulong Need(IReadOnlyList<StreamedResidency> entries, ulong now, int bias, ulong unstreamed)
    {
        var total = unstreamed;
        for (var i = 0; i < entries.Count; i++)
            total += entries[i].ImageBytes(Want(entries[i], now, bias));
        return total;
    }
}
