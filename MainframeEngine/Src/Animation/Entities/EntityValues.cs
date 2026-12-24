using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Serialization;

namespace MainframeEngine.Ecs
{
    /// <summary>A field of one entity's component as floats, which a <see cref="ValueTrack"/> or <see cref="BezierTrack"/> writes (docs/animation/entities.md#values).</summary>
    internal abstract class EntityValue(Entity entity, string property)
    {
        public const int MaxComponents = 16;

        public Entity Entity { get; } = entity;

        /// <summary>What the track calls it.</summary>
        public string Property { get; } = property;

        public abstract int Components { get; }

        /// <summary>It changes only at keys, as a bool or an enum does.</summary>
        public abstract bool Discrete { get; }

        /// <summary>Reads the field; false when the entity or its component is gone.</summary>
        public abstract bool Read(Span<float> into);

        /// <summary>Writes the field when it is another value. On any thread, while no other uses the component.</summary>
        public abstract void Write(ReadOnlySpan<float> value);

        /// <summary>
        /// Finds <paramref name="property"/> on an entity: <c>OmniLightSource.Energy</c>, or <c>Energy</c> when one of its components has such a field, with
        /// <c>:x</c> or <c>:a</c> for one float of it. <c>Position</c>, <c>RotationDegrees</c> and <c>SkewDegrees</c> are the place, as nodes call it.
        /// </summary>
        /// <param name="world">The world.</param>
        /// <param name="entity">A living entity.</param>
        /// <param name="property">What the track calls it.</param>
        /// <param name="known">Those found so far for the same animator.</param>
        /// <param name="problem">Why there is none.</param>
        public static EntityValue? Find(World world, Entity entity, string property, IEnumerable<EntityValue> known, out string? problem)
        {
            var colon = property.IndexOf(':');
            var path = colon < 0 ? property : property[..colon];
            var part = -1;
            if (colon >= 0 && !AnimationValueOps.TryParseComponent(property.AsSpan(colon + 1), out part))
            {
                problem = $"unknown component '{property[(colon + 1)..]}'";
                return null;
            }

            if (Place(world, entity, property, path, part, known) is { } place)
            {
                problem = null;
                return place;
            }

            var dot = path.IndexOf('.');
            var field = path[(dot + 1)..];
            var archetype = world.Locate(entity, out _).Archetype;
            var found = ComponentSchemas.All.Where(schema => archetype.ColumnOf(schema.Component) >= 0 && (dot < 0 || path.AsSpan(0, dot).SequenceEqual(schema.Name)) && schema.HasField(field)).ToList();
            if (found.Count != 1)
            {
                problem = found.Count == 0
                    ? "the entity has no component with this field"
                    : $"several components have this field; write one of {string.Join(", ", found.Select(schema => $"{schema.Name}.{field}"))}";
                return null;
            }

            var value = found[0].Bind(world, entity, property, field, part);
            problem = value is null ? "values of its type cannot be animated" : null;
            return value;
        }

        private static EntityValue? Place(World world, Entity entity, string property, string path, int part, IEnumerable<EntityValue> known)
        {
            if (world.Has<LocalTransform>(entity))
            {
                return path switch
                {
                    "Position" => Schema<LocalTransform>().Bind(world, entity, property, nameof(LocalTransform.Translation), part),
                    "RotationDegrees" => new TurnedValue(world, entity, property, part, known.OfType<TurnedValue>().FirstOrDefault(other => other.Entity == entity)),
                    _ => null,
                };
            }

            if (!world.Has<LocalTransform2D>(entity))
                return null;
            return path switch
            {
                "Position" => Schema<LocalTransform2D>().Bind(world, entity, property, nameof(LocalTransform2D.Translation), part),
                "RotationDegrees" when part < 0 => new DegreesValue(world, entity, property, skew: false),
                "SkewDegrees" when part < 0 => new DegreesValue(world, entity, property, skew: true),
                _ => null,
            };
        }

        private static ComponentSchema Schema<T>() => ComponentSchemas.Find(typeof(T))!;
    }

    /// <summary>A field, by the code that the generator wrote for scene files.</summary>
    internal sealed class EntityValue<T>(World world, Entity entity, string property, FieldFloats<T> floats) : EntityValue(entity, property)
        where T : unmanaged
    {
        public override int Components => floats.Components;

        public override bool Discrete => floats.Discrete;

        public override bool Read(Span<float> into)
        {
            if (!world.TryGet<T>(Entity, out var component))
                return false;
            floats.Read(component, into);
            return true;
        }

        [SkipLocalsInit]
        public override void Write(ReadOnlySpan<float> value)
        {
            Span<float> now = stackalloc float[MaxComponents];
            now = now[..floats.Components];
            if (Read(now) && !value.SequenceEqual(now))
                floats.Write(ref world.Get<T>(Entity), value);
        }
    }

    /// <summary>The rotation of a <see cref="LocalTransform"/> in degrees about each axis. The angles are kept, as a node keeps them: those worked out from a rotation may be others.</summary>
    internal sealed class TurnedValue : EntityValue
    {
        private readonly World _world;
        private readonly int _part;
        private readonly float[] _degrees; // shared by the tracks of one axis each

        public TurnedValue(World world, Entity entity, string property, int part, TurnedValue? other)
            : base(entity, property)
        {
            (_world, _part) = (world, part);
            _degrees = other?._degrees ?? new float[3];
            if (other is null)
                EulerAngles.FromQuaternion(world.Read<LocalTransform>(entity).Rotation).CopyTo(_degrees);
        }

        public override int Components => _part < 0 ? 3 : 1;

        public override bool Discrete => false;

        public override bool Read(Span<float> into)
        {
            Part.CopyTo(into);
            return _world.TryGet<LocalTransform>(Entity, out _);
        }

        public override void Write(ReadOnlySpan<float> value)
        {
            value.CopyTo(Part);
            var rotation = EulerAngles.ToQuaternion(new Vector3(_degrees));
            if (_world.TryGet<LocalTransform>(Entity, out var place) && place.Rotation != rotation)
                _world.Get<LocalTransform>(Entity).Rotation = rotation;
        }

        private Span<float> Part => _part < 0 ? _degrees : _degrees.AsSpan(_part, 1);
    }

    /// <summary>The rotation or skew of a <see cref="LocalTransform2D"/> in degrees.</summary>
    internal sealed class DegreesValue(World world, Entity entity, string property, bool skew) : EntityValue(entity, property)
    {
        public override int Components => 1;

        public override bool Discrete => false;

        public override bool Read(Span<float> into)
        {
            var there = world.TryGet<LocalTransform2D>(Entity, out var place);
            into[0] = float.RadiansToDegrees(skew ? place.Skew : place.Rotation);
            return there;
        }

        public override void Write(ReadOnlySpan<float> value)
        {
            var radians = float.DegreesToRadians(value[0]);
            if (!world.TryGet<LocalTransform2D>(Entity, out var place) || (skew ? place.Skew : place.Rotation) == radians)
                return;
            ref var written = ref world.Get<LocalTransform2D>(Entity);
            (skew ? ref written.Skew : ref written.Rotation) = radians;
        }
    }

    /// <summary>Samples the value tracks of one clip, or of two with a weight between them, into fields of components. As <see cref="PoseMixer"/> does for bones.</summary>
    internal sealed class ValueMixer
    {
        private sealed class Slot(EntityValue value)
        {
            public readonly EntityValue Value = value;
            public readonly float[] From = new float[value.Components];
            public readonly float[] To = new float[value.Components];
            public readonly float[] Base = new float[value.Components];
            public readonly float[] Snapshot = new float[value.Components];
            public bool HasSnapshot;
            public byte Flags;
        }

        private readonly List<Slot> _slots = [];

        /// <summary>The slot of the field that a track writes; −1, with the reason, when it cannot.</summary>
        public int SlotFor(World world, Entity entity, AnimationTrack track, out string? problem)
        {
            var property = track is ValueTrack value ? value.Property : ((BezierTrack)track).Property;
            var components = track is ValueTrack values ? values.Components : 1;
            var index = _slots.FindIndex(slot => slot.Value.Entity == entity && slot.Value.Property == property);
            problem = null;
            var found = index >= 0 ? _slots[index].Value : EntityValue.Find(world, entity, property, _slots.Select(static slot => slot.Value), out problem);
            if (found is null)
                return -1;

            if (found.Components != components || components > EntityValue.MaxComponents)
            {
                problem = $"it has {components} float(s) per key, the field {found.Components}";
                return -1;
            }

            if (index >= 0)
                return index;
            _slots.Add(new Slot(found));
            return _slots.Count - 1;
        }

        /// <summary>What fields go to that only the outgoing clip animates: what they hold now.</summary>
        public void CaptureBases()
        {
            foreach (var slot in _slots)
                slot.Value.Read(slot.Base);
        }

        /// <summary>What the fields hold now: the outgoing side of a crossfade that starts during one.</summary>
        public void CaptureSnapshot()
        {
            foreach (var slot in _slots)
                slot.HasSnapshot = slot.Value.Read(slot.Snapshot);
        }

        /// <summary>Writes the fields. On any thread, while no other uses these components.</summary>
        [SkipLocalsInit]
        public void Run(in PoseMixer.Layer from, in PoseMixer.Layer to, bool blends, bool fromSnapshot, float weight)
        {
            foreach (var slot in _slots)
            {
                slot.Flags = 0;
                if (!fromSnapshot || !slot.HasSnapshot)
                    continue;
                slot.Snapshot.CopyTo(slot.From, 0);
                slot.Flags = PoseMixer.HasFrom;
            }

            Sample(from, to: false);
            Sample(to, to: true);
            Span<float> mixed = stackalloc float[EntityValue.MaxComponents];
            foreach (var slot in _slots)
            {
                var hasTo = (slot.Flags & PoseMixer.HasTo) != 0;
                var hasFrom = (slot.Flags & PoseMixer.HasFrom) != 0;
                if (!hasTo && !(hasFrom && blends))
                    continue;
                var goal = hasTo ? slot.To : slot.Base;
                if (!hasFrom)
                {
                    slot.Value.Write(goal);
                }
                else if (slot.Value.Discrete)
                {
                    slot.Value.Write(weight < 0.5f ? slot.From : goal);
                }
                else
                {
                    for (var i = 0; i < goal.Length; i++)
                        mixed[i] = weight >= 1f ? goal[i] : slot.From[i] + ((goal[i] - slot.From[i]) * weight);
                    slot.Value.Write(mixed[..goal.Length]);
                }
            }
        }

        private void Sample(in PoseMixer.Layer layer, bool to)
        {
            foreach (ref var track in layer.Tracks.AsSpan())
            {
                if (!track.Track.Enabled)
                    continue;
                var slot = _slots[track.Slot];
                var into = to ? slot.To : slot.From;
                if (track.Track is ValueTrack value)
                {
                    if (!value.Sample(layer.Time, ref track.Cursor, layer.Length, layer.Loops, slot.Value.Discrete, into))
                        continue;
                }
                else
                {
                    into[0] = ((BezierTrack)track.Track).Sample(layer.Time, ref track.Cursor);
                }

                slot.Flags |= to ? PoseMixer.HasTo : PoseMixer.HasFrom;
            }
        }
    }
}

namespace MainframeEngine.Serialization
{
    /// <summary>A field of a struct as floats.</summary>
    /// <typeparam name="T">The struct.</typeparam>
    internal abstract class FieldFloats<T>
        where T : struct
    {
        public abstract int Components { get; }

        public abstract bool Discrete { get; }

        public abstract void Read(in T source, Span<float> into);

        public abstract void Write(ref T target, ReadOnlySpan<float> value);
    }

    /// <inheritdoc cref="FieldFloats{T}"/>
    /// <typeparam name="T">The struct.</typeparam>
    /// <typeparam name="TValue">The type of the field.</typeparam>
    /// <param name="get">Reads the field.</param>
    /// <param name="set">Writes it.</param>
    /// <param name="ops">Its values as floats.</param>
    /// <param name="part">Which float of it; −1 for all.</param>
    internal sealed class FieldFloats<T, TValue>(ComponentField<T, TValue>.Getter get, ComponentField<T, TValue>.Setter set, IAnimationValueOps<TValue> ops, int part) : FieldFloats<T>
        where T : struct
    {
        public override int Components => part < 0 ? ops.Components : 1;

        public override bool Discrete => ops.Discrete;

        public override void Read(in T source, Span<float> into)
        {
            if (part < 0)
            {
                ops.Unpack(get(source), into);
                return;
            }

            Span<float> all = stackalloc float[ops.Components];
            ops.Unpack(get(source), all);
            into[0] = all[part];
        }

        public override void Write(ref T target, ReadOnlySpan<float> value)
        {
            if (part < 0)
            {
                set(ref target, ops.Pack(value));
                return;
            }

            Span<float> all = stackalloc float[ops.Components];
            ops.Unpack(get(target), all);
            all[part] = value[0];
            set(ref target, ops.Pack(all));
        }
    }
}
