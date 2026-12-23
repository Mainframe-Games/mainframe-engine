using Box2D.NET;
using MainframeEngine.Ecs;
using static Box2D.NET.B2Bodies;
using static Box2D.NET.B2MathFunction;
using static Box2D.NET.B2Shapes;

namespace MainframeEngine;

/// <content>What entities touch, as events.</content>
internal sealed unsafe partial class EntityBodies2D
{
    private readonly EntityPairs _contacts = new();
    private readonly EntityPairs _inTriggers = new();
    private readonly Query _triggers;
    private readonly List<int> _reporting = []; // slots of bodies with ReportsContacts
    private bool _reportingChanged;
    private B2ContactData[] _touching = new B2ContactData[16];

    /// <summary>After the step: tells the systems what began and ended since the last one.</summary>
    public void SendContacts()
    {
        if (_reportingChanged)
        {
            _reportingChanged = false;
            _reporting.Clear();
            for (var slot = 0; slot < _slots; slot++)
            {
                if (!_given[slot].Entity.IsNull && _given[slot].Body.ReportsContacts)
                    _reporting.Add(slot);
            }
        }

        _contacts.Begin();
        foreach (var slot in _reporting)
        {
            ref readonly var given = ref _given[slot];
            var capacity = b2Body_GetContactCapacity(given.Id);
            if (capacity > _touching.Length)
                _touching = new B2ContactData[Math.Max(capacity, _touching.Length * 2)];
            var count = b2Body_GetContactData(given.Id, _touching, _touching.Length);
            for (var i = 0; i < count; i++)
            {
                ref readonly var contact = ref _touching[i];
                if (contact.manifold.pointCount == 0)
                    continue;
                _contacts.Add(given.Entity, EntityWith(contact.shapeIdA)); // one of the two is the body's own, which is no pair
                _contacts.Add(given.Entity, EntityWith(contact.shapeIdB));
            }
        }

        _contacts.End(_world, static (body, other) => new ContactBegan(body, other), static (body, other) => new ContactEnded(body, other));

        _inTriggers.Begin();
        foreach (var chunk in _triggers)
        {
            var triggers = chunk.ReadColumn<Trigger2D>();
            var colliders = chunk.ReadColumn<Collider2D>();
            var entities = chunk.Entities;
            var attached = chunk.Has<Parent>() && chunk.Has<GlobalTransform2D>();
            for (var row = 0; row < triggers.Length; row++)
            {
                if (attached && chunk.ReadColumn<GlobalTransform2D>()[row].Value == default)
                    continue; // spawned since the last propagation: nobody knows yet where it is
                var place = PlaceOf(chunk, row, attached);
                if (ShapesOf(entities[row], colliders[row], place.Scale, convex: false) is not { } shapes)
                    continue;
                foreach (ref readonly var geometry in shapes.AsSpan())
                {
                    var proxy = geometry.MakeProxy(ToBox(place.Position), b2MakeRot(place.Rotation));
                    foreach (var shape in SpaceQuery2D.Own.Overlap(_space.Box2D, proxy, triggers[row].Mask, exclude: default))
                        _inTriggers.Add(entities[row], EntityWith(shape));
                }
            }
        }

        _inTriggers.End(_world, static (trigger, other) => new TriggerEntered(trigger, other), static (trigger, other) => new TriggerExited(trigger, other));
    }

    private Entity EntityWith(B2ShapeId shape)
    {
        var body = b2Shape_GetBody(shape);
        var entity = _space.EntityOf(body);
        return entity.IsNull ? PhysicsSpace2D.NodeOf(body)?.Entity ?? Entity.Null : entity;
    }
}
