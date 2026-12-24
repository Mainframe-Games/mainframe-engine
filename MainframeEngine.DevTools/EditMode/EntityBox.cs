using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>The box around an entity and what is attached to it.</summary>
internal static class EntityBox
{
    // Of a city's root not every house is asked: the box is drawn each frame.
    private const int MostEntities = 2000;

    [ThreadStatic]
    private static Stack<Entity>? s_open;

    /// <summary>Where an entity is, and the box around its meshes and those attached to it, in its own space; an empty box without any. False without a place in 3D.</summary>
    public static bool TryGet(World world, Entity entity, WorldCell origin, out Matrix4x4 place, out Aabb box)
    {
        (place, box) = (default, Aabb.Empty);
        if (entity.IsNull || !world.IsAlive(entity) || !EntityPlace.TryModel(world, entity, origin, out place))
            return false;
        var turned = Matrix4x4.Invert(place, out var toLocal); // not when it is scaled to nothing
        if (!turned)
            return true;
        var open = s_open ??= new Stack<Entity>();
        open.Clear();
        open.Push(entity);
        for (var left = MostEntities; left > 0 && open.TryPop(out var next); left--)
        {
            if (!world.IsAlive(next))
                continue;
            if (BoundsOf(world, next) is { IsEmpty: false } bounds)
            {
                if (next == entity)
                    box = box.Merge(bounds);
                else if (EntityPlace.TryModel(world, next, origin, out var its))
                    box = box.Merge(bounds.Transform(its * toLocal));
            }

            foreach (var child in world.Hierarchy.ChildrenOf(next))
                open.Push(child);
        }

        return true;
    }

    private static Aabb BoundsOf(World world, Entity entity)
    {
        if (world.TryGet<MeshInstance>(entity, out var mesh) && mesh.Mesh.Value is { } its)
            return its.Bounds;
        if (world.TryGet<MultiMeshInstance>(entity, out var many) && many.Instances.Value is { } instances)
            return instances.GetAabb();
        return Aabb.Empty;
    }

    /// <summary>Draws the edges of the box, or a cross where there is none.</summary>
    public static void Draw(GizmoDrawList gizmos, in Matrix4x4 place, in Aabb box, PerspectiveCamera camera, Vector4 color, float width)
    {
        if (box.IsEmpty)
        {
            var size = MathF.Max(0.02f, Vector3.Distance(camera.Position, place.Translation) * 0.03f);
            var at = place.Translation;
            gizmos.Line(at - (Vector3.UnitX * size), at + (Vector3.UnitX * size), color, width);
            gizmos.Line(at - (Vector3.UnitY * size), at + (Vector3.UnitY * size), color, width);
            gizmos.Line(at - (Vector3.UnitZ * size), at + (Vector3.UnitZ * size), color, width);
            return;
        }

        // A corner is a number of three bits, one for each axis; an edge joins two that differ in one.
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var i = 0; i < corners.Length; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? box.Min.X : box.Max.X, (i & 2) == 0 ? box.Min.Y : box.Max.Y, (i & 4) == 0 ? box.Min.Z : box.Max.Z);
            corners[i] = Vector3.Transform(corner, place);
        }

        for (var i = 0; i < corners.Length; i++)
        {
            for (var axis = 1; axis < corners.Length; axis <<= 1)
            {
                if ((i & axis) == 0)
                    gizmos.Line(corners[i], corners[i | axis], color, width);
            }
        }
    }
}
