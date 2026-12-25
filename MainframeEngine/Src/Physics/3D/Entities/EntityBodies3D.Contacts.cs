using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>What entities touch, as events.</content>
internal sealed unsafe partial class EntityBodies3D
{
    private readonly EntityPairs _contacts = new();
    private readonly EntityPairs _inTriggers = new();
    private readonly Query _triggers;
    private readonly List<int> _reporting = []; // slots of bodies with ReportsContacts
    private bool _reportingChanged;
    private ulong[] _touching = new ulong[32]; // slots

    /// <summary>After the step: tells the systems what began and ended since the last one.</summary>
    public void SendContacts()
    {
        if (_reportingChanged)
        {
            _reportingChanged = false;
            _reporting.Clear();
            for (var slot = 0; slot < _backend.SlotCount; slot++)
            {
                if (_backend.EntityOf(slot) != Entity.Null && _given[slot].Body.ReportsContacts)
                    _reporting.Add(slot);
            }
        }

        _contacts.Begin();
        foreach (var slot in _reporting)
        {
            int count;
            while ((count = _backend.ReadTouching(slot, _touching)) > _touching.Length)
                _touching = new ulong[count * 2];
            AddPairs(_contacts, _backend.EntityOf(slot), count);
        }

        _contacts.End(_world, static (body, other) => new ContactBegan(body, other), static (body, other) => new ContactEnded(body, other));

        _inTriggers.Begin();
        foreach (var chunk in _triggers)
        {
            var triggers = chunk.ReadColumn<Trigger3D>();
            var colliders = chunk.ReadColumn<Collider3D>();
            var entities = chunk.Entities;
            var attached = chunk.Has<Parent>() && chunk.Has<GlobalTransform>();
            for (var row = 0; row < triggers.Length; row++)
            {
                if (attached && chunk.ReadColumn<GlobalTransform>()[row] == default)
                    continue; // spawned since the last propagation: nobody knows yet where it is
                var place = PlaceOf(chunk, row, attached);
                if (ShapeOf(entities[row], colliders[row], place.Scale, convex: false) is not { } shape)
                    continue;
                int count;
                while ((count = _backend.ReadOverlapping(shape, place.Position, place.Rotation, triggers[row].Mask, _touching)) > _touching.Length)
                    _touching = new ulong[count * 2];
                AddPairs(_inTriggers, entities[row], count);
            }
        }

        _inTriggers.End(_world, static (trigger, other) => new TriggerEntered(trigger, other), static (trigger, other) => new TriggerExited(trigger, other));
    }

    private void AddPairs(EntityPairs pairs, Entity of, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var slot = (int)_touching[i];
            var other = _backend.EntityOf(slot);
            pairs.Add(of, other.IsNull ? _backend.NodeOf(slot)?.Entity ?? Entity.Null : other);
        }
    }
}
