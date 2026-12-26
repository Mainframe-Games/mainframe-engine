namespace MainframeEngine.Ecs;

/// <summary>On an entity that the engine made to show another one, such as the chunks of a <see cref="Terrain"/>: it goes with that one, and is not part of a saved scene.</summary>
internal struct Generated : ITag
{
    /// <summary>Attaches such an entity to <paramref name="owner"/>. Transforms have to be propagated before it is where it belongs.</summary>
    /// <param name="world">The world of both.</param>
    /// <param name="owner">Whom it shows.</param>
    /// <param name="place">Where it is on the owner.</param>
    /// <param name="look">What it is.</param>
    public static Entity Spawn<T>(World world, Entity owner, in LocalTransform place, in T look)
        where T : unmanaged
    {
        if (!world.Has<GlobalTransform>(owner)) // what is attached follows it
            world.Add(owner, GlobalTransform.Identity);
        var entity = world.Spawn(place, GlobalTransform.Identity, new Parent(owner), look, default(Generated));
        if (world.TryGet<WorldCell>(owner, out var cell)) // without it, what is attached would count from the cell of the origin
            world.Add(entity, cell);
        return entity;
    }

    /// <summary>Takes one away, if it is still there.</summary>
    public static void Despawn(World world, ref Entity entity)
    {
        if (!entity.IsNull && world.IsAlive(entity))
            world.Despawn(entity);
        entity = default;
    }
}
