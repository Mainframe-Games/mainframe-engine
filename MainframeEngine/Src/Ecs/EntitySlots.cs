namespace MainframeEngine.Ecs;

/// <summary>
/// What the engine keeps on the managed heap for an entity (a path, a voice, a particle simulation), by a number in its component. A slot knows its entity, so a
/// copy of the component does not share it, and the slots of entities that a step no longer meets come back. The objects stay for the
/// next entity.
/// </summary>
/// <typeparam name="T">The object.</typeparam>
internal sealed class EntitySlots<T>
    where T : class
{
    private readonly Stack<int> _free = new();
    private Slot[] _slots = new Slot[16];
    private int _count = 1; // slot 0 is none
    private uint _step;

    private struct Slot
    {
        public T? Value;
        public Entity Owner;
        public uint Seen;
    }

    /// <summary>The highest slot there has been, for <see cref="Find"/>.</summary>
    public int Last => _count - 1;

    /// <summary>Slots that belong to an entity.</summary>
    public int InUse => _count - 1 - _free.Count;

    /// <summary>The object of a slot that <see cref="Meet"/> or <see cref="Give"/> has returned true or a number for.</summary>
    public T this[int slot] => _slots[slot].Value!;

    /// <summary>The object of <paramref name="slot"/> while it belongs to an entity; null otherwise.</summary>
    public T? Find(int slot) => slot > 0 && slot < _count && _slots[slot].Owner != Entity.Null ? _slots[slot].Value : null;

    /// <summary>Whether <paramref name="slot"/> belongs to <paramref name="owner"/>, in or between steps.</summary>
    public bool IsOf(int slot, Entity owner) => slot > 0 && slot < _count && _slots[slot].Owner == owner;

    /// <summary>Starts a step: every slot is unseen.</summary>
    public void Begin() => _step++;

    /// <summary>Whether <paramref name="slot"/> belongs to <paramref name="owner"/>; it is seen if so.</summary>
    public bool Meet(int slot, Entity owner)
    {
        if (slot <= 0 || slot >= _count || _slots[slot].Owner != owner)
            return false;
        _slots[slot].Seen = _step;
        return true;
    }

    /// <summary>Gives <paramref name="owner"/> a slot, seen in this step, with an object that may be a former entity's.</summary>
    /// <param name="owner">The entity.</param>
    /// <param name="create">Makes an object when there is none.</param>
    /// <param name="made">The object, when it is there already.</param>
    public int Give(Entity owner, Func<T> create, T? made = null)
    {
        if (!_free.TryPop(out var index))
        {
            index = _count++;
            if (index == _slots.Length)
                Array.Resize(ref _slots, _slots.Length * 2);
        }

        ref var slot = ref _slots[index];
        slot.Value = made ?? slot.Value ?? create();
        slot.Owner = owner;
        slot.Seen = _step;
        return index;
    }

    /// <summary>Takes a slot back.</summary>
    public void Free(int slot)
    {
        _slots[slot].Owner = Entity.Null;
        _free.Push(slot);
    }

    /// <summary>Takes back the slots this step did not see.</summary>
    /// <param name="release">Called with the object of each.</param>
    public void TakeBack(Action<T>? release = null)
    {
        for (var i = 1; i < _count; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Owner == Entity.Null || slot.Seen == _step)
                continue;
            release?.Invoke(slot.Value!);
            Free(i);
        }
    }

    /// <summary>Takes back every slot.</summary>
    /// <param name="release">Called with the object of each that belonged to an entity.</param>
    public void Clear(Action<T>? release = null)
    {
        Begin();
        TakeBack(release);
    }
}
