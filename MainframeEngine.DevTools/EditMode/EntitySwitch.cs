using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>
/// Takes an entity out of the game, with what is attached to it, and puts it back. Meanwhile it is alive without a single component, so that it is the same entity to everything
/// that refers to it when it comes back.
/// </summary>
internal sealed class EntitySwitch(World world, Entity entity)
{
    // Of each world those that are out, which no list shows.
    private static readonly ConditionalWeakTable<World, HashSet<Entity>> s_hidden = [];

    private EntityCopy? _taken;

    public World World => world;

    public Entity Entity => entity;

    public static bool IsHidden(World world, Entity entity) => s_hidden.TryGetValue(world, out var hidden) && hidden.Contains(entity);

    /// <summary>How it was when it was taken out; null while it is in the game.</summary>
    public EntityCopy? Taken => _taken;

    public bool Hide()
    {
        if (!world.IsAlive(entity) || _taken is not null)
            return false;
        _taken = new EntityCopy(world, entity, exact: true);
        var hidden = s_hidden.GetOrCreateValue(world);
        foreach (var it in _taken.Sources)
        {
            foreach (var id in world.Locate(it, out _).Archetype.Ids.ToArray())
                world.Remove(it, id);
            hidden.Add(it);
        }

        return true;
    }

    public bool Show()
    {
        if (_taken is not { } taken || !taken.Sources.All(world.IsAlive))
            return false;
        s_hidden.GetOrCreateValue(world).ExceptWith(taken.Sources);
        _taken = null;
        taken.Restore(world);
        return true;
    }

    /// <summary>It does not come back.</summary>
    public void Despawn()
    {
        if (_taken is not { } taken)
            return;
        s_hidden.GetOrCreateValue(world).ExceptWith(taken.Sources);
        foreach (var it in taken.Sources)
        {
            if (world.IsAlive(it))
                world.Despawn(it);
        }
    }
}
