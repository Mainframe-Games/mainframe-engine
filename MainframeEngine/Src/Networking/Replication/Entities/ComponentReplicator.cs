using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

/// <summary>One component type of the networked entities, by their slots: on the server its last captured values and when each field changed, on a client the last received ones.</summary>
internal abstract class ComponentReplicator(int index, string name)
{
    /// <summary>What the wire calls the type.</summary>
    public int Index { get; } = index;

    public string Name { get; } = name;

    public abstract void EnsureSlots(int capacity);

    /// <summary>Whether a slot has the component.</summary>
    public abstract bool IsPresent(int slot);

    /// <summary>Forgets a slot.</summary>
    public abstract void Release(int slot);

    /// <summary>Server: compares what may have changed since the world's tick <paramref name="since"/> and marks what did with the net tick <paramref name="tick"/>.</summary>
    public abstract void Capture(ulong since, uint tick);

    /// <summary>Server: marks the entities that no longer have the component. Only needed after a structural change.</summary>
    public abstract void CaptureRemovals(int slots, uint tick);

    /// <summary>Server: writes what changed after <paramref name="since"/>, when something did.</summary>
    public abstract void Write(NetBufferWriter writer, int slot, uint since);

    /// <summary>Client: reads the fields in <paramref name="mask"/>; 0 says that the component is gone. <paramref name="entity"/> is null when there is none (yet).</summary>
    public abstract void Read(NetBufferReader reader, int slot, Entity entity, ulong mask, in ReplicationReadContext context);

    /// <summary>Client: gives an entity what its slot has, and takes the component away if it has none.</summary>
    public abstract void Apply(int slot, Entity entity);

    /// <summary>Client: moves the blended fields on.</summary>
    public abstract void Interpolate(double renderTick, uint untruncated, double maxExtrapolation);

    /// <summary>Client: forgets what was received to blend.</summary>
    public abstract void ClearInterpolation();
}

/// <inheritdoc/>
internal sealed class ComponentReplicator<T, TCodec> : ComponentReplicator
    where T : unmanaged
    where TCodec : IReplicationCodec<T>
{
    private const int SamplesPerSlot = 16; // half a second and more; the delay is a tenth
    private const int SlotsPerPage = 256;

    private static readonly bool s_isTransform = typeof(T) == typeof(LocalTransform) || typeof(T) == typeof(LocalTransform2D);

    private readonly EntityReplication _owner;
    private readonly int _fields = TCodec.FieldCount;
    private readonly ulong _full = TCodec.FieldCount switch { 0 => 1, 64 => ulong.MaxValue, var count => (1UL << count) - 1 };
    private readonly List<int> _moving = []; // client: slots whose shown value is still on its way to the last one
    private World? _world;
    private Query? _query;
    private T[] _values = [];
    private bool[] _present = [];
    private uint[] _changed = []; // when each field did, slot by slot
    private bool[] _isMoving = [];
    private InterpolationRing[] _rings = [];
    private InterpolationSample<T>[]?[] _samples = []; // by page of slots, SamplesPerSlot each: what is read together lies together

    public ComponentReplicator(EntityReplication owner, int index)
        : base(index, typeof(T).FullName!)
    {
        _owner = owner;
    }

    /// <summary>The last value of a slot; what was captured or received.</summary>
    public ref T Value(int slot) => ref _values[slot];

    public override bool IsPresent(int slot) => _present[slot];

    public override void EnsureSlots(int capacity)
    {
        Array.Resize(ref _values, capacity);
        Array.Resize(ref _present, capacity);
        Array.Resize(ref _changed, capacity * _fields);
        if (TCodec.Interpolated == 0)
            return;
        Array.Resize(ref _rings, capacity);
        Array.Resize(ref _samples, (capacity + SlotsPerPage - 1) / SlotsPerPage);
        Array.Resize(ref _isMoving, capacity);
        _moving.EnsureCapacity(capacity);
    }

    public override void Release(int slot)
    {
        _present[slot] = false;
        _changed.AsSpan(slot * _fields, _fields).Clear();
        Forget(slot);
    }

    private void Forget(int slot)
    {
        if (TCodec.Interpolated == 0)
            return;
        _rings[slot] = default;
        if (_isMoving[slot])
        {
            _isMoving[slot] = false;
            _moving.Remove(slot);
        }
    }

    private Span<InterpolationSample<T>> SamplesOf(int slot) =>
        (_samples[slot / SlotsPerPage] ??= new InterpolationSample<T>[SlotsPerPage * SamplesPerSlot]).AsSpan(slot % SlotsPerPage * SamplesPerSlot, SamplesPerSlot);

    // ---- server ----

    public override void Capture(ulong since, uint tick)
    {
        var world = _owner.World!;
        if (!ReferenceEquals(_world, world))
        {
            _world = world;
            _query = typeof(T) == typeof(Networked) ? world.Query<Networked>() : world.Query<Networked, T>();
        }

        foreach (var chunk in _query!)
        {
            if (!chunk.HasChanged<T>(since) && !chunk.HasChanged<Networked>(since))
                continue;
            var entities = chunk.Entities;
            var networked = chunk.ReadColumn<Networked>();
            var values = ComponentType<T>.IsTag ? default : chunk.ReadColumn<T>();
            for (var row = 0; row < entities.Length; row++)
            {
                var slot = networked[row].Slot;
                if (slot <= 0 || !_owner.IsOf(slot, entities[row]))
                    continue;
                if (!_present[slot])
                {
                    if (s_isTransform && !networked[row].Transform)
                        continue;
                    _present[slot] = true;
                    if (!ComponentType<T>.IsTag)
                        _values[slot] = values[row];
                    _changed.AsSpan(slot * _fields, _fields).Fill(tick);
                    _owner.MarkHad(slot, Index);
                    _owner.MarkChanged(slot, Index, tick);
                    continue;
                }

                if (ComponentType<T>.IsTag)
                    continue;
                ref var value = ref _values[slot];
                var mask = TCodec.Differences(in value, in values[row]);
                if (mask == 0 || (s_isTransform && !networked[row].Transform))
                    continue;
                value = values[row];
                for (var first = slot * _fields; mask != 0; mask &= mask - 1)
                    _changed[first + BitOperations.TrailingZeroCount(mask)] = tick;
                _owner.MarkChanged(slot, Index, tick);
            }
        }
    }

    public override void CaptureRemovals(int slots, uint tick)
    {
        var world = _owner.World!;
        for (var slot = 1; slot < slots; slot++)
        {
            if (!_present[slot] || world.Has<T>(_owner.EntityOf(slot)))
                continue;
            _present[slot] = false;
            _owner.MarkChanged(slot, Index, tick);
        }
    }

    public override void Write(NetBufferWriter writer, int slot, uint since)
    {
        writer.WriteVarUInt32((uint)Index);
        var mask = 0UL;
        if (_present[slot])
        {
            if (_fields == 0)
                mask = 1;
            var changed = _changed.AsSpan(slot * _fields, _fields);
            for (var field = 0; field < changed.Length; field++)
            {
                if (changed[field] > since)
                    mask |= 1UL << field;
            }
        }

        writer.WriteVarUInt64(mask);
        if (mask != 0)
            TCodec.Write(writer, in _values[slot], mask);
    }

    // ---- client ----

    public override void Read(NetBufferReader reader, int slot, Entity entity, ulong mask, in ReplicationReadContext context)
    {
        if ((mask & ~_full) != 0)
            throw new InvalidDataException($"Invalid field mask for {Name}.");
        if (mask == 0)
        {
            _present[slot] = false;
            Forget(slot);
            if (!entity.IsNull && _owner.World!.Has<T>(entity))
                _owner.World!.Remove<T>(entity);
            return;
        }

        var isNew = !_present[slot];
        if (isNew)
        {
            _present[slot] = true;
            _values[slot] = TCodec.Create();
        }

        ref var value = ref _values[slot];
        TCodec.Read(reader, ref value, mask);
        var blended = 0UL;
        if (TCodec.Interpolated != 0)
        {
            _rings[slot].Push(SamplesOf(slot), context.Tick, in value, context.PreviousTick);
            if (!context.ApplyDirectly && !isNew)
            {
                blended = TCodec.Interpolated;
                if ((mask & blended) != 0 && !_isMoving[slot])
                {
                    _isMoving[slot] = true;
                    _moving.Add(slot);
                }
            }
        }

        if (entity.IsNull || (!isNew && (mask & ~blended) == 0))
            return;
        var world = _owner.World!;
        if (!world.Has<T>(entity))
            world.Add(entity, value);
        else if (!ComponentType<T>.IsTag && (mask & ~blended) != 0)
            TCodec.Copy(in value, ref world.Get<T>(entity), mask & ~blended);
    }

    public override void Apply(int slot, Entity entity)
    {
        var world = _owner.World!;
        if (!_present[slot])
        {
            if (!s_isTransform && world.Has<T>(entity))
                world.Remove<T>(entity);
            return;
        }

        if (!world.Has<T>(entity))
            world.Add(entity, _values[slot]);
        else if (!ComponentType<T>.IsTag)
            TCodec.Copy(in _values[slot], ref world.Get<T>(entity), _full);
    }

    public override void Interpolate(double renderTick, uint untruncated, double maxExtrapolation)
    {
        if (TCodec.Interpolated == 0)
            return;
        var world = _owner.World!;
        for (var i = _moving.Count - 1; i >= 0; i--)
        {
            var slot = _moving[i];
            ref readonly var ring = ref _rings[slot];
            var samples = SamplesOf(slot);
            // Known to be unchanged up to the newest snapshot that had the entity, or that had everything that changed.
            var time = new InterpolationTime(renderTick, Math.Max(untruncated, _owner.LastApplied(slot)), maxExtrapolation);
            ring.Sample<T>(samples, in time, out var from, out var to, out var t);
            var entity = _owner.EntityOf(slot);
            if (world.IsAlive(entity) && world.Has<T>(entity))
            {
                TCodec.Blend(in from, in to, t, ref world.Get<T>(entity));
                if (typeof(T) == typeof(LocalTransform))
                    _owner.ApplyCell(slot, entity);
            }

            var newest = ring.NewestTick<T>(samples);
            if (renderTick < newest || time.LatestTick <= newest)
                continue;
            // There, and it stays there until the next change.
            _isMoving[slot] = false;
            _moving[i] = _moving[^1];
            _moving.RemoveAt(_moving.Count - 1);
        }
    }

    public override void ClearInterpolation()
    {
        foreach (var slot in _moving)
        {
            _isMoving[slot] = false;
            _rings[slot] = default;
            if (_owner.World!.IsAlive(_owner.EntityOf(slot)))
                Apply(slot, _owner.EntityOf(slot));
        }

        _moving.Clear();
    }

    /// <summary>Changes the samples before <paramref name="tick"/>, such as to those of another world cell.</summary>
    public void ChangeSamples<TState>(int slot, uint tick, TState state, Func<T, TState, T> change) =>
        _rings[slot].Change(SamplesOf(slot), tick, state, change);
}
