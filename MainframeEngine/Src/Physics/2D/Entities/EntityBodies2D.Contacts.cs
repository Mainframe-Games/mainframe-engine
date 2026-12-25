using System.Numerics;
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
                var (a, b) = (EntityWith(contact.shapeIdA), EntityWith(contact.shapeIdB));
                var isFirst = a == given.Entity;
                _contacts.Add(given.Entity, isFirst ? b : a, HitOf(contact, isFirst));
            }
        }

        _contacts.End(_world,
            static (body, other, hit) => new ContactBegan(body, other) { Position = hit.Position, Normal = hit.Normal, Velocity = hit.Velocity, Impulse = hit.Impulse },
            static (body, other, _) => new ContactEnded(body, other));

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

        _inTriggers.End(_world, static (trigger, other, _) => new TriggerEntered(trigger, other), static (trigger, other, _) => new TriggerExited(trigger, other));
    }

    // As the body of one of the two shapes meets the other.
    private EntityPairs.Hit HitOf(in B2ContactData contact, bool isFirst)
    {
        var points = contact.manifold.points;
        var (at, along, impulse) = (Vector2.Zero, 0f, 0f);
        for (var i = 0; i < contact.manifold.pointCount; i++)
        {
            ref readonly var point = ref points[i];
            at += new Vector2(point.point.X, point.point.Y) / contact.manifold.pointCount;
            along = Math.Min(along, point.normalVelocity); // negative when they come together
            impulse += point.totalNormalImpulse;
        }

        // How they slide has hardly changed since. The normal is from the first to the second.
        var (bodyA, bodyB) = (b2Shape_GetBody(contact.shapeIdA), b2Shape_GetBody(contact.shapeIdB));
        var place = PhysicsSpace2D.ToB2(at);
        var slide = b2Sub(b2Body_GetWorldPointVelocity(bodyA, place), b2Body_GetWorldPointVelocity(bodyB, place));
        var normal = new Vector2(contact.manifold.normal.X, contact.manifold.normal.Y);
        var velocity = new Vector2(slide.X, slide.Y);
        velocity += normal * (-along - Vector2.Dot(velocity, normal));
        var sign = isFirst ? 1f : -1f;
        return new(new(at * _pixelsPerMeter, 0f), new(normal * -sign, 0f), new(velocity * sign * _pixelsPerMeter, 0f), impulse * _pixelsPerMeter);
    }

    private Entity EntityWith(B2ShapeId shape) => _space.EntityOf(b2Shape_GetBody(shape));
}
