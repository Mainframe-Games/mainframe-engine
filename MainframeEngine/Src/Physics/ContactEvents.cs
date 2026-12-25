using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// An event (docs/engine/ecs.md#events): <paramref name="Other"/> started to touch <paramref name="Body"/>, which has
/// <see cref="Body3D.ReportsContacts"/> or <see cref="Body2D.ReportsContacts"/>. When both report, each has an event.
/// </summary>
/// <param name="Body">The entity that reports.</param>
/// <param name="Other">What it touches.</param>
public readonly record struct ContactBegan(Entity Body, Entity Other)
{
    /// <summary>The middle of where they touch. In 2D this and the others have pixels in X and Y.</summary>
    public Vector3 Position { get; init; }

    /// <summary>Of the surface there, away from <see cref="Other"/>.</summary>
    public Vector3 Normal { get; init; }

    /// <summary>How <see cref="Body"/> moved past <see cref="Other"/> there, before they met. Along <see cref="Normal"/> it is how hard they hit, across it how much they slide.</summary>
    public Vector3 Velocity { get; init; }

    /// <summary>
    /// About what it took to stop them, in kg m/s: how heavy the hit was. It is near 0 for bodies that were laid together, and 0 between two that nothing moves.
    /// </summary>
    public float Impulse { get; init; }
}

/// <summary>An event: <paramref name="Other"/> no longer touches <paramref name="Body"/>. Either may be gone (<see cref="World.IsAlive"/>).</summary>
/// <param name="Body">The entity that reports.</param>
/// <param name="Other">What it touched.</param>
public readonly record struct ContactEnded(Entity Body, Entity Other);

/// <summary>An event: the body of <paramref name="Other"/> is now in a <see cref="Trigger3D"/> or <see cref="Trigger2D"/>.</summary>
/// <param name="Trigger">The entity with the trigger.</param>
/// <param name="Other">What came in.</param>
public readonly record struct TriggerEntered(Entity Trigger, Entity Other);

/// <summary>An event: <paramref name="Other"/> left the trigger, or one of the two is gone (<see cref="World.IsAlive"/>).</summary>
/// <param name="Trigger">The entity with the trigger.</param>
/// <param name="Other">What left.</param>
public readonly record struct TriggerExited(Entity Trigger, Entity Other);

/// <summary>
/// Makes an entity with a <see cref="Collider3D"/> and a <see cref="LocalTransform"/> a place that notices bodies: what is inside after a fixed step is told with <see cref="TriggerEntered"/> and <see cref="TriggerExited"/>. Nothing collides with it.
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
    /// <summary>How the two met.</summary>
    internal readonly record struct Hit(Vector3 Position, Vector3 Normal, Vector3 Velocity, float Impulse);

    // The hardest of several hits comes first.
    internal readonly record struct Pair(ulong Of, ulong Other, Hit Hit) : IComparable<Pair>
    {
        public int CompareTo(Pair other) => Compare(other) is var order and not 0 ? order : other.Hit.Impulse.CompareTo(Hit.Impulse);

        public int Compare(in Pair other) => Of != other.Of ? Of.CompareTo(other.Of) : Other.CompareTo(other.Other);
    }

    private Pair[] _now = new Pair[64];
    private Pair[] _before = new Pair[64];
    private int _count;
    private int _countBefore;

    /// <summary>What touches after the last step.</summary>
    public ReadOnlySpan<Pair> Now => _now.AsSpan(0, _count);

    public void Begin()
    {
        (_now, _before) = (_before, _now);
        _countBefore = _count;
        _count = 0;
    }

    /// <summary>The two touch. The same pair may come more than once.</summary>
    public void Add(Entity of, Entity other, in Hit hit = default)
    {
        if (other.IsNull || other == of)
            return;
        if (_count == _now.Length)
            Array.Resize(ref _now, _count * 2);
        _now[_count++] = new Pair(of.Bits, other.Bits, hit);
    }

    /// <summary>Sends what ended since the last step, then what began.</summary>
    public void End<TBegan, TEnded>(World world, Func<Entity, Entity, Hit, TBegan> began, Func<Entity, Entity, Hit, TEnded> ended)
    {
        var now = _now.AsSpan(0, _count);
        now.Sort();
        var unique = 0;
        foreach (var pair in now)
        {
            if (unique == 0 || now[unique - 1].Compare(pair) != 0)
                now[unique++] = pair;
        }

        _count = unique;
        now = now[..unique];
        var before = _before.AsSpan(0, _countBefore);
        SendMissing(before, now, world.EventsOf<TEnded>(), ended);
        SendMissing(now, before, world.EventsOf<TBegan>(), began);
    }

    // Those of the first list that the second does not have.
    private static void SendMissing<T>(ReadOnlySpan<Pair> pairs, ReadOnlySpan<Pair> without, Events<T> events, Func<Entity, Entity, Hit, T> make)
    {
        var at = 0;
        foreach (var pair in pairs)
        {
            while (at < without.Length && without[at].Compare(pair) < 0)
                at++;
            if (at == without.Length || without[at].Compare(pair) != 0)
                events.Send(make(Entity.FromBits(pair.Of), Entity.FromBits(pair.Other), pair.Hit));
        }
    }
}
