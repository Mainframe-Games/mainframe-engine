using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>Moves the sun and the moon of the <see cref="DayCycle"/> of a world, before its transforms are worked out.</summary>
internal sealed class DayCycles(World world)
{
    private readonly Query _query = world.Query<DayCycle>();

    /// <param name="environment">What the world is rendered with.</param>
    /// <param name="delta">Seconds since the last frame; 0 while the game is paused.</param>
    public void Advance(SceneEnvironment? environment, double delta)
    {
        foreach (var chunk in _query)
        {
            foreach (ref var cycle in chunk.Column<DayCycle>())
            {
                cycle.Advance(delta);
                if (!cycle.IsDue())
                    continue;
                var lights = cycle.Step(environment);
                if (TryLight(cycle.Sun))
                {
                    ref var sun = ref world.Get<DirectionalLightSource>(cycle.Sun);
                    (sun.Color, sun.Energy, sun.SkyIlluminance, sun.Shadow.Casts) = (lights.SunColor, lights.SunEnergy, lights.SkyIlluminance, lights.SunCasts);
                    world.Get<LocalTransform>(cycle.Sun).Rotation = lights.SunTurn;
                }

                if (TryLight(cycle.Moon))
                {
                    ref var moon = ref world.Get<DirectionalLightSource>(cycle.Moon);
                    (moon.Color, moon.Energy, moon.Shadow.Casts) = (lights.MoonColor, lights.MoonEnergy, !lights.SunCasts);
                    world.Get<LocalTransform>(cycle.Moon).Rotation = lights.MoonTurn;
                }
            }
        }
    }

    /// <summary>The sun's light, and how often it moved; false without a cycle.</summary>
    public bool TrySun(out Entity sun, out long steps)
    {
        foreach (var chunk in _query)
        {
            var cycle = chunk.ReadColumn<DayCycle>()[0];
            (sun, steps) = (cycle.Sun, cycle.SunSteps);
            return true;
        }

        (sun, steps) = (default, 0);
        return false;
    }

    private bool TryLight(Entity entity) => world.IsAlive(entity) && world.Has<DirectionalLightSource>(entity) && world.Has<LocalTransform>(entity);
}
