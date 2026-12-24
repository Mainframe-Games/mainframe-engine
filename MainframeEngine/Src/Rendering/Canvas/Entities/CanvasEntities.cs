using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>What the entities of a world have on a 2D canvas: what is drawn and the lights.</summary>
internal sealed class CanvasEntities(World world)
{
    /// <summary>The world.</summary>
    public World World { get; } = world;

    /// <summary>What is drawn.</summary>
    public EntityCanvas Canvas { get; } = new(world);

    /// <summary>The lights.</summary>
    public Query Lights { get; } = world.Query<CanvasLight, LocalTransform2D>();
}
