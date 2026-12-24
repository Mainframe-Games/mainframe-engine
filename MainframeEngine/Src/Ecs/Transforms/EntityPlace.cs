using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Where the entity of a row is in the world, for engine code that runs between two propagations: its own transform, or for one with a
/// <see cref="Parent"/> the global one, which is from the end of the last frame. One that was spawned since then has none yet: it is worked out from those above it.
/// </summary>
internal static class EntityPlace
{
    public static Vector2 In2D(in ChunkView view, int row) => view.Has<Parent>() ? Attached2D(view, row).Origin : view.ReadColumn<LocalTransform2D>()[row].Translation;

    /// <summary>As <see cref="In2D"/>, with rotation and scale.</summary>
    public static Transform2D Transform2D(in ChunkView view, int row) =>
        view.Has<Parent>() ? Attached2D(view, row) : GlobalTransform2D.From(view.ReadColumn<LocalTransform2D>()[row]).Value;

    /// <summary>As <see cref="In3D"/>, with rotation and scale.</summary>
    public static Transform3D Transform3D(in ChunkView view, int row, WorldCell origin)
    {
        var place = (view.Has<Parent>() ? Attached3D(view, row) : GlobalTransform.From(view.ReadColumn<LocalTransform>()[row])).ToTransform3D();
        place.Origin += CellOffset(view, row, origin);
        return place;
    }

    /// <summary>In metres from the middle of <paramref name="origin"/>, the <see cref="World3D.OriginCell"/> of a world (docs/engine/transforms.md#cells).</summary>
    public static Vector3 In3D(in ChunkView view, int row, WorldCell origin)
    {
        var place = view.Has<Parent>() ? Attached3D(view, row).Translation : view.ReadColumn<LocalTransform>()[row].Translation;
        return place + CellOffset(view, row, origin);
    }

    /// <summary>The model matrix, in the same coordinates as <see cref="In3D"/>. Call it after the propagation.</summary>
    public static Matrix4x4 Model(in ChunkView view, int row, WorldCell origin)
    {
        var global = view.Has<GlobalTransform>() ? view.ReadColumn<GlobalTransform>()[row] : GlobalTransform.From(view.ReadColumn<LocalTransform>()[row]);
        var model = global.ToTransform3D().ToMatrix4x4();
        model.Translation += CellOffset(view, row, origin);
        return model;
    }

    /// <summary>As <see cref="Model(in ChunkView, int, WorldCell)"/>, for any entity; false without a place.</summary>
    public static bool TryModel(World world, Entity entity, WorldCell origin, out Matrix4x4 model)
    {
        var has = TryPlace(world, entity, origin, out var place);
        model = has ? place.ToMatrix4x4() : default;
        return has;
    }

    /// <summary>As <see cref="TryModel"/>, as a transform.</summary>
    public static bool TryPlace(World world, Entity entity, WorldCell origin, out Transform3D place)
    {
        place = default;
        if ((!world.TryGet<GlobalTransform>(entity, out var global) || global == default) && !TryNext(world, entity, out global, out _, drawn: false))
            return false;

        place = global.ToTransform3D();
        world.TryGet<WorldCell>(entity, out var cell);
        place.Origin += cell.RelativeTo(origin);
        return true;
    }

    /// <summary>Whether a body is between two points, other than the one <paramref name="entity"/> is or is on.</summary>
    public static bool IsBlocked(World world, Entity entity, PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to, uint mask)
    {
        while (!world.Has<Body3D>(entity) && !world.Has<Character3D>(entity) && world.TryGet<Parent>(entity, out var parent))
            entity = parent.Value;
        return space.RayCast(from, to, out _, mask, entity, hitFromInside: false);
    }

    /// <summary>
    /// Where the next propagation will put an entity, from the <see cref="LocalTransform"/>s as they are now, with a body between its last two steps. In the coordinates of
    /// the <paramref name="cell"/> it finds.
    /// </summary>
    /// <param name="drawn">False for where the physics has it, in a fixed step.</param>
    public static bool TryNext(World world, Entity entity, out GlobalTransform place, out WorldCell cell, bool drawn = true)
    {
        (place, cell) = (GlobalTransform.Identity, default);
        if (!world.Has<LocalTransform>(entity))
            return false;
        while (world.TryGet<LocalTransform>(entity, out var local))
        {
            var attached = world.TryGet<Parent>(entity, out var parent) && !parent.Value.IsNull;
            if (drawn && !attached && world.BodiesMovedSince != 0 && world.TryGet<BodyVelocity3D>(entity, out var velocity) && velocity.Moved)
                local = velocity.Between(local, world.StepFraction);
            place = GlobalTransform.From(local) * place;
            if (attached)
            {
                entity = parent.Value;
                continue;
            }

            if (world.TryGet<WorldCell>(entity, out var found))
                cell = found;
            break;
        }

        return true;
    }

    private static Transform2D Attached2D(in ChunkView view, int row)
    {
        if (view.Has<GlobalTransform2D>() && view.ReadColumn<GlobalTransform2D>()[row].Value is var known && known != default)
            return known;
        return Next2D(view.Chunk.Archetype.World, view.Entities[row], drawn: false);
    }

    /// <summary>Where the next propagation will put an entity on the canvas, from the <see cref="LocalTransform2D"/>s as they are now, with a body between its last two steps.</summary>
    /// <param name="world">The world.</param>
    /// <param name="entity">The entity.</param>
    /// <param name="drawn">False for where the physics has it, in a fixed step.</param>
    public static Transform2D Next2D(World world, Entity entity, bool drawn = true)
    {
        var place = MainframeEngine.Transform2D.Identity;
        while (world.TryGet<LocalTransform2D>(entity, out var local))
        {
            var attached = world.TryGet<Parent>(entity, out var parent);
            if (drawn && !attached && world.Bodies2DMovedSince != 0 && world.TryGet<BodyVelocity2D>(entity, out var velocity) && velocity.Moved)
                local = velocity.Between(local, world.StepFraction);
            place = GlobalTransform2D.From(local).Value * place;
            if (!attached)
                break;
            entity = parent.Value;
        }

        return place;
    }

    private static GlobalTransform Attached3D(in ChunkView view, int row)
    {
        if (view.Has<GlobalTransform>() && view.ReadColumn<GlobalTransform>()[row] is var known && known != default)
            return known;
        TryNext(view.Chunk.Archetype.World, view.Entities[row], out var place, out _, drawn: false);
        return place;
    }

    /// <summary>From the middle of <paramref name="origin"/> to the middle of the entity's cell: (0, 0, 0) without a <see cref="WorldCell"/>.</summary>
    public static Vector3 CellOffset(in ChunkView view, int row, WorldCell origin) =>
        (view.Has<WorldCell>() ? view.ReadColumn<WorldCell>()[row] : default).RelativeTo(origin);
}
