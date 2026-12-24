using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>Remembers what <see cref="EntityScene.Spawn"/> put into the tree's world: the level, and the scenes and models that the game spawned beside it.</summary>
internal sealed class SpawnedScenes : IDisposable
{
    private readonly SceneTree _tree;
    private readonly List<SceneEntities> _all = [];
    private int _tidyAt = 64;

    public SpawnedScenes(SceneTree tree)
    {
        _tree = tree;
        EntityScene.Spawned += Add;
    }

    /// <summary>Those of a scene that have a living entity.</summary>
    public List<SceneEntities> Of(EntityScene scene)
    {
        Tidy();
        return _all.FindAll(entities => ReferenceEquals(entities.Scene, scene));
    }

    public void Dispose() => EntityScene.Spawned -= Add;

    private void Add(World world, SceneEntities entities)
    {
        if (entities.Scene?.ResourcePath is null || !ReferenceEquals(world, _tree.WorldOrNull))
            return;
        if (_all.Count >= _tidyAt)
        {
            Tidy();
            _tidyAt = Math.Max(64, _all.Count * 2);
        }

        _all.Add(entities);
    }

    private void Tidy()
    {
        if (_tree.WorldOrNull is { } world)
            _all.RemoveAll(entities => !Array.Exists(entities.Numbered, world.IsAlive));
        else
            _all.Clear();
    }
}
