using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Where the entity of a row is in the world, for engine code that runs between two propagations: its own transform, or for one with a
/// <see cref="Parent"/> the global one, which is from the end of the last frame.
/// </summary>
internal static class EntityPlace
{
    public static Vector2 In2D(in ChunkView view, int row) => view.Has<Parent>() && view.Has<GlobalTransform2D>()
        ? view.ReadColumn<GlobalTransform2D>()[row].Value.Origin
        : view.ReadColumn<LocalTransform2D>()[row].Translation;

    public static Vector3 In3D(in ChunkView view, int row) => view.Has<Parent>() && view.Has<GlobalTransform>()
        ? view.ReadColumn<GlobalTransform>()[row].Translation
        : view.ReadColumn<LocalTransform>()[row].Translation;
}
