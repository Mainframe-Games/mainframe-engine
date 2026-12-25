using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

internal interface IEventCursor
{
    /// <summary>The systems of a segment are about to run.</summary>
    void Begin();

    /// <summary>The system has run: what it could see is behind it.</summary>
    void End();

    /// <summary>The <see cref="Events{T}"/> it reads.</summary>
    object Source { get; }

    /// <summary>Stops reading, but leaves the events it has not seen where they are. Returns them, and the number of the first.</summary>
    (object Events, long Position) Detach();

    /// <summary>Reads on from an event, if that is still there.</summary>
    void MoveTo(long position);
}

/// <summary>
/// The events of type <typeparamref name="T"/> of a world that some reader has still to see, in the order they were sent
/// (docs/engine/ecs.md#events). Systems name it only through <see cref="EventReader{T}"/> and <see cref="EventWriter{T}"/>.
/// </summary>
/// <typeparam name="T">The event type.</typeparam>
public sealed class Events<T>
{
    private readonly List<EventCursor<T>> _cursors = [];
    private T[] _kept = new T[16];
    private int _count;
    private long _first; // the number of the event at 0, counted from the world's first

    internal Events()
    {
    }

    internal long Next => _first + _count;

    internal void Send(in T value)
    {
        if (_cursors.Count == 0)
            return; // nobody will ever see it
        if (_count == _kept.Length)
        {
            Trim();
            if (_count > _kept.Length / 2)
                Array.Resize(ref _kept, _kept.Length * 2);
        }

        _kept[_count++] = value;
    }

    internal ReadOnlySpan<T> From(long number)
    {
        var start = (int)(number - _first);
        return _kept.AsSpan(start, _count - start);
    }

    internal void Add(EventCursor<T> cursor) => _cursors.Add(cursor);

    internal long First => _first;

    internal void Detach(EventCursor<T> cursor) => _cursors.Remove(cursor);

    internal void Remove(EventCursor<T> cursor)
    {
        _cursors.Remove(cursor);
        Trim();
    }

    /// <summary>Drops the events that every reader has seen.</summary>
    internal void Trim()
    {
        var seen = Next;
        foreach (var cursor in _cursors)
            seen = Math.Min(seen, cursor.Position);
        var drop = (int)(seen - _first);
        if (drop == 0)
            return;
        _kept.AsSpan(drop, _count - drop).CopyTo(_kept);
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            _kept.AsSpan(_count - drop, drop).Clear();
        _count -= drop;
        _first = seen;
    }
}

/// <summary>
/// A place in the events of one type: <see cref="Read"/> gives those sent since the last call. For code outside systems
/// (<see cref="World.ReadEvents{T}"/>); events are kept until every cursor has read them, so dispose one that is no longer read.
/// </summary>
/// <typeparam name="T">The event type.</typeparam>
public sealed class EventCursor<T> : IEventCursor, IDisposable
{
    private readonly Events<T> _events;
    private readonly bool _ofSystem;
    private long _begun;
    private long _seen;
    private bool _disposed;

    internal EventCursor(Events<T> events, bool ofSystem)
    {
        _events = events;
        _ofSystem = ofSystem;
        Position = events.Next;
        events.Add(this);
    }

    /// <summary>The number of the first event it has not read.</summary>
    internal long Position { get; private set; }

    /// <summary>The events sent since the last call, oldest first; valid until the next one is sent or a schedule runs.</summary>
    public ReadOnlySpan<T> Read()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var from = _events.From(Position);
        if (_ofSystem)
            Volatile.Write(ref _seen, _events.Next); // every chunk of the system's run sees the same ones
        else
            Position = _events.Next;
        return from;
    }

    /// <summary>Stops reading.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _events.Remove(this);
    }

    object IEventCursor.Source => _events;

    (object Events, long Position) IEventCursor.Detach()
    {
        _disposed = true;
        _events.Detach(this);
        return (_events, Position);
    }

    void IEventCursor.MoveTo(long position) => Position = Math.Clamp(position, _events.First, _events.Next);

    void IEventCursor.Begin()
    {
        _begun = _events.Next;
        _seen = -1;
    }

    // A system that had no entities, or none that changed, has not looked: what was there when it was its turn is over for it all the same.
    void IEventCursor.End()
    {
        Position = _seen >= 0 ? _seen : _begun;
        _events.Trim();
    }
}

/// <summary>
/// A system's view of the events of one type sent since it last ran, oldest first: each system sees each event once, whichever schedule
/// it runs in (docs/engine/ecs.md#events). Systems that only read events run together.
/// </summary>
/// <typeparam name="T">The event type.</typeparam>
public readonly ref struct EventReader<T>
{
    /// <summary>A view of <paramref name="cursor"/>'s events, for generated systems.</summary>
    /// <param name="cursor">The system's cursor.</param>
    public EventReader(EventCursor<T> cursor)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        Span = cursor.Read();
    }

    /// <summary>The events.</summary>
    public ReadOnlySpan<T> Span { get; }

    /// <summary>How many there are.</summary>
    public int Count => Span.Length;

    /// <summary>True when nothing was sent.</summary>
    public bool IsEmpty => Span.IsEmpty;

    /// <summary>For <c>foreach</c>.</summary>
    public ReadOnlySpan<T>.Enumerator GetEnumerator() => Span.GetEnumerator();
}

/// <summary>
/// Sends events of one type from a system. Like one that takes <see cref="ResMut{T}"/>, the system's chunks run one after another, so the
/// events have the same order every time.
/// </summary>
/// <typeparam name="T">The event type.</typeparam>
public readonly struct EventWriter<T>
{
    private readonly Events<T> _events;

    internal EventWriter(Events<T> events) => _events = events;

    /// <summary>Sends <paramref name="value"/> to every reader; systems after this one see it in the same run of the schedule.</summary>
    /// <param name="value">The event.</param>
    public void Send(in T value) => _events.Send(value);
}

/// <content>Events.</content>
public sealed unsafe partial class World
{
    /// <summary>
    /// Sends an event to every system with an <see cref="EventReader{T}"/> and every <see cref="ReadEvents{T}"/> cursor, for code outside systems.
    /// Without either it is dropped. Main thread only.
    /// </summary>
    /// <typeparam name="T">The event type.</typeparam>
    /// <param name="value">The event.</param>
    public void SendEvent<T>(in T value) => EventsOf<T>().Send(value);

    /// <summary>Starts to read events outside a system, from the next one sent on.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    public EventCursor<T> ReadEvents<T>() => new(EventsOf<T>(), ofSystem: false);

    /// <summary>A writer for a system's parameter.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    public EventWriter<T> EventWriter<T>() => new(EventsOf<T>());

    internal Events<T> EventsOf<T>()
    {
        if (!HasResource<Events<T>>())
            SetResource(new Events<T>());
        return Resource<Events<T>>();
    }
}
