using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// Where the simulation of a <see cref="PhysicsSpace3D"/> has to be precise: in the middle of the <see cref="StreamingSource"/>s, or without any at the camera. It
/// asks the components and not the viewport, so that a run without a window moves the origin in the same step.
/// </summary>
internal sealed class PhysicsFocus3D(World world, float reach)
{
    private readonly Query _sources = world.Query<StreamingSource, LocalTransform>();
    private readonly Query _cameras = world.QueryBuilder().With<CameraView>().With<LocalTransform>().Without<RendersTo>().Build();

    /// <summary>Whether the focus is further than the reach from the middle of <paramref name="origin"/> on some axis.</summary>
    /// <param name="origin">The origin now.</param>
    /// <param name="better">The cell the focus is in.</param>
    public bool IsBeyond(WorldCell origin, out WorldCell better)
    {
        better = origin;
        if (reach == 0f || (!TrySources(origin, out var focus) && !TryCamera(origin, out focus)))
            return false;
        var away = Vector3.Abs(focus);
        if (!(MathF.Max(away.X, MathF.Max(away.Y, away.Z)) > reach))
            return false;
        better = new WorldPosition(origin, focus).Normalized().Cell;
        return better != origin;
    }

    private bool TrySources(WorldCell origin, out Vector3 focus)
    {
        var (least, most) = (new Vector3(float.PositiveInfinity), new Vector3(float.NegativeInfinity));
        foreach (var chunk in _sources)
        {
            for (var row = 0; row < chunk.Count; row++)
            {
                var place = EntityPlace.In3D(chunk, row, origin);
                least = Vector3.Min(least, place);
                most = Vector3.Max(most, place);
            }
        }

        focus = (least + most) / 2f;
        return least.X <= most.X;
    }

    private bool TryCamera(WorldCell origin, out Vector3 focus)
    {
        (var found, focus) = (false, Vector3.Zero);
        var priority = 0;
        foreach (var chunk in _cameras)
        {
            var views = chunk.ReadColumn<CameraView>();
            for (var row = 0; row < views.Length; row++)
            {
                if (!views[row].Enabled || (found && views[row].Priority <= priority))
                    continue;
                (found, priority) = (true, views[row].Priority);
                focus = EntityPlace.In3D(chunk, row, origin);
            }
        }

        return found;
    }
}
