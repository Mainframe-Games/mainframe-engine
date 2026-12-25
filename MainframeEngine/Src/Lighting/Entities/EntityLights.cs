using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The light components of one kind (#371): each entity has a <see cref="Light"/> among the world's <see cref="World3D.Lights"/>, written once a frame,
/// so selection, shadows and clusters see no difference to a node's.
/// </summary>
internal sealed class EntityLights<TSource, TLight>
    where TSource : unmanaged, ILightSource<TLight>
    where TLight : Light, new()
{
    private readonly Query _query;
    private readonly EntitySlots<TLight> _slots = new();
    private readonly Action<TLight> _release;
    private LightEnvironment? _lights;

    public EntityLights(World world)
    {
        _query = world.Query<TSource, LocalTransform>();
        _release = light => _lights?.RemoveLight(light);
    }

    public void Gather(World3D world3D)
    {
        if (!ReferenceEquals(_lights, world3D.Lights))
        {
            Clear();
            _lights = world3D.Lights;
        }

        _slots.Begin();
        foreach (var chunk in _query)
        {
            var sources = chunk.ReadColumn<TSource>();
            var entities = chunk.Entities;
            for (var i = 0; i < sources.Length; i++)
            {
                var source = sources[i];
                if (!_slots.Meet(source.Slot, entities[i]))
                {
                    source.Slot = _slots.Give(entities[i], static () => new TLight());
                    chunk.Column<TSource>()[i].Slot = source.Slot;
                    var added = _slots[source.Slot];
                    added.LoggedShadowCaps = default;
                    _lights.AddLight(added);
                }

                source.Write(_slots[source.Slot], EntityPlace.Model(chunk, i, world3D.OriginCell));
            }
        }

        _slots.TakeBack(_release);
    }

    /// <summary>The light of <paramref name="entity"/>, or null.</summary>
    public TLight? LightOf(World world, Entity entity) =>
        world.TryGet<TSource>(entity, out var source) && _slots.IsOf(source.Slot, entity) ? _slots[source.Slot] : null;

    public void Clear() => _slots.Clear(_release);
}
