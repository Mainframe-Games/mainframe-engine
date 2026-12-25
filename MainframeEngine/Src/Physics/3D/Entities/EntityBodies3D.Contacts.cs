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
    private JoltTouch[] _touching = new JoltTouch[32];
    private ulong[] _overlapping = new ulong[32]; // slots

    /// <summary>What touches the bodies with ReportsContacts since the last step, how it moves in it.</summary>
    public ReadOnlySpan<EntityPairs.Pair> Touching => _contacts.Now;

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
                _touching = new JoltTouch[count * 2];
            var entity = _backend.EntityOf(slot);
            foreach (ref readonly var touch in _touching.AsSpan(0, count))
                _contacts.Add(entity, _backend.EntityOf((int)touch.UserData), new(touch.Position - _space.FromWorld, touch.Normal, touch.Velocity, touch.Impulse));
        }

        _contacts.End(_world,
            static (body, other, hit) => new ContactBegan(body, other) { Position = hit.Position, Normal = hit.Normal, Velocity = hit.Velocity, Impulse = hit.Impulse },
            static (body, other, _) => new ContactEnded(body, other));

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
                while ((count = _backend.ReadOverlapping(shape, place.Position, place.Rotation, triggers[row].Mask, _overlapping)) > _overlapping.Length)
                    _overlapping = new ulong[count * 2];
                foreach (var slot in _overlapping.AsSpan(0, count))
                    _inTriggers.Add(entities[row], _backend.EntityOf((int)slot));
            }
        }

        _inTriggers.End(_world, static (trigger, other, _) => new TriggerEntered(trigger, other), static (trigger, other, _) => new TriggerExited(trigger, other));
    }
}
