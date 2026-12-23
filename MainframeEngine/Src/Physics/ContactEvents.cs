namespace MainframeEngine.Ecs;

/// <summary>
/// An event (docs/engine/ecs.md#events): <paramref name="Other"/> started to touch <paramref name="Body"/>, which has
/// <see cref="Body3D.ReportsContacts"/> or <see cref="Body2D.ReportsContacts"/>. When both report, each has an event.
/// </summary>
/// <param name="Body">The entity that reports.</param>
/// <param name="Other">What it touches; for the body of a node, the node's entity (<see cref="SceneTree.NodeOf"/>).</param>
public readonly record struct ContactBegan(Entity Body, Entity Other);

/// <summary>An event: <paramref name="Other"/> no longer touches <paramref name="Body"/>. Either may be gone (<see cref="World.IsAlive"/>).</summary>
/// <param name="Body">The entity that reports.</param>
/// <param name="Other">What it touched.</param>
public readonly record struct ContactEnded(Entity Body, Entity Other);

/// <summary>An event: the body of <paramref name="Other"/> is now in a <see cref="Trigger3D"/> or <see cref="Trigger2D"/>.</summary>
/// <param name="Trigger">The entity with the trigger.</param>
/// <param name="Other">What came in; for the body of a node, the node's entity (<see cref="SceneTree.NodeOf"/>).</param>
public readonly record struct TriggerEntered(Entity Trigger, Entity Other);

/// <summary>An event: <paramref name="Other"/> left the trigger, or one of the two is gone (<see cref="World.IsAlive"/>).</summary>
/// <param name="Trigger">The entity with the trigger.</param>
/// <param name="Other">What left.</param>
public readonly record struct TriggerExited(Entity Trigger, Entity Other);

/// <summary>
/// Makes an entity with a <see cref="Collider3D"/> and a <see cref="LocalTransform"/> a place that notices bodies, as <see cref="Area3D"/> is for a
/// node: what is inside after a fixed step is told with <see cref="TriggerEntered"/> and <see cref="TriggerExited"/>. Nothing collides with it.
/// </summary>
/// <param name="mask">The layers it notices.</param>
[Component]
public struct Trigger3D(uint mask)
{
    /// <summary>It notices bodies on these layers.</summary>
    public uint Mask = mask;

    /// <summary>Notices the default layer.</summary>
    public Trigger3D()
        : this(CollisionLayers.Default)
    {
    }
}

/// <summary>As <see cref="Trigger3D"/>, with a <see cref="Collider2D"/> and a <see cref="LocalTransform2D"/>.</summary>
/// <param name="mask">The layers it notices.</param>
[Component]
public struct Trigger2D(uint mask)
{
    /// <summary>It notices bodies on these layers.</summary>
    public uint Mask = mask;

    /// <summary>Notices the default layer.</summary>
    public Trigger2D()
        : this(CollisionLayers.Default)
    {
    }
}

/// <summary>
/// Which entities touch, compared from step to step. Pairs are kept sorted, so events come in the same order every time, whatever order
/// the physics library lists contacts in.
/// </summary>
internal sealed class EntityPairs
{
    private readonly record struct Pair(ulong Of, ulong Other) : IComparable<Pair>
    {
        public int CompareTo(Pair other) => Of != other.Of ? Of.CompareTo(other.Of) : Other.CompareTo(other.Other);
    }

    private Pair[] _now = new Pair[64];
    private Pair[] _before = new Pair[64];
    private int _count;
    private int _countBefore;

    public void Begin()
    {
        (_now, _before) = (_before, _now);
        _countBefore = _count;
        _count = 0;
    }

    /// <summary>The two touch. The same pair may come more than once.</summary>
    public void Add(Entity of, Entity other)
    {
        if (other.IsNull || other == of)
            return;
        if (_count == _now.Length)
            Array.Resize(ref _now, _count * 2);
        _now[_count++] = new Pair(of.Bits, other.Bits);
    }

    /// <summary>Sends what ended since the last step, then what began.</summary>
    public void End<TBegan, TEnded>(World world, Func<Entity, Entity, TBegan> began, Func<Entity, Entity, TEnded> ended)
    {
        var now = _now.AsSpan(0, _count);
        now.Sort();
        var unique = 0;
        foreach (var pair in now)
        {
            if (unique == 0 || now[unique - 1] != pair)
                now[unique++] = pair;
        }

        _count = unique;
        now = now[..unique];
        var before = _before.AsSpan(0, _countBefore);
        SendMissing(before, now, world.EventsOf<TEnded>(), ended);
        SendMissing(now, before, world.EventsOf<TBegan>(), began);
    }

    // Those of the first list that the second does not have.
    private static void SendMissing<T>(ReadOnlySpan<Pair> pairs, ReadOnlySpan<Pair> without, Events<T> events, Func<Entity, Entity, T> make)
    {
        var at = 0;
        foreach (var pair in pairs)
        {
            while (at < without.Length && without[at].CompareTo(pair) < 0)
                at++;
            if (at == without.Length || without[at] != pair)
                events.Send(make(Entity.FromBits(pair.Of), Entity.FromBits(pair.Other)));
        }
    }
}
